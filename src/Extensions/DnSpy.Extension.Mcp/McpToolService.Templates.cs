using System.Text;
using System.Text.Json.Nodes;
using dnlib.DotNet;

namespace DnSpy.Extension.Mcp;

public sealed partial class McpToolService
{
	private string GenerateHarmonyPatch(JsonObject args)
	{
		var assembly = ResolveAssemblyByArgs(args);
		var type = FindTypeInAssembly(assembly, GetTypeSpec(args));
		var method = ResolveMethodForArgs(args, assembly, type);
		var patchType = (GetOptionalSpecString(args, "patch_type") ?? "postfix").Trim().ToLowerInvariant();
		if (patchType is not ("postfix" or "prefix" or "transpiler"))
			throw new McpToolException($"unknown patch_type '{patchType}' (expected postfix, prefix, or transpiler)");

		var sb = new StringBuilder();
		sb.AppendLine($"// Harmony {patchType} patch for {DescribeSignature(method)}");
		sb.AppendLine("// Drop this class into your BepInEx plugin; harmony.PatchAll() in Awake() applies it.");
		sb.AppendLine("// Non-primitive parameter types are fully qualified so it compiles without extra usings.");
		sb.AppendLine("using HarmonyLib;");
		sb.AppendLine("using System;");
		if (patchType == "transpiler")
		{
			sb.AppendLine("using System.Collections.Generic;");
			sb.AppendLine("using System.Reflection.Emit;");
		}
		sb.AppendLine();
		sb.Append(BuildHarmonyPatchClass(method, patchType));
		return sb.ToString();
	}

	private string GenerateBepInExPlugin(JsonObject args)
	{
		var pluginName = GetRequiredSpecString(args, "plugin_name");
		var pluginGuid = GetRequiredSpecString(args, "plugin_guid");
		var targetAssembly = GetRequiredSpecString(args, "target_assembly");

		var hooksNode = GetOptionalNode(args, "hooks") as JsonArray;
		var hooks = hooksNode?.OfType<JsonObject>().ToList() ?? new List<JsonObject>();
		var anyTranspiler = hooks.Any(h =>
			string.Equals(GetOptionalSpecString(h, "patch_type"), "transpiler", StringComparison.OrdinalIgnoreCase));

		var sb = new StringBuilder();
		sb.AppendLine("using BepInEx;");
		sb.AppendLine("using BepInEx.Logging;");
		sb.AppendLine("using HarmonyLib;");
		sb.AppendLine("using System;");
		if (anyTranspiler)
		{
			sb.AppendLine("using System.Collections.Generic;");
			sb.AppendLine("using System.Reflection.Emit;");
		}
		sb.AppendLine();
		sb.AppendLine($"namespace {pluginName}");
		sb.AppendLine("{");
		sb.AppendLine($"    [BepInPlugin(\"{pluginGuid}\", \"{pluginName}\", \"1.0.0\")]");
		sb.AppendLine($"    public class {pluginName}Plugin : BaseUnityPlugin");
		sb.AppendLine("    {");
		sb.AppendLine("        private static ManualLogSource Log;");
		sb.AppendLine("        private Harmony harmony;");
		sb.AppendLine();
		sb.AppendLine("        private void Awake()");
		sb.AppendLine("        {");
		sb.AppendLine("            Log = Logger;");
		sb.AppendLine($"            Log.LogInfo(\"{pluginName} is loading...\");");
		sb.AppendLine();
		sb.AppendLine($"            harmony = new Harmony(\"{pluginGuid}\");");
		sb.AppendLine("            harmony.PatchAll();");
		sb.AppendLine();
		sb.AppendLine($"            Log.LogInfo(\"{pluginName} loaded successfully!\");");
		sb.AppendLine("        }");
		sb.AppendLine();
		sb.AppendLine("        private void OnDestroy()");
		sb.AppendLine("        {");
		sb.AppendLine("            harmony?.UnpatchSelf();");
		sb.AppendLine("        }");
		sb.AppendLine("    }");

		if (hooks.Count > 0)
		{
			var hookAssembly = ResolveAssembly(new JsonObject { ["assembly"] = targetAssembly });
			foreach (var hook in hooks)
			{
				var typeName = GetOptionalSpecString(hook, "type_name");
				var methodName = GetOptionalSpecString(hook, "method_name");
				if (typeName is null || methodName is null)
					continue;
				var patchType = (GetOptionalSpecString(hook, "patch_type") ?? "postfix").Trim().ToLowerInvariant();
				if (patchType is not ("postfix" or "prefix" or "transpiler"))
					patchType = "postfix";

				sb.AppendLine();
				MethodDef? hookMethod = null;
				var hookType = McpTargetResolver.TryResolveType(hookAssembly, typeName);
				if (hookType is null)
				{
					sb.AppendLine($"    // Type not found in {targetAssembly}: {typeName}");
				}
				else
				{
					try
					{
						hookMethod = ResolveMethodForArgs(hook, hookAssembly, hookType);
					}
					catch (McpToolException ex)
					{
						sb.AppendLine($"    // Could not uniquely resolve {typeName}::{methodName}: {ex.Message}");
						sb.AppendLine("    // Use generate_harmony_patch with parameter_types/method_token for an exact patch.");
					}
				}

				if (hookMethod is not null)
				{
					foreach (var line in BuildHarmonyPatchClass(hookMethod, patchType).TrimEnd('\n', '\r').Split('\n'))
						sb.AppendLine(line.Length == 0 ? string.Empty : "    " + line.TrimEnd('\r'));
				}
				else
				{
					var cleanType = typeName.Replace(".", "_").Replace("+", "_").Replace("/", "_");
					var cleanMethod = methodName.Replace(".", "_").Replace("+", "_").Replace("/", "_");
					sb.AppendLine($"    [HarmonyPatch(typeof({typeName}), \"{methodName}\")]");
					sb.AppendLine($"    internal static class {cleanType}_{cleanMethod}_Patch");
					sb.AppendLine("    {");
					sb.AppendLine("        static void Postfix() { /* fill in — could not read the signature */ }");
					sb.AppendLine("    }");
				}
			}
		}

		sb.AppendLine("}");
		return sb.ToString();
	}

