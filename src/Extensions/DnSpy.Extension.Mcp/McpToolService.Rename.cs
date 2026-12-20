using System.Globalization;
using System.Text.Json.Nodes;
using dnlib.DotNet;
using DnSpy.Core;

namespace DnSpy.Extension.Mcp;

public sealed partial class McpToolService
{
	private static readonly HashSet<string> RenameSymbolKinds = new(StringComparer.Ordinal)
	{
		"type", "class", "enum", "interface", "struct", "delegate",
		"method", "field", "enum_member", "enum_members",
		"property", "event", "parameter", "generic_parameter",
	};

	private string RenameSymbolByToken(JsonObject args)
	{
		var targetKind = (GetOptionalSpecString(args, "target_kind") ?? "").Trim().ToLowerInvariant();
		if (targetKind.Length == 0)
			throw new McpToolException(
				"target_kind is required (type/class/enum/interface/struct/delegate/method/field/" +
				"enum_member/enum_members/property/event/parameter/generic_parameter).");
		if (targetKind == "param") targetKind = "parameter";
		else if (targetKind == "generic_param") targetKind = "generic_parameter";
		if (!RenameSymbolKinds.Contains(targetKind))
			throw new McpToolException(
				$"Unsupported target_kind '{targetKind}'. Supported values: " +
				string.Join(", ", RenameSymbolKinds.OrderBy(k => k, StringComparer.Ordinal)));

		var token = GetRequiredUInt(args, "token");
		var assembly = ResolveOptionalAssembly(args);
		if (targetKind == "enum_members")
			return RenameEnumMembersByToken(args, token, assembly);
		if (targetKind == "method")
			return RenameMethodByToken(args, token, assembly);
		var newName = GetRequiredSpecString(args, "new_name").Trim();
		if (newName.IndexOf('\0') >= 0)
			throw new McpToolException("new_name cannot contain a NUL character.");

		return targetKind switch
		{
			"type" or "class" or "enum" or "interface" or "struct" or "delegate" =>
				RenameTypeByToken(token, targetKind, newName, assembly),
			"field" => RenameFieldByToken(token, newName, assembly, requireEnumMember: false),
			"enum_member" => RenameFieldByToken(token, newName, assembly, requireEnumMember: true),
			"property" => RenamePropertyByToken(token, newName, assembly),
			"event" => RenameEventByToken(token, newName, assembly),
			"parameter" => RenameParameterByToken(token, newName, assembly),
			"generic_parameter" => RenameGenericParameterByToken(token, newName, assembly),
			_ => throw new McpToolException($"Unsupported target_kind '{targetKind}'."),
		};
	}

	private static void RequireTokenTable(uint token, uint expectedPrefix, string tableName)
	{
		if ((token & 0xFF000000U) != expectedPrefix)
			throw new McpToolException(
				$"Token 0x{token:X8} is not a {tableName} token (expected table prefix 0x{expectedPrefix >> 24:X2}).");
	}

	private IEnumerable<(LoadedAssembly Assembly, ModuleDef Module)> RenameModules(LoadedAssembly? assembly)
	{
		if (assembly is not null)
			return [(assembly, (ModuleDef)assembly.Module)];
		var all = _workspace.Assemblies;
		if (all.Count == 0)
			throw new McpToolException("No assemblies loaded. Load one with open_files or load_assembly first.");
		return all.Select(a => (a, (ModuleDef)a.Module));
	}

	private (LoadedAssembly Assembly, ModuleDef Module, T Def) ResolveDefinitionByToken<T>(
		LoadedAssembly? assembly,
		uint token,
		string description,
		Func<ModuleDef, IEnumerable<T>> selector)
		where T : class, IMDTokenProvider
	{
		var hits = new List<(LoadedAssembly Assembly, ModuleDef Module, T Def)>();
		foreach (var (asm, module) in RenameModules(assembly))
		{
			foreach (var def in selector(module))
			{
				if (def.MDToken.Raw == token)
					hits.Add((asm, module, def));
			}
		}
		if (hits.Count == 0)
			throw new McpToolException(
				$"No {description} with metadata token 0x{token:X8} in {(assembly?.Name ?? "any loaded assembly")}. " +
				"Pass assembly_name if the token came from a specific module.");
		if (hits.Count > 1)
			throw new McpToolException(
				$"Metadata token 0x{token:X8} is ambiguous across {hits.Count} modules " +
				$"({string.Join(", ", hits.Select(h => h.Module.Assembly?.Name?.String ?? h.Module.Name?.String ?? "?"))}). " +
				"Pass assembly_name to disambiguate.");
		return hits[0];
	}

