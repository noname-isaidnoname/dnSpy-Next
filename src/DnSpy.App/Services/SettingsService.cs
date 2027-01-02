using System.ComponentModel;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using DnSpy.App.Controls;
using DnSpy.App.ViewModels;
using DnSpy.Core;
using DnSpy.Extensions;

namespace DnSpy.App.Services;

/// <summary>
/// Persisted user settings (profile settings.json). The legacy ShowLineNumbers/FontSize/
/// ShowXmlDocumentation/UseDebugSymbols properties stay at the top level for backwards
/// compatibility with older profiles.
/// </summary>
/// <summary>A user-saved assembly list for File > Open List.</summary>
public sealed class SavedAssemblyList : INotifyPropertyChanged
{
    private string _name = "";
    public string Name
    {
        get => _name;
        set
        {
            value ??= "";
            if (string.Equals(_name, value, StringComparison.Ordinal))
                return;
            _name = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Name)));
        }
    }
    public List<string> Files { get; set; } = new();
    public event PropertyChangedEventHandler? PropertyChanged;
}

public sealed class SavedTabGroup
{
    public string Orientation { get; set; } = "Horizontal";
    public List<double> Sizes { get; set; } = new();
    public int ActiveTabIndex { get; set; }
}

/// <summary>Persisted caret/scroll state for one navigation history entry.</summary>
public sealed class SavedNavigationEntry
{
    public string AssemblyPath { get; set; } = "";
    public int NodeToken { get; set; }
    public int RevealToken { get; set; }
    public int EntityToken { get; set; }
    public string NodeFullName { get; set; } = "";
    public string NodeKind { get; set; } = "";
    public string Language { get; set; } = "";
    public string DocumentKind { get; set; } = "";
    public int CaretLine { get; set; } = 1;
    public int CaretColumn { get; set; } = 1;
    public double ScrollOffset { get; set; }
}

/// <summary>Persisted geometry/visibility of one docked tool window.</summary>
public sealed class SavedToolWindowState
{
    public string Id { get; set; } = "";
    public string Side { get; set; } = "Bottom";
    public bool Visible { get; set; } = true;
    public double Size { get; set; } = 0;
    public int Order { get; set; }
    public int GroupIndex { get; set; }
    public int GroupOrder { get; set; } = -1;
    /// <summary>Orientation of the tool-window tab groups on this item's dock side ("Horizontal" or "Vertical").</summary>
    public string Orientation { get; set; } = "Horizontal";
    /// <summary>Relative star weight of the item's tab group within its dock side (defaults to 1).</summary>
    public double GroupSize { get; set; } = 1;
    /// <summary>True when this tool window was the active tab of its group.</summary>
    public bool IsActive { get; set; }
    /// <summary>True when the item's group was the active tool-window group.</summary>
    public bool GroupActive { get; set; }
}

/// <summary>
/// Persisted description of one open document tab used by Environment > General >
/// Restore tabs at startup.
/// </summary>
public sealed class SavedTab
{
    public string AssemblyPath { get; set; } = "";
    public int NodeToken { get; set; }
    public string NodeFullName { get; set; } = "";
    public string NodeKind { get; set; } = "";
    public string DocumentKind { get; set; } = "";
    public string Language { get; set; } = "";
    public int CaretLine { get; set; } = 1;
    public int CaretColumn { get; set; } = 1;
    public double ScrollOffset { get; set; }
    public bool IsActive { get; set; }
    public int GroupIndex { get; set; }
    public double ZoomLevel { get; set; } = 100;
    /// <summary>Classic dnSpy document-viewer CaretPosition (character offset) imported from dnSpy.xml, or null.</summary>
    public int? CaretCharOffset { get; set; }
    /// <summary>Classic dnSpy document-viewer TopLinePosition (character offset) imported from dnSpy.xml, or null.</summary>
    public int? TopLineCharOffset { get; set; }
    public int SelectionAnchorLine { get; set; }
    public int SelectionAnchorColumn { get; set; }
    public string EditText { get; set; } = "";
    public long HexCaretOffset { get; set; }
    public List<SavedNavigationEntry> BackHistory { get; set; } = new();
    public List<SavedNavigationEntry> ForwardHistory { get; set; } = new();
}

/// <summary>
/// Persisted bookmark record. The bookmark is anchored to the assembly path, the metadata token
/// of the nearest member/type, and the logical document key, with line/column as a fallback and
/// display location. Token + TokenLine/LineOffset let a reopened document relocate the marker
/// through TokenLines/DecompiledMemberLocator even when line numbers shift.
/// </summary>
public sealed class SavedBookmark
{
    public string Id { get; set; } = "";
    public string AssemblyPath { get; set; } = "";
    public string ModuleName { get; set; } = "";
    public int Token { get; set; }
    public string DocumentKey { get; set; } = "";
    public string DocumentTitle { get; set; } = "";
    public string DocumentKind { get; set; } = "";
    public int Line { get; set; } = 1;
    public int Column { get; set; } = 1;
    public int TokenLine { get; set; }
    public int LineOffset { get; set; }
    public string Name { get; set; } = "";
    public List<string> Labels { get; set; } = new();
    public bool Enabled { get; set; } = true;
    public string MemberKind { get; set; } = "";
    public string MemberName { get; set; } = "";
    public string DeclaringType { get; set; } = "";
    public string Namespace { get; set; } = "";
    public string ReturnType { get; set; } = "";
    public List<string> ParameterTypes { get; set; } = new();
    public List<string> ParameterNames { get; set; } = new();
}

/// <summary>
/// Per-target background image profile (baseline “Default”, “DocumentViewer”, “REPL”,
/// “CodeEditor”, “Logger”, “Hex Editor”). Images may be files, folders (all images inside
/// are cycled), or theme-filtered entries written as <c>options|path</c> (for example
/// <c>d|/path/dark.png</c>, <c>l|/path/light.png</c>, <c>theme=Dark|/path/x.png</c>).
/// </summary>
public sealed class BackgroundImageProfileSettings
{
    public const string DefaultId = "Default";
    public const string DocumentViewerId = "DocumentViewer";
    public const string ReplId = "REPL";
    public const string CodeEditorId = "CodeEditor";
    public const string LoggerId = "Logger";
    public const string HexEditorId = "Hex Editor";

    public static readonly string[] AllIds =
    [
        DocumentViewerId, ReplId, CodeEditorId, LoggerId, HexEditorId, DefaultId,
    ];

    public static readonly IReadOnlyDictionary<string, string> DisplayNames = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [DocumentViewerId] = "Text Viewer (Document Viewer)",
        [ReplId] = "REPL",
        [CodeEditorId] = "Code Editor",
        [LoggerId] = "Output Window (Logger)",
        [HexEditorId] = "Hex Editor",
        [DefaultId] = "Default",
    };

    public string Id { get; set; } = DefaultId;
    public bool IsEnabled { get; set; } = true;
    public List<string> Images { get; set; } = new();
    public string Stretch { get; set; } = "None";
    public string StretchDirection { get; set; } = "Both";
    public double Opacity { get; set; } = 0.35;
    public double HorizontalOffset { get; set; }
    public double VerticalOffset { get; set; }
    public double LeftMarginWidthPercent { get; set; }
    public double RightMarginWidthPercent { get; set; }
    public double TopMarginHeightPercent { get; set; }
    public double BottomMarginHeightPercent { get; set; }
    public double MaxHeight { get; set; }
    public double MaxWidth { get; set; }
    public double Zoom { get; set; } = 100;
    public string ImagePlacement { get; set; } = "BottomRight";
    public bool IsRandom { get; set; }
    public TimeSpan Interval { get; set; } = TimeSpan.FromMinutes(5);

    [JsonIgnore]
    public double IntervalSeconds
    {
        get => Interval.TotalSeconds;
        set => Interval = TimeSpan.FromSeconds(double.IsFinite(value) ? Math.Clamp(value, 0, 86400) : 300);
    }

    [JsonIgnore]
    public int StretchIndex
    {
        get => Stretch switch { "Uniform" => 1, "UniformToFill" => 2, "Fill" => 3, _ => 0 };
        set => Stretch = value switch { 1 => "Uniform", 2 => "UniformToFill", 3 => "Fill", _ => "None" };
    }

    [JsonIgnore]
    public int StretchDirectionIndex
    {
        get => StretchDirection switch { "UpOnly" => 1, "DownOnly" => 2, _ => 0 };
        set => StretchDirection = value switch { 1 => "UpOnly", 2 => "DownOnly", _ => "Both" };
    }

    [JsonIgnore]
    public int ImagePlacementIndex
    {
        get => ImagePlacement switch
        {
            "TopLeft" => 0,
            "TopRight" => 1,
            "BottomLeft" => 2,
            "Top" => 4,
            "Left" => 5,
            "Right" => 6,
            "Bottom" => 7,
            "Center" => 8,
            _ => 3,
        };
        set => ImagePlacement = value switch
        {
            0 => "TopLeft",
            1 => "TopRight",
            2 => "BottomLeft",
            4 => "Top",
            5 => "Left",
            6 => "Right",
            7 => "Bottom",
            8 => "Center",
            _ => "BottomRight",
        };
    }

    public BackgroundImageProfileSettings Clone()
    {
        var copy = new BackgroundImageProfileSettings();
        copy.CopyFrom(this);
        return copy;
    }

    public void CopyFrom(BackgroundImageProfileSettings? other)
    {
        if (other is null)
            return;
        Id = other.Id ?? DefaultId;
        IsEnabled = other.IsEnabled;
        Images = (other.Images ?? new List<string>()).ToList();
        Stretch = other.Stretch ?? "None";
        StretchDirection = other.StretchDirection ?? "Both";
        Opacity = other.Opacity;
        HorizontalOffset = other.HorizontalOffset;
        VerticalOffset = other.VerticalOffset;
        LeftMarginWidthPercent = other.LeftMarginWidthPercent;
        RightMarginWidthPercent = other.RightMarginWidthPercent;
        TopMarginHeightPercent = other.TopMarginHeightPercent;
        BottomMarginHeightPercent = other.BottomMarginHeightPercent;
        MaxHeight = other.MaxHeight;
        MaxWidth = other.MaxWidth;
        Zoom = other.Zoom;
        ImagePlacement = other.ImagePlacement ?? "BottomRight";
        IsRandom = other.IsRandom;
        Interval = other.Interval;
    }

    public static void NormalizeProfile(BackgroundImageProfileSettings profile)
    {
        profile.Id ??= DefaultId;
        if (string.IsNullOrWhiteSpace(profile.Id))
            profile.Id = DefaultId;
        profile.Images ??= new List<string>();
        profile.Images = profile.Images
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Select(p => p.Trim())
            .Where(p => !IsLegacyBetaImage(p))
            .ToList();
        profile.Stretch = profile.Stretch is "None" or "Uniform" or "UniformToFill" or "Fill" ? profile.Stretch : "None";
        profile.StretchDirection = profile.StretchDirection is "Both" or "UpOnly" or "DownOnly" ? profile.StretchDirection : "Both";
        profile.ImagePlacement = profile.ImagePlacement is "TopLeft" or "TopRight" or "BottomLeft" or "BottomRight" or "Top" or "Left" or "Right" or "Bottom" or "Center"
            ? profile.ImagePlacement
            : "BottomRight";
        profile.Opacity = double.IsFinite(profile.Opacity) ? Math.Clamp(profile.Opacity, 0, 1) : 0.35;
        profile.HorizontalOffset = double.IsFinite(profile.HorizontalOffset) ? profile.HorizontalOffset : 0;
        profile.VerticalOffset = double.IsFinite(profile.VerticalOffset) ? profile.VerticalOffset : 0;
        profile.LeftMarginWidthPercent = NormalizeMargin(profile.LeftMarginWidthPercent);
        profile.RightMarginWidthPercent = NormalizeMargin(profile.RightMarginWidthPercent);
        profile.TopMarginHeightPercent = NormalizeMargin(profile.TopMarginHeightPercent);
        profile.BottomMarginHeightPercent = NormalizeMargin(profile.BottomMarginHeightPercent);
        if (profile.LeftMarginWidthPercent + profile.RightMarginWidthPercent > 100)
        {
            profile.LeftMarginWidthPercent = 0;
            profile.RightMarginWidthPercent = 0;
        }
        if (profile.TopMarginHeightPercent + profile.BottomMarginHeightPercent > 100)
        {
            profile.TopMarginHeightPercent = 0;
            profile.BottomMarginHeightPercent = 0;
        }
        profile.MaxHeight = double.IsFinite(profile.MaxHeight) && profile.MaxHeight > 0 ? profile.MaxHeight : 0;
        profile.MaxWidth = double.IsFinite(profile.MaxWidth) && profile.MaxWidth > 0 ? profile.MaxWidth : 0;
        profile.Zoom = double.IsFinite(profile.Zoom) && profile.Zoom > 0 ? Math.Clamp(profile.Zoom, 1, 4000) : 100;
        if (profile.Interval < TimeSpan.Zero || double.IsNaN(profile.Interval.TotalSeconds))
            profile.Interval = TimeSpan.Zero;
        if (profile.Interval > TimeSpan.FromDays(1))
            profile.Interval = TimeSpan.FromDays(1);
    }

    private static double NormalizeMargin(double value) =>
        double.IsFinite(value) ? Math.Clamp(value, 0, 100) : 0;

    private static bool IsLegacyBetaImage(string image) =>
        image.EndsWith("DefaultWatermarkLight.png", StringComparison.OrdinalIgnoreCase) ||
        image.EndsWith("DefaultWatermarkDark.png", StringComparison.OrdinalIgnoreCase);

    public static List<BackgroundImageProfileSettings> CreateDefaultProfiles()
    {
        var list = new List<BackgroundImageProfileSettings>(AllIds.Length);
        foreach (var id in AllIds)
            list.Add(new BackgroundImageProfileSettings { Id = id });
        return list;
    }
}

