using System.ComponentModel;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;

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
    public string Language { get; set; } = "CSharp";
    public List<string> RecentFiles { get; set; } = new();
    public List<SavedAssemblyList> SavedAssemblyLists { get; set; } = new();
    /// <summary>Baseline RestoreAssemblies (kept under the historical property name).</summary>
    public bool RestoreLastAssemblyOnStartup { get; set; } = true;
    public bool RestoreTabsOnStartup { get; set; } = true;
    /// <summary>Baseline DecompileFullType: resolve member references to their enclosing class.</summary>
    public bool DecompileFullType { get; set; } = true;
    public int MaxRecentFiles { get; set; } = 12;
    /// <summary>Last selected page key in the Options dialog (remembers the page between opens).</summary>
    public string SettingsLastPageKey { get; set; } = "";
    public List<string> SavedAssemblies { get; set; } = new();
    public List<SavedTab> SavedTabs { get; set; } = new();

    // Window state
    public double WindowWidth { get; set; } = 1440;
    public double WindowHeight { get; set; } = 900;
    public double ExplorerWidth { get; set; } = 280;

    // ---- Environment > Fonts / legacy editor preferences ----
    public bool ShowLineNumbers { get; set; } = true;
    public double FontSize { get; set; } = 13.5;
    public string EditorFontFamily { get; set; } = DefaultEditorFontFamily;
    public string OutputFontFamily { get; set; } = DefaultOutputFontFamily;
    public double OutputFontSize { get; set; } = 12.0;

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
    public bool ShowTokenAndRvaComments { get; set; } = true;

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

    // ---- Text Viewer ----
    public bool TextViewerShowLineNumbers { get; set; } = true;
    public bool TextViewerHighlightCurrentLine { get; set; } = true;
    public bool TextViewerBraceMatching { get; set; } = true;
    public bool TextViewerWordWrap { get; set; } = true;
    public int TextViewerTabSize { get; set; } = 4;
    public double TextViewerZoom { get; set; } = 100.0;
    public bool TextViewerMouseWheelZoom { get; set; } = true;

    // ---- Output Window ----
    public bool OutputShowTimestamps { get; set; } = true;
    public string OutputTimestampFormat { get; set; } = DefaultOutputTimestampFormat;
    public bool OutputWordWrap { get; set; } = true;
    public bool OutputShowLineNumbers { get; set; } = true;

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
            if (property.Name.StartsWith("ExplorerMemberOrder", StringComparison.Ordinal))
                continue;
            var value = property.GetValue(other);
            if (value is List<string> list)
                value = list.ToList();
            else if (value is string[] array)
                value = array.ToArray();
            else if (value is List<SavedAssemblyList> savedLists)
                value = savedLists.Select(l => new SavedAssemblyList { Name = l.Name, Files = l.Files?.ToList() ?? new List<string>() }).ToList();
            else if (value is List<SavedTab> savedTabs)
                value = savedTabs.Select(t => new SavedTab
                {
                    AssemblyPath = t.AssemblyPath ?? "",
                    NodeToken = t.NodeToken,
                    NodeFullName = t.NodeFullName ?? "",
                    NodeKind = t.NodeKind ?? "",
                    DocumentKind = t.DocumentKind ?? "",
                    Language = t.Language ?? "",
                }).ToList();
            property.SetValue(this, value);
        }
        SetExplorerMemberOrderValues(other.GetExplorerMemberOrder());
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Clamps numeric ranges and repairs invalid strings/format specifiers.</summary>
    public void Normalize()
    {
        if (string.IsNullOrWhiteSpace(Theme))
            Theme = "Dark";
        if (!string.Equals(Language, "IL", StringComparison.OrdinalIgnoreCase))
            Language = "CSharp";
        RecentFiles ??= new List<string>();
        RecentFiles.RemoveAll(string.IsNullOrWhiteSpace);
        SavedAssemblies ??= new List<string>();
        SavedAssemblies.RemoveAll(string.IsNullOrWhiteSpace);
        SavedTabs ??= new List<SavedTab>();
        SavedTabs.RemoveAll(t => t is null || string.IsNullOrWhiteSpace(t.AssemblyPath));
        foreach (var tab in SavedTabs)
        {
            tab.AssemblyPath ??= "";
            tab.NodeFullName ??= "";
            tab.NodeKind ??= "";
            tab.DocumentKind ??= "";
            tab.Language ??= "";
        }
        if (SavedTabs.Count > 250)
            SavedTabs = SavedTabs.Take(250).ToList();
        SavedAssemblyLists ??= new List<SavedAssemblyList>();
        SavedAssemblyLists.RemoveAll(l => l is null);
        foreach (var list in SavedAssemblyLists)
        {
            list.Name ??= "";
            list.Files ??= new List<string>();
        }
        SettingsLastPageKey ??= "";
        SettingsLastPageKey = SettingsLastPageKey.Trim();
        WindowWidth = double.IsFinite(WindowWidth) && WindowWidth >= 400 ? WindowWidth : 1440;
        WindowHeight = double.IsFinite(WindowHeight) && WindowHeight >= 300 ? WindowHeight : 900;
        ExplorerWidth = double.IsFinite(ExplorerWidth) && ExplorerWidth >= 120 ? ExplorerWidth : 280;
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

        AutoCompileDelayMilliseconds = Math.Clamp(AutoCompileDelayMilliseconds, 50, 10000);
        ExplorerFilterDraggedItems = Math.Clamp(ExplorerFilterDraggedItems, 0, 2);
        if (!IsMemberOrderPermutation(_explorerMemberOrder))
            _explorerMemberOrder = [4, 3, 2, 1, 0];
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
        CodeEditorFontFamily ??= "";
        CodeEditorFontFamily = CodeEditorFontFamily.Trim();
        if (!double.IsFinite(CodeEditorFontSize) || CodeEditorFontSize <= 0)
            CodeEditorFontSize = 0;
        else
            CodeEditorFontSize = Math.Clamp(CodeEditorFontSize, 1, 200);

        TextViewerTabSize = Math.Clamp(TextViewerTabSize, 1, 60);
        TextViewerZoom = double.IsFinite(TextViewerZoom) ? Math.Clamp(TextViewerZoom, 20, 400) : 100;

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

public sealed class SettingsService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly string _settingsPath;
    private AppSettings _settings = new();

    public SettingsService(string profileDirectory)
    {
        ProfileDirectory = profileDirectory;
        _settingsPath = Path.Combine(profileDirectory, "settings.json");
    }

    public string ProfileDirectory { get; }
    public AppSettings Current => _settings;

    public AppSettings Load()
    {
        try
        {
            if (File.Exists(_settingsPath))
            {
                var json = File.ReadAllText(_settingsPath);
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
            }
        }
        catch
        {
            _settings = new AppSettings();
        }
        _settings.Normalize();
        return _settings;
    }

    public void Save()
    {
        try
        {
            _settings.Normalize();
            Directory.CreateDirectory(ProfileDirectory);
            File.WriteAllText(_settingsPath, JsonSerializer.Serialize(_settings, JsonOptions));
        }
        catch
        {
            // Settings persistence is best effort and must never crash the app.
        }
    }
}
