using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using Avalonia.Media;
using Avalonia.Threading;
using DnSpy.App.Controls;
using DnSpy.App.Services;
using DnSpy.Core;
using DnSpy.Core.Text;
using DnSpy.Extensions;
using dnlib.DotNet;

namespace DnSpy.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    private bool _applyingSettings;
    private string _editorFontFamily = AppSettings.DefaultEditorFontFamily;
    private double _editorFontSize = 13.5;
    private bool _showLineNumbers = true;
    private bool _showXmlDocumentation = true;
    private bool _useDebugSymbols = true;
    private bool _codeEditorShowLineNumbers = true;
    private bool _codeEditorWordWrap = true;
    private bool _codeEditorHighlightCurrentLine = true;
    private int _codeEditorTabSize = 4;
    private int _codeEditorIndentationSize = 4;
    private bool _codeEditorConvertTabsToSpaces;
    private bool _codeEditorAllowScrollBelowDocument = true;
    private bool _codeEditorShowSpaces;
    private bool _codeEditorShowTabs;
    private bool _codeEditorShowEndOfLine;
    private bool _codeEditorEnableHyperlinks = true;
    private string _codeEditorFontFamily = "";
    private double _codeEditorFontSize;
    private bool _codeEditorMouseWheelZoom = true;
    private bool _codeEditorShowZoomControl = true;
    private bool _codeEditorLineSeparators = true;
    private bool _codeEditorUseVirtualSpace;
    private int _codeEditorHorizontalScrollBarVisibility;
    private int _codeEditorVerticalScrollBarVisibility;
    private int _codeEditorBlockStructureLineKind = 3;
    private bool _codeEditorSelectionMargin = true;
    private bool _codeEditorHighlightReferences = true;
    private bool _codeEditorDisplayUrlsAsHyperlinks = true;
    private bool _codeEditorWordWrapVisualGlyphs = true;
    private bool _codeEditorHighlightRelatedKeywords = true;
    private bool _codeEditorBraceMatching = true;
    private bool _codeEditorShowBlockStructure = true;
    private bool _codeEditorCompressEmptyOrWhitespaceLines;
    private bool _codeEditorCompressNonLetterLines;
    private bool _codeEditorMinimumLineSpacing;
    private bool _codeEditorGlyphMargin = true;
    private bool _codeEditorCutOrCopyBlankLineIfNoSelection = true;
    private bool _codeEditorForceClearTypeIfNeeded;
    private bool _textViewerShowLineNumbers = true;
    private bool _textViewerHighlightCurrentLine = true;
    private bool _textViewerBraceMatching = true;
    private bool _textViewerWordWrap = true;
    private int _textViewerTabSize = 4;
    private double _textViewerZoom = 100;
    private bool _textViewerMouseWheelZoom = true;
    private bool _textViewerLineSeparators = true;
    private int _textViewerBlockStructureLineKind = 3;
    private bool _textViewerSelectionMargin = true;
    private bool _textViewerGlyphMargin = true;
    private bool _textViewerShowZoomControl = true;
    private bool _textViewerMinimumLineSpacing;
    private int _textViewerHorizontalScrollBarVisibility;
    private int _textViewerVerticalScrollBarVisibility;
    private bool _textViewerWordWrapVisualGlyphs = true;
    private bool _textViewerDisplayUrlsAsHyperlinks = true;
    private string _outputFontFamily = AppSettings.DefaultOutputFontFamily;
    private double _outputFontSize = 12;
    private string _replFontFamily = AppSettings.DefaultReplFontFamily;
    private double _replFontSize = 12.5;
    private bool _replWordWrap = true;
    private bool _replLineNumbers = true;
    private bool _replHighlightCurrentLine = true;
    private int _replTabSize = 4;
    private int _replIndentationSize = 4;
    private bool _replConvertTabsToSpaces;
    private bool _replMouseWheelZoom = true;
    private double _replZoom = 100;
    private bool _replUseVirtualSpace;
    private bool _replWordWrapVisualGlyphs = true;
    private bool _replCutOrCopyBlankLineIfNoSelection = true;
    private bool _replDisplayUrlsAsHyperlinks = true;
    private bool _replForceClearTypeIfNeeded;
    private bool _replHorizontalScrollBar = true;
    private bool _replVerticalScrollBar = true;
    private bool _replHighlightReferences = true;
    private bool _replHighlightRelatedKeywords = true;
    private bool _replBraceMatching = true;
    private bool _replLineSeparators = true;
    private bool _replShowBlockStructure = true;
    private int _replBlockStructureLineKind = 3;
    private bool _replCompressEmptyOrWhitespaceLines;
    private bool _replCompressNonLetterLines;
    private bool _replMinimumLineSpacing;
    private bool _replSelectionMargin = true;
    private bool _replGlyphMargin = true;
    private bool _replShowZoomControl = true;
    private string _hexFontFamily = "DejaVu Sans Mono, monospace";
    private double _hexFontSize = 12.5;
    private int _debuggerMemoryBytesPerRow = 16;
    private bool _debuggerMemoryShowAscii = true;
    private bool _debuggerMemoryLowerCaseHex;
    private bool _explorerShowMetadataTokens = true;
    private bool _explorerShowAssemblyVersion = true;
    private bool _explorerShowAssemblyPublicKeyToken;
    private bool _explorerSingleClickExpand = true;
    private bool _explorerSyntaxHighlight = true;
    private bool _explorerShowCompilerGeneratedMembers;
    private int _explorerFilterDraggedItems = 1;
    private int[] _explorerMemberOrder = [4, 3, 2, 1, 0];
    private bool _debuggerStopAtEntryDefault;
    private bool _debuggerLogSessionOutput = true;
    private bool _bamlAutoDecompileResources = true;

    private string _scriptCode = "1 + 2";
    private string _scriptOutput = "";
    private bool _isScriptRunning;
    private string _scriptStatus = "C# Interactive — type code and press Run (or Ctrl+Enter).";

    private bool _debuggerInitialized;
    private bool _isDebugBusy;
    private string _debugStatus = "Debugger extension not loaded.";
    private ProcessSummary? _selectedDebugProcess;
    private DebugSessionInfo? _selectedDebugSession;

    private readonly CodeSymbolNavigator _symbolNavigator = new();

    public AssemblyEditor Editor => _assemblyEditor;
    public IBamlDecompilerExtension? BamlDecompiler => _extensionHost.Get<IBamlDecompilerExtension>();
    public ExtensionHost Extensions => _extensionHost;
    public bool HasExtensions => _extensionHost.Extensions.Count > 0;
    public AppSettings Settings => _settingsService.Current;

    public event EventHandler? SettingsRequested;
    public event EventHandler? SaveAssemblyAsRequested;
    public event EventHandler? ExportToProjectDialogRequested;
    public event EventHandler? SaveModuleDialogRequested;
    public event EventHandler? DebuggerWindowRequested;

    // ---------------------------------------------------------------------
    // Editor preferences (applied live from Settings)
    // ---------------------------------------------------------------------

    public string EditorFontFamily
    {
        get => _editorFontFamily;
        private set
        {
            if (SetProperty(ref _editorFontFamily, value ?? AppSettings.DefaultEditorFontFamily))
                OnPropertyChanged(nameof(CodeEditorEffectiveFontFamily));
        }
    }

    public double EditorFontSize
    {
        get => _editorFontSize;
        private set
        {
            if (SetProperty(ref _editorFontSize, value))
                OnPropertyChanged(nameof(CodeEditorEffectiveFontSize));
        }
    }

    public bool ShowLineNumbers
    {
        get => _showLineNumbers;
        set => CodeEditorShowLineNumbers = value;
    }

    public bool ShowXmlDocumentation
    {
        get => _showXmlDocumentation;
        private set => SetProperty(ref _showXmlDocumentation, value);
    }

    public bool UseDebugSymbols
    {
        get => _useDebugSymbols;
        private set => SetProperty(ref _useDebugSymbols, value);
    }

    public bool CodeEditorShowLineNumbers
    {
        get => _codeEditorShowLineNumbers;
        private set
        {
            if (SetProperty(ref _codeEditorShowLineNumbers, value))
            {
                _showLineNumbers = value;
                OnPropertyChanged(nameof(ShowLineNumbers));
            }
        }
    }

    public bool CodeEditorWordWrap
    {
        get => _codeEditorWordWrap;
        private set => SetProperty(ref _codeEditorWordWrap, value);
    }

    public bool CodeEditorHighlightCurrentLine
    {
        get => _codeEditorHighlightCurrentLine;
        private set => SetProperty(ref _codeEditorHighlightCurrentLine, value);
    }

    public int CodeEditorTabSize
    {
        get => _codeEditorTabSize;
        private set => SetProperty(ref _codeEditorTabSize, Math.Clamp(value, 1, 60));
    }

    public int CodeEditorIndentationSize
    {
        get => _codeEditorIndentationSize;
        private set => SetProperty(ref _codeEditorIndentationSize, Math.Clamp(value, 1, 16));
    }

    public bool CodeEditorConvertTabsToSpaces
    {
        get => _codeEditorConvertTabsToSpaces;
        private set => SetProperty(ref _codeEditorConvertTabsToSpaces, value);
    }

    public bool CodeEditorAllowScrollBelowDocument
    {
        get => _codeEditorAllowScrollBelowDocument;
        private set => SetProperty(ref _codeEditorAllowScrollBelowDocument, value);
    }

    public bool CodeEditorShowSpaces
    {
        get => _codeEditorShowSpaces;
        private set => SetProperty(ref _codeEditorShowSpaces, value);
    }

    public bool CodeEditorShowTabs
    {
        get => _codeEditorShowTabs;
        private set => SetProperty(ref _codeEditorShowTabs, value);
    }

    public bool CodeEditorShowEndOfLine
    {
        get => _codeEditorShowEndOfLine;
        private set => SetProperty(ref _codeEditorShowEndOfLine, value);
    }

    public bool CodeEditorEnableHyperlinks
    {
        get => _codeEditorEnableHyperlinks;
        private set => SetProperty(ref _codeEditorEnableHyperlinks, value);
    }

    public string CodeEditorFontFamily
    {
        get => _codeEditorFontFamily;
        private set
        {
            if (SetProperty(ref _codeEditorFontFamily, value ?? ""))
                OnPropertyChanged(nameof(CodeEditorEffectiveFontFamily));
        }
    }

    public double CodeEditorFontSize
    {
        get => _codeEditorFontSize;
        private set
        {
            if (SetProperty(ref _codeEditorFontSize, value <= 0 || !double.IsFinite(value) ? 0 : value))
                OnPropertyChanged(nameof(CodeEditorEffectiveFontSize));
        }
    }

    public string CodeEditorEffectiveFontFamily =>
        string.IsNullOrWhiteSpace(CodeEditorFontFamily) ? EditorFontFamily : CodeEditorFontFamily;

    public bool CodeEditorMouseWheelZoom
    {
        get => _codeEditorMouseWheelZoom;
        private set => SetProperty(ref _codeEditorMouseWheelZoom, value);
    }

    public bool CodeEditorShowZoomControl
    {
        get => _codeEditorShowZoomControl;
        private set => SetProperty(ref _codeEditorShowZoomControl, value);
    }

    public bool CodeEditorLineSeparators
    {
        get => _codeEditorLineSeparators;
        private set => SetProperty(ref _codeEditorLineSeparators, value);
    }

    public bool CodeEditorUseVirtualSpace
    {
        get => _codeEditorUseVirtualSpace;
        private set => SetProperty(ref _codeEditorUseVirtualSpace, value);
    }

    public int CodeEditorHorizontalScrollBarVisibility
    {
        get => _codeEditorHorizontalScrollBarVisibility;
        private set => SetProperty(ref _codeEditorHorizontalScrollBarVisibility, Math.Clamp(value, 0, 3));
    }

    public int CodeEditorVerticalScrollBarVisibility
    {
        get => _codeEditorVerticalScrollBarVisibility;
        private set => SetProperty(ref _codeEditorVerticalScrollBarVisibility, Math.Clamp(value, 0, 3));
    }

    public double CodeEditorEffectiveFontSize =>
        CodeEditorFontSize > 0 ? CodeEditorFontSize : EditorFontSize;

    public int CodeEditorBlockStructureLineKind
    {
        get => _codeEditorBlockStructureLineKind;
        private set => SetProperty(ref _codeEditorBlockStructureLineKind, Math.Clamp(value, 0, 4));
    }

    public bool CodeEditorSelectionMargin
    {
        get => _codeEditorSelectionMargin;
        private set => SetProperty(ref _codeEditorSelectionMargin, value);
    }

    public bool CodeEditorHighlightReferences
    {
        get => _codeEditorHighlightReferences;
        private set => SetProperty(ref _codeEditorHighlightReferences, value);
    }

    public bool CodeEditorDisplayUrlsAsHyperlinks
    {
        get => _codeEditorDisplayUrlsAsHyperlinks;
        private set => SetProperty(ref _codeEditorDisplayUrlsAsHyperlinks, value);
    }

    public bool CodeEditorWordWrapVisualGlyphs
    {
        get => _codeEditorWordWrapVisualGlyphs;
        private set => SetProperty(ref _codeEditorWordWrapVisualGlyphs, value);
    }

    public bool CodeEditorHighlightRelatedKeywords
    {
        get => _codeEditorHighlightRelatedKeywords;
        private set => SetProperty(ref _codeEditorHighlightRelatedKeywords, value);
    }

    public bool CodeEditorBraceMatching
    {
        get => _codeEditorBraceMatching;
        private set => SetProperty(ref _codeEditorBraceMatching, value);
    }

    public bool CodeEditorShowBlockStructure
    {
        get => _codeEditorShowBlockStructure;
        private set => SetProperty(ref _codeEditorShowBlockStructure, value);
    }

    public bool CodeEditorCompressEmptyOrWhitespaceLines
    {
        get => _codeEditorCompressEmptyOrWhitespaceLines;
        private set => SetProperty(ref _codeEditorCompressEmptyOrWhitespaceLines, value);
    }

    public bool CodeEditorCompressNonLetterLines
    {
        get => _codeEditorCompressNonLetterLines;
        private set => SetProperty(ref _codeEditorCompressNonLetterLines, value);
    }

    public bool CodeEditorMinimumLineSpacing
    {
        get => _codeEditorMinimumLineSpacing;
        private set => SetProperty(ref _codeEditorMinimumLineSpacing, value);
    }

    public bool CodeEditorGlyphMargin
    {
        get => _codeEditorGlyphMargin;
        private set => SetProperty(ref _codeEditorGlyphMargin, value);
    }

    public bool CodeEditorCutOrCopyBlankLineIfNoSelection
    {
        get => _codeEditorCutOrCopyBlankLineIfNoSelection;
        private set => SetProperty(ref _codeEditorCutOrCopyBlankLineIfNoSelection, value);
    }

    public bool CodeEditorForceClearTypeIfNeeded
    {
        get => _codeEditorForceClearTypeIfNeeded;
        private set => SetProperty(ref _codeEditorForceClearTypeIfNeeded, value);
    }

    public bool TextViewerShowLineNumbers
    {
        get => _textViewerShowLineNumbers;
        private set => SetProperty(ref _textViewerShowLineNumbers, value);
    }

    public bool TextViewerHighlightCurrentLine
    {
        get => _textViewerHighlightCurrentLine;
        set
        {
            if (!SetProperty(ref _textViewerHighlightCurrentLine, value))
                return;
            if (!_applyingSettings)
                _settingsService.Current.TextViewerHighlightCurrentLine = value;
        }
    }

    public bool TextViewerBraceMatching
    {
        get => _textViewerBraceMatching;
        set
        {
            if (!SetProperty(ref _textViewerBraceMatching, value))
                return;
            if (!_applyingSettings)
                _settingsService.Current.TextViewerBraceMatching = value;
        }
    }

    public bool TextViewerWordWrap
    {
        get => _textViewerWordWrap;
        set
        {
            if (!SetProperty(ref _textViewerWordWrap, value))
                return;
            if (!_applyingSettings)
                _settingsService.Current.TextViewerWordWrap = value;
            foreach (var doc in AllDocuments)
                doc.WordWrap = value;
        }
    }

    public int TextViewerTabSize
    {
        get => _textViewerTabSize;
        private set => SetProperty(ref _textViewerTabSize, Math.Clamp(value, 1, 60));
    }

    public bool TextViewerMouseWheelZoom
    {
        get => _textViewerMouseWheelZoom;
        set
        {
            if (!SetProperty(ref _textViewerMouseWheelZoom, value))
                return;
            if (!_applyingSettings)
                _settingsService.Current.TextViewerMouseWheelZoom = value;
        }
    }

    public bool TextViewerLineSeparators
    {
        get => _textViewerLineSeparators;
        set
        {
            if (!SetProperty(ref _textViewerLineSeparators, value))
                return;
            if (!_applyingSettings)
                _settingsService.Current.TextViewerLineSeparators = value;
        }
    }

    public int TextViewerBlockStructureLineKind
    {
        get => _textViewerBlockStructureLineKind;
        set
        {
            value = Math.Clamp(value, 0, 4);
            if (!SetProperty(ref _textViewerBlockStructureLineKind, value))
                return;
            if (!_applyingSettings)
                _settingsService.Current.TextViewerBlockStructureLineKind = value;
        }
    }

    public bool TextViewerSelectionMargin
    {
        get => _textViewerSelectionMargin;
        set
        {
            if (!SetProperty(ref _textViewerSelectionMargin, value))
                return;
            if (!_applyingSettings)
                _settingsService.Current.TextViewerSelectionMargin = value;
        }
    }

    public bool TextViewerGlyphMargin
    {
        get => _textViewerGlyphMargin;
        set
        {
            if (!SetProperty(ref _textViewerGlyphMargin, value))
                return;
            if (!_applyingSettings)
                _settingsService.Current.TextViewerGlyphMargin = value;
        }
    }

    public bool TextViewerShowZoomControl
    {
        get => _textViewerShowZoomControl;
        set
        {
            if (!SetProperty(ref _textViewerShowZoomControl, value))
                return;
            if (!_applyingSettings)
                _settingsService.Current.TextViewerShowZoomControl = value;
        }
    }

    public bool TextViewerMinimumLineSpacing
    {
        get => _textViewerMinimumLineSpacing;
        set
        {
            if (!SetProperty(ref _textViewerMinimumLineSpacing, value))
                return;
            if (!_applyingSettings)
                _settingsService.Current.TextViewerMinimumLineSpacing = value;
        }
    }

    public int TextViewerHorizontalScrollBarVisibility
    {
        get => _textViewerHorizontalScrollBarVisibility;
        set
        {
            value = Math.Clamp(value, 0, 3);
            if (!SetProperty(ref _textViewerHorizontalScrollBarVisibility, value))
                return;
            if (!_applyingSettings)
                _settingsService.Current.TextViewerHorizontalScrollBarVisibility = value;
        }
    }

    public int TextViewerVerticalScrollBarVisibility
    {
        get => _textViewerVerticalScrollBarVisibility;
        set
        {
            value = Math.Clamp(value, 0, 3);
            if (!SetProperty(ref _textViewerVerticalScrollBarVisibility, value))
                return;
            if (!_applyingSettings)
                _settingsService.Current.TextViewerVerticalScrollBarVisibility = value;
        }
    }

    public bool TextViewerWordWrapVisualGlyphs
    {
        get => _textViewerWordWrapVisualGlyphs;
        set
        {
            if (!SetProperty(ref _textViewerWordWrapVisualGlyphs, value))
                return;
            if (!_applyingSettings)
                _settingsService.Current.TextViewerWordWrapVisualGlyphs = value;
        }
    }

    public bool TextViewerDisplayUrlsAsHyperlinks
    {
        get => _textViewerDisplayUrlsAsHyperlinks;
        set
        {
            if (!SetProperty(ref _textViewerDisplayUrlsAsHyperlinks, value))
                return;
            if (!_applyingSettings)
                _settingsService.Current.TextViewerDisplayUrlsAsHyperlinks = value;
        }
    }

    public double TextViewerZoom
    {
        get => _textViewerZoom;
        set
        {
            var clamped = double.IsFinite(value) ? Math.Clamp(value, CodeView.MinZoomLevel, CodeView.MaxZoomLevel) : 100;
            if (!SetProperty(ref _textViewerZoom, clamped))
                return;
            if (ActiveDocument is { } doc)
                doc.ZoomLevel = clamped;
            else if (!_applyingSettings)
                _settingsService.Current.TextViewerZoom = clamped;
            OnPropertyChanged(nameof(StatusRightText));
        }
    }

    /// <summary>Applies the active tab's per-tab zoom (or the global default) to the viewer binding.</summary>
    public void SyncZoomToActiveDocument()
    {
        double zoom;
        if (ActiveDocument is { } doc && doc.ZoomLevel > 0)
            zoom = doc.ZoomLevel;
        else
            zoom = _settingsService.Current.TextViewerZoom;
        zoom = double.IsFinite(zoom) ? Math.Clamp(zoom, CodeView.MinZoomLevel, CodeView.MaxZoomLevel) : 100;
        if (Math.Abs(_textViewerZoom - zoom) < 0.001)
            return;
        _textViewerZoom = zoom;
        OnPropertyChanged(nameof(TextViewerZoom));
        OnPropertyChanged(nameof(StatusRightText));
    }

    public string OutputFontFamily
    {
        get => _outputFontFamily;
        private set
        {
            if (SetProperty(ref _outputFontFamily, value ?? AppSettings.DefaultOutputFontFamily))
                OnPropertyChanged(nameof(OutputFontFamilyValue));
        }
    }

    public FontFamily OutputFontFamilyValue => ParseFontFamily(OutputFontFamily, AppSettings.DefaultOutputFontFamily);

    public double OutputFontSize
    {
        get => _outputFontSize;
        private set
        {
            if (SetProperty(ref _outputFontSize, value))
                OnPropertyChanged(nameof(OutputEffectiveFontSize));
        }
    }

    public double OutputEffectiveFontSize => Math.Round(OutputFontSize * (Output?.EffectiveFontScale ?? 1.0), 2);

    public string ReplFontFamily
    {
        get => _replFontFamily;
        private set
        {
            if (SetProperty(ref _replFontFamily, value ?? AppSettings.DefaultReplFontFamily))
                OnPropertyChanged(nameof(ReplFontFamilyValue));
        }
    }

    public FontFamily ReplFontFamilyValue => ParseFontFamily(ReplFontFamily, AppSettings.DefaultReplFontFamily);

    public double ReplFontSize
    {
        get => _replFontSize;
        private set => SetProperty(ref _replFontSize, value);
    }

    public bool ReplWordWrap
    {
        get => _replWordWrap;
        private set
        {
            if (SetProperty(ref _replWordWrap, value))
                OnPropertyChanged(nameof(ReplTextWrapping));
        }
    }

    public TextWrapping ReplTextWrapping => ReplWordWrap ? TextWrapping.Wrap : TextWrapping.NoWrap;

    public string HexFontFamily
    {
        get => _hexFontFamily;
        private set => SetProperty(ref _hexFontFamily, string.IsNullOrWhiteSpace(value) ? "DejaVu Sans Mono, monospace" : value);
    }

    public double HexFontSize
    {
        get => _hexFontSize;
        private set => SetProperty(ref _hexFontSize, double.IsFinite(value) ? Math.Clamp(value, 1, 200) : 12.5);
    }

    public int DebuggerMemoryBytesPerRow
    {
        get => _debuggerMemoryBytesPerRow;
        private set => SetProperty(ref _debuggerMemoryBytesPerRow, value is 8 or 32 ? value : 16);
    }

    public bool DebuggerMemoryShowAscii
    {
        get => _debuggerMemoryShowAscii;
        private set => SetProperty(ref _debuggerMemoryShowAscii, value);
    }

    public bool DebuggerMemoryLowerCaseHex
    {
        get => _debuggerMemoryLowerCaseHex;
        private set => SetProperty(ref _debuggerMemoryLowerCaseHex, value);
    }

    public bool ExplorerShowMetadataTokens
    {
        get => _explorerShowMetadataTokens;
        private set => SetProperty(ref _explorerShowMetadataTokens, value);
    }

    public bool ExplorerShowAssemblyVersion
    {
        get => _explorerShowAssemblyVersion;
        private set => SetProperty(ref _explorerShowAssemblyVersion, value);
    }

    public bool ExplorerShowAssemblyPublicKeyToken
    {
        get => _explorerShowAssemblyPublicKeyToken;
        private set => SetProperty(ref _explorerShowAssemblyPublicKeyToken, value);
    }

    public bool ExplorerSingleClickExpand
    {
        get => _explorerSingleClickExpand;
        private set => SetProperty(ref _explorerSingleClickExpand, value);
    }

    public bool ExplorerSyntaxHighlight
    {
        get => _explorerSyntaxHighlight;
        private set => SetProperty(ref _explorerSyntaxHighlight, value);
    }

    public bool ExplorerShowCompilerGeneratedMembers
    {
        get => _explorerShowCompilerGeneratedMembers;
        private set => SetProperty(ref _explorerShowCompilerGeneratedMembers, value);
    }

    public int ExplorerFilterDraggedItems
    {
        get => _explorerFilterDraggedItems;
        private set => SetProperty(ref _explorerFilterDraggedItems, Math.Clamp(value, 0, 2));
    }

    public IReadOnlyList<int> ExplorerMemberOrder => _explorerMemberOrder;

    public bool DebuggerStopAtEntryDefault
    {
        get => _debuggerStopAtEntryDefault;
        private set => SetProperty(ref _debuggerStopAtEntryDefault, value);
    }

    public bool DebuggerLogSessionOutput
    {
        get => _debuggerLogSessionOutput;
        private set => SetProperty(ref _debuggerLogSessionOutput, value);
    }

    public bool BamlAutoDecompileResources
    {
        get => _bamlAutoDecompileResources;
        private set => SetProperty(ref _bamlAutoDecompileResources, value);
    }

    public bool UseMemoryMappedIO => _settingsService.Current.UseMemoryMappedIO;
    public bool AutoCompileEnabled => _settingsService.Current.AutoCompileEnabled;
    public int AutoCompileDelayMilliseconds => Math.Clamp(_settingsService.Current.AutoCompileDelayMilliseconds, 50, 10000);
    public bool RestoreLastAssemblyOnStartup => _settingsService.Current.RestoreLastAssemblyOnStartup;
    public bool RestoreTabsOnStartup => _settingsService.Current.RestoreTabsOnStartup;
    public bool DecompileFullType => _settingsService.Current.DecompileFullType;
    public string CurrentCultureCode => CultureService.CurrentCode;
    public IReadOnlyList<CultureOption> AvailableCultures => CultureService.AvailableCultures;

    public RelayCommand ToggleHighlightCurrentLineCommand { get; private set; } = null!;
    public RelayCommand ToggleBraceMatchingCommand { get; private set; } = null!;
    public RelayCommand ToggleWordWrapCommand { get; private set; } = null!;
    public RelayCommand ZoomInCommand { get; private set; } = null!;
    public RelayCommand ZoomOutCommand { get; private set; } = null!;
    public RelayCommand ResetZoomCommand { get; private set; } = null!;

    private void InitSettingsCommands()
    {
        ToggleHighlightCurrentLineCommand = new RelayCommand(() => TextViewerHighlightCurrentLine = !TextViewerHighlightCurrentLine);
        ToggleBraceMatchingCommand = new RelayCommand(() => TextViewerBraceMatching = !TextViewerBraceMatching);
        ToggleWordWrapCommand = new RelayCommand(() => TextViewerWordWrap = !TextViewerWordWrap);
        ZoomInCommand = new RelayCommand(() => TextViewerZoom = CodeView.GetNextZoomInLevel(TextViewerZoom));
        ZoomOutCommand = new RelayCommand(() => TextViewerZoom = CodeView.GetNextZoomOutLevel(TextViewerZoom));
        ResetZoomCommand = new RelayCommand(() => TextViewerZoom = 100);
    }

    private static FontFamily ParseFontFamily(string? value, string fallback)
    {
        var text = string.IsNullOrWhiteSpace(value) ? fallback : value.Trim();
        try
        {
            return new FontFamily(text);
        }
        catch
        {
            try
            {
                return new FontFamily(fallback);
            }
            catch
            {
                return FontFamily.Default;
            }
        }
    }

    /// <summary>Builds the shared disassembler settings consumed by the disassembly pane and preview.</summary>
    public DisassemblerSettings BuildDisassemblerSettings()
    {
        var s = _settingsService.Current;
        var style = Enum.TryParse<DisassemblySyntaxStyle>(s.DisassemblerSyntax, true, out var parsed)
            ? parsed
            : DisassemblySyntaxStyle.Masm;
        var settings = new DisassemblerSettings
        {
            SyntaxStyle = style,
            ShowInstructionAddress = s.DisassemblerShowInstructionAddress,
            ShowInstructionBytes = s.DisassemblerShowInstructionBytes,
            ShowILCode = s.DisassemblerShowILCode,
            ShowCode = s.DisassemblerShowCode,
            EmptyLineBetweenBasicBlocks = s.DisassemblerEmptyLineBetweenBasicBlocks,
            AddLabels = s.DisassemblerAddLabels,
            OpenNewTab = s.DisassemblerOpenNewTab,
            Masm = (s.DisassemblerMasmSettings ?? DisassemblyCodeStyleSettings.CreateMasmDefaults()).Clone(),
            Nasm = (s.DisassemblerNasmSettings ?? DisassemblyCodeStyleSettings.CreateNasmDefaults()).Clone(),
            Gas = (s.DisassemblerGasSettings ?? DisassemblyCodeStyleSettings.CreateGasDefaults()).Clone(),
        };
        settings.Normalize();
        return settings;
    }

    /// <summary>Assembly load options honoring Environment > General > UseMemoryMappedIO.</summary>
    public AssemblyLoadOptions CreateAssemblyLoadOptions(bool loadSymbols = true) => new()
    {
        UseMemoryMappedIO = _settingsService.Current.UseMemoryMappedIO,
        LoadSymbols = loadSymbols,
    };

    /// <summary>Baseline Visual Basic compiler settings exposed for the VB edit/compile path.</summary>
    public VisualBasicCompileOptions CreateVisualBasicCompileOptions()
    {
        var s = _settingsService.Current;
        return new VisualBasicCompileOptions
        {
            PreprocessorSymbols = s.VisualBasicCompilerPreprocessorSymbols,
            Optimize = s.VisualBasicCompilerOptimize,
            OptionExplicit = s.VisualBasicCompilerOptionExplicit,
            OptionInfer = s.VisualBasicCompilerOptionInfer,
            OptionStrict = s.VisualBasicCompilerOptionStrict,
            OptionCompareBinary = s.VisualBasicCompilerOptionCompareBinary,
            EmbedVBRuntime = s.VisualBasicCompilerEmbedVbRuntime,
        };
    }

    private void ApplyDisassemblerSettings()
    {
        DisassemblerSettingsStore.Update(BuildDisassemblerSettings());
    }

    public CSharpCompileOptions CreateCSharpCompileOptions()
    {
        var s = _settingsService.Current;
        var nullable = Enum.TryParse<CSharpNullableContext>(s.CSharpCompilerNullableContext, ignoreCase: true, out var parsed)
            ? parsed
            : CSharpNullableContext.Enable;
        return new CSharpCompileOptions
        {
            LanguageVersion = s.CSharpCompilerLanguageVersion,
            PreprocessorSymbols = s.CSharpCompilerPreprocessorSymbols,
            AllowUnsafe = s.CSharpCompilerAllowUnsafe,
            CheckOverflow = s.CSharpCompilerCheckOverflow,
            Optimize = s.CSharpCompilerOptimize,
            NullableContext = nullable,
        };
    }

    private void ApplyDecompilerPreferences(AppSettings s)
    {
        var p = Workspace.Decompiler.Preferences;
        p.ShowXmlDocumentation = s.ShowXmlDocumentation;
        p.UseDebugSymbols = s.UseDebugSymbols;
        p.DecompileMemberBodies = s.CSharpDecompileMemberBodies;
        p.UsingDeclarations = s.CSharpUsingDeclarations;
        p.UsingStatement = s.CSharpUsingStatement;
        p.ForEachStatement = s.CSharpForEachStatement;
        p.LockStatement = s.CSharpLockStatement;
        p.SwitchStatementOnString = s.CSharpSwitchStatementOnString;
        p.QueryExpressions = s.CSharpQueryExpressions;
        p.AutomaticProperties = s.CSharpAutomaticProperties;
        p.AutomaticEvents = s.CSharpAutomaticEvents;
        p.AnonymousMethods = s.CSharpAnonymousMethods;
        p.ExpressionTrees = s.CSharpExpressionTrees;
        p.YieldReturn = s.CSharpYieldReturn;
        p.AsyncAwait = s.CSharpAsyncAwait;
        p.AsyncEnumerator = s.CSharpAsyncEnumerator;
        p.StringInterpolation = s.CSharpStringInterpolation;
        p.SwitchExpressions = s.CSharpSwitchExpressions;
        p.RecursivePatternMatching = s.CSharpRecursivePatternMatching;
        p.Ranges = s.CSharpRanges;
        p.FunctionPointers = s.CSharpFunctionPointers;
        p.EmitCalliAsInvocationExpression = s.CSharpEmitCalliAsInvocationExpression;
        p.RequiredMembers = s.CSharpRequiredMembers;
        p.InitAccessors = s.CSharpInitAccessors;
        p.RecordClasses = s.CSharpRecordClasses;
        p.RecordStructs = s.CSharpRecordStructs;
        p.ParamsCollections = s.CSharpParamsCollections;
        p.RefReadOnlyParameters = s.CSharpRefReadOnlyParameters;
        p.ScopedRef = s.CSharpScopedRef;
        p.Utf8StringLiterals = s.CSharpUtf8StringLiterals;
        p.FirstClassSpanTypes = s.CSharpFirstClassSpanTypes;
        p.PrimaryConstructorSyntax = s.CSharpPrimaryConstructorSyntax;
        p.NullableReferenceTypes = s.CSharpNullableReferenceTypes;
        p.FileScopedNamespaces = s.CSharpFileScopedNamespaces;
        p.Deconstruction = s.CSharpDeconstruction;
        p.FoldBraces = s.CSharpFoldBraces;
        p.ExpandMemberDefinitions = s.CSharpExpandMemberDefinitions;
        p.ExpandUsingDeclarations = s.CSharpExpandUsingDeclarations;
        p.AlwaysUseBraces = s.CSharpAlwaysUseBraces;
        p.SortCustomAttributes = s.CSharpSortCustomAttributes;
        p.SortMembers = s.CSharpSortMembers;
        p.SortSystemUsingStatementsFirst = s.CSharpSortSystemUsingStatementsFirst;
        p.AllowFieldInitializers = s.CSharpAllowFieldInitializers;
        p.RemoveEmptyDefaultConstructors = s.CSharpRemoveEmptyDefaultConstructors;
        p.TypeAddInternalModifier = s.CSharpTypeAddInternalModifier;
        p.MemberAddPrivateModifier = s.CSharpMemberAddPrivateModifier;
        p.FullyQualifyAmbiguousTypeNames = s.CSharpFullyQualifyAmbiguousTypeNames;
        p.FullyQualifyAllTypes = s.CSharpFullyQualifyAllTypes;
        p.ForceShowAllMembers = s.CSharpForceShowAllMembers;
        p.UseSourceCodeOrder = s.CSharpUseSourceCodeOrder;
        p.OneCustomAttributePerLine = s.CSharpOneCustomAttributePerLine;
        p.HexadecimalNumbers = s.CSharpHexadecimalNumbers;
        p.InsertParenthesesForReadability = s.CSharpInsertParenthesesForReadability;
        p.SetDecompilationOrder(s.GetCSharpDecompilationOrder());

        p.ILShowMetadataTokens = s.ILShowMetadataTokens;
        p.ILShowMetadataTokensInBase10 = s.ILShowMetadataTokensInBase10;
        p.ILShowRawRVAOffsetAndBytes = s.ILShowRawRVAOffsetAndBytes;
        p.ILShowTokenAndRvaComments = s.ILShowTokenAndRvaComments;
        p.ILExpandMemberDefinitions = s.ILExpandMemberDefinitions;
        p.ILDecodeCustomAttributeBlobs = s.ILDecodeCustomAttributeBlobs;
        p.ILDetectControlStructure = s.ILDetectControlStructure;
        p.ILShowSequencePoints = s.ILShowSequencePoints;
        p.ILShowXmlDocumentation = s.ILShowXmlDocumentation;
        p.ILShowInstructionBytes = s.ILShowInstructionBytes;
        p.ILShowOpCodeComments = s.ILShowOpCodeComments;
        p.ILSortMembers = s.ILSortMembers;
        p.ILShowLineNumbersAndFilenames = s.ILShowLineNumbersAndFilenames;
        p.ILHexadecimalNumbers = s.ILHexadecimalNumbers;
        p.ILShowILComments = s.ILShowILComments;
        try { Analyzer.RefreshStartedRoots(); } catch { }
        try { StringSearcher.RefreshIfStarted(); } catch { }
    }

    /// <summary>Builds the baseline DebuggerSettingsOptions model from persisted settings.</summary>
    public DebuggerSettingsOptions BuildDebuggerSettingsOptions()
    {
        var s = _settingsService.Current;
        return new DebuggerSettingsOptions
        {
            UseHexadecimal = s.DebuggerUseHexadecimal,
            UseDigitSeparators = s.DebuggerUseDigitSeparators,
            SyntaxHighlight = s.DebuggerSyntaxHighlight,
            AutoOpenLocalsWindow = s.DebuggerAutoOpenLocalsWindow,
            FullString = s.DebuggerFullString,
            UseMemoryModules = s.DebuggerUseMemoryModules,
            PropertyEvalAndFunctionCalls = s.DebuggerPropertyEvalAndFunctionCalls,
            UseStringConversionFunction = s.DebuggerUseStringConversionFunction,
            PreventManagedDebuggerDetection = s.DebuggerPreventManagedDebuggerDetection,
            AntiIsDebuggerPresent = s.DebuggerAntiIsDebuggerPresent,
            AntiCheckRemoteDebuggerPresent = s.DebuggerAntiCheckRemoteDebuggerPresent,
            AntiNtRaiseHardError = s.DebuggerAntiNtRaiseHardError,
            AntiCloseHandle = s.DebuggerAntiCloseHandle,
            IgnoreBreakInstructions = s.DebuggerIgnoreBreakInstructions,
            BreakAllProcesses = s.DebuggerBreakAllProcesses,
            EnableManagedDebuggingAssistants = s.DebuggerEnableManagedDebuggingAssistants,
            EnableJustMyCodeDebugging = s.DebuggerEnableJustMyCodeDebugging,
            StepOverCodeInSystemModules = s.DebuggerStepOverCodeInSystemModules,
            OnlyStepIntoCodeInPrimaryModule = s.DebuggerOnlyStepIntoCodeInPrimaryModule,
            ShowRawStructureOfObjects = s.DebuggerShowRawStructureOfObjects,
            SuppressJITOptimization_SystemModules = s.DebuggerSuppressJITOptimizationSystemModules,
            SuppressJITOptimization_ProgramModules = s.DebuggerSuppressJITOptimizationProgramModules,
            FocusActiveProcess = s.DebuggerFocusActiveProcess,
            FocusDebuggerWhenProcessBreaks = s.DebuggerFocusDebuggerWhenProcessBreaks,
            ShowReturnValues = s.DebuggerShowReturnValues,
            RedirectGuiConsoleOutput = s.DebuggerRedirectGuiConsoleOutput,
            AsyncDebugging = s.DebuggerAsyncDebugging,
            StepOverPropertiesAndOperators = s.DebuggerStepOverPropertiesAndOperators,
            IgnoreUnhandledExceptions = s.DebuggerIgnoreUnhandledExceptions,
            HighlightChangedVariables = s.DebuggerHighlightChangedVariables,
            SortParameters = s.DebuggerSortParameters,
            SortLocals = s.DebuggerSortLocals,
            GroupParametersAndLocalsTogether = s.DebuggerGroupParametersAndLocalsTogether,
            ShowCompilerGeneratedVariables = s.DebuggerShowCompilerGeneratedVariables,
            ShowDecompilerGeneratedVariables = s.DebuggerShowDecompilerGeneratedVariables,
            ShowOnlyPublicMembers = s.DebuggerShowOnlyPublicMembers,
            ShowRawLocals = s.DebuggerShowRawLocals,
            HideCompilerGeneratedMembers = s.DebuggerHideCompilerGeneratedMembers,
            RespectHideMemberAttributes = s.DebuggerRespectHideMemberAttributes,
            HideDeprecatedError = s.DebuggerHideDeprecatedError,
            CallStackShowModuleNames = s.DebuggerCallStackShowModuleNames,
            CallStackShowParameterTypes = s.DebuggerCallStackShowParameterTypes,
            CallStackShowParameterNames = s.DebuggerCallStackShowParameterNames,
            CallStackShowParameterValues = s.DebuggerCallStackShowParameterValues,
            CallStackShowDeclaringType = s.DebuggerCallStackShowDeclaringType,
            CallStackShowNamespace = s.DebuggerCallStackShowNamespace,
            CallStackShowReturnType = s.DebuggerCallStackShowReturnType,
            CallStackShowTokens = s.DebuggerCallStackShowTokens,
            CallStackShowIntrinsicKeywords = s.DebuggerCallStackShowIntrinsicKeywords,
            OutputCategories = new DebuggerOutputCategoryOptions(
                s.DebuggerOutputShowProgramStdout,
                s.DebuggerOutputShowProgramStderr,
                s.DebuggerOutputShowDebuggerMessages,
                s.DebuggerOutputShowModuleEvents,
                s.DebuggerOutputShowThreadEvents,
                s.DebuggerOutputShowProcessEvents,
                s.DebuggerOutputShowExceptionEvents),
        };
    }

    /// <summary>Options the Debugger window should consume (settings model + stop-at-entry default).</summary>
    public DebuggerWindowOptions DebuggerWindowOptions =>
        new(BuildDebuggerSettingsOptions())
        {
            StopAtEntryDefault = DebuggerStopAtEntryDefault,
        };

    public AppSettings CreateSettingsSnapshot() => _settingsService.Current.Clone();

    public void ApplySettings(AppSettings settings)
    {
        if (settings is null)
            return;
        var normalized = settings.Clone();
        normalized.Normalize();
        var current = _settingsService.Current;
        var previousSettings = current.Clone();
        var bamlOptionsChanged =
            current.BamlOneAttributePerLine != normalized.BamlOneAttributePerLine ||
            current.BamlUseTabs != normalized.BamlUseTabs ||
            current.BamlDisassembleBaml != normalized.BamlDisassembleBaml ||
            current.BamlEmitErrorComments != normalized.BamlEmitErrorComments;
        bool decompilerChanged = HasDecompilerRelevantChanges(previousSettings, normalized);
        bool cultureChanged = !string.Equals(current.UICulture, normalized.UICulture, StringComparison.OrdinalIgnoreCase);
        current.CopyFrom(normalized);
        CodeDocumentViewModel.ConfigureSharedSearchState(current.FindText, current.ReplaceText, current.FindMatchCase, current.FindWholeWord, current.FindUseRegex);
        try { Search.LoadFromSettings(current); } catch { }

        _applyingSettings = true;
        try
        {
            ThemeManager.ShowAllThemes = current.ShowAllThemes;
            ThemeManager.RefreshHighContrastDecision(current.ShowAllThemes.ToString());
            if (!ThemeManager.Apply(current.Theme) &&
                Enum.TryParse<ThemeKind>(current.Theme, ignoreCase: true, out var theme))
                ApplyTheme(theme);
            SyncSelectedThemeIndex();
            ThemeManager.ApplyUiFont(current.UiFontFamily, current.UiFontSize);
            if (cultureChanged && CultureService.Apply(current.UICulture))
                OnPropertyChanged(nameof(CurrentCultureCode));
            var languageIndex = AppSettings.LanguageIndexFromSetting(current.Language);
            if (_selectedLanguageIndex != languageIndex)
            {
                _suppressLanguageChange = true;
                SelectedLanguageIndex = languageIndex;
                _suppressLanguageChange = false;
            }

            EditorFontFamily = current.EditorFontFamily;
            EditorFontSize = Math.Clamp(current.FontSize, 1, 200);
            CodeEditorShowLineNumbers = current.CodeEditorShowLineNumbers;
            CodeEditorWordWrap = current.CodeEditorWordWrap;
            CodeEditorHighlightCurrentLine = current.CodeEditorHighlightCurrentLine;
            CodeEditorTabSize = current.CodeEditorTabSize;
            CodeEditorIndentationSize = current.CodeEditorIndentationSize;
            CodeEditorConvertTabsToSpaces = current.CodeEditorConvertTabsToSpaces;
            CodeEditorAllowScrollBelowDocument = current.CodeEditorAllowScrollBelowDocument;
            CodeEditorShowSpaces = current.CodeEditorShowSpaces;
            CodeEditorShowTabs = current.CodeEditorShowTabs;
            CodeEditorShowEndOfLine = current.CodeEditorShowEndOfLine;
            CodeEditorEnableHyperlinks = current.CodeEditorEnableHyperlinks;
            CodeEditorFontFamily = current.CodeEditorFontFamily;
            CodeEditorFontSize = current.CodeEditorFontSize;
            CodeEditorMouseWheelZoom = current.CodeEditorMouseWheelZoom;
            CodeEditorShowZoomControl = current.CodeEditorShowZoomControl;
            CodeEditorLineSeparators = current.CodeEditorLineSeparators;
            CodeEditorUseVirtualSpace = current.CodeEditorUseVirtualSpace;
            CodeEditorHorizontalScrollBarVisibility = current.CodeEditorHorizontalScrollBarVisibility;
            CodeEditorVerticalScrollBarVisibility = current.CodeEditorVerticalScrollBarVisibility;
            CodeEditorBlockStructureLineKind = current.CodeEditorBlockStructureLineKind;
            CodeEditorSelectionMargin = current.CodeEditorSelectionMargin;
            CodeEditorHighlightReferences = current.CodeEditorHighlightReferences;
            CodeEditorDisplayUrlsAsHyperlinks = current.CodeEditorDisplayUrlsAsHyperlinks;
            CodeEditorWordWrapVisualGlyphs = current.CodeEditorWordWrapVisualGlyphs;
            CodeEditorHighlightRelatedKeywords = current.CodeEditorHighlightRelatedKeywords;
            CodeEditorBraceMatching = current.CodeEditorBraceMatching;
            CodeEditorShowBlockStructure = current.CodeEditorShowBlockStructure;
            CodeEditorCompressEmptyOrWhitespaceLines = current.CodeEditorCompressEmptyOrWhitespaceLines;
            CodeEditorCompressNonLetterLines = current.CodeEditorCompressNonLetterLines;
            CodeEditorMinimumLineSpacing = current.CodeEditorMinimumLineSpacing;
            CodeEditorGlyphMargin = current.CodeEditorGlyphMargin;
            CodeEditorCutOrCopyBlankLineIfNoSelection = current.CodeEditorCutOrCopyBlankLineIfNoSelection;
            CodeEditorForceClearTypeIfNeeded = current.CodeEditorForceClearTypeIfNeeded;

            TextViewerShowLineNumbers = current.TextViewerShowLineNumbers;
            TextViewerHighlightCurrentLine = current.TextViewerHighlightCurrentLine;
            TextViewerBraceMatching = current.TextViewerBraceMatching;
            TextViewerWordWrap = current.TextViewerWordWrap;
            TextViewerTabSize = current.TextViewerTabSize;
            TextViewerZoom = current.TextViewerZoom;
            TextViewerMouseWheelZoom = current.TextViewerMouseWheelZoom;
            TextViewerLineSeparators = current.TextViewerLineSeparators;
            TextViewerBlockStructureLineKind = current.TextViewerBlockStructureLineKind;
            TextViewerSelectionMargin = current.TextViewerSelectionMargin;
            TextViewerGlyphMargin = current.TextViewerGlyphMargin;
            TextViewerShowZoomControl = current.TextViewerShowZoomControl;
            TextViewerMinimumLineSpacing = current.TextViewerMinimumLineSpacing;
            TextViewerHorizontalScrollBarVisibility = current.TextViewerHorizontalScrollBarVisibility;
            TextViewerVerticalScrollBarVisibility = current.TextViewerVerticalScrollBarVisibility;
            TextViewerWordWrapVisualGlyphs = current.TextViewerWordWrapVisualGlyphs;
            TextViewerDisplayUrlsAsHyperlinks = current.TextViewerDisplayUrlsAsHyperlinks;

            OutputFontFamily = current.OutputFontFamily;
            OutputFontSize = current.OutputFontSize;
            Output.ApplyOptions(current);
            Analyzer.ApplySettings(current.AnalyzerShowTokens, current.AnalyzerSyntaxHighlight, current.AnalyzerSingleClickExpands);
            StringSearcher.ApplySettings();

            var replLanguage = string.Equals(current.ReplLanguage, "VB", StringComparison.OrdinalIgnoreCase) ? "VB" : "C#";
            if (!string.Equals(_replLanguage, replLanguage, StringComparison.Ordinal))
            {
                _replLanguage = replLanguage;
                OnPropertyChanged(nameof(ReplLanguage));
            }
            OnPropertyChanged(nameof(ReplLanguageIndex));
            OnPropertyChanged(nameof(IsVisualBasicRepl));
            ApplyReplLanguageSettings(replLanguage);

            HexFontFamily = current.HexFontFamily;
            HexFontSize = current.HexFontSize;
            HexBytesPerRow = current.HexBytesPerRow;
            HexShowAscii = current.HexShowAscii;
            HexLowerCaseHex = current.HexLowerCaseHex;
            DebuggerMemoryBytesPerRow = current.DebuggerMemoryBytesPerRow;
            DebuggerMemoryShowAscii = current.DebuggerMemoryShowAscii;
            DebuggerMemoryLowerCaseHex = current.DebuggerMemoryLowerCaseHex;
            BackgroundImageService.Configure(current);

            ExplorerShowMetadataTokens = current.ExplorerShowMetadataTokens;
            ExplorerShowAssemblyVersion = current.ExplorerShowAssemblyVersion;
            ExplorerShowAssemblyPublicKeyToken = current.ExplorerShowAssemblyPublicKeyToken;
            ExplorerSingleClickExpand = current.ExplorerSingleClickExpand;
            ExplorerSyntaxHighlight = current.ExplorerSyntaxHighlight;
            ExplorerShowCompilerGeneratedMembers = current.ExplorerShowCompilerGeneratedMembers;
            ExplorerFilterDraggedItems = current.ExplorerFilterDraggedItems;
            _explorerMemberOrder = current.GetExplorerMemberOrder();
            Explorer.SyntaxHighlight = current.ExplorerSyntaxHighlight;
            UpdateAssemblyTreeOptions(refresh: true);
            DebuggerStopAtEntryDefault = current.DebuggerStopAtEntryDefault;
            DebuggerLogSessionOutput = current.DebuggerLogSessionOutput;
            BamlAutoDecompileResources = current.BamlAutoDecompileResources;

            ShowXmlDocumentation = current.ShowXmlDocumentation;
            UseDebugSymbols = current.UseDebugSymbols;
            ApplyDecompilerPreferences(current);
            ApplyMcpSettings();
            ApplyDisassemblerSettings();
            OnPropertyChanged(nameof(UseMemoryMappedIO));
            OnPropertyChanged(nameof(AutoCompileEnabled));
            OnPropertyChanged(nameof(AutoCompileDelayMilliseconds));
            OnPropertyChanged(nameof(RestoreLastAssemblyOnStartup));
            OnPropertyChanged(nameof(RestoreTabsOnStartup));
            OnPropertyChanged(nameof(DecompileFullType));
            OnPropertyChanged(nameof(DebuggerWindowOptions));
        }
        finally
        {
            _applyingSettings = false;
        }
        if (bamlOptionsChanged)
            _ = RefreshOpenBamlDocumentsAsync();
        if (decompilerChanged && AllDocuments.Any(d => d.Node is not null && d.EntityToken != 0 && !d.IsEditableIl &&
                                  d.Kind is CodeDocumentKind.CSharp or CodeDocumentKind.IL or CodeDocumentKind.VisualBasic or CodeDocumentKind.Mixed))
            _ = RefreshOpenDecompilerDocumentsAsync();
    }

    /// <summary>True when any AppSettings property consumed by the decompiler pipeline changed.</summary>
    public static bool HasDecompilerRelevantChanges(AppSettings before, AppSettings after)
    {
        if (before is null || after is null)
            return true;
        foreach (var property in typeof(AppSettings).GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance))
        {
            if (!property.CanRead || property.GetIndexParameters().Length > 0)
                continue;
            var name = property.Name;
            bool relevant =
                name.StartsWith("CSharp", StringComparison.Ordinal) ||
                name.StartsWith("IL", StringComparison.Ordinal) ||
                name.StartsWith("ShowXml", StringComparison.Ordinal) ||
                name.StartsWith("ShowToken", StringComparison.Ordinal) ||
                name.StartsWith("UseDebug", StringComparison.Ordinal) ||
                name.StartsWith("DecompileFullType", StringComparison.Ordinal) ||
                name.StartsWith("Language", StringComparison.Ordinal);
            if (!relevant)
                continue;
            var a = property.GetValue(before);
            var b = property.GetValue(after);
            if (a is int[] arrayA && b is int[] arrayB)
            {
                if (!arrayA.SequenceEqual(arrayB))
                    return true;
            }
            else if (!Equals(a, b))
            {
                return true;
            }
        }
        return false;
    }

    private async Task RefreshOpenDecompilerDocumentsAsync()
    {
        var targets = AllDocuments
            .Where(d => d.Node is not null && d.EntityToken != 0 && !d.IsEditableIl &&
                        (d.Kind is CodeDocumentKind.CSharp or CodeDocumentKind.IL or CodeDocumentKind.VisualBasic or CodeDocumentKind.Mixed) &&
                        d.Language is not null)
            .ToList();
        foreach (var doc in targets)
        {
            if (doc.IsModified)
                continue;
            var assembly = doc.Assembly;
            var token = doc.EntityToken;
            var language = doc.Language!.Value;
            try
            {
                var (result, highlighted) = await Task.Run(() =>
                {
                    var r = Workspace.Decompiler.Decompile(assembly, token, language, doc.Node?.Module);
                    var h = HighlightedDocument.Create(r.Text, language.ToCodeLanguage());
                    return (r, h);
                });
                if (result.Success && IsDocumentOpen(doc))
                    doc.ReplaceDecompiledContent(highlighted, result.TokenLines);
            }
            catch
            {
                // best effort refresh
            }
        }
    }

    private Task ShowSettingsAsync()
    {
        SettingsRequested?.Invoke(this, EventArgs.Empty);
        return Task.CompletedTask;
    }

    private async Task ShowExtensionsAsync()
    {
        await _dialogs.ShowMessageAsync("Extensions", _extensionHost.FormatSummary());
    }

    // ---------------------------------------------------------------------
    // Assembly editor: rename, save as, editable IL
    // ---------------------------------------------------------------------

    public AsyncRelayCommand RenameSelectedCommand { get; private set; } = null!;
    public AsyncRelayCommand RenameNodeWithNameCommand { get; private set; } = null!;
    public AsyncRelayCommand SaveAssemblyAsCommand { get; private set; } = null!;
    public AsyncRelayCommand SaveAssemblyToPathCommand { get; private set; } = null!;
    public RelayCommand SettingsCommand { get; private set; } = null!;
    public RelayCommand ExtensionsInfoCommand { get; private set; } = null!;
    public AsyncRelayCommand EditAssemblyIlCommand { get; private set; } = null!;
    public AsyncRelayCommand SaveAssemblyIlCommand { get; private set; } = null!;
    public AsyncRelayCommand RunScriptCommand { get; private set; } = null!;
    public RelayCommand ResetScriptCommand { get; private set; } = null!;
    public RelayCommand ClearScriptOutputCommand { get; private set; } = null!;
    public RelayCommand RefreshProcessesCommand { get; private set; } = null!;
    public AsyncRelayCommand LaunchDebugTargetCommand { get; private set; } = null!;
    public AsyncRelayCommand LaunchDebugTargetWithArgsCommand { get; private set; } = null!;
    public AsyncRelayCommand CaptureDiagnosticsCommand { get; private set; } = null!;
    public AsyncRelayCommand StopDebugSessionCommand { get; private set; } = null!;
    public RelayCommand RefreshDebugSessionsCommand { get; private set; } = null!;
    public RelayCommand OpenProcessExplorerCommand { get; private set; } = null!;

    public AssemblyTreeNode? SelectedRenameNode
    {
        get
        {
            if (Explorer.SelectedNode is { IsPlaceholder: false } vm)
                return vm.Node;
            return ActiveDocument?.Node;
        }
    }

    public async Task<bool> RenameSelectedAsync()
    {
        var node = SelectedRenameNode;
        if (node is null || !_assemblyEditor.CanRename(node))
            return false;
        var newName = await _dialogs.PromptAsync("Rename", $"New name for {node.DisplayName}:", node.Name);
        if (string.IsNullOrWhiteSpace(newName) || string.Equals(newName, node.Name, StringComparison.Ordinal))
            return false;
        return await RenameNodeWithNameAsync(node, newName);
    }

    public async Task<bool> RenameNodeWithNameAsync(AssemblyTreeNode? node, string? newName)
    {
        if (node is null || string.IsNullOrWhiteSpace(newName))
            return false;
        var metadataBefore = CaptureMetadataBefore(node.Assembly);
        var metadataBeforeSelection = DescribeNode(node);
        var result = _assemblyEditor.Rename(node, newName);
        if (!result.Success)
        {
            Output.Add($"Rename failed: {result.Error}", OutputLevel.Error);
            StatusMessage = $"Rename failed: {result.Error}";
            await _dialogs.ShowMessageAsync("Rename", result.Error ?? "Rename failed.", isError: true);
            return false;
        }

        var assembly = node.Assembly;
        var token = node.Token;
        CloseDocumentsForAssembly(assembly);
        AssemblyTreeNode? renamedNode = null;
        if (token != 0)
            renamedNode = assembly.FindNodeByToken(token);
        if (renamedNode is null && node.Kind == AssemblyNodeKind.Namespace)
            renamedNode = assembly.EnumerateAllNodes().FirstOrDefault(n => n.Kind == AssemblyNodeKind.Namespace && n.FullName == result.NewName);
        renamedNode ??= assembly.FindTypeNode(result.NewName ?? "");
        ClearAllNavigationHistories();
        Explorer.ReplaceAssembly(assembly, renamedNode);
        var afterBytes = assembly.GetInMemoryModuleBytes() ?? MetadataEditor.CaptureSnapshot(assembly);
        PushMetadataHistory(assembly, new MetadataHistoryEntry
        {
            BeforeBytes = metadataBefore.Bytes,
            AfterBytes = afterBytes,
            BeforeHadInMemoryEdits = metadataBefore.HadInMemoryEdits,
            BeforeWasDirty = metadataBefore.WasDirty,
            Description = $"Renamed {node.Kind} '{result.OldName}' -> '{result.NewName}'",
            BeforeSelection = metadataBeforeSelection,
            AfterSelection = DescribeNode(renamedNode ?? (Explorer.SelectedNode is { IsPlaceholder: false } vm ? vm.Node : null)),
        });
        var message = $"Renamed {node.Kind} '{result.OldName}' -> '{result.NewName}' in {assembly.Name}. Save the assembly to persist the change.";
        Output.Add(message, OutputLevel.Success);
        StatusMessage = message;
        OnPropertyChanged(nameof(CurrentAssembly));
        RaiseCommandStates();
        return true;
    }

    private void CloseDocumentsForAssembly(LoadedAssembly assembly)
    {
        foreach (var doc in AllDocuments.Where(d => ReferenceEquals(d.Assembly, assembly)).ToList())
            CloseDocument(doc);
    }

    private async Task SaveAssemblyAsDialogAsync()
    {
        var assembly = CurrentAssembly;
        if (assembly is null)
            return;
        if (SaveAssemblyAsRequested is not null)
        {
            SaveAssemblyAsRequested.Invoke(this, EventArgs.Empty);
            return;
        }
        var path = await _dialogs.PickSaveFileAsync("Save Assembly As", assembly.FileName, assembly.IsExe ? ".exe" : ".dll");
        if (string.IsNullOrWhiteSpace(path))
            return;
        await SaveAssemblyToPathAsync(assembly, path);
    }

    public async Task<bool> SaveAssemblyToPathAsync(LoadedAssembly? assembly, string? path)
    {
        if (assembly is null || string.IsNullOrWhiteSpace(path))
            return false;
        SetBusy(true, $"Saving {assembly.Name}…");
        StatusMessage = $"Saving {assembly.Name} to {path}…";
        try
        {
            await Task.Run(() => _assemblyEditor.SaveAs(assembly, path));
            var full = Path.GetFullPath(path);
            var message = $"Saved {assembly.Name} to {full}";
            Output.Add(message, OutputLevel.Success);
            StatusMessage = message;
            return true;
        }
        catch (Exception ex)
        {
            var message = $"Save failed: {ex.Message}";
            Output.Add(message, OutputLevel.Error);
            StatusMessage = message;
            await _dialogs.ShowMessageAsync("Save Assembly As", message, isError: true);
            return false;
        }
        finally
        {
            SetBusy(false, "");
        }
    }

    public async Task<bool> SaveAssemblyWithOptionsAsync(LoadedAssembly? assembly, string? path, ModuleSaveOptions? options)
    {
        if (assembly is null || string.IsNullOrWhiteSpace(path))
            return false;
        SetBusy(true, $"Saving {assembly.Name}…");
        StatusMessage = $"Saving {assembly.Name} to {path}…";
        try
        {
            await Task.Run(() => _assemblyEditor.SaveAs(assembly, path, options));
            var full = Path.GetFullPath(path);
            var message = $"Saved {assembly.Name} to {full}";
            Output.Add(message, OutputLevel.Success);
            StatusMessage = message;
            return true;
        }
        catch (Exception ex)
        {
            var message = $"Save failed: {ex.Message}";
            Output.Add(message, OutputLevel.Error);
            StatusMessage = message;
            await _dialogs.ShowMessageAsync("Save Module", message, isError: true);
            return false;
        }
        finally
        {
            SetBusy(false, "");
        }
    }

    public sealed record SaveMultiModuleRequest(IReadOnlyList<LoadedAssembly> Assemblies);
    public event EventHandler<SaveMultiModuleRequest>? SaveMultiModuleDialogRequested;

    public IReadOnlyList<LoadedAssembly> GetDirtyAssemblies() =>
        Workspace.Assemblies.Where(a => a.IsDirty).ToList();

    public string SaveModuleMenuHeader => GetDirtyAssemblies().Count > 1 ? "Save _Modules…" : "Save _Module…";
    public AsyncRelayCommand SaveModulesCommand => SaveModuleCommand;

    private Task SaveModuleDialogAsync()
    {
        var dirty = GetDirtyAssemblies();
        if (dirty.Count > 1 && SaveMultiModuleDialogRequested is not null)
        {
            SaveMultiModuleDialogRequested.Invoke(this, new SaveMultiModuleRequest(dirty));
            return Task.CompletedTask;
        }
        if (CurrentAssembly is null)
            return Task.CompletedTask;
        if (SaveModuleDialogRequested is not null)
            SaveModuleDialogRequested.Invoke(this, EventArgs.Empty);
        else
            return SaveAssemblyAsDialogAsync();
        return Task.CompletedTask;
    }

    public async Task<CodeDocumentViewModel?> OpenAssemblyIlEditorAsync(LoadedAssembly? assembly = null)
    {
        assembly ??= CurrentAssembly;
        if (assembly is null)
            return null;
        var key = $"{assembly.Id}|editable-il";
        if (_documentKeys.TryGetValue(key, out var existing))
        {
            if (existing.IsEditableIl && existing.IsModified)
            {
                var discard = await _dialogs.ConfirmAsync("Edit IL", "Discard unsaved IL changes and reload the IL from the assembly?");
                if (!discard)
                {
                    ActivateDocument(existing);
                    return existing;
                }
            }
            CloseDocument(existing);
        }

        SetBusy(true, $"Disassembling {assembly.Name}…");
        StatusMessage = $"Disassembling {assembly.Name} to editable IL…";
        try
        {
            var (result, highlighted) = await Task.Run(() =>
            {
                var r = Workspace.Decompiler.DecompileAssembly(assembly, DecompilerLanguage.IL);
                var h = HighlightedDocument.Create(r.Text, CodeLanguage.IL);
                return (r, h);
            });
            var title = $"{assembly.ModuleName}.il";
            var doc = new CodeDocumentViewModel(
                assembly, null, 0, CodeDocumentKind.IL, title, "DisassemblyWindow", highlighted, result.Elapsed, result.Error,
                $"Editable IL — {assembly.Path} (AsmEditor)")
            {
                IsEditableIl = true,
            };
            AddDocument(doc, key);
            ActivateDocument(doc);
            if (result.Error is not null)
            {
                Output.Add($"Disassembly error for {assembly.Name}: {result.Error}", OutputLevel.Error);
                StatusMessage = $"Disassembly error: {result.Error}";
            }
            else
            {
                Output.Add($"Opened editable IL for {assembly.Name} ({doc.LineCount:N0} lines). Use Save IL (Ctrl+S) to assemble and apply changes.", OutputLevel.Info);
                StatusMessage = $"Editable IL opened — {doc.LineCount:N0} lines. Edit, then Save IL (Ctrl+S).";
            }
            RaiseCommandStates();
            return doc;
        }
        catch (Exception ex)
        {
            Output.Add($"Could not open editable IL: {ex.Message}", OutputLevel.Error);
            StatusMessage = $"Could not open editable IL: {ex.Message}";
            return null;
        }
        finally
        {
            SetBusy(false, "");
        }
    }

    public async Task<bool> SaveAssemblyIlAsync()
    {
        var doc = ActiveDocument;
        if (doc is not { IsEditableIl: true } || !doc.IsModified)
            return false;
        var ext = _extensionHost.Get<IAsmEditorExtension>();
        if (ext?.ILAssembly is null)
        {
            var message = "The AsmEditor extension (IL assembler) is not loaded.";
            Output.Add(message, OutputLevel.Error);
            StatusMessage = message;
            return false;
        }

        var assembly = doc.Assembly;
        var originalPath = assembly.Path;
        var source = doc.EditableText;
        var backupPath = originalPath + ".bak";
        SetBusy(true, $"Assembling IL for {assembly.Name}…");
        StatusMessage = "Assembling IL with Microsoft ILAsm 11…";
        string? stagedFile = null;
        try
        {
            var outputDirectory = Path.GetDirectoryName(originalPath) ?? Directory.GetCurrentDirectory();
            var tempOutput = Path.Combine(outputDirectory, $".{Path.GetFileNameWithoutExtension(originalPath)}.{Guid.NewGuid():N}.new{(assembly.IsExe ? ".exe" : ".dll")}");
            var result = await Task.Run(() => ext.ILAssembly.AssembleAsync(source, tempOutput, dll: !assembly.IsExe));
            foreach (var line in result.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries).Take(12))
                Output.Add($"ilasm: {line.TrimEnd()}", result.Success ? OutputLevel.Info : OutputLevel.Warning);
            if (!result.Success || !File.Exists(tempOutput))
            {
                if (File.Exists(tempOutput))
                    File.Delete(tempOutput);
                var error = result.Error ?? "IL assembly failed.";
                Output.Add($"IL assembly failed: {error}", OutputLevel.Error);
                StatusMessage = $"IL assembly failed: {error}";
                await _dialogs.ShowMessageAsync("Edit IL", "IL assembly failed:\n\n" + error, isError: true);
                return false;
            }
            stagedFile = tempOutput;
            if (assembly.IsDirty || true)
                File.Copy(originalPath, backupPath, overwrite: true);
            try
            {
                File.Move(stagedFile, originalPath, overwrite: true);
            }
            catch (IOException)
            {
                File.Copy(stagedFile, originalPath, overwrite: true);
                File.Delete(stagedFile);
            }
            stagedFile = null;

            var reloaded = await ReloadAssemblyAsync(assembly);
            if (!reloaded)
            {
                // Restore the pre-edit binary so the user never loses a working assembly.
                if (File.Exists(backupPath))
                    File.Copy(backupPath, originalPath, overwrite: true);
                var message = $"Assembled IL could not be loaded. Restored backup from {backupPath}.";
                Output.Add(message, OutputLevel.Error);
                StatusMessage = message;
                await _dialogs.ShowMessageAsync("Edit IL", message, isError: true);
                return false;
            }
            var newAssembly = Workspace.FindByPath(originalPath);
            var okMessage = $"Assembled and applied IL to {Path.GetFileName(originalPath)} ({result.Elapsed.TotalMilliseconds:0} ms). Backup: {Path.GetFileName(backupPath)}";
            Output.Add(okMessage, OutputLevel.Success);
            StatusMessage = okMessage;
            if (newAssembly is not null)
                Explorer.SelectNode(newAssembly.Tree);
            return true;
        }
        catch (Exception ex)
        {
            if (stagedFile is not null && File.Exists(stagedFile))
            {
                try { File.Delete(stagedFile); } catch { }
            }
            var message = $"Save IL failed: {ex.Message}";
            Output.Add(message, OutputLevel.Error);
            StatusMessage = message;
            await _dialogs.ShowMessageAsync("Edit IL", message, isError: true);
            return false;
        }
        finally
        {
            SetBusy(false, "");
            RaiseCommandStates();
        }
    }

    public sealed record CodeEditRequest(LoadedAssembly Assembly, int TypeToken, int? MemberToken, bool IsAddType, string Namespace, string? SuggestedName, bool AddMembersOnly = false, NewTypeOptions? NewTypeOptions = null, int MemberLineOffset = 0, bool EditAssembly = false);

    public event EventHandler<CodeEditRequest>? CodeEditRequested;

    public sealed record AddTypeDialogRequest(LoadedAssembly Assembly, string DefaultNamespace, IReadOnlyList<string> Namespaces, string? SuggestedName);

    public event EventHandler<AddTypeDialogRequest>? AddTypeDialogRequested;

    /// <summary>Opens the Edit Code window for a new type described by the Add Type dialog.</summary>
    public void OpenAddTypeEditor(LoadedAssembly assembly, NewTypeOptions options)
    {
        if (options is null)
            return;
        var ns = options.Namespace ?? "";
        CodeEditRequested?.Invoke(this, new CodeEditRequest(assembly, 0, null, true, ns, options.Name, NewTypeOptions: options));
    }

    public AsyncRelayCommand EditClassCSharpCommand { get; private set; } = null!;
    public AsyncRelayCommand EditMethodCSharpCommand { get; private set; } = null!;
    public AsyncRelayCommand AddClassMembersCSharpCommand { get; private set; } = null!;
    public AsyncRelayCommand AddClassCSharpCommand { get; private set; } = null!;
    public RelayCommand OpenDebuggerCommand { get; private set; } = null!;

    private static bool IsPotentialMemberToken(int token) =>
        (token >> 24) is 0x04 or 0x06 or 0x14 or 0x17; // Field, Method, Event, Property

    /// <summary>
    /// Member node covering <paramref name="line"/> in a decompiled document, or null. Whole-type
    /// documents store the type node, so the enclosing member comes from the token-line map
    /// (with the revealed member as a fallback only when token lines are unavailable).
    /// </summary>
    internal static AssemblyTreeNode? ResolveDocumentMemberNodeAtLine(CodeDocumentViewModel? doc, int line)
    {
        if (doc is null || doc.IsEditableIl || doc.Kind is CodeDocumentKind.Metadata or CodeDocumentKind.Hex)
            return null;
        AssemblyTreeNode? ResolveTokenNode(int token)
        {
            if (!IsPotentialMemberToken(token))
                return null;
            var resolved = doc.Assembly.FindNodeByToken(token)
                ?? AssemblyTreeLookup.FindNodeByToken(doc.Assembly, token);
            return resolved is { Kind: AssemblyNodeKind.Method or AssemblyNodeKind.Property or AssemblyNodeKind.Event or AssemblyNodeKind.Field }
                ? resolved
                : null;
        }
        bool hasTokenLines = doc.TokenLines is { Count: > 0 };
        if (hasTokenLines)
        {
            int bestLine = -1;
            List<int>? tokensAtBest = null;
            foreach (var (token, tokenLine) in doc.TokenLines!)
            {
                if (tokenLine <= 0 || tokenLine > line || !IsPotentialMemberToken(token))
                    continue;
                if (tokenLine > bestLine)
                {
                    bestLine = tokenLine;
                    tokensAtBest = new List<int> { token };
                }
                else if (tokenLine == bestLine)
                {
                    tokensAtBest!.Add(token);
                }
            }
            if (tokensAtBest is not null)
            {
                AssemblyTreeNode? best = null;
                foreach (var token in tokensAtBest)
                {
                    if (ResolveTokenNode(token) is not { } member)
                        continue;
                    // Accessors share their property/event declaration line; prefer the
                    // declaring property/event over the compiler/accessor method node.
                    if (best is null || (best.Kind == AssemblyNodeKind.Method && member.Kind != AssemblyNodeKind.Method))
                        best = member;
                }
                if (best is not null)
                    return best;
            }
        }
        if (!hasTokenLines && ResolveTokenNode(doc.RevealToken) is { } revealed)
            return revealed;
        return doc.Node is { Kind: AssemblyNodeKind.Method or AssemblyNodeKind.Property or AssemblyNodeKind.Event or AssemblyNodeKind.Field }
            ? doc.Node
            : null;
    }

    private static bool TryGetDocumentTypeToken(CodeDocumentViewModel? doc, out int typeToken)
    {
        typeToken = 0;
        var node = doc?.Node;
        if (node is null)
            return false;
        if (node.Kind == AssemblyNodeKind.Type)
        {
            typeToken = node.Token;
            return typeToken != 0;
        }
        if (node.MetadataObject is IMemberDef member && member.DeclaringType is { } declaring)
        {
            typeToken = (int)declaring.MDToken.Raw;
            return typeToken != 0;
        }
        return false;
    }

    internal AssemblyTreeNode? ResolveActiveDocumentMemberNode() =>
        ResolveDocumentMemberNodeAtLine(ActiveDocument, ActiveDocument?.CaretLine ?? 0);

    private (LoadedAssembly Assembly, AssemblyTreeNode Node, int TypeToken, int? MemberToken)? ResolveCodeEditTarget(bool requireMember)
    {
        AssemblyTreeNode? node;
        var selected = Explorer.SelectedNode is { IsPlaceholder: false } sv && sv.Node.Token != 0 ? sv.Node : null;
        if (selected is { Kind: AssemblyNodeKind.Method or AssemblyNodeKind.Property or AssemblyNodeKind.Event or AssemblyNodeKind.Field })
        {
            node = selected;
        }
        else if (selected is { Kind: AssemblyNodeKind.Type })
        {
            // Only consult the active document's caret member when that document actually
            // shows the selected type; otherwise a stale tab from another type would win.
            var activeMember = TryGetDocumentTypeToken(ActiveDocument, out int activeTypeToken) && activeTypeToken == selected.Token
                ? ResolveActiveDocumentMemberNode()
                : null;
            node = activeMember ?? selected;
        }
        else
        {
            node = ResolveActiveDocumentMemberNode() ?? selected;
            if (node is null && ActiveDocument?.Node is { Token: not 0 } activeNode)
                node = activeNode;
        }
        if (node is null)
            return null;
        if (node.Kind is not (AssemblyNodeKind.Type or AssemblyNodeKind.Method or AssemblyNodeKind.Property or AssemblyNodeKind.Event or AssemblyNodeKind.Field))
            return null;
        if (node.Kind == AssemblyNodeKind.Type)
        {
            if (requireMember)
                return null;
            return (node.Assembly, node, node.Token, null);
        }
        TypeDef? declaring = node.MetadataObject switch
        {
            TypeDef type => type,
            IMemberDef member => member.DeclaringType,
            _ => null,
        };
        if (declaring is null)
            return null;
        return (node.Assembly, node, (int)declaring.MDToken.Raw, node.Token);
    }

    /// <summary>Line offset from a member's declaration line to a 1-based source line in the document.</summary>
    internal static int GetMemberSourceLineOffset(CodeDocumentViewModel? doc, int memberToken, int sourceLine)
    {
        if (doc is null || memberToken == 0 || sourceLine <= 0)
            return 0;
        int? memberLine = doc.GetTokenLine(memberToken)
            ?? DecompiledMemberLocator.FindDeclarationLine(doc.Text, doc.Assembly, memberToken, doc.Language ?? DecompilerLanguage.CSharp);
        return memberLine is > 0 ? Math.Max(0, sourceLine - memberLine.Value) : 0;
    }

    /// <summary>
    /// Opens the C# editor for a specific tree node (used by code/document context menus).
    /// <paramref name="methodContext"/> = true opens the partial Edit Method skeleton for the
    /// selected member; false opens the full declaring class for types and members alike.
    /// <paramref name="memberLineOffset"/> places the caret that many lines below the member
    /// declaration (code context menu clicks); Edit Class ignores it.
    /// </summary>
    public bool RequestCodeEdit(AssemblyTreeNode? node, bool methodContext, int memberLineOffset = 0)
    {
        if (node is null || node.Token == 0)
            return false;
        if (node.Kind == AssemblyNodeKind.Type)
        {
            if (methodContext)
                return false;
            CodeEditRequested?.Invoke(this, new CodeEditRequest(node.Assembly, node.Token, null, false, "", null));
            return true;
        }
        if (node.Kind is AssemblyNodeKind.Method or AssemblyNodeKind.Property or AssemblyNodeKind.Event or AssemblyNodeKind.Field)
        {
            TypeDef? declaring = node.MetadataObject switch
            {
                TypeDef type => type,
                IMemberDef member => member.DeclaringType,
                _ => null,
            };
            if (declaring is null)
                return false;
            var memberToken = methodContext ? (int?)node.Token : null;
            int lineOffset = methodContext ? Math.Max(0, memberLineOffset) : 0;
            CodeEditRequested?.Invoke(this, new CodeEditRequest(node.Assembly, (int)declaring.MDToken.Raw, memberToken, false, "", null, MemberLineOffset: lineOffset));
            return true;
        }
        return false;
    }

    /// <summary>Opens the Add Class Members skeleton for the selected type or member's declaring type.</summary>
    public bool RequestAddClassMembers(AssemblyTreeNode? node)
    {
        if (node is null || node.Token == 0)
            return false;
        int typeToken;
        if (node.Kind == AssemblyNodeKind.Type)
            typeToken = node.Token;
        else if (node.Kind is AssemblyNodeKind.Method or AssemblyNodeKind.Property or AssemblyNodeKind.Event or AssemblyNodeKind.Field)
        {
            TypeDef? declaring = node.MetadataObject switch
            {
                TypeDef type => type,
                IMemberDef member => member.DeclaringType,
                _ => null,
            };
            if (declaring is null)
                return false;
            typeToken = (int)declaring.MDToken.Raw;
        }
        else
            return false;
        CodeEditRequested?.Invoke(this, new CodeEditRequest(node.Assembly, typeToken, null, false, "", null, AddMembersOnly: true));
        return true;
    }

    private Task EditClassCSharpAsync()
    {
        var target = ResolveCodeEditTarget(requireMember: false);
        if (target is null)
        {
            StatusMessage = "Select a type or member in Assembly Explorer to edit its C# code.";
            return Task.CompletedTask;
        }
        CodeEditRequested?.Invoke(this, new CodeEditRequest(target.Value.Assembly, target.Value.TypeToken, null, false, "", null));
        return Task.CompletedTask;
    }

    private Task EditMethodCSharpAsync()
    {
        var target = ResolveCodeEditTarget(requireMember: true);
        if (target is null)
        {
            StatusMessage = "Select a method, property, field or event to edit its declaring type in C#.";
            return Task.CompletedTask;
        }
        int lineOffset = 0;
        var doc = ActiveDocument;
        if (target.Value.MemberToken is { } memberToken && doc is not null &&
            doc.Kind == CodeDocumentKind.CSharp && !doc.IsEditableIl &&
            ResolveActiveDocumentMemberNode() is { } activeMember && activeMember.Token == memberToken)
        {
            lineOffset = GetMemberSourceLineOffset(doc, memberToken, doc.CaretLine);
        }
        CodeEditRequested?.Invoke(this, new CodeEditRequest(target.Value.Assembly, target.Value.TypeToken, target.Value.MemberToken, false, "", null, MemberLineOffset: lineOffset));
        return Task.CompletedTask;
    }

    private Task AddClassMembersCSharpAsync()
    {
        var target = ResolveCodeEditTarget(requireMember: false);
        if (target is null)
        {
            StatusMessage = "Select a type or member in Assembly Explorer to add members to its class.";
            return Task.CompletedTask;
        }
        CodeEditRequested?.Invoke(this, new CodeEditRequest(target.Value.Assembly, target.Value.TypeToken, null, false, "", null, AddMembersOnly: true));
        return Task.CompletedTask;
    }

    private Task AddClassCSharpAsync()
    {
        var assembly = CurrentAssembly;
        if (assembly is null)
        {
            StatusMessage = "Open an assembly before adding a class.";
            return Task.CompletedTask;
        }
        var ns = "";
        var target = ResolveCodeEditTarget(requireMember: false);
        if (target is not null)
        {
            var obj = target.Value.Node.MetadataObject;
            if (obj is TypeDef td)
                ns = td.Namespace?.String ?? "";
            else if (obj is IMemberDef md)
                ns = md.DeclaringType?.Namespace?.String ?? "";
        }
        else if (Explorer.SelectedNode is { IsPlaceholder: false } selected && selected.Node.Kind == AssemblyNodeKind.Namespace)
        {
            ns = selected.Node.FullName ?? "";
        }

        if (AddTypeDialogRequested is not null)
        {
            var namespaces = new List<string>();
            try
            {
                foreach (var type in assembly.Module.GetTypes())
                {
                    var typeNs = type.Namespace?.String ?? "";
                    if (typeNs.Length > 0 && !namespaces.Contains(typeNs, StringComparer.Ordinal))
                        namespaces.Add(typeNs);
                }
            }
            catch
            {
                // Namespace suggestions are best-effort.
            }
            if (ns.Length > 0 && !namespaces.Contains(ns, StringComparer.Ordinal))
                namespaces.Add(ns);
            AddTypeDialogRequested.Invoke(this, new AddTypeDialogRequest(assembly, ns, namespaces, ""));
            return Task.CompletedTask;
        }

        CodeEditRequested?.Invoke(this, new CodeEditRequest(assembly, 0, null, true, ns, ""));
        return Task.CompletedTask;
    }

    /// <summary>Ctrl+click navigation: jump to the definition of the symbol at a 0-based position.</summary>
    public async Task<bool> NavigateToSymbolAsync(CodeDocumentViewModel doc, int lineIndex, int columnIndex, bool newTab = true)
    {
        var contextNode = doc.Node ?? (doc.EntityToken != 0 ? doc.Assembly.FindNodeByToken(doc.EntityToken) : null);
        var others = Workspace.Assemblies.Where(a => !ReferenceEquals(a, doc.Assembly)).ToList();
        var assembly = doc.Assembly;
        var textSnapshot = doc.Text;
        StatusMessage = "Resolving symbol…";
        SymbolNavigationTarget? target;
        try
        {
            target = await Task.Run(() => _symbolNavigator.Resolve(assembly, contextNode, textSnapshot, lineIndex, columnIndex, others));
        }
        catch (Exception ex)
        {
            StatusMessage = $"Go to definition failed: {ex.Message}";
            return false;
        }
        if (target is null)
        {
            StatusMessage = "No definition found for the symbol under the cursor.";
            return false;
        }
        if (target.SameDocument && target.CaretLine > 0)
        {
            doc.RequestCaretMove(target.CaretLine, target.CaretColumn > 0 ? target.CaretColumn : 1);
            StatusMessage = $"Go to definition: {target.DisplayName ?? "local/parameter"} (line {target.CaretLine})";
            return true;
        }

        var resolvedAssembly = target.Assembly;
        var resolvedNode = target.Node;
        if (resolvedNode is null && !string.IsNullOrWhiteSpace(target.RuntimeAssemblyPath))
        {
            var runtimePath = target.RuntimeAssemblyPath!;
            try
            {
                var loaded = Workspace.FindByPath(runtimePath);
                if (loaded is null)
                {
                    StatusMessage = $"Loading {Path.GetFileName(runtimePath)}…";
                    var token = target.TargetToken;
                    var runtimeLoadOptions = CreateAssemblyLoadOptions();
                    var loadResult = await Task.Run(() =>
                    {
                        var runtimeAssembly = Workspace.LoadAssembly(runtimePath, runtimeLoadOptions);
                        var node = token != 0
                            ? runtimeAssembly.FindNodeByTokenIncludingHidden(token) ?? runtimeAssembly.FindNodeByToken(token)
                            : null;
                        return (runtimeAssembly, node);
                    });
                    loaded = loadResult.runtimeAssembly;
                    resolvedNode = loadResult.node;
                    if (Explorer.Roots.All(r => !ReferenceEquals(r.Node.Assembly, loaded)))
                        Explorer.AddAssembly(loaded, expandRoot: false);
                }
                else if (target.TargetToken != 0)
                {
                    var token = target.TargetToken;
                    resolvedNode = await Task.Run(() =>
                        loaded.FindNodeByTokenIncludingHidden(token) ?? loaded.FindNodeByToken(token));
                }
                resolvedAssembly = loaded;
            }
            catch (Exception ex)
            {
                StatusMessage = $"Go to definition failed: {ex.Message}";
                return false;
            }
        }
        if (resolvedAssembly is null || resolvedNode is null)
        {
            StatusMessage = "No definition found for the symbol under the cursor.";
            return false;
        }
        if (resolvedNode is not null)
        {
            var language = doc.Language ?? SelectedLanguage;
            int revealTokenOverride = resolvedNode.Kind != AssemblyNodeKind.Type && target.TargetToken != 0
                ? target.TargetToken
                : 0;
            var opened = await OpenEntityAsync(resolvedAssembly, resolvedNode, language, recordHistory: true,
                forceNewTab: newTab, revealTokenOverride: revealTokenOverride);
            if (opened is null)
                return false;
            StatusMessage = $"Go to definition: {target.DisplayName ?? resolvedNode.DisplayName}";
            return true;
        }
        StatusMessage = "No definition found for the symbol under the cursor.";
        return false;
    }

    /// <summary>Called by the Edit Code window after C# changes were merged into the in-memory assembly.</summary>
    public Task HandleCodeEditAppliedAsync(LoadedAssembly assembly, int? typeToken = null)
    {
        ClearMetadataHistory(assembly);
        CloseDocumentsForAssembly(assembly);
        ClearAllNavigationHistories();
        AssemblyTreeNode? node = typeToken is { } token ? assembly.FindNodeByToken(token) : null;
        Explorer.ReplaceAssembly(assembly, node);
        var message = $"Applied C# changes to {assembly.Name}. Save the assembly (File → Save Assembly As…, Ctrl+Shift+S) to persist them.";
        Output.Add(message, OutputLevel.Success);
        StatusMessage = message;
        OnPropertyChanged(nameof(CurrentAssembly));
        RaiseCommandStates();
        return Task.CompletedTask;
    }

    // ---------------------------------------------------------------------
    // Module conversion, merge, multi-module and Edit Assembly Attributes (C#)
    // ---------------------------------------------------------------------

    private LoadedAssembly? ResolveConversionAssembly() =>
        (Explorer.SelectedNode is { IsPlaceholder: false } vm ? vm.Node.Assembly : null)
        ?? ActiveDocument?.Assembly ?? CurrentAssembly;

    private bool CanConvertNetModuleToAssembly()
    {
        var assembly = ResolveConversionAssembly();
        return assembly is not null && assembly.Assembly is null && assembly.Modules.Count == 1;
    }

    private bool CanConvertAssemblyToNetModule()
    {
        var assembly = ResolveConversionAssembly();
        return assembly is not null && assembly.Assembly is not null && assembly.Modules.Count == 1;
    }

    public Task<MetadataEditResult> ConvertNetModuleToAssemblyAsync(LoadedAssembly? assembly = null)
    {
        assembly ??= ResolveConversionAssembly();
        if (assembly is null)
            return Task.FromResult(MetadataEditResult.Fail("No module is selected."));
        var before = CaptureMetadataBefore(assembly);
        var selection = DescribeNode(assembly.Tree);
        var result = _metadataEditor.ConvertNetModuleToAssembly(assembly);
        if (!result.Success)
        {
            Output.Add($"Convert to assembly failed: {result.Error}", OutputLevel.Error);
            StatusMessage = $"Convert to assembly failed: {result.Error}";
            return Task.FromResult(result);
        }
        CompleteMetadataEdit(assembly, result, before, $"Converted netmodule '{assembly.ModuleName}' to an assembly", selection);
        return Task.FromResult(result);
    }

    private Task ConvertNetModuleToAssemblyAsync() => ConvertNetModuleToAssemblyAsync(null);

    public Task<MetadataEditResult> ConvertAssemblyToNetModuleAsync(LoadedAssembly? assembly = null)
    {
        assembly ??= ResolveConversionAssembly();
        if (assembly is null)
            return Task.FromResult(MetadataEditResult.Fail("No assembly is selected."));
        var before = CaptureMetadataBefore(assembly);
        var selection = DescribeNode(assembly.Tree);
        var result = _metadataEditor.ConvertAssemblyToNetModule(assembly);
        if (!result.Success)
        {
            Output.Add($"Convert to netmodule failed: {result.Error}", OutputLevel.Error);
            StatusMessage = $"Convert to netmodule failed: {result.Error}";
            return Task.FromResult(result);
        }
        CompleteMetadataEdit(assembly, result, before, $"Converted assembly '{assembly.Assembly?.Name}' to a netmodule", selection);
        return Task.FromResult(result);
    }

    private Task ConvertAssemblyToNetModuleAsync() => ConvertAssemblyToNetModuleAsync(null);

    public async Task<MetadataEditResult> MergeWithAssemblyAsync(LoadedAssembly? targetAssembly, byte[] sourceModuleBytes)
    {
        targetAssembly ??= ResolveConversionAssembly();
        if (targetAssembly is null)
            return MetadataEditResult.Fail("No assembly is selected.");
        var before = CaptureMetadataBefore(targetAssembly);
        var selection = DescribeNode(targetAssembly.Tree);
        var result = _metadataEditor.MergeWithAssembly(targetAssembly, sourceModuleBytes);
        if (!result.Success)
        {
            Output.Add($"Merge failed: {result.Error}", OutputLevel.Error);
            StatusMessage = $"Merge failed: {result.Error}";
            return result;
        }
        CompleteMetadataEdit(targetAssembly, result, before, result.FullName ?? "Merged with assembly", selection);
        return result;
    }

    public async Task<MetadataEditResult> MergeWithAssemblyAsync(LoadedAssembly? targetAssembly, string sourcePath)
    {
        if (string.IsNullOrWhiteSpace(sourcePath) || !File.Exists(sourcePath))
            return MetadataEditResult.Fail($"Merge source file not found: {sourcePath}");
        return await MergeWithAssemblyAsync(targetAssembly, await File.ReadAllBytesAsync(sourcePath));
    }

    private async Task MergeWithAssemblyAsync()
    {
        var target = ResolveConversionAssembly();
        if (target is null)
            return;
        string[]? files;
        try { files = await _dialogs.PickFilesAsync("Merge with Assembly"); }
        catch (Exception ex)
        {
            StatusMessage = $"Merge failed: {ex.Message}";
            return;
        }
        if (files is null || files.Length == 0)
            return;
        var result = await MergeWithAssemblyAsync(target, files[0]);
        if (!result.Success)
            await _dialogs.ShowMessageAsync("Merge with Assembly", result.Error ?? "Merge failed.", isError: true);
    }

    private Task EditAssemblyAttributesCodeAsync()
    {
        var assembly = ResolveMetadataAssembly();
        if (assembly is null)
        {
            StatusMessage = "Open an assembly before editing its assembly attributes.";
            return Task.CompletedTask;
        }
        CodeEditRequested?.Invoke(this, new CodeEditRequest(assembly, 0, null, false, "", null, EditAssembly: true));
        return Task.CompletedTask;
    }

    public Task<MetadataEditResult> AddNewNetModuleToAssemblyAsync(LoadedAssembly? assembly, string name, Guid mvid, ClrVersion clrVersion = ClrVersion.DefaultVersion)
    {
        assembly ??= ResolveMetadataAssembly();
        if (assembly is null)
            return Task.FromResult(MetadataEditResult.Fail("No assembly is selected."));
        var before = CaptureMetadataBefore(assembly);
        var selection = DescribeNode(assembly.Tree);
        var result = _metadataEditor.AddNewNetModuleToAssembly(assembly, name, mvid, clrVersion);
        if (!result.Success)
        {
            Output.Add($"Add netmodule failed: {result.Error}", OutputLevel.Error);
            StatusMessage = $"Add netmodule failed: {result.Error}";
            return Task.FromResult(result);
        }
        CompleteMetadataEdit(assembly, result, before, $"Added netmodule '{name}' to assembly '{assembly.Name}'", selection);
        return Task.FromResult(result);
    }

    private async Task AddNewNetModuleToAssemblyAsync()
    {
        var assembly = ResolveMetadataAssembly();
        if (assembly?.Assembly is null)
        {
            StatusMessage = "Select an assembly before adding a netmodule.";
            return;
        }
        var name = await _dialogs.PromptAsync("Add New NetModule", "NetModule name:", "NewModule.netmodule", "Simple name");
        if (string.IsNullOrWhiteSpace(name))
            return;
        if (!name!.EndsWith(".netmodule", StringComparison.OrdinalIgnoreCase))
            name += ".netmodule";
        await AddNewNetModuleToAssemblyAsync(assembly, name.Trim(), Guid.NewGuid());
    }

    public Task<MetadataEditResult> AddExistingNetModuleToAssemblyAsync(LoadedAssembly? assembly, string netModulePath)
    {
        assembly ??= ResolveMetadataAssembly();
        if (assembly is null)
            return Task.FromResult(MetadataEditResult.Fail("No assembly is selected."));
        var before = CaptureMetadataBefore(assembly);
        var selection = DescribeNode(assembly.Tree);
        var result = _metadataEditor.AddExistingNetModuleToAssembly(assembly, netModulePath);
        if (!result.Success)
        {
            Output.Add($"Add existing netmodule failed: {result.Error}", OutputLevel.Error);
            StatusMessage = $"Add existing netmodule failed: {result.Error}";
            return Task.FromResult(result);
        }
        CompleteMetadataEdit(assembly, result, before, $"Added netmodule '{Path.GetFileName(netModulePath)}' to assembly '{assembly.Name}'", selection);
        return Task.FromResult(result);
    }

    private async Task AddExistingNetModuleToAssemblyAsync()
    {
        var assembly = ResolveMetadataAssembly();
        if (assembly?.Assembly is null)
        {
            StatusMessage = "Select an assembly before adding a netmodule.";
            return;
        }
        string[]? files;
        try { files = await _dialogs.PickFilesAsync("Add Existing NetModule"); }
        catch (Exception ex)
        {
            StatusMessage = $"Add existing netmodule failed: {ex.Message}";
            return;
        }
        if (files is null || files.Length == 0)
            return;
        var result = await AddExistingNetModuleToAssemblyAsync(assembly, files[0]);
        if (!result.Success)
            await _dialogs.ShowMessageAsync("Add Existing NetModule", result.Error ?? "Add netmodule failed.", isError: true);
    }

    private AssemblyTreeNode? ResolveRemovableNetModuleNode()
    {
        var node = ResolveMetadataNode();
        if (node is not { Kind: AssemblyNodeKind.Folder, Category: AssemblyNodeCategory.Module })
            return null;
        if (node.MetadataObject is not ModuleDef module || ReferenceEquals(module, node.Assembly.Module))
            return null;
        return node;
    }

    public Task<MetadataEditResult> RemoveNetModuleFromAssemblyAsync(LoadedAssembly? assembly, string moduleName)
    {
        assembly ??= ResolveMetadataAssembly();
        if (assembly is null)
            return Task.FromResult(MetadataEditResult.Fail("No assembly is selected."));
        var before = CaptureMetadataBefore(assembly);
        var selection = DescribeNode(assembly.Tree);
        var result = _metadataEditor.RemoveNetModuleFromAssembly(assembly, moduleName);
        if (!result.Success)
        {
            Output.Add($"Remove netmodule failed: {result.Error}", OutputLevel.Error);
            StatusMessage = $"Remove netmodule failed: {result.Error}";
            return Task.FromResult(result);
        }
        CompleteMetadataEdit(assembly, result, before, $"Removed netmodule '{moduleName}' from assembly '{assembly.Name}'", selection);
        return Task.FromResult(result);
    }

    private async Task RemoveSelectedNetModuleFromAssemblyAsync()
    {
        var node = ResolveRemovableNetModuleNode();
        if (node?.MetadataObject is not ModuleDef module)
            return;
        var assembly = node.Assembly;
        if (!await _dialogs.ConfirmAsync("Remove NetModule", $"Remove netmodule '{module.Name}' from assembly '{assembly.Name}'?"))
            return;
        await RemoveNetModuleFromAssemblyAsync(assembly, module.Name?.String ?? node.Name);
    }

    // ---------------------------------------------------------------------
    // Metadata editing (AsmEditor dialogs, commands, undo/redo)
    // ---------------------------------------------------------------------

    private readonly MetadataEditor _metadataEditor = new();
    private readonly Dictionary<LoadedAssembly, MetadataHistory> _metadataHistories = new();

    private sealed class MetadataHistoryEntry
    {
        public required byte[] BeforeBytes { get; init; }
        public required byte[] AfterBytes { get; init; }
        public required bool BeforeHadInMemoryEdits { get; init; }
        public required bool BeforeWasDirty { get; init; }
        public MetadataEditor.AssemblySnapshot? BeforeSnapshot { get; init; }
        public MetadataEditor.AssemblySnapshot? AfterSnapshot { get; init; }
        public required string Description { get; init; }
        public NodeSelection? BeforeSelection { get; init; }
        public NodeSelection? AfterSelection { get; init; }
    }

    private sealed class MetadataHistory
    {
        public List<MetadataHistoryEntry> Undo { get; } = new();
        public List<MetadataHistoryEntry> Redo { get; } = new();
    }

    private sealed record MetadataBeforeState(byte[] Bytes, bool HadInMemoryEdits, bool WasDirty, MetadataEditor.AssemblySnapshot Snapshot);

    private sealed record NodeSelection(AssemblyNodeKind Kind, int Token, string? FullName, string? Name);

    private enum MetadataEntityKind
    {
        Type,
        Method,
        Field,
        Property,
        Event,
        Resource,
    }

    private enum MetadataMemberKind
    {
        Method,
        Field,
        Property,
        Event,
    }

    public sealed record MetadataDialogRequest(LoadedAssembly Assembly, MetadataEditorViewModel ViewModel);
    public event EventHandler<MetadataDialogRequest>? MetadataDialogRequested;

    /// <summary>The metadata dialog view model most recently requested by a command.</summary>
    public MetadataEditorViewModel? ActiveMetadataViewModel { get; private set; }

    public AsyncRelayCommand CreateTypeCommand { get; private set; } = null!;
    public AsyncRelayCommand CreateNestedTypeCommand { get; private set; } = null!;
    public AsyncRelayCommand EditTypeCommand { get; private set; } = null!;
    public AsyncRelayCommand DeleteTypeCommand { get; private set; } = null!;
    public AsyncRelayCommand DuplicateTypeCommand { get; private set; } = null!;
    public AsyncRelayCommand CreateMethodCommand { get; private set; } = null!;
    public AsyncRelayCommand EditMethodMetadataCommand { get; private set; } = null!;
    public AsyncRelayCommand DeleteMethodCommand { get; private set; } = null!;
    public AsyncRelayCommand DuplicateMethodCommand { get; private set; } = null!;
    public AsyncRelayCommand CreateFieldCommand { get; private set; } = null!;
    public AsyncRelayCommand EditFieldCommand { get; private set; } = null!;
    public AsyncRelayCommand DeleteFieldCommand { get; private set; } = null!;
    public AsyncRelayCommand DuplicateFieldCommand { get; private set; } = null!;
    public AsyncRelayCommand CreatePropertyCommand { get; private set; } = null!;
    public AsyncRelayCommand EditPropertyCommand { get; private set; } = null!;
    public AsyncRelayCommand DeletePropertyCommand { get; private set; } = null!;
    public AsyncRelayCommand DuplicatePropertyCommand { get; private set; } = null!;
    public AsyncRelayCommand CreateEventCommand { get; private set; } = null!;
    public AsyncRelayCommand EditEventCommand { get; private set; } = null!;
    public AsyncRelayCommand DeleteEventCommand { get; private set; } = null!;
    public AsyncRelayCommand DuplicateEventCommand { get; private set; } = null!;
    public AsyncRelayCommand EditAssemblyCommand { get; private set; } = null!;
    public AsyncRelayCommand EditModuleCommand { get; private set; } = null!;
    public AsyncRelayCommand CreateFileResourceCommand { get; private set; } = null!;
    public AsyncRelayCommand CreateEmbeddedResourceCommand { get; private set; } = null!;
    public AsyncRelayCommand CreateAssemblyLinkedResourceCommand { get; private set; } = null!;
    public AsyncRelayCommand CreateFileLinkedResourceCommand { get; private set; } = null!;
    public AsyncRelayCommand EditResourceCommand { get; private set; } = null!;
    public AsyncRelayCommand DeleteResourceCommand { get; private set; } = null!;
    public AsyncRelayCommand RenameNamespaceCommand { get; private set; } = null!;
    public AsyncRelayCommand MoveNamespaceTypesToEmptyCommand { get; private set; } = null!;
    public AsyncRelayCommand DeleteNamespaceCommand { get; private set; } = null!;
    public RelayCommand UndoMetadataEditCommand { get; private set; } = null!;
    public RelayCommand RedoMetadataEditCommand { get; private set; } = null!;
    public AsyncRelayCommand ConvertNetModuleToAssemblyCommand { get; private set; } = null!;
    public AsyncRelayCommand ConvertAssemblyToNetModuleCommand { get; private set; } = null!;
    public AsyncRelayCommand MergeWithAssemblyCommand { get; private set; } = null!;
    public AsyncRelayCommand EditAssemblyAttributesCodeCommand { get; private set; } = null!;
    public AsyncRelayCommand AddNewNetModuleToAssemblyCommand { get; private set; } = null!;
    public AsyncRelayCommand AddExistingNetModuleToAssemblyCommand { get; private set; } = null!;
    public AsyncRelayCommand RemoveNetModuleFromAssemblyCommand { get; private set; } = null!;

    public MetadataEditor MetadataEditor => _metadataEditor;

    private void InitializeMetadataEditingCommands()
    {
        CreateTypeCommand = new AsyncRelayCommand(CreateTypeAsync, () => ResolveMetadataAssembly() is not null);
        CreateNestedTypeCommand = new AsyncRelayCommand(CreateNestedTypeAsync, () => ResolveTypeOwnerNode() is { } n && TypeNodeAllowed(n));
        EditTypeCommand = new AsyncRelayCommand(EditTypeAsync, () => ResolveTypeNode() is not null);
        DeleteTypeCommand = new AsyncRelayCommand(() => DeleteMetadataNodeAsync(MetadataEntityKind.Type), () => ResolveTypeNode() is not null);
        DuplicateTypeCommand = new AsyncRelayCommand(DuplicateTypeAsync, () => ResolveTypeNode() is not null);
        CreateMethodCommand = new AsyncRelayCommand(() => CreateMemberAsync(MetadataMemberKind.Method), () => ResolveTypeOwnerNode() is { } n && TypeNodeAllowed(n));
        EditMethodMetadataCommand = new AsyncRelayCommand(() => EditMemberAsync(MetadataMemberKind.Method), () => ResolveMemberNode(MetadataMemberKind.Method) is not null);
        DeleteMethodCommand = new AsyncRelayCommand(() => DeleteMetadataNodeAsync(MetadataEntityKind.Method), () => ResolveMemberNode(MetadataMemberKind.Method) is not null);
        DuplicateMethodCommand = new AsyncRelayCommand(() => DuplicateMemberAsync(MetadataMemberKind.Method), () => ResolveMemberNode(MetadataMemberKind.Method) is not null);
        CreateFieldCommand = new AsyncRelayCommand(() => CreateMemberAsync(MetadataMemberKind.Field), () => ResolveTypeOwnerNode() is { } n && TypeNodeAllowed(n));
        EditFieldCommand = new AsyncRelayCommand(() => EditMemberAsync(MetadataMemberKind.Field), () => ResolveMemberNode(MetadataMemberKind.Field) is not null);
        DeleteFieldCommand = new AsyncRelayCommand(() => DeleteMetadataNodeAsync(MetadataEntityKind.Field), () => ResolveMemberNode(MetadataMemberKind.Field) is not null);
        DuplicateFieldCommand = new AsyncRelayCommand(() => DuplicateMemberAsync(MetadataMemberKind.Field), () => ResolveMemberNode(MetadataMemberKind.Field) is not null);
        CreatePropertyCommand = new AsyncRelayCommand(() => CreateMemberAsync(MetadataMemberKind.Property), () => ResolveTypeOwnerNode() is { } n && TypeNodeAllowed(n));
        EditPropertyCommand = new AsyncRelayCommand(() => EditMemberAsync(MetadataMemberKind.Property), () => ResolveMemberNode(MetadataMemberKind.Property) is not null);
        DeletePropertyCommand = new AsyncRelayCommand(() => DeleteMetadataNodeAsync(MetadataEntityKind.Property), () => ResolveMemberNode(MetadataMemberKind.Property) is not null);
        DuplicatePropertyCommand = new AsyncRelayCommand(() => DuplicateMemberAsync(MetadataMemberKind.Property), () => ResolveMemberNode(MetadataMemberKind.Property) is not null);
        CreateEventCommand = new AsyncRelayCommand(() => CreateMemberAsync(MetadataMemberKind.Event), () => ResolveTypeOwnerNode() is { } n && TypeNodeAllowed(n));
        EditEventCommand = new AsyncRelayCommand(() => EditMemberAsync(MetadataMemberKind.Event), () => ResolveMemberNode(MetadataMemberKind.Event) is not null);
        DeleteEventCommand = new AsyncRelayCommand(() => DeleteMetadataNodeAsync(MetadataEntityKind.Event), () => ResolveMemberNode(MetadataMemberKind.Event) is not null);
        DuplicateEventCommand = new AsyncRelayCommand(() => DuplicateMemberAsync(MetadataMemberKind.Event), () => ResolveMemberNode(MetadataMemberKind.Event) is not null);
        EditAssemblyCommand = new AsyncRelayCommand(EditAssemblyAsync, () => ResolveMetadataAssembly() is not null);
        EditModuleCommand = new AsyncRelayCommand(EditModuleAsync, () => ResolveMetadataAssembly() is not null);
        CreateFileResourceCommand = new AsyncRelayCommand(CreateFileResourcesAsync, () => ResolveMetadataAssembly() is not null);
        CreateEmbeddedResourceCommand = new AsyncRelayCommand(CreateEmbeddedResourceAsync, () => ResolveMetadataAssembly() is not null);
        CreateAssemblyLinkedResourceCommand = new AsyncRelayCommand(CreateAssemblyLinkedResourceAsync, () => ResolveMetadataAssembly() is not null);
        CreateFileLinkedResourceCommand = new AsyncRelayCommand(CreateFileLinkedResourceAsync, () => ResolveMetadataAssembly() is not null);
        EditResourceCommand = new AsyncRelayCommand(EditResourceAsync, () => ResolveResourceNode() is not null);
        DeleteResourceCommand = new AsyncRelayCommand(() => DeleteMetadataNodeAsync(MetadataEntityKind.Resource), () => ResolveResourceNode() is not null);
        RenameNamespaceCommand = new AsyncRelayCommand(RenameNamespaceAsync, () => ResolveNamespaceNode() is not null);
        MoveNamespaceTypesToEmptyCommand = new AsyncRelayCommand(MoveNamespaceTypesToEmptyAsync, () => CanMoveNamespaceTypesToEmpty());
        DeleteNamespaceCommand = new AsyncRelayCommand(DeleteNamespaceAsync, () => ResolveNamespaceNode() is not null);
        UndoMetadataEditCommand = new RelayCommand(UndoMetadataEdit, () => CanUndoMetadataEdit());
        RedoMetadataEditCommand = new RelayCommand(RedoMetadataEdit, () => CanRedoMetadataEdit());
        ConvertNetModuleToAssemblyCommand = new AsyncRelayCommand(ConvertNetModuleToAssemblyAsync, () => CanConvertNetModuleToAssembly());
        ConvertAssemblyToNetModuleCommand = new AsyncRelayCommand(ConvertAssemblyToNetModuleAsync, () => CanConvertAssemblyToNetModule());
        MergeWithAssemblyCommand = new AsyncRelayCommand(MergeWithAssemblyAsync, () => ResolveMetadataAssembly() is not null);
        EditAssemblyAttributesCodeCommand = new AsyncRelayCommand(EditAssemblyAttributesCodeAsync, () => ResolveMetadataAssembly() is not null);
        AddNewNetModuleToAssemblyCommand = new AsyncRelayCommand(AddNewNetModuleToAssemblyAsync, () => ResolveMetadataAssembly() is { Assembly: not null });
        AddExistingNetModuleToAssemblyCommand = new AsyncRelayCommand(AddExistingNetModuleToAssemblyAsync, () => ResolveMetadataAssembly() is { Assembly: not null });
        RemoveNetModuleFromAssemblyCommand = new AsyncRelayCommand(RemoveSelectedNetModuleFromAssemblyAsync, () => ResolveRemovableNetModuleNode() is not null);
        InitializeIlEditingCommands();
    }

    // ---------------------------------------------------------------------
    // Per-method IL editing (IL Instructions dialog, stub replacement, IL bytes)
    // ---------------------------------------------------------------------

    /// <summary>Request to open the IL Instructions dialog; carries the pre-edit snapshot for undo.</summary>
    public sealed record IlInstructionsDialogRequest(
        LoadedAssembly Assembly,
        int MethodToken,
        string MethodDisplay,
        byte[] BeforeBytes,
        bool BeforeHadInMemoryEdits,
        bool BeforeWasDirty,
        AssemblyNodeKind? SelectionKind,
        int SelectionToken,
        string? SelectionFullName,
        string? SelectionName,
        int LineOffset = 0,
        MetadataEditor.AssemblySnapshot? BeforeSnapshot = null);

    public event EventHandler<IlInstructionsDialogRequest>? IlInstructionsDialogRequested;

    public AsyncRelayCommand EditIlInstructionsCommand { get; private set; } = null!;
    public AsyncRelayCommand ReplaceMethodBodyWithStubCommand { get; private set; } = null!;

    private void InitializeIlEditingCommands()
    {
        EditIlInstructionsCommand = new AsyncRelayCommand(EditIlInstructionsAsync, () => ResolveMethodBodyNode() is not null);
        ReplaceMethodBodyWithStubCommand = new AsyncRelayCommand(() => ReplaceMethodBodyWithStubAsync(IlStubKind.Default), () => ResolveMethodBodyNode() is not null);
    }

    private AssemblyTreeNode? ResolveMethodBodyNode()
    {
        var node = ResolveMetadataNode();
        if (node is { Kind: AssemblyNodeKind.Method } && node.MetadataObject is MethodDef &&
            MethodBodyCommands.CanEditMethodBody(node.Assembly, node.Token))
            return node;
        var member = ResolveActiveDocumentMemberNode();
        return member is { Kind: AssemblyNodeKind.Method } && member.MetadataObject is MethodDef &&
            MethodBodyCommands.CanEditMethodBody(member.Assembly, member.Token)
            ? member
            : null;
    }

    /// <summary>Opens the IL Instructions dialog for a method node (used by context menus and automation).</summary>
    public bool RequestIlInstructions(AssemblyTreeNode? node, int lineOffset = 0)
    {
        if (node is null || node.Kind != AssemblyNodeKind.Method || node.MetadataObject is not MethodDef)
            return false;
        if (!MethodBodyCommands.CanEditMethodBody(node.Assembly, node.Token))
            return false;
        if (IlInstructionsDialogRequested is null)
        {
            StatusMessage = "IL Instructions dialog host is not attached.";
            return false;
        }
        var before = CaptureMetadataBefore(node.Assembly);
        var selection = DescribeNode(node);
        var request = new IlInstructionsDialogRequest(
            node.Assembly,
            node.Token,
            node.DisplayName,
            before.Bytes,
            before.HadInMemoryEdits,
            before.WasDirty,
            selection?.Kind,
            selection?.Token ?? 0,
            selection?.FullName,
            selection?.Name,
            Math.Max(0, lineOffset),
            before.Snapshot);
        IlInstructionsDialogRequested.Invoke(this, request);
        return true;
    }

    private Task EditIlInstructionsAsync()
    {
        var node = ResolveMethodBodyNode();
        if (node is null)
        {
            StatusMessage = "Select a method with a CIL body in Assembly Explorer to edit its IL instructions.";
            return Task.CompletedTask;
        }
        RequestIlInstructions(node);
        return Task.CompletedTask;
    }

    /// <summary>Called by the IL Instructions dialog host after the body was applied to the live module.</summary>
    public Task CompleteIlBodyEditAsync(IlInstructionsDialogRequest request, IlEditResult result)
    {
        if (!result.Success)
        {
            var error = result.Error ?? "IL edit failed.";
            Output.Add($"Edit IL instructions failed: {error}", OutputLevel.Error);
            StatusMessage = $"Edit IL instructions failed: {error}";
            return Task.CompletedTask;
        }
        var assembly = request.Assembly;
        var beforeSnapshot = request.BeforeSnapshot ?? new MetadataEditor.AssemblySnapshot(
            new[] { request.BeforeBytes }, new[] { assembly.Path }, request.BeforeHadInMemoryEdits, request.BeforeWasDirty);
        var before = new MetadataBeforeState(request.BeforeBytes, request.BeforeHadInMemoryEdits, request.BeforeWasDirty, beforeSnapshot);
        NodeSelection? selection = request.SelectionKind is { } kind
            ? new NodeSelection(kind, request.SelectionToken, request.SelectionFullName, request.SelectionName)
            : null;
        var meta = new MetadataEditResult(true, null, result.MethodToken, result.MethodFullName, result.EditedBytes);
        CompleteMetadataEdit(assembly, meta, before, $"Edited IL body of {result.MethodFullName}", selection);
        return Task.CompletedTask;
    }

    /// <summary>Replaces the selected method body with a baseline-style CIL stub.</summary>
    public Task ReplaceMethodBodyWithStubAsync(IlStubKind kind = IlStubKind.Default) =>
        ReplaceMethodBodyWithStubAsync(ResolveMethodBodyNode(), kind);

    /// <summary>Replaces a specific method node's body with a baseline-style CIL stub.</summary>
    public Task ReplaceMethodBodyWithStubAsync(AssemblyTreeNode? node, IlStubKind kind = IlStubKind.Default)
    {
        if (node is null || node.Kind != AssemblyNodeKind.Method || node.MetadataObject is not MethodDef ||
            !MethodBodyCommands.CanEditMethodBody(node.Assembly, node.Token))
            node = null;
        if (node is null)
        {
            StatusMessage = "Select a method with a CIL body in Assembly Explorer to replace its body with a stub.";
            return Task.CompletedTask;
        }
        var assembly = node.Assembly;
        var before = CaptureMetadataBefore(assembly);
        var selection = DescribeNode(node);
        var display = node.DisplayName;
        var result = MethodBodyCommands.ReplaceMethodBodyWithStub(assembly, node.Token, kind);
        if (!result.Success)
        {
            var error = result.Error ?? "Stub replacement failed.";
            Output.Add($"Replace method body failed: {error}", OutputLevel.Error);
            StatusMessage = $"Replace method body failed: {error}";
            return Task.CompletedTask;
        }
        var meta = new MetadataEditResult(true, null, result.MethodToken, result.MethodFullName, result.EditedBytes);
        CompleteMetadataEdit(assembly, meta, before, $"Replaced method body of {display} with {kind} stub", selection);
        return Task.CompletedTask;
    }

    /// <summary>Returns the hex bytes of a method body for Copy IL Bytes, or null when unavailable.</summary>
    public string? TryGetIlBytesHex(AssemblyTreeNode? node)
    {
        if (node is null || node.Kind != AssemblyNodeKind.Method || node.MetadataObject is not MethodDef)
            return null;
        if (!MethodBodyCommands.CanEditMethodBody(node.Assembly, node.Token))
            return null;
        return MethodBodyCommands.CopyILBytesHex(node.Assembly, node.Token);
    }

    public void NotifyMetadataDialogClosed(MetadataEditorViewModel viewModel)
    {
        if (ReferenceEquals(ActiveMetadataViewModel, viewModel))
            ActiveMetadataViewModel = null;
    }

    private AssemblyTreeNode? ResolveMetadataNode()
    {
        if (Explorer.SelectedNode is { IsPlaceholder: false } vm)
            return vm.Node;
        return ActiveDocument?.Node;
    }

    private AssemblyTreeNode? ResolveTypeNode()
    {
        var node = ResolveMetadataNode();
        if (node is null || node.Kind != AssemblyNodeKind.Type || node.MetadataObject is not TypeDef td)
            return null;
        return td.IsGlobalModuleType ? null : node;
    }

    private static bool TypeNodeAllowed(AssemblyTreeNode node) =>
        node.MetadataObject is TypeDef td && !td.IsGlobalModuleType;

    private AssemblyTreeNode? ResolveTypeOwnerNode()
    {
        var node = ResolveMetadataNode();
        if (node is null)
            return null;
        if (node.Kind == AssemblyNodeKind.Type && node.MetadataObject is TypeDef && TypeNodeAllowed(node))
            return node;
        TypeDef? declaring = node.MetadataObject switch
        {
            IMemberDef member => member.DeclaringType,
            _ => null,
        };
        if (declaring is null || declaring.IsGlobalModuleType)
            return null;
        return node.Assembly.FindNodeByToken((int)declaring.MDToken.Raw);
    }

    private AssemblyTreeNode? ResolveMemberNode(MetadataMemberKind kind)
    {
        var node = ResolveMetadataNode();
        if (node is null)
            return null;
        var expected = kind switch
        {
            MetadataMemberKind.Method => AssemblyNodeKind.Method,
            MetadataMemberKind.Field => AssemblyNodeKind.Field,
            MetadataMemberKind.Property => AssemblyNodeKind.Property,
            MetadataMemberKind.Event => AssemblyNodeKind.Event,
            _ => AssemblyNodeKind.Type,
        };
        return node.Kind == expected ? node : null;
    }

    private LoadedAssembly? ResolveMetadataAssembly() => ResolveMetadataNode()?.Assembly ?? ActiveDocument?.Assembly ?? CurrentAssembly;

    private static string ResolveNamespaceForCreate(AssemblyTreeNode? node)
    {
        if (node is null)
            return "";
        if (node.Kind == AssemblyNodeKind.Namespace)
            return node.FullName ?? "";
        return node.MetadataObject switch
        {
            TypeDef td => td.Namespace?.String ?? "",
            IMemberDef member => member.DeclaringType?.Namespace?.String ?? "",
            _ => "",
        };
    }

    private void RequestMetadataDialog(MetadataEditorViewModel vm, LoadedAssembly assembly)
    {
        ActiveMetadataViewModel = vm;
        if (MetadataDialogRequested is null)
        {
            StatusMessage = $"{vm.Title}: metadata dialog host is not attached.";
            return;
        }
        MetadataDialogRequested.Invoke(this, new MetadataDialogRequest(assembly, vm));
    }

    /// <summary>Returns the node used by Alt+Enter/Del shortcuts (tree selection first, then active document node).</summary>
    public AssemblyTreeNode? ResolveMetadataShortcutNode() => ResolveMetadataNode();

    /// <summary>Opens the matching Edit metadata dialog for a specific tree/document node (Alt+Enter).</summary>
    public bool RequestEditMetadataForNode(AssemblyTreeNode? node)
    {
        if (node is null)
            return false;
        var assembly = node.Assembly;
        MetadataEditorViewModel? vm = null;
        switch (node.Kind)
        {
        case AssemblyNodeKind.Type when node.MetadataObject is TypeDef td && !td.IsGlobalModuleType:
            vm = MetadataEditorViewModel.ForEditType(assembly, node.Token, node.Module);
            break;
        case AssemblyNodeKind.Method:
            vm = MetadataEditorViewModel.ForEditMethod(assembly, node.Token, node.Module);
            break;
        case AssemblyNodeKind.Field:
            vm = MetadataEditorViewModel.ForEditField(assembly, node.Token, node.Module);
            break;
        case AssemblyNodeKind.Property:
            vm = MetadataEditorViewModel.ForEditProperty(assembly, node.Token, node.Module);
            break;
        case AssemblyNodeKind.Event:
            vm = MetadataEditorViewModel.ForEditEvent(assembly, node.Token, node.Module);
            break;
        case AssemblyNodeKind.Assembly:
            if (assembly.Assembly is null)
                return false;
            vm = MetadataEditorViewModel.ForEditAssembly(assembly);
            break;
        case AssemblyNodeKind.Resource when node.MetadataObject is Resource resource:
            vm = MetadataEditorViewModel.ForEditResource(assembly, resource.Name?.String ?? node.Name, node.Module);
            break;
        case AssemblyNodeKind.Namespace:
            vm = MetadataEditorViewModel.ForEditNamespace(assembly, node.FullName ?? node.Name, node.Module);
            break;
        }
        if (vm is null)
            return false;
        RequestMetadataDialog(vm, assembly);
        return true;
    }

    /// <summary>Deletes a specific tree/document node using the baseline confirmation rules (Del shortcut).</summary>
    public async Task<bool> DeleteMetadataNodeForNodeAsync(AssemblyTreeNode? node)
    {
        if (node is null)
            return false;
        switch (node.Kind)
        {
        case AssemblyNodeKind.Type:
            if (node.MetadataObject is not TypeDef td || td.IsGlobalModuleType)
                return false;
            await DeleteMetadataNodeCoreAsync(MetadataEntityKind.Type, node);
            return true;
        case AssemblyNodeKind.Method:
            await DeleteMetadataNodeCoreAsync(MetadataEntityKind.Method, node);
            return true;
        case AssemblyNodeKind.Field:
            await DeleteMetadataNodeCoreAsync(MetadataEntityKind.Field, node);
            return true;
        case AssemblyNodeKind.Property:
            await DeleteMetadataNodeCoreAsync(MetadataEntityKind.Property, node);
            return true;
        case AssemblyNodeKind.Event:
            await DeleteMetadataNodeCoreAsync(MetadataEntityKind.Event, node);
            return true;
        case AssemblyNodeKind.Resource when node.MetadataObject is Resource:
            await DeleteMetadataNodeCoreAsync(MetadataEntityKind.Resource, node);
            return true;
        case AssemblyNodeKind.Namespace:
            await DeleteNamespaceCoreAsync(node);
            return true;
        default:
            return false;
        }
    }

    private AssemblyTreeNode? ResolveResourceNode()
    {
        var node = ResolveMetadataNode();
        if (node is { Kind: AssemblyNodeKind.Resource, MetadataObject: Resource })
            return node;
        return null;
    }

    private AssemblyTreeNode? ResolveNamespaceNode()
    {
        var node = ResolveMetadataNode();
        return node is { Kind: AssemblyNodeKind.Namespace } ? node : null;
    }

    private bool CanMoveNamespaceTypesToEmpty()
    {
        var node = ResolveNamespaceNode();
        if (node is null || string.IsNullOrEmpty(node.FullName ?? node.Name))
            return false;
        var ns = node.FullName ?? "";
        return node.Assembly.Module.Types.Any(t => t.DeclaringType is null && (t.Namespace?.String ?? "") == "") ||
            node.Assembly.Module.Types.Any(t => t.DeclaringType is null && (t.Namespace?.String ?? "") == ns);
    }

    private Task EditModuleAsync()
    {
        var assembly = ResolveMetadataAssembly();
        if (assembly is null)
        {
            StatusMessage = "Open an assembly before editing its module metadata.";
            return Task.CompletedTask;
        }
        RequestMetadataDialog(MetadataEditorViewModel.ForEditModule(assembly, ResolveMetadataNode()?.Module), assembly);
        return Task.CompletedTask;
    }

    private async Task CreateFileResourcesAsync()
    {
        var assembly = ResolveMetadataAssembly();
        if (assembly is null)
            return;
        var files = await _dialogs.PickFilesAsync("Create File Resource");
        if (files is null || files.Length == 0)
            return;
        foreach (var file in files)
        {
            byte[] data;
            string name;
            try
            {
                data = File.ReadAllBytes(file);
                name = Path.GetFileName(file);
            }
            catch (Exception ex)
            {
                await _dialogs.ShowMessageAsync("Create File Resource", $"Error reading files: {ex.Message}", isError: true);
                return;
            }
            var before = CaptureMetadataBefore(assembly);
            var result = _metadataEditor.CreateResource(assembly, new ResourceOptions
            {
                Kind = MetadataResourceKind.Embedded,
                Name = name,
                Attributes = ManifestResourceAttributes.Public,
                Data = data,
            }, ResolveMetadataNode()?.Module);
            if (!result.Success)
            {
                var error = result.Error ?? "Create Resource failed.";
                Output.Add($"Create File Resource failed: {error}", OutputLevel.Error);
                StatusMessage = $"Create File Resource failed: {error}";
                await _dialogs.ShowMessageAsync("Create File Resource", error, isError: true);
                return;
            }
            CompleteMetadataEdit(assembly, result, before, $"Created resource '{name}'", null);
        }
    }

    private Task CreateEmbeddedResourceAsync()
    {
        var assembly = ResolveMetadataAssembly();
        if (assembly is null)
            return Task.CompletedTask;
        RequestMetadataDialog(MetadataEditorViewModel.ForCreateResource(assembly, MetadataResourceKind.Embedded, ResolveMetadataNode()?.Module), assembly);
        return Task.CompletedTask;
    }

    private Task CreateAssemblyLinkedResourceAsync()
    {
        var assembly = ResolveMetadataAssembly();
        if (assembly is null)
            return Task.CompletedTask;
        RequestMetadataDialog(MetadataEditorViewModel.ForCreateResource(assembly, MetadataResourceKind.AssemblyLinked, ResolveMetadataNode()?.Module), assembly);
        return Task.CompletedTask;
    }

    private Task CreateFileLinkedResourceAsync()
    {
        var assembly = ResolveMetadataAssembly();
        if (assembly is null)
            return Task.CompletedTask;
        RequestMetadataDialog(MetadataEditorViewModel.ForCreateResource(assembly, MetadataResourceKind.Linked, ResolveMetadataNode()?.Module), assembly);
        return Task.CompletedTask;
    }

    private Task EditResourceAsync()
    {
        var node = ResolveResourceNode();
        if (node is null || node.MetadataObject is not Resource resource)
        {
            StatusMessage = "Select a resource in Assembly Explorer to edit it.";
            return Task.CompletedTask;
        }
        RequestMetadataDialog(MetadataEditorViewModel.ForEditResource(node.Assembly, resource.Name?.String ?? node.Name, node.Module), node.Assembly);
        return Task.CompletedTask;
    }

    private Task RenameNamespaceAsync()
    {
        var node = ResolveNamespaceNode();
        if (node is null)
        {
            StatusMessage = "Select a namespace in Assembly Explorer to rename it.";
            return Task.CompletedTask;
        }
        RequestMetadataDialog(MetadataEditorViewModel.ForEditNamespace(node.Assembly, node.FullName ?? node.Name, node.Module), node.Assembly);
        return Task.CompletedTask;
    }

    private async Task MoveNamespaceTypesToEmptyAsync()
    {
        var node = ResolveNamespaceNode();
        if (node is null)
            return;
        var assembly = node.Assembly;
        var ns = node.FullName ?? node.Name;
        if (string.IsNullOrEmpty(ns))
            return;
        var before = CaptureMetadataBefore(assembly);
        var selection = DescribeNode(node);
        var result = _metadataEditor.MoveTypesToEmptyNamespace(assembly, ns, node.Module);
        if (!result.Success)
        {
            var error = result.Error ?? "Move types failed.";
            Output.Add($"Move Types failed: {error}", OutputLevel.Error);
            StatusMessage = $"Move Types failed: {error}";
            await _dialogs.ShowMessageAsync("Move Types to Empty Namespace", error, isError: true);
            return;
        }
        CompleteMetadataEdit(assembly, result, before, $"Moved types from '{ns}' to the global namespace", selection);
    }

    private async Task DeleteNamespaceAsync()
    {
        var node = ResolveNamespaceNode();
        if (node is null)
            return;
        await DeleteNamespaceCoreAsync(node);
    }

    private async Task DeleteNamespaceCoreAsync(AssemblyTreeNode node)
    {
        var assembly = node.Assembly;
        var ns = node.FullName ?? node.Name;
        var before = CaptureMetadataBefore(assembly);
        var selection = DescribeNode(node);
        var result = _metadataEditor.DeleteNamespace(assembly, ns, node.Module);
        if (!result.Success)
        {
            var error = result.Error ?? "Delete Namespace failed.";
            Output.Add($"Delete Namespace failed: {error}", OutputLevel.Error);
            StatusMessage = $"Delete Namespace failed: {error}";
            await _dialogs.ShowMessageAsync("Delete Namespace", error, isError: true);
            return;
        }
        CompleteMetadataEdit(assembly, result, before, $"Deleted namespace '{ns}'", selection);
    }

    private Task CreateTypeAsync()
    {
        var assembly = ResolveMetadataAssembly();
        if (assembly is null)
        {
            StatusMessage = "Open an assembly before creating a type.";
            return Task.CompletedTask;
        }
        var ns = ResolveNamespaceForCreate(ResolveMetadataNode());
        RequestMetadataDialog(MetadataEditorViewModel.ForCreateType(assembly, ns, ResolveMetadataNode()?.Module), assembly);
        return Task.CompletedTask;
    }

    private Task CreateNestedTypeAsync()
    {
        var owner = ResolveTypeOwnerNode();
        if (owner is null || !TypeNodeAllowed(owner))
        {
            StatusMessage = "Select a type (or one of its members) to create a nested type.";
            return Task.CompletedTask;
        }
        var vm = MetadataEditorViewModel.ForCreateNestedType(owner.Assembly, owner.Token, owner.Module);
        RequestMetadataDialog(vm, owner.Assembly);
        return Task.CompletedTask;
    }

    private Task EditTypeAsync()
    {
        var node = ResolveTypeNode();
        if (node is null)
        {
            StatusMessage = "Select a type in Assembly Explorer to edit its metadata.";
            return Task.CompletedTask;
        }
        var vm = MetadataEditorViewModel.ForEditType(node.Assembly, node.Token, node.Module);
        RequestMetadataDialog(vm, node.Assembly);
        return Task.CompletedTask;
    }

    private Task DuplicateTypeAsync()
    {
        var node = ResolveTypeNode();
        if (node is null)
        {
            StatusMessage = "Select a type in Assembly Explorer to duplicate it.";
            return Task.CompletedTask;
        }
        var vm = MetadataEditorViewModel.ForDuplicateType(node.Assembly, node.Token, node.Module);
        RequestMetadataDialog(vm, node.Assembly);
        return Task.CompletedTask;
    }

    private Task CreateMemberAsync(MetadataMemberKind kind)
    {
        var owner = ResolveTypeOwnerNode();
        if (owner is null || !TypeNodeAllowed(owner))
        {
            StatusMessage = $"Select a type to create a {kind.ToString().ToLowerInvariant()}.";
            return Task.CompletedTask;
        }
        var vm = kind switch
        {
            MetadataMemberKind.Method => MetadataEditorViewModel.ForCreateMethod(owner.Assembly, owner.Token, owner.Module),
            MetadataMemberKind.Field => MetadataEditorViewModel.ForCreateField(owner.Assembly, owner.Token, owner.Module),
            MetadataMemberKind.Property => MetadataEditorViewModel.ForCreateProperty(owner.Assembly, owner.Token, owner.Module),
            MetadataMemberKind.Event => MetadataEditorViewModel.ForCreateEvent(owner.Assembly, owner.Token, owner.Module),
            _ => throw new InvalidOperationException(),
        };
        RequestMetadataDialog(vm, owner.Assembly);
        return Task.CompletedTask;
    }

    private Task EditMemberAsync(MetadataMemberKind kind)
    {
        var node = ResolveMemberNode(kind);
        if (node is null)
        {
            StatusMessage = $"Select a {kind.ToString().ToLowerInvariant()} in Assembly Explorer to edit its metadata.";
            return Task.CompletedTask;
        }
        var vm = kind switch
        {
            MetadataMemberKind.Method => MetadataEditorViewModel.ForEditMethod(node.Assembly, node.Token, node.Module),
            MetadataMemberKind.Field => MetadataEditorViewModel.ForEditField(node.Assembly, node.Token, node.Module),
            MetadataMemberKind.Property => MetadataEditorViewModel.ForEditProperty(node.Assembly, node.Token, node.Module),
            MetadataMemberKind.Event => MetadataEditorViewModel.ForEditEvent(node.Assembly, node.Token, node.Module),
            _ => throw new InvalidOperationException(),
        };
        RequestMetadataDialog(vm, node.Assembly);
        return Task.CompletedTask;
    }

    private Task DuplicateMemberAsync(MetadataMemberKind kind)
    {
        var node = ResolveMemberNode(kind);
        if (node is null)
        {
            StatusMessage = $"Select a {kind.ToString().ToLowerInvariant()} in Assembly Explorer to duplicate it.";
            return Task.CompletedTask;
        }
        var vm = kind switch
        {
            MetadataMemberKind.Method => MetadataEditorViewModel.ForDuplicateMethod(node.Assembly, node.Token, node.Module),
            MetadataMemberKind.Field => MetadataEditorViewModel.ForDuplicateField(node.Assembly, node.Token, node.Module),
            MetadataMemberKind.Property => MetadataEditorViewModel.ForDuplicateProperty(node.Assembly, node.Token, node.Module),
            MetadataMemberKind.Event => MetadataEditorViewModel.ForDuplicateEvent(node.Assembly, node.Token, node.Module),
            _ => throw new InvalidOperationException(),
        };
        RequestMetadataDialog(vm, node.Assembly);
        return Task.CompletedTask;
    }

    private Task EditAssemblyAsync()
    {
        var assembly = ResolveMetadataAssembly();
        if (assembly is null)
        {
            StatusMessage = "Open an assembly before editing its manifest.";
            return Task.CompletedTask;
        }
        if (assembly.Assembly is null)
        {
            StatusMessage = "The loaded module has no assembly manifest.";
            return Task.CompletedTask;
        }
        RequestMetadataDialog(MetadataEditorViewModel.ForEditAssembly(assembly), assembly);
        return Task.CompletedTask;
    }

    /// <summary>Applies the metadata dialog model and integrates the commit with history and UI refresh.</summary>
    public Task<MetadataEditResult> ApplyMetadataDialogAsync(LoadedAssembly assembly, MetadataEditorViewModel viewModel)
    {
        var before = CaptureMetadataBefore(assembly);
        var beforeSelection = DescribeNode(ResolveMetadataNode());
        var result = viewModel.Apply(_metadataEditor);
        if (!result.Success)
        {
            var error = result.Error ?? "Metadata edit failed.";
            Output.Add($"{viewModel.Title} failed: {error}", OutputLevel.Error);
            StatusMessage = $"{viewModel.Title} failed: {error}";
            return Task.FromResult(result);
        }
        CompleteMetadataEdit(assembly, result, before, viewModel.Title, beforeSelection);
        return Task.FromResult(result);
    }

    private Task DeleteMetadataNodeAsync(MetadataEntityKind kind)
    {
        AssemblyTreeNode? node = kind switch
        {
            MetadataEntityKind.Type => ResolveTypeNode(),
            MetadataEntityKind.Method => ResolveMemberNode(MetadataMemberKind.Method),
            MetadataEntityKind.Field => ResolveMemberNode(MetadataMemberKind.Field),
            MetadataEntityKind.Property => ResolveMemberNode(MetadataMemberKind.Property),
            MetadataEntityKind.Event => ResolveMemberNode(MetadataMemberKind.Event),
            MetadataEntityKind.Resource => ResolveResourceNode(),
            _ => null,
        };
        if (node is null)
        {
            StatusMessage = $"Select a {kind.ToString().ToLowerInvariant()} to delete.";
            return Task.CompletedTask;
        }
        return DeleteMetadataNodeCoreAsync(kind, node);
    }

    private async Task DeleteMetadataNodeCoreAsync(MetadataEntityKind kind, AssemblyTreeNode node)
    {
        if (kind is MetadataEntityKind.Type or MetadataEntityKind.Method or MetadataEntityKind.Field)
        {
            var prompt = kind switch
            {
                MetadataEntityKind.Type => "There could be code in some assembly that references this type. Are you sure you want to delete the type?",
                MetadataEntityKind.Method => "There could be code in some assembly that references this method. Are you sure you want to delete the method?",
                _ => "There could be code in some assembly that references this field. Are you sure you want to delete the field?",
            };
            if (!await _dialogs.ConfirmAsync($"Delete {kind}", prompt))
            {
                StatusMessage = $"Delete {kind} canceled.";
                return;
            }
        }
        var assembly = node.Assembly;
        var before = CaptureMetadataBefore(assembly);
        var beforeSelection = DescribeNode(node);
        var oldName = node.DisplayName;
        var result = kind switch
        {
            MetadataEntityKind.Type => _metadataEditor.DeleteType(assembly, node.Token, node.Module),
            MetadataEntityKind.Method => _metadataEditor.DeleteMethod(assembly, node.Token, node.Module),
            MetadataEntityKind.Field => _metadataEditor.DeleteField(assembly, node.Token, node.Module),
            MetadataEntityKind.Property => _metadataEditor.DeleteProperty(assembly, node.Token, node.Module),
            MetadataEntityKind.Event => _metadataEditor.DeleteEvent(assembly, node.Token, node.Module),
            MetadataEntityKind.Resource when node.MetadataObject is Resource res =>
                _metadataEditor.DeleteResource(assembly, res.Name?.String ?? node.Name, node.Module),
            _ => MetadataEditResult.Fail("Unknown metadata entity."),
        };
        if (!result.Success)
        {
            var error = result.Error ?? "Delete failed.";
            Output.Add($"Delete {kind} failed: {error}", OutputLevel.Error);
            StatusMessage = $"Delete {kind} failed: {error}";
            await _dialogs.ShowMessageAsync($"Delete {kind}", error, isError: true);
            return;
        }
        CompleteMetadataEdit(assembly, result, before, $"Deleted {kind} '{oldName}'", beforeSelection);
    }

    private MetadataBeforeState CaptureMetadataBefore(LoadedAssembly assembly) =>
        new(MetadataEditor.CaptureSnapshot(assembly), assembly.HasInMemoryEdits, assembly.IsDirty,
            MetadataEditor.CaptureAssemblySnapshot(assembly));

    private void CompleteMetadataEdit(LoadedAssembly assembly, MetadataEditResult result, MetadataBeforeState before, string description, NodeSelection? beforeSelection)
    {
        var afterBytes = assembly.GetInMemoryModuleBytes() ?? MetadataEditor.CaptureSnapshot(assembly);
        var afterSnapshot = MetadataEditor.CaptureAssemblySnapshot(assembly);
        var resultNode = FindResultNode(assembly, result);
        CloseDocumentsForAssembly(assembly);
        ClearAllNavigationHistories();
        Explorer.ReplaceAssembly(assembly, resultNode);
        var afterSelection = DescribeNode(resultNode ?? (Explorer.SelectedNode is { IsPlaceholder: false } vm ? vm.Node : null));
        PushMetadataHistory(assembly, new MetadataHistoryEntry
        {
            BeforeBytes = before.Bytes,
            AfterBytes = afterBytes,
            BeforeHadInMemoryEdits = before.HadInMemoryEdits,
            BeforeWasDirty = before.WasDirty,
            BeforeSnapshot = before.Snapshot,
            AfterSnapshot = afterSnapshot,
            Description = description,
            BeforeSelection = beforeSelection,
            AfterSelection = afterSelection,
        });
        var message = $"{description} in {assembly.Name}. Save the assembly to persist the change.";
        Output.Add(message, OutputLevel.Success);
        StatusMessage = message;
        OnPropertyChanged(nameof(CurrentAssembly));
        UpdateWindowTitle();
        RaiseCommandStates();
    }

    private static AssemblyTreeNode? FindResultNode(LoadedAssembly assembly, MetadataEditResult result)
    {
        if (result.Token is { } token && token != 0)
        {
            var node = assembly.FindNodeByToken(token);
            if (node is not null)
                return node;
        }
        if (!string.IsNullOrEmpty(result.FullName))
        {
            var typeNode = assembly.FindTypeNode(result.FullName);
            if (typeNode is not null)
                return typeNode;
        }
        return assembly.Tree;
    }

    private static NodeSelection? DescribeNode(AssemblyTreeNode? node) =>
        node is null ? null : new NodeSelection(node.Kind, node.Token, node.FullName, node.Name);

    private static AssemblyTreeNode? FindSelectionNode(LoadedAssembly assembly, NodeSelection? selection)
    {
        if (selection is null)
            return assembly.Tree;
        if (selection.Token != 0)
        {
            var node = assembly.FindNodeByToken(selection.Token);
            if (node is not null && node.Kind == selection.Kind)
                return node;
        }
        if (!string.IsNullOrEmpty(selection.FullName))
        {
            var typeNode = assembly.FindTypeNode(selection.FullName);
            if (typeNode is not null && typeNode.Kind == selection.Kind)
                return typeNode;
        }
        return assembly.EnumerateAllNodes().FirstOrDefault(n =>
            n.Kind == selection.Kind &&
            (string.Equals(n.FullName, selection.FullName, StringComparison.Ordinal) ||
             string.Equals(n.Name, selection.Name, StringComparison.Ordinal))) ?? assembly.Tree;
    }

    private MetadataHistory GetMetadataHistory(LoadedAssembly assembly)
    {
        if (!_metadataHistories.TryGetValue(assembly, out var history))
        {
            history = new MetadataHistory();
            _metadataHistories[assembly] = history;
        }
        return history;
    }

    private void PushMetadataHistory(LoadedAssembly assembly, MetadataHistoryEntry entry)
    {
        var history = GetMetadataHistory(assembly);
        history.Undo.Add(entry);
        history.Redo.Clear();
        if (history.Undo.Count > 200)
            history.Undo.RemoveAt(0);
    }

    public void ClearMetadataHistory(LoadedAssembly assembly) => _metadataHistories.Remove(assembly);

    private bool CanUndoMetadataEdit()
    {
        var assembly = ResolveMetadataAssembly();
        return assembly is not null && _metadataHistories.TryGetValue(assembly, out var h) && h.Undo.Count > 0;
    }

    private bool CanRedoMetadataEdit()
    {
        var assembly = ResolveMetadataAssembly();
        return assembly is not null && _metadataHistories.TryGetValue(assembly, out var h) && h.Redo.Count > 0;
    }

    private void UndoMetadataEdit()
    {
        var assembly = ResolveMetadataAssembly();
        if (assembly is null || !_metadataHistories.TryGetValue(assembly, out var history) || history.Undo.Count == 0)
            return;
        var entry = history.Undo[^1];
        history.Undo.RemoveAt(history.Undo.Count - 1);
        history.Redo.Add(entry);
        if (entry.BeforeSnapshot is not null)
            RestoreMetadataHistoryState(assembly, entry.BeforeSnapshot, entry.BeforeSelection);
        else
            RestoreMetadataHistoryState(assembly, entry.BeforeBytes, entry.BeforeHadInMemoryEdits, entry.BeforeWasDirty, entry.BeforeSelection);
        var message = $"Undid: {entry.Description}";
        Output.Add(message, OutputLevel.Info);
        StatusMessage = message;
        RaiseCommandStates();
    }

    private void RedoMetadataEdit()
    {
        var assembly = ResolveMetadataAssembly();
        if (assembly is null || !_metadataHistories.TryGetValue(assembly, out var history) || history.Redo.Count == 0)
            return;
        var entry = history.Redo[^1];
        history.Redo.RemoveAt(history.Redo.Count - 1);
        history.Undo.Add(entry);
        if (entry.AfterSnapshot is not null)
            RestoreMetadataHistoryState(assembly, entry.AfterSnapshot, entry.AfterSelection);
        else
            RestoreMetadataHistoryState(assembly, entry.AfterBytes, hadInMemoryEdits: true, wasDirty: true, entry.AfterSelection);
        var message = $"Redid: {entry.Description}";
        Output.Add(message, OutputLevel.Info);
        StatusMessage = message;
        RaiseCommandStates();
    }

    private void RestoreMetadataHistoryState(LoadedAssembly assembly, MetadataEditor.AssemblySnapshot snapshot, NodeSelection? selection)
    {
        MetadataEditor.RestoreAssemblySnapshot(assembly, snapshot);
        CloseDocumentsForAssembly(assembly);
        ClearAllNavigationHistories();
        var node = FindSelectionNode(assembly, selection);
        Explorer.ReplaceAssembly(assembly, node);
        OnPropertyChanged(nameof(CurrentAssembly));
        UpdateWindowTitle();
        RaiseCommandStates();
    }

    private void RestoreMetadataHistoryState(LoadedAssembly assembly, byte[] bytes, bool hadInMemoryEdits, bool wasDirty, NodeSelection? selection)
    {
        MetadataEditor.RestoreSnapshot(assembly, bytes, hadInMemoryEdits, wasDirty);
        CloseDocumentsForAssembly(assembly);
        ClearAllNavigationHistories();
        var node = FindSelectionNode(assembly, selection);
        Explorer.ReplaceAssembly(assembly, node);
        OnPropertyChanged(nameof(CurrentAssembly));
        UpdateWindowTitle();
        RaiseCommandStates();
    }

    // ---------------------------------------------------------------------
    // Output window helpers (DnSpy panel parity)
    // ---------------------------------------------------------------------

    private void SyncOutputOptionsToSettings()
    {
        OnPropertyChanged(nameof(OutputEffectiveFontSize));
        if (_applyingSettings)
            return;
        var settings = _settingsService.Current;
        settings.OutputShowTimestamps = Output.ShowTimestamps;
        settings.OutputTimestampFormat = Output.TimestampFormat;
        settings.OutputWordWrap = Output.WordWrap;
        settings.OutputShowLineNumbers = Output.ShowLineNumbers;
        settings.OutputHighlightCurrentLine = Output.HighlightCurrentLine;
        settings.OutputShowVirtualSpace = Output.ShowVirtualSpace;
        settings.OutputFilterText = Output.FilterText;
        settings.OutputTabSize = Output.TabSize;
        settings.OutputIndentationSize = Output.IndentationSize;
        settings.OutputConvertTabsToSpaces = Output.ConvertTabsToSpaces;
        settings.OutputHorizontalScrollBar = Output.HorizontalScrollBar;
        settings.OutputVerticalScrollBar = Output.VerticalScrollBar;
        settings.OutputHighlightReferences = Output.HighlightReferences;
        settings.OutputHighlightRelatedKeywords = Output.HighlightRelatedKeywords;
        settings.OutputBraceMatching = Output.BraceMatching;
        settings.OutputLineSeparators = Output.LineSeparators;
        settings.OutputShowBlockStructure = Output.ShowBlockStructure;
        settings.OutputBlockStructureLineKind = Output.BlockStructureLineKind;
        settings.OutputCompressEmptyOrWhitespaceLines = Output.CompressEmptyOrWhitespaceLines;
        settings.OutputCompressNonLetterLines = Output.CompressNonLetterLines;
        settings.OutputMinimumLineSpacing = Output.MinimumLineSpacing;
        settings.OutputSelectionMargin = Output.SelectionMargin;
        settings.OutputGlyphMargin = Output.GlyphMargin;
        settings.OutputMouseWheelZoom = Output.MouseWheelZoom;
        settings.OutputShowZoomControl = Output.ShowZoomControl;
        settings.OutputWordWrapVisualGlyphs = Output.WordWrapVisualGlyphs;
        settings.OutputDisplayUrlsAsHyperlinks = Output.DisplayUrlsAsHyperlinks;
        settings.OutputCutOrCopyBlankLineIfNoSelection = Output.CutOrCopyBlankLineIfNoSelection;
        settings.OutputForceClearTypeIfNeeded = Output.ForceClearTypeIfNeeded;
        settings.OutputZoom = Output.Zoom;
    }

    public async Task SaveOutputAsync()
    {
        var extension = ".txt";
        var path = await _dialogs.PickSaveFileAsync("Save Output", "Output.txt", extension);
        if (string.IsNullOrWhiteSpace(path))
            return;
        try
        {
            await File.WriteAllTextAsync(path, Output.GetSelectedSourceText());
            Output.Add($"Saved output ({Output.SelectedSource}) to {path}", OutputLevel.Success);
            StatusMessage = $"Saved output to {path}";
        }
        catch (Exception ex)
        {
            await _dialogs.ShowMessageAsync("Save Output", $"Failed to save '{path}': {ex.Message}", isError: true);
            StatusMessage = $"Save output failed: {ex.Message}";
        }
    }

    public async Task CopyOutputAsync(IReadOnlyList<OutputEntry>? entries = null)
    {
        string text;
        if (entries is { Count: > 0 })
            text = Output.FormatEntries(entries);
        else
            text = Output.GetSelectedSourceText();
        if (string.IsNullOrEmpty(text))
            return;
        await CopyTextToClipboardAsync(text);
        StatusMessage = "Copied output to the clipboard.";
    }

    // ---------------------------------------------------------------------
    // Interactive scripting (C# / VB REPL) — DnSpy.Extension.Scripting
    // ---------------------------------------------------------------------

    private readonly ReplHistory _replHistory = new();
    private readonly List<string> _replExtraReferences = new();
    private readonly Dictionary<string, IScriptingSession> _replSessions = new(StringComparer.OrdinalIgnoreCase);
    private string? _replHistorySearchText;
    private string _replLanguage = "C#";
    private bool _replFirstRunAnnounced;
    private CancellationTokenSource? _replRunCts;

    public ReplHistory ReplHistory => _replHistory;
    public ObservableCollection<ReplOutputLine> ScriptOutputLines { get; } = new();

    public string ReplLanguage
    {
        get => _replLanguage;
        set
        {
            var normalized = string.Equals(value, "VB", StringComparison.OrdinalIgnoreCase) ||
                             string.Equals(value, "Visual Basic", StringComparison.OrdinalIgnoreCase) ||
                             string.Equals(value, "VisualBasic", StringComparison.OrdinalIgnoreCase)
                ? "VB"
                : "C#";
            if (!SetProperty(ref _replLanguage, normalized))
                return;
            OnPropertyChanged(nameof(ReplLanguageIndex));
            OnPropertyChanged(nameof(IsVisualBasicRepl));
            ApplyReplLanguageSettings(normalized);
            ScriptStatus = normalized == "VB" ? "Visual Basic Interactive — type code and press Run (Ctrl+Enter)." : "C# Interactive — type code and press Run (Ctrl+Enter).";
        }
    }

    public int ReplLanguageIndex
    {
        get => string.Equals(_replLanguage, "VB", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
        set => SetReplLanguage(value == 1 ? "VB" : "C#");
    }

    public bool IsVisualBasicRepl => string.Equals(_replLanguage, "VB", StringComparison.OrdinalIgnoreCase);

    public void SetReplLanguage(string? language)
    {
        var normalized = string.Equals(language, "VB", StringComparison.OrdinalIgnoreCase) ||
                         string.Equals(language, "Visual Basic", StringComparison.OrdinalIgnoreCase) ||
                         string.Equals(language, "VisualBasic", StringComparison.OrdinalIgnoreCase)
            ? "VB"
            : "C#";
        var changed = !string.Equals(_replLanguage, normalized, StringComparison.Ordinal);
        if (changed)
            ReplLanguage = normalized;
        _settingsService.Current.ReplLanguage = normalized;
        ApplyReplLanguageSettings(normalized);
        StatusMessage = $"{normalized} Interactive selected.";
        SaveSettings();
    }

    private void ApplyReplLanguageSettings(string language)
    {
        var s = _settingsService.Current;
        if (string.Equals(language, "VB", StringComparison.OrdinalIgnoreCase))
        {
            ReplFontFamily = s.ReplVbFontFamily;
            ReplFontSize = s.ReplVbFontSize;
            ReplWordWrap = s.ReplVbWordWrap;
            ReplLineNumbers = s.ReplVbLineNumbers;
            ReplHighlightCurrentLine = s.ReplVbHighlightCurrentLine;
            ReplTabSize = s.ReplVbTabSize;
            ReplIndentationSize = s.ReplVbIndentationSize;
            ReplConvertTabsToSpaces = s.ReplVbConvertTabsToSpaces;
            ReplMouseWheelZoom = s.ReplVbMouseWheelZoom;
            _replZoom = double.IsFinite(s.ReplVbZoom) ? Math.Clamp(s.ReplVbZoom, 20, 400) : 100;
            ReplUseVirtualSpace = s.ReplVbUseVirtualSpace;
            ReplWordWrapVisualGlyphs = s.ReplVbWordWrapVisualGlyphs;
            ReplCutOrCopyBlankLineIfNoSelection = s.ReplVbCutOrCopyBlankLineIfNoSelection;
            ReplDisplayUrlsAsHyperlinks = s.ReplVbDisplayUrlsAsHyperlinks;
            ReplForceClearTypeIfNeeded = s.ReplVbForceClearTypeIfNeeded;
            ReplHorizontalScrollBar = s.ReplVbHorizontalScrollBar;
            ReplVerticalScrollBar = s.ReplVbVerticalScrollBar;
            ReplHighlightReferences = s.ReplVbHighlightReferences;
            ReplHighlightRelatedKeywords = s.ReplVbHighlightRelatedKeywords;
            ReplBraceMatching = s.ReplVbBraceMatching;
            ReplLineSeparators = s.ReplVbLineSeparators;
            ReplShowBlockStructure = s.ReplVbShowBlockStructure;
            ReplBlockStructureLineKind = s.ReplVbBlockStructureLineKind;
            ReplCompressEmptyOrWhitespaceLines = s.ReplVbCompressEmptyOrWhitespaceLines;
            ReplCompressNonLetterLines = s.ReplVbCompressNonLetterLines;
            ReplMinimumLineSpacing = s.ReplVbMinimumLineSpacing;
            ReplSelectionMargin = s.ReplVbSelectionMargin;
            ReplGlyphMargin = s.ReplVbGlyphMargin;
            ReplShowZoomControl = s.ReplVbShowZoomControl;
        }
        else
        {
            ReplFontFamily = s.ReplFontFamily;
            ReplFontSize = s.ReplFontSize;
            ReplWordWrap = s.ReplWordWrap;
            ReplLineNumbers = s.ReplLineNumbers;
            ReplHighlightCurrentLine = s.ReplHighlightCurrentLine;
            ReplTabSize = s.ReplTabSize;
            ReplIndentationSize = s.ReplIndentationSize;
            ReplConvertTabsToSpaces = s.ReplConvertTabsToSpaces;
            ReplMouseWheelZoom = s.ReplMouseWheelZoom;
            _replZoom = double.IsFinite(s.ReplZoom) ? Math.Clamp(s.ReplZoom, 20, 400) : 100;
            ReplUseVirtualSpace = s.ReplUseVirtualSpace;
            ReplWordWrapVisualGlyphs = s.ReplWordWrapVisualGlyphs;
            ReplCutOrCopyBlankLineIfNoSelection = s.ReplCutOrCopyBlankLineIfNoSelection;
            ReplDisplayUrlsAsHyperlinks = s.ReplDisplayUrlsAsHyperlinks;
            ReplForceClearTypeIfNeeded = s.ReplForceClearTypeIfNeeded;
            ReplHorizontalScrollBar = s.ReplHorizontalScrollBar;
            ReplVerticalScrollBar = s.ReplVerticalScrollBar;
            ReplHighlightReferences = s.ReplHighlightReferences;
            ReplHighlightRelatedKeywords = s.ReplHighlightRelatedKeywords;
            ReplBraceMatching = s.ReplBraceMatching;
            ReplLineSeparators = s.ReplLineSeparators;
            ReplShowBlockStructure = s.ReplShowBlockStructure;
            ReplBlockStructureLineKind = s.ReplBlockStructureLineKind;
            ReplCompressEmptyOrWhitespaceLines = s.ReplCompressEmptyOrWhitespaceLines;
            ReplCompressNonLetterLines = s.ReplCompressNonLetterLines;
            ReplMinimumLineSpacing = s.ReplMinimumLineSpacing;
            ReplSelectionMargin = s.ReplSelectionMargin;
            ReplGlyphMargin = s.ReplGlyphMargin;
            ReplShowZoomControl = s.ReplShowZoomControl;
        }
        OnPropertyChanged(nameof(ReplZoom));
        OnPropertyChanged(nameof(ReplEffectiveFontSize));
        OnPropertyChanged(nameof(ReplLanguage));
        OnPropertyChanged(nameof(IsVisualBasicRepl));
    }

    public string ScriptCode
    {
        get => _scriptCode;
        set
        {
            if (!SetProperty(ref _scriptCode, value ?? ""))
                return;
            RunScriptCommand?.RaiseCanExecuteChanged();
            OnPropertyChanged(nameof(CanRunScript));
        }
    }

    public string ScriptOutput
    {
        get => _scriptOutput;
        private set
        {
            if (!SetProperty(ref _scriptOutput, value ?? ""))
                return;
            if (string.IsNullOrEmpty(_scriptOutput))
                ScriptOutputLines.Clear();
            ClearScriptOutputCommand?.RaiseCanExecuteChanged();
        }
    }

    public bool IsScriptRunning
    {
        get => _isScriptRunning;
        private set
        {
            if (!SetProperty(ref _isScriptRunning, value))
                return;
            RunScriptCommand?.RaiseCanExecuteChanged();
            ResetScriptCommand?.RaiseCanExecuteChanged();
            CancelScriptCommand?.RaiseCanExecuteChanged();
            OnPropertyChanged(nameof(CanRunScript));
        }
    }

    public bool CanRunScript => !IsScriptRunning && !string.IsNullOrWhiteSpace(ScriptCode);
    public string ScriptStatus { get => _scriptStatus; private set => SetProperty(ref _scriptStatus, value ?? ""); }

    public bool IsScriptingAvailable => _extensionHost.GetAll<IScriptingExtension>().Any();
    public string ScriptingUnavailableMessage => IsScriptingAvailable ? "" : "The Scripting extension is not loaded.";

    public bool ReplLineNumbers
    {
        get => _replLineNumbers;
        private set => SetProperty(ref _replLineNumbers, value);
    }

    public bool ReplHighlightCurrentLine
    {
        get => _replHighlightCurrentLine;
        private set => SetProperty(ref _replHighlightCurrentLine, value);
    }

    public int ReplTabSize
    {
        get => _replTabSize;
        private set => SetProperty(ref _replTabSize, value);
    }

    public int ReplIndentationSize
    {
        get => _replIndentationSize;
        private set => SetProperty(ref _replIndentationSize, Math.Clamp(value, 1, 16));
    }

    public bool ReplConvertTabsToSpaces
    {
        get => _replConvertTabsToSpaces;
        private set => SetProperty(ref _replConvertTabsToSpaces, value);
    }

    public bool ReplMouseWheelZoom
    {
        get => _replMouseWheelZoom;
        private set => SetProperty(ref _replMouseWheelZoom, value);
    }

    public bool ReplUseVirtualSpace { get => _replUseVirtualSpace; private set => SetProperty(ref _replUseVirtualSpace, value); }
    public bool ReplWordWrapVisualGlyphs { get => _replWordWrapVisualGlyphs; private set => SetProperty(ref _replWordWrapVisualGlyphs, value); }
    public bool ReplCutOrCopyBlankLineIfNoSelection { get => _replCutOrCopyBlankLineIfNoSelection; private set => SetProperty(ref _replCutOrCopyBlankLineIfNoSelection, value); }
    public bool ReplDisplayUrlsAsHyperlinks { get => _replDisplayUrlsAsHyperlinks; private set => SetProperty(ref _replDisplayUrlsAsHyperlinks, value); }
    public bool ReplForceClearTypeIfNeeded { get => _replForceClearTypeIfNeeded; private set => SetProperty(ref _replForceClearTypeIfNeeded, value); }
    public bool ReplHorizontalScrollBar { get => _replHorizontalScrollBar; private set => SetProperty(ref _replHorizontalScrollBar, value); }
    public bool ReplVerticalScrollBar { get => _replVerticalScrollBar; private set => SetProperty(ref _replVerticalScrollBar, value); }
    public bool ReplHighlightReferences { get => _replHighlightReferences; private set => SetProperty(ref _replHighlightReferences, value); }
    public bool ReplHighlightRelatedKeywords { get => _replHighlightRelatedKeywords; private set => SetProperty(ref _replHighlightRelatedKeywords, value); }
    public bool ReplBraceMatching { get => _replBraceMatching; private set => SetProperty(ref _replBraceMatching, value); }
    public bool ReplLineSeparators { get => _replLineSeparators; private set => SetProperty(ref _replLineSeparators, value); }
    public bool ReplShowBlockStructure { get => _replShowBlockStructure; private set => SetProperty(ref _replShowBlockStructure, value); }
    public int ReplBlockStructureLineKind { get => _replBlockStructureLineKind; private set => SetProperty(ref _replBlockStructureLineKind, Math.Clamp(value, 0, 4)); }
    public bool ReplCompressEmptyOrWhitespaceLines { get => _replCompressEmptyOrWhitespaceLines; private set => SetProperty(ref _replCompressEmptyOrWhitespaceLines, value); }
    public bool ReplCompressNonLetterLines { get => _replCompressNonLetterLines; private set => SetProperty(ref _replCompressNonLetterLines, value); }
    public bool ReplMinimumLineSpacing { get => _replMinimumLineSpacing; private set => SetProperty(ref _replMinimumLineSpacing, value); }
    public bool ReplSelectionMargin { get => _replSelectionMargin; private set => SetProperty(ref _replSelectionMargin, value); }
    public bool ReplGlyphMargin { get => _replGlyphMargin; private set => SetProperty(ref _replGlyphMargin, value); }
    public bool ReplShowZoomControl { get => _replShowZoomControl; private set => SetProperty(ref _replShowZoomControl, value); }

    public double ReplZoom
    {
        get => _replZoom;
        set
        {
            var clamped = double.IsFinite(value) ? Math.Clamp(value, 20, 400) : 100;
            if (!SetProperty(ref _replZoom, clamped))
                return;
            OnPropertyChanged(nameof(ReplEffectiveFontSize));
            if (!_applyingSettings)
            {
                if (IsVisualBasicRepl)
                    _settingsService.Current.ReplVbZoom = clamped;
                else
                    _settingsService.Current.ReplZoom = clamped;
            }
        }
    }

    public double ReplEffectiveFontSize => Math.Round(ReplFontSize * ReplZoom / 100.0, 2);

    public RelayCommand ReplHistoryPreviousCommand { get; private set; } = null!;
    public RelayCommand ReplHistoryNextCommand { get; private set; } = null!;
    public RelayCommand ReplHistorySearchPreviousCommand { get; private set; } = null!;
    public RelayCommand ReplHistorySearchNextCommand { get; private set; } = null!;
    public AsyncRelayCommand CancelScriptCommand { get; private set; } = null!;

    private void InitializeReplCommands()
    {
        ReplHistoryPreviousCommand = new RelayCommand(() => { ReplHistoryPrevious(); }, () => _replHistory.CanSelectPrevious);
        ReplHistoryNextCommand = new RelayCommand(() => { ReplHistoryNext(); }, () => _replHistory.CanSelectNext);
        ReplHistorySearchPreviousCommand = new RelayCommand(() => { ReplHistorySearchPrevious(); }, () => _replHistory.CanSelectPrevious);
        ReplHistorySearchNextCommand = new RelayCommand(() => { ReplHistorySearchNext(); }, () => _replHistory.CanSelectNext);
        CancelScriptCommand = new AsyncRelayCommand(CancelScriptAsync, () => IsScriptRunning);
    }

    private void RaiseReplHistoryCommands()
    {
        ReplHistoryPreviousCommand?.RaiseCanExecuteChanged();
        ReplHistoryNextCommand?.RaiseCanExecuteChanged();
        ReplHistorySearchPreviousCommand?.RaiseCanExecuteChanged();
        ReplHistorySearchNextCommand?.RaiseCanExecuteChanged();
    }

    public bool ReplHistoryPrevious()
    {
        if (!_replHistory.CanSelectPrevious)
            return false;
        _replHistorySearchText = null;
        if (!_replHistory.SelectPrevious())
            return false;
        ScriptCode = _replHistory.SelectedCommand ?? "";
        RaiseReplHistoryCommands();
        return true;
    }

    public bool ReplHistoryNext()
    {
        if (!_replHistory.CanSelectNext)
            return false;
        _replHistorySearchText = null;
        if (!_replHistory.SelectNext())
            return false;
        ScriptCode = _replHistory.SelectedCommand ?? "";
        RaiseReplHistoryCommands();
        return true;
    }

    public bool ReplHistorySearchPrevious()
    {
        if (!_replHistory.CanSelectPrevious)
            return false;
        _replHistorySearchText ??= ScriptCode;
        if (!_replHistory.SelectPrevious(_replHistorySearchText))
            return false;
        ScriptCode = _replHistory.SelectedCommand ?? "";
        RaiseReplHistoryCommands();
        return true;
    }

    public bool ReplHistorySearchNext()
    {
        if (!_replHistory.CanSelectNext)
            return false;
        var search = _replHistorySearchText ?? ScriptCode;
        if (!_replHistory.SelectNext(search))
            return false;
        ScriptCode = _replHistory.SelectedCommand ?? "";
        RaiseReplHistoryCommands();
        return true;
    }

    public void ClearReplInput()
    {
        ScriptCode = "";
        _replHistorySearchText = null;
        _replHistory.ResetSelection();
        RaiseReplHistoryCommands();
    }

    private void PersistReplOption(Action<AppSettings> update)
    {
        var s = _settingsService.Current;
        update(s);
        SaveSettings();
    }

    public void SetReplWordWrap(bool value)
    {
        ReplWordWrap = value;
        PersistReplOption(s => { if (IsVisualBasicRepl) s.ReplVbWordWrap = value; else s.ReplWordWrap = value; });
    }

    public void ToggleReplWordWrap() => SetReplWordWrap(!ReplWordWrap);

    public void SetReplLineNumbers(bool value)
    {
        ReplLineNumbers = value;
        PersistReplOption(s => { if (IsVisualBasicRepl) s.ReplVbLineNumbers = value; else s.ReplLineNumbers = value; });
    }

    public void ToggleReplLineNumbers() => SetReplLineNumbers(!ReplLineNumbers);

    public void SetReplHighlightCurrentLine(bool value)
    {
        ReplHighlightCurrentLine = value;
        PersistReplOption(s => { if (IsVisualBasicRepl) s.ReplVbHighlightCurrentLine = value; else s.ReplHighlightCurrentLine = value; });
    }

    public void ToggleReplHighlightCurrentLine() => SetReplHighlightCurrentLine(!ReplHighlightCurrentLine);

    private IScriptingExtension? FindScriptingExtension(string language)
    {
        var all = _extensionHost.GetAll<IScriptingExtension>().ToList();
        if (all.Count == 0)
            return null;
        if (string.Equals(language, "VB", StringComparison.OrdinalIgnoreCase))
        {
            return all.FirstOrDefault(e =>
                       e.Language.Contains("VB", StringComparison.OrdinalIgnoreCase) ||
                       e.Language.Contains("Visual Basic", StringComparison.OrdinalIgnoreCase) ||
                       e.Name.Contains("Visual Basic", StringComparison.OrdinalIgnoreCase) ||
                       e.Id.Contains("VisualBasic", StringComparison.OrdinalIgnoreCase))
                   ?? all.FirstOrDefault(e => !e.Language.StartsWith("C#", StringComparison.OrdinalIgnoreCase));
        }
        return all.FirstOrDefault(e =>
                   e.Language.StartsWith("C#", StringComparison.OrdinalIgnoreCase) ||
                   e.Name.Contains("C#", StringComparison.OrdinalIgnoreCase) ||
                   e.Id.Contains("Scripting.Roslyn", StringComparison.OrdinalIgnoreCase))
               ?? all[0];
    }

    private IScriptingSession? GetReplSession(string? language = null)
    {
        language ??= _replLanguage;
        if (_replSessions.TryGetValue(language, out var existing))
            return existing;
        var ext = FindScriptingExtension(language);
        if (ext is null)
            return null;
        var session = ext.CreateSession();
        _replSessions[language] = session;
        return session;
    }

    public bool IsReplCompleteSubmission(string code)
    {
        if (string.IsNullOrWhiteSpace(code))
            return true;
        var trimmed = code.TrimStart();
        if (trimmed.StartsWith("#", StringComparison.Ordinal))
            return true;
        var session = GetReplSession();
        return session?.IsCompleteSubmission(code) ?? true;
    }

    public void EnsureReplFirstRun()
    {
        if (_replFirstRunAnnounced)
            return;
        _replFirstRunAnnounced = true;
        var session = GetReplSession();
        var logo = session is not null && !string.IsNullOrEmpty(session.Logo)
            ? session.Logo
            : (IsVisualBasicRepl
                ? "Microsoft (R) Roslyn Visual Basic Compiler version " + Environment.Version
                : "Microsoft (R) Roslyn C# Compiler version " + Environment.Version);
        AppendScriptOutput(logo, ScriptColorKind.Muted);
        AppendScriptOutput(ReplHelpText);
    }

    public void AppendScriptOutput(string text) => AppendScriptOutput(text, ScriptColorKind.Text);

    private void AppendScriptOutput(string text, ScriptColorKind color)
    {
        if (string.IsNullOrEmpty(text))
            return;
        AppendScriptRuns(new[] { new ScriptTextRun(text, color) }, isError: false);
    }

    private void AppendScriptOutput(string text, bool isError, bool isInput = false)
    {
        if (string.IsNullOrEmpty(text))
            return;
        if (isInput)
        {
            var normalizedInput = text.Replace("\r\n", "\n");
            var inputLines = normalizedInput.Split('\n');
            for (int i = 0; i < inputLines.Length; i++)
            {
                var prefix = i == 0 ? "> " : "... ";
                AddOutputLine(prefix + inputLines[i], new[] { new ScriptTextRun(prefix + inputLines[i], ScriptColorKind.Accent) }, isError: false, isInput: true);
            }
            return;
        }
        AppendScriptRuns(new[] { new ScriptTextRun(text, isError ? ScriptColorKind.Error : ScriptColorKind.Text) }, isError);
    }

    private void AppendScriptErrorOutput(string text)
    {
        if (string.IsNullOrEmpty(text))
            return;
        AppendScriptRuns(new[] { new ScriptTextRun(text, ScriptColorKind.Error) }, isError: true);
    }

    private void AppendScriptRuns(IReadOnlyList<ScriptTextRun> runs, bool isError)
    {
        if (runs is null || runs.Count == 0)
            return;
        var currentRuns = new List<ScriptTextRun>();
        var currentText = new StringBuilder();
        var lines = new List<(string Text, IReadOnlyList<ScriptTextRun> Runs)>();
        void FlushLine()
        {
            lines.Add((currentText.ToString(), currentRuns.ToArray()));
            currentRuns.Clear();
            currentText.Clear();
        }
        foreach (var run in runs)
        {
            if (string.IsNullOrEmpty(run.Text))
                continue;
            var parts = run.Text.Replace("\r\n", "\n").Split('\n');
            for (int i = 0; i < parts.Length; i++)
            {
                if (i > 0)
                    FlushLine();
                if (parts[i].Length == 0)
                    continue;
                currentText.Append(parts[i]);
                currentRuns.Add(new ScriptTextRun(parts[i], run.Color));
            }
        }
        if (currentText.Length > 0 || currentRuns.Count > 0)
            FlushLine();
        if (lines.Count == 0 && isError)
            return;
        foreach (var (text, lineRuns) in lines)
            AddOutputLine(text, lineRuns, isError, isInput: false);
    }

    private void AddOutputLine(string text, IReadOnlyList<ScriptTextRun> runs, bool isError, bool isInput)
    {
        var safeRuns = runs.Count > 0 ? runs : new[] { new ScriptTextRun(text, isError ? ScriptColorKind.Error : ScriptColorKind.Text) };
        ScriptOutputLines.Add(new ReplOutputLine
        {
            LineNumber = ScriptOutputLines.Count + 1,
            Text = text,
            IsError = isError,
            IsInput = isInput,
            ColorRuns = safeRuns,
        });
        var normalized = text.Replace("\r\n", "\n");
        ScriptOutput = ScriptOutput.Length == 0 ? normalized : ScriptOutput + "\n" + normalized;
    }

    public void ClearScriptScreen()
    {
        ScriptOutput = "";
        ScriptOutputLines.Clear();
        StatusMessage = "Interactive screen cleared.";
    }

    public string BuildReplTranscript()
    {
        var sb = new StringBuilder();
        if (!string.IsNullOrEmpty(ScriptOutput))
            sb.Append(ScriptOutput);
        if (!string.IsNullOrEmpty(ScriptCode))
        {
            if (sb.Length > 0)
                sb.Append('\n');
            var codeLines = ScriptCode.Replace("\r\n", "\n").Split('\n');
            for (int i = 0; i < codeLines.Length; i++)
            {
                sb.Append(i == 0 ? "> " : "... ").Append(codeLines[i]).Append('\n');
            }
        }
        return sb.ToString();
    }

    public async Task SaveReplTextAsync()
    {
        var path = await _dialogs.PickSaveFileAsync("Save C# Interactive", "CSharpScript.txt", ".txt");
        if (string.IsNullOrWhiteSpace(path))
            return;
        try
        {
            await File.WriteAllTextAsync(path, BuildReplTranscript());
            Output.Add($"Saved C# Interactive text to {path}", OutputLevel.Success);
            StatusMessage = $"Saved C# Interactive text to {path}";
        }
        catch (Exception ex)
        {
            await _dialogs.ShowMessageAsync("Save C# Interactive", $"Failed to save '{path}': {ex.Message}", isError: true);
            StatusMessage = $"Save C# Interactive failed: {ex.Message}";
        }
    }

    public async Task SaveReplCodeAsync()
    {
        var isVb = IsVisualBasicRepl;
        var defaultName = isVb ? "VisualBasicScript.vbx" : "CSharpScript.csx";
        var extension = isVb ? ".vbx" : ".csx";
        var path = await _dialogs.PickSaveFileAsync(isVb ? "Save Visual Basic Code" : "Save Code", defaultName, extension);
        if (string.IsNullOrWhiteSpace(path))
            return;
        try
        {
            await File.WriteAllTextAsync(path, ScriptCode);
            Output.Add($"Saved Interactive code to {path}", OutputLevel.Success);
            StatusMessage = $"Saved Interactive code to {path}";
        }
        catch (Exception ex)
        {
            await _dialogs.ShowMessageAsync("Save Code", $"Failed to save '{path}': {ex.Message}", isError: true);
            StatusMessage = $"Save Interactive code failed: {ex.Message}";
        }
    }

    public async Task CopyReplCodeAsync()
    {
        await CopyTextToClipboardAsync(ScriptCode);
        StatusMessage = "Copied Interactive code to the clipboard.";
    }

    private List<string> BuildReplReferences()
    {
        var refs = new List<string>();
        foreach (var assembly in Workspace.Assemblies)
            if (!string.IsNullOrWhiteSpace(assembly.Path) && !refs.Contains(assembly.Path, StringComparer.OrdinalIgnoreCase))
                refs.Add(assembly.Path);
        foreach (var path in _replExtraReferences)
            if (!string.IsNullOrWhiteSpace(path) && File.Exists(path) && !refs.Contains(path, StringComparer.OrdinalIgnoreCase))
                refs.Add(path);
        return refs;
    }

    private List<string> BuildReplSearchDirectories()
    {
        var dirs = new List<string>();
        void Add(string? dir)
        {
            if (string.IsNullOrWhiteSpace(dir))
                return;
            try
            {
                var full = Path.GetFullPath(dir);
                if (Directory.Exists(full) && !dirs.Contains(full, StringComparer.OrdinalIgnoreCase))
                    dirs.Add(full);
            }
            catch { }
        }
        var profile = _settingsService.ProfileDirectory;
        Add(Path.Combine(profile, "scripts"));
        Add(profile);
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        Add(Path.Combine(appData, "scripts"));
        Add(appData);
        Add(Path.Combine(AppContext.BaseDirectory, "scripts"));
        Add(AppContext.BaseDirectory);
        foreach (var assembly in Workspace.Assemblies)
        {
            Add(assembly.Directory);
            foreach (var d in assembly.SearchDirectories)
                Add(d);
        }
        return dirs;
    }

    private static bool TryParseReplDirective(string code, out string name, out string argument)
    {
        name = "";
        argument = "";
        var trimmed = (code ?? "").TrimStart();
        if (!trimmed.StartsWith("#", StringComparison.Ordinal))
            return false;
        var body = trimmed[1..].TrimStart();
        if (body.Length == 0)
            return false;
        int end = 0;
        while (end < body.Length && !char.IsWhiteSpace(body[end]))
            end++;
        var candidate = body[..end];
        if (!candidate.Equals("help", StringComparison.OrdinalIgnoreCase) &&
            !candidate.Equals("clear", StringComparison.OrdinalIgnoreCase) &&
            !candidate.Equals("cls", StringComparison.OrdinalIgnoreCase) &&
            !candidate.Equals("reset", StringComparison.OrdinalIgnoreCase) &&
            !candidate.Equals("r", StringComparison.OrdinalIgnoreCase) &&
            !candidate.Equals("reference", StringComparison.OrdinalIgnoreCase) &&
            !candidate.Equals("load", StringComparison.OrdinalIgnoreCase))
            return false;
        name = candidate;
        argument = end < body.Length ? body[end..].Trim() : "";
        return true;
    }

    private static string ParseReplDirectiveArgument(string argument)
    {
        var text = (argument ?? "").Trim();
        if (text.Length == 0)
            return "";
        if (text[0] == '"' || text[0] == '\'')
        {
            var quote = text[0];
            int end = text.IndexOf(quote, 1);
            if (end > 0)
                return text.Substring(1, end - 1);
        }
        return text;
    }

    private static List<string> SplitReplPaths(string argument)
    {
        var result = new List<string>();
        var text = (argument ?? "").Trim();
        if (text.Length == 0)
            return result;
        if (text[0] == '"')
        {
            var end = text.IndexOf('"', 1);
            var first = end > 0 ? text.Substring(1, end - 1) : text.Trim('"');
            foreach (var piece in first.Split(';', StringSplitOptions.RemoveEmptyEntries))
                result.Add(piece.Trim());
            return result;
        }
        foreach (var piece in text.Split(';', StringSplitOptions.RemoveEmptyEntries))
            result.Add(piece.Trim().Trim('"'));
        return result;
    }

    private string? ResolveReplFilePath(string argument, bool isLoad = false)
    {
        var raw = ParseReplDirectiveArgument(argument);
        if (string.IsNullOrWhiteSpace(raw))
            return null;
        try
        {
            raw = Environment.ExpandEnvironmentVariables(raw);
            if (Path.IsPathRooted(raw))
                return Path.GetFullPath(raw);
            var searchDirs = BuildReplSearchDirectories();
            var baseDirectory = Workspace.Assemblies.FirstOrDefault()?.Directory ?? Environment.CurrentDirectory;
            if (!string.IsNullOrWhiteSpace(baseDirectory))
                searchDirs.Insert(0, baseDirectory);
            foreach (var dir in searchDirs)
            {
                var candidate = Path.GetFullPath(Path.Combine(dir, raw));
                if (File.Exists(candidate) || Directory.Exists(candidate))
                    return candidate;
            }
            return Path.GetFullPath(Path.Combine(baseDirectory, raw));
        }
        catch
        {
            return null;
        }
    }

    private string ReplHelpText =>
        "Interactive commands and directives:\n" +
        "  #help                 Show this help\n" +
        "  #clear, #cls          Clear the screen\n" +
        "  #reset [noconfig]     Reset the script execution engine (skip response file with noconfig)\n" +
        "  #r \"path\"             Add one or more metadata references (semicolon separated; quoted paths)\n" +
        "  #load \"path\"          Load and execute a script file\n" +
        "Keyboard shortcuts:\n" +
        "  Execution             Enter (complete submission) / Ctrl+Enter (force) / Shift+Enter (newline) / Esc (clear input)\n" +
        "  History               Alt+Up / Alt+Down / Ctrl+Alt+Up / Ctrl+Alt+Down (search current text)\n" +
        "  View                  Ctrl+E, Ctrl+W (word wrap) / Ctrl+L (clear screen)\n" +
        "  Edit / File           Ctrl+Shift+C (copy code) / Ctrl+S (save text) / Ctrl+Shift+S (save code)";

    private async Task<bool> TryExecuteReplDirectiveAsync(IScriptingExtension ext, string code)
    {
        if (!TryParseReplDirective(code, out var name, out var argument))
            return false;
        switch (name.ToLowerInvariant())
        {
            case "help":
                AppendScriptOutput(ReplHelpText);
                ScriptStatus = "Help";
                StatusMessage = "Interactive help shown.";
                return true;
            case "clear":
            case "cls":
                ClearScriptScreen();
                ScriptStatus = "Cleared";
                return true;
            case "reset":
            {
                var noConfig = argument.Contains("noconfig", StringComparison.OrdinalIgnoreCase);
                await ResetScriptAsync(loadConfig: !noConfig);
                ScriptStatus = noConfig
                    ? $"{_replLanguage} Interactive session reset (noconfig) — variables cleared."
                    : $"{_replLanguage} Interactive session reset — variables cleared.";
                return true;
            }
            case "r":
            case "reference":
            {
                var rawPaths = SplitReplPaths(argument);
                if (rawPaths.Count == 0)
                {
                    AppendScriptErrorOutput("error: #r requires a reference path.");
                    ScriptStatus = "Error";
                    StatusMessage = "Interactive: invalid #r reference path.";
                    return true;
                }
                var added = 0;
                foreach (var raw in rawPaths)
                {
                    var path = ResolveReplFilePath(raw);
                    if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
                    {
                        AppendScriptErrorOutput($"error: reference not found: {raw}");
                        continue;
                    }
                    if (!_replExtraReferences.Contains(path, StringComparer.OrdinalIgnoreCase))
                        _replExtraReferences.Add(path);
                    AppendScriptOutput($"Added reference: {path}");
                    added++;
                }
                ScriptStatus = added > 0 ? "Reference added" : "Error";
                StatusMessage = added > 0 ? $"Added {added} reference(s)" : "Interactive reference not found.";
                return true;
            }
            case "load":
            {
                var rawPaths = SplitReplPaths(argument);
                if (rawPaths.Count == 0)
                {
                    AppendScriptErrorOutput("error: #load requires a script path.");
                    ScriptStatus = "Error";
                    return true;
                }
                foreach (var raw in rawPaths)
                {
                    var path = ResolveReplFilePath(raw, isLoad: true);
                    if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
                    {
                        AppendScriptErrorOutput($"error: script file not found: {raw}");
                        ScriptStatus = "Error";
                        StatusMessage = "Interactive script file not found.";
                        continue;
                    }
                    string fileText;
                    try
                    {
                        fileText = await File.ReadAllTextAsync(path);
                    }
                    catch (Exception ex)
                    {
                        AppendScriptErrorOutput($"error: could not read script '{path}': {ex.Message}");
                        ScriptStatus = "Error";
                        StatusMessage = $"Interactive load failed: {ex.Message}";
                        continue;
                    }
                    await ExecuteReplSubmissionAsync(ext, fileText);
                }
                return true;
            }
            default:
                return false;
        }
    }

    private async Task ExecuteReplSubmissionAsync(IScriptingExtension ext, string code, CancellationToken cancellationToken = default)
    {
        try
        {
            var session = GetReplSession();
            if (session is null)
            {
                AppendScriptErrorOutput("error: scripting session is unavailable.");
                ScriptStatus = "Unavailable";
                return;
            }
            var refs = BuildReplReferences();
            var searchDirs = BuildReplSearchDirectories();
            var options = new ScriptExecutionOptions
            {
                ReferencePaths = refs,
                SearchDirectories = searchDirs,
                LoadConfig = true,
                OnOutput = null,
            };
            var result = await Task.Run(() => session.ExecuteAsync(code, options, cancellationToken), cancellationToken);
            if (result.OutputRuns is { Count: > 0 })
                AppendScriptRuns(result.OutputRuns, isError: false);
            else if (!string.IsNullOrWhiteSpace(result.Output))
                AppendScriptOutput(result.Output.TrimEnd());
            if (!result.Success)
            {
                if (result.ErrorRuns is { Count: > 0 })
                {
                    var errorRuns = result.ErrorRuns.ToList();
                    if (errorRuns.Count == 0 || !errorRuns[0].Text.StartsWith("error:", StringComparison.OrdinalIgnoreCase))
                        errorRuns.Insert(0, new ScriptTextRun("error: ", ScriptColorKind.Error));
                    AppendScriptRuns(errorRuns, isError: true);
                }
                else if (!string.IsNullOrWhiteSpace(result.Error))
                    AppendScriptErrorOutput(result.Error!.StartsWith("error:", StringComparison.OrdinalIgnoreCase) ? result.Error! : "error: " + result.Error);
            }
            ScriptStatus = result.Cancelled
                ? "Cancelled"
                : (result.Success
                    ? $"OK · {result.Elapsed.TotalMilliseconds:0} ms"
                    : $"Error · {result.Elapsed.TotalMilliseconds:0} ms");
            StatusMessage = result.Cancelled
                ? "Script cancelled."
                : (result.Success ? "Script executed successfully." : "Script failed. See the Interactive panel.");
        }
        catch (OperationCanceledException)
        {
            ScriptStatus = "Cancelled";
            StatusMessage = "Script cancelled.";
        }
        catch (Exception ex)
        {
            AppendScriptErrorOutput("error: " + ex.Message);
            ScriptStatus = "Error";
            StatusMessage = $"Script error: {ex.Message}";
        }
    }

    public async Task CancelScriptAsync()
    {
        try { _replRunCts?.Cancel(); } catch { }
        var session = GetReplSession();
        if (session is not null)
            await session.CancelAsync();
        ScriptStatus = "Cancelling…";
    }

    public async Task RunScriptAsync()
    {
        var ext = FindScriptingExtension(_replLanguage);
        if (ext is null)
        {
            AppendScriptErrorOutput($"{_replLanguage} Scripting extension is not loaded.");
            ScriptStatus = "Unavailable";
            return;
        }
        if (string.IsNullOrWhiteSpace(ScriptCode))
            return;
        EnsureReplFirstRun();
        IsScriptRunning = true;
        ScriptStatus = "Running…";
        var code = ScriptCode;
        ScriptCode = "";
        _replHistorySearchText = null;
        _replHistory.Add(code);
        RaiseReplHistoryCommands();
        AppendScriptOutput(code, isError: false, isInput: true);
        using var cts = new CancellationTokenSource();
        _replRunCts = cts;
        try
        {
            if (await TryExecuteReplDirectiveAsync(ext, code))
                return;
            await ExecuteReplSubmissionAsync(ext, code, cts.Token);
        }
        finally
        {
            if (ReferenceEquals(_replRunCts, cts))
                _replRunCts = null;
            IsScriptRunning = false;
        }
    }

    private void ResetScript() => _ = ResetScriptAsync(loadConfig: true);

    private async Task ResetScriptAsync(bool loadConfig)
    {
        var session = GetReplSession();
        if (session is not null)
            await session.ResetAsync(loadConfig);
        _replExtraReferences.Clear();
        _replHistorySearchText = null;
        ScriptOutput = "";
        ScriptOutputLines.Clear();
        ScriptStatus = loadConfig
            ? $"{_replLanguage} Interactive session reset — variables cleared."
            : $"{_replLanguage} Interactive session reset (noconfig) — variables cleared.";
        StatusMessage = $"{_replLanguage} Interactive session reset.";
    }

    // ---------------------------------------------------------------------
    // Regex-free helper for directive text (keeps simple string semantics)
    // ---------------------------------------------------------------------
    private static string NormalizeScriptForDisplay(string code) => code.Replace("\n", "\n  ");

    // ---------------------------------------------------------------------
    // Debugger / diagnostics (DnSpy.Extension.Debugger)
    // ---------------------------------------------------------------------

    public ObservableCollection<ProcessSummary> DebugProcesses { get; } = new();
    public ObservableCollection<DebugSessionInfo> DebugSessions { get; } = new();

    public ProcessSummary? SelectedDebugProcess
    {
        get => _selectedDebugProcess;
        set => SetProperty(ref _selectedDebugProcess, value);
    }

    public DebugSessionInfo? SelectedDebugSession
    {
        get => _selectedDebugSession;
        set => SetProperty(ref _selectedDebugSession, value);
    }

    public bool IsDebugBusy
    {
        get => _isDebugBusy;
        private set
        {
            if (!SetProperty(ref _isDebugBusy, value))
                return;
            LaunchDebugTargetCommand?.RaiseCanExecuteChanged();
            LaunchDebugTargetWithArgsCommand?.RaiseCanExecuteChanged();
            CaptureDiagnosticsCommand?.RaiseCanExecuteChanged();
        }
    }

    public string DebugStatus { get => _debugStatus; private set => SetProperty(ref _debugStatus, value ?? ""); }
    public bool IsDebuggerAvailable => _extensionHost.Get<IDebuggerExtension>() is not null;

    private void InitializeDebugger()
    {
        if (_debuggerInitialized)
            return;
        _debuggerInitialized = true;
        var ext = _extensionHost.Get<IDebuggerExtension>();
        if (ext is null)
        {
            DebugStatus = "Debugger extension is not loaded.";
            return;
        }
        ext.SessionOutputReceived += (_, text) =>
        {
            if (string.IsNullOrWhiteSpace(text))
                return;
            Dispatcher.UIThread.Post(() =>
            {
                if (DebuggerLogSessionOutput)
                    Output.Add("[debug] " + text.TrimEnd(), OutputLevel.Info, "Debugger");
                SyncDebugSessions(ext);
            });
        };
        ext.SessionChanged += (_, session) =>
        {
            Dispatcher.UIThread.Post(() =>
            {
                SyncDebugSessions(ext);
                DebugStatus = $"{Path.GetFileName(session.FilePath)} — {session.State}" +
                              (session.ExitCode is { } code ? $" (exit {code})" : "");
            });
        };
        // Process enumeration scans /proc and is deferred until the Debug dock/Process Explorer is opened.
    }

    private void SyncDebugSessions(IDebuggerExtension ext)
    {
        try
        {
            var sessions = ext.Sessions;
            DebugSessions.Clear();
            foreach (var session in sessions)
                DebugSessions.Add(session);
        }
        catch
        {
            // process list/session refresh is best effort
        }
    }

    public void RefreshProcesses()
    {
        var ext = _extensionHost.Get<IDebuggerExtension>();
        if (ext is null)
        {
            DebugProcesses.Clear();
            DebugSessions.Clear();
            DebugStatus = "Debugger extension is not loaded.";
            return;
        }
        try
        {
            var processes = ext.GetProcesses();
            var selectedPid = SelectedDebugProcess?.Id;
            DebugProcesses.Clear();
            foreach (var process in processes)
                DebugProcesses.Add(process);
            if (selectedPid is { } pid)
                SelectedDebugProcess = DebugProcesses.FirstOrDefault(p => p.Id == pid);
            SyncDebugSessions(ext);
            DebugStatus = $"{DebugProcesses.Count} processes ({DebugProcesses.Count(p => p.IsDotNet)} .NET) · {DebugSessions.Count} session(s)";
        }
        catch (Exception ex)
        {
            DebugStatus = $"Process refresh failed: {ex.Message}";
        }
    }

    private async Task LaunchDebugTargetAsync(string? path, string? arguments = null, bool promptForArguments = true)
    {
        var ext = _extensionHost.Get<IDebuggerExtension>();
        if (ext is null)
        {
            await _dialogs.ShowMessageAsync("Debugger", "Debugger extension is not loaded.", isError: true);
            return;
        }
        if (path is null)
        {
            var files = await _dialogs.OpenAssembliesAsync();
            if (files is null || files.Length == 0)
                return;
            path = files[0];
            if (promptForArguments)
            {
                var args = await _dialogs.PromptAsync("Launch Program", "Command-line arguments (optional):", "", "--flag value");
                if (args is null)
                    return;
                arguments = args;
            }
        }
        if (!File.Exists(path))
        {
            await _dialogs.ShowMessageAsync("Launch Program", $"File not found: {path}", isError: true);
            return;
        }
        IsDebugBusy = true;
        try
        {
            var fullPath = Path.GetFullPath(path);
            var args = arguments ?? "";
            var workingDir = Path.GetDirectoryName(fullPath) ?? Directory.GetCurrentDirectory();
            var session = await Task.Run(() => ext.LaunchAsync(new DebugLaunchOptions(fullPath, args, workingDir)));
            ShowBottomDock(BottomDockTab.Debug);
            RefreshProcesses();
            DebugStatus = $"Launched PID {session.ProcessId}: {Path.GetFileName(session.FilePath)} {args}".TrimEnd();
            Output.Add($"Launched {session.FilePath} {args} (PID {session.ProcessId})", OutputLevel.Success);
            StatusMessage = DebugStatus;
        }
        catch (Exception ex)
        {
            var message = $"Launch failed: {ex.Message}";
            Output.Add(message, OutputLevel.Error);
            StatusMessage = message;
            await _dialogs.ShowMessageAsync("Launch Program", message, isError: true);
        }
        finally
        {
            IsDebugBusy = false;
        }
    }

    public Task LaunchDebugTargetWithArgsAsync(string? spec)
    {
        if (string.IsNullOrWhiteSpace(spec))
            return Task.CompletedTask;
        spec = spec.Trim();
        string path;
        string args;
        if (spec.StartsWith('"'))
        {
            var end = spec.IndexOf('"', 1);
            if (end < 0)
            {
                path = spec.Trim('"');
                args = "";
            }
            else
            {
                path = spec[1..end];
                args = spec[(end + 1)..].Trim();
            }
        }
        else
        {
            var space = spec.IndexOf(' ');
            path = space < 0 ? spec : spec[..space];
            args = space < 0 ? "" : spec[(space + 1)..];
        }
        return LaunchDebugTargetAsync(path, args, promptForArguments: false);
    }

    public async Task<bool> LaunchDebugDirectAsync(string path, string? arguments = null)
    {
        if (_extensionHost.Get<IDebuggerExtension>() is null)
            return false;
        await LaunchDebugTargetAsync(path, arguments ?? "", promptForArguments: false);
        return DebugSessions.Count > 0;
    }

    public async Task<DiagnosticsSnapshot?> CaptureDiagnosticsAsync(object? parameter)
    {
        var ext = _extensionHost.Get<IDebuggerExtension>();
        if (ext is null)
        {
            await _dialogs.ShowMessageAsync("Diagnostics", "Debugger extension is not loaded.", isError: true);
            return null;
        }
        int pid = 0;
        switch (parameter)
        {
            case int i:
                pid = i;
                break;
            case ProcessSummary process:
                pid = process.Id;
                break;
            case DebugSessionInfo session:
                pid = session.ProcessId;
                break;
            case string text when int.TryParse(text, out var parsed):
                pid = parsed;
                break;
            default:
            {
                var input = await _dialogs.PromptAsync("Diagnostics Snapshot", "Process ID (PID):", (SelectedDebugProcess?.Id ?? Environment.ProcessId).ToString(CultureInfo.InvariantCulture));
                if (string.IsNullOrWhiteSpace(input) || !int.TryParse(input.Trim(), out pid))
                    return null;
                break;
            }
        }
        if (pid <= 0)
            return null;
        IsDebugBusy = true;
        DebugStatus = $"Collecting diagnostics for PID {pid}…";
        try
        {
            var snapshot = await Task.Run(() => ext.CaptureSnapshotAsync(pid));
            var text = FormatDiagnosticsSnapshot(snapshot);
            await OpenTextDocumentAsync($"process-{pid}.diagnostics.txt", "diagnostics", text, "ModuleFile");
            DebugStatus = snapshot.Success
                ? $"Diagnostics snapshot captured for PID {pid}."
                : $"Diagnostics snapshot failed for PID {pid}: {snapshot.Error}";
            Output.Add(DebugStatus, snapshot.Success ? OutputLevel.Success : OutputLevel.Warning);
            StatusMessage = DebugStatus;
            return snapshot;
        }
        catch (Exception ex)
        {
            DebugStatus = $"Diagnostics snapshot failed: {ex.Message}";
            StatusMessage = DebugStatus;
            Output.Add(DebugStatus, OutputLevel.Error);
            return null;
        }
        finally
        {
            IsDebugBusy = false;
        }
    }

    private async Task OpenTextDocumentAsync(string title, string keySuffix, string text, string iconHint)
    {
        var highlighted = await Task.Run(() => HighlightedDocument.Create(text, CodeLanguage.Text));
        var assembly = CurrentAssembly ?? Workspace.Assemblies.LastOrDefault();
        if (assembly is null)
            return;
        var key = $"{assembly.Id}|{keySuffix}|{title}";
        if (_documentKeys.TryGetValue(key, out var existing))
            CloseDocument(existing);
        var doc = new CodeDocumentViewModel(assembly, null, 0, CodeDocumentKind.Resource, title, iconHint, highlighted, TimeSpan.Zero);
        AddDocument(doc, key);
        ActivateDocument(doc);
    }

    private static string FormatDiagnosticsSnapshot(DiagnosticsSnapshot snapshot)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"// dnSpy Next diagnostics snapshot — PID {snapshot.ProcessId}");
        sb.AppendLine();
        sb.AppendLine($"Success:            {snapshot.Success}");
        sb.AppendLine($"Runtime version:    {snapshot.RuntimeVersion ?? "(unknown)"}");
        sb.AppendLine($"Architecture:       {snapshot.ProcessArchitecture ?? "(unknown)"}");
        sb.AppendLine($"OS description:     {snapshot.OsDescription ?? "(unknown)"}");
        if (!string.IsNullOrEmpty(snapshot.Error))
            sb.AppendLine($"Error:              {snapshot.Error}");
        sb.AppendLine();
        sb.AppendLine($"== Loaded managed assemblies ({snapshot.LoadedAssemblies.Count}) ==================");
        foreach (var assembly in snapshot.LoadedAssemblies)
            sb.AppendLine(assembly);
        return sb.ToString().Replace("\r\n", "\n");
    }

    private async Task StopDebugSessionAsync(string? sessionId)
    {
        var ext = _extensionHost.Get<IDebuggerExtension>();
        if (ext is null)
            return;
        sessionId ??= SelectedDebugSession?.Id;
        if (string.IsNullOrWhiteSpace(sessionId))
            return;
        try
        {
            IsDebugBusy = true;
            await ext.StopAsync(sessionId);
            Output.Add($"Stopped debug session {sessionId}.", OutputLevel.Info);
            RefreshProcesses();
        }
        catch (Exception ex)
        {
            Output.Add($"Stop failed: {ex.Message}", OutputLevel.Error);
            DebugStatus = $"Stop failed: {ex.Message}";
        }
        finally
        {
            IsDebugBusy = false;
        }
    }

    private void OpenProcessExplorerDocument()
    {
        RefreshProcesses();
        var sb = new StringBuilder();
        sb.AppendLine("// Process Explorer — dotnet processes are marked with *");
        sb.AppendLine();
        sb.AppendLine($"Generated {DateTime.Now:yyyy-MM-dd HH:mm:ss}  ·  {DebugStatus}");
        sb.AppendLine();
        sb.AppendLine($"{"PID",8}  {"DOTNET",-6}  {"NAME",-24}  COMMAND LINE");
        foreach (var p in DebugProcesses)
            sb.AppendLine($"{p.Id,8}  {(p.IsDotNet ? "  *" : ""),-6}  {p.Name,-24}  {p.CommandLine}");
        if (DebugSessions.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine($"== Sessions ({DebugSessions.Count}) ==============");
            foreach (var s in DebugSessions)
                sb.AppendLine($"{s.Id[..Math.Min(8, s.Id.Length)]}  PID {s.ProcessId,6}  {s.State,-8}  {s.FilePath}  {(s.ExitCode is { } c ? $"(exit {c})" : "")}");
        }
        var highlighted = HighlightedDocument.Create(sb.ToString().Replace("\r\n", "\n"), CodeLanguage.Text);
        var assembly = CurrentAssembly ?? Workspace.Assemblies.LastOrDefault();
        if (assembly is null)
            return;
        var key = $"{assembly.Id}|process-explorer";
        if (_documentKeys.TryGetValue(key, out var existing))
            CloseDocument(existing);
        var doc = new CodeDocumentViewModel(assembly, null, 0, CodeDocumentKind.Resource, "Process Explorer", "ModuleFile", highlighted, TimeSpan.Zero);
        AddDocument(doc, key);
        ActivateDocument(doc);
        StatusMessage = DebugStatus;
    }

    private void RaiseExtensionCommandStates()
    {
        RenameSelectedCommand?.RaiseCanExecuteChanged();
        RenameNodeWithNameCommand?.RaiseCanExecuteChanged();
        SaveAssemblyAsCommand?.RaiseCanExecuteChanged();
        SaveAssemblyToPathCommand?.RaiseCanExecuteChanged();
        EditAssemblyIlCommand?.RaiseCanExecuteChanged();
        SaveAssemblyIlCommand?.RaiseCanExecuteChanged();
        EditClassCSharpCommand?.RaiseCanExecuteChanged();
        EditMethodCSharpCommand?.RaiseCanExecuteChanged();
        AddClassMembersCSharpCommand?.RaiseCanExecuteChanged();
        AddClassCSharpCommand?.RaiseCanExecuteChanged();
        RunScriptCommand?.RaiseCanExecuteChanged();
        ResetScriptCommand?.RaiseCanExecuteChanged();
        ClearScriptOutputCommand?.RaiseCanExecuteChanged();
        LaunchDebugTargetCommand?.RaiseCanExecuteChanged();
        LaunchDebugTargetWithArgsCommand?.RaiseCanExecuteChanged();
        CaptureDiagnosticsCommand?.RaiseCanExecuteChanged();
        StopDebugSessionCommand?.RaiseCanExecuteChanged();
        CreateTypeCommand?.RaiseCanExecuteChanged();
        CreateNestedTypeCommand?.RaiseCanExecuteChanged();
        EditTypeCommand?.RaiseCanExecuteChanged();
        DeleteTypeCommand?.RaiseCanExecuteChanged();
        DuplicateTypeCommand?.RaiseCanExecuteChanged();
        CreateMethodCommand?.RaiseCanExecuteChanged();
        EditMethodMetadataCommand?.RaiseCanExecuteChanged();
        DeleteMethodCommand?.RaiseCanExecuteChanged();
        DuplicateMethodCommand?.RaiseCanExecuteChanged();
        CreateFieldCommand?.RaiseCanExecuteChanged();
        EditFieldCommand?.RaiseCanExecuteChanged();
        DeleteFieldCommand?.RaiseCanExecuteChanged();
        DuplicateFieldCommand?.RaiseCanExecuteChanged();
        CreatePropertyCommand?.RaiseCanExecuteChanged();
        EditPropertyCommand?.RaiseCanExecuteChanged();
        DeletePropertyCommand?.RaiseCanExecuteChanged();
        DuplicatePropertyCommand?.RaiseCanExecuteChanged();
        CreateEventCommand?.RaiseCanExecuteChanged();
        EditEventCommand?.RaiseCanExecuteChanged();
        DeleteEventCommand?.RaiseCanExecuteChanged();
        DuplicateEventCommand?.RaiseCanExecuteChanged();
        EditAssemblyCommand?.RaiseCanExecuteChanged();
        UndoMetadataEditCommand?.RaiseCanExecuteChanged();
        RedoMetadataEditCommand?.RaiseCanExecuteChanged();
    }
}
