using System.Text.Json;
using System.Xml.Linq;

namespace DnSpy.App.Services;

/// <summary>Exports and imports <see cref="SavedBookmark"/> records as JSON or XML.</summary>
public static class BookmarksSerializer
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
    };

    public static bool IsXmlPath(string path) =>
        path.EndsWith(".xml", StringComparison.OrdinalIgnoreCase);

    public static string Serialize(IEnumerable<SavedBookmark> bookmarks, bool xml)
    {
        var list = bookmarks.ToList();
        if (!xml)
            return JsonSerializer.Serialize(list, JsonOptions);
        var root = new XElement("bookmarks", new XAttribute("version", "1"));
        foreach (var b in list)
        {
            var el = new XElement("bookmark",
                new XAttribute("id", b.Id ?? ""),
                new XAttribute("assemblyPath", b.AssemblyPath ?? ""),
                new XAttribute("moduleName", b.ModuleName ?? ""),
                new XAttribute("token", b.Token),
                new XAttribute("documentKey", b.DocumentKey ?? ""),
                new XAttribute("documentTitle", b.DocumentTitle ?? ""),
                new XAttribute("documentKind", b.DocumentKind ?? ""),
                new XAttribute("line", b.Line),
                new XAttribute("column", b.Column),
                new XAttribute("tokenLine", b.TokenLine),
                new XAttribute("lineOffset", b.LineOffset),
                new XAttribute("name", b.Name ?? ""),
                new XAttribute("enabled", b.Enabled));
            el.Add(new XElement("labels", string.Join(", ", b.Labels ?? new List<string>())));
            el.Add(new XElement("parameterTypes", (b.ParameterTypes ?? new List<string>()).Select(x => new XElement("item", x))));
            el.Add(new XElement("parameterNames", (b.ParameterNames ?? new List<string>()).Select(x => new XElement("item", x))));
            el.Add(new XElement("declaringType", b.DeclaringType ?? ""));
            el.Add(new XElement("namespace", b.Namespace ?? ""));
            el.Add(new XElement("returnType", b.ReturnType ?? ""));
            el.Add(new XElement("memberKind", b.MemberKind ?? ""));
            el.Add(new XElement("memberName", b.MemberName ?? ""));
            root.Add(el);
        }
        return new XDocument(new XDeclaration("1.0", "utf-8", null), root).ToString();
    }

    public static List<SavedBookmark> Deserialize(string text, bool xml)
    {
        if (!xml)
        {
            try
            {
                return JsonSerializer.Deserialize<List<SavedBookmark>>(text, JsonOptions) ?? new List<SavedBookmark>();
            }
            catch
            {
                return new List<SavedBookmark>();
            }
        }
        var result = new List<SavedBookmark>();
        try
        {
            var doc = XDocument.Parse(text);
            foreach (var el in doc.Root?.Elements("bookmark") ?? Enumerable.Empty<XElement>())
            {
                var labels = (el.Element("labels")?.Value ?? "")
                    .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
                result.Add(new SavedBookmark
                {
                    Id = (string?)el.Attribute("id") ?? Guid.NewGuid().ToString("N"),
                    AssemblyPath = (string?)el.Attribute("assemblyPath") ?? "",
                    ModuleName = (string?)el.Attribute("moduleName") ?? "",
                    Token = (int?)el.Attribute("token") ?? 0,
                    DocumentKey = (string?)el.Attribute("documentKey") ?? "",
                    DocumentTitle = (string?)el.Attribute("documentTitle") ?? "",
                    DocumentKind = (string?)el.Attribute("documentKind") ?? "",
                    Line = (int?)el.Attribute("line") ?? 1,
                    Column = (int?)el.Attribute("column") ?? 1,
                    TokenLine = (int?)el.Attribute("tokenLine") ?? 0,
                    LineOffset = (int?)el.Attribute("lineOffset") ?? 0,
                    Name = (string?)el.Attribute("name") ?? "",
                    Labels = labels,
                    Enabled = (bool?)el.Attribute("enabled") ?? true,
                    ParameterTypes = el.Element("parameterTypes")?.Elements("item").Select(x => x.Value).ToList() ?? new List<string>(),
                    ParameterNames = el.Element("parameterNames")?.Elements("item").Select(x => x.Value).ToList() ?? new List<string>(),
                    DeclaringType = el.Element("declaringType")?.Value ?? "",
                    Namespace = el.Element("namespace")?.Value ?? "",
                    ReturnType = el.Element("returnType")?.Value ?? "",
                    MemberKind = el.Element("memberKind")?.Value ?? "",
                    MemberName = el.Element("memberName")?.Value ?? "",
                });
            }
        }
        catch
        {
            // malformed XML import yields an empty set
        }
        return result;
    }

    public static void Export(IEnumerable<SavedBookmark> bookmarks, string path)
    {
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);
        File.WriteAllText(path, Serialize(bookmarks, IsXmlPath(path)));
    }

    public static List<SavedBookmark> Import(string path)
    {
        var text = File.ReadAllText(path);
        // Classic dnSpy exported bookmarks are dnSpy.xml settings documents (<settings><section _="...">).
        var trimmed = text.TrimStart();
        if (trimmed.StartsWith("<", StringComparison.Ordinal) &&
            trimmed.Contains("<settings", StringComparison.Ordinal) &&
            trimmed.Contains("EAA1BE38-7A55-44AF-AD93-5B7EE2327EDD", StringComparison.OrdinalIgnoreCase))
        {
            var settings = new AppSettings();
            LegacySettingsImporter.ImportFile(path, settings);
            return settings.Bookmarks;
        }
        var xml = IsXmlPath(path) || trimmed.StartsWith("<", StringComparison.Ordinal);
        return Deserialize(text, xml);
    }
}
