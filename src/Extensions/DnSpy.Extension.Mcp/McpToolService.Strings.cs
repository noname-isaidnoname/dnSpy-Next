using System.Globalization;
using System.Text.Json.Nodes;
using dnlib.DotNet;
using dnlib.DotNet.Emit;
using DnSpy.Core;

namespace DnSpy.Extension.Mcp;

public sealed partial class McpToolService
{
	private string SearchStringLiterals(JsonObject args)
	{
		var query = GetRequiredString(args, "query");
		var matches = BuildStringMatcher(query);
		var assembly = ResolveOptionalAssembly(args);
		var (offset, pageSize) = ResolvePageSize(args);
		IEnumerable<LoadedAssembly> assemblies = assembly is not null ? [assembly] : _workspace.Assemblies;

		var results = new List<Dictionary<string, object?>>();
		foreach (var asm in assemblies)
		{
			foreach (var type in asm.Module.GetTypes())
			{
				foreach (var method in type.Methods)
				{
					foreach (var (index, ilOffset, value) in EnumerateLdstr(method))
					{
						if (!matches(value))
							continue;
						results.Add(new Dictionary<string, object?>
						{
							["value"] = value,
							["assembly"] = GetModuleAssemblyName(method.Module, asm.Name),
							["type"] = type.FullName,
							["method"] = method.Name?.String ?? "",
							["method_token"] = method.MDToken.Raw,
							["signature"] = method.FullName,
							["il_index"] = index,
							["il_offset"] = (int)ilOffset,
						});
					}
				}
			}
		}
		return CreatePaginatedResponse(results, offset, pageSize);
	}

	private string ListStringConstants(JsonObject args)
	{
		var assembly = ResolveAssemblyByArgs(args);
		var type = FindTypeInAssembly(assembly, GetTypeSpec(args));
		var methodToken = GetOptionalUInt(args, "method_token");
		var methodName = GetOptionalSpecString(args, "method", "method_name");
		var (offset, pageSize) = ResolvePageSize(args);

		IEnumerable<MethodDef> methods;
		if (methodToken.HasValue || methodName is not null)
		{
			methods = [ResolveMethodForArgs(args, assembly, type)];
		}
		else
		{
			methods = SelfAndNested(type).SelectMany(t => t.Methods);
		}

		var results = new List<Dictionary<string, object?>>();
		foreach (var method in methods)
		{
			foreach (var (index, ilOffset, value) in EnumerateLdstr(method))
			{
				results.Add(new Dictionary<string, object?>
				{
					["value"] = value,
					["type"] = method.DeclaringType?.FullName ?? type.FullName,
					["method"] = method.Name?.String ?? "",
					["method_token"] = method.MDToken.Raw,
					["signature"] = method.FullName,
					["il_index"] = index,
					["il_offset"] = (int)ilOffset,
				});
			}
		}
		return CreatePaginatedResponse(results, offset, pageSize);
	}

	private string SearchConstants(JsonObject args)
	{
		if (!args.TryGetPropertyValue("value", out var valueNode) || valueNode is null)
			throw new McpToolException("value is required (the numeric constant to find).");
		var (intQuery, longTarget, dblTarget) = ParseConstantQuery(valueNode);
		var assembly = ResolveOptionalAssembly(args);
		var (offset, pageSize) = ResolvePageSize(args);
		IEnumerable<LoadedAssembly> assemblies = assembly is not null ? [assembly] : _workspace.Assemblies;

		var results = new List<Dictionary<string, object?>>();
		foreach (var asm in assemblies)
		{
			foreach (var type in asm.Module.GetTypes())
			{
				foreach (var method in type.Methods)
				{
					foreach (var (index, ilOffset, opcode, isInt, longVal, dblVal) in EnumerateNumericConstants(method))
					{
						bool hit;
						if (intQuery)
						{
							if (!isInt)
							{
								hit = false;
							}
							else if (longVal == longTarget)
							{
								hit = true;
							}
							else
							{
								hit = longTarget >= 0 && longTarget <= uint.MaxValue &&
									opcode.StartsWith("ldc.i4", StringComparison.Ordinal) &&
									(longVal & 0xFFFFFFFFL) == longTarget;
							}
						}
						else
						{
							hit = !isInt && (dblVal == dblTarget || (float)dblVal == (float)dblTarget);
						}
						if (!hit)
							continue;
						results.Add(new Dictionary<string, object?>
						{
							["value"] = isInt ? (object)longVal : dblVal,
							["opcode"] = opcode,
							["assembly"] = GetModuleAssemblyName(method.Module, asm.Name),
							["type"] = type.FullName,
							["method"] = method.Name?.String ?? "",
							["method_token"] = method.MDToken.Raw,
							["signature"] = method.FullName,
							["il_index"] = index,
							["il_offset"] = (int)ilOffset,
						});
					}
				}
			}
		}
		return CreatePaginatedResponse(results, offset, pageSize);
	}

	private static (bool IntQuery, long LongTarget, double DoubleTarget) ParseConstantQuery(JsonNode node)
	{
		if (node is JsonValue value)
		{
			if (value.TryGetValue<long>(out var l))
				return (true, l, l);
			if (value.TryGetValue<int>(out var i))
				return (true, i, i);
			if (value.TryGetValue<double>(out var d))
				return (false, 0L, d);
			if (value.TryGetValue<decimal>(out var dec))
				return decimal.Truncate(dec) == dec ? (true, (long)dec, (double)dec) : (false, 0L, (double)dec);
			if (value.TryGetValue<string>(out var s))
				return ParseConstantString(s);
		}
		throw new McpToolException("value must be a number (integer or floating point).");
	}

	private static (bool IntQuery, long LongTarget, double DoubleTarget) ParseConstantString(string? s)
	{
		s = (s ?? "").Trim();
		if (s.Length == 0)
			throw new McpToolException("value must not be empty.");
		if (long.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var l))
			return (true, l, l);
		if (double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var d))
			return (false, 0L, d);
		throw new McpToolException(
			$"could not parse value '{s}' as a number (use a decimal integer, or a number with a '.' for floats).");
	}

	private static IEnumerable<(int Index, uint Offset, string Opcode, bool IsInt, long LongVal, double DoubleVal)> EnumerateNumericConstants(MethodDef method)
	{
		if (!method.HasBody || method.Body is null)
			return Array.Empty<(int, uint, string, bool, long, double)>();
		IList<Instruction> instructions;
		try
		{
			var body = method.Body;
			body.UpdateInstructionOffsets();
			instructions = body.Instructions;
		}
		catch
		{
			return Array.Empty<(int, uint, string, bool, long, double)>();
		}

		var found = new List<(int, uint, string, bool, long, double)>();
		for (var i = 0; i < instructions.Count; i++)
		{
			var ins = instructions[i];
			if (ins.IsLdcI4())
			{
				long v = ins.GetLdcI4Value();
				found.Add((i, ins.Offset, ins.OpCode.Name, true, v, v));
			}
			else if (ins.OpCode.Code == Code.Ldc_I8 && ins.Operand is long l)
			{
				found.Add((i, ins.Offset, ins.OpCode.Name, true, l, l));
			}
			else if (ins.OpCode.Code == Code.Ldc_R4 && ins.Operand is float f)
			{
				found.Add((i, ins.Offset, ins.OpCode.Name, false, 0, f));
			}
			else if (ins.OpCode.Code == Code.Ldc_R8 && ins.Operand is double d)
			{
				found.Add((i, ins.Offset, ins.OpCode.Name, false, 0, d));
			}
		}
		return found;
	}
}
