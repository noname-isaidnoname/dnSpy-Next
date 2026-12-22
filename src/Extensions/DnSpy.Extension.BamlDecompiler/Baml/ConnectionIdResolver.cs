/*
	Connect(int, object) event/name extraction using ICSharpCode.Decompiler's decompilation
	pipeline (IL AST -> C#). Replaces the old heuristic IL scan; each method is isolated so a
	single malformed method cannot break BAML decompilation.
*/

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Reflection.Metadata.Ecma335;
using System.Text.RegularExpressions;
using dnlib.DotNet;
using dnlib.DotNet.Writer;
using ICSharpCode.Decompiler;
using ICSharpCode.Decompiler.CSharp;
using ICSharpCode.Decompiler.Metadata;

namespace DnSpy.Extension.BamlDecompiler.Baml;

public sealed class ConnectionIdInfo
{
	public string? Name { get; set; }
	public string? EventName { get; set; }
	public string? HandlerName { get; set; }
	public bool IsAttached { get; set; }
	public string? AttachSourceType { get; set; }
}

public sealed class ConnectMethodDecompiler
{
	static readonly Regex SwitchCaseRegex = new(@"^\s*case\s+(\d+)\s*:", RegexOptions.Compiled | RegexOptions.Multiline);
	static readonly Regex IfConditionRegex = new(@"^\s*if\s*\(\s*(?:(\d+)\s*==\s*connectionId|connectionId\s*==\s*(\d+))\s*\)", RegexOptions.Compiled | RegexOptions.Multiline);
	static readonly Regex NameAssignRegex = new(@"^\s*(?:this\.)?([A-Za-z_][A-Za-z0-9_]*)\s*=\s*[^;]*\btarget\b[^;]*;", RegexOptions.Compiled | RegexOptions.Multiline);
	static readonly Regex EventAssignmentRegex = new(@"(?:\.|\b)([A-Za-z_][A-Za-z0-9_]*)\s*\+=\s*([^;]+);", RegexOptions.Compiled);
	static readonly Regex AddHandlerLineRegex = new(@"\.\s*AddHandler\s*\(\s*(?:[A-Za-z_][A-Za-z0-9_.]*\.)?([A-Za-z_][A-Za-z0-9_]*)\s*,\s*([^;]+);", RegexOptions.Compiled);

	readonly TypeDef typeDef;
	readonly HashSet<string> declaredFields;

	public ConnectMethodDecompiler(TypeDef typeDef)
	{
		this.typeDef = typeDef ?? throw new ArgumentNullException(nameof(typeDef));
		declaredFields = new HashSet<string>(typeDef.Fields.Select(f => f.Name?.String ?? ""), StringComparer.Ordinal);
	}

	public Dictionary<uint, ConnectionIdInfo> Resolve()
	{
		var result = new Dictionary<uint, ConnectionIdInfo>();
		foreach (var method in typeDef.Methods) {
			if (!IsConnectMethod(method))
				continue;
			try {
				AnalyzeMethod(method, result);
			}
			catch {
				// Per-method isolation: a malformed/unusual method is skipped.
			}
		}
		return result;
	}

	static bool IsConnectMethod(MethodDef method)
	{
		if (method.Body is null || method.MethodSig is null)
			return false;
		if (method.MethodSig.Params.Count != 2)
			return false;
		var name = method.Name?.String ?? "";
		return name.Equals("Connect", StringComparison.Ordinal) ||
			name.EndsWith(".Connect", StringComparison.Ordinal);
	}

	/// <summary>Returns the decompiled C# text for a method (used by diagnostics/tests).</summary>
	public string? DecompileMethodText(MethodDef method) => Decompile(method);

