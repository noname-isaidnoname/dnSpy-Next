using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using dnlib.DotNet;
using DnSpy.Core;

namespace DnSpy.Extension.Mcp;

public sealed partial class McpToolService
{
	private static readonly JsonSerializerOptions PrettyJsonOptions = new()
	{
		WriteIndented = true,
		Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
	};

	private static string SerializePretty(object value) => JsonSerializer.Serialize(value, PrettyJsonOptions);

	// ---------------------------------------------------------------------
	// Argument parsing helpers
	// ---------------------------------------------------------------------

	private static string? TryGetNonEmptyString(JsonObject args, string name)
	{
		if (!args.TryGetPropertyValue(name, out var node) || node is null)
			return null;
		if (node is not JsonValue value || !value.TryGetValue<string>(out var text))
			throw new McpToolException($"Argument '{name}' must be a string.");
		return string.IsNullOrWhiteSpace(text) ? null : text;
	}

	private static string GetRequiredSpecString(JsonObject args, params string[] names)
	{
		foreach (var name in names)
		{
			var value = TryGetNonEmptyString(args, name);
			if (value is not null)
				return value;
		}
		throw new McpToolException($"Missing required argument '{names[0]}'.");
	}

	private static string? GetOptionalSpecString(JsonObject args, params string[] names)
	{
		foreach (var name in names)
		{
			if (!args.TryGetPropertyValue(name, out var node) || node is null)
				continue;
			if (node is not JsonValue value || !value.TryGetValue<string>(out var text))
				throw new McpToolException($"Argument '{name}' must be a string.");
			return string.IsNullOrWhiteSpace(text) ? null : text;
		}
		return null;
	}

	private static uint ParseTokenUInt(string text)
	{
		if (string.IsNullOrWhiteSpace(text))
			throw new McpToolException("Metadata token is empty: expected decimal or 0x-prefixed hexadecimal.");
		return unchecked((uint)McpTargetResolver.ParseToken(text));
	}

	private static uint ReadUIntNode(JsonNode node, string name)
	{
		if (node is JsonValue value)
		{
			if (value.TryGetValue<uint>(out var u))
				return u;
			if (value.TryGetValue<int>(out var i) && i >= 0)
				return unchecked((uint)i);
			if (value.TryGetValue<long>(out var l) && l is >= 0 and <= uint.MaxValue)
				return (uint)l;
			if (value.TryGetValue<string>(out var text))
			{
				if (string.IsNullOrWhiteSpace(text))
					throw new McpToolException($"Argument '{name}' cannot be empty.");
				return ParseTokenUInt(text);
			}
		}
		throw new McpToolException($"Argument '{name}' must be an unsigned metadata token (integer or decimal/0x-hex string).");
	}

	private static uint GetRequiredUInt(JsonObject args, string name)
	{
		if (!args.TryGetPropertyValue(name, out var node) || node is null)
			throw new McpToolException($"Missing required argument '{name}'.");
		return ReadUIntNode(node, name);
	}

	private static uint? GetOptionalUInt(JsonObject args, string name)
	{
		if (!args.TryGetPropertyValue(name, out var node) || node is null)
			return null;
		return ReadUIntNode(node, name);
	}

	private static List<string>? GetOptionalStringArray(JsonObject args, string name)
	{
		if (!args.TryGetPropertyValue(name, out var node) || node is null)
			return null;
		if (node is not JsonArray array)
			throw new McpToolException($"Argument '{name}' must be an array of strings.");
		var list = new List<string>(array.Count);
		foreach (var item in array)
		{
			if (item is not JsonValue value || !value.TryGetValue<string>(out var text))
				throw new McpToolException($"Argument '{name}' must be an array of strings.");
			list.Add(text);
		}
		return list;
	}

	private static IEnumerable<string> GetOptionalStringArrayOrSingle(JsonObject args, string name)
	{
		if (!args.TryGetPropertyValue(name, out var node) || node is null)
			return [];
		if (node is JsonValue value && value.TryGetValue<string>(out var single))
			return [single];
		return GetOptionalStringArray(args, name) ?? [];
	}

	private static JsonNode? GetOptionalNode(JsonObject args, string name) =>
		args.TryGetPropertyValue(name, out var node) ? node : null;

	private static bool HasAnyArgument(JsonObject args, params string[] names) =>
		names.Any(n => args.TryGetPropertyValue(n, out var node) && node is not null);

	// ---------------------------------------------------------------------
	// Target resolution helpers
	// ---------------------------------------------------------------------