public sealed class AppSettings : INotifyPropertyChanged
{
    public const string DefaultEditorFontFamily =
        "JetBrains Mono, Cascadia Mono, Fira Code, DejaVu Sans Mono, Liberation Mono, monospace";
    public const string DefaultOutputFontFamily = "DejaVu Sans Mono, monospace";
    public const string DefaultReplFontFamily = "DejaVu Sans Mono, monospace";
    public const string DefaultOutputTimestampFormat = "HH:mm:ss.fff";

    // ---- Environment > General ----
    public string Theme { get; set; } = "Dark";
    public bool ShowAllThemes { get; set; }
    public string Language { get; set; } = "CSharp";
    /// <summary>Visual Studio project/solution version persisted from Export to Project (baseline ProjectVersion).</summary>
    public string ExportToProjectVersion { get; set; } = nameof(ProjectVersion.VS2010);
    public List<string> RecentFiles { get; set; } = new();
    public List<SavedAssemblyList> SavedAssemblyLists { get; set; } = new();
    public string OpenListSelectedName { get; set; } = "";
    /// <summary>Baseline RestoreAssemblies (kept under the historical property name).</summary>
    public bool RestoreLastAssemblyOnStartup { get; set; } = true;
    public bool RestoreTabsOnStartup { get; set; } = true;
    /// <summary>Baseline DecompileFullType: resolve member references to their enclosing class.</summary>
    public bool DecompileFullType { get; set; } = true;
    public int MaxRecentFiles { get; set; } = 30;
    public bool AllowMoreThanOneInstance { get; set; } = true;
    public string UICulture { get; set; } = "";
    public bool CheckForUpdatesOnStartup { get; set; }
    public string IgnoredUpdateVersion { get; set; } = "";
    public List<string> IgnoredUpdateWarnings { get; set; } = new();
    public bool ShowStartupTime { get; set; }
    /// <summary>Memory-map assembly files when opening them; when false the file is read into memory.</summary>
    public bool UseMemoryMappedIO { get; set; }
    /// <summary>Last selected page key in the Options dialog (remembers the page between opens).</summary>
    public string SettingsLastPageKey { get; set; } = "";
    public List<string> SavedAssemblies { get; set; } = new();
    public List<SavedTab> SavedTabs { get; set; } = new();
    public List<SavedTabGroup> SavedTabGroups { get; set; } = new();
    public int SavedActiveTabGroupIndex { get; set; }
    public List<string> AutoLoadedDependencyPaths { get; set; } = new();
    /// <summary>Persisted user bookmarks for this profile.</summary>
    public List<SavedBookmark> Bookmarks { get; set; } = new();
    /// <summary>Syntax highlight bookmark names/labels in the Bookmarks tool window and markers.</summary>
    public bool BookmarksSyntaxHighlight { get; set; } = true;
    public string BookmarksSearchText { get; set; } = "";
    public bool BookmarksShowTokens { get; set; } = true;
    public bool BookmarksShowModuleNames { get; set; }
    public bool BookmarksShowParameterTypes { get; set; } = true;
    public bool BookmarksShowParameterNames { get; set; } = true;
    public bool BookmarksShowDeclaringTypes { get; set; } = true;
    public bool BookmarksShowReturnTypes { get; set; } = true;
    public bool BookmarksShowNamespaces { get; set; }
    public bool BookmarksShowIntrinsicTypeKeywords { get; set; } = true;
    public List<SavedToolWindowState> ToolWindows { get; set; } = new();
    /// <summary>Orientation of tool-window tab groups for each dock side, including sides with no visible windows.</summary>
    public Dictionary<string, string> ToolWindowSideOrientations { get; set; } = new();
    public double BottomDockHeight { get; set; } = 300;
    public double TopDockHeight { get; set; } = 220;
    public double LeftDockWidth { get; set; } = 300;
    public double RightDockWidth { get; set; } = 280;
    public string DisassemblerSyntax { get; set; } = "Masm";
    [JsonIgnore]
    public int DisassemblerSyntaxIndex
    {
        get => DisassemblerSyntax switch { "Nasm" => 1, "Gas" => 2, _ => 0 };
        set => DisassemblerSyntax = value switch { 1 => "Nasm", 2 => "Gas", _ => "Masm" };
    }
    public bool DisassemblerShowInstructionAddress { get; set; } = true;
    public bool DisassemblerShowInstructionBytes { get; set; } = true;
    public bool DisassemblerShowILCode { get; set; } = true;
    public bool DisassemblerEmptyLineBetweenBasicBlocks { get; set; } = true;
    public bool DisassemblerAddLabels { get; set; } = true;

    // Window state
    public double WindowWidth { get; set; } = 1440;
    public double WindowHeight { get; set; } = 900;
    public double? WindowLeft { get; set; }
    public double? WindowTop { get; set; }
    public bool WindowMaximized { get; set; }
    public bool WindowFullScreen { get; set; }
    public double ExplorerWidth { get; set; } = 280;

    // ---- Environment > Fonts / legacy editor preferences ----
    public bool ShowLineNumbers { get; set; } = true;
    public double FontSize { get; set; } = 13.5;
    /// <summary>Alias for <see cref="FontSize"/> matching the editor/view-model naming.</summary>
    [JsonIgnore]
    public double EditorFontSize { get => FontSize; set => FontSize = value; }
    public string EditorFontFamily { get; set; } = DefaultEditorFontFamily;
    public string OutputFontFamily { get; set; } = DefaultOutputFontFamily;
    public double OutputFontSize { get; set; } = 12.0;
    public string HexFontFamily { get; set; } = "DejaVu Sans Mono, monospace";
    public double HexFontSize { get; set; } = 12.5;
    public string UiFontFamily { get; set; } = "Inter, DejaVu Sans, Liberation Sans, sans-serif";
    public double UiFontSize { get; set; } = 12.5;

    // ---- Hex Editor ----
    public int HexBytesPerRow { get; set; } = 16;
    public int HexBytesPerRowIndex
    {
        get => HexFormatCatalog.IndexOfBytesPerLine(HexBytesPerRow);
        set => HexBytesPerRow = HexFormatCatalog.BytesPerLineFromIndex(value);
    }
    public bool HexShowOffset { get; set; } = true;
    public bool HexShowValues { get; set; } = true;
    public bool HexShowAscii { get; set; } = true;
    public bool HexLowerCaseHex { get; set; }
    public bool HexOffsetLowerCaseHex { get; set; }
    public int HexGroupSize { get; set; } = 8;
    public int HexValueFormatIndex
    {
        get => HexFormatCatalog.IndexOfValueFormat(HexValueFormatFromSettings());
        set => HexValueFormat = HexFormatCatalog.ValueFormatFromIndex(value).ToString();
    }
    public string HexValueFormat { get; set; } = nameof(Controls.HexValueFormat.HexByte);
    public int HexOffsetFormatIndex
    {
        get => HexFormatCatalog.IndexOfOffsetFormat(HexOffsetFormatFromSettings());
        set => HexOffsetFormat = HexFormatCatalog.OffsetFormatFromIndex(value).ToString();
    }
    public string HexOffsetFormat { get; set; } = nameof(Controls.HexOffsetFormat.Hex);
    public bool HexUseRelativePositions { get; set; }
    public long HexBasePosition { get; set; }
    public int HexOffsetBitSize { get; set; }
    public bool HexEnableColorization { get; set; } = true;
    public bool HexHighlightCurrentLine { get; set; } = true;
    public bool HexHighlightCurrentValue { get; set; } = true;
    public bool HexHighlightActiveColumn { get; set; }
    public bool HexHighlightStructureUnderMouseCursor { get; set; } = true;
    public bool HexShowColumnLines { get; set; } = true;
    public int HexColumnLine0Index { get; set; } = (int)HexColumnLineKind.Solid;
    public int HexColumnLine1Index { get; set; } = (int)HexColumnLineKind.Solid;
    public int HexColumnGroupLine0Index { get; set; } = (int)HexColumnLineKind.Dashed_3_3;
    public int HexColumnGroupLine1Index { get; set; } = (int)HexColumnLineKind.Dashed_3_3;
    public bool HexHorizontalScrollBar { get; set; } = true;
    public bool HexVerticalScrollBar { get; set; } = true;
    public bool HexSelectionMargin { get; set; } = true;
    public bool HexGlyphMargin { get; set; } = true;
    public bool HexShowZoomControl { get; set; } = true;
    public bool HexEnableMouseWheelZoom { get; set; } = true;
    public bool HexRemoveExtraTextLineVerticalPixels { get; set; }
    public int HexEncodingCodePage { get; set; } = 65001;
    public int HexEncodingIndex
    {
        get => HexEncodingCatalog.IndexOfCodePage(HexEncodingCodePage);
        set => HexEncodingCodePage = HexEncodingCatalog.CodePageAtIndex(value);
    }
    /// <summary>Persisted hex editor search/replace state (baseline SearchSettings).</summary>
    public string HexSearchString { get; set; } = "";
    public string HexReplaceString { get; set; } = "";
    public bool HexSearchMatchCase { get; set; }
    public bool HexSearchBigEndian { get; set; }
    public string HexSearchDataKind { get; set; } = nameof(Controls.HexDataKind.Bytes);

    private Controls.HexValueFormat HexValueFormatFromSettings()
    {
        return Enum.TryParse<Controls.HexValueFormat>(HexValueFormat, true, out var parsed) ? parsed : Controls.HexValueFormat.HexByte;
    }

    private Controls.HexOffsetFormat HexOffsetFormatFromSettings()
    {
        return Enum.TryParse<Controls.HexOffsetFormat>(HexOffsetFormat, true, out var parsed) ? parsed : Controls.HexOffsetFormat.Hex;
    }
    public int DebuggerMemoryBytesPerRow { get; set; } = 16;
    public int DebuggerMemoryBytesPerRowIndex
    {
        get => DebuggerMemoryBytesPerRow switch { 8 => 0, 32 => 2, _ => 1 };
        set => DebuggerMemoryBytesPerRow = value switch { 0 => 8, 2 => 32, _ => 16 };
    }
    public bool DebuggerMemoryShowAscii { get; set; } = true;
    public bool DebuggerMemoryLowerCaseHex { get; set; }
    public string DebuggerMemoryFontFamily { get; set; } = "DejaVu Sans Mono, monospace";
    public double DebuggerMemoryFontSize { get; set; } = 13;
    public int DebuggerMemoryGroupSize { get; set; }
    public int DebuggerMemoryGroupSizeIndex
    {
        get => DebuggerMemoryGroupSize == 8 ? 2 : DebuggerMemoryGroupSize == 4 ? 1 : 0;
        set => DebuggerMemoryGroupSize = value switch { 1 => 4, 2 => 8, _ => 0 };
    }
    public bool BackgroundImageApplyToHexViewer { get; set; } = true;

    // ---- Background Image ----
    public bool BackgroundImageEnabled { get; set; }
    public string BackgroundImagePath { get; set; } = "";
    public double BackgroundImageOpacity { get; set; } = 0.25;
    public string BackgroundImageStretch { get; set; } = "Uniform";
    public bool BackgroundImageApplyToTextViewer { get; set; } = true;
    public bool BackgroundImageApplyToHexEditor { get; set; }
    /// <summary>Per-target background image profiles (DocumentViewer/REPL/CodeEditor/Logger/Hex Editor/Default).</summary>
    public List<BackgroundImageProfileSettings> BackgroundImageProfiles { get; set; } = BackgroundImageProfileSettings.CreateDefaultProfiles();