	private static string GetTypeSymbolKind(TypeDef type)
	{
		if (type.IsEnum) return "enum";
		if (type.IsInterface) return "interface";
		if (type.IsValueType) return "struct";
		var baseType = type.BaseType?.FullName;
		if (baseType is "System.MulticastDelegate" or "System.Delegate")
			return "delegate";
		return "class";
	}

	private static string GetTypeFullName(TypeDef type)
	{
		var parts = new List<string>();
		var current = type;
		while (current is not null)
		{
			parts.Add(current.Name?.String ?? "");
			current = current.DeclaringType;
		}
		parts.Reverse();
		var ns = type.Namespace?.String ?? "";
		var joined = string.Join("/", parts);
		return ns.Length == 0 ? joined : ns + "." + joined;
	}

	private string RenameTypeByToken(uint token, string requestedKind, string newName, LoadedAssembly? assembly)
	{
		RequireTokenTable(token, 0x02000000U, "TypeDef");
		var (loaded, module, type) = ResolveDefinitionByToken(assembly, token, "type", m => m.GetTypes());
		if (type.IsGlobalModuleType)
			throw new McpToolException("The special <Module> type cannot be renamed.");
		var actualKind = GetTypeSymbolKind(type);
		if (requestedKind != "type" && requestedKind != actualKind)
			throw new McpToolException($"target_kind '{requestedKind}' does not match {type.FullName}, which is a {actualKind}.");

		var oldName = type.Name?.String ?? "";
		var oldFullName = type.FullName;
		if (string.Equals(oldName, newName, StringComparison.Ordinal))
			return SymbolRenameResult(module, token, actualKind, type.FullName, oldName, newName, 0, false, oldFullName, oldFullName);

		var tick = oldName.IndexOf('`');
		if (tick >= 0 && !newName.Contains('`'))
			newName += oldName[tick..];
		var duplicate = type.DeclaringType is not null
			? type.DeclaringType.NestedTypes.Any(t => t != type && t.Name?.String == newName)
			: module.Types.Any(t => t != type && (t.Namespace?.String ?? "") == (type.Namespace?.String ?? "") && t.Name?.String == newName);
		if (duplicate)
			throw new McpToolException($"A sibling type named '{newName}' already exists in {(type.DeclaringType?.FullName ?? type.Namespace?.String ?? "")}.");

		var oldUtf8 = type.Name;
		var oldFullNameForRefs = type.FullName;
		var refs = module.GetTypeRefs()
			.Where(r => string.Equals(r.FullName, oldFullNameForRefs, StringComparison.Ordinal))
			.ToList();
		var oldRefNames = refs.Select(r => r.Name).ToList();
		type.Name = new UTF8String(newName);
		foreach (var r in refs)
			r.Name = new UTF8String(newName);
		var newFullName = oldFullNameForRefs.EndsWith(oldName, StringComparison.Ordinal)
			? oldFullNameForRefs[..^oldName.Length] + newName
			: newName;
		try
		{
			CommitModuleEdits(loaded);
		}
		catch
		{
			type.Name = oldUtf8;
			for (var i = 0; i < refs.Count; i++)
				refs[i].Name = oldRefNames[i];
			throw;
		}
		module = loaded.Module;
		return SymbolRenameResult(module, token, actualKind, newFullName, oldName, newName, refs.Count, true, oldFullName, newFullName);
	}

