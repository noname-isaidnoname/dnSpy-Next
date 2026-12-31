using System.Globalization;
using System.Text.RegularExpressions;
using dnlib.DotNet;
using dnlib.DotNet.MD;
using DnSpy.App.Services;
using DnSpy.Core;

namespace DnSpy.App.ViewModels;

/// <summary>A parsed metadata token / table-row reference.</summary>
public readonly record struct ParsedMetadataToken(uint Token, Table Table, uint Rid, string TableName)
{
	public string TokenText => MetadataTokenParser.FormatToken(Token);
	public string TableRowText => $"{TableName} {Rid}";
}

/// <summary>Result of resolving a metadata token against a loaded module and workspace.</summary>
public sealed record MetadataTokenInfo(
	uint Token,
	Table Table,
	uint Rid,
	string TableName,
	string Description,
	bool IsDefinition,
	LoadedAssembly Assembly,
	AssemblyTreeNode? Node,
	string? FullName)
{
	public string TokenText => MetadataTokenParser.FormatToken(Token);
	public string TargetText => Node?.DisplayName ?? FullName ?? TableRowText;
	public string TableRowText => $"{TableName} {Rid}";
}

/// <summary>
/// Parses metadata tokens (hex or decimal) and table-row syntax ("TypeDef 6", "MethodDef 33",
/// "0x02 6", "0x02000006", "02000006") used by Go to MD Token and Go to MD Table Row.
/// </summary>
public static class MetadataTokenParser
{
	private static readonly Regex TableNameRowRegex = new(
		@"^\s*([A-Za-z_][A-Za-z0-9_]*)\s*[,\s]\s*(\d+)\s*$",
		RegexOptions.CultureInvariant);

	private static readonly Regex TableIdRowRegex = new(
		@"^\s*(0[xX][0-9A-Fa-f]{1,2}|[0-9A-Fa-f]{1,2})\s*[,\s]\s*(\d+)\s*$",
		RegexOptions.CultureInvariant);

	public static string FormatToken(uint token) => $"0x{token:X8}";

	public static bool IsKnownTable(Table table)
	{
		int value = (int)table;
		return value >= 0 && value <= (int)Table.GenericParamConstraint;
	}

	public static string GetTableDisplayName(Table table) => table switch
	{
		Table.Method => "MethodDef",
		Table.Field => "Field",
		Table.Param => "Param",
		Table.Assembly => "Assembly",
		Table.StandAloneSig => "StandAloneSig",
		_ => table.ToString(),
	};

	public static bool TryParseTableName(string? name, out Table table)
	{
		table = default;
		if (string.IsNullOrWhiteSpace(name))
			return false;
		string trimmed = name.Trim();
		switch (trimmed.ToLowerInvariant())
		{
			case "methoddef":
			case "method":
				table = Table.Method;
				return true;
			case "fielddef":
			case "field":
				table = Table.Field;
				return true;
			case "paramdef":
			case "param":
				table = Table.Param;
				return true;
			case "propertydef":
			case "property":
				table = Table.Property;
				return true;
			case "eventdef":
			case "event":
				table = Table.Event;
				return true;
			case "assemblydef":
			case "assembly":
				table = Table.Assembly;
				return true;
			case "moduledef":
			case "module":
				table = Table.Module;
				return true;
			case "standalonesig":
			case "standalone":
				table = Table.StandAloneSig;
				return true;
			case "methodspec":
				table = Table.MethodSpec;
				return true;
			case "typespec":
				table = Table.TypeSpec;
				return true;
			case "typeref":
				table = Table.TypeRef;
				return true;
			case "typedef":
			case "type":
				table = Table.TypeDef;
				return true;
			case "memberref":
				table = Table.MemberRef;
				return true;
		}
		if (Enum.TryParse<Table>(trimmed, ignoreCase: true, out var parsed) && IsKnownTable(parsed)) {
			table = parsed;
			return true;
		}
		return false;
	}

