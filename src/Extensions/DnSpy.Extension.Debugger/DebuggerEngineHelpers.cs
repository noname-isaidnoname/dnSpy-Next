using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Text;
using DnSpy.Extensions;

namespace DnSpy.Extension.Debugger;

/// <summary>A module entry-point / global .cctor method resolved from a module's metadata.</summary>
internal readonly record struct ModuleEntryMethod(string FunctionName, int Token, bool IsModuleCctor);

/// <summary>
/// Resolves the module global .cctor (&lt;Module&gt;::.cctor) and entry-point method tokens from a
/// module image on disk, matching the baseline BreakProcessHelper / module breakpoint ordering
/// (.cctor first, then entry point) and the DAP function name format Namespace.Type::Method.
/// </summary>
internal static class DebuggerModuleEntryResolver
{
	public static IReadOnlyList<ModuleEntryMethod> Resolve(string? modulePath)
	{
		var result = new List<ModuleEntryMethod>();
		if (string.IsNullOrWhiteSpace(modulePath) || !File.Exists(modulePath))
			return result;
		try
		{
			using var stream = File.OpenRead(modulePath!);
			using var pe = new PEReader(stream);
			if (!pe.HasMetadata)
				return result;
			var reader = pe.GetMetadataReader();
			if (TryFindGlobalCctor(reader, out var cctorToken, out string? cctorName))
				result.Add(new ModuleEntryMethod(cctorName ?? "<Module>::.cctor", cctorToken, IsModuleCctor: true));
			int entryToken = 0;
			if (pe.PEHeaders.CorHeader is { } corHeader &&
				(corHeader.Flags & CorFlags.NativeEntryPoint) == 0)
			{
				entryToken = corHeader.EntryPointTokenOrRelativeVirtualAddress;
			}
			if (entryToken != 0 && TryGetMethodName(reader, MetadataTokens.MethodDefinitionHandle(entryToken & 0x00FFFFFF), out string? entryName))
				result.Add(new ModuleEntryMethod(entryName ?? "Main", entryToken, IsModuleCctor: false));
		}
		catch (BadImageFormatException)
		{
		}
		catch (IOException)
		{
		}
		return result;
	}

	public static IReadOnlyList<string> ResolveFunctionNames(string? modulePath, string? explicitFunctionName = null)
	{
		if (!string.IsNullOrWhiteSpace(explicitFunctionName))
			return new[] { explicitFunctionName!.Trim() };
		return Resolve(modulePath).Select(m => m.FunctionName).Distinct(StringComparer.Ordinal).ToList();
	}

	private static bool TryFindGlobalCctor(MetadataReader reader, out int token, out string? fullName)
	{
		token = 0;
		fullName = null;
		foreach (var typeHandle in reader.TypeDefinitions)
		{
			var type = reader.GetTypeDefinition(typeHandle);
			string typeName = reader.GetString(type.Name);
			if (!string.Equals(typeName, "<Module>", StringComparison.Ordinal))
				continue;
			string ns = reader.GetString(type.Namespace);
			foreach (var methodHandle in type.GetMethods())
			{
				var method = reader.GetMethodDefinition(methodHandle);
				if (!string.Equals(reader.GetString(method.Name), ".cctor", StringComparison.Ordinal))
					continue;
				token = MetadataTokens.GetToken(methodHandle);
				string simpleType = string.IsNullOrEmpty(ns) ? "<Module>" : ns + ".<Module>";
				fullName = simpleType + "::.cctor";
				return true;
			}
		}
		return false;
	}

	private static bool TryGetMethodName(MetadataReader reader, MethodDefinitionHandle handle, out string? fullName)
	{
		fullName = null;
		try
		{
			var method = reader.GetMethodDefinition(handle);
			var declaring = reader.GetTypeDefinition(method.GetDeclaringType());
			var parts = new Stack<string>();
			var current = declaring;
			while (true)
			{
				string? name = reader.GetString(current.Name);
				if (!string.IsNullOrEmpty(name))
					parts.Push(name!);
				if (current.IsNested)
					current = reader.GetTypeDefinition(current.GetDeclaringType());
				else
					break;
			}
			var ns = reader.GetString(declaring.Namespace);
			string typeName = string.Join(".", parts);
			if (!string.IsNullOrEmpty(ns))
				typeName = typeName.Length == 0 ? ns : ns + "." + typeName;
			if (typeName.Length == 0)
				typeName = "<Module>";
			fullName = typeName + "::" + reader.GetString(method.Name);
			return true;
		}
		catch
		{
			return false;
		}
	}
}