    // ---- Decompiler > C# ----
    public bool ShowXmlDocumentation { get; set; } = true;
    public bool UseDebugSymbols { get; set; } = true;
    public bool CSharpDecompileMemberBodies { get; set; } = true;
    public bool CSharpUsingDeclarations { get; set; } = true;
    public bool CSharpUsingStatement { get; set; } = true;
    public bool CSharpForEachStatement { get; set; } = true;
    public bool CSharpLockStatement { get; set; } = true;
    public bool CSharpSwitchStatementOnString { get; set; } = true;
    public bool CSharpQueryExpressions { get; set; } = true;
    public bool CSharpAutomaticProperties { get; set; } = true;
    public bool CSharpAutomaticEvents { get; set; } = true;
    public bool CSharpAnonymousMethods { get; set; } = true;
    public bool CSharpExpressionTrees { get; set; } = true;
    public bool CSharpYieldReturn { get; set; } = true;
    public bool CSharpAsyncAwait { get; set; } = true;
    public bool CSharpAsyncEnumerator { get; set; } = true;
    public bool CSharpStringInterpolation { get; set; } = true;
    public bool CSharpSwitchExpressions { get; set; } = true;
    public bool CSharpRecursivePatternMatching { get; set; } = true;
    public bool CSharpRanges { get; set; } = true;
    public bool CSharpFunctionPointers { get; set; } = true;
    public bool CSharpEmitCalliAsInvocationExpression { get; set; }
    public bool CSharpRequiredMembers { get; set; } = true;
    public bool CSharpInitAccessors { get; set; } = true;
    public bool CSharpRecordClasses { get; set; } = true;
    public bool CSharpRecordStructs { get; set; } = true;
    public bool CSharpParamsCollections { get; set; } = true;
    public bool CSharpRefReadOnlyParameters { get; set; } = true;
    public bool CSharpScopedRef { get; set; } = true;
    public bool CSharpUtf8StringLiterals { get; set; } = true;
    public bool CSharpFirstClassSpanTypes { get; set; } = true;
    public bool CSharpPrimaryConstructorSyntax { get; set; } = true;
    public bool CSharpNullableReferenceTypes { get; set; } = true;
    public bool CSharpFileScopedNamespaces { get; set; } = true;
    public bool CSharpDeconstruction { get; set; } = true;
    public bool CSharpFoldBraces { get; set; }
    public bool CSharpExpandMemberDefinitions { get; set; }
    public bool CSharpExpandUsingDeclarations { get; set; }
    public bool CSharpAlwaysUseBraces { get; set; } = true;
    public bool CSharpSortCustomAttributes { get; set; }
    public bool CSharpSortMembers { get; set; }
    public bool CSharpSortSystemUsingStatementsFirst { get; set; } = true;
    public bool CSharpAllowFieldInitializers { get; set; } = true;
    public bool CSharpRemoveEmptyDefaultConstructors { get; set; } = true;
    public bool CSharpTypeAddInternalModifier { get; set; } = true;
    public bool CSharpMemberAddPrivateModifier { get; set; } = true;
    public bool CSharpFullyQualifyAmbiguousTypeNames { get; set; } = true;
    public bool CSharpFullyQualifyAllTypes { get; set; }
    public bool CSharpForceShowAllMembers { get; set; }
    public bool CSharpUseSourceCodeOrder { get; set; } = true;
    public bool CSharpOneCustomAttributePerLine { get; set; } = true;
    public bool CSharpHexadecimalNumbers { get; set; }
    public bool CSharpInsertParenthesesForReadability { get; set; } = true;
    public bool CSharpObjectOrCollectionInitializers { get; set; } = true;
    public bool CSharpIntroduceIncrementAndDecrement { get; set; } = true;
    public bool CSharpMakeAssignmentExpressions { get; set; } = true;
    public bool CSharpAlwaysGenerateExceptionVariableForCatchBlocksUnlessTypeIsObject { get; set; }
    public bool CSharpRemoveNewDelegateClass { get; set; } = true;
    public int CSharpMaxArrayElements { get; set; } = 10000;
    public int CSharpMaxStringLength { get; set; } = 10000;
    public bool ShowTokenAndRvaComments { get; set; } = true;

    private int[] _csharpDecompilationOrder = [4, 3, 2, 1, 0];

    public int CSharpDecompilationOrder0 { get => _csharpDecompilationOrder[0]; set => SetCSharpDecompilationOrder(0, value); }
    public int CSharpDecompilationOrder1 { get => _csharpDecompilationOrder[1]; set => SetCSharpDecompilationOrder(1, value); }
    public int CSharpDecompilationOrder2 { get => _csharpDecompilationOrder[2]; set => SetCSharpDecompilationOrder(2, value); }
    public int CSharpDecompilationOrder3 { get => _csharpDecompilationOrder[3]; set => SetCSharpDecompilationOrder(3, value); }
    public int CSharpDecompilationOrder4 { get => _csharpDecompilationOrder[4]; set => SetCSharpDecompilationOrder(4, value); }

    public int[] GetCSharpDecompilationOrder() => _csharpDecompilationOrder.ToArray();