	private string RenameFieldByToken(uint token, string newName, LoadedAssembly? assembly, bool requireEnumMember)
	{
		RequireTokenTable(token, 0x04000000U, "FieldDef");
		var (loaded, module, field) = ResolveDefinitionByToken(assembly, token, "field",
			m => m.GetTypes().SelectMany(t => t.Fields));
		var declaringType = field.DeclaringType;
		var isEnumMember = declaringType.IsEnum && field.IsStatic && field.IsLiteral;
		if (requireEnumMember && !isEnumMember)
			throw new McpToolException($"Field {field.FullName} (0x{token:X8}) is not a literal enum member.");
		if (declaringType.IsEnum && field.Name?.String == "value__")
			throw new McpToolException("The enum backing field 'value__' cannot be renamed.");
		if (newName == "value__" && declaringType.IsEnum)
			throw new McpToolException("'value__' is reserved for the enum's backing field.");

		var oldName = field.Name?.String ?? "";
		var oldFullName = field.FullName;
		var targetKind = isEnumMember ? "enum_member" : "field";
		if (string.Equals(oldName, newName, StringComparison.Ordinal))
			return SymbolRenameResult(module, token, targetKind, declaringType.FullName, oldName, newName, 0, false, oldFullName, oldFullName);

		var duplicate = declaringType.Fields.FirstOrDefault(f => f != field && f.Name?.String == newName);
		if (duplicate is not null)
			throw new McpToolException($"Field {declaringType.FullName} already contains '{newName}' (0x{duplicate.MDToken.Raw:X8}).");

		var oldUtf8 = field.Name;
		var owner = declaringType.FullName;
		var oldFullNameForResult = oldFullName;
		var newFullName = oldFullName.EndsWith(oldName, StringComparison.Ordinal) ? oldFullName[..^oldName.Length] + newName : newName;
		var memberRefs = FindFieldMemberRefs(module, field).ToList();
		var oldRefNames = memberRefs.Select(r => r.Name).ToList();
		field.Name = new UTF8String(newName);
		foreach (var r in memberRefs)
			r.Name = new UTF8String(newName);
		try
		{
			CommitModuleEdits(loaded);
		}
		catch
		{
			field.Name = oldUtf8;
			for (var i = 0; i < memberRefs.Count; i++)
				memberRefs[i].Name = oldRefNames[i];
			throw;
		}
		module = loaded.Module;
		return SymbolRenameResult(module, token, targetKind, owner, oldName, newName,
			memberRefs.Count, true, oldFullNameForResult, newFullName);
	}

	private static IEnumerable<MemberRef> FindFieldMemberRefs(ModuleDef module, FieldDef field)
	{
		var typeFullName = field.DeclaringType?.FullName;
		var name = field.Name?.String;
		foreach (var mr in module.GetMemberRefs())
		{
			if (!mr.IsFieldRef)
				continue;
			if (mr.Name?.String != name)
				continue;
			if (mr.DeclaringType is not null && string.Equals(mr.DeclaringType.FullName, typeFullName, StringComparison.Ordinal))
				yield return mr;
		}
		foreach (var type in module.GetTypes())
		{
			foreach (var method in type.Methods)
			{
				if (!method.HasBody)
					continue;
				foreach (var ins in method.Body.Instructions)
				{
					if (ins.Operand is MemberRef mr && mr.IsFieldRef &&
						mr.Name?.String == name &&
						mr.DeclaringType is not null &&
						string.Equals(mr.DeclaringType.FullName, typeFullName, StringComparison.Ordinal))
						yield return mr;
				}
			}
		}
	}

	private static IEnumerable<MemberRef> FindMethodMemberRefs(ModuleDef module, MethodDef method)
	{
		var typeFullName = method.DeclaringType?.FullName;
		var name = method.Name?.String;
		foreach (var mr in module.GetMemberRefs())
		{
			if (!mr.IsMethodRef)
				continue;
			if (mr.Name?.String != name)
				continue;
			if (mr.DeclaringType is not null && string.Equals(mr.DeclaringType.FullName, typeFullName, StringComparison.Ordinal))
				yield return mr;
		}
	}