	void AnalyzeMethod(MethodDef method, Dictionary<uint, ConnectionIdInfo> result)
	{
		var code = Decompile(method);
		if (string.IsNullOrWhiteSpace(code))
			return;
		var bodyStart = code.IndexOf("Connect(", StringComparison.Ordinal);
		if (bodyStart < 0)
			bodyStart = 0;
		var (connectionIdName, targetName) = ParseParameterNames(code, bodyStart);

		// Decompile the switch cases and the simple if connectionId == N form.
		var cases = ExtractSwitchCases(code, bodyStart);
		foreach (var (id, block) in cases) {
			var info = ParseBlock(block, id, targetName);
			if (info is not null)
				Merge(result, id, info);
		}

		// Also parse if/return guards: if (connectionId == N) { ... }
		foreach (Match match in IfConditionRegex.Matches(code)) {
			var idText = match.Groups[1].Success ? match.Groups[1].Value : match.Groups[2].Value;
			if (!uint.TryParse(idText, out var id))
				continue;
			var start = match.Index + match.Length;
			var block = ExtractBracedBlock(code, start) ?? ExtractStatementAfter(code, start);
			var info = ParseBlock(block, id, targetName);
			if (info is not null)
				Merge(result, id, info);
		}
	}

	string Decompile(MethodDef method)
	{
		var module = typeDef.Module;
		if (module is null)
			return string.Empty;
		var bytes = SerializeModule(module);
		if (bytes.Length == 0)
			return string.Empty;
		var resolver = new UniversalAssemblyResolver(
			string.IsNullOrEmpty(module.Location) ? "memory.dll" : module.Location,
			false, targetFramework: null, runtimePack: null);
		if (!string.IsNullOrEmpty(module.Location)) {
			var dir = Path.GetDirectoryName(module.Location);
			if (!string.IsNullOrEmpty(dir))
				resolver.AddSearchDirectory(dir);
		}
		using var peFile = new PEFile("memory.dll", new MemoryStream(bytes), PEStreamOptions.PrefetchEntireImage);
		var settings = new DecompilerSettings
		{
			ThrowOnAssemblyResolveErrors = false,
			ShowXmlDocumentation = false,
			DecompileMemberBodies = true,
		};
		var decompiler = new CSharpDecompiler(peFile, resolver, settings);
		var handle = MetadataTokens.EntityHandle((int)method.MDToken.Raw);
		if (handle.Kind != HandleKind.MethodDefinition)
			return string.Empty;
		return decompiler.DecompileAsString(handle);
	}

	static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ModuleDef, byte[]> ModuleSnapshots = new();

	static byte[] SerializeModule(ModuleDef module)
	{
		return ModuleSnapshots.GetValue(module, mod =>
		{
			try {
				using var stream = new MemoryStream();
				var options = new ModuleWriterOptions(mod)
				{
					Logger = DummyLogger.NoThrowInstance,
				};
				options.MetadataOptions.Flags |= MetadataFlags.PreserveAll | MetadataFlags.KeepOldMaxStack;
				mod.Write(stream, options);
				return stream.ToArray();
			}
			catch {
				return Array.Empty<byte>();
			}
		});
	}

	static (string ConnectionId, string Target) ParseParameterNames(string code, int connectIndex)
	{
		var paren = code.IndexOf('(', connectIndex);
		if (paren < 0)
			return ("connectionId", "target");
		int depth = 0;
		int end = -1;
		for (int i = paren; i < code.Length; i++) {
			if (code[i] == '(') depth++;
			else if (code[i] == ')') {
				depth--;
				if (depth == 0) { end = i; break; }
			}
		}
		if (end < 0)
			return ("connectionId", "target");
		var sig = code.Substring(paren + 1, end - paren - 1);
		var parts = new List<string>();
		int start = 0;
		depth = 0;
		for (int i = 0; i < sig.Length; i++) {
			char c = sig[i];
			if (c is '<' or '[' or '(') depth++;
			else if (c is '>' or ']' or ')') depth--;
			else if (c == ',' && depth == 0) {
				parts.Add(sig.Substring(start, i - start));
				start = i + 1;
			}
		}
		parts.Add(sig.Substring(start));
		static string NameOf(string param)
		{
			var m = Regex.Match(param.Trim(), @"([A-Za-z_][A-Za-z0-9_]*)\s*$");
			return m.Success ? m.Groups[1].Value : "";
		}
		var idName = parts.Count > 0 ? NameOf(parts[0]) : "";
		var targetName = parts.Count > 1 ? NameOf(parts[1]) : "";
		if (string.IsNullOrEmpty(idName)) idName = "connectionId";
		if (string.IsNullOrEmpty(targetName)) targetName = "target";
		return (idName, targetName);
	}