/// <summary>
/// Platform-independent classification of a process from its loaded module file names and
/// executable name. Used on Windows (module enumeration) and in unit tests for Windows logic.
/// </summary>
internal static class DebuggerProcessClassifier
{
	public static bool IsDotNetRuntimeModule(string fileName) =>
		fileName.Equals("coreclr.dll", StringComparison.OrdinalIgnoreCase) ||
		fileName.Equals("libcoreclr.so", StringComparison.OrdinalIgnoreCase) ||
		fileName.Equals("hostfxr.dll", StringComparison.OrdinalIgnoreCase) ||
		fileName.Equals("libhostfxr.so", StringComparison.OrdinalIgnoreCase) ||
		fileName.Equals("clr.dll", StringComparison.OrdinalIgnoreCase) ||
		fileName.Equals("mscorwks.dll", StringComparison.OrdinalIgnoreCase) ||
		fileName.Equals("mscoree.dll", StringComparison.OrdinalIgnoreCase) ||
		fileName.Equals("mscorlib.dll", StringComparison.OrdinalIgnoreCase) ||
		fileName.Equals("clrjit.dll", StringComparison.OrdinalIgnoreCase) ||
		fileName.Equals("libclrjit.so", StringComparison.OrdinalIgnoreCase);

	public static bool IsMonoRuntimeModule(string fileName) =>
		fileName.Equals("mono.dll", StringComparison.OrdinalIgnoreCase) ||
		fileName.Equals("mono-2.0-bdwgc.dll", StringComparison.OrdinalIgnoreCase) ||
		fileName.StartsWith("libmono", StringComparison.OrdinalIgnoreCase) ||
		fileName.StartsWith("libmonosgen", StringComparison.OrdinalIgnoreCase) ||
		fileName.Equals("mono-2.0-sgen.dll", StringComparison.OrdinalIgnoreCase);

	public static bool IsUnityModule(string fileName) =>
		fileName.Equals("UnityPlayer.dll", StringComparison.OrdinalIgnoreCase) ||
		fileName.StartsWith("UnityPlayer", StringComparison.OrdinalIgnoreCase);

	public static bool IsDotNetFrameworkRuntimeModule(string fileName) =>
		fileName.Equals("clr.dll", StringComparison.OrdinalIgnoreCase) ||
		fileName.Equals("mscorwks.dll", StringComparison.OrdinalIgnoreCase) ||
		fileName.Equals("mscorlib.dll", StringComparison.OrdinalIgnoreCase);

	public static bool IsCoreClrModule(string fileName) =>
		fileName.Equals("coreclr.dll", StringComparison.OrdinalIgnoreCase) ||
		fileName.Equals("libcoreclr.so", StringComparison.OrdinalIgnoreCase) ||
		fileName.Equals("hostfxr.dll", StringComparison.OrdinalIgnoreCase) ||
		fileName.Equals("libhostfxr.so", StringComparison.OrdinalIgnoreCase);

	/// <summary>Classifies a process from its executable name, command line and loaded module file names.</summary>
	public static (bool IsDotNet, bool IsMono, bool IsUnity, string? EngineId) Classify(
		string? processName,
		string? commandLine,
		IEnumerable<string>? moduleFileNames,
		string? executablePath = null)
	{
		var modules = (moduleFileNames ?? Array.Empty<string>()).Where(m => !string.IsNullOrWhiteSpace(m)).ToList();
		string combined = (processName ?? "") + " " + (commandLine ?? "") + " " + (executablePath ?? "");
		bool isUnity = modules.Any(IsUnityModule) ||
			combined.Contains("Unity", StringComparison.OrdinalIgnoreCase);
		bool isMono = modules.Any(IsMonoRuntimeModule) ||
			(processName ?? "").Equals("mono", StringComparison.OrdinalIgnoreCase) ||
			(processName ?? "").StartsWith("mono-", StringComparison.OrdinalIgnoreCase) ||
			(executablePath ?? "").EndsWith("/mono", StringComparison.OrdinalIgnoreCase) ||
			(executablePath ?? "").EndsWith("\\mono.exe", StringComparison.OrdinalIgnoreCase) ||
			(commandLine ?? "").Contains("mono ", StringComparison.OrdinalIgnoreCase);
		bool isCoreClr = modules.Any(IsCoreClrModule);
		bool isFramework = !isCoreClr && modules.Any(IsDotNetFrameworkRuntimeModule);
		bool isDotNetExe = (processName ?? "").Equals("dotnet", StringComparison.OrdinalIgnoreCase) ||
			(executablePath ?? "").EndsWith("\\dotnet.exe", StringComparison.OrdinalIgnoreCase) ||
			(executablePath ?? "").EndsWith("/dotnet", StringComparison.OrdinalIgnoreCase) ||
			(commandLine ?? "").Contains("dotnet", StringComparison.OrdinalIgnoreCase);
		bool isDotNet = isCoreClr || isFramework || isDotNetExe || isMono;
		string? engineId = isUnity
			? DebugProgramEngines.UnityConnect
			: isMono
				? DebugProgramEngines.DotNetFramework
				: isCoreClr || isDotNetExe
					? DebugProgramEngines.DotNet
					: isFramework
						? DebugProgramEngines.DotNetFramework
						: null;
		return (isDotNet, isMono, isUnity, engineId);
	}

