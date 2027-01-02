using System.Globalization;
using System.Xml.Linq;
using dnlib.DotNet;
using DnSpy.App.ViewModels;
using DnSpy.Extensions;

namespace DnSpy.App.Services;

/// <summary>Summary of a legacy dnSpy.xml import.</summary>
public sealed class LegacySettingsImportResult
{
    public bool Imported { get; set; }
    public string SourcePath { get; set; } = "";
    public int SectionsRead { get; set; }
    public int PropertiesApplied { get; set; }
    public int ExtensionSectionsImported { get; set; }
    public List<string> Warnings { get; set; } = new();

    public string Summary => Imported
        ? string.Format(Localization.T("Imported {0} setting(s) from {1} ({2} section(s))."), PropertiesApplied, Path.GetFileName(SourcePath), SectionsRead)
        : string.Format(Localization.T("No legacy settings imported from {0}."), SourcePath);
}

/// <summary>
/// Reads the classic dnSpy XML settings format:
/// <code>
/// &lt;settings&gt;
///   &lt;section _="071CF92D-ACFA-46A1-8EEF-DFAC1D01E644" AllowMoreThanOneInstance="true"&gt;
///     &lt;section _="FileList" name="Default"&gt;
///       &lt;section _="File" name="C:\foo.dll" type="..." /&gt;
///     &lt;/section&gt;
///   &lt;/section&gt;
/// &lt;/settings&gt;
/// </code>
/// Values use dnSpy's '©XXXX' escaping for control characters and the escape character itself.
/// </summary>
public static class LegacySettingsImporter
{
    private const string EscapeChar = "\u00A9";

    private static readonly Guid AppSettingsGuid = new("071CF92D-ACFA-46A1-8EEF-DFAC1D01E644");
    private static readonly Guid UiSettingsGuid = new("33E1988B-8EFF-4F4C-A064-FA99A7D0C64D");
    private static readonly Guid DocumentTreeViewSettingsGuid = new("3E04ABE0-FD5E-4938-B40C-F86AA0FA377D");
    private static readonly Guid TabServiceSettingsGuid = new("1ACE15FD-D689-40DC-B1E7-6EEC25B3116F");
    private static readonly Guid TabServiceLoaderGuid = new("53863C11-DF95-43F2-8F86-5E9DFCCE6893");
    private static readonly Guid ThemeSettingsGuid = new("34CF0AF5-D265-4393-BC68-9B8C9B8EA622");
    private static readonly Guid ThemeFontSettingsGuid = new("B744AE6D-24E0-47A3-ACF6-388ECCB1C65A");
    private static readonly Guid CultureSettingsGuid = new("4D05C47D-3F6A-429E-9CB3-232E10D45468");
    private static readonly Guid UpdateServiceGuid = new("611A864B-FD4E-4505-8C5F-0165CD09B77A");
    private static readonly Guid RecentFilesGuid = new("642B9276-3C9A-4EFE-9B3B-D62046824B18");
    private static readonly Guid DecompilerLanguageGuid = new("6A7E565D-DC09-4AAE-A7C8-E86A835FCBFC");
    private static readonly Guid CSharpDecompilerSettingsGuid = new("6745457F-254B-4B7B-90F1-F948F0721C3B");
    private static readonly Guid ILDecompilerSettingsGuid = new("DD6752B1-5336-4601-A9B2-0879E18AE9F3");
    private static readonly Guid BookmarkSettingsGuid = new("EAA1BE38-7A55-44AF-AD93-5B7EE2327EDD");
    private static readonly Guid BookmarkDisplaySettingsGuid = new("5E4C09BE-8239-4275-B797-DCBCE63AEFC4");
    private static readonly Guid BookmarkSyntaxSettingsGuid = new("0118143A-DAAA-4614-9DE4-034B028F791E");
    private static readonly Guid DebuggerSettingsGuid = new("91F1ED94-1BEA-4853-9240-B542A7D022CA");
    private static readonly Guid DebuggerBreakpointsGuid = new("FBC6039C-8A7A-49DC-9C32-52C1B73DE0A3");
    private static readonly Guid DebuggerModuleBreakpointsGuid = new("A7C5956E-593B-4B04-A237-F837CF17E44E");
    private static readonly Guid DebuggerExceptionsGuid = new("102DCD2E-BE0A-477C-B4D0-600C5CA28A6A");
    private static readonly Guid DebuggerWatchGuid = new("4052EF89-2381-4CD0-B296-A5497C204B98");
    private static readonly Guid DebuggerCallStackGuid = new("7280C4EB-1135-4F39-B6E0-57BD0A2454D6");
    private static readonly Guid DebuggerOutputLoggerGuid = new("87C84585-355B-4BF2-B5EE-C61BC1975552");
    private static readonly Guid AnalyzerSettingsGuid = new("0A9208EC-CFAB-41C2-82C6-FCDA44A8E684");
    private static readonly Guid StringSearcherSettingsGuid = new("9A826601-8DEA-4FC5-8A54-C40A1CF2AFBB");
    private static readonly Guid SearchSettingsGuid = new("68377C1D-228A-4317-AB10-11796F6DEB18");
    private static readonly Guid TabUiSettingsGuid = new("EB2D9511-93B9-4985-BB99-1758BF2A5ADE");
    private static readonly Guid OutputServiceSettingsGuid = new("64414B81-EF07-4DA1-9D21-1F625A6E0080");
    private static readonly Guid ExportToProjectSettingsGuid = new("EF5C4F77-AC84-413B-93AB-4773F0013514");

    private static readonly Guid SerializedDecompileTabContentGuid = new("DE0390B0-747C-4F53-9CFF-1D10B93DD5DD");
    private static readonly Guid SerializedAboutTabContentGuid = new("1C931C0F-D968-4664-B22D-87287A226EEC");
    private static readonly Guid NodeGuidRoot = new("E0D1E8A9-4470-4CB8-8DD7-11708EA6ED44");
    private static readonly Guid NodeGuidAssembly = new("AB10C139-2735-4595-9E47-2EE0EE247C6D");
    private static readonly Guid NodeGuidModule = new("597B3358-A6F5-47EA-B0D2-57EDD1208333");
    private static readonly Guid NodeGuidPeDocument = new("CBE3DD51-3C13-4E2D-92BB-6AAB6A64028A");
    private static readonly Guid NodeGuidUnknownDocument = new("3117F133-58FC-4BE3-ABA6-331D6C962701");
    private static readonly Guid NodeGuidNamespace = new("21FE74FA-4413-4F4F-964C-63DC966D66CC");
    private static readonly Guid NodeGuidType = new("EB18E75B-3627-405F-B7A0-B2F38FCDC071");
    private static readonly Guid NodeGuidField = new("B4CB8C07-A684-4AF5-8FA2-561DC3E63110");
    private static readonly Guid NodeGuidMethod = new("8CBBC53F-74AB-46C9-B6CB-796225D5E58A");
    private static readonly Guid NodeGuidProperty = new("38247C2D-AD67-4664-8118-01D21644031E");
    private static readonly Guid NodeGuidEvent = new("CA3F5F2B-560C-43BD-A3E5-CF504E2184A0");

    private static readonly Dictionary<Guid, string> OldThemeGuids = new()
    {
        [new Guid("64EFBB2C-0ACA-467C-8389-9FA350376F3F")] = "Dark",
        [new Guid("61AA341E-281D-4154-985F-C81E9269034B")] = "Blue",
        [new Guid("B3D71E74-C353-4206-9AD1-05847BE95CBE")] = "Light",
        [new Guid("D0EA082A-BF0D-439F-B396-547C29D97E37")] = "hc",
    };

    private static readonly Dictionary<Guid, string> OldLanguageGuids = new()
    {
        [new Guid("F5A318D4-4B2A-48D2-AE33-F4D2B1EFF4B0")] = "CSharp",
        [new Guid("4162DADA-67C3-4DE4-A5F3-6552C8353ECE")] = "CSharp",
        [new Guid("9EF276FD-3293-42A4-B48A-1D6A69086B3D")] = "IL",
        [new Guid("A4F35508-691F-4BD0-B74D-D5D5D1D0E8E6")] = "IL",
        [new Guid("CA52A515-12AE-4182-BC88-81ED037C3D32")] = "Mixed",
        [new Guid("B6849618-8239-4FBB-8DFF-D45EB023C193")] = "VisualBasic",
        [new Guid("BBA40092-76B2-4184-8E81-0F1E3ED14E72")] = "VisualBasic",
    };

    private static readonly Dictionary<string, string> OldToolWindowGuids = new(StringComparer.OrdinalIgnoreCase)
    {
        ["5495EE9F-1EF2-45F3-A320-22A89BFDF731"] = "Explorer",
        ["6C6DF6A3-2681-4A17-B81C-7EF8ABAC845C"] = "Explorer",
        ["90A45E97-727E-4F31-8692-06E19218D99A"] = "Output",
        ["0DD9693D-DA25-40A0-A9AC-4393D5819969"] = "Output",
        ["8E359BE0-C8CD-4CA7-B228-8C836219AF85"] = "Search",
        ["D2699C68-1A08-4522-9A2D-C5DF6002F5FC"] = "Search",
        ["5827D693-A5DF-4D65-B1F8-ACF249508A96"] = "Analyzer",
        ["6C62342D-8CBE-4EC4-9E05-828DDCCFE934"] = "Analyzer",
        ["FFD1F456-DC69-46D7-8C96-858B36C57BC3"] = "Repl",
        ["C0D88168-7750-4B15-AE72-215BFE214DA5"] = "Repl",
        ["8DBB0C94-6B10-4AC3-A715-CC4D478F7B67"] = "Repl",
        ["A13FFEAD-9F74-4456-9204-034EDBDE3244"] = "Bookmarks",
        ["0222FABA-6344-4DAE-966F-3FA5EA19598F"] = "Bookmarks",
        ["00EC8F82-086C-4305-A07D-CC43CB035905"] = "Debug",
    };

