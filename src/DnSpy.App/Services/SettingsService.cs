using System.ComponentModel;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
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
    /// <summary>Persisted user bookmarks for this profile.</summary>
    public List<SavedBookmark> Bookmarks { get; set; } = new();
    /// <summary>Syntax highlight bookmark names/labels in the Bookmarks tool window and markers.</summary>
    public bool BookmarksSyntaxHighlight { get; set; } = true;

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
                }).ToList();
            }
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
                }).ToList();
            property.SetValue(this, value);
        }
        SetExplorerMemberOrderValues(other.GetExplorerMemberOrder());
        SetCSharpDecompilationOrderValues(other.GetCSharpDecompilationOrder());
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Clamps numeric ranges and repairs invalid strings/format specifiers.</summary>
    public void Normalize()
    {
        if (string.IsNullOrWhiteSpace(Theme))
            Theme = "Dark";
        Language = NormalizeLanguage(Language);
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
        DebuggerModuleBreakpoints.RemoveAll(m => m is null || (string.IsNullOrWhiteSpace(m.NamePattern) && string.IsNullOrWhiteSpace(m.PathPattern)));
        DebuggerWatch1 ??= new List<string>();
        DebuggerWatch2 ??= new List<string>();
        DebuggerWatch3 ??= new List<string>();
        DebuggerWatch4 ??= new List<string>();
        DebuggerProgramOptions ??= new List<SavedDebugProgramOptions>();
        DebuggerProgramOptions.RemoveAll(o => o is null || string.IsNullOrWhiteSpace(o.ProgramPath));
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

    /// <summary>Canonicalizes the default decompiler language setting to CSharp, IL or VisualBasic.</summary>
    public static string NormalizeLanguage(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return "CSharp";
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