	private static string BuildHarmonyPatchClass(MethodDef method, string patchType)
	{
		var declType = method.DeclaringType;
		var declCs = CSharpTypeName(declType.ToTypeSig());
		var isCtor = method.Name == ".ctor" || method.Name == ".cctor";
		var isInstance = !method.IsStatic && !isCtor;
		var ret = method.ReturnType;
		var hasReturn = ret is not null && ret.ElementType != ElementType.Void;

		var pars = method.Parameters.Where(p => p.IsNormalMethodParameter).ToList();
		var paramInfos = new List<(string Type, string Name, bool ByRef)>();
		for (var i = 0; i < pars.Count; i++)
		{
			var parameter = pars[i];
			var sig = parameter.Type;
			var byRef = sig is not null && sig.ElementType == ElementType.ByRef;
			var elemSig = byRef ? sig!.Next : sig;
			var name = string.IsNullOrEmpty(parameter.Name) ? $"__{i}" : parameter.Name;
			paramInfos.Add((CSharpTypeName(elemSig), name, byRef));
		}

		var overloaded = declType.Methods.Count(m => m.Name == method.Name) > 1;
		var sb = new StringBuilder();

		if (isCtor)
			sb.AppendLine($"[HarmonyPatch(typeof({declCs}), MethodType.Constructor)]");
		else if (overloaded)
		{
			var typeArray = string.Join(", ", paramInfos.Select(p => p.ByRef
				? $"typeof({p.Type}).MakeByRefType()"
				: $"typeof({p.Type})"));
			sb.AppendLine($"[HarmonyPatch(typeof({declCs}), \"{method.Name}\", new Type[] {{ {typeArray} }})]");
		}
		else
		{
			sb.AppendLine($"[HarmonyPatch(typeof({declCs}), \"{method.Name}\")]");
		}

		var className = MakePatchClassName(method);
		sb.AppendLine($"internal static class {className}");
		sb.AppendLine("{");

		if (patchType == "transpiler")
		{
			sb.AppendLine("    static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)");
			sb.AppendLine("    {");
			sb.AppendLine("        foreach (var instr in instructions)");
			sb.AppendLine("        {");
			sb.AppendLine("            // Inspect / replace IL here; yield each instruction you want to keep.");
			sb.AppendLine("            yield return instr;");
			sb.AppendLine("        }");
			sb.AppendLine("    }");
		}
		else
		{
			var parameters = new List<string>();
			if (patchType == "postfix" && hasReturn)
				parameters.Add($"ref {CSharpTypeName(ret)} __result");
			if (isInstance)
				parameters.Add($"{declCs} __instance");
			foreach (var p in paramInfos)
				parameters.Add($"{p.Type} {p.Name}");

			if (patchType == "prefix")
			{
				sb.AppendLine($"    static bool Prefix({string.Join(", ", parameters)})");
				sb.AppendLine("    {");
				sb.AppendLine("        // Runs before the original method.");
				sb.AppendLine("        // 'return false' to SKIP the original (and keep __result if you set it);");
				sb.AppendLine("        // add 'ref' before a parameter above to change what the original receives.");
				sb.AppendLine("        return true;");
				sb.AppendLine("    }");
			}
			else
			{
				sb.AppendLine($"    static void Postfix({string.Join(", ", parameters)})");
				sb.AppendLine("    {");
				if (hasReturn)
					sb.AppendLine("        // Runs after the original method. Modify __result to change the return value.");
				else
					sb.AppendLine("        // Runs after the original method.");
				sb.AppendLine("    }");
			}
		}

		sb.AppendLine("}");
		return sb.ToString();
	}

