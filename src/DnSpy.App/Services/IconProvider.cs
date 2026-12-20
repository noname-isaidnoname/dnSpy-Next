using Avalonia.Media.Imaging;
using Avalonia.Platform;
using DnSpy.Core;

namespace DnSpy.App.Services;

/// <summary>Loads the bundled dnSpy icon set lazily and caches the decoded bitmaps.</summary>
public static class IconProvider
{
    private static readonly Dictionary<string, Bitmap?> Cache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, string> Aliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Folder"] = "FolderClosed",
        ["FolderOpened"] = "FolderOpened",
        ["Resource"] = "TextFile",
        ["Metadata"] = "ModuleFile",
        ["CSharpFile"] = "CSFileNode",
        ["ILFile"] = "DisassemblyWindow",
        ["IL"] = "DisassemblyWindow",
        ["CSharp"] = "CSFileNode",
        ["Welcome"] = "Assembly",
        ["Output"] = "Output",
        ["Search"] = "Search",
        ["Analyzer"] = "Search",
        ["Reference"] = "Reference",
        ["Namespace"] = "Namespace",
        ["String"] = "TextFile",
    };

    public static Bitmap? Logo { get; } = Load("avares://dnSpy/Assets/dnspy-logo.png");

    public static Bitmap? Get(string? hint)
    {
        if (string.IsNullOrWhiteSpace(hint))
            hint = "Assembly";
        return LoadForHint(hint.Trim());
    }

    public static string NodeIconHint(AssemblyTreeNode node)
    {
        if (node.IconHint == "Folder" && node.GetChildren().Count == 0)
            return "FolderClosed";
        return node.IconHint ?? node.Kind.ToString();
    }

    public static string SearchResultIconHint(SearchResult result) =>
        result.Kind switch
        {
            SearchResultKind.Type => "ClassPublic",
            SearchResultKind.Method => "MethodPublic",
            SearchResultKind.Property => "Property",
            SearchResultKind.Event => "EventPublic",
            SearchResultKind.Field => "FieldPublic",
            SearchResultKind.String => "TextFile",
            _ => "Search",
        };

    public static string AnalysisItemIconHint(AnalysisItemKind kind) => kind switch
    {
        AnalysisItemKind.Caller or AnalysisItemKind.Callee => "MethodPublic",
        AnalysisItemKind.FieldAccess => "FieldPublic",
        AnalysisItemKind.TypeReference or AnalysisItemKind.BaseType or AnalysisItemKind.Interface or AnalysisItemKind.DerivedType or AnalysisItemKind.InstantiatedType or AnalysisItemKind.Instantiation => "ClassPublic",
        AnalysisItemKind.Member => "Property",
        AnalysisItemKind.Accessor => "MethodPublic",
        _ => "Reference",
    };

    private static Bitmap? LoadForHint(string hint)
    {
        lock (Cache)
        {
            if (Cache.TryGetValue(hint, out var cached))
                return cached;
        }

        var candidates = new List<string>();
        if (Aliases.TryGetValue(hint, out var alias))
            candidates.Add(alias);
        candidates.Add(hint);
        // Member icons sometimes arrive without the accessibility suffix.
        if (!hint.EndsWith("Public", StringComparison.Ordinal) && !hint.EndsWith("Internal", StringComparison.Ordinal) &&
            !hint.EndsWith("Private", StringComparison.Ordinal) && !hint.EndsWith("Protected", StringComparison.Ordinal))
        {
            candidates.Add(hint + "Public");
        }
        candidates.AddRange(["TextFile", "Assembly"]);

        Bitmap? found = null;
        foreach (var candidate in candidates)
        {
            found = Load($"avares://dnSpy/Assets/Icons/{candidate}.16.16.png");
            if (found is not null)
                break;
        }

        lock (Cache)
            Cache[hint] = found;
        return found;
    }

    private static Bitmap? Load(string uri)
    {
        try
        {
            var asset = AssetLoader.Open(new Uri(uri));
            return new Bitmap(asset);
        }
        catch
        {
            return null;
        }
    }
}
