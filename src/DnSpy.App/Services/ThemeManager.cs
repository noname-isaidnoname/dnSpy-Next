using System.Xml.Linq;
using Avalonia;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Styling;
using DnSpy.Core.Text;

namespace DnSpy.App.Services;

public enum ThemeKind
{
    Dark,
    Light,
    Blue,
    HighContrast,
}

/// <summary>All colors used by dnSpy Next for one visual theme.</summary>
public sealed class ThemePalette
{
    public required ThemeKind Kind { get; init; }
    public required string DisplayName { get; init; }
    public required bool IsDark { get; init; }
    public string ThemeId { get; set; } = "";
    public string Name { get; set; } = "";
    public string MenuName { get; set; } = "";
    public string ThemeGuid { get; set; } = "";
    public bool IsHighContrast { get; init; }
    public bool IsCustom { get; init; }
    public string? SourcePath { get; init; }
    public double Order { get; set; }

    public required Color WindowBackground { get; init; }
    public required Color PanelBackground { get; init; }
    public required Color PanelAltBackground { get; init; }
    public required Color ToolbarBackground { get; init; }
    public required Color MenuBackground { get; init; }
    public required Color Border { get; init; }
    public required Color BorderLight { get; init; }
    public required Color Accent { get; init; }
    public required Color AccentHover { get; init; }
    public required Color TextPrimary { get; init; }
    public required Color TextSecondary { get; init; }
    public required Color TextMuted { get; init; }
    public required Color HoverBackground { get; init; }
    public required Color SelectedBackground { get; init; }
    public required Color SelectedInactiveBackground { get; init; }
    public required Color InputBackground { get; init; }
    public required Color InputBorder { get; init; }
    public required Color CodeBackground { get; init; }
    public required Color GutterBackground { get; init; }
    public required Color GutterForeground { get; init; }
    public required Color CurrentLineBackground { get; init; }
    public required Color SelectionBackground { get; init; }
    public required Color SearchMatchBackground { get; init; }
    public required Color ActiveSearchMatchBackground { get; init; }
    public required Color TabBarBackground { get; init; }
    public required Color TabActiveBackground { get; init; }
    public required Color TabInactiveForeground { get; init; }
    public required Color DockHeaderBackground { get; init; }
    public required Color ScrollbarThumb { get; init; }
    public required Color ScrollbarThumbHover { get; init; }
    public required Color StatusBarBackground { get; init; }
    public required Color StatusBarForeground { get; init; }
    public required Color CardBackground { get; init; }
    public required Color BadgeBackground { get; init; }
    public required Color Warning { get; init; }
    public required Color Error { get; init; }
    public required Color Success { get; init; }

    public required Color SyntaxPlain { get; init; }
    public required Color SyntaxKeyword { get; init; }
    public required Color SyntaxTypeName { get; init; }
    public required Color SyntaxMethodName { get; init; }
    public required Color SyntaxString { get; init; }
    public required Color SyntaxComment { get; init; }
    public required Color SyntaxNumber { get; init; }
    public required Color SyntaxPreprocessor { get; init; }
    public required Color SyntaxOperator { get; init; }
    public required Color SyntaxPunctuation { get; init; }
    public required Color SyntaxLabel { get; init; }
    public required Color SyntaxOpcode { get; init; }
    public required Color SyntaxDirective { get; init; }
    public required Color SyntaxMetadataToken { get; init; }
    public required Color SyntaxNamespace { get; init; }
    public required Color SyntaxLocal { get; init; }
    public required Color SyntaxParameter { get; init; }
    public required Color SyntaxAssembly { get; init; }
    public required Color SyntaxAssemblyExe { get; init; }
    public required Color SyntaxModule { get; init; }
    public required Color SyntaxInterface { get; init; }
    public required Color SyntaxEnum { get; init; }
    public required Color SyntaxValueType { get; init; }
    public required Color SyntaxDelegate { get; init; }
    public required Color SyntaxStaticType { get; init; }
    public required Color SyntaxSealedType { get; init; }
    public required Color SyntaxStaticMethod { get; init; }
    public required Color SyntaxExtensionMethod { get; init; }
    public required Color SyntaxInstanceField { get; init; }
    public required Color SyntaxStaticField { get; init; }
    public required Color SyntaxLiteralField { get; init; }
    public required Color SyntaxEnumField { get; init; }
    public required Color SyntaxInstanceEvent { get; init; }
    public required Color SyntaxStaticEvent { get; init; }
    public required Color SyntaxInstanceProperty { get; init; }
    public required Color SyntaxStaticProperty { get; init; }

    public Color ColorFor(CodeTokenKind kind) => kind switch
    {
        CodeTokenKind.Comment => SyntaxComment,
        CodeTokenKind.Keyword => SyntaxKeyword,
        CodeTokenKind.TypeName => SyntaxTypeName,
        CodeTokenKind.MethodName => SyntaxMethodName,
        CodeTokenKind.String or CodeTokenKind.Character => SyntaxString,
        CodeTokenKind.Number => SyntaxNumber,
        CodeTokenKind.Preprocessor => SyntaxPreprocessor,
        CodeTokenKind.Operator => SyntaxOperator,
        CodeTokenKind.Punctuation => SyntaxPunctuation,
        CodeTokenKind.Label => SyntaxLabel,
        CodeTokenKind.Opcode => SyntaxOpcode,
        CodeTokenKind.Directive => SyntaxDirective,
        CodeTokenKind.MetadataToken => SyntaxMetadataToken,
        CodeTokenKind.Namespace => SyntaxNamespace,
        CodeTokenKind.Local => SyntaxLocal,
        CodeTokenKind.Parameter => SyntaxParameter,
        CodeTokenKind.PropertyName => SyntaxInstanceProperty,
        CodeTokenKind.InterfaceName => SyntaxInterface,
        CodeTokenKind.StaticField => SyntaxStaticField,
        CodeTokenKind.InstanceField => SyntaxInstanceField,
        CodeTokenKind.StaticMethod => SyntaxStaticMethod,
        CodeTokenKind.InstanceMethod => SyntaxMethodName,
        CodeTokenKind.ExtensionMethod => SyntaxExtensionMethod,
        CodeTokenKind.StaticProperty => SyntaxStaticProperty,
        CodeTokenKind.InstanceProperty => SyntaxInstanceProperty,
        CodeTokenKind.StaticEvent => SyntaxStaticEvent,
        CodeTokenKind.InstanceEvent => SyntaxInstanceEvent,
        CodeTokenKind.EnumField => SyntaxEnumField,
        CodeTokenKind.Literal => SyntaxLiteralField,
        CodeTokenKind.Constant => SyntaxLiteralField,
        CodeTokenKind.Delegate => SyntaxDelegate,
        CodeTokenKind.ValueType => SyntaxValueType,
        CodeTokenKind.EnumType => SyntaxEnum,
        CodeTokenKind.StaticType => SyntaxStaticType,
        CodeTokenKind.SealedType => SyntaxSealedType,
        CodeTokenKind.TypeParameter => SyntaxTypeName,
        CodeTokenKind.Assembly => SyntaxAssembly,
        CodeTokenKind.Module => SyntaxModule,
        _ => SyntaxPlain,
    };
}

