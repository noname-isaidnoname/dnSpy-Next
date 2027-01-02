using System.Globalization;
using dnlib.DotNet;
using DnSpy.Core;

namespace DnSpy.Extension.Mcp;

/// <summary>Error raised by an MCP tool handler; reported to the client as an isError tool result.</summary>
public sealed class McpToolException : Exception
{
    public McpToolException(string message, Exception? innerException = null) : base(message, innerException) { }
}

/// <summary>Target resolution for MCP tool arguments (types, members and metadata tokens).</summary>
internal static class McpTargetResolver
{
    public static int ParseToken(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            throw new McpToolException("Metadata token is empty: expected decimal or 0x-prefixed hexadecimal.");
        var s = text.Trim();
        uint value;
        bool ok;
        if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            ok = uint.TryParse(s[2..], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out value);
        else
            ok = uint.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out value);
        if (!ok)
            throw new McpToolException($"Invalid metadata token '{text}': expected decimal or 0x-prefixed hexadecimal.");
        return unchecked((int)value);
    }

    public static string FormatToken(int token) =>
        "0x" + unchecked((uint)token).ToString("X8", CultureInfo.InvariantCulture);

    public static bool LooksLikeToken(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return false;
        var s = text.Trim();
        if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            return s.Length > 2;
        return s.All(char.IsDigit);
    }

    public static TypeDef ResolveType(LoadedAssembly assembly, string query)
    {
        if (string.IsNullOrWhiteSpace(query))
            throw new McpToolException("Type name is empty.");

        var trimmedQuery = query.Trim();
        if (LooksLikeToken(trimmedQuery))
        {
            var tokenValue = ParseToken(trimmedQuery);
            if (((uint)tokenValue >> 24) != 0x02)
                throw new McpToolException($"Metadata token {FormatToken(tokenValue)} is not a type token.");
            var byToken = assembly.Module.GetTypes().FirstOrDefault(t => unchecked((int)t.MDToken.Raw) == tokenValue);
            if (byToken is null)
                throw new McpToolException($"No type with metadata token {FormatToken(tokenValue)} was found in {assembly.Name}.");
            return byToken;
        }

        var normalized = NormalizeTypeName(query);
        var types = assembly.Module.GetTypes().ToList();

        // Prefer exact full-name matches before falling back to simple/display names.
        var full = types.Where(t => MatchesFullName(t, normalized)).Distinct().ToList();
        if (full.Count == 1)
            return full[0];
        if (full.Count > 1)
            throw new McpToolException($"Type '{query}' is ambiguous in {assembly.Name}. Candidates: {FormatTypeCandidates(full)}");

        var alias = types.Where(t => MatchesAlias(t, normalized, ignoreCase: false)).Distinct().ToList();
        if (alias.Count == 0)
            alias = types.Where(t => MatchesAlias(t, normalized, ignoreCase: true)).Distinct().ToList();
        if (alias.Count == 1)
            return alias[0];
        if (alias.Count > 1)
            throw new McpToolException($"Type '{query}' is ambiguous in {assembly.Name}. Candidates: {FormatTypeCandidates(alias)}");

        var suggestions = types
            .Where(t =>
                DisplayFormatter.FormatTypeDefFullName(t).Contains(query.Trim(), StringComparison.OrdinalIgnoreCase) ||
                DisplayFormatter.FormatTypeDefName(t).Contains(query.Trim(), StringComparison.OrdinalIgnoreCase))
            .OrderBy(t => DisplayFormatter.FormatTypeDefFullName(t), StringComparer.OrdinalIgnoreCase)
            .Select(t => DisplayFormatter.FormatTypeDefFullName(t))
            .Take(12)
            .ToList();
        var message = $"Type '{query}' was not found in {assembly.Name}.";
        if (suggestions.Count > 0)
            message += $" Candidates: {string.Join(", ", suggestions)}";
        throw new McpToolException(message);
    }

    public static TypeDef? TryResolveType(LoadedAssembly assembly, string query)
    {
        try
        {
            return ResolveType(assembly, query);
        }
        catch (McpToolException)
        {
            return null;
        }
    }

    public static AssemblyTreeNode ResolveTypeNode(LoadedAssembly assembly, string query)
    {
        var type = ResolveType(assembly, query);
        var token = unchecked((int)type.MDToken.Raw);
        var node = assembly.EnumerateAllNodes().FirstOrDefault(n =>
            n.Kind == AssemblyNodeKind.Type && n.Token == token);
        if (node is null)
            throw new McpToolException($"Type '{query}' was found in metadata but has no tree node in {assembly.Name}.");
        return node;
    }

    public static MethodDef FindMethod(TypeDef type, string spec)
    {
        if (string.IsNullOrWhiteSpace(spec))
            throw new McpToolException("Method name is empty.");
        var trimmed = spec.Trim();
        var typeName = DisplayFormatter.FormatTypeDefFullName(type);
        var methods = type.Methods.ToList();

        // Allow "Type::Method" as well as a bare method name/signature.
        var separator = trimmed.LastIndexOf("::", StringComparison.Ordinal);
        if (separator >= 0)
            trimmed = trimmed[(separator + 2)..].Trim();
        if (trimmed.Length == 0)
            throw new McpToolException($"Method target '{spec}' is missing a method name.");

        if (LooksLikeToken(trimmed))
        {
            var token = ParseToken(trimmed);
            var byToken = methods.FirstOrDefault(m => unchecked((int)m.MDToken.Raw) == token);
            if (byToken is not null)
                return byToken;
            var belongsToType = type.Fields.Cast<IMemberDef>()
                .Concat(methods)
                .Concat(type.Properties)
                .Concat(type.Events)
                .Any(m => unchecked((int)m.MDToken.Raw) == token);
            if (belongsToType)
                throw new McpToolException($"Metadata token {FormatToken(token)} in '{typeName}' is not a method.");
            throw new McpToolException($"No method with token {FormatToken(token)} was found in '{typeName}'.");
        }

        var exact = methods
            .Where(m => MethodMatches(m, trimmed, prefix: false))
            .OrderBy(m => m.MDToken.Raw)
            .ToList();
        if (exact.Count > 0)
            return exact[0];

        var prefixed = methods
            .Where(m => MethodMatches(m, trimmed, prefix: true))
            .OrderBy(m => m.MDToken.Raw)
            .ToList();
        if (prefixed.Count > 0)
            return prefixed[0];

        var candidates = methods
            .OrderBy(m => DisplayFormatter.FormatMethodSignature(m), StringComparer.OrdinalIgnoreCase)
            .Select(m => DisplayFormatter.FormatMethodSignature(m))
            .ToList();
        var message = $"Method '{trimmed}' was not found in '{typeName}'.";
        if (candidates.Count > 0)
            message += $" Candidates: {FormatCandidateList(candidates)}";
        throw new McpToolException(message);
    }

    public static AssemblyTreeNode ResolveAnalyzeNode(LoadedAssembly assembly, string target)
    {
        if (string.IsNullOrWhiteSpace(target))
            throw new McpToolException("Analysis target is empty.");
        var trimmed = target.Trim();

        if (LooksLikeToken(trimmed))
        {
            var token = ParseToken(trimmed);
            var node = assembly.FindNodeByToken(token);
            if (node is null)
                throw new McpToolException($"No entity with metadata token {FormatToken(token)} was found in {assembly.Name}.");
            return node;
        }

        var separator = trimmed.IndexOf("::", StringComparison.Ordinal);
        if (separator < 0)
            return ResolveTypeNode(assembly, trimmed);

        var typePart = trimmed[..separator].Trim();
        var memberPart = trimmed[(separator + 2)..].Trim();
        if (typePart.Length == 0 || memberPart.Length == 0)
            throw new McpToolException($"Invalid analysis target '{target}': expected 'Namespace.Type' or 'Namespace.Type::Member'.");

        var typeNode = ResolveTypeNode(assembly, typePart);
        var type = typeNode.MetadataObject as TypeDef;
        var typeName = type is not null ? DisplayFormatter.FormatTypeDefFullName(type) : typePart;
        var members = typeNode.GetChildren()
            .Where(n => n.Kind is AssemblyNodeKind.Field or AssemblyNodeKind.Method or AssemblyNodeKind.Property or AssemblyNodeKind.Event)
            .ToList();

        if (LooksLikeToken(memberPart))
        {
            var token = ParseToken(memberPart);
            var byToken = members.FirstOrDefault(n => n.Token == token);
            if (byToken is not null)
                return byToken;
            var anyNode = assembly.FindNodeByToken(token, type?.Module);
            if (anyNode is not null && anyNode.Parent == typeNode &&
                anyNode.Kind is AssemblyNodeKind.Field or AssemblyNodeKind.Method or AssemblyNodeKind.Property or AssemblyNodeKind.Event)
                return anyNode;
            throw new McpToolException($"No member with token {FormatToken(token)} was found in '{typeName}'.");
        }

        var exact = members.Where(n => MemberNodeMatches(n, memberPart, prefix: false)).ToList();
        var matches = exact.Count > 0
            ? exact
            : members.Where(n => MemberNodeMatches(n, memberPart, prefix: true)).ToList();
        if (matches.Count > 0)
            return matches.OrderBy(n => n.Token).First();

        var candidates = members
            .OrderBy(n => n.Kind.ToString(), StringComparer.Ordinal)
            .ThenBy(n => n.DisplayName, StringComparer.OrdinalIgnoreCase)
            .Select(DescribeNode)
            .ToList();
        var message = $"Member '{memberPart}' was not found in '{typeName}'.";
        if (candidates.Count > 0)
            message += $" Candidates: {FormatCandidateList(candidates)}";
        throw new McpToolException(message);
    }

    public static AssemblyTreeNode ResolveRenameNode(LoadedAssembly assembly, string target)
    {
        if (string.IsNullOrWhiteSpace(target))
            throw new McpToolException("Rename target is empty.");
        var trimmed = target.Trim();

        if (LooksLikeToken(trimmed))
        {
            var token = ParseToken(trimmed);
            var tokenNode = assembly.FindNodeByToken(token);
            if (tokenNode is null)
                throw new McpToolException($"No entity with metadata token {FormatToken(token)} was found in {assembly.Name}.");
            return tokenNode;
        }

        var separator = trimmed.IndexOf("::", StringComparison.Ordinal);
        if (separator < 0)
        {
            var namespaceNode = assembly.EnumerateAllNodes().FirstOrDefault(n =>
                n.Kind == AssemblyNodeKind.Namespace &&
                (string.Equals(n.FullName, trimmed, StringComparison.Ordinal) ||
                 string.Equals(n.Name, trimmed, StringComparison.Ordinal)));
            if (namespaceNode is not null)
                return namespaceNode;
            return ResolveTypeNode(assembly, trimmed);
        }

        var typePart = trimmed[..separator].Trim();
        var memberPart = trimmed[(separator + 2)..].Trim();
        if (typePart.Length == 0 || memberPart.Length == 0)
            throw new McpToolException($"Invalid rename target '{target}': expected 'Type', 'Type::Member' or 'Namespace'.");

        var typeNode = ResolveTypeNode(assembly, typePart);
        var type = typeNode.MetadataObject as TypeDef;
        var typeName = type is not null ? DisplayFormatter.FormatTypeDefFullName(type) : typePart;
        var members = typeNode.GetChildren()
            .Where(n => n.Kind is AssemblyNodeKind.Field or AssemblyNodeKind.Method or AssemblyNodeKind.Property or AssemblyNodeKind.Event)
            .ToList();

        if (LooksLikeToken(memberPart))
        {
            var token = ParseToken(memberPart);
            var byToken = members.FirstOrDefault(n => n.Token == token);
            if (byToken is not null)
                return byToken;
            throw new McpToolException($"No member with token {FormatToken(token)} was found in '{typeName}'.");
        }

        var exact = members.Where(n => MemberNodeMatches(n, memberPart, prefix: false)).ToList();
        var matches = exact.Count > 0
            ? exact
            : members.Where(n => MemberNodeMatches(n, memberPart, prefix: true)).ToList();
        if (matches.Count == 1)
            return matches[0];
        if (matches.Count > 1)
            throw new McpToolException(
                $"Member '{memberPart}' is ambiguous in '{typeName}'. Candidates: {FormatCandidateList(matches.Select(DescribeNode))}. Pass a full signature or metadata token.");

        var candidates = members
            .OrderBy(n => n.Kind.ToString(), StringComparer.Ordinal)
            .ThenBy(n => n.DisplayName, StringComparer.OrdinalIgnoreCase)
            .Select(DescribeNode)
            .ToList();
        var message = $"Member '{memberPart}' was not found in '{typeName}'.";
        if (candidates.Count > 0)
            message += $" Candidates: {FormatCandidateList(candidates)}";
        throw new McpToolException(message);
    }

    public static string GetNamespace(TypeDef type)
    {
        while (type.DeclaringType is { } declaring)
            type = declaring;
        return type.Namespace?.String ?? "";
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

    private static bool MethodMatches(MethodDef method, string spec, bool prefix)
    {
        var rawName = method.Name?.String ?? "";
        var strippedName = DisplayFormatter.StripArity(rawName);
        var displayName = DisplayFormatter.FormatMethodName(method);
        var signature = DisplayFormatter.FormatMethodSignature(method);

        if (spec.Contains('('))
        {
            var normalizedSpec = NormalizeSignatureText(spec);
            var normalizedSignature = NormalizeSignatureText(signature);
            if (prefix)
                return normalizedSignature.StartsWith(normalizedSpec, StringComparison.Ordinal) ||
                    normalizedSignature.StartsWith(normalizedSpec, StringComparison.OrdinalIgnoreCase);
            return string.Equals(normalizedSignature, normalizedSpec, StringComparison.Ordinal) ||
                string.Equals(normalizedSignature, normalizedSpec, StringComparison.OrdinalIgnoreCase);
        }

        if (prefix)
        {
            return rawName.StartsWith(spec, StringComparison.Ordinal) ||
                displayName.StartsWith(spec, StringComparison.Ordinal) ||
                rawName.StartsWith(spec, StringComparison.OrdinalIgnoreCase) ||
                displayName.StartsWith(spec, StringComparison.OrdinalIgnoreCase);
        }

        bool Matches(string name, StringComparison comparison) =>
            string.Equals(spec, name, comparison) ||
            string.Equals(spec, DisplayFormatter.StripArity(name), comparison);
        return Matches(rawName, StringComparison.Ordinal) ||
            Matches(displayName, StringComparison.Ordinal) ||
            string.Equals(spec, strippedName, StringComparison.Ordinal) ||
            Matches(rawName, StringComparison.OrdinalIgnoreCase) ||
            Matches(displayName, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(spec, strippedName, StringComparison.OrdinalIgnoreCase);
    }

    private static bool MemberNodeMatches(AssemblyTreeNode node, string spec, bool prefix)
    {
        if (node.Kind == AssemblyNodeKind.Method && node.MetadataObject is MethodDef method)
            return MethodMatches(method, spec, prefix);

        var name = node.Name;
        var display = node.DisplayName;
        var normalizedDisplay = NormalizeWhitespace(display).Replace('?', '\0');
        var normalizedSpec = NormalizeWhitespace(spec).Replace('?', '\0');

        if (prefix)
        {
            return name.StartsWith(spec, StringComparison.Ordinal) ||
                name.StartsWith(spec, StringComparison.OrdinalIgnoreCase) ||
                display.StartsWith(spec, StringComparison.Ordinal) ||
                display.StartsWith(spec, StringComparison.OrdinalIgnoreCase) ||
                normalizedDisplay.StartsWith(normalizedSpec, StringComparison.Ordinal) ||
                normalizedDisplay.StartsWith(normalizedSpec, StringComparison.OrdinalIgnoreCase);
        }

        return string.Equals(spec, name, StringComparison.Ordinal) ||
            string.Equals(spec, name, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(NormalizeWhitespace(spec), NormalizeWhitespace(display), StringComparison.Ordinal) ||
            string.Equals(NormalizeWhitespace(spec), NormalizeWhitespace(display), StringComparison.OrdinalIgnoreCase) ||
            string.Equals(normalizedSpec, normalizedDisplay, StringComparison.Ordinal) ||
            string.Equals(normalizedSpec, normalizedDisplay, StringComparison.OrdinalIgnoreCase);
    }

    private static string NormalizeSignatureText(string text)
    {
        var chars = new List<char>(text.Length);
        foreach (var c in text)
        {
            if (char.IsWhiteSpace(c) || c == '?')
                continue;
            chars.Add(c == '+' ? '/' : c);
        }
        return new string(chars.ToArray());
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

    private static string DescribeNode(AssemblyTreeNode node) =>
        $"{node.Kind.ToString().ToLowerInvariant()} {node.DisplayName}";

    private static string FormatTypeCandidates(IEnumerable<TypeDef> types) =>
        FormatCandidateList(types
            .Select(t => DisplayFormatter.FormatTypeDefFullName(t))
            .Distinct()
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