    public void SetCSharpDecompilationOrderValues(IReadOnlyList<int>? values)
    {
        if (values is null || values.Count != 5)
            return;
        var copy = values.ToArray();
        if (!IsMemberOrderPermutation(copy))
            return;
        _csharpDecompilationOrder = copy;
        for (int i = 0; i < 5; i++)
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs($"CSharpDecompilationOrder{i}"));
    }

    private void SetCSharpDecompilationOrder(int index, int value)
    {
        if (value < 0 || value > 4)
            return;
        if (_csharpDecompilationOrder[index] == value)
            return;
        int other = Array.IndexOf(_csharpDecompilationOrder, value);
        if (other >= 0)
            _csharpDecompilationOrder[other] = _csharpDecompilationOrder[index];
        _csharpDecompilationOrder[index] = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs($"CSharpDecompilationOrder{index}"));
        if (other >= 0 && other != index)
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs($"CSharpDecompilationOrder{other}"));
    }

    // ---- Decompiler > IL ----
    public bool ILShowMetadataTokens { get; set; } = true;
    public bool ILShowTokenAndRvaComments { get; set; } = true;
    public bool ILShowMetadataTokensInBase10 { get; set; }
    public bool ILShowRawRVAOffsetAndBytes { get; set; }
    public bool ILExpandMemberDefinitions { get; set; }
    public bool ILDecodeCustomAttributeBlobs { get; set; } = true;
    public bool ILDetectControlStructure { get; set; } = true;
    public bool ILShowSequencePoints { get; set; }
    // Baseline IL (ILSpy) options.
    public bool ILShowXmlDocumentation { get; set; } = true;
    public bool ILShowInstructionBytes { get; set; } = true;
    public bool ILShowOpCodeComments { get; set; }
    public bool ILSortMembers { get; set; }
    public bool ILShowLineNumbersAndFilenames { get; set; } = true;
    public bool ILHexadecimalNumbers { get; set; }
    public bool ILShowILComments { get; set; } = true;
    public int ILMaxStringLength { get; set; } = 10000;

    // ---- Disassembler code styles ----
    public bool DisassemblerOpenNewTab { get; set; } = true;
    public bool DisassemblerShowCode { get; set; } = true;
    public DisassemblyCodeStyleSettings DisassemblerMasmSettings { get; set; } = DisassemblyCodeStyleSettings.CreateMasmDefaults();
    public DisassemblyCodeStyleSettings DisassemblerNasmSettings { get; set; } = DisassemblyCodeStyleSettings.CreateNasmDefaults();
    public DisassemblyCodeStyleSettings DisassemblerGasSettings { get; set; } = DisassemblyCodeStyleSettings.CreateGasDefaults();

    // ---- Compiler > Auto Compile ----
    public bool AutoCompileEnabled { get; set; } = true;
    public int AutoCompileDelayMilliseconds { get; set; } = 750;

    // ---- Compiler > C# ----
    public string CSharpCompilerLanguageVersion { get; set; } = "Latest";
    public string CSharpCompilerPreprocessorSymbols { get; set; } = "TRACE";
    public bool CSharpCompilerOptimize { get; set; } = true;
    public bool CSharpCompilerCheckOverflow { get; set; }
    public bool CSharpCompilerAllowUnsafe { get; set; } = true;
    public string CSharpCompilerNullableContext { get; set; } = "Enable";

    // ---- Compiler > Visual Basic ----
    public string VisualBasicCompilerPreprocessorSymbols { get; set; } = "TRACE";
    public bool VisualBasicCompilerOptimize { get; set; } = true;
    public bool VisualBasicCompilerOptionExplicit { get; set; } = true;
    public bool VisualBasicCompilerOptionInfer { get; set; } = true;
    public bool VisualBasicCompilerOptionStrict { get; set; }
    public bool VisualBasicCompilerOptionCompareBinary { get; set; } = true;
    public bool VisualBasicCompilerEmbedVbRuntime { get; set; }

    // ---- Code Editor ----
    public bool CodeEditorShowLineNumbers { get; set; } = true;
    public bool CodeEditorWordWrap { get; set; } = true;
    public bool CodeEditorHighlightCurrentLine { get; set; } = true;
    public int CodeEditorTabSize { get; set; } = 4;
    public int CodeEditorIndentationSize { get; set; } = 4;
    public bool CodeEditorConvertTabsToSpaces { get; set; }
    public bool CodeEditorAllowScrollBelowDocument { get; set; } = true;
    public bool CodeEditorShowSpaces { get; set; }
    public bool CodeEditorShowTabs { get; set; }
    public bool CodeEditorShowEndOfLine { get; set; }
    public bool CodeEditorEnableHyperlinks { get; set; } = true;
    public string CodeEditorFontFamily { get; set; } = "";
    public double CodeEditorFontSize { get; set; }
    public bool CodeEditorMouseWheelZoom { get; set; } = true;
    public bool CodeEditorShowZoomControl { get; set; } = true;
    public bool CodeEditorLineSeparators { get; set; } = true;
    public int CodeEditorBlockStructureLineKind { get; set; } = 3;
    public bool CodeEditorSelectionMargin { get; set; } = true;
    public bool CodeEditorUseVirtualSpace { get; set; }
    public int CodeEditorHorizontalScrollBarVisibility { get; set; }
    public int CodeEditorVerticalScrollBarVisibility { get; set; }
    public bool CodeEditorHighlightReferences { get; set; } = true;
    public bool CodeEditorDisplayUrlsAsHyperlinks { get; set; } = true;
    public bool CodeEditorWordWrapVisualGlyphs { get; set; } = true;
    public bool CodeEditorHighlightRelatedKeywords { get; set; } = true;
    public bool CodeEditorBraceMatching { get; set; } = true;
    public bool CodeEditorShowBlockStructure { get; set; } = true;
    public bool CodeEditorCompressEmptyOrWhitespaceLines { get; set; }
    public bool CodeEditorCompressNonLetterLines { get; set; }
    public bool CodeEditorMinimumLineSpacing { get; set; }
    public bool CodeEditorGlyphMargin { get; set; } = true;
    public bool CodeEditorCutOrCopyBlankLineIfNoSelection { get; set; } = true;
    public bool CodeEditorForceClearTypeIfNeeded { get; set; }
    /// <summary>Baseline Code Editor C# scroll bar visibility aliases (true = Auto/Visible).</summary>
    [JsonIgnore]
    public bool CodeEditorHorizontalScrollBar
    {
        get => CodeEditorHorizontalScrollBarVisibility <= 1;
        set => CodeEditorHorizontalScrollBarVisibility = value ? 0 : 3;
    }
    [JsonIgnore]
    public bool CodeEditorVerticalScrollBar
    {
        get => CodeEditorVerticalScrollBarVisibility <= 1;
        set => CodeEditorVerticalScrollBarVisibility = value ? 0 : 3;
    }

    // ---- Code Editor > Visual Basic (per-language baseline profile) ----
    public bool CodeEditorVbShowLineNumbers { get; set; } = true;
    public bool CodeEditorVbWordWrap { get; set; } = true;
    public bool CodeEditorVbHighlightCurrentLine { get; set; } = true;
    public int CodeEditorVbTabSize { get; set; } = 4;
    public int CodeEditorVbIndentationSize { get; set; } = 4;
    public bool CodeEditorVbConvertTabsToSpaces { get; set; }
    public bool CodeEditorVbAllowScrollBelowDocument { get; set; } = true;
    public bool CodeEditorVbShowSpaces { get; set; }
    public bool CodeEditorVbShowTabs { get; set; }
    public bool CodeEditorVbShowEndOfLine { get; set; }
    public bool CodeEditorVbEnableHyperlinks { get; set; } = true;
    public bool CodeEditorVbMouseWheelZoom { get; set; } = true;
    public bool CodeEditorVbShowZoomControl { get; set; } = true;
    public bool CodeEditorVbLineSeparators { get; set; } = true;
    public int CodeEditorVbBlockStructureLineKind { get; set; } = 3;
    public bool CodeEditorVbSelectionMargin { get; set; } = true;
    public bool CodeEditorVbUseVirtualSpace { get; set; }
    public int CodeEditorVbHorizontalScrollBarVisibility { get; set; }
    public int CodeEditorVbVerticalScrollBarVisibility { get; set; }
    public bool CodeEditorVbHighlightReferences { get; set; } = true;
    public bool CodeEditorVbDisplayUrlsAsHyperlinks { get; set; } = true;
    public bool CodeEditorVbWordWrapVisualGlyphs { get; set; } = true;
    public bool CodeEditorVbHighlightRelatedKeywords { get; set; } = true;
    public bool CodeEditorVbBraceMatching { get; set; } = true;
    public bool CodeEditorVbShowBlockStructure { get; set; } = true;
    public bool CodeEditorVbCompressEmptyOrWhitespaceLines { get; set; }
    public bool CodeEditorVbCompressNonLetterLines { get; set; }
    public bool CodeEditorVbMinimumLineSpacing { get; set; }
    public bool CodeEditorVbGlyphMargin { get; set; } = true;
    public bool CodeEditorVbCutOrCopyBlankLineIfNoSelection { get; set; } = true;
    public bool CodeEditorVbForceClearTypeIfNeeded { get; set; }
    public string CodeEditorVbFontFamily { get; set; } = "";
    public double CodeEditorVbFontSize { get; set; }
    [JsonIgnore]
    public bool CodeEditorVbHorizontalScrollBar
    {
        get => CodeEditorVbHorizontalScrollBarVisibility <= 1;
        set => CodeEditorVbHorizontalScrollBarVisibility = value ? 0 : 3;
    }
    [JsonIgnore]
    public bool CodeEditorVbVerticalScrollBar
    {
        get => CodeEditorVbVerticalScrollBarVisibility <= 1;
        set => CodeEditorVbVerticalScrollBarVisibility = value ? 0 : 3;
    }

    // ---- Text Viewer ----
    public bool TextViewerShowLineNumbers { get; set; } = true;
    public bool TextViewerHighlightCurrentLine { get; set; } = true;
    public bool TextViewerBraceMatching { get; set; } = true;
    public bool TextViewerWordWrap { get; set; } = true;
    public int TextViewerTabSize { get; set; } = 4;
    public double TextViewerZoom { get; set; } = 100.0;
    public bool TextViewerMouseWheelZoom { get; set; } = true;
    public bool TextViewerCutOrCopyBlankLineIfNoSelection { get; set; } = true;
    public bool TextViewerHighlightReferences { get; set; } = true;
    public bool TextViewerHighlightRelatedKeywords { get; set; } = true;
    public bool TextViewerShowIndentGuides { get; set; } = true;
    public bool TextViewerShowBlockStructureLines { get; set; } = true;
    public bool TextViewerShowXmlDocumentation { get; set; } = true;
    public bool TextViewerCompressBlankLines { get; set; } = true;
    public bool TextViewerCompressLinesWithoutAlphanumeric { get; set; } = true;
    public bool TextViewerLineSeparators { get; set; } = true;
    public int TextViewerBlockStructureLineKind { get; set; } = 3;
    public bool TextViewerSelectionMargin { get; set; } = true;
    public bool TextViewerGlyphMargin { get; set; } = true;
    public bool TextViewerShowZoomControl { get; set; } = true;
    public bool TextViewerMinimumLineSpacing { get; set; }
    public int TextViewerHorizontalScrollBarVisibility { get; set; }
    public int TextViewerVerticalScrollBarVisibility { get; set; }
    public bool TextViewerWordWrapVisualGlyphs { get; set; } = true;
    public bool TextViewerDisplayUrlsAsHyperlinks { get; set; } = true;
    [JsonIgnore]
    public bool TextViewerHorizontalScrollBar
    {
        get => TextViewerHorizontalScrollBarVisibility <= 1;
        set => TextViewerHorizontalScrollBarVisibility = value ? 0 : 3;
    }
    [JsonIgnore]
    public bool TextViewerVerticalScrollBar
    {
        get => TextViewerVerticalScrollBarVisibility <= 1;
        set => TextViewerVerticalScrollBarVisibility = value ? 0 : 3;
    }

    // ---- Find / Replace (shared across documents) ----
    public bool FindMatchCase { get; set; }
    public bool FindWholeWord { get; set; }
    public bool FindUseRegex { get; set; }
    public string FindText { get; set; } = "";
    public string ReplaceText { get; set; } = "";

    // ---- Search panel ----
    public int SearchType { get; set; }
    public int SearchLocation { get; set; }
    public bool SearchSyntaxHighlight { get; set; } = true;
    public bool SearchMatchCase { get; set; }
    public bool SearchUseRegex { get; set; }
    public bool SearchWholeWord { get; set; }
    public bool SearchMatchAnyTerm { get; set; }
    public bool SearchDecompiledData { get; set; } = true;
    public bool SearchFrameworkAssemblies { get; set; } = true;
    public bool SearchCompilerGeneratedMembers { get; set; } = true;

    // ---- Output Window ----
    public bool OutputShowTimestamps { get; set; } = true;
    public string OutputTimestampFormat { get; set; } = DefaultOutputTimestampFormat;
    public bool OutputWordWrap { get; set; } = true;
    public bool OutputShowLineNumbers { get; set; } = true;
    public bool OutputHighlightCurrentLine { get; set; } = true;
    public bool OutputShowVirtualSpace { get; set; }
    public string OutputFilterText { get; set; } = "";
    public int OutputTabSize { get; set; } = 4;
    public int OutputIndentationSize { get; set; } = 4;
    public bool OutputConvertTabsToSpaces { get; set; }
    public bool OutputHorizontalScrollBar { get; set; } = true;
    public bool OutputVerticalScrollBar { get; set; } = true;
    public bool OutputHighlightReferences { get; set; } = true;
    public bool OutputHighlightRelatedKeywords { get; set; } = true;
    public bool OutputBraceMatching { get; set; } = true;
    public bool OutputLineSeparators { get; set; } = true;
    public bool OutputShowBlockStructure { get; set; } = true;
    public int OutputBlockStructureLineKind { get; set; } = 3;
    public bool OutputCompressEmptyOrWhitespaceLines { get; set; }
    public bool OutputCompressNonLetterLines { get; set; }
    public bool OutputMinimumLineSpacing { get; set; }
    public bool OutputSelectionMargin { get; set; } = true;
    public bool OutputGlyphMargin { get; set; } = true;
    public bool OutputMouseWheelZoom { get; set; } = true;
    public bool OutputShowZoomControl { get; set; } = true;
    public bool OutputWordWrapVisualGlyphs { get; set; } = true;
    public bool OutputDisplayUrlsAsHyperlinks { get; set; } = true;
    public bool OutputCutOrCopyBlankLineIfNoSelection { get; set; } = true;
    public bool OutputForceClearTypeIfNeeded { get; set; }
    public double OutputZoom { get; set; } = 100;

    // ---- Analyzer ----
    public bool AnalyzerShowTokens { get; set; } = true;
    public bool AnalyzerSyntaxHighlight { get; set; } = true;
    public bool AnalyzerSingleClickExpands { get; set; } = true;

    // ---- String Searcher ----
    public bool StringSearcherMatchCase { get; set; }
    public bool StringSearcherWholeWord { get; set; }
    public bool StringSearcherUseRegex { get; set; }
    public bool StringSearcherMatchFormattedString { get; set; }
    public bool StringSearcherShowCompilerGenerated { get; set; } = true;
    public string StringSearcherFilterText { get; set; } = "";

    // ---- Windows Explorer integration (old General settings page) ----
    public bool WindowsExplorerIntegration { get; set; }

    // ---- Extension management ----
    public List<string> DisabledExtensions { get; set; } = new();

    // ---- MCP servers (JSON keys mcp.*) ----
    [JsonPropertyName("mcp.enabled")]
    public bool McpEnabled { get; set; }
    [JsonPropertyName("mcp.host")]
    public string McpHost { get; set; } = "localhost";
    [JsonPropertyName("mcp.port")]
    public int McpPort { get; set; } = 3000;
    [JsonPropertyName("mcp.log")]
    public List<string> McpLogMessages { get; set; } = new();

    /// <summary>Baseline McpSettings.EnableServer alias for <see cref="McpEnabled"/>.</summary>
    [JsonIgnore]
    public bool McpEnableServer { get => McpEnabled; set => McpEnabled = value; }

    // ---- Assembly Explorer ----
    public bool ExplorerShowMetadataTokens { get; set; } = true;
    public bool ExplorerShowAssemblyVersion { get; set; } = true;
    public bool ExplorerShowAssemblyPublicKeyToken { get; set; }
    public bool ExplorerSingleClickExpand { get; set; } = true;
    public bool ExplorerSyntaxHighlight { get; set; } = true;
    public bool ExplorerShowCompilerGeneratedMembers { get; set; }
    public int ExplorerFilterDraggedItems { get; set; } = 1;

    private int[] _explorerMemberOrder = [4, 3, 2, 1, 0];

    public int ExplorerMemberOrder0 { get => _explorerMemberOrder[0]; set => SetExplorerMemberOrder(0, value); }
    public int ExplorerMemberOrder1 { get => _explorerMemberOrder[1]; set => SetExplorerMemberOrder(1, value); }
    public int ExplorerMemberOrder2 { get => _explorerMemberOrder[2]; set => SetExplorerMemberOrder(2, value); }
    public int ExplorerMemberOrder3 { get => _explorerMemberOrder[3]; set => SetExplorerMemberOrder(3, value); }
    public int ExplorerMemberOrder4 { get => _explorerMemberOrder[4]; set => SetExplorerMemberOrder(4, value); }

    public int[] GetExplorerMemberOrder() => _explorerMemberOrder.ToArray();
    public void SetExplorerMemberOrderValues(IReadOnlyList<int> values)
    {
        if (values is null || values.Count != 5)
            return;
        var copy = values.ToArray();
        if (!IsMemberOrderPermutation(copy))
            return;
        _explorerMemberOrder = copy;
        for (int i = 0; i < 5; i++)
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs($"ExplorerMemberOrder{i}"));
    }

    private void SetExplorerMemberOrder(int index, int value)
    {
        if (value < 0 || value > 4)
            return;
        if (_explorerMemberOrder[index] == value)
            return;
        int other = Array.IndexOf(_explorerMemberOrder, value);
        if (other >= 0)
            _explorerMemberOrder[other] = _explorerMemberOrder[index];
        _explorerMemberOrder[index] = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs($"ExplorerMemberOrder{index}"));
        if (other >= 0 && other != index)
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs($"ExplorerMemberOrder{other}"));
    }

    private static bool IsMemberOrderPermutation(IReadOnlyList<int> values)
    {
        if (values.Count != 5)
            return false;
        var seen = new bool[5];
        foreach (var v in values)
        {
            if (v < 0 || v > 4 || seen[v])
                return false;
            seen[v] = true;
        }
        return true;
    }

    // ---- Debugger ----
    public bool DebuggerStopAtEntryDefault { get; set; }
    public bool DebuggerLogSessionOutput { get; set; } = true;
    // Baseline DebuggerSettingsOptions properties persisted under DebuggerSettingsKeys names.
    public bool DebuggerUseHexadecimal { get; set; } = true;
    public bool DebuggerUseDigitSeparators { get; set; }
    public bool DebuggerSyntaxHighlight { get; set; } = true;
    public bool DebuggerAutoOpenLocalsWindow { get; set; } = true;
    public bool DebuggerFullString { get; set; }
    public bool DebuggerUseMemoryModules { get; set; }
    public bool DebuggerPropertyEvalAndFunctionCalls { get; set; } = true;
    public bool DebuggerUseStringConversionFunction { get; set; } = true;
    public bool DebuggerPreventManagedDebuggerDetection { get; set; } = true;
    public bool DebuggerAntiIsDebuggerPresent { get; set; } = true;
    public bool DebuggerAntiCheckRemoteDebuggerPresent { get; set; } = true;
    public bool DebuggerAntiNtRaiseHardError { get; set; }
    public bool DebuggerAntiCloseHandle { get; set; } = true;
    public bool DebuggerIgnoreBreakInstructions { get; set; }
    public bool DebuggerBreakAllProcesses { get; set; } = true;
    public bool DebuggerEnableManagedDebuggingAssistants { get; set; } = true;
    public bool DebuggerEnableJustMyCodeDebugging { get; set; }
    public bool DebuggerStepOverCodeInSystemModules { get; set; }
    public bool DebuggerOnlyStepIntoCodeInPrimaryModule { get; set; }
    public bool DebuggerShowRawStructureOfObjects { get; set; }
    public bool DebuggerSuppressJITOptimizationSystemModules { get; set; } = true;
    public bool DebuggerSuppressJITOptimizationProgramModules { get; set; } = true;
    public bool DebuggerFocusActiveProcess { get; set; } = true;
    public bool DebuggerFocusDebuggerWhenProcessBreaks { get; set; } = true;
    public bool DebuggerShowReturnValues { get; set; } = true;
    public bool DebuggerRedirectGuiConsoleOutput { get; set; } = true;
    public bool DebuggerAsyncDebugging { get; set; } = true;
    public bool DebuggerStepOverPropertiesAndOperators { get; set; } = true;
    public bool DebuggerIgnoreUnhandledExceptions { get; set; }
    public bool DebuggerHighlightChangedVariables { get; set; } = true;
    public bool DebuggerSortParameters { get; set; }
    public bool DebuggerSortLocals { get; set; }
    public bool DebuggerGroupParametersAndLocalsTogether { get; set; }
    public bool DebuggerShowCompilerGeneratedVariables { get; set; }
    public bool DebuggerShowDecompilerGeneratedVariables { get; set; } = true;
    public bool DebuggerShowOnlyPublicMembers { get; set; }
    public bool DebuggerShowRawLocals { get; set; }
    public bool DebuggerHideCompilerGeneratedMembers { get; set; } = true;
    public bool DebuggerRespectHideMemberAttributes { get; set; } = true;
    public bool DebuggerHideDeprecatedError { get; set; }
    // Persisted debugger tool state (breakpoints, exceptions, module breakpoints, watches, panes, output).
    public List<SavedDebugBreakpoint> DebuggerBreakpoints { get; set; } = new();
    public List<SavedDebuggerExceptionSetting> DebuggerExceptionSettings { get; set; } = new();
    public bool DebuggerBreakOnAllExceptions { get; set; }
    public List<SavedDebuggerModuleBreakpoint> DebuggerModuleBreakpoints { get; set; } = new();
    public List<string> DebuggerWatch1 { get; set; } = new();
    public List<string> DebuggerWatch2 { get; set; } = new();
    public List<string> DebuggerWatch3 { get; set; } = new();
    public List<string> DebuggerWatch4 { get; set; } = new();
    public List<SavedDebugProgramOptions> DebuggerProgramOptions { get; set; } = new();
    public bool DebuggerOutputShowProgramStdout { get; set; } = true;
    public bool DebuggerOutputShowProgramStderr { get; set; } = true;
    public bool DebuggerOutputShowDebuggerMessages { get; set; } = true;
    public bool DebuggerOutputShowModuleEvents { get; set; } = true;
    public bool DebuggerOutputShowThreadEvents { get; set; } = true;
    public bool DebuggerOutputShowProcessEvents { get; set; } = true;
    public bool DebuggerOutputShowExceptionEvents { get; set; } = true;
    public bool DebuggerCallStackShowModuleNames { get; set; } = true;
    public bool DebuggerCallStackShowParameterTypes { get; set; } = true;
    public bool DebuggerCallStackShowParameterNames { get; set; } = true;
    public bool DebuggerCallStackShowParameterValues { get; set; } = true;
    public bool DebuggerCallStackShowDeclaringType { get; set; } = true;
    public bool DebuggerCallStackShowNamespace { get; set; } = true;
    public bool DebuggerCallStackShowReturnType { get; set; } = true;
    public bool DebuggerCallStackShowTokens { get; set; } = true;
    public bool DebuggerCallStackShowIntrinsicKeywords { get; set; } = true;
    public bool DebuggerCallStackShowFunctionOffset { get; set; } = true;
    public string DebuggerCallStackLanguage { get; set; } = "C#";
    public string DebuggerEvaluatorLanguage { get; set; } = "C#";
    public string DebuggerRuntimeSelection { get; set; } = ".NET";
    public Dictionary<string, string> DebuggerRuntimeLanguages { get; set; } = new();
    public bool DebuggerOutputShowModuleLoadEvents { get; set; } = true;
    public bool DebuggerOutputShowModuleUnloadEvents { get; set; } = true;
    public bool DebuggerOutputShowStepFilteringMessages { get; set; } = true;
    public bool DebuggerOutputShowMdaMessages { get; set; } = true;
    public bool DebuggerOutputShowProcessExitEvents { get; set; } = true;
    public bool DebuggerOutputShowThreadExitEvents { get; set; } = true;
    public bool DebuggerShowBreakpointsPane { get; set; } = true;
    public bool DebuggerShowProcessesPane { get; set; } = true;
    public bool DebuggerShowThreadsPane { get; set; } = true;
    public bool DebuggerShowCallStackPane { get; set; } = true;
    public bool DebuggerShowVariablesPane { get; set; } = true;
    public bool DebuggerShowAutosPane { get; set; } = true;
    public bool DebuggerShowStaticFieldsPane { get; set; } = true;
    public bool DebuggerShowEvaluatePane { get; set; } = true;
    public bool DebuggerShowOutputPane { get; set; } = true;

    // ---- BAML Decompiler ----
    public bool BamlAutoDecompileResources { get; set; } = true;
    public bool BamlOneAttributePerLine { get; set; } = true;
    public bool BamlUseTabs { get; set; } = true;
    public bool BamlDisassembleBaml { get; set; }
    public bool BamlEmitErrorComments { get; set; } = true;

    // ---- REPL / C# Interactive ----
    public string ReplFontFamily { get; set; } = DefaultReplFontFamily;
    public double ReplFontSize { get; set; } = 12.5;
    public bool ReplWordWrap { get; set; } = true;
    // Persisted for the Panels pass (the current REPL surface renders as TextBox/TextBlock).
    public bool ReplLineNumbers { get; set; } = true;
    public bool ReplHighlightCurrentLine { get; set; } = true;
    public int ReplTabSize { get; set; } = 4;
    /// <summary>Active REPL language: C# or VB.</summary>
    public string ReplLanguage { get; set; } = "C#";
    public string ReplVbFontFamily { get; set; } = DefaultReplFontFamily;
    public double ReplVbFontSize { get; set; } = 12.5;
    public bool ReplVbWordWrap { get; set; } = true;
    public bool ReplVbLineNumbers { get; set; } = true;
    public bool ReplVbHighlightCurrentLine { get; set; } = true;
    public int ReplVbTabSize { get; set; } = 4;
    public int ReplIndentationSize { get; set; } = 4;
    public bool ReplConvertTabsToSpaces { get; set; }
    public bool ReplMouseWheelZoom { get; set; } = true;
    public double ReplZoom { get; set; } = 100;
    public bool ReplUseVirtualSpace { get; set; }
    public bool ReplWordWrapVisualGlyphs { get; set; } = true;
    public bool ReplCutOrCopyBlankLineIfNoSelection { get; set; } = true;
    public bool ReplDisplayUrlsAsHyperlinks { get; set; } = true;
    public bool ReplForceClearTypeIfNeeded { get; set; }
    public bool ReplHorizontalScrollBar { get; set; } = true;
    public bool ReplVerticalScrollBar { get; set; } = true;
    public bool ReplHighlightReferences { get; set; } = true;
    public bool ReplHighlightRelatedKeywords { get; set; } = true;
    public bool ReplBraceMatching { get; set; } = true;
    public bool ReplLineSeparators { get; set; } = true;
    public bool ReplShowBlockStructure { get; set; } = true;
    public int ReplBlockStructureLineKind { get; set; } = 3;
    public bool ReplCompressEmptyOrWhitespaceLines { get; set; }
    public bool ReplCompressNonLetterLines { get; set; }
    public bool ReplMinimumLineSpacing { get; set; }
    public bool ReplSelectionMargin { get; set; } = true;
    public bool ReplGlyphMargin { get; set; } = true;
    public bool ReplShowZoomControl { get; set; } = true;

    public int ReplVbIndentationSize { get; set; } = 4;
    public bool ReplVbConvertTabsToSpaces { get; set; }
    public bool ReplVbMouseWheelZoom { get; set; } = true;
    public double ReplVbZoom { get; set; } = 100;
    public bool ReplVbUseVirtualSpace { get; set; }
    public bool ReplVbWordWrapVisualGlyphs { get; set; } = true;
    public bool ReplVbCutOrCopyBlankLineIfNoSelection { get; set; } = true;
    public bool ReplVbDisplayUrlsAsHyperlinks { get; set; } = true;
    public bool ReplVbForceClearTypeIfNeeded { get; set; }
    public bool ReplVbHorizontalScrollBar { get; set; } = true;
    public bool ReplVbVerticalScrollBar { get; set; } = true;
    public bool ReplVbHighlightReferences { get; set; } = true;
    public bool ReplVbHighlightRelatedKeywords { get; set; } = true;
    public bool ReplVbBraceMatching { get; set; } = true;
    public bool ReplVbLineSeparators { get; set; } = true;
    public bool ReplVbShowBlockStructure { get; set; } = true;
    public int ReplVbBlockStructureLineKind { get; set; } = 3;
    public bool ReplVbCompressEmptyOrWhitespaceLines { get; set; }
    public bool ReplVbCompressNonLetterLines { get; set; }
    public bool ReplVbMinimumLineSpacing { get; set; }
    public bool ReplVbSelectionMargin { get; set; } = true;
    public bool ReplVbGlyphMargin { get; set; } = true;
    public bool ReplVbShowZoomControl { get; set; } = true;

    /// <summary>Raised after CopyFrom applies settings to this instance.</summary>
    public event EventHandler? Changed;

    public event PropertyChangedEventHandler? PropertyChanged;

    public AppSettings Clone()
    {
        var copy = new AppSettings();
        copy.CopyFrom(this);
        return copy;
    }

    public void CopyFrom(AppSettings other)
    {
        if (other is null)
            return;
        foreach (var property in typeof(AppSettings).GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (!property.CanRead || !property.CanWrite || property.GetIndexParameters().Length > 0)
                continue;
            if (property.Name.StartsWith("ExplorerMemberOrder", StringComparison.Ordinal) ||
                property.Name.StartsWith("CSharpDecompilationOrder", StringComparison.Ordinal))
                continue;
            // Compatibility aliases marked [JsonIgnore] derive from the persisted property
            // (scroll bar bool aliases vs Visibility ints, McpEnableServer, etc.). Copying them
            // through reflection can lossily overwrite the canonical value in either direction.
            if (property.GetCustomAttribute<JsonIgnoreAttribute>() is not null)
                continue;
            var value = property.GetValue(other);
            if (value is Dictionary<string, string> map)
                value = new Dictionary<string, string>(map, StringComparer.OrdinalIgnoreCase);
            else if (value is List<string> list)
                value = list.ToList();
            else if (value is string[] array)
                value = array.ToArray();
            else if (value is List<SavedAssemblyList> savedLists)
                value = savedLists.Select(l => new SavedAssemblyList { Name = l.Name, Files = l.Files?.ToList() ?? new List<string>() }).ToList();
            else if (value is List<SavedTab> savedTabs)
                value = savedTabs.Select(CloneSavedTab).ToList();
            else if (value is List<SavedTabGroup> savedGroups)
                value = savedGroups.Select(g => new SavedTabGroup
                {
                    Orientation = g.Orientation ?? "Horizontal",
                    Sizes = (g.Sizes ?? new List<double>()).ToList(),
                    ActiveTabIndex = g.ActiveTabIndex,
                }).ToList();
            else if (value is List<SavedToolWindowState> toolWindows)
                value = toolWindows.Select(w => new SavedToolWindowState
                {
                    Id = w.Id ?? "",
                    Side = w.Side ?? "Bottom",
                    Visible = w.Visible,
                    Size = w.Size,
                    Order = w.Order,
                    GroupIndex = w.GroupIndex,
                    GroupOrder = w.GroupOrder,
                    Orientation = w.Orientation ?? "Horizontal",
                    GroupSize = w.GroupSize,
                    IsActive = w.IsActive,
                    GroupActive = w.GroupActive,
                }).ToList();
            else if (value is List<SavedDebugBreakpoint> savedBreakpoints)
            {
                value = savedBreakpoints.Select(b => new SavedDebugBreakpoint
                {
                    FilePath = b.FilePath ?? "",
                    Line = b.Line,
                    FunctionName = b.FunctionName,
                    Condition = b.Condition,
                    HitCondition = b.HitCondition,
                    LogMessage = b.LogMessage,
                    Labels = b.Labels,
                    Filter = b.Filter,
                    Enabled = b.Enabled,
                    ConditionKind = b.ConditionKind,
                    ContinueOnHit = b.ContinueOnHit,
                }).ToList();
            }
            else if (value is List<SavedDebuggerExceptionSetting> savedExceptions)
            {
                value = savedExceptions.Select(e => new SavedDebuggerExceptionSetting
                {
                    Name = e.Name ?? "",
                    Category = e.Category ?? "",
                    IsDefault = e.IsDefault,
                    BreakWhenThrown = e.BreakWhenThrown,
                    Description = e.Description,
                    Code = e.Code,
                    DapCondition = e.DapCondition,
                    Conditions = (e.Conditions ?? new List<DebuggerExceptionCondition>()).ToList(),
                }).ToList();
            }
            else if (value is List<SavedDebuggerModuleBreakpoint> savedModuleBreakpoints)
            {
                value = savedModuleBreakpoints.Select(m => new SavedDebuggerModuleBreakpoint
                {
                    NamePattern = m.NamePattern ?? "",
                    PathPattern = m.PathPattern,
                    Enabled = m.Enabled,
                    Order = m.Order,
                    Kind = m.Kind,
                    FunctionName = m.FunctionName,
                    IsDynamic = m.IsDynamic,
                    IsInMemory = m.IsInMemory,
                    IsLoaded = m.IsLoaded,
                    ModuleLoadOrder = m.ModuleLoadOrder,
                    AppDomainName = m.AppDomainName,
                    ProcessName = m.ProcessName,
                }).ToList();
            }
            else if (value is List<SavedDebugProgramOptions> savedProgramOptions)
            {
                value = savedProgramOptions.Select(o => new SavedDebugProgramOptions
                {
                    ProgramPath = o.ProgramPath ?? "",
                    Arguments = o.Arguments,
                    WorkingDirectory = o.WorkingDirectory,
                    EnvironmentVariables = o.EnvironmentVariables,
                    BreakAt = o.BreakAt,
                    RuntimeVersion = o.RuntimeVersion,
                    EngineId = o.EngineId,
                    UseHost = o.UseHost,
                    HostPath = o.HostPath,
                    HostArguments = o.HostArguments,
                    ConnectionTimeoutSeconds = o.ConnectionTimeoutSeconds,
                    ConnectionAddress = o.ConnectionAddress,
                    ConnectionPort = o.ConnectionPort,
                    ProcessIsSuspended = o.ProcessIsSuspended,
                    MonoExecutablePath = o.MonoExecutablePath,
                }).ToList();
            }
            else if (value is List<BackgroundImageProfileSettings> backgroundProfiles)
                value = backgroundProfiles.Select(p => p?.Clone() ?? new BackgroundImageProfileSettings()).ToList();
            else if (value is DisassemblyCodeStyleSettings disassemblyStyle)
                value = disassemblyStyle.Clone();
            else if (value is List<SavedBookmark> savedBookmarks)
                value = savedBookmarks.Select(b => new SavedBookmark
                {
                    Id = b.Id ?? "",
                    AssemblyPath = b.AssemblyPath ?? "",
                    ModuleName = b.ModuleName ?? "",
                    Token = b.Token,
                    DocumentKey = b.DocumentKey ?? "",
                    DocumentTitle = b.DocumentTitle ?? "",
                    DocumentKind = b.DocumentKind ?? "",
                    Line = b.Line,
                    Column = b.Column,
                    TokenLine = b.TokenLine,
                    LineOffset = b.LineOffset,
                    Name = b.Name ?? "",
                    Labels = (b.Labels ?? new List<string>()).ToList(),
                    Enabled = b.Enabled,
                    MemberKind = b.MemberKind ?? "",
                    MemberName = b.MemberName ?? "",
                    DeclaringType = b.DeclaringType ?? "",
                    Namespace = b.Namespace ?? "",
                    ReturnType = b.ReturnType ?? "",
                    ParameterTypes = (b.ParameterTypes ?? new List<string>()).ToList(),
                    ParameterNames = (b.ParameterNames ?? new List<string>()).ToList(),
                }).ToList();
            property.SetValue(this, value);
        }
        SetExplorerMemberOrderValues(other.GetExplorerMemberOrder());
        SetCSharpDecompilationOrderValues(other.GetCSharpDecompilationOrder());
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private static SavedTab CloneSavedTab(SavedTab t) => new()
    {
        AssemblyPath = t.AssemblyPath ?? "",
        NodeToken = t.NodeToken,
        NodeFullName = t.NodeFullName ?? "",
        NodeKind = t.NodeKind ?? "",
        DocumentKind = t.DocumentKind ?? "",
        Language = t.Language ?? "",
        CaretLine = t.CaretLine,
        CaretColumn = t.CaretColumn,
        ScrollOffset = t.ScrollOffset,
        IsActive = t.IsActive,
        GroupIndex = t.GroupIndex,
        ZoomLevel = t.ZoomLevel,
        CaretCharOffset = t.CaretCharOffset,
        TopLineCharOffset = t.TopLineCharOffset,
        SelectionAnchorLine = t.SelectionAnchorLine,
        SelectionAnchorColumn = t.SelectionAnchorColumn,
        EditText = t.EditText ?? "",
        HexCaretOffset = t.HexCaretOffset,
        BackHistory = (t.BackHistory ?? new List<SavedNavigationEntry>()).Select(CloneNav).ToList(),
        ForwardHistory = (t.ForwardHistory ?? new List<SavedNavigationEntry>()).Select(CloneNav).ToList(),
    };

    private static SavedNavigationEntry CloneNav(SavedNavigationEntry n) => new()
    {
        AssemblyPath = n.AssemblyPath ?? "",
        NodeToken = n.NodeToken,
        RevealToken = n.RevealToken,
        EntityToken = n.EntityToken,
        NodeFullName = n.NodeFullName ?? "",
        NodeKind = n.NodeKind ?? "",
        Language = n.Language ?? "",
        DocumentKind = n.DocumentKind ?? "",
        CaretLine = n.CaretLine,
        CaretColumn = n.CaretColumn,
        ScrollOffset = n.ScrollOffset,
    };

    /// <summary>Clamps numeric ranges and repairs invalid strings/format specifiers.</summary>
    public void Normalize()
    {
        if (string.IsNullOrWhiteSpace(Theme))
            Theme = "Dark";
        Language = NormalizeLanguage(Language);
        CSharpMaxArrayElements = Math.Clamp(CSharpMaxArrayElements, 1, 1_000_000);
        CSharpMaxStringLength = Math.Clamp(CSharpMaxStringLength, 1, 10_000_000);
        ILMaxStringLength = Math.Clamp(ILMaxStringLength, 1, 10_000_000);
        ExportToProjectVersion = ParseExportToProjectVersion(ExportToProjectVersion).ToString();
        UICulture ??= "";
        UICulture = UICulture.Trim();
        RecentFiles ??= new List<string>();
        RecentFiles.RemoveAll(string.IsNullOrWhiteSpace);
        SavedAssemblies ??= new List<string>();
        SavedAssemblies.RemoveAll(string.IsNullOrWhiteSpace);
        AutoLoadedDependencyPaths ??= new List<string>();
        AutoLoadedDependencyPaths.RemoveAll(string.IsNullOrWhiteSpace);
        IgnoredUpdateWarnings ??= new List<string>();
        IgnoredUpdateWarnings.RemoveAll(string.IsNullOrWhiteSpace);
        IgnoredUpdateVersion ??= "";
        SavedTabs ??= new List<SavedTab>();
        SavedTabs.RemoveAll(t => t is null || string.IsNullOrWhiteSpace(t.AssemblyPath));
        foreach (var tab in SavedTabs)
        {
            tab.AssemblyPath ??= "";
            tab.NodeFullName ??= "";
            tab.NodeKind ??= "";
            tab.DocumentKind ??= "";
            tab.Language ??= "";
            tab.EditText ??= "";
            tab.GroupIndex = Math.Max(0, tab.GroupIndex);
            tab.ZoomLevel = double.IsFinite(tab.ZoomLevel) ? Math.Clamp(tab.ZoomLevel, 20, 400) : 100;
            tab.CaretLine = Math.Max(1, tab.CaretLine);
            tab.CaretColumn = Math.Max(1, tab.CaretColumn);
            tab.HexCaretOffset = Math.Max(0, tab.HexCaretOffset);
            tab.BackHistory ??= new List<SavedNavigationEntry>();
            tab.ForwardHistory ??= new List<SavedNavigationEntry>();
            tab.BackHistory.RemoveAll(n => n is null);
            tab.ForwardHistory.RemoveAll(n => n is null);
        }
        if (SavedTabs.Count > 250)
            SavedTabs = SavedTabs.Take(250).ToList();
        DebuggerBreakpoints ??= new List<SavedDebugBreakpoint>();
        DebuggerBreakpoints.RemoveAll(b => b is null || (string.IsNullOrWhiteSpace(b.FilePath) && string.IsNullOrWhiteSpace(b.FunctionName)));
        foreach (var bp in DebuggerBreakpoints)
        {
            bp.FilePath ??= "";
            if (string.IsNullOrWhiteSpace(bp.FunctionName))
                bp.Line = Math.Max(1, bp.Line);
        }
        if (DebuggerBreakpoints.Count > 10000)
            DebuggerBreakpoints = DebuggerBreakpoints.Take(10000).ToList();
        DebuggerExceptionSettings ??= new List<SavedDebuggerExceptionSetting>();
        DebuggerExceptionSettings.RemoveAll(e => e is null || string.IsNullOrWhiteSpace(e.Name));
        DebuggerModuleBreakpoints ??= new List<SavedDebuggerModuleBreakpoint>();
        DebuggerModuleBreakpoints.RemoveAll(m => m is null || (string.IsNullOrWhiteSpace(m.NamePattern) && string.IsNullOrWhiteSpace(m.PathPattern) &&
            m.IsDynamic is null && m.IsInMemory is null && m.IsLoaded is null && m.ModuleLoadOrder is null &&
            string.IsNullOrWhiteSpace(m.AppDomainName) && string.IsNullOrWhiteSpace(m.ProcessName)));
        DebuggerWatch1 ??= new List<string>();
        DebuggerWatch2 ??= new List<string>();
        DebuggerWatch3 ??= new List<string>();
        DebuggerWatch4 ??= new List<string>();
        DebuggerProgramOptions ??= new List<SavedDebugProgramOptions>();
        DebuggerProgramOptions.RemoveAll(o => o is null || string.IsNullOrWhiteSpace(o.ProgramPath));
        SavedTabGroups ??= new List<SavedTabGroup>();
        SavedTabGroups.RemoveAll(g => g is null);
        foreach (var group in SavedTabGroups)
        {
            group.Orientation = string.Equals(group.Orientation, "Vertical", StringComparison.OrdinalIgnoreCase) ? "Vertical" : "Horizontal";
            group.Sizes ??= new List<double>();
            group.ActiveTabIndex = Math.Max(0, group.ActiveTabIndex);
        }
        SavedActiveTabGroupIndex = Math.Max(0, SavedActiveTabGroupIndex);
        ToolWindows ??= new List<SavedToolWindowState>();
        ToolWindows.RemoveAll(w => w is null);
        foreach (var state in ToolWindows)
        {
            state.Id ??= "";
            state.Side = state.Side is "Left" or "Right" or "Bottom" or "Top" ? state.Side : "Bottom";
            state.GroupIndex = Math.Max(0, state.GroupIndex);
            if (state.GroupOrder < 0)
                state.GroupOrder = -1;
            if (!double.IsFinite(state.Size) || state.Size <= 0)
                state.Size = 0;
            state.Orientation = string.Equals(state.Orientation, "Vertical", StringComparison.OrdinalIgnoreCase) ? "Vertical" : "Horizontal";
            if (!double.IsFinite(state.GroupSize) || state.GroupSize <= 0)
                state.GroupSize = 1;
        }
        ToolWindows.RemoveAll(w => string.IsNullOrWhiteSpace(w.Id));
        ToolWindowSideOrientations ??= new Dictionary<string, string>();
        foreach (var key in ToolWindowSideOrientations.Keys.ToList())
        {
            if (key is not ("Left" or "Right" or "Bottom" or "Top"))
                ToolWindowSideOrientations.Remove(key);
            else if (string.Equals(ToolWindowSideOrientations[key], "Vertical", StringComparison.OrdinalIgnoreCase))
                ToolWindowSideOrientations[key] = "Vertical";
            else
                ToolWindowSideOrientations[key] = "Horizontal";
        }
        BookmarksSearchText ??= "";
        DisassemblerSyntax = DisassemblerSyntax is "Masm" or "Nasm" or "Gas" ? DisassemblerSyntax : "Masm";
        (DisassemblerMasmSettings = DisassemblerMasmSettings?.Clone() ?? DisassemblyCodeStyleSettings.CreateMasmDefaults()).Normalize();
        (DisassemblerNasmSettings = DisassemblerNasmSettings?.Clone() ?? DisassemblyCodeStyleSettings.CreateNasmDefaults()).Normalize();
        (DisassemblerGasSettings = DisassemblerGasSettings?.Clone() ?? DisassemblyCodeStyleSettings.CreateGasDefaults()).Normalize();
        NormalizeBackgroundImageProfiles();
        BackgroundImagePath ??= "";
        if (string.IsNullOrWhiteSpace(BackgroundImageStretch))
            BackgroundImageStretch = "Uniform";
        BackgroundImageOpacity = double.IsFinite(BackgroundImageOpacity) ? Math.Clamp(BackgroundImageOpacity, 0, 1) : 0.25;
        if (string.IsNullOrWhiteSpace(BackgroundImageStretch) || BackgroundImageStretch is not ("Uniform" or "UniformToFill" or "Fill" or "None"))
            BackgroundImageStretch = "Uniform";
        HexBytesPerRow = HexFormatCatalog.IsSupportedBytesPerLine(HexBytesPerRow) ? HexBytesPerRow : 16;
        if (HexGroupSize <= 0)
            HexGroupSize = 8;
        HexGroupSize = Math.Clamp(HexGroupSize, 1, 1024);
        if (!Enum.TryParse<Controls.HexValueFormat>(HexValueFormat, true, out _))
            HexValueFormat = nameof(Controls.HexValueFormat.HexByte);
        if (!Enum.TryParse<Controls.HexOffsetFormat>(HexOffsetFormat, true, out _))
            HexOffsetFormat = nameof(Controls.HexOffsetFormat.Hex);
        HexBasePosition = Math.Max(0, HexBasePosition);
        HexOffsetBitSize = HexOffsetBitSize <= 0 ? 0 : Math.Min(64, HexOffsetBitSize);
        HexColumnLine0Index = Math.Clamp(HexColumnLine0Index, 0, 5);
        HexColumnLine1Index = Math.Clamp(HexColumnLine1Index, 0, 5);
        HexColumnGroupLine0Index = Math.Clamp(HexColumnGroupLine0Index, 0, 5);
        HexColumnGroupLine1Index = Math.Clamp(HexColumnGroupLine1Index, 0, 5);
        if (!HexEncodingCatalog.IsValidCodePage(HexEncodingCodePage))
            HexEncodingCodePage = 65001;
        HexSearchString ??= "";
        HexReplaceString ??= "";
        HexSearchDataKind = Controls.HexSearchCatalog.TryParseName(HexSearchDataKind, out var hexSearchDataKind)
            ? hexSearchDataKind.ToString()
            : nameof(Controls.HexDataKind.Bytes);
        DebuggerMemoryBytesPerRow = DebuggerMemoryBytesPerRow == 8 || DebuggerMemoryBytesPerRow == 32 ? DebuggerMemoryBytesPerRow : 16;
        if (string.IsNullOrWhiteSpace(DebuggerMemoryFontFamily))
            DebuggerMemoryFontFamily = "DejaVu Sans Mono, monospace";
        DebuggerMemoryFontFamily = DebuggerMemoryFontFamily.Trim();
        DebuggerMemoryFontSize = double.IsFinite(DebuggerMemoryFontSize) ? Math.Clamp(DebuggerMemoryFontSize, 1, 200) : 13;
        if (DebuggerMemoryGroupSize is not (0 or 4 or 8))
            DebuggerMemoryGroupSize = 0;
        if (string.IsNullOrWhiteSpace(DebuggerEvaluatorLanguage))
            DebuggerEvaluatorLanguage = "C#";
        if (string.IsNullOrWhiteSpace(DebuggerCallStackLanguage))
            DebuggerCallStackLanguage = "C#";
        DebuggerRuntimeLanguages ??= new Dictionary<string, string>();
        if (string.IsNullOrWhiteSpace(DebuggerRuntimeSelection))
            DebuggerRuntimeSelection = ".NET";
        if (string.IsNullOrWhiteSpace(HexFontFamily))
            HexFontFamily = "DejaVu Sans Mono, monospace";
        HexFontFamily = HexFontFamily.Trim();
        HexFontSize = double.IsFinite(HexFontSize) ? Math.Clamp(HexFontSize, 1, 200) : 12.5;
        if (string.IsNullOrWhiteSpace(UiFontFamily))
            UiFontFamily = "Inter, DejaVu Sans, Liberation Sans, sans-serif";
        UiFontFamily = UiFontFamily.Trim();
        UiFontSize = double.IsFinite(UiFontSize) ? Math.Clamp(UiFontSize, 6, 72) : 12.5;
        Bookmarks ??= new List<SavedBookmark>();
        Bookmarks.RemoveAll(b => b is null || string.IsNullOrWhiteSpace(b.AssemblyPath));
        foreach (var bookmark in Bookmarks)
        {
            bookmark.Id ??= "";
            bookmark.AssemblyPath ??= "";
            bookmark.ModuleName ??= "";
            bookmark.DocumentKey ??= "";
            bookmark.DocumentTitle ??= "";
            bookmark.DocumentKind ??= "";
            bookmark.Name ??= "";
            bookmark.Labels ??= new List<string>();
            bookmark.Labels.RemoveAll(string.IsNullOrWhiteSpace);
            bookmark.Line = Math.Max(1, bookmark.Line);
            bookmark.Column = Math.Max(1, bookmark.Column);
            bookmark.TokenLine = Math.Max(0, bookmark.TokenLine);
            bookmark.MemberKind ??= "";
            bookmark.MemberName ??= "";
            bookmark.DeclaringType ??= "";
            bookmark.Namespace ??= "";
            bookmark.ReturnType ??= "";
            bookmark.ParameterTypes ??= new List<string>();
            bookmark.ParameterNames ??= new List<string>();
        }
        if (Bookmarks.Count > 10000)
            Bookmarks = Bookmarks.Take(10000).ToList();
        SavedAssemblyLists ??= new List<SavedAssemblyList>();
        SavedAssemblyLists.RemoveAll(l => l is null);
        foreach (var list in SavedAssemblyLists)
        {
            list.Name ??= "";
            list.Files ??= new List<string>();
        }
        OpenListSelectedName ??= "";
        SettingsLastPageKey ??= "";
        SettingsLastPageKey = SettingsLastPageKey.Trim();
        WindowWidth = double.IsFinite(WindowWidth) && WindowWidth >= 400 ? WindowWidth : 1440;
        WindowHeight = double.IsFinite(WindowHeight) && WindowHeight >= 300 ? WindowHeight : 900;
        if (WindowLeft is { } left && !double.IsFinite(left))
            WindowLeft = null;
        if (WindowTop is { } top && !double.IsFinite(top))
            WindowTop = null;
        ExplorerWidth = double.IsFinite(ExplorerWidth) && ExplorerWidth >= 120 ? ExplorerWidth : 280;
        BottomDockHeight = double.IsFinite(BottomDockHeight) && BottomDockHeight >= 80 ? BottomDockHeight : 300;
        TopDockHeight = double.IsFinite(TopDockHeight) && TopDockHeight >= 80 ? TopDockHeight : 220;
        LeftDockWidth = double.IsFinite(LeftDockWidth) && LeftDockWidth >= 120 ? LeftDockWidth : 300;
        RightDockWidth = double.IsFinite(RightDockWidth) && RightDockWidth >= 120 ? RightDockWidth : 280;
        MaxRecentFiles = Math.Clamp(MaxRecentFiles, 1, 30);

        if (string.IsNullOrWhiteSpace(EditorFontFamily))
            EditorFontFamily = DefaultEditorFontFamily;
        EditorFontFamily = EditorFontFamily.Trim();
        FontSize = double.IsFinite(FontSize) ? Math.Clamp(FontSize, 1, 200) : 13.5;
        if (string.IsNullOrWhiteSpace(OutputFontFamily))
            OutputFontFamily = DefaultOutputFontFamily;
        OutputFontFamily = OutputFontFamily.Trim();
        OutputFontSize = double.IsFinite(OutputFontSize) ? Math.Clamp(OutputFontSize, 1, 200) : 12;
        if (string.IsNullOrWhiteSpace(ReplFontFamily))
            ReplFontFamily = DefaultReplFontFamily;
        ReplFontFamily = ReplFontFamily.Trim();
        ReplFontSize = double.IsFinite(ReplFontSize) ? Math.Clamp(ReplFontSize, 1, 200) : 12.5;
        ReplTabSize = Math.Clamp(ReplTabSize, 1, 60);
        if (string.IsNullOrWhiteSpace(ReplLanguage))
            ReplLanguage = "C#";
        ReplLanguage = ReplLanguage.Trim().ToLowerInvariant() switch
        {
            "vb" or "visualbasic" or "visual basic" => "VB",
            _ => "C#",
        };
        if (string.IsNullOrWhiteSpace(ReplVbFontFamily))
            ReplVbFontFamily = DefaultReplFontFamily;
        ReplVbFontFamily = ReplVbFontFamily.Trim();
        ReplVbFontSize = double.IsFinite(ReplVbFontSize) ? Math.Clamp(ReplVbFontSize, 1, 200) : 12.5;
        ReplVbTabSize = Math.Clamp(ReplVbTabSize, 1, 60);
        OutputFilterText ??= "";
        StringSearcherFilterText ??= "";
        DisabledExtensions ??= new List<string>();
        DisabledExtensions.RemoveAll(string.IsNullOrWhiteSpace);
        McpHost ??= "localhost";
        McpHost = McpHost.Trim();
        if (McpHost.Length == 0)
            McpHost = "localhost";
        McpPort = Math.Clamp(McpPort, 1024, 65535);
        McpLogMessages ??= new List<string>();
        if (McpLogMessages.Count > 200)
            McpLogMessages = McpLogMessages.Skip(McpLogMessages.Count - 200).ToList();
        ReplIndentationSize = Math.Clamp(ReplIndentationSize, 1, 16);
        ReplZoom = double.IsFinite(ReplZoom) ? Math.Clamp(ReplZoom, 20, 400) : 100;
        ReplVbIndentationSize = Math.Clamp(ReplVbIndentationSize, 1, 16);
        ReplVbZoom = double.IsFinite(ReplVbZoom) ? Math.Clamp(ReplVbZoom, 20, 400) : 100;
        ReplBlockStructureLineKind = Math.Clamp(ReplBlockStructureLineKind, 0, 4);
        ReplVbBlockStructureLineKind = Math.Clamp(ReplVbBlockStructureLineKind, 0, 4);

        AutoCompileDelayMilliseconds = Math.Clamp(AutoCompileDelayMilliseconds, 50, 10000);
        ExplorerFilterDraggedItems = Math.Clamp(ExplorerFilterDraggedItems, 0, 2);
        if (!IsMemberOrderPermutation(_explorerMemberOrder))
            _explorerMemberOrder = [4, 3, 2, 1, 0];
        if (!IsMemberOrderPermutation(_csharpDecompilationOrder))
            _csharpDecompilationOrder = [4, 3, 2, 1, 0];
        CSharpCompilerPreprocessorSymbols ??= "";
        if (string.IsNullOrWhiteSpace(CSharpCompilerLanguageVersion))
            CSharpCompilerLanguageVersion = "Latest";
        CSharpCompilerLanguageVersion = CSharpCompilerLanguageVersion.Trim();
        if (!IsKnownLanguageVersion(CSharpCompilerLanguageVersion))
            CSharpCompilerLanguageVersion = "Latest";
        if (string.IsNullOrWhiteSpace(CSharpCompilerNullableContext))
            CSharpCompilerNullableContext = "Enable";
        CSharpCompilerNullableContext = CSharpCompilerNullableContext.Trim();
        if (!IsKnownNullableContext(CSharpCompilerNullableContext))
            CSharpCompilerNullableContext = "Enable";

        CodeEditorTabSize = Math.Clamp(CodeEditorTabSize, 1, 60);
        CodeEditorIndentationSize = Math.Clamp(CodeEditorIndentationSize, 1, 16);
        CodeEditorBlockStructureLineKind = Math.Clamp(CodeEditorBlockStructureLineKind, 0, 4);
        CodeEditorHorizontalScrollBarVisibility = Math.Clamp(CodeEditorHorizontalScrollBarVisibility, 0, 3);
        CodeEditorVerticalScrollBarVisibility = Math.Clamp(CodeEditorVerticalScrollBarVisibility, 0, 3);
        CodeEditorFontFamily ??= "";
        CodeEditorFontFamily = CodeEditorFontFamily.Trim();
        if (!double.IsFinite(CodeEditorFontSize) || CodeEditorFontSize <= 0)
            CodeEditorFontSize = 0;
        else
            CodeEditorFontSize = Math.Clamp(CodeEditorFontSize, 1, 200);
        CodeEditorVbTabSize = Math.Clamp(CodeEditorVbTabSize, 1, 60);
        CodeEditorVbIndentationSize = Math.Clamp(CodeEditorVbIndentationSize, 1, 16);
        CodeEditorVbBlockStructureLineKind = Math.Clamp(CodeEditorVbBlockStructureLineKind, 0, 4);
        CodeEditorVbHorizontalScrollBarVisibility = Math.Clamp(CodeEditorVbHorizontalScrollBarVisibility, 0, 3);
        CodeEditorVbVerticalScrollBarVisibility = Math.Clamp(CodeEditorVbVerticalScrollBarVisibility, 0, 3);
        CodeEditorVbFontFamily ??= "";
        CodeEditorVbFontFamily = CodeEditorVbFontFamily.Trim();
        if (!double.IsFinite(CodeEditorVbFontSize) || CodeEditorVbFontSize <= 0)
            CodeEditorVbFontSize = 0;
        else
            CodeEditorVbFontSize = Math.Clamp(CodeEditorVbFontSize, 1, 200);
        OutputTabSize = Math.Clamp(OutputTabSize, 1, 60);
        OutputIndentationSize = Math.Clamp(OutputIndentationSize, 1, 16);
        OutputBlockStructureLineKind = Math.Clamp(OutputBlockStructureLineKind, 0, 4);
        OutputZoom = double.IsFinite(OutputZoom) ? Math.Clamp(OutputZoom, 20, 400) : 100;
        DisassemblerOpenNewTab = DisassemblerOpenNewTab;
        DisassemblerShowCode = DisassemblerShowCode;
        VisualBasicCompilerPreprocessorSymbols ??= "";
        VisualBasicCompilerPreprocessorSymbols = VisualBasicCompilerPreprocessorSymbols.Trim();

        TextViewerTabSize = Math.Clamp(TextViewerTabSize, 1, 60);
        TextViewerZoom = double.IsFinite(TextViewerZoom) ? Math.Clamp(TextViewerZoom, 20, 400) : 100;
        TextViewerBlockStructureLineKind = Math.Clamp(TextViewerBlockStructureLineKind, 0, 4);
        TextViewerHorizontalScrollBarVisibility = Math.Clamp(TextViewerHorizontalScrollBarVisibility, 0, 3);
        TextViewerVerticalScrollBarVisibility = Math.Clamp(TextViewerVerticalScrollBarVisibility, 0, 3);
        FindText ??= "";
        ReplaceText ??= "";
        SearchType = Math.Clamp(SearchType, 0, 25);
        SearchLocation = Math.Clamp(SearchLocation, 0, 3);

        if (string.IsNullOrWhiteSpace(OutputTimestampFormat))
            OutputTimestampFormat = "HH:mm:ss";
        OutputTimestampFormat = OutputTimestampFormat.Trim();
        try
        {
            _ = DateTime.Now.ToString(OutputTimestampFormat, System.Globalization.CultureInfo.InvariantCulture);
        }
        catch
        {
            OutputTimestampFormat = "HH:mm:ss";
        }

        ShowLineNumbers = CodeEditorShowLineNumbers;
    }

    private void NormalizeBackgroundImageProfiles()
    {
        BackgroundImageProfiles ??= new List<BackgroundImageProfileSettings>();
        BackgroundImageProfiles.RemoveAll(p => p is null);
        bool hadProfiles = BackgroundImageProfiles.Count > 0;
        bool anyConfigured = BackgroundImageProfiles.Any(p => p.Images is { Count: > 0 });
        // Ensure all baseline targets exist with the expected ids.
        foreach (var id in BackgroundImageProfileSettings.AllIds)
        {
            if (!BackgroundImageProfiles.Any(p => string.Equals(p.Id, id, StringComparison.Ordinal)))
                BackgroundImageProfiles.Add(new BackgroundImageProfileSettings { Id = id });
        }
        foreach (var profile in BackgroundImageProfiles)
            BackgroundImageProfileSettings.NormalizeProfile(profile);
        // De-duplicate ids.
        var seen = new HashSet<string>(StringComparer.Ordinal);
        BackgroundImageProfiles = BackgroundImageProfiles
            .Where(p => seen.Add(p.Id))
            .ToList();
        // Migrate the pre-profile single image settings to the Document Viewer profile.
        bool legacyConfigured = !string.IsNullOrWhiteSpace(BackgroundImagePath) ||
            BackgroundImageEnabled ||
            Math.Abs(BackgroundImageOpacity - 0.25) > 0.0001 ||
            !string.Equals(BackgroundImageStretch, "Uniform", StringComparison.Ordinal);
        if (!hadProfiles || (!anyConfigured && legacyConfigured))
        {
            var viewer = BackgroundImageProfiles.First(p => p.Id == BackgroundImageProfileSettings.DocumentViewerId);
            if (!string.IsNullOrWhiteSpace(BackgroundImagePath) && !viewer.Images.Contains(BackgroundImagePath, StringComparer.OrdinalIgnoreCase))
                viewer.Images.Add(BackgroundImagePath);
            viewer.IsEnabled = BackgroundImageEnabled && BackgroundImageApplyToTextViewer;
            viewer.Opacity = BackgroundImageOpacity;
            viewer.Stretch = BackgroundImageStretch switch
            {
                "Uniform" => "Uniform",
                "UniformToFill" => "UniformToFill",
                "Fill" => "Fill",
                _ => "None",
            };
            BackgroundImageProfileSettings.NormalizeProfile(viewer);
        }
        // Keep the compatibility flat properties in sync with the Document Viewer profile.
        var docViewer = BackgroundImageProfiles.First(p => p.Id == BackgroundImageProfileSettings.DocumentViewerId);
        BackgroundImageEnabled = docViewer.IsEnabled;
        BackgroundImagePath = docViewer.Images.FirstOrDefault() ?? "";
        BackgroundImageOpacity = docViewer.Opacity;
        BackgroundImageStretch = docViewer.Stretch is "Uniform" or "UniformToFill" or "Fill" ? docViewer.Stretch : "None";
        if (string.IsNullOrWhiteSpace(BackgroundImageStretch))
            BackgroundImageStretch = "Uniform";
        BackgroundImageOpacity = double.IsFinite(BackgroundImageOpacity) ? Math.Clamp(BackgroundImageOpacity, 0, 1) : 0.25;
        if (string.IsNullOrWhiteSpace(BackgroundImageStretch) || BackgroundImageStretch is not ("Uniform" or "UniformToFill" or "Fill" or "None"))
            BackgroundImageStretch = "Uniform";
    }

    /// <summary>Parses the persisted Export to Project project version, falling back to VS2010.</summary>
    public static ProjectVersion ParseExportToProjectVersion(string? value)
    {
        if (!string.IsNullOrWhiteSpace(value) &&
            Enum.TryParse<ProjectVersion>(value.Trim(), ignoreCase: true, out var parsed) &&
            Enum.IsDefined(parsed))
            return parsed;
        return ProjectVersion.VS2010;
    }

    /// <summary>Canonicalizes the default decompiler language setting to CSharp, IL or VisualBasic.</summary>
    public static string NormalizeLanguage(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return "CSharp";
        if (DecompilerLanguageUi.TryParseLanguage(value, out var parsed))
            return parsed switch
            {
                DecompilerLanguage.IL => "IL",
                DecompilerLanguage.VisualBasic => "VisualBasic",
                DecompilerLanguage.Mixed => "Mixed",
                _ => "CSharp",
            };
        return value.Trim().ToLowerInvariant() switch
        {
            "il" => "IL",
            "vb" or "vb.net" or "visualbasic" or "visual basic" => "VisualBasic",
            "mixed" or "il with c#" or "ilwithcsharp" or "il+c#" => "Mixed",
            _ => "CSharp",
        };
    }

    /// <summary>Maps a persisted default-language value to the language index used by the UI.</summary>
    public static int LanguageIndexFromSetting(string? value) =>
        NormalizeLanguage(value) switch
        {
            "IL" => 1,
            "VisualBasic" => 2,
            "Mixed" => 3,
            _ => 0,
        };

    private static bool IsKnownLanguageVersion(string value) => value.ToLowerInvariant() switch
    {
        "latest" or "latestmajor" or "preview" or "default" or
        "csharp1" or "csharp2" or "csharp3" or "csharp4" or "csharp5" or "csharp6" or
        "csharp7" or "csharp7_1" or "csharp7_2" or "csharp7_3" or "csharp8" or "csharp9" or
        "csharp10" or "csharp11" or "csharp12" or "csharp13" or "csharp14" or "csharp15" => true,
        _ => false,
    };

    private static bool IsKnownNullableContext(string value) => value.ToLowerInvariant() switch
    {
        "disable" or "warnings" or "annotations" or "enable" => true,
        _ => false,
    };
}