	/// <summary>Parses a metadata token as hex (<c>0x...</c>, 8-digit zero-prefixed or containing A-F) or decimal.</summary>
	public static bool TryParseToken(string? input, out uint token, out string error)
	{
		token = 0;
		error = "";
		string text = (input ?? "").Trim();
		if (text.Length == 0) {
			error = Localization.T("Enter a metadata token");
			return false;
		}
		bool parsed = false;
		if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) {
			string hex = text.Substring(2);
			parsed = hex.Length > 0 && uint.TryParse(hex, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out token);
		}
		else if (IsAllHex(text) && (ContainsHexLetter(text) || (text.Length == 8 && text[0] == '0'))) {
			parsed = uint.TryParse(text, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out token);
		}
		else {
			parsed = uint.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out token);
			if (!parsed && IsAllHex(text))
				parsed = uint.TryParse(text, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out token);
		}
		if (!parsed) {
			error = string.Format(Localization.T("Invalid token: {0}"), text);
			return false;
		}
		if (token == 0) {
			error = Localization.T("Invalid token: 0x00000000");
			return false;
		}
		var table = (Table)(token >> 24);
		if (!IsKnownTable(table)) {
			error = string.Format(Localization.T("Invalid token: {0}"), FormatToken(token));
			return false;
		}
		return true;
	}

	/// <summary>Parses a table row ("TypeDef 6"), a table id/row ("0x02 6") or a full token.</summary>
	public static bool TryParseTableRow(string? input, out ParsedMetadataToken result, out string error)
	{
		result = default;
		error = "";
		string text = (input ?? "").Trim();
		if (text.Length == 0) {
			error = Localization.T("Enter a metadata table row or token");
			return false;
		}
		var nameMatch = TableNameRowRegex.Match(text);
		if (nameMatch.Success) {
			if (!TryParseTableName(nameMatch.Groups[1].Value, out var table)) {
				error = string.Format(Localization.T("Unknown metadata table: {0}"), nameMatch.Groups[1].Value);
				return false;
			}
			if (!uint.TryParse(nameMatch.Groups[2].Value, NumberStyles.None, CultureInfo.InvariantCulture, out uint rid) || rid == 0) {
				error = string.Format(Localization.T("Invalid row: {0}"), nameMatch.Groups[2].Value);
				return false;
			}
			uint token = ((uint)table << 24) | (rid & 0x00FFFFFF);
			result = new ParsedMetadataToken(token, table, rid, GetTableDisplayName(table));
			return true;
		}

		var idMatch = TableIdRowRegex.Match(text);
		if (idMatch.Success) {
			string idText = idMatch.Groups[1].Value;
			uint tableId;
			bool ok = idText.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
				? uint.TryParse(idText.Substring(2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out tableId)
				: uint.TryParse(idText, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out tableId);
			if (!ok || tableId > (uint)Table.GenericParamConstraint) {
				error = string.Format(Localization.T("Unknown metadata table id: {0}"), idText);
				return false;
			}
			if (!uint.TryParse(idMatch.Groups[2].Value, NumberStyles.None, CultureInfo.InvariantCulture, out uint rid) || rid == 0) {
				error = string.Format(Localization.T("Invalid row: {0}"), idMatch.Groups[2].Value);
				return false;
			}
			var table = (Table)tableId;
			uint token = ((uint)table << 24) | (rid & 0x00FFFFFF);
			result = new ParsedMetadataToken(token, table, rid, GetTableDisplayName(table));
			return true;
		}

		if (TryParseToken(text, out uint parsedToken, out string tokenError)) {
			var table = (Table)(parsedToken >> 24);
			uint rid = parsedToken & 0x00FFFFFF;
			if (rid == 0) {
				error = string.Format(Localization.T("Invalid token: {0}"), FormatToken(parsedToken));
				return false;
			}
			result = new ParsedMetadataToken(parsedToken, table, rid, GetTableDisplayName(table));
			return true;
		}
		error = tokenError.Length > 0 ? tokenError : string.Format(Localization.T("Invalid table row: {0}"), text);
		return false;
	}

	private static bool IsAllHex(string text)
	{
		if (text.Length == 0)
			return false;
		foreach (char c in text) {
			bool hex = (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');
			if (!hex)
				return false;
		}
		return true;
	}

	private static bool ContainsHexLetter(string text)
	{
		foreach (char c in text) {
			if ((c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F'))
				return true;
		}
		return false;
	}
}

/// <summary>Resolves metadata tokens/rows to explorer nodes and metadata definitions.</summary>
public static class MetadataTokenResolver
{
	/// <summary>Checks that the table row exists in the module's metadata tables stream.</summary>
	public static bool ValidateRow(LoadedAssembly assembly, uint token, out string error)
	{
		error = "";
		var table = (Table)(token >> 24);
		uint rid = token & 0x00FFFFFF;
		if (!MetadataTokenParser.IsKnownTable(table) || rid == 0) {
			error = string.Format(Localization.T("Invalid token: {0}"), MetadataTokenParser.FormatToken(token));
			return false;
		}
		var tables = assembly.Module.Metadata?.TablesStream;
		var mdTable = tables?.Get(table);
		if (mdTable is null || !mdTable.IsValidRID(rid)) {
			error = string.Format(Localization.T("Token {0} was not found in {1}."), MetadataTokenParser.FormatToken(token), assembly.Name);
			return false;
		}
		return true;
	}

	public static string? ValidateToken(LoadedAssembly? assembly, string? input, out uint token)
	{
		token = 0;
		if (!MetadataTokenParser.TryParseToken(input, out token, out string parseError))
			return parseError;
		if (assembly is null)
			return null;
		if (!ValidateRow(assembly, token, out string rowError))
			return rowError;
		return null;
	}

	public static string? ValidateTableRow(LoadedAssembly? assembly, string? input, out ParsedMetadataToken parsed)
	{
		parsed = default;
		if (!MetadataTokenParser.TryParseTableRow(input, out parsed, out string parseError))
			return parseError;
		if (assembly is null)
			return null;
		if (!ValidateRow(assembly, parsed.Token, out string rowError))
			return rowError;
		return null;
	}

	/// <summary>
	/// Resolves a token in <paramref name="assembly"/>. TypeDef/Method/Field/Property/Event rows
	/// resolve to explorer nodes; TypeRef/MemberRef/TypeSpec/MethodSpec/StandAloneSig and other rows
	/// produce a descriptive result (and resolve to a node when a loaded definition matches).
	/// </summary>
	public static bool TryResolve(
		LoadedAssembly assembly,
		uint token,
		IEnumerable<LoadedAssembly>? otherAssemblies,
		out MetadataTokenInfo? info,
		out string? error)
	{
		info = null;
		error = null;
		if (!ValidateRow(assembly, token, out string rowError)) {
			error = rowError;
			return false;
		}
		var table = (Table)(token >> 24);
		uint rid = token & 0x00FFFFFF;
		string tableName = MetadataTokenParser.GetTableDisplayName(table);

		var node = FindNodeByToken(assembly, token);
		if (node is not null) {
			string nodeFullName = node.FullName ?? node.DisplayName;
			info = new MetadataTokenInfo(
				token,
				table,
				rid,
				tableName,
				$"{tableName}: {nodeFullName}",
				IsDefinition: true,
				assembly,
				node,
				nodeFullName);
			return true;
		}

		object? resolved = null;
		try { resolved = assembly.Module.ResolveToken(token); }
		catch { resolved = null; }

		if (resolved is null) {
			info = new MetadataTokenInfo(
				token,
				table,
				rid,
				tableName,
				$"{tableName} row {rid}",
				IsDefinition: false,
				assembly,
				null,
				null);
			return true;
		}

		var others = otherAssemblies?.Where(a => a is not null).ToList() ?? new List<LoadedAssembly>();
		if (!others.Any(a => ReferenceEquals(a, assembly)))
			others.Insert(0, assembly);

		var def = ResolveToDefinition(assembly, resolved, others, out string description, out string? fullName, out LoadedAssembly? targetAssembly, out AssemblyTreeNode? targetNode);
		if (targetNode is not null && targetAssembly is not null) {
			info = new MetadataTokenInfo(
				token,
				table,
				rid,
				tableName,
				description,
				IsDefinition: true,
				targetAssembly,
				targetNode,
				fullName ?? targetNode.FullName ?? targetNode.DisplayName);
			return true;
		}
		info = new MetadataTokenInfo(
			token,
			table,
			rid,
			tableName,
			description,
			IsDefinition: false,
			assembly,
			null,
			fullName);
		return true;
	}

	private static bool ResolveToDefinition(
		LoadedAssembly assembly,
		object resolved,
		IReadOnlyList<LoadedAssembly> assemblies,
		out string description,
		out string? fullName,
		out LoadedAssembly? targetAssembly,
		out AssemblyTreeNode? targetNode)
	{
		targetAssembly = null;
		targetNode = null;
		fullName = null;
		description = resolved.GetType().Name;
		try {
			switch (resolved)
			{
				case TypeDef td:
					fullName = td.FullName;
					description = $"TypeDef: {fullName}";
					targetNode = FindNodeByToken(assembly, td.MDToken.Raw) ?? assembly.FindTypeNode(fullName);
					targetAssembly = targetNode is not null ? assembly : null;
					break;
				case TypeRef tr:
					fullName = tr.FullName;
					description = $"TypeRef: {fullName}";
					TryFindExternalType(tr, assemblies, out targetAssembly, out targetNode);
					break;
				case TypeSpec ts:
					fullName = SafeTypeSpecName(ts);
					description = $"TypeSpec: {fullName}";
					break;
				case MethodDef md:
					fullName = md.FullName;
					description = $"MethodDef: {fullName}";
					targetNode = FindNodeByToken(assembly, md.MDToken.Raw);
					targetAssembly = targetNode is not null ? assembly : null;
					break;
				case FieldDef fd:
					fullName = fd.FullName;
					description = $"Field: {fullName}";
					targetNode = FindNodeByToken(assembly, fd.MDToken.Raw);
					targetAssembly = targetNode is not null ? assembly : null;
					break;
				case PropertyDef pd:
					fullName = pd.FullName;
					description = $"Property: {fullName}";
					targetNode = FindNodeByToken(assembly, pd.MDToken.Raw);
					targetAssembly = targetNode is not null ? assembly : null;
					break;
				case EventDef ed:
					fullName = ed.FullName;
					description = $"Event: {fullName}";
					targetNode = FindNodeByToken(assembly, ed.MDToken.Raw);
					targetAssembly = targetNode is not null ? assembly : null;
					break;
				case ParamDef param:
					fullName = param.Name?.String ?? "";
					description = $"Param: {param.Name} ({(param.DeclaringMethod is { } m ? m.FullName : "")})";
					break;
				case MemberRef mr:
					fullName = mr.FullName;
					description = $"MemberRef: {fullName}";
					ResolveMemberRef(mr, assemblies, out targetAssembly, out targetNode);
					break;
				case MethodSpec ms:
					fullName = SafeMethodSpecName(ms);
					description = $"MethodSpec: {fullName}";
					ResolveMethodSpec(ms, assemblies, out targetAssembly, out targetNode);
					break;
				case StandAloneSig sig:
					fullName = SafeStandAloneSigName(sig);
					description = $"StandAloneSig: {fullName}";
					break;
				default:
					fullName = resolved.ToString();
					description = $"{resolved.GetType().Name}: {fullName}";
					break;
			}
		}
		catch {
			if (string.IsNullOrEmpty(description))
				description = resolved.GetType().Name;
		}
		return targetNode is not null;
	}

	private static string SafeTypeSpecName(TypeSpec ts)
	{
		try { return ts.TypeSig?.FullName ?? ts.FullName ?? "TypeSpec"; }
		catch { return "TypeSpec"; }
	}

	private static string SafeMethodSpecName(MethodSpec ms)
	{
		try { return ms.Method?.FullName ?? ms.FullName ?? "MethodSpec"; }
		catch { return "MethodSpec"; }
	}

	private static string SafeStandAloneSigName(StandAloneSig sig)
	{
		try { return sig.Signature?.ToString() ?? "StandAloneSig"; }
		catch { return "StandAloneSig"; }
	}

	private static void ResolveMemberRef(
		MemberRef mr,
		IReadOnlyList<LoadedAssembly> assemblies,
		out LoadedAssembly? targetAssembly,
		out AssemblyTreeNode? targetNode)
	{
		targetAssembly = null;
		targetNode = null;
		TypeDef? typeDef = null;
		try { typeDef = ResolveITypeDefOrRef(mr.DeclaringType, assemblies, out targetAssembly); }
		catch { typeDef = null; }
		if (typeDef is null || targetAssembly is null)
			return;
		string name = mr.Name?.String ?? "";
		try {
			foreach (var method in typeDef.Methods) {
				if (string.Equals(method.Name?.String, name, StringComparison.Ordinal)) {
					targetNode = FindNodeByToken(targetAssembly, method.MDToken.Raw);
					if (targetNode is not null)
						return;
				}
			}
			foreach (var field in typeDef.Fields) {
				if (string.Equals(field.Name?.String, name, StringComparison.Ordinal)) {
					targetNode = FindNodeByToken(targetAssembly, field.MDToken.Raw);
					if (targetNode is not null)
						return;
				}
			}
		}
		catch {
			// ignore malformed metadata
		}
	}

	private static void ResolveMethodSpec(
		MethodSpec ms,
		IReadOnlyList<LoadedAssembly> assemblies,
		out LoadedAssembly? targetAssembly,
		out AssemblyTreeNode? targetNode)
	{
		targetAssembly = null;
		targetNode = null;
		try {
			switch (ms.Method)
			{
				case MethodDef md: {
					var owner = assemblies.FirstOrDefault(a => ReferenceEquals(a.Module, md.Module));
					if (owner is not null) {
						targetAssembly = owner;
						targetNode = FindNodeByToken(owner, md.MDToken.Raw);
					}
					break;
				}
				case MemberRef mr:
					ResolveMemberRef(mr, assemblies, out targetAssembly, out targetNode);
					break;
			}
		}
		catch {
			// ignore
		}
	}

	private static void TryFindExternalType(
		TypeRef tr,
		IReadOnlyList<LoadedAssembly> assemblies,
		out LoadedAssembly? targetAssembly,
		out AssemblyTreeNode? targetNode)
	{
		targetAssembly = null;
		targetNode = null;
		string fullName;
		try { fullName = tr.FullName; }
		catch { return; }
		var resolved = ResolveITypeDefOrRef(tr, assemblies, out targetAssembly);
		if (resolved is not null && targetAssembly is not null) {
			targetNode = FindNodeByToken(targetAssembly, resolved.MDToken.Raw) ?? targetAssembly.FindTypeNode(fullName);
			if (targetNode is null) {
				targetAssembly = null;
				return;
			}
			return;
		}
		targetAssembly = null;
	}

	private static TypeDef? ResolveITypeDefOrRef(
		ITypeDefOrRef? typeRef,
		IReadOnlyList<LoadedAssembly> assemblies,
		out LoadedAssembly? owner)
	{
		owner = null;
		if (typeRef is null)
			return null;
		try {
			if (typeRef is TypeDef td) {
				owner = assemblies.FirstOrDefault(a => ReferenceEquals(a.Module, td.Module));
				return td;
			}
			string? fullName = typeRef.FullName;
			if (string.IsNullOrEmpty(fullName))
				return null;
			string normalized = fullName.Replace('+', '/');
			foreach (var asm in assemblies) {
				var node = asm.FindTypeNode(fullName) ?? asm.FindTypeNode(normalized);
				if (node?.MetadataObject is TypeDef found) {
					owner = asm;
					return found;
				}
				try {
					foreach (var t in asm.EnumerateTypeDefs()) {
						if (string.Equals((t.FullName ?? "").Replace('+', '/'), normalized, StringComparison.Ordinal)) {
							owner = asm;
							return t;
						}
					}
				}
				catch {
					// ignore malformed module
				}
			}
		}
		catch {
			// ignore
		}
		return null;
	}

	private static AssemblyTreeNode? FindNodeByToken(LoadedAssembly assembly, uint token)
	{
		try {
			foreach (var node in assembly.EnumerateAllNodes()) {
				if (node.Kind != AssemblyNodeKind.Namespace && (uint)node.Token == token)
					return node;
			}
		}
		catch {
			// ignore
		}
		return null;
	}
}