	static Dictionary<uint, string> ExtractSwitchCases(string code, int start)
	{
		var result = new Dictionary<uint, string>();
		var matches = SwitchCaseRegex.Matches(code);
		var switchOffset = 0;
		int lastSwitchPos = -1;
		var switchExprRegex = new Regex(@"switch\s*\(([^)]*)\)", RegexOptions.Compiled);
		for (int i = 0; i < matches.Count; i++) {
			if (matches[i].Index < start)
				continue;
			if (!uint.TryParse(matches[i].Groups[1].Value, out var id))
				continue;
			// Update offset when a new switch statement begins before this case.
			foreach (Match sm in switchExprRegex.Matches(code.Substring(start, matches[i].Index - start))) {
				int absolute = start + sm.Index;
				if (absolute <= lastSwitchPos)
					continue;
				lastSwitchPos = absolute;
				switchOffset = 0;
				var expr = sm.Groups[1].Value;
				var offsetMatch = Regex.Match(expr, @"-\s*(\d+)");
				if (offsetMatch.Success && int.TryParse(offsetMatch.Groups[1].Value, out int minus))
					switchOffset = minus;
				else {
					var plusMatch = Regex.Match(expr, @"\+\s*(\d+)");
					if (plusMatch.Success && int.TryParse(plusMatch.Groups[1].Value, out int plus))
						switchOffset = -plus;
				}
			}
			uint adjustedId = unchecked((uint)((long)id + switchOffset));
			var blockStart = matches[i].Index + matches[i].Length;
			var blockEnd = i + 1 < matches.Count ? matches[i + 1].Index : code.Length;
			var block = code.Substring(blockStart, blockEnd - blockStart);
			if (result.TryGetValue(adjustedId, out var existing))
				result[adjustedId] = existing + "\n" + block;
			else
				result[adjustedId] = block;
		}
		return result;
	}

	static string? ExtractBracedBlock(string code, int start)
	{
		var open = code.IndexOf('{', start);
		if (open < 0)
			return null;
		// Only accept if no semicolon precedes the opening brace (avoid grabbing a later block).
		var between = code.Substring(start, open - start);
		if (between.Contains(';'))
			return null;
		int depth = 0;
		for (int i = open; i < code.Length; i++) {
			if (code[i] == '{')
				depth++;
			else if (code[i] == '}') {
				depth--;
				if (depth == 0)
					return code.Substring(open + 1, i - open - 1);
			}
		}
		return null;
	}

	static string ExtractStatementAfter(string code, int start)
	{
		var semi = code.IndexOf(';', start);
		if (semi < 0)
			return string.Empty;
		var newline = code.IndexOf('\n', start);
		if (newline < 0 || newline > semi)
			return code.Substring(start, semi - start + 1);
		return code.Substring(start, Math.Min(code.Length - start, 2048));
	}