	private string RenameMethodByToken(JsonObject args, uint token, LoadedAssembly? assembly)
	{
		RequireTokenTable(token, 0x06000000U, "MethodDef");
		var newName = GetRequiredSpecString(args, "new_name").Trim();
		if (newName.IndexOf('\0') >= 0)
			throw new McpToolException("new_name cannot contain a NUL character.");
		var (loaded, module, method) = ResolveDefinitionByToken(assembly, token, "method",
			m => m.GetTypes().SelectMany(t => t.Methods));
		if (method.IsConstructor)
			throw new McpToolException($"Constructor {method.FullName} cannot be renamed; .ctor and .cctor names are reserved by the CLR.");
		if (method.Name?.String == "value__")
			throw new McpToolException("Cannot rename compiler-special method 'value__'.");

		var oldName = method.Name?.String ?? "";
		var oldFullName = method.FullName;
		if (string.Equals(oldName, newName, StringComparison.Ordinal))
			return SymbolRenameResult(module, token, "method", method.DeclaringType?.FullName ?? "", oldName, newName, 0, false, oldFullName, oldFullName);

		var comparer = new SigComparer();
		var duplicate = method.DeclaringType.Methods.FirstOrDefault(m =>
			m != method && m.Name?.String == newName && comparer.Equals(m.MethodSig, method.MethodSig));
		if (duplicate is not null)
			throw new McpToolException(
				$"Method {method.DeclaringType.FullName} already contains '{newName}' with the same signature (0x{duplicate.MDToken.Raw:X8}).");

		var oldUtf8 = method.Name;
		var owner = method.DeclaringType?.FullName ?? "";
		var newFullName = oldFullName.EndsWith(oldName, StringComparison.Ordinal) ? oldFullName[..^oldName.Length] + newName : newName;
		var memberRefs = FindMethodMemberRefs(module, method).ToList();
		var oldRefNames = memberRefs.Select(r => r.Name).ToList();
		method.Name = new UTF8String(newName);
		foreach (var r in memberRefs)
			r.Name = new UTF8String(newName);
		try
		{
			CommitModuleEdits(loaded);
		}
		catch
		{
			method.Name = oldUtf8;
			for (var i = 0; i < memberRefs.Count; i++)
				memberRefs[i].Name = oldRefNames[i];
			throw;
		}
		module = loaded.Module;
		return SymbolRenameResult(module, token, "method", owner, oldName, newName,
			memberRefs.Count, true, oldFullName, newFullName,
			"MemberRef rows in this module matching the old method name were updated too.");
	}

	private string RenamePropertyByToken(uint token, string newName, LoadedAssembly? assembly)
	{
		RequireTokenTable(token, 0x17000000U, "Property");
		var (loaded, module, property) = ResolveDefinitionByToken(assembly, token, "property",
			m => m.GetTypes().SelectMany(t => t.Properties));
		var oldName = property.Name?.String ?? "";
		var oldFullName = property.FullName;
		if (oldName == newName)
			return SymbolRenameResult(module, token, "property", property.DeclaringType?.FullName ?? "", oldName, newName, 0, false, oldFullName, oldFullName);
		var duplicate = property.DeclaringType?.Properties.FirstOrDefault(p => p != property && p.Name?.String == newName);
		if (duplicate is not null)
			throw new McpToolException($"Property {property.DeclaringType?.FullName} already contains '{newName}' (0x{duplicate.MDToken.Raw:X8}).");
		var owner = property.DeclaringType?.FullName ?? "";
		var newFullName = oldFullName.EndsWith(oldName, StringComparison.Ordinal) ? oldFullName[..^oldName.Length] + newName : newName;
		property.Name = new UTF8String(newName);
		CommitModuleEdits(loaded);
		module = loaded.Module;
		return SymbolRenameResult(module, token, "property", owner, oldName, newName, 0, true, oldFullName, newFullName,
			"Accessor MethodDef names are unchanged; rename them separately by token if desired.");
	}