/// <summary>Central theme registry: applies palette brushes to application resources and notifies views.</summary>
public static class ThemeManager
{
    private static readonly Dictionary<ThemeKind, ThemePalette> Palettes = new()
    {
        [ThemeKind.Dark] = CreateDark(),
        [ThemeKind.Light] = CreateLight(),
        [ThemeKind.Blue] = CreateBlue(),
        [ThemeKind.HighContrast] = CreateHighContrast(),
    };

    public static ThemeKind CurrentKind { get; private set; } = ThemeKind.Dark;
    public static ThemePalette Current { get; private set; } = Palettes[ThemeKind.Dark];
    public static string CurrentThemeId => Current.ThemeId.Length > 0 ? Current.ThemeId : CurrentKind.ToString();
    public static IReadOnlyList<ThemePalette> All => Palettes.Values.ToArray();
    public static List<ThemePalette> AvailableThemes { get; } = Palettes.Values.OrderBy(t => t.Order).ToList();
    public static bool ShowAllThemes { get; set; }
    public static bool IsHighContrast { get; private set; }

    public static IReadOnlyList<ThemePalette> VisibleThemes =>
        AllSelectableThemes.Where(t => !t.IsHighContrast || ShowAllThemes || IsHighContrast || ReferenceEquals(t, Current) || t.Kind == ThemeKind.HighContrast && Current.IsHighContrast).ToList();

    /// <summary>Built-ins in stable Dark/Light/Blue order followed by discovered custom themes.</summary>
    public static IReadOnlyList<ThemePalette> SelectableThemes
    {
        get
        {
            var list = Palettes.Values.ToList();
            foreach (var theme in AvailableThemes)
            {
                if (!list.Any(t => ReferenceEquals(t, theme) ||
                                   (!string.IsNullOrEmpty(theme.ThemeGuid) && string.Equals(t.ThemeGuid, theme.ThemeGuid, StringComparison.OrdinalIgnoreCase))))
                    list.Add(theme);
            }
            return list.Where(t => !t.IsHighContrast || ShowAllThemes || IsHighContrast || ReferenceEquals(t, Current) || t.Kind == ThemeKind.HighContrast && Current.IsHighContrast).ToList();
        }
    }

    /// <summary>All selectable themes including hidden high-contrast entries (Settings theme preview/search).</summary>
    public static IReadOnlyList<ThemePalette> AllSelectableThemes
    {
        get
        {
            var list = Palettes.Values.ToList();
            foreach (var theme in AvailableThemes)
            {
                if (!list.Any(t => ReferenceEquals(t, theme) ||
                                   (!string.IsNullOrEmpty(theme.ThemeGuid) && string.Equals(t.ThemeGuid, theme.ThemeGuid, StringComparison.OrdinalIgnoreCase))))
                    list.Add(theme);
            }
            return list;
        }
    }