	public static (string? Address, int? Port) ParseDebuggerAgent(string? commandLine)
	{
		if (string.IsNullOrWhiteSpace(commandLine))
			return (null, null);
		var match = System.Text.RegularExpressions.Regex.Match(commandLine!, @"--debugger-agent=[^\s]*?address=([^,\s]+):(\d+)");
		if (!match.Success)
			return (null, null);
		int? port = int.TryParse(match.Groups[2].Value, out int p) ? p : null;
		return (match.Groups[1].Value, port);
	}
}

/// <summary>Engine capability declarations (kept in one cross-platform place so tests can assert them).</summary>
internal static class DebuggerEngineCapabilities
{
	public static DebuggerAdapterCapabilities CorDebug() => new(
		SupportsConditionalBreakpoints: true,
		SupportsExceptionFilterOptions: true,
		SupportsLogPoints: true,
		SupportsFunctionBreakpoints: true,
		SupportsSetVariable: true,
		ExceptionFilters: new[]
		{
			new DebuggerExceptionFilter("all", "All exceptions"),
			new DebuggerExceptionFilter("unhandled", "Unhandled exceptions"),
			new DebuggerExceptionFilter("user-unhandled", "User-unhandled exceptions"),
		})
	{
		SupportsSetExpression = true,
		SupportsTerminateRequest = true,
		SupportsModulesRequest = true,
		SupportsReadMemoryRequest = true,
		SupportsWriteMemoryRequest = true,
		SupportsDisassembleRequest = true,
		SupportsGotoTargetsRequest = true,
		SupportsEditAndContinue = true,
		SupportsReloadAllMethodBodies = true,
		SupportsUnwindToFrame = false,
		SupportsFreezeThread = true,
		SupportsThawThread = true,
	};

	public static DebuggerAdapterCapabilities Mono() => new(
		SupportsConditionalBreakpoints: true,
		SupportsExceptionFilterOptions: true,
		SupportsLogPoints: true,
		SupportsFunctionBreakpoints: true,
		SupportsSetVariable: true,
		ExceptionFilters: new[]
		{
			new DebuggerExceptionFilter("all", "All exceptions"),
			new DebuggerExceptionFilter("caught", "Caught exceptions"),
			new DebuggerExceptionFilter("uncaught", "Uncaught exceptions"),
		})
	{
		SupportsSetExpression = false,
		SupportsTerminateRequest = true,
		SupportsModulesRequest = true,
		SupportsReadMemoryRequest = true,
		SupportsWriteMemoryRequest = true,
		SupportsDisassembleRequest = true,
		SupportsGotoTargetsRequest = false,
		SupportsUnwindToFrame = false,
		SupportsEditAndContinue = false,
		SupportsReloadAllMethodBodies = false,
		SupportsFreezeThread = false,
		SupportsThawThread = false,
	};
}