	private static string GetTypeSpec(JsonObject args) =>
		GetRequiredSpecString(args, "type", "type_full_name");

	private static string? TryGetMethodNameSpec(JsonObject args) =>
		GetOptionalSpecString(args, "method", "method_name");

	private static MethodDef ResolveMethodForArgs(JsonObject args, LoadedAssembly assembly, TypeDef type)
	{
		var methodToken = GetOptionalUInt(args, "method_token");
		var methodName = TryGetMethodNameSpec(args);
		var parameterTypes = GetOptionalStringArray(args, "parameter_types");

		if (methodToken.HasValue)
		{
			var raw = methodToken.Value;
			var byToken = type.Methods.FirstOrDefault(m => m.MDToken.Raw == raw)
				?? type.Methods.FirstOrDefault(m => m.MDToken.Raw == unchecked((uint)raw));
			if (byToken is null)
				throw new McpToolException($"No method in {DisplayFormatter.FormatTypeDefFullName(type)} has MDToken 0x{raw:X8}.");
			return byToken;
		}

		if (string.IsNullOrWhiteSpace(methodName))
			throw new McpToolException("Missing required argument 'method_name' (or 'method_token').");

		var nameMatches = type.Methods
			.Where(m =>
				string.Equals(m.Name?.String, methodName, StringComparison.Ordinal) ||
				string.Equals(DisplayFormatter.StripArity(m.Name?.String ?? ""), DisplayFormatter.StripArity(methodName), StringComparison.Ordinal) ||
				string.Equals(DisplayFormatter.FormatMethodName(m), methodName, StringComparison.Ordinal))
			.OrderBy(m => m.MDToken.Raw)
			.ToList();

		if (nameMatches.Count == 0)
		{
			var candidates = string.Join(" | ", type.Methods
				.OrderBy(m => DisplayFormatter.FormatMethodSignature(m), StringComparer.OrdinalIgnoreCase)
				.Select(DescribeSignature));
			throw new McpToolException(
				$"Method not found: {DisplayFormatter.FormatTypeDefFullName(type)}::{methodName}" +
				(candidates.Length > 0 ? $" Candidates: {candidates}" : ""));
		}

		if (parameterTypes is not null)
		{
			var matches = nameMatches.Where(m => MethodParamTypesMatch(m, parameterTypes)).ToList();
			if (matches.Count == 1)
				return matches[0];
			if (matches.Count == 0)
				throw new McpToolException(
					$"No overload of {DisplayFormatter.FormatTypeDefFullName(type)}::{methodName} has parameters [{string.Join(", ", parameterTypes)}]. " +
					$"Candidates: {string.Join(" | ", nameMatches.Select(DescribeSignature))}");
			throw new McpToolException(
				$"Ambiguous match for {DisplayFormatter.FormatTypeDefFullName(type)}::{methodName}: {matches.Count} overloads matched. " +
				$"Use method_token instead. Matches: {string.Join(" | ", matches.Select(DescribeSignature))}");
		}

		if (nameMatches.Count > 1)
			throw new McpToolException(
				$"{DisplayFormatter.FormatTypeDefFullName(type)}::{methodName} is overloaded ({nameMatches.Count}). Pass parameter_types or method_token. " +
				$"Candidates: {string.Join(" | ", nameMatches.Select(DescribeSignature))}");

		return nameMatches[0];
	}

	private static bool MethodParamTypesMatch(MethodDef method, IReadOnlyList<string> expected)
	{
		var sig = method.MethodSig;
		if (sig is null)
			return expected.Count == 0;
		if (sig.Params.Count != expected.Count)
			return false;
		for (var i = 0; i < expected.Count; i++)
		{
			var actual = sig.Params[i]?.FullName ?? string.Empty;
			if (!string.Equals(actual, expected[i], StringComparison.Ordinal) &&
				!string.Equals(DisplayFormatter.FormatType(sig.Params[i]), expected[i], StringComparison.Ordinal))
				return false;
		}
		return true;
	}

	private static string DescribeSignature(MethodDef method)
	{
		var sig = method.MethodSig;
		var parameters = sig is null
			? string.Empty
			: string.Join(",", sig.Params.Select(t => t?.FullName ?? "?"));
		var ret = method.ReturnType?.FullName ?? "void";
		return $"{method.Name}({parameters}):{ret}#0x{method.MDToken.Raw:X8}";
	}

	private static string GetModuleAssemblyName(ModuleDef? module, string? fallback = null) =>
		module?.Assembly?.Name?.String ?? module?.Name?.String ?? fallback ?? "Unknown";

