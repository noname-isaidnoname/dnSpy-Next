using dnlib.DotNet;
using dnlib.DotNet.MD;

namespace DnSpy.Core;

/// <summary>
/// Fallback locator for a member's declaration line when token comments (and therefore the
/// exact token→line map) are disabled. The token-map path is always preferred.
/// </summary>
public static class DecompiledMemberLocator
{
    public static int? FindDeclarationLine(string text, LoadedAssembly assembly, int memberToken, DecompilerLanguage language)
    {
        if (string.IsNullOrEmpty(text) || memberToken == 0)
            return null;
        var metadata = assembly.ResolveToken(memberToken);
        if (metadata is null)
            return null;
        var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        if (metadata is MethodDef { Name: var methodName } method &&
            language == DecompilerLanguage.CSharp &&
            (methodName.String is ".ctor" or ".cctor"))
        {
            string declaringName = method.DeclaringType is { } dt
                ? DisplayFormatter.StripArity(dt.Name?.String ?? "")
                : "";
            if (declaringName.Length > 0)
            {
                for (int i = 0; i < lines.Length; i++)
                {
                    string trimmed = lines[i].TrimStart();
                    if (trimmed.StartsWith("//", StringComparison.Ordinal))
                        continue;
                    if (IsConstructorDeclarationLine(trimmed, declaringName))
                        return i + 1;
                }
                // Implicit constructors have no declaration in decompiled text; reveal the
                // type declaration instead of landing on an arbitrary `new Type(...)` call.
                foreach (var typeNeedle in new[]
                         {
                             $"class {declaringName}", $"struct {declaringName}", $"interface {declaringName}",
                             $"record {declaringName}", $"enum {declaringName}",
                         })
                {
                    for (int i = 0; i < lines.Length; i++)
                    {
                        string trimmed = lines[i].TrimStart();
                        if (trimmed.StartsWith("//", StringComparison.Ordinal))
                            continue;
                        if (trimmed.Contains(typeNeedle, StringComparison.Ordinal) &&
                            (methodName.String == ".cctor" || !trimmed.Contains("new " + declaringName, StringComparison.Ordinal)))
                            return i + 1;
                    }
                }
            }
        }
        var needles = BuildNeedles(metadata, language);
        if (needles.Count == 0)
            return null;
        foreach (var needle in needles)
        {
            for (int i = 0; i < lines.Length; i++)
            {
                string trimmed = lines[i].TrimStart();
                if (trimmed.StartsWith("//", StringComparison.Ordinal) ||
                    trimmed.StartsWith("'", StringComparison.Ordinal))
                    continue;
                if (trimmed.Contains(needle, StringComparison.Ordinal))
                    return i + 1;
            }
        }
        return null;
    }

    private static bool IsConstructorDeclarationLine(string trimmed, string typeName)
    {
        int i = 0;
        bool sawModifier = false;
        while (i < trimmed.Length)
        {
            while (i < trimmed.Length && char.IsWhiteSpace(trimmed[i]))
                i++;
            if (i >= trimmed.Length || !(char.IsLetter(trimmed[i]) || trimmed[i] == '_'))
                return false;
            int start = i;
            while (i < trimmed.Length && (char.IsLetterOrDigit(trimmed[i]) || trimmed[i] == '_'))
                i++;
            string word = trimmed[start..i];
            if (string.Equals(word, typeName, StringComparison.Ordinal))
            {
                while (i < trimmed.Length && char.IsWhiteSpace(trimmed[i]))
                    i++;
                return sawModifier && i < trimmed.Length && (trimmed[i] == '(' || trimmed[i] == '<');
            }
            if (word is "public" or "private" or "protected" or "internal" or "static" or
                "extern" or "unsafe" or "sealed" or "abstract" or "virtual" or "override" or
                "new" or "partial" or "readonly" or "volatile")
            {
                sawModifier = true;
                continue;
            }
            return false;
        }
        return false;
    }

