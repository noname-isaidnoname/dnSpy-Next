using System.Globalization;
using dnlib.DotNet;
using DnSpy.Core;

namespace DnSpy.Cli;

internal sealed record ResolvedTarget(int Token, AssemblyNodeKind Kind, string DisplayName);

internal static class TargetResolver
{
	public static int ParseToken(string text)
	{
		if (string.IsNullOrWhiteSpace(text))
			throw new CliOperationException("Metadata token is empty: expected decimal or 0x-prefixed hexadecimal.");
		var s = text.Trim();
		uint value;
		bool ok;
		if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
		{
			ok = uint.TryParse(s[2..], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out value);
		}
		else
		{
			ok = uint.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out value);
			if (!ok)
				ok = uint.TryParse(s, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out value);
		}
		if (!ok)
			throw new CliOperationException($"Invalid metadata token '{text}': expected decimal or 0x-prefixed hexadecimal.");
		return unchecked((int)value);
	}

	public static string FormatToken(int token) =>
		"0x" + unchecked((uint)token).ToString("X8", CultureInfo.InvariantCulture);

	public static TypeDef ResolveTypeDef(LoadedAssembly assembly, string query)
	{
		if (string.IsNullOrWhiteSpace(query))
			throw new CliOperationException("Type name is empty.");

		var normalized = NormalizeTypeName(query);
		var types = assembly.Module.GetTypes().ToList();

		// Prefer exact full-name matches before falling back to simple/display names.
		var full = types.Where(t => MatchesFullName(t, normalized)).Distinct().ToList();
		if (full.Count == 1)
			return full[0];
		if (full.Count > 1)
			throw new CliOperationException($"Type '{query}' is ambiguous in {assembly.Name}. Candidates: {FormatTypeCandidates(full)}");

		var alias = types.Where(t => MatchesAlias(t, normalized, ignoreCase: false)).Distinct().ToList();
		if (alias.Count == 0)
			alias = types.Where(t => MatchesAlias(t, normalized, ignoreCase: true)).Distinct().ToList();
		if (alias.Count == 1)
			return alias[0];
		if (alias.Count > 1)
			throw new CliOperationException($"Type '{query}' is ambiguous in {assembly.Name}. Candidates: {FormatTypeCandidates(alias)}");

		var suggestions = types
			.Where(t =>
				DisplayFormatter.FormatTypeDefFullName(t).Contains(query.Trim(), StringComparison.OrdinalIgnoreCase) ||
				(DisplayFormatter.FormatTypeDefName(t).Contains(query.Trim(), StringComparison.OrdinalIgnoreCase)))
			.OrderBy(t => DisplayFormatter.FormatTypeDefFullName(t), StringComparer.OrdinalIgnoreCase)
			.Select(t => DisplayFormatter.FormatTypeDefFullName(t))
			.Take(12)
			.ToList();
		var message = $"Type '{query}' was not found in {assembly.Name}.";
		if (suggestions.Count > 0)
			message += $" Candidates: {string.Join(", ", suggestions)}";
		throw new CliOperationException(message);
	}

	public static AssemblyTreeNode ResolveTypeNode(LoadedAssembly assembly, string query)
	{
		var type = ResolveTypeDef(assembly, query);
		var token = unchecked((int)type.MDToken.Raw);
		var node = assembly.EnumerateAllNodes().FirstOrDefault(n =>
			n.Kind == AssemblyNodeKind.Type && n.Token == token);
		if (node is null)
			throw new CliOperationException($"Type '{query}' was found in metadata but has no tree node in {assembly.Name}.");
		return node;
	}

	public static ResolvedTarget ResolveType(LoadedAssembly assembly, string query)
	{
		var type = ResolveTypeDef(assembly, query);
		return new ResolvedTarget(
			unchecked((int)type.MDToken.Raw),
			AssemblyNodeKind.Type,
			DisplayFormatter.FormatTypeDefFullName(type));
	}

	public static ResolvedTarget ResolveMethod(LoadedAssembly assembly, string spec)
	{
		var separator = spec.IndexOf("::", StringComparison.Ordinal);
		if (separator < 0)
			throw new CliOperationException($"Method target '{spec}' must use the form 'Namespace.Type::Method'.");
		var typePart = spec[..separator].Trim();
		var memberPart = spec[(separator + 2)..].Trim();
		if (typePart.Length == 0 || memberPart.Length == 0)
			throw new CliOperationException($"Method target '{spec}' must use the form 'Namespace.Type::Method'.");

		var type = ResolveTypeDef(assembly, typePart);
		var typeName = DisplayFormatter.FormatTypeDefFullName(type);
		var methods = type.Methods.ToList();

		if (memberPart.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
		{
			var token = ParseToken(memberPart);
			var byToken = methods.FirstOrDefault(m => unchecked((int)m.MDToken.Raw) == token);
			if (byToken is not null)
				return new ResolvedTarget(token, AssemblyNodeKind.Method, Formatting.FormatMethodSignature(byToken));
			var belongsToType = type.Fields.Cast<IMemberDef>()
				.Concat(methods)
				.Concat(type.Properties)
				.Concat(type.Events)
				.Any(m => unchecked((int)m.MDToken.Raw) == token);
			if (belongsToType)
				throw new CliOperationException($"Metadata token {FormatToken(token)} in '{typeName}' is not a method.");
			throw new CliOperationException($"No method with token {FormatToken(token)} was found in '{typeName}'.");
		}

		var matches = methods.Where(m => MethodMatches(m, memberPart)).ToList();
		if (matches.Count == 1)
			return new ResolvedTarget(
				unchecked((int)matches[0].MDToken.Raw),
				AssemblyNodeKind.Method,
				Formatting.FormatMethodSignature(matches[0]));
		if (matches.Count > 1)
			throw new CliOperationException(
				$"Method '{memberPart}' is ambiguous in '{typeName}'. Candidates: {FormatMethodCandidates(matches)}");

		var candidates = methods
			.OrderBy(m => Formatting.FormatMethodSignature(m), StringComparer.OrdinalIgnoreCase)
			.Select(m => Formatting.FormatMethodSignature(m))
			.ToList();
		var message = $"Method '{memberPart}' was not found in '{typeName}'.";
		if (candidates.Count > 0)
			message += $" Candidates: {FormatCandidateList(candidates)}";
		throw new CliOperationException(message);
	}

	public static ResolvedTarget ResolveField(LoadedAssembly assembly, string spec) =>
		ResolveMember(assembly, spec, AssemblyNodeKind.Field);

	public static ResolvedTarget ResolveProperty(LoadedAssembly assembly, string spec) =>
		ResolveMember(assembly, spec, AssemblyNodeKind.Property);

	public static ResolvedTarget ResolveEvent(LoadedAssembly assembly, string spec) =>
		ResolveMember(assembly, spec, AssemblyNodeKind.Event);

	public static ResolvedTarget ResolveMember(LoadedAssembly assembly, string spec, AssemblyNodeKind kind)
	{
		if (string.IsNullOrWhiteSpace(spec))
			throw new CliOperationException($"{kind} target is empty.");
		var separator = spec.IndexOf("::", StringComparison.Ordinal);
		if (separator < 0)
			throw new CliOperationException($"{kind} target '{spec}' must use the form 'Namespace.Type::Member'.");
		var typePart = spec[..separator].Trim();
		var memberPart = spec[(separator + 2)..].Trim();
		if (typePart.Length == 0 || memberPart.Length == 0)
			throw new CliOperationException($"{kind} target '{spec}' must use the form 'Namespace.Type::Member'.");
		var type = ResolveTypeDef(assembly, typePart);
		var typeName = DisplayFormatter.FormatTypeDefFullName(type);

		if (memberPart.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
		{
			var token = ParseToken(memberPart);
			// A token is only valid for this target when it belongs to the resolved declaring type; a
			// token from another type must never be accepted merely because it exists in the module.
			var belongsToType = kind switch
			{
				AssemblyNodeKind.Field => type.Fields.Any(f => unchecked((int)f.MDToken.Raw) == token),
				AssemblyNodeKind.Property => type.Properties.Any(p => unchecked((int)p.MDToken.Raw) == token),
				AssemblyNodeKind.Event => type.Events.Any(e => unchecked((int)e.MDToken.Raw) == token),
				_ => false,
			};
			if (!belongsToType)
				throw new CliOperationException($"No {kind.ToString().ToLowerInvariant()} with token {FormatToken(token)} was found in '{typeName}'.");
			var node = assembly.FindNodeByToken(token, type.Module);
			if (node is null || node.Kind != kind)
				throw new CliOperationException($"No {kind.ToString().ToLowerInvariant()} with token {FormatToken(token)} was found in '{typeName}'.");
			return new ResolvedTarget(token, kind, node.DisplayName);
		}

		var members = kind switch
		{
			AssemblyNodeKind.Field => type.Fields.Select(f => (Token: unchecked((int)f.MDToken.Raw), Name: f.Name?.String ?? "", Display: DisplayFormatter.FormatField(f))).ToList(),
			AssemblyNodeKind.Property => type.Properties.Select(p => (Token: unchecked((int)p.MDToken.Raw), Name: p.Name?.String ?? "", Display: DisplayFormatter.FormatProperty(p))).ToList(),
			AssemblyNodeKind.Event => type.Events.Select(e => (Token: unchecked((int)e.MDToken.Raw), Name: e.Name?.String ?? "", Display: DisplayFormatter.FormatEvent(e))).ToList(),
			_ => new List<(int Token, string Name, string Display)>(),
		};
		var exact = members.Where(m => string.Equals(m.Name, memberPart, StringComparison.Ordinal) ||
			string.Equals(m.Display, memberPart, StringComparison.Ordinal) ||
			string.Equals(Formatting.CleanSignature(m.Display), memberPart, StringComparison.Ordinal)).ToList();
		if (exact.Count == 1)
			return new ResolvedTarget(exact[0].Token, kind, exact[0].Display);
		if (exact.Count > 1)
			throw new CliOperationException($"{kind} '{memberPart}' is ambiguous in '{typeName}'. Candidates: {string.Join(", ", exact.Select(m => m.Display))}");
		var ci = members.Where(m => string.Equals(m.Name, memberPart, StringComparison.OrdinalIgnoreCase)).ToList();
		if (ci.Count == 1)
			return new ResolvedTarget(ci[0].Token, kind, ci[0].Display);
		var candidates = string.Join(", ", members.Select(m => m.Display));
		throw new CliOperationException($"{kind} '{memberPart}' was not found in '{typeName}'." + (candidates.Length > 0 ? $" Candidates: {candidates}" : ""));
	}

	public static ResolvedTarget ResolveToken(LoadedAssembly assembly, string tokenText)
	{
		var token = ParseToken(tokenText);
		var node = assembly.FindNodeByToken(token);
		if (node is null)
			throw new CliOperationException($"No entity with metadata token {FormatToken(token)} was found in {assembly.Name}.");
		return new ResolvedTarget(token, node.Kind, node.DisplayName);
	}

	public static AssemblyTreeNode ResolveAnalyzeNode(LoadedAssembly assembly, string target)
	{
		if (string.IsNullOrWhiteSpace(target))
			throw new CliOperationException("Analysis target is empty.");
		var separator = target.IndexOf("::", StringComparison.Ordinal);
		if (separator < 0)
			return ResolveTypeNode(assembly, target.Trim());

		var typePart = target[..separator].Trim();
		var memberPart = target[(separator + 2)..].Trim();
		if (typePart.Length == 0 || memberPart.Length == 0)
			throw new CliOperationException($"Invalid analysis target '{target}': expected 'Namespace.Type' or 'Namespace.Type::Member'.");

		var typeNode = ResolveTypeNode(assembly, typePart);
		var type = typeNode.MetadataObject as TypeDef;
		var typeName = type is not null ? DisplayFormatter.FormatTypeDefFullName(type) : typePart;
		var members = typeNode.GetChildren()
			.Where(n => n.Kind is AssemblyNodeKind.Field or AssemblyNodeKind.Method or AssemblyNodeKind.Property or AssemblyNodeKind.Event)
			.ToList();

		if (memberPart.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
		{
			var token = ParseToken(memberPart);
			var byToken = members.FirstOrDefault(n => n.Token == token);
			if (byToken is not null)
				return byToken;
			var anyNode = assembly.FindNodeByToken(token, type?.Module);
			if (anyNode is not null && anyNode.Parent == typeNode &&
				anyNode.Kind is AssemblyNodeKind.Field or AssemblyNodeKind.Method or AssemblyNodeKind.Property or AssemblyNodeKind.Event)
				return anyNode;
			throw new CliOperationException($"No member with token {FormatToken(token)} was found in '{typeName}'.");
		}

		var matches = members.Where(n => MemberNodeMatches(n, memberPart)).ToList();
		if (matches.Count == 1)
			return matches[0];
		if (matches.Count > 1)
			throw new CliOperationException(
				$"Member '{memberPart}' is ambiguous in '{typeName}'. Candidates: {FormatCandidateList(matches.Select(DescribeNode))}");

		var candidates = members
			.OrderBy(n => n.Kind.ToString(), StringComparer.Ordinal)
			.ThenBy(n => n.DisplayName, StringComparer.OrdinalIgnoreCase)
			.Select(DescribeNode)
			.ToList();
		var message = $"Member '{memberPart}' was not found in '{typeName}'.";
		if (candidates.Count > 0)
			message += $" Candidates: {FormatCandidateList(candidates)}";
		throw new CliOperationException(message);
	}

	public static string GetNamespace(TypeDef type)
	{
		while (type.DeclaringType is { } declaring)
			type = declaring;
		return type.Namespace?.String ?? "";
	}

	public static string GetTypeLabel(TypeDef type)
	{
		var kind = type.IsInterface ? "Interface"
			: type.IsEnum ? "Enumeration"
			: type.IsDelegate ? "Delegate"
			: type.IsValueType ? "Structure"
			: "Class";
		var access = type.Visibility switch
		{
			TypeAttributes.Public or TypeAttributes.NestedPublic => "Public",
			TypeAttributes.NestedFamily or TypeAttributes.NestedFamORAssem or TypeAttributes.NestedFamANDAssem => "Protected",
			TypeAttributes.NestedPrivate => "Private",
			_ => "Internal",
		};
		return kind + access;
	}

	private static string NormalizeTypeName(string name) => name.Trim().Replace('+', '/');

	private static bool MatchesFullName(TypeDef type, string normalized)
	{
		if (string.Equals(NormalizeTypeName(DisplayFormatter.FormatTypeDefFullName(type)), normalized, StringComparison.Ordinal))
			return true;
		var dnlibFullName = type.FullName;
		return !string.IsNullOrEmpty(dnlibFullName) &&
			string.Equals(NormalizeTypeName(dnlibFullName), normalized, StringComparison.Ordinal);
	}

	private static bool MatchesAlias(TypeDef type, string normalized, bool ignoreCase)
	{
		var comparison = ignoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
		var rawName = type.Name?.String ?? "";
		var displayName = DisplayFormatter.FormatTypeDefName(type);
		var simpleName = DisplayFormatter.StripArity(rawName);
		var aliases = new List<string>
		{
			NormalizeTypeName(displayName),
			NormalizeTypeName(rawName),
			NormalizeTypeName(simpleName),
		};
		var ns = GetNamespace(type);
		if (ns.Length > 0)
		{
			aliases.Add(NormalizeTypeName(ns + "." + simpleName));
			aliases.Add(NormalizeTypeName(ns + "." + displayName));
		}
		return aliases.Any(a => string.Equals(a, normalized, comparison));
	}

	private static bool MethodMatches(MethodDef method, string spec)
	{
		var rawName = method.Name?.String ?? "";
		var displayName = DisplayFormatter.FormatMethodName(method);
		if (spec.Contains('('))
		{
			var signature = Formatting.FormatMethodSignature(method);
			if (string.Equals(NormalizeWhitespace(signature), NormalizeWhitespace(spec), StringComparison.Ordinal))
				return true;
			if (string.Equals(NormalizeWhitespace(signature), NormalizeWhitespace(spec), StringComparison.OrdinalIgnoreCase))
				return true;
			return false;
		}
		bool Matches(string name, StringComparison comparison) =>
			string.Equals(spec, name, comparison) ||
			string.Equals(spec, DisplayFormatter.StripArity(name), comparison);
		return Matches(displayName, StringComparison.Ordinal) ||
			Matches(rawName, StringComparison.Ordinal) ||
			Matches(displayName, StringComparison.OrdinalIgnoreCase) ||
			Matches(rawName, StringComparison.OrdinalIgnoreCase);
	}

	private static bool MemberNodeMatches(AssemblyTreeNode node, string spec)
	{
		if (node.Kind == AssemblyNodeKind.Method && node.MetadataObject is MethodDef method)
			return MethodMatches(method, spec);
		if (string.Equals(spec, node.Name, StringComparison.Ordinal))
			return true;
		if (string.Equals(NormalizeWhitespace(spec), NormalizeWhitespace(node.DisplayName), StringComparison.Ordinal))
			return true;
		if (string.Equals(spec, node.Name, StringComparison.OrdinalIgnoreCase))
			return true;
		return string.Equals(NormalizeWhitespace(spec), NormalizeWhitespace(node.DisplayName), StringComparison.OrdinalIgnoreCase);
	}

	private static string NormalizeWhitespace(string text)
	{
		var chars = new List<char>(text.Length);
		foreach (var c in text)
		{
			if (!char.IsWhiteSpace(c))
				chars.Add(c == '+' ? '/' : c);
		}
		return new string(chars.ToArray());
	}

	private static string DescribeNode(AssemblyTreeNode node) => $"{node.Kind.ToString().ToLowerInvariant()} {Formatting.CleanSignature(node.DisplayName)}";

	private static string FormatTypeCandidates(IEnumerable<TypeDef> types) =>
		FormatCandidateList(types
			.Select(t => DisplayFormatter.FormatTypeDefFullName(t))
			.Distinct()
			.OrderBy(n => n, StringComparer.OrdinalIgnoreCase));

	private static string FormatMethodCandidates(IEnumerable<MethodDef> methods) =>
		FormatCandidateList(methods
			.Select(m => Formatting.FormatMethodSignature(m))
			.OrderBy(n => n, StringComparer.OrdinalIgnoreCase));

	private static string FormatCandidateList(IEnumerable<string> candidates)
	{
		const int max = 30;
		var list = candidates.ToList();
		if (list.Count == 0)
			return "(none)";
		if (list.Count <= max)
			return string.Join(", ", list);
		return string.Join(", ", list.Take(max)) + $" … (+{list.Count - max} more)";
	}
}