	private static string MakePatchClassName(MethodDef method)
	{
		var raw = $"{method.DeclaringType.Name}_{method.Name}_Patch";
		var cleaned = new StringBuilder();
		foreach (var ch in raw)
			cleaned.Append(char.IsLetterOrDigit(ch) || ch == '_' ? ch : '_');
		var s = cleaned.ToString();
		if (s.Length > 0 && char.IsDigit(s[0]))
			s = "_" + s;
		return s;
	}

	private static string CSharpTypeName(TypeSig? sig)
	{
		if (sig is null)
			return "object";
		return sig.ElementType switch
		{
			ElementType.Void => "void",
			ElementType.Boolean => "bool",
			ElementType.Char => "char",
			ElementType.I1 => "sbyte",
			ElementType.U1 => "byte",
			ElementType.I2 => "short",
			ElementType.U2 => "ushort",
			ElementType.I4 => "int",
			ElementType.U4 => "uint",
			ElementType.I8 => "long",
			ElementType.U8 => "ulong",
			ElementType.R4 => "float",
			ElementType.R8 => "double",
			ElementType.String => "string",
			ElementType.Object => "object",
			ElementType.I => "System.IntPtr",
			ElementType.U => "System.UIntPtr",
			ElementType.ByRef => CSharpTypeName(sig.Next),
			ElementType.Ptr => CSharpTypeName(sig.Next) + "*",
			ElementType.SZArray => CSharpTypeName(sig.Next) + "[]",
			ElementType.Array => CSharpTypeName(sig.Next) + "[" + new string(',', Math.Max(0, (int)((sig as ArraySig)?.Rank ?? 1) - 1)) + "]",
			ElementType.GenericInst => RenderGeneric((GenericInstSig)sig),
			ElementType.Var or ElementType.MVar => sig.TypeName,
			_ => CleanGenericTypeName(sig.ToTypeDefOrRef()?.FullName) ?? sig.TypeName,
		};
	}

	private static string RenderGeneric(GenericInstSig generic)
	{
		var openName = generic.GenericType?.TypeDefOrRef?.FullName;
		var args = generic.GenericArguments.Select(CSharpTypeName).ToList();
		if (CleanGenericTypeName(openName) == "System.Nullable" && args.Count == 1)
			return args[0] + "?";
		return RenderNestedGeneric(openName, args);
	}

	private static string CleanGenericTypeName(string? fullName)
	{
		if (string.IsNullOrEmpty(fullName))
			return "object";
		var segments = fullName!.Replace('/', '.').Split('.');
		for (var i = 0; i < segments.Length; i++)
		{
			var tick = segments[i].IndexOf('`');
			if (tick >= 0)
				segments[i] = segments[i][..tick];
		}
		return string.Join(".", segments);
	}

	private static string RenderNestedGeneric(string? openFullName, IList<string> args)
	{
		if (string.IsNullOrEmpty(openFullName))
			return "object";
		var segments = openFullName!.Replace('/', '.').Split('.');
		var parts = new List<string>(segments.Length);
		var index = 0;
		foreach (var segment in segments)
		{
			var tick = segment.IndexOf('`');
			if (tick < 0)
			{
				parts.Add(segment);
				continue;
			}
			var name = segment[..tick];
			var arity = int.TryParse(segment[(tick + 1)..], out var parsed) ? parsed : 0;
			if (arity > 0 && index < args.Count)
			{
				var take = args.Skip(index).Take(arity).ToList();
				index += arity;
				parts.Add($"{name}<{string.Join(", ", take)}>");
			}
			else
			{
				parts.Add(name);
			}
		}
		return string.Join(".", parts);
	}
}
