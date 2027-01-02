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

    private bool _debuggerInitialized;
    private bool _isDebugBusy;
    private string _debugStatus = Localization.T("Debugger extension not loaded.");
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

    private string _debuggerMemoryFontFamily = "DejaVu Sans Mono, monospace";
    private double _debuggerMemoryFontSize = 13;

    public string DebuggerMemoryFontFamily
    {
        get => _debuggerMemoryFontFamily;
        private set => SetProperty(ref _debuggerMemoryFontFamily, string.IsNullOrWhiteSpace(value) ? "DejaVu Sans Mono, monospace" : value);
    }

    public double DebuggerMemoryFontSize
    {
        get => _debuggerMemoryFontSize;
        private set => SetProperty(ref _debuggerMemoryFontSize, double.IsFinite(value) ? Math.Clamp(value, 1, 200) : 13);
    }

    private int _debuggerMemoryGroupSize;

    public int DebuggerMemoryGroupSize
    {
        get => _debuggerMemoryGroupSize;
        private set => SetProperty(ref _debuggerMemoryGroupSize, value is 4 or 8 ? value : 0);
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
        p.ObjectOrCollectionInitializers = s.CSharpObjectOrCollectionInitializers;
        p.IntroduceIncrementAndDecrement = s.CSharpIntroduceIncrementAndDecrement;
        p.MakeAssignmentExpressions = s.CSharpMakeAssignmentExpressions;
        p.AlwaysGenerateExceptionVariableForCatchBlocksUnlessTypeIsObject = s.CSharpAlwaysGenerateExceptionVariableForCatchBlocksUnlessTypeIsObject;
        p.RemoveNewDelegateClass = s.CSharpRemoveNewDelegateClass;
        p.MaxArrayElements = s.CSharpMaxArrayElements;
        p.MaxStringLength = s.CSharpMaxStringLength;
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
        p.ILMaxStringLength = s.ILMaxStringLength;
        try { Analyzer.RefreshStartedRoots(); } catch { }
        try { StringSearcher.RefreshIfStarted(); } catch { }
    }

    /// <summary>Builds the baseline DebuggerSettingsOptions model from persisted settings.</summary>
    public bool DebuggerBreakAllProcesses => _settingsService.Current.DebuggerBreakAllProcesses;
    public bool DebuggerBreakAllProcessesDisabled => !DebuggerBreakAllProcesses;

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
            CallStackShowFunctionOffset = s.DebuggerCallStackShowFunctionOffset,
            CallStackLanguage = s.DebuggerCallStackLanguage,
            EvaluatorLanguage = s.DebuggerRuntimeLanguages.TryGetValue(s.DebuggerRuntimeSelection, out string? runtimeLanguage) ? runtimeLanguage : s.DebuggerEvaluatorLanguage,
            RuntimeLanguage = string.IsNullOrWhiteSpace(s.DebuggerRuntimeSelection) ? ".NET" : s.DebuggerRuntimeSelection,
            OutputCategories = new DebuggerOutputCategoryOptions(
                s.DebuggerOutputShowProgramStdout,
                s.DebuggerOutputShowProgramStderr,
                s.DebuggerOutputShowDebuggerMessages,
                s.DebuggerOutputShowModuleEvents,
                s.DebuggerOutputShowThreadEvents,
                s.DebuggerOutputShowProcessEvents,
                s.DebuggerOutputShowExceptionEvents)
            {
                ShowModuleLoadEvents = s.DebuggerOutputShowModuleLoadEvents,
                ShowModuleUnloadEvents = s.DebuggerOutputShowModuleUnloadEvents,
                ShowStepFilteringMessages = s.DebuggerOutputShowStepFilteringMessages,
                ShowMdaMessages = s.DebuggerOutputShowMdaMessages,
                ShowProcessExitEvents = s.DebuggerOutputShowProcessExitEvents,
                ShowThreadExitEvents = s.DebuggerOutputShowThreadExitEvents,
            },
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
        if (WindowsShellIntegrationService.Default.IsSupported &&
            (current.WindowsExplorerIntegration || previousSettings.WindowsExplorerIntegration != current.WindowsExplorerIntegration))
        {
            var shellResult = WindowsShellIntegrationService.Default.SetEnabled(current.WindowsExplorerIntegration);
            if (!shellResult.Success)
            {
                Output.Add(shellResult.Message, OutputLevel.Warning, "Application");
                StatusMessage = shellResult.Message;
            }
        }
        CodeDocumentViewModel.ConfigureSharedSearchState(current.FindText, current.ReplaceText, current.FindMatchCase, current.FindWholeWord, current.FindUseRegex);
        try { Search.LoadFromSettings(current); } catch { }

        _applyingSettings = true;
        try
        {
            if (!ThemeManager.ApplyConfiguredTheme(current.Theme, current.ShowAllThemes))
            {
                if (Enum.TryParse<ThemeKind>(current.Theme, ignoreCase: true, out var theme))
                    ApplyTheme(theme);
                else
                    ThemeManager.Apply(ThemeKind.Dark);
            }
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

            var replLanguageSetting = string.Equals(current.ReplLanguage, "VB", StringComparison.OrdinalIgnoreCase) ? "VB" : "C#";
            if (!string.Equals(_replLanguage, replLanguageSetting, StringComparison.Ordinal))
            {
                _replLanguage = replLanguageSetting;
                OnPropertyChanged(nameof(ReplLanguage));
                OnPropertyChanged(nameof(ReplLanguageIndex));
                OnPropertyChanged(nameof(IsVisualBasicRepl));
            }
            ApplyReplLanguageSettings(replLanguageSetting);
            OnPropertyChanged(nameof(ReplZoom));
            OnPropertyChanged(nameof(ReplEffectiveFontSize));
            NotifyActiveReplCompatibilityChanged();

            HexFontFamily = current.HexFontFamily;
            HexFontSize = current.HexFontSize;
            HexBytesPerRow = current.HexBytesPerRow;
            HexShowOffset = current.HexShowOffset;
            HexShowValues = current.HexShowValues;
            HexShowAscii = current.HexShowAscii;
            HexLowerCaseHex = current.HexLowerCaseHex;
            HexOffsetLowerCaseHex = current.HexOffsetLowerCaseHex;
            HexGroupSize = current.HexGroupSize;
            HexValueFormat = Enum.TryParse<Controls.HexValueFormat>(current.HexValueFormat, true, out var hvf) ? hvf : Controls.HexValueFormat.HexByte;
            HexOffsetFormat = Enum.TryParse<Controls.HexOffsetFormat>(current.HexOffsetFormat, true, out var hof) ? hof : Controls.HexOffsetFormat.Hex;
            HexUseRelativePositions = current.HexUseRelativePositions;
            HexBasePosition = current.HexBasePosition;
            HexOffsetBitSize = current.HexOffsetBitSize;
            HexEnableColorization = current.HexEnableColorization;
            HexHighlightCurrentLine = current.HexHighlightCurrentLine;
            HexHighlightCurrentValue = current.HexHighlightCurrentValue;
            HexHighlightActiveColumn = current.HexHighlightActiveColumn;
            HexHighlightStructureUnderMouseCursor = current.HexHighlightStructureUnderMouseCursor;
            HexShowColumnLines = current.HexShowColumnLines;
            HexColumnLine0Index = current.HexColumnLine0Index;
            HexColumnLine1Index = current.HexColumnLine1Index;
            HexColumnGroupLine0Index = current.HexColumnGroupLine0Index;
            HexColumnGroupLine1Index = current.HexColumnGroupLine1Index;
            HexHorizontalScrollBar = current.HexHorizontalScrollBar;
            HexVerticalScrollBar = current.HexVerticalScrollBar;
            HexSelectionMargin = current.HexSelectionMargin;
            HexGlyphMargin = current.HexGlyphMargin;
            HexShowZoomControl = current.HexShowZoomControl;
            HexEnableMouseWheelZoom = current.HexEnableMouseWheelZoom;
            HexRemoveExtraTextLineVerticalPixels = current.HexRemoveExtraTextLineVerticalPixels;
            HexEncodingCodePage = current.HexEncodingCodePage;
            HexSearchString = current.HexSearchString;
            HexReplaceString = current.HexReplaceString;
            HexSearchMatchCase = current.HexSearchMatchCase;
            HexSearchBigEndian = current.HexSearchBigEndian;
            HexSearchDataKind = HexSearchCatalog.TryParseName(current.HexSearchDataKind, out var hexSearchDataKind)
                ? hexSearchDataKind
                : HexDataKind.Bytes;
            DebuggerMemoryBytesPerRow = current.DebuggerMemoryBytesPerRow;
            DebuggerMemoryShowAscii = current.DebuggerMemoryShowAscii;
            DebuggerMemoryLowerCaseHex = current.DebuggerMemoryLowerCaseHex;
            DebuggerMemoryFontFamily = current.DebuggerMemoryFontFamily;
            DebuggerMemoryFontSize = current.DebuggerMemoryFontSize;
            DebuggerMemoryGroupSize = current.DebuggerMemoryGroupSize;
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
            OnPropertyChanged(nameof(DebuggerBreakAllProcesses));
            OnPropertyChanged(nameof(DebuggerBreakAllProcessesDisabled));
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
        await _dialogs.ShowMessageAsync(Localization.T("Extensions"), _extensionHost.FormatSummary());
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
        var newName = await _dialogs.PromptAsync(Localization.T("Rename"), string.Format(Localization.T("New name for {0}:"), node.DisplayName), node.Name);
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
            Output.Add(string.Format(Localization.T("Rename failed: {0}"), result.Error), OutputLevel.Error);
            StatusMessage = string.Format(Localization.T("Rename failed: {0}"), result.Error);
            await _dialogs.ShowMessageAsync(Localization.T("Rename"), result.Error ?? Localization.T("Rename failed."), isError: true);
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
            Description = string.Format(Localization.T("Renamed {0} '{1}' -> '{2}'"), node.Kind, result.OldName, result.NewName),
            BeforeSelection = metadataBeforeSelection,
            AfterSelection = DescribeNode(renamedNode ?? (Explorer.SelectedNode is { IsPlaceholder: false } vm ? vm.Node : null)),
        });
        var message = string.Format(Localization.T("Renamed {0} '{1}' -> '{2}' in {3}. Save the assembly to persist the change."), node.Kind, result.OldName, result.NewName, assembly.Name);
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

    // ---------------------------------------------------------------------
    // Scoped reload/save transaction helpers
    // ---------------------------------------------------------------------

    private sealed record ScopedTabEntry(CodeDocumentViewModel Source, TabGroupViewModel Group, int Index, bool IsActive, SavedTab Tab);
    private sealed record ScopedGroupState(TabGroupViewModel Group, CodeDocumentViewModel? ActiveDocument, int ActiveIndex);
    private sealed record ScopedTabSnapshot(TabGroupViewModel ActiveGroup, int RootIndex, bool SelectedInTarget, NodeSelection? SelectedNode, List<ScopedGroupState> Groups, List<ScopedTabEntry> Tabs);

    /// <summary>Optional replacement loader used by reload; defaults to an atomic workspace reload.</summary>
    public Func<LoadedAssembly, LoadedAssembly>? ReloadAssemblyLoaderOverride { get; set; }

    private ScopedTabSnapshot CaptureScopedTabs(LoadedAssembly assembly, bool includeModifiedEditableIl, CodeDocumentViewModel? exclude = null, bool cleanOnly = false)
    {
        var tabs = new List<ScopedTabEntry>();
        foreach (var doc in AllDocuments.Where(d => ReferenceEquals(d.Assembly, assembly) && !ReferenceEquals(d, exclude)).ToList())
        {
            if (cleanOnly && doc.IsModified)
                continue;
            if (doc.IsEditableIl && doc.IsModified && !includeModifiedEditableIl)
                continue;
            if (!doc.IsEditableIl && !doc.IsHex && doc.Node is null &&
                doc.Kind is not (CodeDocumentKind.Metadata or CodeDocumentKind.CSharp or CodeDocumentKind.IL or CodeDocumentKind.VisualBasic or CodeDocumentKind.Mixed))
                continue;
            var group = FindTabGroupForDocument(doc);
            if (group is null)
                continue;
            tabs.Add(new ScopedTabEntry(doc, group, group.Documents.IndexOf(doc),
                ReferenceEquals(group.ActiveDocument, doc), CaptureScopedSavedTab(doc, group)));
        }
        var groups = tabs.Select(t => t.Group).Distinct().Select(g =>
        {
            var active = g.ActiveDocument;
            return new ScopedGroupState(g, active, active is null ? -1 : g.Documents.IndexOf(active));
        }).ToList();
        var selectedVm = Explorer.SelectedNode;
        bool selectedInTarget = selectedVm is { IsPlaceholder: false } && ReferenceEquals(selectedVm.Node.Assembly, assembly);
        int rootIndex = Explorer.Roots.ToList().FindIndex(r => ReferenceEquals(r.Node.Assembly, assembly));
        return new ScopedTabSnapshot(ActiveTabGroup, rootIndex, selectedInTarget,
            selectedInTarget ? DescribeNode(selectedVm!.Node) : null, groups, tabs);
    }

    private SavedTab CaptureScopedSavedTab(CodeDocumentViewModel doc, TabGroupViewModel group)
    {
        var tab = new SavedTab
        {
            AssemblyPath = doc.Assembly.Path,
            NodeToken = doc.Node?.Token ?? doc.EntityToken,
            NodeFullName = doc.Node?.FullName ?? doc.Node?.Name ?? "",
            NodeKind = doc.Node?.Kind.ToString() ?? "",
            DocumentKind = doc.Kind.ToString(),
            Language = doc.Language?.ToString() ?? "",
            CaretLine = doc.CaretLine,
            CaretColumn = doc.CaretColumn,
            ScrollOffset = doc.ScrollOffset,
            IsActive = ReferenceEquals(group.ActiveDocument, doc),
            ZoomLevel = doc.ZoomLevel > 0 ? doc.ZoomLevel : TextViewerZoom,
            SelectionAnchorLine = doc.SelectionAnchorLine,
            SelectionAnchorColumn = doc.SelectionAnchorColumn,
            EditText = doc.IsEditableIl ? "\u0001editable" : "",
        };
        if (doc.IsEditableIl && !doc.IsModified)
            tab.DocumentKind = nameof(CodeDocumentKind.IL);
        if (doc.IsHex)
            tab.Language = "";
        List<NavigationEntry> back;
        List<NavigationEntry> forward;
        if (ReferenceEquals(group.ActiveDocument, doc))
        {
            back = group.BackStack.ToList();
            forward = group.ForwardStack.ToList();
        }
        else if (group.TabHistories.TryGetValue(doc, out var history))
        {
            back = history.Back.ToList();
            forward = history.Forward.ToList();
        }
        else
        {
            back = new List<NavigationEntry>();
            forward = new List<NavigationEntry>();
        }
        tab.BackHistory = back.Select(ToSavedNavigation).ToList();
        tab.ForwardHistory = forward.Select(ToSavedNavigation).ToList();
        return tab;
    }

    private async Task RestoreScopedTabsAsync(LoadedAssembly assembly, ScopedTabSnapshot snapshot)
    {
        var restored = new Dictionary<CodeDocumentViewModel, CodeDocumentViewModel>();
        foreach (var entry in snapshot.Tabs.OrderBy(t => t.Index))
        {
            if (!TabGroups.Contains(entry.Group))
                continue;
            CodeDocumentViewModel? opened;
            try { opened = await RestoreSavedTabAsync(assembly, entry.Tab); }
            catch { opened = null; }
            if (opened is null)
                continue;
            var currentGroup = FindTabGroupForDocument(opened);
            if (currentGroup is not null && !ReferenceEquals(currentGroup, entry.Group) && TabGroups.Contains(entry.Group))
                MoveDocumentToTabGroup(opened, entry.Group, insertIndex: -1, activate: false, removeEmptySource: false);
            var finalGroup = FindTabGroupForDocument(opened);
            if (finalGroup is null)
                continue;
            int desiredIndex = Math.Clamp(entry.Index, 0, finalGroup.Documents.Count - 1);
            int currentIndex = finalGroup.Documents.IndexOf(opened);
            if (currentIndex >= 0 && currentIndex != desiredIndex)
            {
                finalGroup.Documents.Move(currentIndex, desiredIndex);
                NotifyDocumentCollectionChanged(finalGroup);
            }
            opened.ZoomLevel = entry.Tab.ZoomLevel > 0 ? entry.Tab.ZoomLevel : 0;
            opened.SelectionAnchorLine = entry.Tab.SelectionAnchorLine;
            opened.SelectionAnchorColumn = entry.Tab.SelectionAnchorColumn;
            opened.CaretLine = Math.Clamp(entry.Tab.CaretLine, 1, Math.Max(1, opened.LineCount));
            opened.CaretColumn = Math.Max(1, entry.Tab.CaretColumn);
            opened.ScrollOffset = Math.Max(0, entry.Tab.ScrollOffset);
            var back = (entry.Tab.BackHistory ?? new List<SavedNavigationEntry>()).Select(FromSavedNavigation).Where(n => n is not null).Select(n => n!).ToList();
            var forward = (entry.Tab.ForwardHistory ?? new List<SavedNavigationEntry>()).Select(FromSavedNavigation).Where(n => n is not null).Select(n => n!).ToList();
            if (back.Count > 0 || forward.Count > 0)
                finalGroup.TabHistories[opened] = (back, forward);
            restored[entry.Source] = opened;
        }
        foreach (var groupState in snapshot.Groups)
        {
            var group = groupState.Group;
            if (!TabGroups.Contains(group))
                continue;
            CodeDocumentViewModel? desired = null;
            if (groupState.ActiveDocument is not null)
            {
                if (restored.TryGetValue(groupState.ActiveDocument, out var mapped))
                    desired = mapped;
                else if (group.Documents.Contains(groupState.ActiveDocument))
                    desired = groupState.ActiveDocument;
            }
            if (desired is not null && group.Documents.Contains(desired))
                ActivateDocumentInGroup(group, desired, activateGroup: false, syncExplorer: false);
            else if (group.ActiveDocument is null && group.Documents.Count > 0)
                ActivateDocumentInGroup(group, group.Documents[Math.Clamp(groupState.ActiveIndex, 0, group.Documents.Count - 1)], false, false);
        }
        if (TabGroups.Contains(snapshot.ActiveGroup) && !ReferenceEquals(ActiveTabGroup, snapshot.ActiveGroup))
            ActivateTabGroup(snapshot.ActiveGroup);
        else if (ActiveTabGroup.ActiveDocument is not null)
            SyncZoomToActiveDocument();
        OnPropertyChanged(nameof(ActiveDocument));
        OnPropertyChanged(nameof(Documents));
        OnPropertyChanged(nameof(IsWelcomeVisible));
        OnPropertyChanged(nameof(IsDocumentVisible));
        OnPropertyChanged(nameof(ActiveDocumentInfo));
        OnPropertyChanged(nameof(StatusRightText));
        UpdateWindowTitle();
        UpdateDocumentInfo();
        UpdateCaretText();
        RaiseCommandStates();
    }

    private async Task<LoadedAssembly?> ReloadAssemblyCoreAsync(LoadedAssembly assembly, bool promptToSave, bool includeModifiedEditableIlTabs = false)
    {
        var path = assembly.Path;
        if (!File.Exists(path))
        {
            var message = string.Format(Localization.T("{0} is in memory only; save it before reloading."), assembly.FileName);
            Output.Add(message, OutputLevel.Warning);
            StatusMessage = message;
            RaiseCommandStates();
            return null;
        }
        var assemblyDocs = AllDocuments.Where(d => ReferenceEquals(d.Assembly, assembly)).ToList();
        if (promptToSave && !await DocumentSaver.AskUserToSaveIfModifiedAsync(assemblyDocs, new[] { assembly }))
            return null;
        if (!Workspace.Assemblies.Contains(assembly))
        {
            var current = Workspace.FindByPath(path);
            if (current is null)
                return null;
            assembly = current;
            path = assembly.Path;
            if (!File.Exists(path))
            {
                var message = string.Format(Localization.T("{0} is in memory only; save it before reloading."), assembly.FileName);
                Output.Add(message, OutputLevel.Warning);
                StatusMessage = message;
                RaiseCommandStates();
                return null;
            }
        }
        else if (!PathsEqual(path, assembly.Path))
        {
            path = assembly.Path;
            if (!File.Exists(path))
            {
                var message = string.Format(Localization.T("{0} is in memory only; save it before reloading."), assembly.FileName);
                Output.Add(message, OutputLevel.Warning);
                StatusMessage = message;
                RaiseCommandStates();
                return null;
            }
        }
        var snapshot = CaptureScopedTabs(assembly, includeModifiedEditableIlTabs);
        LoadedAssembly reloaded;
        try
        {
            reloaded = ReloadAssemblyLoaderOverride is not null
                ? ReloadAssemblyLoaderOverride(assembly)
                : Workspace.ReloadAssembly(assembly, CreateAssemblyLoadOptions());
        }
        catch (Exception ex)
        {
            var message = string.Format(Localization.T("Failed to load '{0}': {1}"), path, ex.Message);
            Output.Add(message, OutputLevel.Error);
            StatusMessage = message;
            RaiseCommandStates();
            return null;
        }
        ClearMetadataHistory(assembly);
        RemoveAssemblyFromNavigationHistory(assembly);
        foreach (var doc in AllDocuments.Where(d => ReferenceEquals(d.Assembly, assembly)).ToList())
            CloseDocumentInternal(doc, removeEmptyGroup: false);
        Explorer.RemoveAssembly(assembly);
        Explorer.AddAssembly(reloaded);
        if (snapshot.RootIndex >= 0)
        {
            var newRoot = Explorer.Roots.FirstOrDefault(r => ReferenceEquals(r.Node.Assembly, reloaded));
            int currentIndex = newRoot is null ? -1 : Explorer.Roots.IndexOf(newRoot);
            int desiredIndex = Math.Min(snapshot.RootIndex, Explorer.Roots.Count - 1);
            if (newRoot is not null && currentIndex >= 0 && desiredIndex >= 0 && currentIndex != desiredIndex)
            {
                Explorer.Roots.RemoveAt(currentIndex);
                Explorer.Roots.Insert(desiredIndex, newRoot);
            }
        }
        if (snapshot.SelectedInTarget && snapshot.SelectedNode is not null)
        {
            var selectedNode = FindSelectionNode(reloaded, snapshot.SelectedNode);
            if (selectedNode is not null)
                Explorer.SelectNode(selectedNode);
        }
        assembly.Dispose();
        OnPropertyChanged(nameof(CurrentAssembly));
        UpdateWindowTitle();
        UpdateDocumentInfo();
        await RestoreScopedTabsAsync(reloaded, snapshot);
        RaiseCommandStates();
        return reloaded;
    }

    /// <summary>Updates path-dependent state after an assembly was persisted at a (possibly new) path.</summary>
    private void OnAssemblySavedPathChanged(LoadedAssembly assembly, string previousPath)
    {
        var currentPath = assembly.Path;
        if (!PathsEqual(previousPath, currentPath))
        {
            RemapMetadataHistoryPaths(assembly, previousPath, currentPath);
            foreach (var entry in Bookmarks.Items.Where(b => PathsEqual(b.AssemblyPath, previousPath)).ToList())
                entry.AssemblyPath = currentPath;
            foreach (var doc in AllDocuments.Where(d => ReferenceEquals(d.Assembly, assembly) && d.HexDocument is not null).ToList())
            {
                if (PathsEqual(doc.HexDocument!.Path, previousPath))
                    doc.HexDocument.Path = currentPath;
            }
            var selectedVm = Explorer.SelectedNode;
            bool selectedInAssembly = selectedVm is { IsPlaceholder: false } && ReferenceEquals(selectedVm.Node.Assembly, assembly);
            var selectedNode = selectedInAssembly ? DescribeNode(selectedVm!.Node) : null;
            assembly.RefreshTree();
            Explorer.ReplaceAssembly(assembly, selectedInAssembly ? FindSelectionNode(assembly, selectedNode) : null);
            if (selectedVm is null)
                Explorer.SelectedNode = null;
            else if (!selectedInAssembly)
                Explorer.SelectNode(selectedVm.Node);
        }
        OnPropertyChanged(nameof(CurrentAssembly));
        UpdateWindowTitle();
        UpdateDocumentInfo();
        RaiseCommandStates();
    }

    private void RemapMetadataHistoryPaths(LoadedAssembly assembly, string oldPath, string newPath)
    {
        if (!_metadataHistories.TryGetValue(assembly, out var history))
            return;
        var oldDirectory = Path.GetDirectoryName(oldPath) ?? "";
        var newDirectory = Path.GetDirectoryName(newPath) ?? "";
        string Map(string modulePath)
        {
            if (PathsEqual(modulePath, oldPath))
                return newPath;
            var moduleDirectory = Path.GetDirectoryName(modulePath) ?? "";
            if (PathsEqual(moduleDirectory, oldDirectory))
                return Path.Combine(newDirectory, Path.GetFileName(modulePath));
            return modulePath;
        }
        MetadataEditor.AssemblySnapshot? MapSnapshot(MetadataEditor.AssemblySnapshot? snapshot) =>
            snapshot is null ? null : snapshot with { ModulePaths = snapshot.ModulePaths.Select(Map).ToArray() };
        MetadataHistoryEntry MapEntry(MetadataHistoryEntry entry) => entry with
        {
            BeforeSnapshot = MapSnapshot(entry.BeforeSnapshot),
            AfterSnapshot = MapSnapshot(entry.AfterSnapshot),
        };
        for (int i = 0; i < history.Undo.Count; i++)
            history.Undo[i] = MapEntry(history.Undo[i]);
        for (int i = 0; i < history.Redo.Count; i++)
            history.Redo[i] = MapEntry(history.Redo[i]);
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
        var path = await _dialogs.PickSaveFileAsync(Localization.T("Save Assembly As"), assembly.FileName, assembly.IsExe ? ".exe" : ".dll");
        if (string.IsNullOrWhiteSpace(path))
            return;
        await SaveAssemblyToPathAsync(assembly, path);
    }

    public async Task<bool> SaveAssemblyToPathAsync(LoadedAssembly? assembly, string? path)
    {
        if (assembly is null || string.IsNullOrWhiteSpace(path))
            return false;
        var previousPath = assembly.Path;
        SetBusy(true, string.Format(Localization.T("Saving {0}…"), assembly.Name));
        StatusMessage = string.Format(Localization.T("Saving {0} to {1}…"), assembly.Name, path);
        try
        {
            await Task.Run(() => _assemblyEditor.SaveAs(assembly, path));
            OnAssemblySavedPathChanged(assembly, previousPath);
            var full = Path.GetFullPath(path);
            var message = string.Format(Localization.T("Saved {0} to {1}"), assembly.Name, full);
            Output.Add(message, OutputLevel.Success);
            StatusMessage = message;
            return true;
        }
        catch (Exception ex)
        {
            var message = string.Format(Localization.T("Save failed: {0}"), ex.Message);
            Output.Add(message, OutputLevel.Error);
            StatusMessage = message;
            await _dialogs.ShowMessageAsync(Localization.T("Save Assembly As"), message, isError: true);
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
        var previousPath = assembly.Path;
        SetBusy(true, string.Format(Localization.T("Saving {0}…"), assembly.Name));
        StatusMessage = string.Format(Localization.T("Saving {0} to {1}…"), assembly.Name, path);
        try
        {
            await Task.Run(() => _assemblyEditor.SaveAs(assembly, path, options));
            OnAssemblySavedPathChanged(assembly, previousPath);
            var full = Path.GetFullPath(path);
            var message = string.Format(Localization.T("Saved {0} to {1}"), assembly.Name, full);
            Output.Add(message, OutputLevel.Success);
            StatusMessage = message;
            return true;
        }
        catch (Exception ex)
        {
            var message = string.Format(Localization.T("Save failed: {0}"), ex.Message);
            Output.Add(message, OutputLevel.Error);
            StatusMessage = message;
            await _dialogs.ShowMessageAsync(Localization.T("Save Module"), message, isError: true);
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
        Workspace.Assemblies.Where(a => a.IsDirty || a.HasInMemoryEdits).ToList();

    public string SaveModuleMenuHeader => GetDirtyAssemblies().Count > 1 ? Localization.T("Save _Modules…") : Localization.T("Save _Module…");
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
                var discard = await _dialogs.ConfirmAsync(Localization.T("Edit IL"), Localization.T("Discard unsaved IL changes and reload the IL from the assembly?"));
                if (!discard)
                {
                    ActivateDocument(existing);
                    return existing;
                }
            }
            CloseDocument(existing);
        }

        SetBusy(true, string.Format(Localization.T("Disassembling {0}…"), assembly.Name));
        StatusMessage = string.Format(Localization.T("Disassembling {0} to editable IL…"), assembly.Name);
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
                string.Format(Localization.T("Editable IL — {0} (AsmEditor)"), assembly.Path))
            {
                IsEditableIl = true,
            };
            AddDocument(doc, key);
            ActivateDocument(doc);
            if (result.Error is not null)
            {
                Output.Add(string.Format(Localization.T("Disassembly error for {0}: {1}"), assembly.Name, result.Error), OutputLevel.Error);
                StatusMessage = string.Format(Localization.T("Disassembly error: {0}"), result.Error);
            }
            else
            {
                Output.Add(string.Format(Localization.T("Opened editable IL for {0} ({1:N0} lines). Use Save IL (Ctrl+S) to assemble and apply changes."), assembly.Name, doc.LineCount), OutputLevel.Info);
                StatusMessage = string.Format(Localization.T("Editable IL opened — {0:N0} lines. Edit, then Save IL (Ctrl+S)."), doc.LineCount);
            }
            RaiseCommandStates();
            return doc;
        }
        catch (Exception ex)
        {
            Output.Add(string.Format(Localization.T("Could not open editable IL: {0}"), ex.Message), OutputLevel.Error);
            StatusMessage = string.Format(Localization.T("Could not open editable IL: {0}"), ex.Message);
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
            var message = Localization.T("The AsmEditor extension (IL assembler) is not loaded.");
            Output.Add(message, OutputLevel.Error);
            StatusMessage = message;
            return false;
        }

        var assembly = doc.Assembly;
        var originalPath = assembly.Path;
        var originalExisted = File.Exists(originalPath);
        var source = doc.EditableText;
        var backupPath = originalPath + ".bak";
        bool backupCreated = false;
        bool fileReplaced = false;
        SetBusy(true, string.Format(Localization.T("Assembling IL for {0}…"), assembly.Name));
        StatusMessage = Localization.T("Assembling IL with Microsoft ILAsm 11…");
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
                var error = result.Error ?? Localization.T("IL assembly failed.");
                Output.Add(string.Format(Localization.T("IL assembly failed: {0}"), error), OutputLevel.Error);
                StatusMessage = string.Format(Localization.T("IL assembly failed: {0}"), error);
                await _dialogs.ShowMessageAsync(Localization.T("Edit IL"), string.Format(Localization.T("IL assembly failed:\n\n{0}"), error), isError: true);
                return false;
            }
            stagedFile = tempOutput;
            if (originalExisted)
            {
                File.Copy(originalPath, backupPath, overwrite: true);
                backupCreated = true;
            }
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
            fileReplaced = true;

            // Reload without prompting: the editable IL document is intentionally still dirty here,
            // and prompting would recurse into SaveAssemblyIlAsync and overwrite the backup we just made.
            var reloaded = await ReloadAssemblyCoreAsync(assembly, promptToSave: false, includeModifiedEditableIlTabs: true);
            if (reloaded is null)
            {
                try
                {
                    if (originalExisted && File.Exists(backupPath))
                        File.Copy(backupPath, originalPath, overwrite: true);
                    else if (!originalExisted && File.Exists(originalPath))
                        File.Delete(originalPath);
                    fileReplaced = false;
                }
                catch (Exception restoreEx)
                {
                    Output.Add(string.Format(Localization.T("Save IL failed: {0}"), restoreEx.Message), OutputLevel.Error);
                }
                var message = originalExisted && File.Exists(backupPath)
                    ? string.Format(Localization.T("Assembled IL could not be loaded. Restored backup from {0}."), backupPath)
                    : string.Format(Localization.T("Save IL failed: {0}"), Localization.T("IL assembly failed."));
                Output.Add(message, OutputLevel.Error);
                StatusMessage = message;
                await _dialogs.ShowMessageAsync(Localization.T("Edit IL"), message, isError: true);
                return false;
            }
            var newAssembly = reloaded;
            var okMessage = backupCreated
                ? string.Format(Localization.T("Assembled and applied IL to {0} ({1:0} ms). Backup: {2}"), Path.GetFileName(originalPath), result.Elapsed.TotalMilliseconds, Path.GetFileName(backupPath))
                : string.Format(Localization.T("Saved {0} to {1}"), Path.GetFileName(originalPath), originalPath);
            Output.Add(okMessage, OutputLevel.Success);
            StatusMessage = okMessage;
            Explorer.SelectNode(newAssembly.Tree);
            return true;
        }
        catch (Exception ex)
        {
            if (stagedFile is not null && File.Exists(stagedFile))
            {
                try { File.Delete(stagedFile); } catch { }
            }
            if (fileReplaced)
            {
                try
                {
                    if (originalExisted && File.Exists(backupPath))
                        File.Copy(backupPath, originalPath, overwrite: true);
                    else if (!originalExisted && File.Exists(originalPath))
                        File.Delete(originalPath);
                }
                catch (Exception restoreEx)
                {
                    Output.Add(string.Format(Localization.T("Save IL failed: {0}"), restoreEx.Message), OutputLevel.Error);
                }
            }
            var message = string.Format(Localization.T("Save IL failed: {0}"), ex.Message);
            Output.Add(message, OutputLevel.Error);
            StatusMessage = message;
            await _dialogs.ShowMessageAsync(Localization.T("Edit IL"), message, isError: true);
            return false;
        }
        finally
        {
            SetBusy(false, "");
            RaiseCommandStates();
        }
    }

    public sealed record CodeEditRequest(LoadedAssembly Assembly, int TypeToken, int? MemberToken, bool IsAddType, string Namespace, string? SuggestedName, bool AddMembersOnly = false, NewTypeOptions? NewTypeOptions = null, int MemberLineOffset = 0, bool EditAssembly = false, DecompilerLanguage Language = DecompilerLanguage.CSharp);

    public event EventHandler<CodeEditRequest>? CodeEditRequested;

    public sealed record AddTypeDialogRequest(LoadedAssembly Assembly, string DefaultNamespace, IReadOnlyList<string> Namespaces, string? SuggestedName, DecompilerLanguage Language = DecompilerLanguage.CSharp);

    public event EventHandler<AddTypeDialogRequest>? AddTypeDialogRequested;

    /// <summary>Opens the Edit Code window for a new type described by the Add Type dialog.</summary>
    public void OpenAddTypeEditor(LoadedAssembly assembly, NewTypeOptions options, DecompilerLanguage language = DecompilerLanguage.CSharp)
    {
        if (options is null)
            return;
        var ns = options.Namespace ?? "";
        CodeEditRequested?.Invoke(this, new CodeEditRequest(assembly, 0, null, true, ns, options.Name, NewTypeOptions: options, Language: language));
    }

    public AsyncRelayCommand EditClassCSharpCommand { get; private set; } = null!;
    public AsyncRelayCommand EditMethodCSharpCommand { get; private set; } = null!;
    public AsyncRelayCommand AddClassMembersCSharpCommand { get; private set; } = null!;
    public AsyncRelayCommand AddClassCSharpCommand { get; private set; } = null!;
    public AsyncRelayCommand EditClassVBCommand { get; private set; } = null!;
    public AsyncRelayCommand EditMethodVBCommand { get; private set; } = null!;
    public AsyncRelayCommand AddClassMembersVBCommand { get; private set; } = null!;
    public AsyncRelayCommand AddClassVBCommand { get; private set; } = null!;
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
    public bool RequestCodeEdit(AssemblyTreeNode? node, bool methodContext, int memberLineOffset = 0, DecompilerLanguage language = DecompilerLanguage.CSharp)
    {
        if (node is null || node.Token == 0)
            return false;
        if (node.Kind == AssemblyNodeKind.Type)
        {
            if (methodContext)
                return false;
            CodeEditRequested?.Invoke(this, new CodeEditRequest(node.Assembly, node.Token, null, false, "", null, Language: language));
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
            CodeEditRequested?.Invoke(this, new CodeEditRequest(node.Assembly, (int)declaring.MDToken.Raw, memberToken, false, "", null, MemberLineOffset: lineOffset, Language: language));
            return true;
        }
        return false;
    }

    /// <summary>Opens the Add Class Members skeleton for the selected type or member's declaring type.</summary>
    public bool RequestAddClassMembers(AssemblyTreeNode? node, DecompilerLanguage language = DecompilerLanguage.CSharp)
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
        CodeEditRequested?.Invoke(this, new CodeEditRequest(node.Assembly, typeToken, null, false, "", null, AddMembersOnly: true, Language: language));
        return true;
    }

    private Task EditClassCSharpAsync() => EditClassCodeAsync(DecompilerLanguage.CSharp);
    private Task EditMethodCSharpAsync() => EditMethodCodeAsync(DecompilerLanguage.CSharp);
    private Task AddClassMembersCSharpAsync() => AddClassMembersCodeAsync(DecompilerLanguage.CSharp);
    private Task AddClassCSharpAsync() => AddClassCodeAsync(DecompilerLanguage.CSharp);
    private Task EditClassVBAsync() => EditClassCodeAsync(DecompilerLanguage.VisualBasic);
    private Task EditMethodVBAsync() => EditMethodCodeAsync(DecompilerLanguage.VisualBasic);
    private Task AddClassMembersVBAsync() => AddClassMembersCodeAsync(DecompilerLanguage.VisualBasic);
    private Task AddClassVBAsync() => AddClassCodeAsync(DecompilerLanguage.VisualBasic);

    private static string CodeLanguageName(DecompilerLanguage language) => language == DecompilerLanguage.VisualBasic ? "VB" : "C#";

    private Task EditClassCodeAsync(DecompilerLanguage language)
    {
        var target = ResolveCodeEditTarget(requireMember: false);
        if (target is null)
        {
            StatusMessage = string.Format(Localization.T("Select a type or member in Assembly Explorer to edit its {0} code."), CodeLanguageName(language));
            return Task.CompletedTask;
        }
        CodeEditRequested?.Invoke(this, new CodeEditRequest(target.Value.Assembly, target.Value.TypeToken, null, false, "", null, Language: language));
        return Task.CompletedTask;
    }

    private Task EditMethodCodeAsync(DecompilerLanguage language)
    {
        var target = ResolveCodeEditTarget(requireMember: true);
        if (target is null)
        {
            StatusMessage = string.Format(Localization.T("Select a method, property, field or event to edit its declaring type in {0}."), CodeLanguageName(language));
            return Task.CompletedTask;
        }
        int lineOffset = 0;
        var doc = ActiveDocument;
        if (target.Value.MemberToken is { } memberToken && doc is not null &&
            doc.Kind == (language == DecompilerLanguage.VisualBasic ? CodeDocumentKind.VisualBasic : CodeDocumentKind.CSharp) && !doc.IsEditableIl &&
            ResolveActiveDocumentMemberNode() is { } activeMember && activeMember.Token == memberToken)
        {
            lineOffset = GetMemberSourceLineOffset(doc, memberToken, doc.CaretLine);
        }
        CodeEditRequested?.Invoke(this, new CodeEditRequest(target.Value.Assembly, target.Value.TypeToken, target.Value.MemberToken, false, "", null, MemberLineOffset: lineOffset, Language: language));
        return Task.CompletedTask;
    }

    private Task AddClassMembersCodeAsync(DecompilerLanguage language)
    {
        var target = ResolveCodeEditTarget(requireMember: false);
        if (target is null)
        {
            StatusMessage = Localization.T("Select a type or member in Assembly Explorer to add members to its class.");
            return Task.CompletedTask;
        }
        CodeEditRequested?.Invoke(this, new CodeEditRequest(target.Value.Assembly, target.Value.TypeToken, null, false, "", null, AddMembersOnly: true, Language: language));
        return Task.CompletedTask;
    }

    private Task AddClassCodeAsync(DecompilerLanguage language)
    {
        var assembly = CurrentAssembly;
        if (assembly is null)
        {
            StatusMessage = Localization.T("Open an assembly before adding a class.");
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
            AddTypeDialogRequested.Invoke(this, new AddTypeDialogRequest(assembly, ns, namespaces, "", language));
            return Task.CompletedTask;
        }

        CodeEditRequested?.Invoke(this, new CodeEditRequest(assembly, 0, null, true, ns, "", Language: language));
        return Task.CompletedTask;
    }

    /// <summary>Ctrl+click navigation: jump to the definition of the symbol at a 0-based position.</summary>
    public async Task<bool> NavigateToSymbolAsync(CodeDocumentViewModel doc, int lineIndex, int columnIndex, bool newTab = true)
    {
        var contextNode = doc.Node ?? (doc.EntityToken != 0 ? doc.Assembly.FindNodeByToken(doc.EntityToken) : null);
        var others = Workspace.Assemblies.Where(a => !ReferenceEquals(a, doc.Assembly)).ToList();
        var assembly = doc.Assembly;
        var textSnapshot = doc.Text;
        StatusMessage = Localization.T("Resolving symbol…");
        SymbolNavigationTarget? target;
        try
        {
            target = await Task.Run(() => _symbolNavigator.Resolve(assembly, contextNode, textSnapshot, lineIndex, columnIndex, others));
        }
        catch (Exception ex)
        {
            StatusMessage = string.Format(Localization.T("Go to definition failed: {0}"), ex.Message);
            return false;
        }
        if (target is null)
        {
            StatusMessage = Localization.T("No definition found for the symbol under the cursor.");
            return false;
        }
        if (target.SameDocument && target.CaretLine > 0)
        {
            doc.RequestCaretMove(target.CaretLine, target.CaretColumn > 0 ? target.CaretColumn : 1);
            StatusMessage = string.Format(Localization.T("Go to definition: {0} (line {1})"), target.DisplayName ?? Localization.T("local/parameter"), target.CaretLine);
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
                    StatusMessage = string.Format(Localization.T("Loading {0}…"), Path.GetFileName(runtimePath));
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
                StatusMessage = string.Format(Localization.T("Go to definition failed: {0}"), ex.Message);
                return false;
            }
        }
        if (resolvedAssembly is null || resolvedNode is null)
        {
            StatusMessage = Localization.T("No definition found for the symbol under the cursor.");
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
            StatusMessage = string.Format(Localization.T("Go to definition: {0}"), target.DisplayName ?? resolvedNode.DisplayName);
            return true;
        }
        StatusMessage = Localization.T("No definition found for the symbol under the cursor.");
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
        var message = string.Format(Localization.T("Applied C# changes to {0}. Save the assembly (File → Save Assembly As…, Ctrl+Shift+S) to persist them."), assembly.Name);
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
            return Task.FromResult(MetadataEditResult.Fail(Localization.T("No module is selected.")));
        var before = CaptureMetadataBefore(assembly);
        var selection = DescribeNode(assembly.Tree);
        var result = _metadataEditor.ConvertNetModuleToAssembly(assembly);
        if (!result.Success)
        {
            Output.Add(string.Format(Localization.T("Convert to assembly failed: {0}"), result.Error), OutputLevel.Error);
            StatusMessage = string.Format(Localization.T("Convert to assembly failed: {0}"), result.Error);
            return Task.FromResult(result);
        }
        CompleteMetadataEdit(assembly, result, before, string.Format(Localization.T("Converted netmodule '{0}' to an assembly"), assembly.ModuleName), selection);
        return Task.FromResult(result);
    }

    private Task ConvertNetModuleToAssemblyAsync() => ConvertNetModuleToAssemblyAsync(null);

    public Task<MetadataEditResult> ConvertAssemblyToNetModuleAsync(LoadedAssembly? assembly = null)
    {
        assembly ??= ResolveConversionAssembly();
        if (assembly is null)
            return Task.FromResult(MetadataEditResult.Fail(Localization.T("No assembly is selected.")));
        var before = CaptureMetadataBefore(assembly);
        var selection = DescribeNode(assembly.Tree);
        var result = _metadataEditor.ConvertAssemblyToNetModule(assembly);
        if (!result.Success)
        {
            Output.Add(string.Format(Localization.T("Convert to netmodule failed: {0}"), result.Error), OutputLevel.Error);
            StatusMessage = string.Format(Localization.T("Convert to netmodule failed: {0}"), result.Error);
            return Task.FromResult(result);
        }
        CompleteMetadataEdit(assembly, result, before, string.Format(Localization.T("Converted assembly '{0}' to a netmodule"), assembly.Assembly?.Name), selection);
        return Task.FromResult(result);
    }

    private Task ConvertAssemblyToNetModuleAsync() => ConvertAssemblyToNetModuleAsync(null);

    public async Task<MetadataEditResult> MergeWithAssemblyAsync(LoadedAssembly? targetAssembly, byte[] sourceModuleBytes, byte[]? sourcePdbBytes = null)
    {
        targetAssembly ??= ResolveConversionAssembly();
        if (targetAssembly is null)
            return MetadataEditResult.Fail(Localization.T("No assembly is selected."));
        var before = CaptureMetadataBefore(targetAssembly);
        var selection = DescribeNode(targetAssembly.Tree);
        var result = _metadataEditor.MergeWithAssembly(targetAssembly, sourceModuleBytes, sourcePdbBytes);
        if (!result.Success)
        {
            Output.Add(string.Format(Localization.T("Merge failed: {0}"), result.Error), OutputLevel.Error);
            StatusMessage = string.Format(Localization.T("Merge failed: {0}"), result.Error);
            return result;
        }
        if (result.Warnings is { Count: > 0 })
        {
            foreach (var warning in result.Warnings)
                Output.Add(string.Format("{0}: {1}", Localization.T("Warning"), warning), OutputLevel.Warning);
        }
        CompleteMetadataEdit(targetAssembly, result, before, result.FullName ?? Localization.T("Merged with assembly"), selection);
        return result;
    }

    public async Task<MetadataEditResult> MergeWithAssemblyAsync(LoadedAssembly? targetAssembly, string sourcePath)
    {
        if (string.IsNullOrWhiteSpace(sourcePath) || !File.Exists(sourcePath))
            return MetadataEditResult.Fail(string.Format(Localization.T("Merge source file not found: {0}"), sourcePath));
        var sourceBytes = await File.ReadAllBytesAsync(sourcePath);
        var pdbBytes = ModuleMerger.TryReadPdb(sourceBytes, sourcePath);
        return await MergeWithAssemblyAsync(targetAssembly, sourceBytes, pdbBytes);
    }

    private async Task MergeWithAssemblyAsync()
    {
        var target = ResolveConversionAssembly();
        if (target is null)
            return;
        string[]? files;
        try { files = await _dialogs.PickFilesAsync(Localization.T("Merge with Assembly")); }
        catch (Exception ex)
        {
            StatusMessage = string.Format(Localization.T("Merge failed: {0}"), ex.Message);
            return;
        }
        if (files is null || files.Length == 0)
            return;
        var result = await MergeWithAssemblyAsync(target, files[0]);
        if (!result.Success)
            await _dialogs.ShowMessageAsync(Localization.T("Merge with Assembly"), result.Error ?? Localization.T("Merge failed."), isError: true);
    }

    private Task EditAssemblyAttributesCodeAsync() => EditAssemblyAttributesCodeAsync(DecompilerLanguage.CSharp);
    private Task EditAssemblyAttributesVBAsync() => EditAssemblyAttributesCodeAsync(DecompilerLanguage.VisualBasic);

    private Task EditAssemblyAttributesCodeAsync(DecompilerLanguage language)
    {
        var assembly = ResolveMetadataAssembly();
        if (assembly is null)
        {
            StatusMessage = Localization.T("Open an assembly before editing its assembly attributes.");
            return Task.CompletedTask;
        }
        CodeEditRequested?.Invoke(this, new CodeEditRequest(assembly, 0, null, false, "", null, EditAssembly: true, Language: language));
        return Task.CompletedTask;
    }

    public sealed record NetModuleOptionsDialogRequest(LoadedAssembly Assembly);
    public event EventHandler<NetModuleOptionsDialogRequest>? NetModuleOptionsDialogRequested;

    public Task<MetadataEditResult> AddNewNetModuleToAssemblyAsync(LoadedAssembly? assembly, string name, Guid mvid, ClrVersion clrVersion = ClrVersion.DefaultVersion) =>
        AddNewNetModuleToAssemblyAsync(assembly, new CreateNetModuleOptions { Name = name, Mvid = mvid, ClrVersion = clrVersion });

    public Task<MetadataEditResult> AddNewNetModuleToAssemblyAsync(LoadedAssembly? assembly, CreateNetModuleOptions options)
    {
        assembly ??= ResolveMetadataAssembly();
        if (assembly is null)
            return Task.FromResult(MetadataEditResult.Fail(Localization.T("No assembly is selected.")));
        if (options is null)
            return Task.FromResult(MetadataEditResult.Fail(Localization.T("NetModule options are required.")));
        var before = CaptureMetadataBefore(assembly);
        var selection = DescribeNode(assembly.Tree);
        var result = _metadataEditor.AddNewNetModuleToAssembly(assembly, options);
        if (!result.Success)
        {
            Output.Add(string.Format(Localization.T("Add netmodule failed: {0}"), result.Error), OutputLevel.Error);
            StatusMessage = string.Format(Localization.T("Add netmodule failed: {0}"), result.Error);
            return Task.FromResult(result);
        }
        CompleteMetadataEdit(assembly, result, before, string.Format(Localization.T("Added netmodule '{0}' to assembly '{1}'"), options.Name, assembly.Name), selection);
        return Task.FromResult(result);
    }

    private async Task AddNewNetModuleToAssemblyAsync()
    {
        var assembly = ResolveMetadataAssembly();
        if (assembly?.Assembly is null)
        {
            StatusMessage = Localization.T("Select an assembly before adding a netmodule.");
            return;
        }
        if (NetModuleOptionsDialogRequested is not null)
        {
            NetModuleOptionsDialogRequested.Invoke(this, new NetModuleOptionsDialogRequest(assembly));
            return;
        }
        var name = await _dialogs.PromptAsync(Localization.T("Add New NetModule"), Localization.T("NetModule name:"), "MyNetModule.netmodule", Localization.T("Simple name"));
        if (string.IsNullOrWhiteSpace(name))
            return;
        await AddNewNetModuleToAssemblyAsync(assembly, name!.Trim(), Guid.NewGuid());
    }

    public Task<MetadataEditResult> AddExistingNetModuleToAssemblyAsync(LoadedAssembly? assembly, string netModulePath)
    {
        assembly ??= ResolveMetadataAssembly();
        if (assembly is null)
            return Task.FromResult(MetadataEditResult.Fail(Localization.T("No assembly is selected.")));
        var before = CaptureMetadataBefore(assembly);
        var selection = DescribeNode(assembly.Tree);
        var result = _metadataEditor.AddExistingNetModuleToAssembly(assembly, netModulePath);
        if (!result.Success)
        {
            Output.Add(string.Format(Localization.T("Add existing netmodule failed: {0}"), result.Error), OutputLevel.Error);
            StatusMessage = string.Format(Localization.T("Add existing netmodule failed: {0}"), result.Error);
            return Task.FromResult(result);
        }
        CompleteMetadataEdit(assembly, result, before, string.Format(Localization.T("Added netmodule '{0}' to assembly '{1}'"), Path.GetFileName(netModulePath), assembly.Name), selection);
        return Task.FromResult(result);
    }

    private async Task AddExistingNetModuleToAssemblyAsync()
    {
        var assembly = ResolveMetadataAssembly();
        if (assembly?.Assembly is null)
        {
            StatusMessage = Localization.T("Select an assembly before adding a netmodule.");
            return;
        }
        string[]? files;
        try { files = await _dialogs.PickFilesAsync(Localization.T("Add Existing NetModule")); }
        catch (Exception ex)
        {
            StatusMessage = string.Format(Localization.T("Add existing netmodule failed: {0}"), ex.Message);
            return;
        }
        if (files is null || files.Length == 0)
            return;
        var result = await AddExistingNetModuleToAssemblyAsync(assembly, files[0]);
        if (!result.Success)
            await _dialogs.ShowMessageAsync(Localization.T("Add Existing NetModule"), result.Error ?? Localization.T("Add netmodule failed."), isError: true);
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
            return Task.FromResult(MetadataEditResult.Fail(Localization.T("No assembly is selected.")));
        var before = CaptureMetadataBefore(assembly);
        var selection = DescribeNode(assembly.Tree);
        var result = _metadataEditor.RemoveNetModuleFromAssembly(assembly, moduleName);
        if (!result.Success)
        {
            Output.Add(string.Format(Localization.T("Remove netmodule failed: {0}"), result.Error), OutputLevel.Error);
            StatusMessage = string.Format(Localization.T("Remove netmodule failed: {0}"), result.Error);
            return Task.FromResult(result);
        }
        CompleteMetadataEdit(assembly, result, before, string.Format(Localization.T("Removed netmodule '{0}' from assembly '{1}'"), moduleName, assembly.Name), selection);
        return Task.FromResult(result);
    }

    private async Task RemoveSelectedNetModuleFromAssemblyAsync()
    {
        var node = ResolveRemovableNetModuleNode();
        if (node?.MetadataObject is not ModuleDef module)
            return;
        var assembly = node.Assembly;
        if (!await DocumentSaver.AskUserToSaveIfModifiedAsync(
                AllDocuments.Where(d => ReferenceEquals(d.Assembly, assembly)).ToList(), new[] { assembly }))
            return;
        if (!await _dialogs.ConfirmAsync(Localization.T("Remove NetModule"), string.Format(Localization.T("Remove netmodule '{0}' from assembly '{1}'?"), module.Name, assembly.Name)))
            return;
        await RemoveNetModuleFromAssemblyAsync(assembly, module.Name?.String ?? node.Name);
    }

    // ---------------------------------------------------------------------
    // Metadata editing (AsmEditor dialogs, commands, undo/redo)
    // ---------------------------------------------------------------------

    private readonly MetadataEditor _metadataEditor = new();
    private readonly Dictionary<LoadedAssembly, MetadataHistory> _metadataHistories = new();

    private sealed record MetadataHistoryEntry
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
    public AsyncRelayCommand CreateBitmapResourceCommand { get; private set; } = null!;
    public AsyncRelayCommand CreateIconResourceCommand { get; private set; } = null!;
    public AsyncRelayCommand CreateImageListStreamerResourceCommand { get; private set; } = null!;
    public AsyncRelayCommand RenameNamespaceCommand { get; private set; } = null!;
    public AsyncRelayCommand MoveNamespaceTypesToEmptyCommand { get; private set; } = null!;
    public AsyncRelayCommand DeleteNamespaceCommand { get; private set; } = null!;
    public RelayCommand UndoMetadataEditCommand { get; private set; } = null!;
    public RelayCommand RedoMetadataEditCommand { get; private set; } = null!;
    public AsyncRelayCommand ConvertNetModuleToAssemblyCommand { get; private set; } = null!;
    public AsyncRelayCommand ConvertAssemblyToNetModuleCommand { get; private set; } = null!;
    public AsyncRelayCommand MergeWithAssemblyCommand { get; private set; } = null!;
    public AsyncRelayCommand EditAssemblyAttributesCodeCommand { get; private set; } = null!;
    public AsyncRelayCommand EditAssemblyAttributesVBCommand { get; private set; } = null!;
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
        EditResourceCommand = new AsyncRelayCommand(EditResourceAsync, () => ResolveMetadataNode() is { } n && (n.MetadataObject is Resource or ResourceElementRef));
        DeleteResourceCommand = new AsyncRelayCommand(() => DeleteMetadataNodeAsync(MetadataEntityKind.Resource), () => ResolveResourceNode() is not null);
        CreateBitmapResourceCommand = new AsyncRelayCommand(() => CreateBitmapResourceAsync(Explorer.SelectedNode?.Node), () => ResolveMetadataAssembly() is not null);
        CreateIconResourceCommand = new AsyncRelayCommand(() => CreateIconResourceAsync(Explorer.SelectedNode?.Node), () => ResolveMetadataAssembly() is not null);
        CreateImageListStreamerResourceCommand = new AsyncRelayCommand(() => CreateImageListStreamerResourceAsync(Explorer.SelectedNode?.Node), () => ResolveMetadataAssembly() is not null);
        RenameNamespaceCommand = new AsyncRelayCommand(RenameNamespaceAsync, () => ResolveNamespaceNode() is not null);
        MoveNamespaceTypesToEmptyCommand = new AsyncRelayCommand(MoveNamespaceTypesToEmptyAsync, () => CanMoveNamespaceTypesToEmpty());
        DeleteNamespaceCommand = new AsyncRelayCommand(DeleteNamespaceAsync, () => ResolveNamespaceNode() is not null);
        UndoMetadataEditCommand = new RelayCommand(UndoMetadataEdit, () => CanUndoMetadataEdit());
        RedoMetadataEditCommand = new RelayCommand(RedoMetadataEdit, () => CanRedoMetadataEdit());
        ConvertNetModuleToAssemblyCommand = new AsyncRelayCommand(ConvertNetModuleToAssemblyAsync, () => CanConvertNetModuleToAssembly());
        ConvertAssemblyToNetModuleCommand = new AsyncRelayCommand(ConvertAssemblyToNetModuleAsync, () => CanConvertAssemblyToNetModule());
        MergeWithAssemblyCommand = new AsyncRelayCommand(MergeWithAssemblyAsync, () => ResolveMetadataAssembly() is not null);
        EditAssemblyAttributesCodeCommand = new AsyncRelayCommand(EditAssemblyAttributesCodeAsync, () => ResolveMetadataAssembly() is not null);
        EditAssemblyAttributesVBCommand = new AsyncRelayCommand(EditAssemblyAttributesVBAsync, () => ResolveMetadataAssembly() is not null);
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
            StatusMessage = Localization.T("IL Instructions dialog host is not attached.");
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
            StatusMessage = Localization.T("Select a method with a CIL body in Assembly Explorer to edit its IL instructions.");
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
            var error = result.Error ?? Localization.T("IL edit failed.");
            Output.Add(string.Format(Localization.T("Edit IL instructions failed: {0}"), error), OutputLevel.Error);
            StatusMessage = string.Format(Localization.T("Edit IL instructions failed: {0}"), error);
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
        CompleteMetadataEdit(assembly, meta, before, string.Format(Localization.T("Edited IL body of {0}"), result.MethodFullName), selection);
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
            StatusMessage = Localization.T("Select a method with a CIL body in Assembly Explorer to replace its body with a stub.");
            return Task.CompletedTask;
        }
        var assembly = node.Assembly;
        var before = CaptureMetadataBefore(assembly);
        var selection = DescribeNode(node);
        var display = node.DisplayName;
        var result = MethodBodyCommands.ReplaceMethodBodyWithStub(assembly, node.Token, kind);
        if (!result.Success)
        {
            var error = result.Error ?? Localization.T("Stub replacement failed.");
            Output.Add(string.Format(Localization.T("Replace method body failed: {0}"), error), OutputLevel.Error);
            StatusMessage = string.Format(Localization.T("Replace method body failed: {0}"), error);
            return Task.CompletedTask;
        }
        var meta = new MetadataEditResult(true, null, result.MethodToken, result.MethodFullName, result.EditedBytes);
        CompleteMetadataEdit(assembly, meta, before, string.Format(Localization.T("Replaced method body of {0} with {1} stub"), display, kind), selection);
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
        vm.Workspace = Workspace;
        ActiveMetadataViewModel = vm;
        if (MetadataDialogRequested is null)
        {
            StatusMessage = string.Format(Localization.T("{0}: metadata dialog host is not attached."), vm.Title);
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
            StatusMessage = Localization.T("Open an assembly before editing its module metadata.");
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
        var files = await _dialogs.PickFilesAsync(Localization.T("Create File Resource"));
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
                await _dialogs.ShowMessageAsync(Localization.T("Create File Resource"), string.Format(Localization.T("Error reading files: {0}"), ex.Message), isError: true);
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
                var error = result.Error ?? Localization.T("Create Resource failed.");
                Output.Add(string.Format(Localization.T("Create File Resource failed: {0}"), error), OutputLevel.Error);
                StatusMessage = string.Format(Localization.T("Create File Resource failed: {0}"), error);
                await _dialogs.ShowMessageAsync(Localization.T("Create File Resource"), error, isError: true);
                return;
            }
            CompleteMetadataEdit(assembly, result, before, string.Format(Localization.T("Created resource '{0}'"), name), null);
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

    private async Task EditResourceAsync()
    {
        var node = ResolveMetadataNode();
        if (node?.MetadataObject is ResourceElementRef)
        {
            await RequestEditResourceElementAsync(node);
            return;
        }
        if (node is null || node.MetadataObject is not Resource resource)
        {
            StatusMessage = Localization.T("Select a resource in Assembly Explorer to edit it.");
            return;
        }
        RequestMetadataDialog(MetadataEditorViewModel.ForEditResource(node.Assembly, resource.Name?.String ?? node.Name, node.Module), node.Assembly);
    }

    private Task RenameNamespaceAsync()
    {
        var node = ResolveNamespaceNode();
        if (node is null)
        {
            StatusMessage = Localization.T("Select a namespace in Assembly Explorer to rename it.");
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
            var error = result.Error ?? Localization.T("Move types failed.");
            Output.Add(string.Format(Localization.T("Move Types failed: {0}"), error), OutputLevel.Error);
            StatusMessage = string.Format(Localization.T("Move Types failed: {0}"), error);
            await _dialogs.ShowMessageAsync(Localization.T("Move Types to Empty Namespace"), error, isError: true);
            return;
        }
        CompleteMetadataEdit(assembly, result, before, string.Format(Localization.T("Moved types from '{0}' to the global namespace"), ns), selection);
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
            var error = result.Error ?? Localization.T("Delete Namespace failed.");
            Output.Add(string.Format(Localization.T("Delete Namespace failed: {0}"), error), OutputLevel.Error);
            StatusMessage = string.Format(Localization.T("Delete Namespace failed: {0}"), error);
            await _dialogs.ShowMessageAsync(Localization.T("Delete Namespace"), error, isError: true);
            return;
        }
        CompleteMetadataEdit(assembly, result, before, string.Format(Localization.T("Deleted namespace '{0}'"), ns), selection);
    }

    private Task CreateTypeAsync()
    {
        var assembly = ResolveMetadataAssembly();
        if (assembly is null)
        {
            StatusMessage = Localization.T("Open an assembly before creating a type.");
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
            StatusMessage = Localization.T("Select a type (or one of its members) to create a nested type.");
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
            StatusMessage = Localization.T("Select a type in Assembly Explorer to edit its metadata.");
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
            StatusMessage = Localization.T("Select a type in Assembly Explorer to duplicate it.");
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
            StatusMessage = string.Format(Localization.T("Select a type to create a {0}."), kind.ToString().ToLowerInvariant());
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
            StatusMessage = string.Format(Localization.T("Select a {0} in Assembly Explorer to edit its metadata."), kind.ToString().ToLowerInvariant());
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
            StatusMessage = string.Format(Localization.T("Select a {0} in Assembly Explorer to duplicate it."), kind.ToString().ToLowerInvariant());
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
            StatusMessage = Localization.T("Open an assembly before editing its manifest.");
            return Task.CompletedTask;
        }
        if (assembly.Assembly is null)
        {
            StatusMessage = Localization.T("The loaded module has no assembly manifest.");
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
            var error = result.Error ?? Localization.T("Metadata edit failed.");
            Output.Add(string.Format(Localization.T("{0} failed: {1}"), viewModel.Title, error), OutputLevel.Error);
            StatusMessage = string.Format(Localization.T("{0} failed: {1}"), viewModel.Title, error);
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
            StatusMessage = string.Format(Localization.T("Select a {0} to delete."), kind.ToString().ToLowerInvariant());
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
                MetadataEntityKind.Type => Localization.T("There could be code in some assembly that references this type. Are you sure you want to delete the type?"),
                MetadataEntityKind.Method => Localization.T("There could be code in some assembly that references this method. Are you sure you want to delete the method?"),
                _ => Localization.T("There could be code in some assembly that references this field. Are you sure you want to delete the field?"),
            };
            if (!await _dialogs.ConfirmAsync(string.Format(Localization.T("Delete {0}"), kind), prompt))
            {
                StatusMessage = string.Format(Localization.T("Delete {0} canceled."), kind);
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
            _ => MetadataEditResult.Fail(Localization.T("Unknown metadata entity.")),
        };
        if (!result.Success)
        {
            var error = result.Error ?? Localization.T("Delete failed.");
            Output.Add(string.Format(Localization.T("Delete {0} failed: {1}"), kind, error), OutputLevel.Error);
            StatusMessage = string.Format(Localization.T("Delete {0} failed: {1}"), kind, error);
            await _dialogs.ShowMessageAsync(string.Format(Localization.T("Delete {0}"), kind), error, isError: true);
            return;
        }
        CompleteMetadataEdit(assembly, result, before, string.Format(Localization.T("Deleted {0} '{1}'"), kind, oldName), beforeSelection);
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
        var message = string.Format(Localization.T("{0} in {1}. Save the assembly to persist the change."), description, assembly.Name);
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
        var message = string.Format(Localization.T("Undid: {0}"), entry.Description);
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
        var message = string.Format(Localization.T("Redid: {0}"), entry.Description);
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
        var path = await _dialogs.PickSaveFileAsync(Localization.T("Save Output"), "Output.txt", extension);
        if (string.IsNullOrWhiteSpace(path))
            return;
        try
        {
            await File.WriteAllTextAsync(path, Output.GetSelectedSourceText());
            Output.Add(string.Format(Localization.T("Saved output ({0}) to {1}"), Output.SelectedSource, path), OutputLevel.Success);
            StatusMessage = string.Format(Localization.T("Saved output to {0}"), path);
        }
        catch (Exception ex)
        {
            await _dialogs.ShowMessageAsync(Localization.T("Save Output"), string.Format(Localization.T("Failed to save '{0}': {1}"), path, ex.Message), isError: true);
            StatusMessage = string.Format(Localization.T("Save output failed: {0}"), ex.Message);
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
        StatusMessage = Localization.T("Copied output to the clipboard.");
    }

    // ---------------------------------------------------------------------
    // Interactive scripting (independent C# / VB REPL tool windows)
    // ---------------------------------------------------------------------

    private string _replLanguage = "C#";
    private bool _replInitialized;

    public ReplSessionViewModel CSharpRepl { get; private set; } = null!;
    public ReplSessionViewModel VisualBasicRepl { get; private set; } = null!;

    public ReplSessionViewModel ActiveRepl =>
        string.Equals(_replLanguage, "VB", StringComparison.OrdinalIgnoreCase) ? VisualBasicRepl : CSharpRepl;

    public ReplHistory ReplHistory => ActiveRepl.ReplHistory;
    public ObservableCollection<ReplOutputLine> ScriptOutputLines => ActiveRepl.ScriptOutputLines;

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
            OnPropertyChanged(nameof(ActiveRepl));
            NotifyActiveReplCompatibilityChanged();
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
        ReplLanguage = normalized;
        _settingsService.Current.ReplLanguage = normalized;
        ApplyReplLanguageSettings(normalized);
        StatusMessage = string.Format(Localization.T("{0} Interactive selected."), normalized);
        SaveSettings();
    }

    private void ApplyReplLanguageSettings(string language)
    {
        var s = _settingsService.Current;
        CSharpRepl?.ApplyPerLanguageSettings(s);
        VisualBasicRepl?.ApplyPerLanguageSettings(s);
    }

    public string ScriptCode
    {
        get => ActiveRepl?.ScriptCode ?? "";
        set { if (ActiveRepl is not null) ActiveRepl.ScriptCode = value; }
    }

    public string ScriptOutput => ActiveRepl?.ScriptOutput ?? "";
    public bool IsScriptRunning => ActiveRepl?.IsScriptRunning ?? false;
    public bool CanRunScript => ActiveRepl?.CanRunScript ?? false;
    public string ScriptStatus => ActiveRepl?.ScriptStatus ?? "";
    public bool IsScriptingAvailable => _extensionHost.GetAll<IScriptingExtension>().Any();
    public string ScriptingUnavailableMessage => IsScriptingAvailable ? "" : Localization.T("The Scripting extension is not loaded.");

    public string ReplFontFamily
    {
        get => ActiveRepl?.ReplFontFamily ?? AppSettings.DefaultReplFontFamily;
        set { if (ActiveRepl is not null) ActiveRepl.ReplFontFamily = value; }
    }
    public FontFamily ReplFontFamilyValue => ActiveRepl?.ReplFontFamilyValue ?? new FontFamily(AppSettings.DefaultReplFontFamily);
    public double ReplFontSize
    {
        get => ActiveRepl?.ReplFontSize ?? 12.5;
        set { if (ActiveRepl is not null) ActiveRepl.ReplFontSize = value; }
    }
    public bool ReplWordWrap
    {
        get => ActiveRepl?.ReplWordWrap ?? true;
        set { if (ActiveRepl is not null) ActiveRepl.ReplWordWrap = value; }
    }
    public TextWrapping ReplTextWrapping => ActiveRepl?.ReplTextWrapping ?? TextWrapping.Wrap;
    public bool ReplLineNumbers
    {
        get => ActiveRepl?.ReplLineNumbers ?? true;
        set { if (ActiveRepl is not null) ActiveRepl.ReplLineNumbers = value; }
    }
    public bool ReplHighlightCurrentLine
    {
        get => ActiveRepl?.ReplHighlightCurrentLine ?? true;
        set { if (ActiveRepl is not null) ActiveRepl.ReplHighlightCurrentLine = value; }
    }
    public int ReplTabSize
    {
        get => ActiveRepl?.ReplTabSize ?? 4;
        set { if (ActiveRepl is not null) ActiveRepl.ReplTabSize = value; }
    }
    public int ReplIndentationSize
    {
        get => ActiveRepl?.ReplIndentationSize ?? 4;
        set { if (ActiveRepl is not null) ActiveRepl.ReplIndentationSize = value; }
    }
    public bool ReplConvertTabsToSpaces
    {
        get => ActiveRepl?.ReplConvertTabsToSpaces ?? false;
        set { if (ActiveRepl is not null) ActiveRepl.ReplConvertTabsToSpaces = value; }
    }
    public bool ReplMouseWheelZoom
    {
        get => ActiveRepl?.ReplMouseWheelZoom ?? true;
        set { if (ActiveRepl is not null) ActiveRepl.ReplMouseWheelZoom = value; }
    }
    public bool ReplUseVirtualSpace
    {
        get => ActiveRepl?.ReplUseVirtualSpace ?? false;
        set { if (ActiveRepl is not null) ActiveRepl.ReplUseVirtualSpace = value; }
    }
    public bool ReplWordWrapVisualGlyphs
    {
        get => ActiveRepl?.ReplWordWrapVisualGlyphs ?? true;
        set { if (ActiveRepl is not null) ActiveRepl.ReplWordWrapVisualGlyphs = value; }
    }
    public bool ReplCutOrCopyBlankLineIfNoSelection
    {
        get => ActiveRepl?.ReplCutOrCopyBlankLineIfNoSelection ?? true;
        set { if (ActiveRepl is not null) ActiveRepl.ReplCutOrCopyBlankLineIfNoSelection = value; }
    }
    public bool ReplDisplayUrlsAsHyperlinks
    {
        get => ActiveRepl?.ReplDisplayUrlsAsHyperlinks ?? true;
        set { if (ActiveRepl is not null) ActiveRepl.ReplDisplayUrlsAsHyperlinks = value; }
    }
    public bool ReplForceClearTypeIfNeeded
    {
        get => ActiveRepl?.ReplForceClearTypeIfNeeded ?? false;
        set { if (ActiveRepl is not null) ActiveRepl.ReplForceClearTypeIfNeeded = value; }
    }
    public bool ReplHorizontalScrollBar
    {
        get => ActiveRepl?.ReplHorizontalScrollBar ?? true;
        set { if (ActiveRepl is not null) ActiveRepl.ReplHorizontalScrollBar = value; }
    }
    public bool ReplVerticalScrollBar
    {
        get => ActiveRepl?.ReplVerticalScrollBar ?? true;
        set { if (ActiveRepl is not null) ActiveRepl.ReplVerticalScrollBar = value; }
    }
    public bool ReplHighlightReferences
    {
        get => ActiveRepl?.ReplHighlightReferences ?? true;
        set { if (ActiveRepl is not null) ActiveRepl.ReplHighlightReferences = value; }
    }
    public bool ReplHighlightRelatedKeywords
    {
        get => ActiveRepl?.ReplHighlightRelatedKeywords ?? true;
        set { if (ActiveRepl is not null) ActiveRepl.ReplHighlightRelatedKeywords = value; }
    }
    public bool ReplBraceMatching
    {
        get => ActiveRepl?.ReplBraceMatching ?? true;
        set { if (ActiveRepl is not null) ActiveRepl.ReplBraceMatching = value; }
    }
    public bool ReplLineSeparators
    {
        get => ActiveRepl?.ReplLineSeparators ?? true;
        set { if (ActiveRepl is not null) ActiveRepl.ReplLineSeparators = value; }
    }
    public bool ReplShowBlockStructure
    {
        get => ActiveRepl?.ReplShowBlockStructure ?? true;
        set { if (ActiveRepl is not null) ActiveRepl.ReplShowBlockStructure = value; }
    }
    public int ReplBlockStructureLineKind
    {
        get => ActiveRepl?.ReplBlockStructureLineKind ?? 3;
        set { if (ActiveRepl is not null) ActiveRepl.ReplBlockStructureLineKind = value; }
    }
    public bool ReplCompressEmptyOrWhitespaceLines
    {
        get => ActiveRepl?.ReplCompressEmptyOrWhitespaceLines ?? false;
        set { if (ActiveRepl is not null) ActiveRepl.ReplCompressEmptyOrWhitespaceLines = value; }
    }
    public bool ReplCompressNonLetterLines
    {
        get => ActiveRepl?.ReplCompressNonLetterLines ?? false;
        set { if (ActiveRepl is not null) ActiveRepl.ReplCompressNonLetterLines = value; }
    }
    public bool ReplMinimumLineSpacing
    {
        get => ActiveRepl?.ReplMinimumLineSpacing ?? false;
        set { if (ActiveRepl is not null) ActiveRepl.ReplMinimumLineSpacing = value; }
    }
    public bool ReplSelectionMargin
    {
        get => ActiveRepl?.ReplSelectionMargin ?? true;
        set { if (ActiveRepl is not null) ActiveRepl.ReplSelectionMargin = value; }
    }
    public bool ReplGlyphMargin
    {
        get => ActiveRepl?.ReplGlyphMargin ?? true;
        set { if (ActiveRepl is not null) ActiveRepl.ReplGlyphMargin = value; }
    }
    public bool ReplShowZoomControl
    {
        get => ActiveRepl?.ReplShowZoomControl ?? true;
        set { if (ActiveRepl is not null) ActiveRepl.ReplShowZoomControl = value; }
    }
    public double ReplZoom
    {
        get => ActiveRepl?.ReplZoom ?? 100;
        set { if (ActiveRepl is not null) ActiveRepl.ReplZoom = value; }
    }
    public double ReplEffectiveFontSize => ActiveRepl?.ReplEffectiveFontSize ?? 12.5;

    public RelayCommand ReplHistoryPreviousCommand { get; private set; } = null!;
    public RelayCommand ReplHistoryNextCommand { get; private set; } = null!;
    public RelayCommand ReplHistorySearchPreviousCommand { get; private set; } = null!;
    public RelayCommand ReplHistorySearchNextCommand { get; private set; } = null!;
    public AsyncRelayCommand CancelScriptCommand { get; private set; } = null!;

    private void InitializeReplCommands()
    {
        if (_replInitialized)
            return;
        _replInitialized = true;
        CSharpRepl = new ReplSessionViewModel(this, "C#");
        VisualBasicRepl = new ReplSessionViewModel(this, "VB");
        CSharpRepl.PropertyChanged += (_, _) => { if (ReferenceEquals(ActiveRepl, CSharpRepl)) NotifyActiveReplCompatibilityChanged(); };
        VisualBasicRepl.PropertyChanged += (_, _) => { if (ReferenceEquals(ActiveRepl, VisualBasicRepl)) NotifyActiveReplCompatibilityChanged(); };
        RunScriptCommand = new AsyncRelayCommand(RunScriptAsync, () => ActiveRepl.CanRunScript);
        ResetScriptCommand = new RelayCommand(() => { if (ActiveRepl.ResetScriptCommand.CanExecute(null)) ActiveRepl.ResetScriptCommand.Execute(null); }, () => !ActiveRepl.IsScriptRunning);
        ClearScriptOutputCommand = new RelayCommand(ClearScriptScreen, () => ActiveRepl.ScriptOutput.Length > 0);
        ReplHistoryPreviousCommand = new RelayCommand(() => { ReplHistoryPrevious(); }, () => ActiveRepl.ReplHistory.CanSelectPrevious);
        ReplHistoryNextCommand = new RelayCommand(() => { ReplHistoryNext(); }, () => ActiveRepl.ReplHistory.CanSelectNext);
        ReplHistorySearchPreviousCommand = new RelayCommand(() => { ReplHistorySearchPrevious(); }, () => ActiveRepl.ReplHistory.CanSelectPrevious);
        ReplHistorySearchNextCommand = new RelayCommand(() => { ReplHistorySearchNext(); }, () => ActiveRepl.ReplHistory.CanSelectNext);
        CancelScriptCommand = new AsyncRelayCommand(CancelScriptAsync, () => ActiveRepl.IsScriptRunning);
        ApplyReplLanguageSettings(_replLanguage);
    }

    private void NotifyActiveReplCompatibilityChanged()
    {
        OnPropertyChanged(nameof(ScriptCode));
        OnPropertyChanged(nameof(ScriptOutput));
        OnPropertyChanged(nameof(IsScriptRunning));
        OnPropertyChanged(nameof(CanRunScript));
        OnPropertyChanged(nameof(ScriptStatus));
        OnPropertyChanged(nameof(ReplHistory));
        OnPropertyChanged(nameof(ScriptOutputLines));
        OnPropertyChanged(nameof(ReplFontFamily));
        OnPropertyChanged(nameof(ReplFontFamilyValue));
        OnPropertyChanged(nameof(ReplFontSize));
        OnPropertyChanged(nameof(ReplWordWrap));
        OnPropertyChanged(nameof(ReplTextWrapping));
        OnPropertyChanged(nameof(ReplLineNumbers));
        OnPropertyChanged(nameof(ReplHighlightCurrentLine));
        OnPropertyChanged(nameof(ReplTabSize));
        OnPropertyChanged(nameof(ReplIndentationSize));
        OnPropertyChanged(nameof(ReplConvertTabsToSpaces));
        OnPropertyChanged(nameof(ReplMouseWheelZoom));
        OnPropertyChanged(nameof(ReplUseVirtualSpace));
        OnPropertyChanged(nameof(ReplWordWrapVisualGlyphs));
        OnPropertyChanged(nameof(ReplCutOrCopyBlankLineIfNoSelection));
        OnPropertyChanged(nameof(ReplDisplayUrlsAsHyperlinks));
        OnPropertyChanged(nameof(ReplForceClearTypeIfNeeded));
        OnPropertyChanged(nameof(ReplHorizontalScrollBar));
        OnPropertyChanged(nameof(ReplVerticalScrollBar));
        OnPropertyChanged(nameof(ReplHighlightReferences));
        OnPropertyChanged(nameof(ReplHighlightRelatedKeywords));
        OnPropertyChanged(nameof(ReplBraceMatching));
        OnPropertyChanged(nameof(ReplLineSeparators));
        OnPropertyChanged(nameof(ReplShowBlockStructure));
        OnPropertyChanged(nameof(ReplBlockStructureLineKind));
        OnPropertyChanged(nameof(ReplCompressEmptyOrWhitespaceLines));
        OnPropertyChanged(nameof(ReplCompressNonLetterLines));
        OnPropertyChanged(nameof(ReplMinimumLineSpacing));
        OnPropertyChanged(nameof(ReplSelectionMargin));
        OnPropertyChanged(nameof(ReplGlyphMargin));
        OnPropertyChanged(nameof(ReplShowZoomControl));
        OnPropertyChanged(nameof(ReplZoom));
        OnPropertyChanged(nameof(ReplEffectiveFontSize));
        RunScriptCommand?.RaiseCanExecuteChanged();
        ResetScriptCommand?.RaiseCanExecuteChanged();
        ClearScriptOutputCommand?.RaiseCanExecuteChanged();
        CancelScriptCommand?.RaiseCanExecuteChanged();
        RaiseReplHistoryCommands();
    }

    private void RaiseReplHistoryCommands()
    {
        ReplHistoryPreviousCommand?.RaiseCanExecuteChanged();
        ReplHistoryNextCommand?.RaiseCanExecuteChanged();
        ReplHistorySearchPreviousCommand?.RaiseCanExecuteChanged();
        ReplHistorySearchNextCommand?.RaiseCanExecuteChanged();
    }

    public bool ReplHistoryPrevious() => ActiveRepl.ReplHistoryPrevious();
    public bool ReplHistoryNext() => ActiveRepl.ReplHistoryNext();
    public bool ReplHistorySearchPrevious() => ActiveRepl.ReplHistorySearchPrevious();
    public bool ReplHistorySearchNext() => ActiveRepl.ReplHistorySearchNext();
    public void ClearReplInput() => ActiveRepl.ClearInput();

    public void SetReplWordWrap(bool value) => ActiveRepl.SetWordWrap(value);
    public void ToggleReplWordWrap() => ActiveRepl.ToggleWordWrap();
    public void SetReplLineNumbers(bool value) => ActiveRepl.SetLineNumbers(value);
    public void ToggleReplLineNumbers() => ActiveRepl.ToggleLineNumbers();
    public void SetReplHighlightCurrentLine(bool value) => ActiveRepl.SetHighlightCurrentLine(value);
    public void ToggleReplHighlightCurrentLine() => ActiveRepl.ToggleHighlightCurrentLine();

    public bool IsReplCompleteSubmission(string code) => ActiveRepl.IsCompleteSubmission(code);
    public void EnsureReplFirstRun() => ActiveRepl.EnsureFirstRun();
    public void AppendScriptOutput(string text) => ActiveRepl.AppendOutput(text);
    public void ClearScriptScreen() => ActiveRepl.ClearScriptScreen();
    public string BuildReplTranscript() => ActiveRepl.BuildTranscript();
    public Task SaveReplTextAsync() => ActiveRepl.SaveTextAsync();
    public Task SaveReplCodeAsync() => ActiveRepl.SaveCodeAsync();
    public Task CopyReplCodeAsync() => ActiveRepl.CopyCodeAsync();
    public Task CancelScriptAsync() => ActiveRepl.CancelAsync();
    public Task RunScriptAsync() => ActiveRepl.RunScriptAsync();

    private void SendToCSharpRepl() => CSharpRepl.EnsureFirstRun();
    private void SendToVisualBasicRepl() => VisualBasicRepl.EnsureFirstRun();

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
            DebugStatus = Localization.T("Debugger extension is not loaded.");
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
                              (session.ExitCode is { } code ? string.Format(Localization.T(" (exit {0})"), code) : "");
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
            DebugStatus = Localization.T("Debugger extension is not loaded.");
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
            DebugStatus = string.Format(Localization.T("{0} processes ({1} .NET) · {2} session(s)"), DebugProcesses.Count, DebugProcesses.Count(p => p.IsDotNet), DebugSessions.Count);
        }
        catch (Exception ex)
        {
            DebugStatus = string.Format(Localization.T("Process refresh failed: {0}"), ex.Message);
        }
    }

    private async Task LaunchDebugTargetAsync(string? path, string? arguments = null, bool promptForArguments = true)
    {
        var ext = _extensionHost.Get<IDebuggerExtension>();
        if (ext is null)
        {
            await _dialogs.ShowMessageAsync(Localization.T("Debugger"), Localization.T("Debugger extension is not loaded."), isError: true);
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
                var args = await _dialogs.PromptAsync(Localization.T("Launch Program"), Localization.T("Command-line arguments (optional):"), "", "--flag value");
                if (args is null)
                    return;
                arguments = args;
            }
        }
        if (!File.Exists(path))
        {
            await _dialogs.ShowMessageAsync(Localization.T("Launch Program"), string.Format(Localization.T("File not found: {0}"), path), isError: true);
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
            DebugStatus = string.Format(Localization.T("Launched PID {0}: {1} {2}"), session.ProcessId, Path.GetFileName(session.FilePath), args).TrimEnd();
            Output.Add(string.Format(Localization.T("Launched {0} {1} (PID {2})"), session.FilePath, args, session.ProcessId), OutputLevel.Success);
            StatusMessage = DebugStatus;
        }
        catch (Exception ex)
        {
            var message = string.Format(Localization.T("Launch failed: {0}"), ex.Message);
            Output.Add(message, OutputLevel.Error);
            StatusMessage = message;
            await _dialogs.ShowMessageAsync(Localization.T("Launch Program"), message, isError: true);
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
            await _dialogs.ShowMessageAsync(Localization.T("Diagnostics"), Localization.T("Debugger extension is not loaded."), isError: true);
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
                var input = await _dialogs.PromptAsync(Localization.T("Diagnostics Snapshot"), Localization.T("Process ID (PID):"), (SelectedDebugProcess?.Id ?? Environment.ProcessId).ToString(CultureInfo.InvariantCulture));
                if (string.IsNullOrWhiteSpace(input) || !int.TryParse(input.Trim(), out pid))
                    return null;
                break;
            }
        }
        if (pid <= 0)
            return null;
        IsDebugBusy = true;
        DebugStatus = string.Format(Localization.T("Collecting diagnostics for PID {0}…"), pid);
        try
        {
            var snapshot = await Task.Run(() => ext.CaptureSnapshotAsync(pid));
            var text = FormatDiagnosticsSnapshot(snapshot);
            await OpenTextDocumentAsync($"process-{pid}.diagnostics.txt", "diagnostics", text, "ModuleFile");
            DebugStatus = snapshot.Success
                ? string.Format(Localization.T("Diagnostics snapshot captured for PID {0}."), pid)
                : string.Format(Localization.T("Diagnostics snapshot failed for PID {0}: {1}"), pid, snapshot.Error);
            Output.Add(DebugStatus, snapshot.Success ? OutputLevel.Success : OutputLevel.Warning);
            StatusMessage = DebugStatus;
            return snapshot;
        }
        catch (Exception ex)
        {
            DebugStatus = string.Format(Localization.T("Diagnostics snapshot failed: {0}"), ex.Message);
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
        sb.AppendLine(string.Format(Localization.T("// dnSpy Next diagnostics snapshot — PID {0}"), snapshot.ProcessId));
        sb.AppendLine();
        sb.AppendLine(string.Format(Localization.T("Success:            {0}"), snapshot.Success));
        sb.AppendLine(string.Format(Localization.T("Runtime version:    {0}"), snapshot.RuntimeVersion ?? Localization.T("(unknown)")));
        sb.AppendLine(string.Format(Localization.T("Architecture:       {0}"), snapshot.ProcessArchitecture ?? Localization.T("(unknown)")));
        sb.AppendLine(string.Format(Localization.T("OS description:     {0}"), snapshot.OsDescription ?? Localization.T("(unknown)")));
        if (!string.IsNullOrEmpty(snapshot.Error))
            sb.AppendLine(string.Format(Localization.T("Error:              {0}"), snapshot.Error));
        sb.AppendLine();
        sb.AppendLine(string.Format(Localization.T("== Loaded managed assemblies ({0}) =================="), snapshot.LoadedAssemblies.Count));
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
            Output.Add(string.Format(Localization.T("Stopped debug session {0}."), sessionId), OutputLevel.Info);
            RefreshProcesses();
        }
        catch (Exception ex)
        {
            Output.Add(string.Format(Localization.T("Stop failed: {0}"), ex.Message), OutputLevel.Error);
            DebugStatus = string.Format(Localization.T("Stop failed: {0}"), ex.Message);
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
        sb.AppendLine(Localization.T("// Process Explorer — dotnet processes are marked with *"));
        sb.AppendLine();
        sb.AppendLine(string.Format(Localization.T("Generated {0:yyyy-MM-dd HH:mm:ss}  ·  {1}"), DateTime.Now, DebugStatus));
        sb.AppendLine();
        sb.AppendLine($"{"PID",8}  {"DOTNET",-6}  {"NAME",-24}  " + Localization.T("COMMAND LINE"));
        foreach (var p in DebugProcesses)
            sb.AppendLine($"{p.Id,8}  {(p.IsDotNet ? "  *" : ""),-6}  {p.Name,-24}  {p.CommandLine}");
        if (DebugSessions.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine(string.Format(Localization.T("== Sessions ({0}) =============="), DebugSessions.Count));
            foreach (var s in DebugSessions)
                sb.AppendLine($"{s.Id[..Math.Min(8, s.Id.Length)]}  PID {s.ProcessId,6}  {s.State,-8}  {s.FilePath}  {(s.ExitCode is { } c ? string.Format(Localization.T("(exit {0})"), c) : "")}");
        }
        var highlighted = HighlightedDocument.Create(sb.ToString().Replace("\r\n", "\n"), CodeLanguage.Text);
        var assembly = CurrentAssembly ?? Workspace.Assemblies.LastOrDefault();
        if (assembly is null)
            return;
        var key = $"{assembly.Id}|process-explorer";
        if (_documentKeys.TryGetValue(key, out var existing))
            CloseDocument(existing);
        var doc = new CodeDocumentViewModel(assembly, null, 0, CodeDocumentKind.Resource, Localization.T("Process Explorer"), "ModuleFile", highlighted, TimeSpan.Zero);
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
        EditClassVBCommand?.RaiseCanExecuteChanged();
        EditMethodVBCommand?.RaiseCanExecuteChanged();
        AddClassMembersVBCommand?.RaiseCanExecuteChanged();
        AddClassVBCommand?.RaiseCanExecuteChanged();
        EditAssemblyAttributesVBCommand?.RaiseCanExecuteChanged();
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