/// <summary>
/// Applies the baseline C# layout options added alongside the decompiler option parity pass.
/// Kept in one place so the Settings dialog can update live preferences even when a host only
/// calls its existing ApplySettings mapping.
/// </summary>
public static class DecompilerLayoutSettingsSync
{
    public static void Apply(AppSettings settings, DecompilerPreferences preferences)
    {
        if (settings is null || preferences is null)
            return;
        preferences.SortMembers = settings.CSharpSortMembers;
        preferences.SortSystemUsingStatementsFirst = settings.CSharpSortSystemUsingStatementsFirst;
        preferences.AllowFieldInitializers = settings.CSharpAllowFieldInitializers;
        preferences.RemoveEmptyDefaultConstructors = settings.CSharpRemoveEmptyDefaultConstructors;
        preferences.TypeAddInternalModifier = settings.CSharpTypeAddInternalModifier;
        preferences.MemberAddPrivateModifier = settings.CSharpMemberAddPrivateModifier;
        preferences.FullyQualifyAmbiguousTypeNames = settings.CSharpFullyQualifyAmbiguousTypeNames;
        preferences.FullyQualifyAllTypes = settings.CSharpFullyQualifyAllTypes;
        preferences.EmitCalliAsInvocationExpression = settings.CSharpEmitCalliAsInvocationExpression;
        preferences.ForceShowAllMembers = settings.CSharpForceShowAllMembers;
        preferences.UseSourceCodeOrder = settings.CSharpUseSourceCodeOrder;
        preferences.OneCustomAttributePerLine = settings.CSharpOneCustomAttributePerLine;
        preferences.HexadecimalNumbers = settings.CSharpHexadecimalNumbers;
        preferences.InsertParenthesesForReadability = settings.CSharpInsertParenthesesForReadability;
        preferences.ObjectOrCollectionInitializers = settings.CSharpObjectOrCollectionInitializers;
        preferences.IntroduceIncrementAndDecrement = settings.CSharpIntroduceIncrementAndDecrement;
        preferences.MakeAssignmentExpressions = settings.CSharpMakeAssignmentExpressions;
        preferences.AlwaysGenerateExceptionVariableForCatchBlocksUnlessTypeIsObject = settings.CSharpAlwaysGenerateExceptionVariableForCatchBlocksUnlessTypeIsObject;
        preferences.RemoveNewDelegateClass = settings.CSharpRemoveNewDelegateClass;
        preferences.MaxArrayElements = settings.CSharpMaxArrayElements;
        preferences.MaxStringLength = settings.CSharpMaxStringLength;
        preferences.ILMaxStringLength = settings.ILMaxStringLength;
        preferences.SetDecompilationOrder(settings.GetCSharpDecompilationOrder());
    }
}