	private string RenameEventByToken(uint token, string newName, LoadedAssembly? assembly)
	{
		RequireTokenTable(token, 0x14000000U, "Event");
		var (loaded, module, evt) = ResolveDefinitionByToken(assembly, token, "event",
			m => m.GetTypes().SelectMany(t => t.Events));
		var oldName = evt.Name?.String ?? "";
		var oldFullName = evt.FullName;
		if (oldName == newName)
			return SymbolRenameResult(module, token, "event", evt.DeclaringType?.FullName ?? "", oldName, newName, 0, false, oldFullName, oldFullName);
		var duplicate = evt.DeclaringType?.Events.FirstOrDefault(e => e != evt && e.Name?.String == newName);
		if (duplicate is not null)
			throw new McpToolException($"Event {evt.DeclaringType?.FullName} already contains '{newName}' (0x{duplicate.MDToken.Raw:X8}).");
		var owner = evt.DeclaringType?.FullName ?? "";
		var newFullName = oldFullName.EndsWith(oldName, StringComparison.Ordinal) ? oldFullName[..^oldName.Length] + newName : newName;
		evt.Name = new UTF8String(newName);
		CommitModuleEdits(loaded);
		module = loaded.Module;
		return SymbolRenameResult(module, token, "event", owner, oldName, newName, 0, true, oldFullName, newFullName,
			"Event accessor MethodDef names are unchanged; rename them separately by token if desired.");
	}

	private string RenameParameterByToken(uint token, string newName, LoadedAssembly? assembly)
	{
		RequireTokenTable(token, 0x08000000U, "Param");
		var (loaded, module, parameter) = ResolveDefinitionByToken(assembly, token, "parameter",
			m => m.GetTypes().SelectMany(t => t.Methods).SelectMany(method => method.ParamDefs));
		var method = parameter.DeclaringMethod ?? throw new McpToolException($"Parameter 0x{token:X8} has no declaring method.");
		if (parameter.Sequence == 0)
			throw new McpToolException("The return-parameter metadata row (sequence 0) cannot be renamed.");
		var oldName = parameter.Name?.String ?? "";
		if (oldName == newName)
			return SymbolRenameResult(module, token, "parameter", method.FullName, oldName, newName, 0, false);
		var duplicate = method.ParamDefs.FirstOrDefault(p => p != parameter && p.Sequence != 0 && p.Name?.String == newName);
		if (duplicate is not null)
			throw new McpToolException($"Method {method.FullName} already contains a parameter named '{newName}' (0x{duplicate.MDToken.Raw:X8}).");
		var owner = method.FullName;
		parameter.Name = new UTF8String(newName);
		CommitModuleEdits(loaded);
		module = loaded.Module;
		return SymbolRenameResult(module, token, "parameter", owner, oldName, newName, 0, true);
	}

	private string RenameGenericParameterByToken(uint token, string newName, LoadedAssembly? assembly)
	{
		RequireTokenTable(token, 0x2A000000U, "GenericParam");
		var (loaded, module, genericParameter) = ResolveDefinitionByToken(assembly, token, "generic parameter",
			m => m.GetTypes().SelectMany(t => t.GenericParameters.Concat(t.Methods.SelectMany(method => method.GenericParameters))));
		var owner = genericParameter.Owner ?? throw new McpToolException($"Generic parameter 0x{token:X8} has no owner.");
		string ownerName;
		IEnumerable<GenericParam> siblings;
		if (owner is TypeDef typeOwner)
		{
			ownerName = typeOwner.FullName;
			siblings = typeOwner.GenericParameters;
		}
		else if (owner is MethodDef methodOwner)
		{
			ownerName = methodOwner.FullName;
			siblings = methodOwner.GenericParameters;
		}
		else
		{
			ownerName = owner.ToString() ?? "<unknown>";
			siblings = [];
		}
		var oldName = genericParameter.Name?.String ?? "";
		if (oldName == newName)
			return SymbolRenameResult(module, token, "generic_parameter", ownerName, oldName, newName, 0, false);
		var duplicate = siblings.FirstOrDefault(p => p != genericParameter && p.Name?.String == newName);
		if (duplicate is not null)
			throw new McpToolException($"{ownerName} already contains a generic parameter named '{newName}' (0x{duplicate.MDToken.Raw:X8}).");
		genericParameter.Name = new UTF8String(newName);
		CommitModuleEdits(loaded);
		module = loaded.Module;
		return SymbolRenameResult(module, token, "generic_parameter", ownerName, oldName, newName, 0, true);
	}