    private static List<string> BuildNeedles(IMDTokenProvider metadata, DecompilerLanguage language)
    {
        var needles = new List<string>();
        switch (metadata)
        {
            case TypeDef type:
            {
                string name = DisplayFormatter.StripArity(type.Name?.String ?? "");
                if (language is DecompilerLanguage.IL or DecompilerLanguage.Mixed)
                {
                    needles.Add($".class ");
                    needles.Add(name);
                }
                else if (language == DecompilerLanguage.VisualBasic)
                {
                    needles.Add($" {name}");
                    needles.Add($"Class {name}");
                    needles.Add($"Structure {name}");
                    needles.Add($"Interface {name}");
                    needles.Add($"Module {name}");
                    needles.Add($"Enum {name}");
                    needles.Add($"Delegate {name}");
                }
                else
                {
                    needles.Add($" {name}");
                    needles.Add($"class {name}");
                    needles.Add($"struct {name}");
                    needles.Add($"interface {name}");
                    needles.Add($"record {name}");
                    needles.Add($"enum {name}");
                }
                break;
            }
            case MethodDef method:
            {
                string name = method.Name?.String ?? "";
                if (language is DecompilerLanguage.IL or DecompilerLanguage.Mixed)
                {
                    if (name is ".ctor" or ".cctor")
                        needles.Add(".method ");
                    else
                        needles.Add(name + "(");
                }
                else if (language == DecompilerLanguage.VisualBasic)
                {
                    if (name == ".cctor")
                    {
                        needles.Add("Shared Sub New()");
                        needles.Add("Shared Sub New");
                    }
                    else if (name == ".ctor")
                    {
                        var typeName = method.DeclaringType is { } dtVb ? DisplayFormatter.StripArity(dtVb.Name?.String ?? "") : "";
                        needles.Add($"Sub New(");
                        if (typeName.Length > 0)
                            needles.Add($"Class {typeName}");
                    }
                    else
                    {
                        name = DisplayFormatter.StripArity(name);
                        int dot = name.LastIndexOf('.');
                        if (dot >= 0)
                            name = name[(dot + 1)..];
                        needles.Add(name + "(");
                        needles.Add("Sub " + name);
                        needles.Add("Function " + name);
                    }
                }
                else if (name == ".cctor")
                {
                    needles.Add("static " + (method.DeclaringType is { } dt ? DisplayFormatter.StripArity(dt.Name?.String ?? "") : ""));
                }
                else if (name == ".ctor")
                {
                    needles.Add((method.DeclaringType is { } dt2 ? DisplayFormatter.StripArity(dt2.Name?.String ?? "") : "") + "(");
                }
                else
                {
                    name = DisplayFormatter.StripArity(name);
                    int dot = name.LastIndexOf('.');
                    if (dot >= 0)
                        name = name[(dot + 1)..];
                    needles.Add(name + "(");
                }
                break;
            }
            case PropertyDef property:
                if (language == DecompilerLanguage.VisualBasic)
                    needles.Add("Property " + (property.Name?.String ?? ""));
                else
                    needles.Add((property.Name?.String ?? "") + (language is DecompilerLanguage.IL or DecompilerLanguage.Mixed ? "(" : ""));
                break;
            case EventDef evt:
                if (language == DecompilerLanguage.VisualBasic)
                    needles.Add("Event " + (evt.Name?.String ?? ""));
                else
                    needles.Add("event " + (evt.Name?.String ?? ""));
                needles.Add(evt.Name?.String ?? "");
                break;
            case FieldDef field:
                needles.Add((language is DecompilerLanguage.IL or DecompilerLanguage.Mixed ? ".field " : language == DecompilerLanguage.VisualBasic ? "Dim " : "") + (field.Name?.String ?? ""));
                if (language == DecompilerLanguage.VisualBasic)
                    needles.Add(field.Name?.String ?? "");
                break;
        }
        needles.RemoveAll(string.IsNullOrWhiteSpace);
        return needles;
    }
}
