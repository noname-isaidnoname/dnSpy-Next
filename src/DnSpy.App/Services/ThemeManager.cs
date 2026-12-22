using Avalonia;
using Avalonia.Media;
using Avalonia.Styling;
using DnSpy.Core.Text;

namespace DnSpy.App.Services;

public enum ThemeKind
{
    Dark,
    Light,
    Blue,
}

/// <summary>All colors used by dnSpy Next for one visual theme.</summary>
public sealed class ThemePalette
{
    public required ThemeKind Kind { get; init; }
    public required string DisplayName { get; init; }
    public required bool IsDark { get; init; }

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
    };

    public static ThemeKind CurrentKind { get; private set; } = ThemeKind.Dark;
    public static ThemePalette Current { get; private set; } = Palettes[ThemeKind.Dark];
    public static IReadOnlyList<ThemePalette> All => Palettes.Values.ToArray();

    public static event EventHandler? Changed;

    public static ThemePalette Get(ThemeKind kind) => Palettes[kind];

    private static bool _resourcesApplied;

    public static void Apply(ThemeKind kind)
    {
        if (_resourcesApplied && CurrentKind == kind)
            return;
        CurrentKind = kind;
        Current = Palettes[kind];
        ApplyToApplication(Current);
        _resourcesApplied = Application.Current is not null;
        Changed?.Invoke(null, EventArgs.Empty);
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
}