	private static string GetLoadedAssemblyDisplay(LoadedAssembly assembly) => assembly.Name;

	private IEnumerable<LoadedAssembly> ResolveScopeAssemblies(JsonObject args, bool optional = true)
	{
		if (HasAnyArgument(args, "assembly", "assembly_name"))
		{
			var loaded = ResolveAssemblyByArgs(args);
			return [loaded];
		}
		if (!optional)
			throw new McpToolException("Missing required argument 'assembly_name'.");
		var assemblies = _workspace.Assemblies;
		if (assemblies.Count == 0)
			throw new McpToolException("No assemblies loaded. Load one with open_files or load_assembly first.");
		return assemblies;
	}

	private LoadedAssembly ResolveAssemblyByArgs(JsonObject args, string? argumentName = null)
	{
		if (argumentName is not null && TryGetNonEmptyString(args, argumentName) is { } direct)
		{
			return ResolveAssembly(new JsonObject { [argumentName] = direct });
		}
		var spec = GetRequiredSpecString(args, "assembly", "assembly_name");
		return ResolveAssembly(new JsonObject { ["assembly"] = spec });
	}

	private static TypeDef FindTypeInAssembly(LoadedAssembly assembly, string fullName) =>
		McpTargetResolver.ResolveType(assembly, fullName);

	// ---------------------------------------------------------------------
	// Pagination
	// ---------------------------------------------------------------------

	private const int DefaultPageSize = 10;
	private const int MaxPageSize = 1000;

	private static string EncodeCursor(int offset, int pageSize)
	{
		var json = JsonSerializer.Serialize(new { offset, pageSize });
		return Convert.ToBase64String(Encoding.UTF8.GetBytes(json));
	}

	private static (int Offset, int PageSize) DecodeCursor(string? cursor)
	{
		if (string.IsNullOrEmpty(cursor))
			return (0, DefaultPageSize);
		try
		{
			var bytes = Convert.FromBase64String(cursor);
			var json = Encoding.UTF8.GetString(bytes);
			using var doc = JsonDocument.Parse(json);
			var root = doc.RootElement;
			if (!root.TryGetProperty("offset", out var offsetElement) || !offsetElement.TryGetInt32(out var offset))
				throw new McpToolException("Invalid cursor: missing or invalid 'offset' field.");
			if (!root.TryGetProperty("pageSize", out var pageSizeElement) || !pageSizeElement.TryGetInt32(out var pageSize))
				throw new McpToolException("Invalid cursor: missing or invalid 'pageSize' field.");
			if (offset < 0)
				throw new McpToolException("Invalid cursor: offset cannot be negative.");
			if (pageSize <= 0)
				throw new McpToolException("Invalid cursor: pageSize must be positive.");
			return (offset, pageSize);
		}
		catch (McpToolException)
		{
			throw;
		}
		catch (FormatException)
		{
			throw new McpToolException("Invalid cursor: not a valid base64 string.");
		}
		catch (JsonException ex)
		{
			throw new McpToolException($"Invalid cursor: invalid JSON format - {ex.Message}");
		}
		catch (Exception ex)
		{
			throw new McpToolException($"Invalid cursor: {ex.Message}");
		}
	}

	private static (int Offset, int PageSize) ResolvePageSize(JsonObject args, string? cursor = null)
	{
		cursor ??= GetOptionalSpecString(args, "cursor");
		var (offset, pageSize) = DecodeCursor(cursor);
		if (string.IsNullOrEmpty(cursor))
		{
			var requested = GetOptionalInt(args, "page_size", 0);
			if (requested != 0)
			{
				if (requested < 0)
					throw new McpToolException("page_size must be positive.");
				if (requested > 0)
					pageSize = Math.Min(requested, MaxPageSize);
			}
		}
		return (offset, pageSize);
	}

	private static string CreatePaginatedResponse<T>(IReadOnlyList<T> allItems, int offset, int pageSize)
	{
		if (offset < 0 || offset > allItems.Count)
			offset = offset < 0 ? 0 : allItems.Count;
		var items = allItems.Skip(offset).Take(pageSize).ToList();
		var hasMore = offset + pageSize < allItems.Count;
		var response = new Dictionary<string, object?>
		{
			["items"] = items,
			["total_count"] = allItems.Count,
			["returned_count"] = items.Count,
		};
		if (hasMore)
			response["nextCursor"] = EncodeCursor(offset + pageSize, pageSize);
		return SerializePretty(response);
	}

	private static string CreatePaginatedResponse<T>(JsonObject args, IReadOnlyList<T> allItems)
	{
		var (offset, pageSize) = ResolvePageSize(args);
		return CreatePaginatedResponse(allItems, offset, pageSize);
	}