    private sealed class LegacySection
    {
        public string Name { get; init; } = "";
        public Dictionary<string, string> Attributes { get; } = new(StringComparer.OrdinalIgnoreCase);
        public List<LegacySection> Sections { get; } = new();

        public string? Get(string name) => Attributes.TryGetValue(name, out var value) ? value : null;
        public IEnumerable<LegacySection> SectionsNamed(string name) =>
            Sections.Where(s => string.Equals(s.Name, name, StringComparison.Ordinal));
        public LegacySection? FindSection(string name) => SectionsNamed(name).FirstOrDefault();
    }

    /// <summary>Finds the old dnSpy.xml settings file in the standard old app locations.</summary>
    public static string? FindLegacySettingsFile(string? profileDirectory = null, string? baseDirectory = null)
    {
        var candidates = new List<string>();
        void Add(string? dir)
        {
            if (string.IsNullOrWhiteSpace(dir))
                return;
            try { candidates.Add(Path.GetFullPath(Path.Combine(dir, "dnSpy.xml"))); }
            catch { }
        }
        Add(profileDirectory);
        Add(baseDirectory);
        Add(AppContext.BaseDirectory);
        try { Add(Directory.GetCurrentDirectory()); } catch { }
        try { Add(Path.GetDirectoryName(AppContext.BaseDirectory)); } catch { }
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        if (!string.IsNullOrWhiteSpace(appData))
            Add(Path.Combine(appData, "dnSpy"));
        // Old dnSpy also checks a portable dnSpy.xml next to the binary before %APPDATA%.
        cp(Environment.GetEnvironmentVariable("DNSPY_OLD_SETTINGS_FILE"));
        cp(Environment.GetEnvironmentVariable("DNSPY_LEGACY_SETTINGS_FILE"));
        foreach (var candidate in candidates.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                if (File.Exists(candidate))
                    return candidate;
            }
            catch { }
        }
        return null;