/// <summary>Pure array index math shared by Mono ArrayMirror and unit tests.</summary>
internal static class DebuggerArrayIndexMath
{
	public static int ToLinearIndex(IReadOnlyList<int> lengths, IReadOnlyList<int> lowerBounds, IReadOnlyList<int> indices)
	{
		ArgumentNullException.ThrowIfNull(lengths);
		ArgumentNullException.ThrowIfNull(lowerBounds);
		ArgumentNullException.ThrowIfNull(indices);
		if (indices.Count != lengths.Count)
			throw new ArgumentException("Expected " + lengths.Count + " array indices.", nameof(indices));
		int linear = 0;
		for (int d = 0; d < lengths.Count; d++)
		{
			int offset = indices[d] - lowerBounds[d];
			if (offset < 0 || offset >= lengths[d])
				throw new IndexOutOfRangeException();
			linear = linear * lengths[d] + offset;
		}
		return linear;
	}

	public static int[] ToCoordinates(IReadOnlyList<int> lengths, IReadOnlyList<int> lowerBounds, int linearIndex)
	{
		ArgumentNullException.ThrowIfNull(lengths);
		ArgumentNullException.ThrowIfNull(lowerBounds);
		int rank = lengths.Count;
		var coords = new int[rank];
		int remaining = linearIndex;
		for (int d = rank - 1; d >= 0; d--)
		{
			int len = Math.Max(1, lengths[d]);
			coords[d] = lowerBounds[d] + remaining % len;
			remaining /= len;
		}
		return coords;
	}
}

/// <summary>Parse helper for Edit-and-Continue line-update payloads (shared by CorDebug and tests).</summary>
internal static class DebuggerEnCLineUpdateParser
{
	public readonly record struct LineUpdate(int MethodToken, int Offset, string DocumentPath, int Line, int Column);

	public static IReadOnlyList<LineUpdate> Parse(byte[]? data, string moduleDirectory)
	{
		var result = new List<LineUpdate>();
		if (data is null || data.Length == 0)
			return result;
		string text;
		try { text = System.Text.Encoding.UTF8.GetString(data).Trim('\0', ' ', '\r', '\n', '\t'); }
		catch { return result; }
		if (text.Length == 0 || !text.All(c => c >= 0x20 || c is '\r' or '\n' or '\t'))
			return result;
		foreach (string line in text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
		{
			var parts = line.Split('|');
			if (parts.Length < 4)
				continue;
			string tokenText = parts[0].Trim();
			bool tokenParsed;
			int token;
			if (tokenText.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
				tokenParsed = int.TryParse(tokenText[2..], System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out token);
			else
				tokenParsed = int.TryParse(tokenText, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out token);
			if (!tokenParsed)
				continue;
			if (!int.TryParse(parts[1].Trim(), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out int offset))
				continue;
			string doc = parts[2].Trim();
			if (string.IsNullOrWhiteSpace(doc))
				continue;
			if (!int.TryParse(parts[3].Trim(), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out int lineNumber))
				continue;
			int column = parts.Length > 4 && int.TryParse(parts[4].Trim(), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out int c) ? c : 1;
			result.Add(new LineUpdate(token, offset, doc, lineNumber, column));
		}
		return result;
	}
}

/// <summary>Client-side enforcement of debugger evaluation settings.</summary>
internal static class DebuggerExpressionPolicy
{
	public static string? Validate(string? expression, bool propertyEvalAndFunctionCalls, bool useStringConversionFunction)
	{
		if (string.IsNullOrWhiteSpace(expression))
			return null;
		try
		{
			var root = Microsoft.CodeAnalysis.CSharp.SyntaxFactory.ParseExpression(expression!);
			foreach (var node in root.DescendantNodesAndSelf())
			{
				if (node is not Microsoft.CodeAnalysis.CSharp.Syntax.InvocationExpressionSyntax invocation)
					continue;
				string callee = invocation.Expression switch
				{
					Microsoft.CodeAnalysis.CSharp.Syntax.MemberAccessExpressionSyntax ma => ma.Name.Identifier.ValueText,
					Microsoft.CodeAnalysis.CSharp.Syntax.IdentifierNameSyntax id => id.Identifier.ValueText,
					_ => "",
				};
				if (string.Equals(callee, "ToString", StringComparison.Ordinal) && invocation.ArgumentList.Arguments.Count == 0)
				{
					if (!useStringConversionFunction)
						return "String conversion function calls are disabled in debugger settings (UseStringConversionFunction).";
					continue;
				}
				if (!propertyEvalAndFunctionCalls)
					return "Property evaluation and function calls are disabled in debugger settings (PropertyEvalAndFunctionCalls).";
			}
		}
		catch
		{
		}
		return null;
	}
}