	// ---------------------------------------------------------------------
	// Matching / metadata helpers
	// ---------------------------------------------------------------------

	private static Func<string, bool> BuildStringMatcher(string query)
	{
		if (string.IsNullOrEmpty(query))
			return _ => true;
		if (query.Contains('*'))
		{
			var regex = new Regex("^" + Regex.Escape(query).Replace("\\*", ".*") + "$", RegexOptions.IgnoreCase);
			return s => regex.IsMatch(s);
		}
		return s => s.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0;
	}

	private static IEnumerable<TypeDef> SelfAndNested(TypeDef type)
	{
		yield return type;
		foreach (var nested in type.NestedTypes)
		{
			foreach (var child in SelfAndNested(nested))
				yield return child;
		}
	}

	private static bool IsCompilerGeneratedType(TypeDef type)
	{
		if ((type.Name?.String ?? "").Contains('<'))
			return true;
		return type.CustomAttributes.Any(ca =>
			ca.AttributeType?.FullName == "System.Runtime.CompilerServices.CompilerGeneratedAttribute");
	}

	private static bool InheritsFrom(TypeDef type, string baseNeedle)
	{
		var current = type.BaseType;
		var guard = 0;
		while (current is not null && guard++ < 50)
		{
			if (current.FullName.Contains(baseNeedle, StringComparison.OrdinalIgnoreCase))
				return true;
			var def = TryResolve(() => current.ResolveTypeDef());
			if (def is null)
				break;
			current = def.BaseType;
		}
		return false;
	}

	private static T? TryResolve<T>(Func<T?> resolver) where T : class
	{
		try
		{
			return resolver();
		}
		catch
		{
			return null;
		}
	}

	private static void ReadFieldOffsetInfo(FieldDef field, out string? offset, out string? offsetSource, out string? il2cppToken)
	{
		offset = null;
		offsetSource = null;
		il2cppToken = null;

		if (field.FieldOffset.HasValue)
		{
			offset = "0x" + field.FieldOffset.Value.ToString("X", CultureInfo.InvariantCulture);
			offsetSource = "field-layout";
		}

		foreach (var ca in field.CustomAttributes)
		{
			var name = ca.AttributeType?.Name?.String;
			if (name is null)
				continue;
			if (offset is null && (name == "FieldOffsetAttribute" || name == "FieldOffset"))
			{
				var value = ReadNamedStringArg(ca, "Offset");
				if (value is not null)
				{
					offset = value;
					offsetSource = "il2cpp";
				}
			}
			else if (il2cppToken is null && (name == "TokenAttribute" || name == "Token"))
			{
				il2cppToken = ReadNamedStringArg(ca, "Token");
			}
		}
	}

	private static string? ReadNamedStringArg(CustomAttribute ca, string argName)
	{
		foreach (var named in ca.NamedArguments)
		{
			if (named.Name != argName)
				continue;
			var value = named.Argument.Value;
			if (value is UTF8String utf8)
				return utf8.String;
			if (value is string text)
				return text;
			return value?.ToString();
		}
		return null;
	}

	private static IEnumerable<(int Index, uint Offset, string Value)> EnumerateLdstr(MethodDef method)
	{
		if (!method.HasBody || method.Body is null)
			return Array.Empty<(int, uint, string)>();
		IList<dnlib.DotNet.Emit.Instruction> instructions;
		try
		{
			var body = method.Body;
			body.UpdateInstructionOffsets();
			instructions = body.Instructions;
		}
		catch
		{
			return Array.Empty<(int, uint, string)>();
		}

		var found = new List<(int, uint, string)>();
		for (var i = 0; i < instructions.Count; i++)
		{
			var ins = instructions[i];
			if (ins.OpCode.Code == dnlib.DotNet.Emit.Code.Ldstr && ins.Operand is string s)
				found.Add((i, ins.Offset, s));
		}
		return found;
	}

	// ---------------------------------------------------------------------
	// Existing tool helper compatibility
	// ---------------------------------------------------------------------

	private LoadedAssembly ResolveAssemblyAlias(JsonObject args, string? preferredName = null)
	{
		if (preferredName is not null && TryGetNonEmptyString(args, preferredName) is { } preferred)
			return ResolveAssembly(new JsonObject { [preferredName] = preferred });
		var spec = GetRequiredSpecString(args, "assembly", "assembly_name");
		return ResolveAssembly(new JsonObject { ["assembly"] = spec });
	}
}