	private string RenameEnumMembersByToken(JsonObject args, uint token, LoadedAssembly? assembly)
	{
		RequireTokenTable(token, 0x02000000U, "TypeDef");
		var (loaded, module, type) = ResolveDefinitionByToken(assembly, token, "enum type", m => m.GetTypes());
		if (!type.IsEnum)
			throw new McpToolException($"Type {type.FullName} (0x{token:X8}) is not an enum.");

		if (!args.TryGetPropertyValue("members", out var membersNode) || membersNode is not JsonArray array || array.Count == 0)
			throw new McpToolException("members is required and must be a non-empty array with name and value pairs.");
		var requests = new List<(string Name, decimal Value)>();
		foreach (var item in array)
		{
			if (item is not JsonObject obj)
				throw new McpToolException("each members item must be an object with name and value.");
			var name = GetOptionalSpecString(obj, "name")?.Trim()
				?? throw new McpToolException("each members item requires a string name.");
			if (name == "value__")
				throw new McpToolException("'value__' is reserved for the enum's backing field.");
			if (name.IndexOf('\0') >= 0)
				throw new McpToolException("enum member name cannot contain a NUL character.");
			if (!obj.TryGetPropertyValue("value", out var valueNode) || valueNode is null)
				throw new McpToolException("each members item requires an integral value.");
			requests.Add((name, ParseEnumValueNode(valueNode)));
		}
		if (requests.Select(r => r.Name).Distinct(StringComparer.Ordinal).Count() != requests.Count)
			throw new McpToolException("members contains duplicate names.");
		if (requests.Select(r => r.Value).Distinct().Count() != requests.Count)
			throw new McpToolException("members contains duplicate values; aliases cannot be mapped by value alone.");

		var literalFields = type.Fields
			.Where(f => f.IsStatic && f.IsLiteral && f.HasConstant && f.Constant?.Value is not null)
			.ToList();
		if (literalFields.Count == 0)
			throw new McpToolException($"Enum {type.FullName} has no literal fields.");
		if (literalFields.Count != requests.Count)
			throw new McpToolException(
				$"members must describe every literal in {type.FullName}: expected {literalFields.Count}, got {requests.Count}.");

		var fieldsByValue = new Dictionary<decimal, List<FieldDef>>();
		foreach (var field in literalFields)
		{
			var value = Convert.ToDecimal(field.Constant!.Value, CultureInfo.InvariantCulture);
			if (!fieldsByValue.TryGetValue(value, out var list))
			{
				list = new List<FieldDef>();
				fieldsByValue[value] = list;
			}
			list.Add(field);
		}
		var alias = fieldsByValue.FirstOrDefault(p => p.Value.Count != 1);
		if (alias.Value is not null)
			throw new McpToolException($"Enum {type.FullName} has {alias.Value.Count} aliases for value {alias.Key}; value-only member mapping would be ambiguous.");
		var requestedValues = new HashSet<decimal>(requests.Select(r => r.Value));
		if (!requestedValues.SetEquals(fieldsByValue.Keys))
			throw new McpToolException(
				$"members values must exactly match the enum's existing values. Existing: {string.Join(", ", fieldsByValue.Keys.OrderBy(v => v))}; " +
				$"requested: {string.Join(", ", requestedValues.OrderBy(v => v))}.");

		var targetFields = requests.Select(r => fieldsByValue[r.Value][0]).ToHashSet();
		var requestedNames = new HashSet<string>(requests.Select(r => r.Name), StringComparer.Ordinal);
		var collision = type.Fields.FirstOrDefault(f => !targetFields.Contains(f) && requestedNames.Contains(f.Name?.String ?? ""));
		if (collision is not null)
			throw new McpToolException($"Cannot rename enum members: '{collision.Name}' is already used by a non-target field.");

		var edits = new List<(FieldDef Field, string OldName, string NewName, decimal Value, List<MemberRef> Refs)>();
		foreach (var (name, value) in requests)
		{
			var field = fieldsByValue[value][0];
			var refs = FindFieldMemberRefs(module, field).ToList();
			edits.Add((field, field.Name?.String ?? "", name, value, refs));
		}
		var oldNames = edits.Select(e => e.Field.Name).ToList();
		var oldRefNames = edits.Select(e => e.Refs.Select(r => r.Name).ToList()).ToList();
		var enumFullName = type.FullName;
		var fieldTokens = edits.Select(e => e.Field.MDToken.Raw).ToList();
		try
		{
			foreach (var edit in edits)
			{
				edit.Field.Name = new UTF8String(edit.NewName);
				foreach (var mr in edit.Refs)
					mr.Name = new UTF8String(edit.NewName);
			}
			CommitModuleEdits(loaded);
		}
		catch
		{
			for (var i = 0; i < edits.Count; i++)
			{
				edits[i].Field.Name = oldNames[i];
				for (var j = 0; j < edits[i].Refs.Count; j++)
					edits[i].Refs[j].Name = oldRefNames[i][j];
			}
			throw;
		}

		module = loaded.Module;
		var changedCount = edits.Count(e => e.OldName != e.NewName);
		var result = new Dictionary<string, object?>
		{
			["changed"] = changedCount != 0,
			["changed_count"] = changedCount,
			["assembly"] = module.Assembly?.Name?.String ?? module.Name?.String ?? "Unknown",
			["module"] = module.Name?.String ?? "",
			["enum_token"] = token,
			["enum_token_hex"] = $"0x{token:X8}",
			["enum_full_name"] = enumFullName,
			["updated_member_references"] = edits.Sum(e => e.Refs.Count),
			["members"] = edits.Select((e, idx) => new Dictionary<string, object?>
			{
				["field_token"] = fieldTokens[idx],
				["field_token_hex"] = $"0x{fieldTokens[idx]:X8}",
				["value"] = e.Value,
				["old_name"] = e.OldName,
				["new_name"] = e.NewName,
				["changed"] = e.OldName != e.NewName,
				["updated_member_references"] = e.Refs.Count,
			}).ToList(),
			["note"] = changedCount != 0
				? "Renamed in the in-memory metadata. Call save_assembly to persist the change. There is no revert for renames — rename back to the old names to undo."
				: "All requested names already match; no metadata names changed.",
		};
		return SerializePretty(result);
	}