        void cp(string? path)
        {
            if (string.IsNullOrWhiteSpace(path))
                return;
            try
            {
                var full = Path.GetFullPath(path);
                candidates.Insert(0, full);
            }
            catch { }
        }
    }

    public static LegacySettingsImportResult ImportFile(string xmlPath, AppSettings settings, LegacySettingsService? legacySettings = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (string.IsNullOrWhiteSpace(xmlPath))
            return new LegacySettingsImportResult { SourcePath = xmlPath ?? "" };
        XDocument doc;
        try
        {
            doc = XDocument.Load(xmlPath, LoadOptions.None);
        }
        catch (Exception ex)
        {
            var failed = new LegacySettingsImportResult { Imported = false, SourcePath = xmlPath };
            failed.Warnings.Add(string.Format(Localization.T("Could not read legacy settings '{0}': {1}"), xmlPath, ex.Message));
            return failed;
        }
        return ImportDocument(doc, xmlPath, settings, legacySettings);
    }

    public static LegacySettingsImportResult ImportDocument(XDocument doc, string sourcePath, AppSettings settings, LegacySettingsService? legacySettings = null)
    {
        ArgumentNullException.ThrowIfNull(doc);
        ArgumentNullException.ThrowIfNull(settings);
        var result = new ImportResultBuilder(sourcePath);
        var root = doc.Root;
        if (root is null || !string.Equals(root.Name.LocalName, "settings", StringComparison.OrdinalIgnoreCase))
        {
            result.Warnings.Add(Localization.T("Not a dnSpy settings XML document (missing <settings> root)."));
            return result.Build(imported: false);
        }

        foreach (var element in root.Elements())
        {
            if (!string.Equals(element.Name.LocalName, "section", StringComparison.OrdinalIgnoreCase))
                continue;
            var section = ParseSection(element, 0, result);
            if (section is null)
                continue;
            result.SectionsRead++;
            if (!Guid.TryParse(section.Name, out var guid))
                continue;
            ApplySection(guid, section, settings, result);
            if (legacySettings is not null && !IsKnownBuiltInSection(guid))
                MigrateExtensionSection(guid, section, legacySettings, result);
        }
        // Backwards-compatible pseudo format used by an earlier importer: <section guid="..."><attribute name="...">value</attribute></section>
        foreach (var element in root.Elements().Where(e => string.Equals(e.Name.LocalName, "section", StringComparison.OrdinalIgnoreCase)))
        {
            if (element.Attribute("_") is not null)
                break;
            var guidAttr = element.Attribute("guid")?.Value;
            if (!Guid.TryParse(guidAttr, out var guid))
                continue;
            var attrs = element.Elements("attribute").Select(a => new
            {
                Name = a.Attribute("name")?.Value ?? "",
                Value = a.Value,
            }).Where(a => a.Name.Length > 0);
            var sec = new LegacySection { Name = guid.ToString() };
            foreach (var attr in attrs)
                sec.Attributes[attr.Name] = attr.Value;
            ApplySection(guid, sec, settings, result);
            if (legacySettings is not null && !IsKnownBuiltInSection(guid))
                MigrateExtensionSection(guid, sec, legacySettings, result);
        }
        ApplyDerived(settings);
        return result.Build(imported: true);
    }

    private static bool IsKnownBuiltInSection(Guid guid) =>
        guid == AppSettingsGuid || guid == UiSettingsGuid || guid == DocumentTreeViewSettingsGuid ||
        guid == TabServiceSettingsGuid || guid == TabServiceLoaderGuid || guid == ThemeSettingsGuid ||
        guid == ThemeFontSettingsGuid || guid == CultureSettingsGuid || guid == UpdateServiceGuid ||
        guid == RecentFilesGuid || guid == DecompilerLanguageGuid || guid == CSharpDecompilerSettingsGuid ||
        guid == ILDecompilerSettingsGuid || guid == BookmarkSettingsGuid || guid == BookmarkDisplaySettingsGuid ||
        guid == BookmarkSyntaxSettingsGuid || guid == DebuggerSettingsGuid || guid == DebuggerBreakpointsGuid ||
        guid == DebuggerModuleBreakpointsGuid || guid == DebuggerExceptionsGuid || guid == DebuggerWatchGuid ||
        guid == DebuggerCallStackGuid || guid == DebuggerOutputLoggerGuid || guid == AnalyzerSettingsGuid ||
        guid == StringSearcherSettingsGuid || guid == SearchSettingsGuid || guid == TabUiSettingsGuid ||
        guid == OutputServiceSettingsGuid || guid == ExportToProjectSettingsGuid;

    private static void MigrateExtensionSection(Guid guid, LegacySection section, LegacySettingsService legacySettings, ImportResultBuilder result)
    {
        var target = new LegacySettingsSection(guid.ToString("D"));
        foreach (var attr in section.Attributes)
            target.SetRaw(attr.Key, attr.Value);
        foreach (var child in section.Sections)
            target.AddChild(ConvertExtensionChild(child));
        legacySettings.ImportSection(guid, target);
        result.IncrementExtensionSectionsImported();
    }

    private static LegacySettingsSection ConvertExtensionChild(LegacySection section)
    {
        var target = new LegacySettingsSection(section.Name);
        foreach (var attr in section.Attributes)
            target.SetRaw(attr.Key, attr.Value);
        foreach (var child in section.Sections)
            target.AddChild(ConvertExtensionChild(child));
        return target;
    }

    private static void ApplyDerived(AppSettings settings)
    {
        // Legacy dump stores theme/settings in the old schema; the new profile uses display names.
        if (string.IsNullOrWhiteSpace(settings.Theme))
            settings.Theme = "Dark";
    }

    private sealed class ImportResultBuilder
    {
        private readonly LegacySettingsImportResult _result;
        public ImportResultBuilder(string sourcePath) => _result = new LegacySettingsImportResult { SourcePath = sourcePath };
        public int SectionsRead { get => _result.SectionsRead; set => _result.SectionsRead = value; }
        public int PropertiesApplied { get => _result.PropertiesApplied; set => _result.PropertiesApplied = value; }
        public List<string> Warnings => _result.Warnings;
        public void IncrementExtensionSectionsImported() => _result.ExtensionSectionsImported++;
        public LegacySettingsImportResult Build(bool imported)
        {
            _result.Imported = imported;
            return _result;
        }
    }

    private static LegacySection? ParseSection(XElement element, int depth, ImportResultBuilder result)
    {
        if (depth >= 100)
        {
            result.Warnings.Add(Localization.T("Legacy settings section depth exceeds limit; ignored nested section."));
            return null;
        }
        var name = Unescape((string?)element.Attribute("_")) ?? "";
        var section = new LegacySection { Name = name };
        foreach (var attr in element.Attributes())
        {
            if (attr.Name.LocalName == "_")
                continue;
            section.Attributes[attr.Name.LocalName] = Unescape(attr.Value) ?? "";
        }
        foreach (var child in element.Elements())
        {
            if (!string.Equals(child.Name.LocalName, "section", StringComparison.OrdinalIgnoreCase))
                continue;
            var parsed = ParseSection(child, depth + 1, result);
            if (parsed is not null)
                section.Sections.Add(parsed);
        }
        return section;
    }

    private static string? Unescape(string? value)
    {
        if (value is null)
            return null;
        if (value.IndexOf('\u00A9') < 0 && value.IndexOf('©') < 0)
            return value;
        var parts = value.Split('©');
        var sb = new System.Text.StringBuilder(value.Length);
        for (var i = 0; i < parts.Length; i++)
        {
            var part = parts[i];
            if (i == 0 || part.Length < 4)
            {
                sb.Append(part);
                continue;
            }
            var hex = part[..4];
            var rest = part[4..];
            if (int.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var code))
                sb.Append((char)code);
            else
                sb.Append(hex);
            sb.Append(rest);
        }
        return sb.ToString();
    }

    private static void ApplySection(Guid guid, LegacySection section, AppSettings settings, ImportResultBuilder result)
    {
        if (guid == AppSettingsGuid)
        {
            SetBool(section, "AllowMoreThanOneInstance", v => settings.AllowMoreThanOneInstance = v, result);
        }
        else if (guid == ThemeSettingsGuid)
        {
            var themeGuid = GetGuid(section, "ThemeGuid");
            if (themeGuid is { } tg)
            {
                if (OldThemeGuids.TryGetValue(tg, out var theme))
                    Apply(settings, "Theme", theme, result);
                else
                    Apply(settings, "Theme", tg.ToString("D"), result);
            }
            SetBool(section, "ShowAllThemes", v => settings.ShowAllThemes = v, result);
        }
        else if (guid == CultureSettingsGuid)
        {
            var uiName = section.Get("UIName");
            if (uiName is not null)
                Apply(settings, "UICulture", uiName, result);
        }
        else if (guid == TabServiceSettingsGuid)
        {
            SetBool(section, "RestoreAssemblies", v => settings.RestoreLastAssemblyOnStartup = v, result);
            SetBool(section, "RestoreTabs", v => settings.RestoreTabsOnStartup = v, result);
            SetBool(section, "DecompileFullType", v => settings.DecompileFullType = v, result);
        }
        else if (guid == UpdateServiceGuid)
        {
            SetBool(section, "CheckForUpdatesOnStartup", v => settings.CheckForUpdatesOnStartup = v, result);
        }
        else if (guid == RecentFilesGuid)
        {
            var recent = section.SectionsNamed("file")
                .Select(s => s.Get("name"))
                .Where(n => !string.IsNullOrWhiteSpace(n))
                .Select(n => n!)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Take(30)
                .ToList();
            if (recent.Count > 0)
            {
                settings.RecentFiles = recent;
                result.PropertiesApplied++;
            }
        }
        else if (guid == DocumentTreeViewSettingsGuid)
        {
            SetBool(section, "SyntaxHighlight", v => settings.ExplorerSyntaxHighlight = v, result);
            SetBool(section, "SingleClickExpandsTreeViewChildren", v => settings.ExplorerSingleClickExpand = v, result);
            SetBool(section, "ShowAssemblyVersion", v => settings.ExplorerShowAssemblyVersion = v, result);
            SetBool(section, "ShowAssemblyPublicKeyToken", v => settings.ExplorerShowAssemblyPublicKeyToken = v, result);
            SetBool(section, "ShowToken", v => settings.ExplorerShowMetadataTokens = v, result);
            if (TryInt(section.Get("FilterDraggedItems"), out var filter))
            {
                settings.ExplorerFilterDraggedItems = Math.Clamp(filter, 0, 2);
                result.PropertiesApplied++;
            }
            var order = new int[5];
            var gotAll = true;
            for (var i = 0; i < 5; i++)
            {
                if (!TryInt(section.Get("MemberKind" + i), out var kind))
                {
                    gotAll = false;
                    break;
                }
                order[i] = Math.Clamp(kind, 0, 4);
            }
            if (gotAll)
            {
                settings.SetExplorerMemberOrderValues(order);
                result.PropertiesApplied++;
            }
        }
        else if (guid == TabServiceLoaderGuid)
        {
            ApplyFileLists(section, settings, result);
            ApplySavedTabs(section, settings, result);
        }
        else if (guid == UiSettingsGuid)
        {
            ApplyWindowState(section, settings, result);
            ApplyMainWindowLayout(section, settings, result);
        }
        else if (guid == DecompilerLanguageGuid)
        {
            var langGuid = GetGuid(section, "LanguageGuid");
            if (langGuid is { } lg && OldLanguageGuids.TryGetValue(lg, out var language))
                Apply(settings, "Language", language, result);
        }
        else if (guid == CSharpDecompilerSettingsGuid)
        {
            var order = new int[5];
            var gotAll = true;
            for (var i = 0; i < 5; i++)
            {
                if (!TryInt(section.Get("DecompilationObject" + i), out var obj))
                {
                    gotAll = false;
                    break;
                }
                order[i] = Math.Clamp(obj, 0, 4);
            }
            if (gotAll)
            {
                settings.SetCSharpDecompilationOrderValues(order);
                result.PropertiesApplied++;
            }
            SetBool(section, "AnonymousMethods", v => settings.CSharpAnonymousMethods = v, result);
            SetBool(section, "ExpressionTrees", v => settings.CSharpExpressionTrees = v, result);
            SetBool(section, "YieldReturn", v => settings.CSharpYieldReturn = v, result);
            SetBool(section, "AsyncAwait", v => settings.CSharpAsyncAwait = v, result);
            SetBool(section, "QueryExpressions", v => settings.CSharpQueryExpressions = v, result);
            SetBool(section, "FullyQualifyAmbiguousTypeNames", v => settings.CSharpFullyQualifyAmbiguousTypeNames = v, result);
            SetBool(section, "FullyQualifyAllTypes", v => settings.CSharpFullyQualifyAllTypes = v, result);
            SetBool(section, "UseDebugSymbols", v => settings.UseDebugSymbols = v, result);
            SetBool(section, "ShowXmlDocumentation", v => settings.ShowXmlDocumentation = v, result);
            SetBool(section, "RemoveEmptyDefaultConstructors", v => settings.CSharpRemoveEmptyDefaultConstructors = v, result);
            SetBool(section, "ShowTokenAndRvaComments", v => settings.ShowTokenAndRvaComments = v, result);
            SetBool(section, "SortMembers", v => settings.CSharpSortMembers = v, result);
            SetBool(section, "ForceShowAllMembers", v => settings.CSharpForceShowAllMembers = v, result);
            SetBool(section, "SortSystemUsingStatementsFirst", v => settings.CSharpSortSystemUsingStatementsFirst = v, result);
            SetBool(section, "SortCustomAttributes", v => settings.CSharpSortCustomAttributes = v, result);
            SetBool(section, "UseSourceCodeOrder", v => settings.CSharpUseSourceCodeOrder = v, result);
            SetBool(section, "AllowFieldInitializers", v => settings.CSharpAllowFieldInitializers = v, result);
            SetBool(section, "OneCustomAttributePerLine", v => settings.CSharpOneCustomAttributePerLine = v, result);
            SetBool(section, "TypeAddInternalModifier", v => settings.CSharpTypeAddInternalModifier = v, result);
            SetBool(section, "MemberAddPrivateModifier", v => settings.CSharpMemberAddPrivateModifier = v, result);
            SetBool(section, "HexadecimalNumbers", v => settings.CSharpHexadecimalNumbers = v, result);
            SetBool(section, "EmitCalliAsInvocationExpression", v => settings.CSharpEmitCalliAsInvocationExpression = v, result);
            SetBool(section, "InsertParenthesesForReadability", v => settings.CSharpInsertParenthesesForReadability = v, result);
            SetBool(section, "ObjectOrCollectionInitializers", v => settings.CSharpObjectOrCollectionInitializers = v, result);
            SetBool(section, "IntroduceIncrementAndDecrement", v => settings.CSharpIntroduceIncrementAndDecrement = v, result);
            SetBool(section, "MakeAssignmentExpressions", v => settings.CSharpMakeAssignmentExpressions = v, result);
            SetBool(section, "AlwaysGenerateExceptionVariableForCatchBlocksUnlessTypeIsObject", v => settings.CSharpAlwaysGenerateExceptionVariableForCatchBlocksUnlessTypeIsObject = v, result);
            SetBool(section, "RemoveNewDelegateClass", v => settings.CSharpRemoveNewDelegateClass = v, result);
            if (section.Get("MaxArrayElements") is { } maxArray && TryInt(maxArray, out var maxArrayValue))
            {
                settings.CSharpMaxArrayElements = Math.Max(1, maxArrayValue);
                result.PropertiesApplied++;
            }
            if (section.Get("MaxStringLength") is { } maxString && TryInt(maxString, out var maxStringValue))
            {
                settings.CSharpMaxStringLength = Math.Max(1, maxStringValue);
                result.PropertiesApplied++;
            }
        }
        else if (guid == ILDecompilerSettingsGuid)
        {
            SetBool(section, "ShowILComments", v => settings.ILShowILComments = v, result);
            SetBool(section, "ShowXmlDocumentation", v => settings.ILShowXmlDocumentation = v, result);
            SetBool(section, "ShowTokenAndRvaComments", v => settings.ILShowTokenAndRvaComments = v, result);
            SetBool(section, "ShowILBytes", v => settings.ILShowInstructionBytes = v, result);
            SetBool(section, "SortMembers", v => settings.ILSortMembers = v, result);
            if (section.Get("ShowPdbInfo") is { } pdb && TryBool(pdb, out var showPdb))
            {
                Apply(settings, "ILShowLineNumbersAndFilenames", showPdb, result);
                Apply(settings, "ILShowSequencePoints", showPdb, result);
            }
            SetBool(section, "HexadecimalNumbers", v => settings.ILHexadecimalNumbers = v, result);
            if (section.Get("MaxStringLength") is { } ilMaxString && TryInt(ilMaxString, out var ilMaxStringValue))
            {
                settings.ILMaxStringLength = Math.Max(1, ilMaxStringValue);
                result.PropertiesApplied++;
            }
        }
        else if (guid == ThemeFontSettingsGuid)
        {
            ApplyFontSettings(section, settings, result);
        }
        else if (guid == BookmarkSettingsGuid)
        {
            ApplyBookmarks(section, settings, result);
        }
        else if (guid == BookmarkDisplaySettingsGuid)
        {
            SetBool(section, "ShowTokens", v => settings.BookmarksShowTokens = v, result);
            SetBool(section, "ShowModuleNames", v => settings.BookmarksShowModuleNames = v, result);
            SetBool(section, "ShowParameterTypes", v => settings.BookmarksShowParameterTypes = v, result);
            SetBool(section, "ShowParameterNames", v => settings.BookmarksShowParameterNames = v, result);
            SetBool(section, "ShowDeclaringTypes", v => settings.BookmarksShowDeclaringTypes = v, result);
            SetBool(section, "ShowReturnTypes", v => settings.BookmarksShowReturnTypes = v, result);
            SetBool(section, "ShowNamespaces", v => settings.BookmarksShowNamespaces = v, result);
            SetBool(section, "ShowIntrinsicTypeKeywords", v => settings.BookmarksShowIntrinsicTypeKeywords = v, result);
        }
        else if (guid == BookmarkSyntaxSettingsGuid)
        {
            SetBool(section, "SyntaxHighlight", v => settings.BookmarksSyntaxHighlight = v, result);
        }
        else if (guid == DebuggerSettingsGuid)
        {
            ApplyDebuggerSettings(section, settings, result);
        }
        else if (guid == DebuggerBreakpointsGuid)
        {
            ApplyDebuggerBreakpoints(section, settings, result);
        }
        else if (guid == DebuggerModuleBreakpointsGuid)
        {
            ApplyDebuggerModuleBreakpoints(section, settings, result);
        }
        else if (guid == DebuggerExceptionsGuid)
        {
            ApplyDebuggerExceptions(section, settings, result);
        }
        else if (guid == DebuggerWatchGuid)
        {
            ApplyDebuggerWatches(section, settings, result);
        }
        else if (guid == DebuggerCallStackGuid)
        {
            SetBool(section, "ShowReturnTypes", v => settings.DebuggerCallStackShowReturnType = v, result);
            SetBool(section, "ShowParameterTypes", v => settings.DebuggerCallStackShowParameterTypes = v, result);
            SetBool(section, "ShowParameterNames", v => settings.DebuggerCallStackShowParameterNames = v, result);
            SetBool(section, "ShowParameterValues", v => settings.DebuggerCallStackShowParameterValues = v, result);
            SetBool(section, "ShowModuleNames", v => settings.DebuggerCallStackShowModuleNames = v, result);
            SetBool(section, "ShowDeclaringTypes", v => settings.DebuggerCallStackShowDeclaringType = v, result);
            SetBool(section, "ShowNamespaces", v => settings.DebuggerCallStackShowNamespace = v, result);
            SetBool(section, "ShowIntrinsicTypeKeywords", v => settings.DebuggerCallStackShowIntrinsicKeywords = v, result);
            SetBool(section, "ShowTokens", v => settings.DebuggerCallStackShowTokens = v, result);
        }
        else if (guid == DebuggerOutputLoggerGuid)
        {
            SetBool(section, "ShowProgramOutputMessages", v => settings.DebuggerOutputShowProgramStdout = v, result);
            SetBool(section, "ShowModuleLoadMessages", v => settings.DebuggerOutputShowModuleEvents = v, result);
            SetBool(section, "ShowModuleUnloadMessages", v => settings.DebuggerOutputShowModuleEvents = v, result);
            SetBool(section, "ShowProcessExitMessages", v => settings.DebuggerOutputShowProcessEvents = v, result);
            SetBool(section, "ShowThreadExitMessages", v => settings.DebuggerOutputShowThreadEvents = v, result);
            SetBool(section, "ShowExceptionMessages", v => settings.DebuggerOutputShowExceptionEvents = v, result);
        }
        else if (guid == AnalyzerSettingsGuid)
        {
            SetBool(section, "SyntaxHighlight", v => settings.AnalyzerSyntaxHighlight = v, result);
            SetBool(section, "ShowToken", v => settings.AnalyzerShowTokens = v, result);
            SetBool(section, "SingleClickExpandsChildren", v => settings.AnalyzerSingleClickExpands = v, result);
        }
        else if (guid == StringSearcherSettingsGuid)
        {
            SetBool(section, "SearchCaseSensitive", v => settings.StringSearcherMatchCase = v, result);
            SetBool(section, "SearchIsRegex", v => settings.StringSearcherUseRegex = v, result);
            SetBool(section, "SearchMatchFormattedString", v => settings.StringSearcherMatchFormattedString = v, result);
        }
        else if (guid == SearchSettingsGuid)
        {
            SetBool(section, "SyntaxHighlight", v => settings.SearchSyntaxHighlight = v, result);
            SetBool(section, "MatchWholeWords", v => settings.SearchWholeWord = v, result);
            SetBool(section, "CaseSensitive", v => settings.SearchMatchCase = v, result);
            SetBool(section, "MatchAnySearchTerm", v => settings.SearchMatchAnyTerm = v, result);
            SetBool(section, "SearchDecompiledData", v => settings.SearchDecompiledData = v, result);
            SetBool(section, "SearchFrameworkAssemblies", v => settings.SearchFrameworkAssemblies = v, result);
            SetBool(section, "SearchCompilerGeneratedMembers", v => settings.SearchCompilerGeneratedMembers = v, result);
            if (TryInt(section.Get("SearchLocation"), out var location))
            {
                settings.SearchLocation = Math.Clamp(location, 0, 3);
                result.PropertiesApplied++;
            }
            if (TryInt(section.Get("SearchType"), out var searchType))
            {
                // Old SearchType.Any (22) maps to the new "Any" filter (index 0); common defs map by name.
                settings.SearchType = searchType switch
                {
                    0 => 1, // AssemblyDef
                    1 => 2, // ModuleDef
                    2 => 3, // Namespace
                    3 => 4, // TypeDef
                    4 => 5, // FieldDef
                    5 => 6, // MethodDef
                    6 => 7, // PropertyDef
                    7 => 8, // EventDef
                    8 => 9, // ParamDef
                    9 => 10, // Local
                    10 => 11, // ParamLocal
                    11 => 12, // AssemblyRef
                    12 => 13, // ModuleRef
                    13 => 14, // Resource
                    14 => 15, // GenericTypeDef
                    15 => 16, // NonGenericTypeDef
                    16 => 17, // EnumTypeDef
                    17 => 18, // InterfaceTypeDef
                    18 => 19, // ClassTypeDef
                    19 => 20, // StructTypeDef
                    20 => 21, // DelegateTypeDef
                    21 => 22, // Member
                    22 => 0, // Any
                    23 => 23, // Literal
                    _ => 0,
                };
                result.PropertiesApplied++;
            }
        }
        else if (guid == TabUiSettingsGuid || guid == OutputServiceSettingsGuid)
        {
            // Persisted only; no direct equivalent needed yet (selected output pane/tab defaults are recreated).
        }
        else if (guid == ExportToProjectSettingsGuid)
        {
            if (section.Get("ProjectVersion") is { } projectVersion)
            {
                var parsed = AppSettings.ParseExportToProjectVersion(projectVersion);
                Apply(settings, "ExportToProjectVersion", parsed.ToString(), result);
            }
        }
    }

    private static void ApplyFontSettings(LegacySection section, AppSettings settings, ImportResultBuilder result)
    {
        var themeGuid = Guid.TryParse(settings.Theme, out var customThemeGuid) && !OldThemeGuids.ContainsKey(customThemeGuid)
            ? customThemeGuid
            : GetGuid(new LegacySection { Attributes = { ["ThemeGuid"] = settings.Theme switch
            {
                "Blue" => "61AA341E-281D-4154-985F-C81E9269034B",
                "Light" => "B3D71E74-C353-4206-9AD1-05847BE95CBE",
                "hc" or "HighContrast" => "D0EA082A-BF0D-439F-B396-547C29D97E37",
                _ => "64EFBB2C-0ACA-467C-8389-9FA350376F3F",
            } } }, "ThemeGuid") ?? Guid.Empty;
        foreach (var category in section.SectionsNamed("ThemeFontSettings"))
        {
            var name = category.Get("name") ?? "";
            var fontSection = category.SectionsNamed("FontSettings")
                .FirstOrDefault(f => GetGuid(f, "theme-guid") == themeGuid)
                ?? category.SectionsNamed("FontSettings").FirstOrDefault();
            if (fontSection is null)
                continue;
            var family = fontSection.Get("font-family");
            TryDouble(fontSection.Get("font-size"), out var size);
            if (string.Equals(name, "text", StringComparison.OrdinalIgnoreCase))
            {
                if (!string.IsNullOrWhiteSpace(family))
                    Apply(settings, "EditorFontFamily", family.Trim(), result);
                if (size >= 1 && size <= 200)
                    Apply(settings, "FontSize", size, result);
            }
            else if (string.Equals(name, "OutputWindow", StringComparison.OrdinalIgnoreCase))
            {
                if (!string.IsNullOrWhiteSpace(family))
                    Apply(settings, "OutputFontFamily", family.Trim(), result);
                if (size >= 1 && size <= 200)
                    Apply(settings, "OutputFontSize", size, result);
            }
            else if (string.Equals(name, "HexEditor", StringComparison.OrdinalIgnoreCase))
            {
                if (!string.IsNullOrWhiteSpace(family))
                    Apply(settings, "HexFontFamily", family.Trim(), result);
                if (size >= 1 && size <= 200)
                    Apply(settings, "HexFontSize", size, result);
            }
        }
    }

    private static void ApplyWindowState(LegacySection section, AppSettings settings, ImportResultBuilder result)
    {
        var state = section.FindSection("SavedWindowState");
        if (state is null)
            return;
        if (state.Get("Bounds") is { } bounds && TryParseRect(bounds, out var left, out var top, out var width, out var height))
        {
            if (width >= 400)
                Apply(settings, "WindowWidth", width, result);
            if (height >= 300)
                Apply(settings, "WindowHeight", height, result);
            if (double.IsFinite(left))
                Apply(settings, "WindowLeft", left, result);
            if (double.IsFinite(top))
                Apply(settings, "WindowTop", top, result);
        }
        SetBool(state, "IsFullScreen", v => settings.WindowFullScreen = v, result);
        if (TryInt(state.Get("WindowState"), out var windowState))
        {
            // WPF WindowState: Normal=0, Minimized=1, Maximized=2.
            settings.WindowMaximized = windowState == 2;
            result.PropertiesApplied++;
        }
    }

    private static void ApplyMainWindowLayout(LegacySection section, AppSettings settings, ImportResultBuilder result)
    {
        var layout = section.FindSection("MainWindowControlState");
        if (layout is null)
            return;
        var existing = settings.ToolWindows.ToDictionary(t => t.Id, StringComparer.OrdinalIgnoreCase);
        foreach (var tw in layout.SectionsNamed("ToolWindow"))
        {
            var location = tw.Get("location");
            var side = location switch
            {
                "0" => "Left",
                "1" => "Right",
                "2" => "Top",
                "3" => "Bottom",
                _ => "Bottom",
            };
            var isHorizontal = !TryBool(tw.Get("is-horizontal"), out var horizontal) || horizontal;
            var orientation = isHorizontal ? "Horizontal" : "Vertical";
            var activeGroupIndex = TryInt(tw.Get("index"), out var groupIndexValue) ? groupIndexValue : 0;
            var groupSections = tw.SectionsNamed("Group").ToList();
            for (var groupOrder = 0; groupOrder < groupSections.Count; groupOrder++)
            {
                var groupSection = groupSections[groupOrder];
                var activeTabIndex = TryInt(groupSection.Get("index"), out var tabIndexValue) ? tabIndexValue : 0;
                var contents = groupSection.SectionsNamed("Content").Select(c => c.Get("g")).ToList();
                for (var contentIndex = 0; contentIndex < contents.Count; contentIndex++)
                {
                    var guid = contents[contentIndex];
                    if (string.IsNullOrWhiteSpace(guid) || !OldToolWindowGuids.TryGetValue(guid!, out var id))
                        continue;
                    if (!existing.TryGetValue(id, out var state))
                    {
                        state = new SavedToolWindowState { Id = id, Side = side, Visible = true };
                        existing[id] = state;
                        settings.ToolWindows.Add(state);
                    }
                    else
                    {
                        state.Side = side;
                        state.Visible = true;
                    }
                    state.Orientation = orientation;
                    state.GroupIndex = groupOrder;
                    state.GroupOrder = groupOrder;
                    state.IsActive = contentIndex == activeTabIndex;
                    state.GroupActive = groupOrder == activeGroupIndex;
                    result.PropertiesApplied++;
                }
            }
        }
        // Old saved explicit tool-window locations.
        foreach (var loc in layout.SectionsNamed("Location"))
        {
            var guid = loc.Get("g");
            if (string.IsNullOrWhiteSpace(guid) || !OldToolWindowGuids.TryGetValue(guid!, out var id))
                continue;
            if (!TryInt(loc.Get("l"), out var sideValue))
                continue;
            var side = sideValue switch { 0 => "Left", 1 => "Right", 2 => "Top", 3 => "Bottom", _ => "Bottom" };
            if (existing.TryGetValue(id, out var state))
                state.Side = side;
            else
            {
                state = new SavedToolWindowState { Id = id, Side = side, Visible = true };
                existing[id] = state;
                settings.ToolWindows.Add(state);
            }
            result.PropertiesApplied++;
        }
    }

    private static void ApplyFileLists(LegacySection section, AppSettings settings, ImportResultBuilder result)
    {
        var fileLists = section.FindSection("FileLists");
        if (fileLists is null)
            return;
        var selectedName = fileLists.Get("name");
        var lists = new List<SavedAssemblyList>();
        foreach (var listSection in fileLists.SectionsNamed("FileList"))
        {
            var name = listSection.Get("name") ?? "";
            var list = new SavedAssemblyList { Name = name };
            foreach (var file in listSection.SectionsNamed("File"))
            {
                var path = file.Get("name");
                if (string.IsNullOrWhiteSpace(path))
                    continue;
                var type = file.Get("type") ?? "";
                // Old DsDocumentInfoSerializer stores a type GUID: file (or omitted), GAC, refasm or user-file.
                // GAC entries are assembly full names; refasm entries are "fullname|path".
                string? resolvedPath = null;
                var isPlainFile = string.IsNullOrEmpty(type) ||
                    string.Equals(type, "file", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(type, "57E89016-3E28-43A2-88C0-42D067520C14", StringComparison.OrdinalIgnoreCase);
                if (isPlainFile)
                {
                    resolvedPath = path;
                }
                else if (string.Equals(type, "1A7BE658-FD95-46A9-BA03-A05D87161342", StringComparison.OrdinalIgnoreCase) ||
                         string.Equals(type, "gac", StringComparison.OrdinalIgnoreCase))
                {
                    resolvedPath = GacCatalog.FindInClassicGac(path!) ?? GacCatalog.FindInClassicGac(path!.Split('|', 2)[0]);
                }
                else if (string.Equals(type, "75AB0E5C-D1D7-4811-93E1-0AF26CE3856C", StringComparison.OrdinalIgnoreCase) ||
                         string.Equals(type, "refasm", StringComparison.OrdinalIgnoreCase))
                {
                    var sep = path!.IndexOf('|');
                    resolvedPath = sep >= 0 ? path[(sep + 1)..] : GacCatalog.FindInClassicGac(path);
                }
                else
                {
                    resolvedPath = File.Exists(path) ? path : null;
                }
                if (string.IsNullOrWhiteSpace(resolvedPath) || (!isPlainFile && !File.Exists(resolvedPath)))
                    continue;
                if (!list.Files.Contains(resolvedPath!, StringComparer.OrdinalIgnoreCase))
                    list.Files.Add(resolvedPath!);
            }
            if (!string.IsNullOrWhiteSpace(name))
                lists.Add(list);
        }
        if (lists.Count > 0)
        {
            foreach (var list in lists)
            {
                var idx = settings.SavedAssemblyLists.FindIndex(l => string.Equals(l.Name, list.Name, StringComparison.OrdinalIgnoreCase));
                if (idx >= 0)
                    settings.SavedAssemblyLists[idx] = list;
                else
                    settings.SavedAssemblyLists.Add(list);
                result.PropertiesApplied++;
            }
            var selected = lists.FirstOrDefault(l => string.Equals(l.Name, selectedName, StringComparison.Ordinal));
            if (selected is not null)
            {
                Apply(settings, "OpenListSelectedName", selected.Name, result);
                var existing = settings.SavedAssemblies;
                foreach (var file in selected.Files)
                {
                    if (!existing.Contains(file, StringComparer.OrdinalIgnoreCase))
                        existing.Add(file);
                }
            }
        }
        else if (!string.IsNullOrWhiteSpace(selectedName))
        {
            Apply(settings, "OpenListSelectedName", selectedName!, result);
        }
    }

    private static void ApplySavedTabs(LegacySection section, AppSettings settings, ImportResultBuilder result)
    {
        var tabs = new List<SavedTab>();
        var groups = new List<SavedTabGroup>();
        var moduleCache = new Dictionary<string, ModuleDefMD?>(StringComparer.OrdinalIgnoreCase);
        var groupIndex = 0;
        int mainActiveGroupIndex = -1;
        try
        {
            foreach (var tgw in section.SectionsNamed("TabGroupWindow"))
            {
                var name = tgw.Get("name") ?? "";
                var isHorizontal = !TryBool(tgw.Get("is-horizontal"), out var horizontal) || horizontal;
                var windowIndex = TryInt(tgw.Get("index"), out var wi) ? wi : -1;
                if (string.Equals(name, "Main", StringComparison.OrdinalIgnoreCase) && windowIndex >= 0)
                    mainActiveGroupIndex = windowIndex;
                var groupSections = tgw.SectionsNamed("TabGroup").ToList();
                for (var groupPosition = 0; groupPosition < groupSections.Count; groupPosition++)
                {
                    var group = groupSections[groupPosition];
                    var activeIndex = TryInt(group.Get("index"), out var ai) ? ai : 0;
                    groups.Add(new SavedTabGroup { Orientation = isHorizontal ? "Horizontal" : "Vertical" });
                    var tabIndex = 0;
                    foreach (var tab in group.SectionsNamed("Tab"))
                    {
                        var content = tab.FindSection("Content");
                        var contentGuidText = content?.Get("_g_");
                        var paths = tab.SectionsNamed("Path")
                            .Select(ParseSerializedPath)
                            .Where(p => p.Count > 0)
                            .ToList();
                        if (content is not null && Guid.TryParse(contentGuidText, out var contentGuid) && paths.Count > 0)
                        {
                            if (contentGuid == SerializedAboutTabContentGuid)
                            {
                                tabIndex++;
                                continue;
                            }
                            var names = paths[0];
                            string? assemblyPath = null;
                            string? nodeKind = null;
                            string? nodeFullName = null;
                            Guid leafGuid = Guid.Empty;
                            foreach (var (id, pathName) in names)
                            {
                                if (id == NodeGuidAssembly || id == NodeGuidModule || id == NodeGuidPeDocument || id == NodeGuidUnknownDocument)
                                {
                                    if (assemblyPath is null && !string.IsNullOrWhiteSpace(pathName))
                                        assemblyPath = ResolveClassicAssemblyPath(pathName);
                                    if (id == NodeGuidAssembly)
                                        nodeKind = "Assembly";
                                    else if (id == NodeGuidModule)
                                        nodeKind = "Module";
                                    leafGuid = id;
                                }
                                else if (id == NodeGuidNamespace)
                                {
                                    nodeKind = "Namespace";
                                    nodeFullName = pathName;
                                    leafGuid = id;
                                }
                                else if (id == NodeGuidType)
                                {
                                    nodeKind = "Type";
                                    nodeFullName = pathName;
                                    leafGuid = id;
                                }
                                else if (id == NodeGuidMethod)
                                {
                                    nodeKind = "Method";
                                    nodeFullName = pathName;
                                    leafGuid = id;
                                }
                                else if (id == NodeGuidField)
                                {
                                    nodeKind = "Field";
                                    nodeFullName = pathName;
                                    leafGuid = id;
                                }
                                else if (id == NodeGuidProperty)
                                {
                                    nodeKind = "Property";
                                    nodeFullName = pathName;
                                    leafGuid = id;
                                }
                                else if (id == NodeGuidEvent)
                                {
                                    nodeKind = "Event";
                                    nodeFullName = pathName;
                                    leafGuid = id;
                                }
                                else if (id != NodeGuidRoot)
                                {
                                    // Resource/custom node GUIDs still store a readable name; let restore match by it.
                                    if (!string.IsNullOrWhiteSpace(pathName))
                                    {
                                        nodeKind ??= "Resource";
                                        nodeFullName = pathName;
                                        leafGuid = id;
                                    }
                                }
                            }
                            if (string.IsNullOrWhiteSpace(assemblyPath))
                            {
                                tabIndex++;
                                continue;
                            }
                            if (nodeKind is "Assembly" or "Module")
                            {
                                // Assembly/module leaf nodes open the assembly summary; keep a friendly lookup name.
                                nodeFullName = nodeKind == "Assembly"
                                    ? Path.GetFileNameWithoutExtension(assemblyPath)
                                    : (nodeFullName ?? Path.GetFileName(assemblyPath));
                            }
                            var language = ParseSerializedTabLanguage(content);
                            var documentKind = language switch
                            {
                                "IL" => "IL",
                                "VisualBasic" => "VisualBasic",
                                "Mixed" => "Mixed",
                                _ => "CSharp",
                            };
                            var token = ResolveLegacyNodeToken(assemblyPath, nodeKind, nodeFullName, moduleCache);
                            var zoom = 100.0;
                            if (TryDouble(tab.FindSection("TabUI")?.Get("zoom"), out var classicZoom) && classicZoom > 0)
                            {
                                zoom = classicZoom <= 10 ? classicZoom * 100 : classicZoom;
                                zoom = Math.Clamp(zoom, 20, 400);
                            }
                            int? caretChar = null;
                            int? topLineChar = null;
                            var ui = tab.FindSection("UI");
                            if (ui is not null)
                            {
                                if (TryInt(ui.Get("CaretPosition"), out var cp) && cp >= 0)
                                    caretChar = cp;
                                if (TryInt(ui.Get("TopLinePosition"), out var tp) && tp >= 0)
                                    topLineChar = tp;
                            }
                            tabs.Add(new SavedTab
                            {
                                AssemblyPath = assemblyPath!,
                                NodeToken = token,
                                NodeFullName = nodeFullName ?? "",
                                NodeKind = nodeKind ?? "",
                                DocumentKind = documentKind,
                                Language = language,
                                ZoomLevel = zoom,
                                CaretCharOffset = caretChar,
                                TopLineCharOffset = topLineChar,
                                IsActive = tabIndex == activeIndex,
                                GroupIndex = Math.Max(0, groupIndex),
                            });
                        }
                        else
                        {
                            // Older importer fallback: auto-loaded <File> entries stored directly under <Tab>.
                            var files = tab.SectionsNamed("File")
                                .Select(f =>
                                {
                                    var fileName = f.Get("name") ?? "";
                                    var type = f.Get("type") ?? "";
                                    if (string.IsNullOrEmpty(type) ||
                                        string.Equals(type, "file", StringComparison.OrdinalIgnoreCase) ||
                                        string.Equals(type, "57E89016-3E28-43A2-88C0-42D067520C14", StringComparison.OrdinalIgnoreCase))
                                        return fileName;
                                    if (string.Equals(type, "75AB0E5C-D1D7-4811-93E1-0AF26CE3856C", StringComparison.OrdinalIgnoreCase))
                                    {
                                        var sep = fileName.IndexOf('|');
                                        return sep >= 0 ? fileName[(sep + 1)..] : "";
                                    }
                                    if (string.Equals(type, "1A7BE658-FD95-46A9-BA03-A05D87161342", StringComparison.OrdinalIgnoreCase))
                                        return GacCatalog.FindInClassicGac(fileName) ?? "";
                                    return "";
                                })
                                .Where(n => !string.IsNullOrWhiteSpace(n))
                                .ToList();
                            foreach (var file in files)
                            {
                                if (!Path.IsPathRooted(file) && !File.Exists(file))
                                    continue;
                                tabs.Add(new SavedTab
                                {
                                    AssemblyPath = file,
                                    IsActive = tabIndex == activeIndex,
                                    GroupIndex = Math.Max(0, groupIndex),
                                });
                            }
                        }
                        tabIndex++;
                    }
                    groupIndex++;
                }
            }
        }
        finally
        {
            foreach (var module in moduleCache.Values)
            {
                try { module?.Dispose(); } catch { }
            }
        }
        if (tabs.Count > 0)
        {
            foreach (var tab in tabs)
            {
                if (!settings.SavedTabs.Any(t => string.Equals(t.AssemblyPath, tab.AssemblyPath, StringComparison.OrdinalIgnoreCase) &&
                                                 t.NodeToken == tab.NodeToken &&
                                                 string.Equals(t.NodeFullName, tab.NodeFullName, StringComparison.Ordinal) &&
                                                 string.Equals(t.NodeKind, tab.NodeKind, StringComparison.Ordinal) &&
                                                 string.Equals(t.DocumentKind, tab.DocumentKind, StringComparison.Ordinal) &&
                                                 string.Equals(t.Language, tab.Language, StringComparison.Ordinal) &&
                                                 t.GroupIndex == tab.GroupIndex))
                    settings.SavedTabs.Add(tab);
            }
            result.PropertiesApplied++;
        }
        if (groups.Count > 0)
        {
            settings.SavedTabGroups = groups;
            result.PropertiesApplied++;
        }
        if (mainActiveGroupIndex >= 0)
            settings.SavedActiveTabGroupIndex = Math.Max(0, mainActiveGroupIndex);
    }

    private static List<(Guid Id, string Name)> ParseSerializedPath(LegacySection pathSection)
    {
        var names = new List<(Guid Id, string Name)>();
        foreach (var nameSection in pathSection.SectionsNamed("Name"))
        {
            var id = GetGuid(nameSection, "id") ?? Guid.Empty;
            var name = nameSection.Get("name") ?? "";
            if (id == Guid.Empty && string.IsNullOrWhiteSpace(name))
                continue;
            names.Add((id, name));
        }
        return names;
    }

    private static string ParseSerializedTabLanguage(LegacySection content)
    {
        var text = content.Get("Language") ?? "";
        if (Guid.TryParse(text, out var languageGuid) && OldLanguageGuids.TryGetValue(languageGuid, out var mapped))
            return mapped;
        var trimmed = text.Trim();
        if (string.Equals(trimmed, "CSharp", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(trimmed, "C#", StringComparison.OrdinalIgnoreCase))
            return "CSharp";
        if (string.Equals(trimmed, "IL", StringComparison.OrdinalIgnoreCase))
            return "IL";
        if (string.Equals(trimmed, "VisualBasic", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(trimmed, "VB", StringComparison.OrdinalIgnoreCase))
            return "VisualBasic";
        if (string.Equals(trimmed, "Mixed", StringComparison.OrdinalIgnoreCase))
            return "Mixed";
        return "CSharp";
    }

    private static string ResolveClassicAssemblyPath(string rawPath)
    {
        var text = rawPath.Trim().Trim('"');
        if (text.Length == 0)
            return text;
        try
        {
            if (File.Exists(text))
                return Path.GetFullPath(text);
        }
        catch { }
        try
        {
            // Classic dnSpy NodePathName stores document filenames uppercased. Resolve case-insensitively
            // so migrated tabs still find files on case-sensitive filesystems.
            if (Path.IsPathRooted(text))
            {
                var root = Path.GetPathRoot(text);
                if (!string.IsNullOrEmpty(root))
                {
                    var segments = text[root.Length..].Split(new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar }, StringSplitOptions.RemoveEmptyEntries);
                    var current = root;
                    foreach (var segment in segments)
                    {
                        var direct = Path.Combine(current, segment);
                        if (File.Exists(direct) || Directory.Exists(direct))
                        {
                            current = direct;
                            continue;
                        }
                        if (!Directory.Exists(current))
                            break;
                        string? found = null;
                        try { found = Directory.EnumerateFileSystemEntries(current).FirstOrDefault(e => string.Equals(Path.GetFileName(e), segment, StringComparison.OrdinalIgnoreCase)); } catch { }
                        if (found is null)
                        {
                            current = direct;
                            break;
                        }
                        current = found;
                    }
                    if (File.Exists(current))
                        return Path.GetFullPath(current);
                }
            }
        }
        catch { }
        return text;
    }

    private static int ResolveLegacyNodeToken(string assemblyPath, string? nodeKind, string? nodeFullName,
        Dictionary<string, ModuleDefMD?> moduleCache)
    {
        if (string.IsNullOrWhiteSpace(assemblyPath) || string.IsNullOrWhiteSpace(nodeFullName) || string.IsNullOrWhiteSpace(nodeKind))
            return 0;
        if (nodeKind is "Assembly" or "Module" or "Namespace" or "Folder" or "Resource")
            return 0;
        if (!File.Exists(assemblyPath))
            return 0;
        try
        {
            if (!moduleCache.TryGetValue(assemblyPath, out var module))
            {
                module = ModuleDefMD.Load(assemblyPath, new ModuleCreationOptions { TryToLoadPdbFromDisk = false });
                moduleCache[assemblyPath] = module;
            }
            if (module is null)
                return 0;
            return nodeKind switch
            {
                "Type" => FindType(module, nodeFullName!) is { } type ? unchecked((int)type.MDToken.Raw) : 0,
                "Method" => module.GetTypes().SelectMany(t => t.Methods).FirstOrDefault(m => string.Equals(m.FullName, nodeFullName, StringComparison.Ordinal)) is { } method ? unchecked((int)method.MDToken.Raw) : 0,
                "Field" => module.GetTypes().SelectMany(t => t.Fields).FirstOrDefault(f => string.Equals(f.FullName, nodeFullName, StringComparison.Ordinal)) is { } field ? unchecked((int)field.MDToken.Raw) : 0,
                "Property" => module.GetTypes().SelectMany(t => t.Properties).FirstOrDefault(p => string.Equals(p.FullName, nodeFullName, StringComparison.Ordinal)) is { } prop ? unchecked((int)prop.MDToken.Raw) : 0,
                "Event" => module.GetTypes().SelectMany(t => t.Events).FirstOrDefault(e => string.Equals(e.FullName, nodeFullName, StringComparison.Ordinal)) is { } ev ? unchecked((int)ev.MDToken.Raw) : 0,
                _ => 0,
            };
        }
        catch
        {
            return 0;
        }
    }

    private static TypeDef? FindType(ModuleDefMD module, string name)
    {
        foreach (var type in module.GetTypes())
        {
            var ns = type.Namespace?.String ?? "";
            var simple = type.Name?.String ?? "";
            var nsName = ns.Length > 0 ? ns + "." + simple : simple;
            if (string.Equals(nsName, name, StringComparison.Ordinal) ||
                string.Equals(type.FullName, name, StringComparison.Ordinal) ||
                string.Equals(simple, name, StringComparison.Ordinal))
                return type;
        }
        return null;
    }

    private static void ApplyBookmarks(LegacySection section, AppSettings settings, ImportResultBuilder result)
    {
        foreach (var bm in section.SectionsNamed("Bookmark"))
        {
            var bml = bm.FindSection("BML");
            if (bml is null)
                continue;
            var assemblyFullName = bml.Get("AssemblyFullName") ?? "";
            var moduleName = bml.Get("ModuleName") ?? "";
            if (!TryUInt(bml.Get("Token"), out var token))
                continue;
            var tokenString = bml.Get("TokenString") ?? "";
            var assemblyPath = ResolveAssemblyPath(assemblyFullName, moduleName);
            var bookmark = new SavedBookmark
            {
                Id = Guid.NewGuid().ToString("N"),
                AssemblyPath = assemblyPath ?? assemblyFullName,
                ModuleName = moduleName,
                Token = unchecked((int)token),
                DocumentKey = "",
                DocumentTitle = string.IsNullOrWhiteSpace(tokenString) ? moduleName : tokenString,
                Line = 1,
                Column = 1,
                Name = bm.Get("Name") ?? "",
                Labels = (bm.Get("Labels") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList(),
                Enabled = TryBool(bm.Get("IsEnabled"), out var enabled) ? enabled : true,
                MemberName = tokenString,
            };
            if (!string.IsNullOrWhiteSpace(assemblyFullName))
            {
                var simpleName = assemblyFullName.Split(',', 2)[0].Trim();
                bookmark.ModuleName = string.IsNullOrWhiteSpace(moduleName) ? simpleName : moduleName;
            }
            settings.Bookmarks.Add(bookmark);
            result.PropertiesApplied++;
        }
    }

    private static string? ResolveAssemblyPath(string assemblyFullName, string moduleName)
    {
        if (string.IsNullOrWhiteSpace(assemblyFullName))
            return null;
        try
        {
            var simpleName = assemblyFullName.Split(',', 2)[0].Trim();
            if (string.IsNullOrWhiteSpace(simpleName))
                return null;
            foreach (var dir in new[] { AppContext.BaseDirectory, Directory.GetCurrentDirectory() })
            {
                var candidate = Path.Combine(dir, simpleName + ".dll");
                if (File.Exists(candidate))
                    return candidate;
            }
            // Classic .NET Framework / Mono GAC lookup.
            var gacPath = GacCatalog.FindInClassicGac(assemblyFullName);
            if (!string.IsNullOrEmpty(gacPath))
                return gacPath;
        }
        catch { }
        return null;
    }

    private static void ApplyDebuggerSettings(LegacySection section, AppSettings settings, ImportResultBuilder result)
    {
        SetBool(section, "UseHexadecimal", v => settings.DebuggerUseHexadecimal = v, result);
        SetBool(section, "SyntaxHighlight", v => settings.DebuggerSyntaxHighlight = v, result);
        SetBool(section, "UseDigitSeparators", v => settings.DebuggerUseDigitSeparators = v, result);
        SetBool(section, "AutoOpenLocalsWindow", v => settings.DebuggerAutoOpenLocalsWindow = v, result);
        SetBool(section, "UseMemoryModules", v => settings.DebuggerUseMemoryModules = v, result);
        SetBool(section, "PropertyEvalAndFunctionCalls", v => settings.DebuggerPropertyEvalAndFunctionCalls = v, result);
        SetBool(section, "UseStringConversionFunction", v => settings.DebuggerUseStringConversionFunction = v, result);
        SetBool(section, "PreventManagedDebuggerDetection", v => settings.DebuggerPreventManagedDebuggerDetection = v, result);
        SetBool(section, "AntiIsDebuggerPresent", v => settings.DebuggerAntiIsDebuggerPresent = v, result);
        SetBool(section, "AntiCheckRemoteDebuggerPresent", v => settings.DebuggerAntiCheckRemoteDebuggerPresent = v, result);
        SetBool(section, "AntiNtRaiseHardError", v => settings.DebuggerAntiNtRaiseHardError = v, result);
        SetBool(section, "AntiCloseHandle", v => settings.DebuggerAntiCloseHandle = v, result);
        SetBool(section, "IgnoreBreakInstructions", v => settings.DebuggerIgnoreBreakInstructions = v, result);
        SetBool(section, "BreakAllProcesses", v => settings.DebuggerBreakAllProcesses = v, result);
        SetBool(section, "EnableManagedDebuggingAssistants", v => settings.DebuggerEnableManagedDebuggingAssistants = v, result);
        SetBool(section, "EnableJustMyCodeDebugging", v => settings.DebuggerEnableJustMyCodeDebugging = v, result);
        SetBool(section, "StepOverCodeInSystemModules", v => settings.DebuggerStepOverCodeInSystemModules = v, result);
        SetBool(section, "OnlyStepIntoCodeInPrimaryModule", v => settings.DebuggerOnlyStepIntoCodeInPrimaryModule = v, result);
        SetBool(section, "HighlightChangedVariables", v => settings.DebuggerHighlightChangedVariables = v, result);
        SetBool(section, "ShowRawStructureOfObjects", v => settings.DebuggerShowRawStructureOfObjects = v, result);
        SetBool(section, "SortParameters", v => settings.DebuggerSortParameters = v, result);
        SetBool(section, "SortLocals", v => settings.DebuggerSortLocals = v, result);
        SetBool(section, "GroupParametersAndLocalsTogether", v => settings.DebuggerGroupParametersAndLocalsTogether = v, result);
        SetBool(section, "ShowCompilerGeneratedVariables", v => settings.DebuggerShowCompilerGeneratedVariables = v, result);
        SetBool(section, "ShowDecompilerGeneratedVariables", v => settings.DebuggerShowDecompilerGeneratedVariables = v, result);
        SetBool(section, "HideCompilerGeneratedMembers", v => settings.DebuggerHideCompilerGeneratedMembers = v, result);
        SetBool(section, "RespectHideMemberAttributes", v => settings.DebuggerRespectHideMemberAttributes = v, result);
        SetBool(section, "HideDeprecatedError", v => settings.DebuggerHideDeprecatedError = v, result);
        SetBool(section, "SuppressJITOptimization_SystemModules", v => settings.DebuggerSuppressJITOptimizationSystemModules = v, result);
        SetBool(section, "SuppressJITOptimization_ProgramModules", v => settings.DebuggerSuppressJITOptimizationProgramModules = v, result);
        SetBool(section, "FocusActiveProcess", v => settings.DebuggerFocusActiveProcess = v, result);
        SetBool(section, "FocusDebuggerWhenProcessBreaks", v => settings.DebuggerFocusDebuggerWhenProcessBreaks = v, result);
        SetBool(section, "ShowReturnValues", v => settings.DebuggerShowReturnValues = v, result);
        SetBool(section, "RedirectGuiConsoleOutput", v => settings.DebuggerRedirectGuiConsoleOutput = v, result);
        SetBool(section, "ShowOnlyPublicMembers", v => settings.DebuggerShowOnlyPublicMembers = v, result);
        SetBool(section, "ShowRawLocals", v => settings.DebuggerShowRawLocals = v, result);
        SetBool(section, "AsyncDebugging", v => settings.DebuggerAsyncDebugging = v, result);
        SetBool(section, "StepOverPropertiesAndOperators", v => settings.DebuggerStepOverPropertiesAndOperators = v, result);
        SetBool(section, "IgnoreUnhandledExceptions", v => settings.DebuggerIgnoreUnhandledExceptions = v, result);
        SetBool(section, "FullString", v => settings.DebuggerFullString = v, result);
    }

    private static void ApplyDebuggerBreakpoints(LegacySection section, AppSettings settings, ImportResultBuilder result)
    {
        foreach (var bp in section.SectionsNamed("Breakpoint"))
        {
            var bpl = bp.FindSection("BPL");
            if (bpl is null)
                continue;
            var method = bpl.Get("Method") ?? "";
            var module = bpl.Get("ModuleName") ?? "";
            var token = bpl.Get("Token") ?? "";
            var functionName = !string.IsNullOrWhiteSpace(method)
                ? method
                : (!string.IsNullOrWhiteSpace(module) ? $"{module}!{token}" : "");
            if (string.IsNullOrWhiteSpace(functionName))
                continue;
            var enabled = TryBool(bp.Get("IsEnabled"), out var en) ? en : true;
            var conditionSection = bp.FindSection("Condition");
            var condition = conditionSection?.Get("Condition");
            var conditionKind = TryInt(conditionSection?.Get("Kind"), out var ck) ? ck : 0;
            var hitSection = bp.FindSection("HitCount");
            string? hitCondition = null;
            if (hitSection is not null && TryInt(hitSection.Get("Count"), out var count))
            {
                var kind = TryInt(hitSection.Get("Kind"), out var hk) ? hk : 0;
                hitCondition = kind switch
                {
                    0 => "=" + count,
                    1 => count + " % 0",
                    2 => ">=" + count,
                    _ => "=" + count,
                };
            }
            var traceSection = bp.FindSection("Trace");
            var logMessage = traceSection?.Get("Message");
            var continueOnHit = TryBool(traceSection?.Get("Continue"), out var cont) ? cont : true;
            var filter = bp.FindSection("Filter")?.Get("Filter");
            var labels = (bp.Get("Labels") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
            if (labels.Count == 0)
                labels = new List<string>();
            settings.DebuggerBreakpoints.Add(new SavedDebugBreakpoint
            {
                FilePath = "",
                Line = 0,
                FunctionName = functionName,
                Condition = condition,
                HitCondition = hitCondition,
                LogMessage = logMessage,
                Labels = labels.Count == 0 ? null : string.Join(", ", labels),
                Filter = filter,
                Enabled = enabled,
                ConditionKind = conditionKind == 1 ? 1 : 0,
                ContinueOnHit = continueOnHit,
            });
            result.PropertiesApplied++;
        }
    }

    private static void ApplyDebuggerModuleBreakpoints(LegacySection section, AppSettings settings, ImportResultBuilder result)
    {
        foreach (var bp in section.SectionsNamed("Breakpoint"))
        {
            var moduleName = bp.Get("ModuleName");
            if (string.IsNullOrWhiteSpace(moduleName))
                continue;
            settings.DebuggerModuleBreakpoints.Add(new SavedDebuggerModuleBreakpoint
            {
                NamePattern = moduleName!,
                Enabled = TryBool(bp.Get("IsEnabled"), out var en) ? en : true,
                Order = TryInt(bp.Get("Order"), out var order) ? order : 0,
                Kind = 0,
            });
            result.PropertiesApplied++;
        }
    }

    private static void ApplyDebuggerExceptions(LegacySection section, AppSettings settings, ImportResultBuilder result)
    {
        foreach (var category in section.SectionsNamed("Category"))
        {
            var categoryName = category.Get("Name") ?? "";
            foreach (var ex in category.SectionsNamed("Exception"))
            {
                if (TryInt(ex.Get("DiffType"), out var diffType) && diffType == 1)
                    continue; // removed default exception; new settings only store overrides
                if (!TryInt(ex.Get("IdKind"), out var idKind))
                    continue;
                var name = ex.Get("Name") ?? "";
                int? code = TryInt(ex.Get("Code"), out var c) ? c : null;
                var displayName = !string.IsNullOrWhiteSpace(name) ? name : (code is not null ? "0x" + code.Value.ToString("X8") : "");
                if (string.IsNullOrWhiteSpace(displayName))
                    continue;
                var flags = TryInt(ex.Get("Flags"), out var f) ? f : 0;
                var conditions = new List<DebuggerExceptionCondition>();
                foreach (var cond in ex.SectionsNamed("Conditions"))
                {
                    var condition = cond.Get("Condition") ?? "";
                    if (string.IsNullOrWhiteSpace(condition))
                        continue;
                    var type = TryInt(cond.Get("Type"), out var ct) ? ct : 0;
                    conditions.Add(new DebuggerExceptionCondition(
                        type == 1 ? DebuggerExceptionConditionKind.ModuleNameNotEquals : DebuggerExceptionConditionKind.ModuleNameEquals,
                        condition));
                }
                settings.DebuggerExceptionSettings.Add(new SavedDebuggerExceptionSetting
                {
                    Name = displayName,
                    Category = categoryName,
                    IsDefault = idKind == 0,
                    BreakWhenThrown = (flags & 1) != 0,
                    Description = ex.Get("Description"),
                    Code = code,
                    Conditions = conditions,
                });
                result.PropertiesApplied++;
            }
        }
    }

    private static void ApplyDebuggerWatches(LegacySection section, AppSettings settings, ImportResultBuilder result)
    {
        var watches = new[] { settings.DebuggerWatch1, settings.DebuggerWatch2, settings.DebuggerWatch3, settings.DebuggerWatch4 };
        foreach (var watch in section.SectionsNamed("Watch"))
        {
            var index = TryInt(watch.Get("Index"), out var i) ? i : -1;
            if (index < 0 || index >= watches.Length)
                continue;
            var list = watches[index];
            foreach (var expr in watch.SectionsNamed("Expression"))
            {
                var value = expr.Get("Value");
                if (string.IsNullOrWhiteSpace(value))
                    continue;
                if (!list.Contains(value!, StringComparer.Ordinal))
                {
                    list.Add(value!);
                    result.PropertiesApplied++;
                }
            }
        }
    }

    private static void Apply(AppSettings settings, string propertyName, object value, ImportResultBuilder result)
    {
        var prop = typeof(AppSettings).GetProperty(propertyName, System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance);
        if (prop is null || !prop.CanWrite)
            return;
        try
        {
            if (value is IConvertible && prop.PropertyType != value.GetType())
                value = Convert.ChangeType(value, Nullable.GetUnderlyingType(prop.PropertyType) ?? prop.PropertyType, CultureInfo.InvariantCulture);
            prop.SetValue(settings, value);
            result.PropertiesApplied++;
        }
        catch (Exception ex)
        {
            result.Warnings.Add(string.Format(Localization.T("Could not apply {0}: {1}"), propertyName, ex.Message));
        }
    }

    private static void SetBool(LegacySection section, string name, Action<bool> setter, ImportResultBuilder result)
    {
        if (TryBool(section.Get(name), out var value))
        {
            setter(value);
            result.PropertiesApplied++;
        }
    }

    private static bool TryBool(string? text, out bool value)
    {
        value = false;
        return !string.IsNullOrWhiteSpace(text) && bool.TryParse(text.Trim(), out value);
    }

    private static bool TryInt(string? text, out int value)
    {
        value = 0;
        if (string.IsNullOrWhiteSpace(text))
            return false;
        return int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
    }

    private static bool TryUInt(string? text, out uint value)
    {
        value = 0;
        if (string.IsNullOrWhiteSpace(text))
            return false;
        var s = text.Trim();
        if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            return uint.TryParse(s[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out value);
        return uint.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out value) ||
               uint.TryParse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out value);
    }

    private static bool TryDouble(string? text, out double value)
    {
        value = 0;
        if (string.IsNullOrWhiteSpace(text))
            return false;
        return double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out value);
    }

    private static Guid? GetGuid(LegacySection section, string name)
    {
        var text = section.Get(name);
        return Guid.TryParse(text, out var guid) ? guid : null;
    }

    private static bool TryParseRect(string text, out double left, out double top, out double width, out double height)
    {
        left = top = width = height = 0;
        var parts = text.Split(',', StringSplitOptions.TrimEntries);
        if (parts.Length != 4)
            return false;
        return double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out left) &&
               double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out top) &&
               double.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out width) &&
               double.TryParse(parts[3], NumberStyles.Float, CultureInfo.InvariantCulture, out height);
    }
}

internal static class LegacyImportResultExtensions
{
    public static LegacySettingsImportResult WithWarnings(this LegacySettingsImportResult result, IEnumerable<string> warnings)
    {
        foreach (var warning in warnings)
            result.Warnings.Add(warning);
        return result;
    }
}