	ConnectionIdInfo? ParseBlock(string block, uint id, string targetName)
	{
		var info = new ConnectionIdInfo();
		var targetPattern = Regex.Escape(string.IsNullOrEmpty(targetName) ? "target" : targetName);
		var nameRegex = new Regex(@"^\s*(?:this\.)?([A-Za-z_][A-Za-z0-9_]*)\s*=\s*[^;]*\b" + targetPattern + @"\b[^;]*;", RegexOptions.Compiled | RegexOptions.Multiline);
		foreach (Match m in nameRegex.Matches(block)) {
			var name = m.Groups[1].Value;
			if (name is "connectionId" or "target" or "_contentLoaded")
				continue;
			if (!declaredFields.Contains(name))
				continue;
			info.Name ??= name;
		}

		foreach (Match m in AddHandlerLineRegex.Matches(block)) {
			var eventName = m.Groups[1].Value;
			if (eventName.EndsWith("Event", StringComparison.Ordinal) && eventName.Length > 5)
				eventName = eventName[..^5];
			var handler = ExtractHandlerName(m.Groups[2].Value);
			if (string.IsNullOrEmpty(info.EventName)) {
				info.EventName = eventName;
				info.HandlerName = handler;
				info.IsAttached = true;
			}
			else if (info.HandlerName is null && handler.Length > 0) {
				info.HandlerName = handler;
			}
		}

		foreach (Match m in EventAssignmentRegex.Matches(block)) {
			var eventName = m.Groups[1].Value;
			if (eventName is "connectionId" or "target")
				continue;
			var handler = ExtractHandlerName(m.Groups[2].Value);
			if (string.IsNullOrEmpty(info.EventName)) {
				info.EventName = eventName;
				info.HandlerName = handler;
			}
			else if (info.HandlerName is null && handler.Length > 0) {
				info.HandlerName = handler;
			}
		}

		if (info.Name is null && info.EventName is null)
			return null;
		return info;
	}

	static string ExtractHandlerName(string rhs)
	{
		var ldftn = Regex.Match(rhs, @"__ldftn\s*\(\s*([^)]+)\s*\)", RegexOptions.Compiled);
		if (ldftn.Success) {
			var target = ldftn.Groups[1].Value.Trim();
			var lastDot = target.LastIndexOf('.');
			if (lastDot >= 0)
				target = target[(lastDot + 1)..];
			var lastColon = target.LastIndexOf(':');
			if (lastColon >= 0)
				target = target[(lastColon + 1)..];
			return target.Trim();
		}
		var methodGroup = Regex.Match(rhs, @"ldftn\s+(?:[A-Za-z0-9_<>+,.]+\.)?([A-Za-z_][A-Za-z0-9_]*)", RegexOptions.Compiled);
		if (methodGroup.Success)
			return methodGroup.Groups[1].Value;
		var thisMethod = Regex.Match(rhs, @"\bthis\.([A-Za-z_][A-Za-z0-9_]*)", RegexOptions.Compiled);
		if (thisMethod.Success)
			return thisMethod.Groups[1].Value;
		var staticMethod = Regex.Match(rhs, @"\.([A-Za-z_][A-Za-z0-9_]*)\s*[,)]", RegexOptions.Compiled);
		if (staticMethod.Success)
			return staticMethod.Groups[1].Value;
		return string.Empty;
	}

	static void Merge(Dictionary<uint, ConnectionIdInfo> result, uint id, ConnectionIdInfo info)
	{
		if (!result.TryGetValue(id, out var existing)) {
			result[id] = info;
			return;
		}
		existing.Name ??= info.Name;
		existing.EventName ??= info.EventName;
		existing.HandlerName ??= info.HandlerName;
		existing.IsAttached |= info.IsAttached;
		existing.AttachSourceType ??= info.AttachSourceType;
	}
}

/// <summary>Backwards-compatible wrapper around <see cref="ConnectMethodDecompiler"/>.</summary>
public sealed class ConnectionIdResolver
{
	readonly TypeDef typeDef;
	readonly ModuleDef? module;

	public ConnectionIdResolver(TypeDef typeDef, ModuleDef? module)
	{
		this.typeDef = typeDef;
		this.module = module;
	}

	public Dictionary<uint, ConnectionIdInfo> Resolve() => new ConnectMethodDecompiler(typeDef).Resolve();

	public ModuleDef? Module => module;
}