    public static bool MatchesTheme(ThemePalette? palette, string? nameOrGuid)
    {
        if (palette is null || string.IsNullOrWhiteSpace(nameOrGuid))
            return false;
        var key = nameOrGuid.Trim();
        return string.Equals(palette.ThemeId, key, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(palette.ThemeGuid, key, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(palette.Name, key, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(palette.DisplayName, key, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(palette.MenuName.Replace("_", ""), key, StringComparison.OrdinalIgnoreCase);
    }

    public static ThemePalette? FindTheme(string? nameOrGuid)
    {
        if (string.IsNullOrWhiteSpace(nameOrGuid))
            return null;
        return AllSelectableThemes.FirstOrDefault(t => MatchesTheme(t, nameOrGuid));
    }

    public static event EventHandler? Changed;
    public static event EventHandler? HighContrastChanged;
    public static event EventHandler? ThemesChanged;

    private static bool _themesLoaded;
    private static bool _resourcesApplied;

    public static ThemePalette Get(ThemeKind kind) => Palettes[kind];

    /// <summary>Loads built-in, embedded high-contrast, application and user profile .dntheme files.</summary>
    public static void LoadThemes(string? profileDirectory = null, bool forceReload = false)
    {
        if (_themesLoaded && !forceReload)
            return;
        _themesLoaded = true;
        var loaded = new List<ThemePalette>();
        var builtinGuids = new Dictionary<ThemeKind, (string Guid, string Menu, string Name)>
        {
            [ThemeKind.Dark] = ("64EFBB2C-0ACA-467C-8389-9FA350376F3F", "_Dark", "dark"),
            [ThemeKind.Light] = ("B3D71E74-C353-4206-9AD1-05847BE95CBE", "_Light", "light"),
            [ThemeKind.Blue] = ("61AA341E-281D-4154-985F-C81E9269034B", "_Blue", "blue"),
            [ThemeKind.HighContrast] = ("D0EA082A-BF0D-439F-B396-547C29D97E37", "_High Contrast", "hc"),
        };
        foreach (var builtin in Palettes.Values)
        {
            builtin.ThemeId = builtin.Kind.ToString();
            if (builtinGuids.TryGetValue(builtin.Kind, out var meta))
            {
                builtin.ThemeGuid = meta.Guid;
                builtin.MenuName = meta.Menu;
                builtin.Name = meta.Name;
                builtin.Order = builtin.Kind switch
                {
                    ThemeKind.Blue => 100,
                    ThemeKind.Dark => 200,
                    ThemeKind.HighContrast => 400,
                    _ => 300,
                };
            }
            loaded.Add(builtin);
        }
        var seenGuids = new HashSet<string>(loaded.Select(t => t.ThemeGuid), StringComparer.OrdinalIgnoreCase);
        // The embedded baseline hc.dntheme is represented by the built-in HighContrast palette
        // (same GUID); skip a duplicate entry when a profile also ships an hc.dntheme file.
        var directories = new List<string>();
        try
        {
            directories.Add(Path.Combine(AppContext.BaseDirectory, "Themes"));
            directories.Add(AppContext.BaseDirectory);
            if (!string.IsNullOrWhiteSpace(profileDirectory))
            {
                directories.Add(Path.Combine(profileDirectory, "Themes"));
                directories.Add(profileDirectory);
            }
            var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            directories.Add(Path.Combine(appData, "dnSpyNext", "Themes"));
            // Classic dnSpy theme directories (old app's bin/Themes is covered by AppContext.BaseDirectory/Themes).
            directories.Add(Path.Combine(appData, "dnSpy", "Themes"));
        }
        catch
        {
            // ignore probe failures
        }
        foreach (var dir in directories.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                if (!Directory.Exists(dir))
                    continue;
                foreach (var file in Directory.EnumerateFiles(dir, "*.dntheme", SearchOption.TopDirectoryOnly))
                {
                    try
                    {
                        var doc = XDocument.Load(file);
                        var theme = TryParseTheme(doc, file, seenGuids);
                        if (theme is null)
                            continue;
                        if (loaded.Any(t => string.Equals(t.ThemeGuid, theme.ThemeGuid, StringComparison.OrdinalIgnoreCase)))
                            continue;
                        theme = CloneWith(theme, theme.ThemeId.Length > 0 ? theme.ThemeId : theme.Name);
                        loaded.Add(theme);
                    }
                    catch
                    {
                        // skip malformed theme files
                    }
                }
            }
            catch
            {
                // ignore inaccessible directories
            }
        }
        var builtinCount = Palettes.Count;
        var builtinIds = Palettes.Values.Select(t => t.ThemeId).ToHashSet(StringComparer.OrdinalIgnoreCase);
        AvailableThemes.Clear();
        foreach (var theme in loaded)
        {
            if (!builtinIds.Contains(theme.ThemeId) && string.IsNullOrEmpty(theme.ThemeId))
            {
                // ensure custom theme can be addressed by GUID or name
            }
            AvailableThemes.Add(theme);
        }
        AvailableThemes.Sort((a, b) =>
        {
            int o = a.Order.CompareTo(b.Order);
            return o != 0 ? o : string.Compare(a.DisplayName, b.DisplayName, StringComparison.OrdinalIgnoreCase);
        });
        ThemesChanged?.Invoke(null, EventArgs.Empty);
    }

    private static ThemePalette CloneWith(ThemePalette theme, string id) => new()
    {
        Kind = theme.Kind,
        DisplayName = theme.DisplayName,
        IsDark = theme.IsDark,
        ThemeId = id,
        Name = theme.Name,
        MenuName = theme.MenuName,
        ThemeGuid = theme.ThemeGuid,
        IsHighContrast = theme.IsHighContrast,
        IsCustom = theme.IsCustom,
        SourcePath = theme.SourcePath,
        Order = theme.Order,
        WindowBackground = theme.WindowBackground,
        PanelBackground = theme.PanelBackground,
        PanelAltBackground = theme.PanelAltBackground,
        ToolbarBackground = theme.ToolbarBackground,
        MenuBackground = theme.MenuBackground,
        Border = theme.Border,
        BorderLight = theme.BorderLight,
        Accent = theme.Accent,
        AccentHover = theme.AccentHover,
        TextPrimary = theme.TextPrimary,
        TextSecondary = theme.TextSecondary,
        TextMuted = theme.TextMuted,
        HoverBackground = theme.HoverBackground,
        SelectedBackground = theme.SelectedBackground,
        SelectedInactiveBackground = theme.SelectedInactiveBackground,
        InputBackground = theme.InputBackground,
        InputBorder = theme.InputBorder,
        CodeBackground = theme.CodeBackground,
        GutterBackground = theme.GutterBackground,
        GutterForeground = theme.GutterForeground,
        CurrentLineBackground = theme.CurrentLineBackground,
        SelectionBackground = theme.SelectionBackground,
        SearchMatchBackground = theme.SearchMatchBackground,
        ActiveSearchMatchBackground = theme.ActiveSearchMatchBackground,
        TabBarBackground = theme.TabBarBackground,
        TabActiveBackground = theme.TabActiveBackground,
        TabInactiveForeground = theme.TabInactiveForeground,
        DockHeaderBackground = theme.DockHeaderBackground,
        ScrollbarThumb = theme.ScrollbarThumb,
        ScrollbarThumbHover = theme.ScrollbarThumbHover,
        StatusBarBackground = theme.StatusBarBackground,
        StatusBarForeground = theme.StatusBarForeground,
        CardBackground = theme.CardBackground,
        BadgeBackground = theme.BadgeBackground,
        Warning = theme.Warning,
        Error = theme.Error,
        Success = theme.Success,
        SyntaxPlain = theme.SyntaxPlain,
        SyntaxKeyword = theme.SyntaxKeyword,
        SyntaxTypeName = theme.SyntaxTypeName,
        SyntaxMethodName = theme.SyntaxMethodName,
        SyntaxString = theme.SyntaxString,
        SyntaxComment = theme.SyntaxComment,
        SyntaxNumber = theme.SyntaxNumber,
        SyntaxPreprocessor = theme.SyntaxPreprocessor,
        SyntaxOperator = theme.SyntaxOperator,
        SyntaxPunctuation = theme.SyntaxPunctuation,
        SyntaxLabel = theme.SyntaxLabel,
        SyntaxOpcode = theme.SyntaxOpcode,
        SyntaxDirective = theme.SyntaxDirective,
        SyntaxMetadataToken = theme.SyntaxMetadataToken,
        SyntaxNamespace = theme.SyntaxNamespace,
        SyntaxLocal = theme.SyntaxLocal,
        SyntaxParameter = theme.SyntaxParameter,
        SyntaxAssembly = theme.SyntaxAssembly,
        SyntaxAssemblyExe = theme.SyntaxAssemblyExe,
        SyntaxModule = theme.SyntaxModule,
        SyntaxInterface = theme.SyntaxInterface,
        SyntaxEnum = theme.SyntaxEnum,
        SyntaxValueType = theme.SyntaxValueType,
        SyntaxDelegate = theme.SyntaxDelegate,
        SyntaxStaticType = theme.SyntaxStaticType,
        SyntaxSealedType = theme.SyntaxSealedType,
        SyntaxStaticMethod = theme.SyntaxStaticMethod,
        SyntaxExtensionMethod = theme.SyntaxExtensionMethod,
        SyntaxInstanceField = theme.SyntaxInstanceField,
        SyntaxStaticField = theme.SyntaxStaticField,
        SyntaxLiteralField = theme.SyntaxLiteralField,
        SyntaxEnumField = theme.SyntaxEnumField,
        SyntaxInstanceEvent = theme.SyntaxInstanceEvent,
        SyntaxStaticEvent = theme.SyntaxStaticEvent,
        SyntaxInstanceProperty = theme.SyntaxInstanceProperty,
        SyntaxStaticProperty = theme.SyntaxStaticProperty,
    };

    private static ThemePalette? TryParseTheme(XDocument doc, string sourcePath, HashSet<string> seenGuids)
    {
        var root = doc.Root;
        if (root is null || !string.Equals(root.Name.LocalName, "theme", StringComparison.OrdinalIgnoreCase))
            return null;
        var guid = root.Attribute("guid")?.Value ?? "";
        var name = root.Attribute("name")?.Value ?? "";
        var menuName = root.Attribute("menu-name")?.Value ?? name;
        if (string.IsNullOrWhiteSpace(menuName))
            return null;
        bool isDark = bool.TryParse(root.Attribute("is-dark")?.Value, out var d) && d;
        bool isLight = bool.TryParse(root.Attribute("is-light")?.Value, out var l) && l;
        bool isHc = bool.TryParse(root.Attribute("is-high-contrast")?.Value, out var hc) && hc;
        double order = double.TryParse(root.Attribute("order")?.Value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var ord) ? ord : 500;
        var basePalette = isLight && !isDark ? CreateLight() : CreateDark();
        Color ColorOf(string key, Color fallback)
        {
            var el = root.Element("colors")?.Elements("color")
                .FirstOrDefault(c => string.Equals(c.Attribute("name")?.Value, key, StringComparison.OrdinalIgnoreCase));
            var text = el?.Attribute("fg")?.Value ?? el?.Attribute("bg")?.Value;
            if (string.IsNullOrWhiteSpace(text))
                return fallback;
            return TryParseColor(text, fallback);
        }
        var bg = ColorOf("defaulttext", basePalette.WindowBackground);
        var fg = ColorOf("defaulttext", basePalette.TextPrimary);
        // defaulttext has both fg and bg; read explicitly.
        var defaultEl = root.Element("colors")?.Elements("color")
            .FirstOrDefault(c => string.Equals(c.Attribute("name")?.Value, "defaulttext", StringComparison.OrdinalIgnoreCase));
        var defaultFg = defaultEl?.Attribute("fg")?.Value;
        var defaultBg = defaultEl?.Attribute("bg")?.Value;
        if (!string.IsNullOrWhiteSpace(defaultFg))
            fg = TryParseColor(defaultFg, basePalette.TextPrimary);
        if (!string.IsNullOrWhiteSpace(defaultBg))
            bg = TryParseColor(defaultBg, basePalette.WindowBackground);
        Color Pick(string key, Color fallback) => ColorOf(key, fallback);
        Color Mixed(Color c, double amount)
        {
            byte Mix(byte v, byte t) => (byte)Math.Clamp((int)Math.Round(v + (t - v) * amount), 0, 255);
            return Color.FromArgb(c.A, Mix(c.R, fg.R), Mix(c.G, fg.G), Mix(c.B, fg.B));
        }
        var panel = bg;
        var panelAlt = Mixed(bg, 0.08);
        var inputBg = Mixed(bg, 0.12);
        var border = Pick("treeviewborder", Mixed(bg, 0.28));
        var accent = Pick("hyperlinknormal", basePalette.Accent);
        var selBg = Pick("selectedtext", basePalette.SelectedBackground);
        var displayName = menuName.Replace("_", "");
        return new ThemePalette
        {
            Kind = isLight ? ThemeKind.Light : ThemeKind.Dark,
            DisplayName = displayName,
            IsDark = isDark || !isLight,
            ThemeId = guid,
            Name = name,
            MenuName = menuName,
            ThemeGuid = guid,
            IsHighContrast = isHc,
            IsCustom = true,
            SourcePath = sourcePath,
            Order = order,
            WindowBackground = bg,
            PanelBackground = panel,
            PanelAltBackground = panelAlt,
            ToolbarBackground = panelAlt,
            MenuBackground = panelAlt,
            Border = border,
            BorderLight = Mixed(border, 0.15),
            Accent = accent,
            AccentHover = Mixed(accent, 0.2),
            TextPrimary = fg,
            TextSecondary = Mixed(fg, 0.28),
            TextMuted = Mixed(fg, 0.5),
            HoverBackground = Mixed(bg, 0.16),
            SelectedBackground = selBg,
            SelectedInactiveBackground = Mixed(bg, 0.24),
            InputBackground = inputBg,
            InputBorder = border,
            CodeBackground = bg,
            GutterBackground = panel,
            GutterForeground = Pick("linenumber", basePalette.GutterForeground),
            CurrentLineBackground = Pick("currentline", basePalette.CurrentLineBackground),
            SelectionBackground = selBg,
            SearchMatchBackground = basePalette.SearchMatchBackground,
            ActiveSearchMatchBackground = basePalette.ActiveSearchMatchBackground,
            TabBarBackground = panelAlt,
            TabActiveBackground = bg,
            TabInactiveForeground = Mixed(fg, 0.45),
            DockHeaderBackground = panelAlt,
            ScrollbarThumb = Mixed(bg, 0.3),
            ScrollbarThumbHover = Mixed(bg, 0.5),
            StatusBarBackground = accent,
            StatusBarForeground = fg,
            CardBackground = panel,
            BadgeBackground = panelAlt,
            Warning = basePalette.Warning,
            Error = basePalette.Error,
            Success = basePalette.Success,
            SyntaxPlain = Pick("defaulttext", fg),
            SyntaxKeyword = Pick("keyword", basePalette.SyntaxKeyword),
            SyntaxTypeName = Pick("type", basePalette.SyntaxTypeName),
            SyntaxMethodName = Pick("instancemethod", basePalette.SyntaxMethodName),
            SyntaxString = Pick("string", basePalette.SyntaxString),
            SyntaxComment = Pick("comment", basePalette.SyntaxComment),
            SyntaxNumber = Pick("number", basePalette.SyntaxNumber),
            SyntaxPreprocessor = Pick("preprocessorkeyword", basePalette.SyntaxPreprocessor),
            SyntaxOperator = Pick("operator", basePalette.SyntaxOperator),
            SyntaxPunctuation = Pick("punctuation", basePalette.SyntaxPunctuation),
            SyntaxLabel = Pick("label", basePalette.SyntaxLabel),
            SyntaxOpcode = Pick("opcode", basePalette.SyntaxOpcode),
            SyntaxDirective = Pick("ildirective", basePalette.SyntaxDirective),
            SyntaxMetadataToken = Pick("number", basePalette.SyntaxMetadataToken),
            SyntaxNamespace = Pick("namespace", basePalette.SyntaxNamespace),
            SyntaxLocal = Pick("local", basePalette.SyntaxLocal),
            SyntaxParameter = Pick("parameter", basePalette.SyntaxParameter),
            SyntaxAssembly = Pick("assembly", basePalette.SyntaxAssembly),
            SyntaxAssemblyExe = Pick("assemblyexe", basePalette.SyntaxAssemblyExe),
            SyntaxModule = Pick("assemblymodule", Pick("module", basePalette.SyntaxModule)),
            SyntaxInterface = Pick("interface", basePalette.SyntaxInterface),
            SyntaxEnum = Pick("enum", basePalette.SyntaxEnum),
            SyntaxValueType = Pick("valuetype", basePalette.SyntaxValueType),
            SyntaxDelegate = Pick("delegate", basePalette.SyntaxDelegate),
            SyntaxStaticType = Pick("statictype", basePalette.SyntaxStaticType),
            SyntaxSealedType = Pick("sealedtype", basePalette.SyntaxSealedType),
            SyntaxStaticMethod = Pick("staticmethod", basePalette.SyntaxStaticMethod),
            SyntaxExtensionMethod = Pick("extensionmethod", basePalette.SyntaxExtensionMethod),
            SyntaxInstanceField = Pick("instancefield", basePalette.SyntaxInstanceField),
            SyntaxStaticField = Pick("staticfield", basePalette.SyntaxStaticField),
            SyntaxLiteralField = Pick("literalfield", basePalette.SyntaxLiteralField),
            SyntaxEnumField = Pick("enumfield", basePalette.SyntaxEnumField),
            SyntaxInstanceEvent = Pick("instanceevent", basePalette.SyntaxInstanceEvent),
            SyntaxStaticEvent = Pick("staticevent", basePalette.SyntaxStaticEvent),
            SyntaxInstanceProperty = Pick("instanceproperty", basePalette.SyntaxInstanceProperty),
            SyntaxStaticProperty = Pick("staticproperty", basePalette.SyntaxStaticProperty),
        };
    }

    private static Color TryParseColor(string text, Color fallback)
    {
        var s = text.Trim();
        if (s.StartsWith("SystemColors.", StringComparison.OrdinalIgnoreCase))
            return fallback;
        if (Color.TryParse(s, out var parsed))
            return parsed;
        switch (s.ToLowerInvariant())
        {
            case "black": return Colors.Black;
            case "white": return Colors.White;
            case "red": return Colors.Red;
            case "green": return Colors.Green;
            case "blue": return Colors.Blue;
            case "gray":
            case "grey": return Colors.Gray;
            default: return fallback;
        }
    }

    /// <summary>Applies a theme by built-in kind, theme name, GUID or theme id.</summary>
    public static bool Apply(string? nameOrGuid)
    {
        if (string.IsNullOrWhiteSpace(nameOrGuid))
            return false;
        var key = nameOrGuid.Trim();
        var match = AvailableThemes.FirstOrDefault(t =>
            string.Equals(t.ThemeId, key, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(t.ThemeGuid, key, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(t.Name, key, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(t.DisplayName, key, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(t.MenuName.Replace("_", ""), key, StringComparison.OrdinalIgnoreCase));
        if (match is null)
            return false;
        ApplyPalette(match);
        return true;
    }

    public static void Apply(ThemeKind kind)
    {
        var palette = Palettes[kind];
        if (AvailableThemes.Count > 0)
        {
            var match = AvailableThemes.FirstOrDefault(t => ReferenceEquals(t, palette) ||
                (!string.IsNullOrEmpty(palette.ThemeGuid) && string.Equals(t.ThemeGuid, palette.ThemeGuid, StringComparison.OrdinalIgnoreCase)));
            if (match is not null)
                palette = match;
        }
        ApplyPalette(palette);
    }

    private static void ApplyPalette(ThemePalette palette)
    {
        if (_resourcesApplied && ReferenceEquals(Current, palette))
            return;
        Current = palette;
        CurrentKind = palette.Kind;
        ApplyToApplication(Current);
        _resourcesApplied = Application.Current is not null;
        Changed?.Invoke(null, EventArgs.Empty);
    }

    /// <summary>Queries Avalonia for the system high-contrast preference and switches theme when needed.</summary>
    public static bool RefreshHighContrastDecision(string? showAllThemes)
    {
        if (bool.TryParse(showAllThemes, out var showAll))
            ShowAllThemes = showAll;
        bool hc = false;
        try
        {
            var settings = Application.Current?.PlatformSettings;
            if (settings is not null)
            {
                var values = settings.GetColorValues();
                hc = Convert.ToInt32(values.ContrastPreference) != 0 &&
                     !string.Equals(values.ContrastPreference.ToString(), "NoPreference", StringComparison.OrdinalIgnoreCase);
            }
        }
        catch
        {
            hc = false;
        }
        if (hc != IsHighContrast)
        {
            IsHighContrast = hc;
            HighContrastChanged?.Invoke(null, EventArgs.Empty);
            if (hc)
            {
                var hcTheme = AvailableThemes.FirstOrDefault(t => t.Kind == ThemeKind.HighContrast || t.IsHighContrast);
                if (hcTheme is not null)
                    ApplyPalette(hcTheme);
            }
            else if (Current.IsHighContrast)
            {
                ApplyPalette(Palettes[ThemeKind.Dark]);
            }
        }
        return hc;
    }

    public static void ApplyToApplication(ThemePalette p)
    {
        var app = Application.Current;
        if (app is null)
            return;

        var res = app.Resources;
        void Set(string key, Color color) => res[key] = new SolidColorBrush(color);
        void SetBrush(string key, IBrush brush) => res[key] = brush;

        Set("WindowBackgroundBrush", p.WindowBackground);
        Set("PanelBackgroundBrush", p.PanelBackground);
        Set("PanelAltBackgroundBrush", p.PanelAltBackground);
        Set("ToolbarBackgroundBrush", p.ToolbarBackground);
        Set("MenuBackgroundBrush", p.MenuBackground);
        Set("BorderBrushColor", p.Border);
        Set("BorderLightBrush", p.BorderLight);
        Set("AccentBrush", p.Accent);
        Set("AccentHoverBrush", p.AccentHover);
        Set("TextPrimaryBrush", p.TextPrimary);
        Set("TextSecondaryBrush", p.TextSecondary);
        Set("TextMutedBrush", p.TextMuted);
        Set("HoverBackgroundBrush", p.HoverBackground);
        Set("SelectedBackgroundBrush", p.SelectedBackground);
        Set("SelectedInactiveBackgroundBrush", p.SelectedInactiveBackground);
        Set("InputBackgroundBrush", p.InputBackground);
        Set("InputBorderBrush", p.InputBorder);
        Set("CodeBackgroundBrush", p.CodeBackground);
        Set("GutterBackgroundBrush", p.GutterBackground);
        Set("GutterForegroundBrush", p.GutterForeground);
        Set("CurrentLineBackgroundBrush", p.CurrentLineBackground);
        Set("SelectionBackgroundBrush", p.SelectionBackground);
        Set("SearchMatchBackgroundBrush", p.SearchMatchBackground);
        Set("ActiveSearchMatchBackgroundBrush", p.ActiveSearchMatchBackground);
        Set("TabBarBackgroundBrush", p.TabBarBackground);
        Set("TabActiveBackgroundBrush", p.TabActiveBackground);
        Set("TabInactiveForegroundBrush", p.TabInactiveForeground);
        Set("DockHeaderBackgroundBrush", p.DockHeaderBackground);
        Set("ScrollbarThumbBrush", p.ScrollbarThumb);
        Set("ScrollbarThumbHoverBrush", p.ScrollbarThumbHover);
        Set("StatusBarBackgroundBrush", p.StatusBarBackground);
        Set("StatusBarForegroundBrush", p.StatusBarForeground);
        Set("CardBackgroundBrush", p.CardBackground);
        Set("BadgeBackgroundBrush", p.BadgeBackground);
        Set("WarningBrush", p.Warning);
        Set("ErrorBrush", p.Error);
        Set("SuccessBrush", p.Success);
        Set("AccentTextBrush", p.IsDark ? Color.Parse("#4FC1FF") : p.Accent);

        Set("SyntaxPlainBrush", p.SyntaxPlain);
        Set("SyntaxKeywordBrush", p.SyntaxKeyword);
        Set("SyntaxTypeNameBrush", p.SyntaxTypeName);
        Set("SyntaxMethodNameBrush", p.SyntaxMethodName);
        Set("SyntaxStringBrush", p.SyntaxString);
        Set("SyntaxCommentBrush", p.SyntaxComment);
        Set("SyntaxNumberBrush", p.SyntaxNumber);

        // Aliases used in XAML for readability.
        SetBrush("BorderBrushX", new SolidColorBrush(p.Border));
        SetBrush("DividerBrush", new SolidColorBrush(p.BorderLight));

        try { res["UiFontFamily"] = new FontFamily(UiFontFamily); } catch { res["UiFontFamily"] = FontFamily.Default; }
        res["UiFontSize"] = UiFontSize;
        app.RequestedThemeVariant = p.IsDark ? ThemeVariant.Dark : ThemeVariant.Light;
    }

    private static ThemePalette CreateDark() => new()
    {
        Kind = ThemeKind.Dark,
        DisplayName = "Dark",
        IsDark = true,
        WindowBackground = Color.Parse("#2D2D30"),
        PanelBackground = Color.Parse("#252526"),
        PanelAltBackground = Color.Parse("#2D2D30"),
        ToolbarBackground = Color.Parse("#2D2D30"),
        MenuBackground = Color.Parse("#2D2D30"),
        Border = Color.Parse("#3F3F46"),
        BorderLight = Color.Parse("#333337"),
        Accent = Color.Parse("#007ACC"),
        AccentHover = Color.Parse("#1C97EA"),
        TextPrimary = Color.Parse("#DCDCDC"),
        TextSecondary = Color.Parse("#A6A6A6"),
        TextMuted = Color.Parse("#7A7A7A"),
        HoverBackground = Color.Parse("#3E3E42"),
        SelectedBackground = Color.Parse("#3399FF"),
        SelectedInactiveBackground = Color.Parse("#565656"),
        InputBackground = Color.Parse("#333337"),
        InputBorder = Color.Parse("#3F3F46"),
        CodeBackground = Color.Parse("#1E1E1E"),
        GutterBackground = Color.Parse("#1E1E1E"),
        GutterForeground = Color.Parse("#858585"),
        CurrentLineBackground = Color.Parse("#464646"),
        SelectionBackground = Color.Parse("#3399FF"),
        SearchMatchBackground = Color.Parse("#773800"),
        ActiveSearchMatchBackground = Color.Parse("#9E6A03"),
        TabBarBackground = Color.Parse("#252526"),
        TabActiveBackground = Color.Parse("#1E1E1E"),
        TabInactiveForeground = Color.Parse("#9A9A9A"),
        DockHeaderBackground = Color.Parse("#2D2D30"),
        ScrollbarThumb = Color.Parse("#424242"),
        ScrollbarThumbHover = Color.Parse("#5A5A5E"),
        StatusBarBackground = Color.Parse("#007ACC"),
        StatusBarForeground = Color.Parse("#FFFFFF"),
        CardBackground = Color.Parse("#252526"),
        BadgeBackground = Color.Parse("#333337"),
        Warning = Color.Parse("#D7BA7D"),
        Error = Color.Parse("#F48771"),
        Success = Color.Parse("#89D185"),

        SyntaxPlain = Color.Parse("#DCDCDC"),
        SyntaxKeyword = Color.Parse("#569CD6"),
        SyntaxTypeName = Color.Parse("#4EC9B0"),
        SyntaxMethodName = Color.Parse("#FF8000"),
        SyntaxString = Color.Parse("#D69D85"),
        SyntaxComment = Color.Parse("#57A64A"),
        SyntaxNumber = Color.Parse("#B5CEA8"),
        SyntaxPreprocessor = Color.Parse("#9B9B9B"),
        SyntaxOperator = Color.Parse("#B4B4B4"),
        SyntaxPunctuation = Color.Parse("#DCDCDC"),
        SyntaxLabel = Color.Parse("#806F4D"),
        SyntaxOpcode = Color.Parse("#AD5C85"),
        SyntaxDirective = Color.Parse("#9999FF"),
        SyntaxMetadataToken = Color.Parse("#B8D7A3"),
        SyntaxNamespace = Color.Parse("#FFD700"),
        SyntaxLocal = Color.Parse("#DCDCDC"),
        SyntaxParameter = Color.Parse("#DCDCDC"),
        SyntaxAssembly = Color.Parse("#C4C4C4"),
        SyntaxAssemblyExe = Color.Parse("#F0CA93"),
        SyntaxModule = Color.Parse("#B17FD7"),
        SyntaxInterface = Color.Parse("#9B9B82"),
        SyntaxEnum = Color.Parse("#B8D7A3"),
        SyntaxValueType = Color.Parse("#009933"),
        SyntaxDelegate = Color.Parse("#33CCFF"),
        SyntaxStaticType = Color.Parse("#378D7B"),
        SyntaxSealedType = Color.Parse("#4EC9B0"),
        SyntaxStaticMethod = Color.Parse("#E67300"),
        SyntaxExtensionMethod = Color.Parse("#CC6600"),
        SyntaxInstanceField = Color.Parse("#AA70FF"),
        SyntaxStaticField = Color.Parse("#8D8DC6"),
        SyntaxLiteralField = Color.Parse("#C266FF"),
        SyntaxEnumField = Color.Parse("#BD63C5"),
        SyntaxInstanceEvent = Color.Parse("#CC6699"),
        SyntaxStaticEvent = Color.Parse("#DB94B8"),
        SyntaxInstanceProperty = Color.Parse("#248F8F"),
        SyntaxStaticProperty = Color.Parse("#1F8E8E"),
    };

    private static ThemePalette CreateLight() => new()
    {
        Kind = ThemeKind.Light,
        DisplayName = "Light",
        IsDark = false,
        WindowBackground = Color.Parse("#F3F3F3"),
        PanelBackground = Color.Parse("#F7F7F7"),
        PanelAltBackground = Color.Parse("#ECECEC"),
        ToolbarBackground = Color.Parse("#F0F0F0"),
        MenuBackground = Color.Parse("#F0F0F0"),
        Border = Color.Parse("#CCCCCC"),
        BorderLight = Color.Parse("#DCDCDC"),
        Accent = Color.Parse("#0067B8"),
        AccentHover = Color.Parse("#0078D4"),
        TextPrimary = Color.Parse("#1E1E1E"),
        TextSecondary = Color.Parse("#555555"),
        TextMuted = Color.Parse("#888888"),
        HoverBackground = Color.Parse("#E5E5E5"),
        SelectedBackground = Color.Parse("#CCE4F7"),
        SelectedInactiveBackground = Color.Parse("#E0E0E0"),
        InputBackground = Color.Parse("#FFFFFF"),
        InputBorder = Color.Parse("#C8C8C8"),
        CodeBackground = Color.Parse("#FFFFFF"),
        GutterBackground = Color.Parse("#F7F7F7"),
        GutterForeground = Color.Parse("#6E6E6E"),
        CurrentLineBackground = Color.Parse("#F0F6FC"),
        SelectionBackground = Color.Parse("#ADD6FF"),
        SearchMatchBackground = Color.Parse("#FFE28A"),
        ActiveSearchMatchBackground = Color.Parse("#F8A033"),
        TabBarBackground = Color.Parse("#ECECEC"),
        TabActiveBackground = Color.Parse("#FFFFFF"),
        TabInactiveForeground = Color.Parse("#5A5A5A"),
        DockHeaderBackground = Color.Parse("#ECECEC"),
        ScrollbarThumb = Color.Parse("#C2C2C2"),
        ScrollbarThumbHover = Color.Parse("#A0A0A0"),
        StatusBarBackground = Color.Parse("#0067B8"),
        StatusBarForeground = Color.Parse("#FFFFFF"),
        CardBackground = Color.Parse("#FFFFFF"),
        BadgeBackground = Color.Parse("#E8E8E8"),
        Warning = Color.Parse("#8A6D00"),
        Error = Color.Parse("#C42B1C"),
        Success = Color.Parse("#107C10"),

        SyntaxPlain = Color.Parse("#000000"),
        SyntaxKeyword = Color.Parse("#0000FF"),
        SyntaxTypeName = Color.Parse("#2B91AF"),
        SyntaxMethodName = Color.Parse("#880000"),
        SyntaxString = Color.Parse("#A31515"),
        SyntaxComment = Color.Parse("#008000"),
        SyntaxNumber = Color.Parse("#5B2DA8"),
        SyntaxPreprocessor = Color.Parse("#808080"),
        SyntaxOperator = Color.Parse("#000000"),
        SyntaxPunctuation = Color.Parse("#000000"),
        SyntaxLabel = Color.Parse("#663300"),
        SyntaxOpcode = Color.Parse("#993366"),
        SyntaxDirective = Color.Parse("#009900"),
        SyntaxMetadataToken = Color.Parse("#2B7A0B"),
        SyntaxNamespace = Color.Parse("#9E7E00"),
        SyntaxLocal = Color.Parse("#000000"),
        SyntaxParameter = Color.Parse("#000000"),
        SyntaxAssembly = Color.Parse("#414141"),
        SyntaxAssemblyExe = Color.Parse("#C17B19"),
        SyntaxModule = Color.Parse("#642C8F"),
        SyntaxInterface = Color.Parse("#1E667A"),
        SyntaxEnum = Color.Parse("#336600"),
        SyntaxValueType = Color.Parse("#009933"),
        SyntaxDelegate = Color.Parse("#6666FF"),
        SyntaxStaticType = Color.Parse("#1B5D70"),
        SyntaxSealedType = Color.Parse("#2B91AF"),
        SyntaxStaticMethod = Color.Parse("#880000"),
        SyntaxExtensionMethod = Color.Parse("#960000"),
        SyntaxInstanceField = Color.Parse("#CC3399"),
        SyntaxStaticField = Color.Parse("#990099"),
        SyntaxLiteralField = Color.Parse("#9900FF"),
        SyntaxEnumField = Color.Parse("#6F008A"),
        SyntaxInstanceEvent = Color.Parse("#990033"),
        SyntaxStaticEvent = Color.Parse("#660033"),
        SyntaxInstanceProperty = Color.Parse("#996633"),
        SyntaxStaticProperty = Color.Parse("#7A5229"),
    };

    private static ThemePalette CreateBlue() => new()
    {
        Kind = ThemeKind.Blue,
        DisplayName = "Blue",
        IsDark = false,
        WindowBackground = Color.Parse("#D6DBE9"),
        PanelBackground = Color.Parse("#F2F4FE"),
        PanelAltBackground = Color.Parse("#DFE5F3"),
        ToolbarBackground = Color.Parse("#D6DBE9"),
        MenuBackground = Color.Parse("#CFD6E5"),
        Border = Color.Parse("#AAB4CC"),
        BorderLight = Color.Parse("#C2CBE0"),
        Accent = Color.Parse("#0000FF"),
        AccentHover = Color.Parse("#1A45C8"),
        TextPrimary = Color.Parse("#1E1E1E"),
        TextSecondary = Color.Parse("#44506B"),
        TextMuted = Color.Parse("#7B86A0"),
        HoverBackground = Color.Parse("#C5D3EE"),
        SelectedBackground = Color.Parse("#BDD7F4"),
        SelectedInactiveBackground = Color.Parse("#D5DDEE"),
        InputBackground = Color.Parse("#FCFCFC"),
        InputBorder = Color.Parse("#9DA9C4"),
        CodeBackground = Color.Parse("#FFFFFF"),
        GutterBackground = Color.Parse("#EEF2FB"),
        GutterForeground = Color.Parse("#66708A"),
        CurrentLineBackground = Color.Parse("#E8F0FC"),
        SelectionBackground = Color.Parse("#B4D5FF"),
        SearchMatchBackground = Color.Parse("#FFE28A"),
        ActiveSearchMatchBackground = Color.Parse("#FFB347"),
        TabBarBackground = Color.Parse("#C9D4E8"),
        TabActiveBackground = Color.Parse("#FFFFFF"),
        TabInactiveForeground = Color.Parse("#3F4B68"),
        DockHeaderBackground = Color.Parse("#C9D4E8"),
        ScrollbarThumb = Color.Parse("#9FB0D0"),
        ScrollbarThumbHover = Color.Parse("#7F93BC"),
        StatusBarBackground = Color.Parse("#1F3F8F"),
        StatusBarForeground = Color.Parse("#FFFFFF"),
        CardBackground = Color.Parse("#FFFFFF"),
        BadgeBackground = Color.Parse("#E3E9F6"),
        Warning = Color.Parse("#8A6D00"),
        Error = Color.Parse("#C42B1C"),
        Success = Color.Parse("#107C10"),

        SyntaxPlain = Color.Parse("#000000"),
        SyntaxKeyword = Color.Parse("#0000FF"),
        SyntaxTypeName = Color.Parse("#2B91AF"),
        SyntaxMethodName = Color.Parse("#880000"),
        SyntaxString = Color.Parse("#A31515"),
        SyntaxComment = Color.Parse("#008000"),
        SyntaxNumber = Color.Parse("#5B2DA8"),
        SyntaxPreprocessor = Color.Parse("#808080"),
        SyntaxOperator = Color.Parse("#000000"),
        SyntaxPunctuation = Color.Parse("#000000"),
        SyntaxLabel = Color.Parse("#663300"),
        SyntaxOpcode = Color.Parse("#993366"),
        SyntaxDirective = Color.Parse("#009900"),
        SyntaxMetadataToken = Color.Parse("#2B7A0B"),
        SyntaxNamespace = Color.Parse("#9E7E00"),
        SyntaxLocal = Color.Parse("#000000"),
        SyntaxParameter = Color.Parse("#000000"),
        SyntaxAssembly = Color.Parse("#444444"),
        SyntaxAssemblyExe = Color.Parse("#C9801A"),
        SyntaxModule = Color.Parse("#682E95"),
        SyntaxInterface = Color.Parse("#1E667A"),
        SyntaxEnum = Color.Parse("#336600"),
        SyntaxValueType = Color.Parse("#009933"),
        SyntaxDelegate = Color.Parse("#6666FF"),
        SyntaxStaticType = Color.Parse("#1B5D70"),
        SyntaxSealedType = Color.Parse("#2B91AF"),
        SyntaxStaticMethod = Color.Parse("#880000"),
        SyntaxExtensionMethod = Color.Parse("#960000"),
        SyntaxInstanceField = Color.Parse("#CC3399"),
        SyntaxStaticField = Color.Parse("#990099"),
        SyntaxLiteralField = Color.Parse("#9900FF"),
        SyntaxEnumField = Color.Parse("#6F008A"),
        SyntaxInstanceEvent = Color.Parse("#990033"),
        SyntaxStaticEvent = Color.Parse("#660033"),
        SyntaxInstanceProperty = Color.Parse("#996633"),
        SyntaxStaticProperty = Color.Parse("#7A5229"),
    };

    private static ThemePalette CreateHighContrast() => new()
    {
        Kind = ThemeKind.HighContrast,
        DisplayName = "High Contrast",
        IsDark = true,
        IsHighContrast = true,
        WindowBackground = Color.Parse("#000000"),
        PanelBackground = Color.Parse("#000000"),
        PanelAltBackground = Color.Parse("#000000"),
        ToolbarBackground = Color.Parse("#000000"),
        MenuBackground = Color.Parse("#000000"),
        Border = Color.Parse("#FFFFFF"),
        BorderLight = Color.Parse("#FFFFFF"),
        Accent = Color.Parse("#FFFF00"),
        AccentHover = Color.Parse("#FFFFFF"),
        TextPrimary = Color.Parse("#FFFFFF"),
        TextSecondary = Color.Parse("#FFFFFF"),
        TextMuted = Color.Parse("#D0D0D0"),
        HoverBackground = Color.Parse("#1A1A1A"),
        SelectedBackground = Color.Parse("#0050A0"),
        SelectedInactiveBackground = Color.Parse("#303030"),
        InputBackground = Color.Parse("#000000"),
        InputBorder = Color.Parse("#FFFFFF"),
        CodeBackground = Color.Parse("#000000"),
        GutterBackground = Color.Parse("#000000"),
        GutterForeground = Color.Parse("#FFFF00"),
        CurrentLineBackground = Color.Parse("#303000"),
        SelectionBackground = Color.Parse("#0050A0"),
        SearchMatchBackground = Color.Parse("#806000"),
        ActiveSearchMatchBackground = Color.Parse("#B08000"),
        TabBarBackground = Color.Parse("#000000"),
        TabActiveBackground = Color.Parse("#000000"),
        TabInactiveForeground = Color.Parse("#FFFF00"),
        DockHeaderBackground = Color.Parse("#000000"),
        ScrollbarThumb = Color.Parse("#FFFFFF"),
        ScrollbarThumbHover = Color.Parse("#FFFF00"),
        StatusBarBackground = Color.Parse("#000080"),
        StatusBarForeground = Color.Parse("#FFFFFF"),
        CardBackground = Color.Parse("#000000"),
        BadgeBackground = Color.Parse("#1A1A1A"),
        Warning = Color.Parse("#FFFF00"),
        Error = Color.Parse("#FF4040"),
        Success = Color.Parse("#00FF00"),

        SyntaxPlain = Color.Parse("#FFFFFF"),
        SyntaxKeyword = Color.Parse("#FFFF00"),
        SyntaxTypeName = Color.Parse("#00FFFF"),
        SyntaxMethodName = Color.Parse("#00FF00"),
        SyntaxString = Color.Parse("#FF80FF"),
        SyntaxComment = Color.Parse("#00FF00"),
        SyntaxNumber = Color.Parse("#FFA500"),
        SyntaxPreprocessor = Color.Parse("#C0C0C0"),
        SyntaxOperator = Color.Parse("#FFFFFF"),
        SyntaxPunctuation = Color.Parse("#FFFFFF"),
        SyntaxLabel = Color.Parse("#FFFF00"),
        SyntaxOpcode = Color.Parse("#FF80FF"),
        SyntaxDirective = Color.Parse("#00FFFF"),
        SyntaxMetadataToken = Color.Parse("#FFA500"),
        SyntaxNamespace = Color.Parse("#FFFF00"),
        SyntaxLocal = Color.Parse("#FFFFFF"),
        SyntaxParameter = Color.Parse("#FFFFFF"),
        SyntaxAssembly = Color.Parse("#FFFFFF"),
        SyntaxAssemblyExe = Color.Parse("#FFFF00"),
        SyntaxModule = Color.Parse("#00FFFF"),
        SyntaxInterface = Color.Parse("#00FFFF"),
        SyntaxEnum = Color.Parse("#00FF00"),
        SyntaxValueType = Color.Parse("#00FF00"),
        SyntaxDelegate = Color.Parse("#00FFFF"),
        SyntaxStaticType = Color.Parse("#00FFFF"),
        SyntaxSealedType = Color.Parse("#00FFFF"),
        SyntaxStaticMethod = Color.Parse("#00FF00"),
        SyntaxExtensionMethod = Color.Parse("#00FF00"),
        SyntaxInstanceField = Color.Parse("#FFA500"),
        SyntaxStaticField = Color.Parse("#FFA500"),
        SyntaxLiteralField = Color.Parse("#FFA500"),
        SyntaxEnumField = Color.Parse("#FFA500"),
        SyntaxInstanceEvent = Color.Parse("#FF80FF"),
        SyntaxStaticEvent = Color.Parse("#FF80FF"),
        SyntaxInstanceProperty = Color.Parse("#00FFFF"),
        SyntaxStaticProperty = Color.Parse("#00FFFF"),
    };

    public static string UiFontFamily { get; private set; } = "Inter, DejaVu Sans, Liberation Sans, sans-serif";
    public static double UiFontSize { get; private set; } = 12.5;

    /// <summary>Applies the UI font category app-wide (resources and open windows).</summary>
    public static void ApplyUiFont(string? family, double size)
    {
        UiFontFamily = string.IsNullOrWhiteSpace(family)
            ? "Inter, DejaVu Sans, Liberation Sans, sans-serif"
            : family.Trim();
        UiFontSize = double.IsFinite(size) ? Math.Clamp(size, 6, 72) : 12.5;
        var app = Application.Current;
        if (app is null)
            return;
        FontFamily fontFamily;
        try { fontFamily = new FontFamily(UiFontFamily); }
        catch { fontFamily = FontFamily.Default; }
        app.Resources["UiFontFamily"] = fontFamily;
        app.Resources["UiFontSize"] = UiFontSize;
        try
        {
            if (app.ApplicationLifetime is Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime desktop)
            {
                foreach (var window in desktop.Windows)
                {
                    window.FontFamily = fontFamily;
                    window.FontSize = UiFontSize;
                }
            }
        }
        catch
        {
            // UI font update is best effort while no window exists yet.
        }
    }
}