	private static decimal ParseEnumValueNode(JsonNode node)
	{
		if (node is JsonValue value)
		{
			if (value.TryGetValue<long>(out var l))
				return l;
			if (value.TryGetValue<int>(out var i))
				return i;
			if (value.TryGetValue<decimal>(out var dec) && decimal.Truncate(dec) == dec)
				return dec;
			if (value.TryGetValue<string>(out var s) &&
				decimal.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
				return parsed;
		}
		throw new McpToolException("enum member value must be a decimal integer or numeric string.");
	}

	private static string SymbolRenameResult(
		ModuleDef module,
		uint token,
		string targetKind,
		string owner,
		string oldName,
		string newName,
		int updatedMemberReferences,
		bool changed,
		string? oldFullName = null,
		string? newFullName = null,
		string? extraNote = null)
	{
		var note = changed
			? "Renamed in the in-memory metadata. Call save_assembly to persist the change. There is no revert for renames — rename back to the old name to undo. Only references inside this module are updated; other loaded assemblies that reference the old name are NOT rewritten and will no longer bind once this one is saved."
			: "The requested name already matches the current metadata name; no change was made.";
		if (!string.IsNullOrEmpty(extraNote))
			note += " " + extraNote;
		var result = new Dictionary<string, object?>
		{
			["changed"] = changed,
			["assembly"] = module.Assembly?.Name?.String ?? module.Name?.String ?? "Unknown",
			["module"] = module.Name?.String ?? "",
			["target_kind"] = targetKind,
			["token"] = token,
			["token_hex"] = $"0x{token:X8}",
			["owner"] = owner,
			["old_name"] = oldName,
			["new_name"] = newName,
			["updated_member_references"] = updatedMemberReferences,
			["note"] = note,
		};
		if (oldFullName is not null) result["old_full_name"] = oldFullName;
		if (newFullName is not null) result["new_full_name"] = newFullName;
		return SerializePretty(result);
	}
}