public sealed class SettingsService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly string _settingsPath;
    private AppSettings _settings = new();

    public SettingsService(string profileDirectory, string? settingsFilePath = null)
    {
        ProfileDirectory = profileDirectory;
        if (!string.IsNullOrWhiteSpace(settingsFilePath))
        {
            SettingsFilePath = Path.GetFullPath(settingsFilePath);
            _settingsPath = SettingsFilePath;
        }
        else
        {
            _settingsPath = Path.Combine(profileDirectory, "settings.json");
            SettingsFilePath = _settingsPath;
        }
    }

    public string ProfileDirectory { get; }
    public string SettingsFilePath { get; }
    public string SettingsPath => _settingsPath;
    public AppSettings Current => _settings;
    public string? LastLoadError { get; private set; }

    /// <summary>Result of the last automatic/explicit legacy settings import, if any.</summary>
    public LegacySettingsImportResult? LastLegacyImport { get; private set; }

    public AppSettings Load()
    {
        LastLegacyImport = null;
        var autoImportedLegacy = false;
        try
        {
            LastLoadError = null;
            var jsonPath = _settingsPath;
            if (jsonPath.EndsWith(".xml", StringComparison.OrdinalIgnoreCase) && File.Exists(jsonPath))
            {
                _settings = new AppSettings();
                var legacySettings = new LegacySettingsService(ProfileDirectory);
                LastLegacyImport = LegacySettingsImporter.ImportFile(jsonPath, _settings, legacySettings);
                if (LastLegacyImport.ExtensionSectionsImported > 0)
                    legacySettings.Save();
            }
            else if (File.Exists(jsonPath))
            {
                var json = File.ReadAllText(jsonPath);
                _settings = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions) ?? new AppSettings();
                // Migrate the pre-category single ShowLineNumbers setting to both editor surfaces.
                if (!json.Contains("\"CodeEditorShowLineNumbers\"", StringComparison.Ordinal))
                    _settings.CodeEditorShowLineNumbers = _settings.ShowLineNumbers;
                if (!json.Contains("\"TextViewerShowLineNumbers\"", StringComparison.Ordinal))
                    _settings.TextViewerShowLineNumbers = _settings.ShowLineNumbers;
                // Old profiles saved "HH:mm:ss" as the implicit default; keep explicit user values.
                if (!json.Contains("\"OutputTimestampFormat\"", StringComparison.Ordinal))
                    _settings.OutputTimestampFormat = AppSettings.DefaultOutputTimestampFormat;
                // Profiles created before ILShowLineNumbersAndFilenames existed migrate the old
                // sequence-points toggle only when it was explicitly persisted.
                if (!json.Contains("\"ILShowLineNumbersAndFilenames\"", StringComparison.Ordinal) &&
                    json.Contains("\"ILShowSequencePoints\"", StringComparison.Ordinal))
                    _settings.ILShowLineNumbersAndFilenames = _settings.ILShowSequencePoints;
            }
            else
            {
                _settings = new AppSettings();
                // First-run automatic migration from the baseline dnSpy XML settings file.
                var legacyXml = FindLegacyXmlForProfile(ProfileDirectory);
                if (legacyXml is not null)
                {
                    var legacySettings = new LegacySettingsService(ProfileDirectory);
                    LastLegacyImport = LegacySettingsImporter.ImportFile(legacyXml, _settings, legacySettings);
                    autoImportedLegacy = LastLegacyImport.Imported;
                    if (LastLegacyImport.ExtensionSectionsImported > 0)
                        legacySettings.Save();
                }
            }
        }
        catch (Exception ex)
        {
            LastLoadError = ex.Message;
            _settings = new AppSettings();
        }
        _settings.Normalize();
        if (autoImportedLegacy && !_settingsPath.EndsWith(".xml", StringComparison.OrdinalIgnoreCase))
        {
            // Persist the imported profile so the old XML is only imported once.
            Save();
        }
        return _settings;
    }

    /// <summary>Explicitly imports a legacy dnSpy.xml settings file and saves the resulting profile JSON.</summary>
    public LegacySettingsImportResult ImportLegacySettings(string xmlPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(xmlPath);
        var imported = new AppSettings();
        var legacySettings = new LegacySettingsService(ProfileDirectory);
        var result = LegacySettingsImporter.ImportFile(xmlPath, imported, legacySettings);
        if (result.ExtensionSectionsImported > 0)
            legacySettings.Save();
        if (!result.Imported)
        {
            LastLegacyImport = result;
            return result;
        }
        imported.Normalize();
        _settings.CopyFrom(imported);
        LastLegacyImport = result;
        Save();
        return result;
    }

    private static string? FindLegacyXmlForProfile(string profileDirectory)
    {
        var env = Environment.GetEnvironmentVariable("DNSPY_LEGACY_SETTINGS_FILE");
        if (!string.IsNullOrWhiteSpace(env) && File.Exists(env))
            return Path.GetFullPath(env);
        // Always check the active profile directory for a placed dnSpy.xml.
        if (!string.IsNullOrWhiteSpace(profileDirectory))
        {
            var inProfile = Path.Combine(profileDirectory, "dnSpy.xml");
            if (File.Exists(inProfile))
                return Path.GetFullPath(inProfile);
        }
        // Only scan user/system locations for the default profile so automation/test profiles
        // never inherit the developer's personal dnSpy.xml.
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var defaultProfile = Path.Combine(appData, "dnSpyNext");
        bool isDefault;
        try { isDefault = string.Equals(Path.GetFullPath(profileDirectory), Path.GetFullPath(defaultProfile), StringComparison.OrdinalIgnoreCase); }
        catch { isDefault = false; }
        if (!isDefault)
            return null;
        return LegacySettingsImporter.FindLegacySettingsFile(profileDirectory);
    }

    /// <summary>
    /// Imports a baseline dnSpy.xml settings file, mapping old sections/attributes (including the
    /// real dnSpy XML schema with <c>&lt;section _="GUID" ...&gt;</c>) to <see cref="AppSettings"/>.
    /// </summary>
    public static void ImportLegacyXmlFile(string xmlPath, AppSettings settings)
    {
        LegacySettingsImporter.ImportFile(xmlPath, settings);
    }

    public void Save()
    {
        try
        {
            _settings.Normalize();
            var dir = Path.GetDirectoryName(_settingsPath);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);
            Directory.CreateDirectory(ProfileDirectory);
            File.WriteAllText(_settingsPath, JsonSerializer.Serialize(_settings, JsonOptions));
        }
        catch
        {
            // Settings persistence is best effort and must never crash the app.
        }
    }
}
