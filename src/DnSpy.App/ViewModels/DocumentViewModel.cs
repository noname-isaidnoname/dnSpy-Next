using System.Text;
using System.Text.RegularExpressions;
using Avalonia.Media.Imaging;
using DnSpy.App.Controls;
using DnSpy.App.Services;
using DnSpy.Core;
using DnSpy.Core.Text;

namespace DnSpy.App.ViewModels;

public enum CodeDocumentKind
{
    CSharp,
    IL,
    VisualBasic,
    Metadata,
    Resource,
    Baml,
    Hex,
    Mixed,
}

/// <summary>Maps decompiler output languages to document kinds, syntax languages and titles.</summary>
public static class DecompilerLanguageUi
{
    public static CodeDocumentKind ToDocumentKind(this DecompilerLanguage language) => language switch
    {
        DecompilerLanguage.IL => CodeDocumentKind.IL,
        DecompilerLanguage.VisualBasic => CodeDocumentKind.VisualBasic,
        DecompilerLanguage.Mixed => CodeDocumentKind.Mixed,
        _ => CodeDocumentKind.CSharp,
    };

    public static DecompilerLanguage ToDecompilerLanguage(this CodeDocumentKind kind) => kind switch
    {
        CodeDocumentKind.IL => DecompilerLanguage.IL,
        CodeDocumentKind.VisualBasic => DecompilerLanguage.VisualBasic,
        CodeDocumentKind.Mixed => DecompilerLanguage.Mixed,
        _ => DecompilerLanguage.CSharp,
    };

    public static CodeLanguage ToCodeLanguage(this DecompilerLanguage language) => language switch
    {
        DecompilerLanguage.IL => CodeLanguage.IL,
        DecompilerLanguage.VisualBasic => CodeLanguage.VisualBasic,
        DecompilerLanguage.Mixed => CodeLanguage.IL,
        _ => CodeLanguage.CSharp,
    };

    public static CodeLanguage ToCodeLanguage(this CodeDocumentKind kind) => kind switch
    {
        CodeDocumentKind.CSharp => CodeLanguage.CSharp,
        CodeDocumentKind.IL => CodeLanguage.IL,
        CodeDocumentKind.VisualBasic => CodeLanguage.VisualBasic,
        CodeDocumentKind.Mixed => CodeLanguage.IL,
        CodeDocumentKind.Baml => CodeLanguage.Xml,
        CodeDocumentKind.Metadata => CodeLanguage.Text,
        _ => CodeLanguage.Text,
    };

    public static string ToFileExtension(this DecompilerLanguage language) => language switch
    {
        DecompilerLanguage.IL => "il",
        DecompilerLanguage.Mixed => "il",
        DecompilerLanguage.VisualBasic => "vb",
        _ => "cs",
    };

    public static string ToIconHint(this DecompilerLanguage language) => language switch
    {
        DecompilerLanguage.IL => "DisassemblyWindow",
        DecompilerLanguage.Mixed => "DisassemblyWindow",
        DecompilerLanguage.VisualBasic => "VBFileNode",
        _ => "CSFileNode",
    };

    public static string ToDisplayName(this DecompilerLanguage language) => language switch
    {
        DecompilerLanguage.IL => "IL",
        DecompilerLanguage.Mixed => Localization.T("IL with C#"),
        DecompilerLanguage.VisualBasic => "VB",
        _ => "C#",
    };

    public static int ToLanguageIndex(this DecompilerLanguage language) => language switch
    {
        DecompilerLanguage.IL => 1,
        DecompilerLanguage.VisualBasic => 2,
        DecompilerLanguage.Mixed => 3,
        _ => 0,
    };

    public static DecompilerLanguage FromLanguageIndex(int index) => index switch
    {
        1 => DecompilerLanguage.IL,
        2 => DecompilerLanguage.VisualBasic,
        3 => DecompilerLanguage.Mixed,
        _ => DecompilerLanguage.CSharp,
    };

    public static bool TryParseLanguage(string? value, out DecompilerLanguage language)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            language = DecompilerLanguage.CSharp;
            return false;
        }
        var text = value.Trim().ToLowerInvariant();
        if (Guid.TryParse(text, out var guid))
        {
            if (GuidMatches(guid, "9EF276FD-3293-42A4-B48A-1D6A69086B3D", "A4F35508-691F-4BD0-B74D-D5D5D1D0E8E6", "CA52A515-12AE-4182-BC88-81ED037C3D32"))
            {
                language = DecompilerLanguage.IL;
                return true;
            }
            if (GuidMatches(guid, "B6849618-8239-4FBB-8DFF-D45EB023C193", "BBA40092-76B2-4184-8E81-0F1E3ED14E72"))
            {
                language = DecompilerLanguage.VisualBasic;
                return true;
            }
            if (GuidMatches(guid, "F5A318D4-4B2A-48D2-AE33-F4D2B1EFF4B0", "4162DADA-67C3-4DE4-A5F3-6552C8353ECE"))
            {
                language = DecompilerLanguage.CSharp;
                return true;
            }
            language = DecompilerLanguage.CSharp;
            return false;
        }
        switch (text)
        {
            case "csharp":
            case "c#":
            case "cs":
            case "csharp_ilspy":
            case "c# (ilspy)":
                language = DecompilerLanguage.CSharp;
                return true;
            case "il":
            case "ilspy":
            case "il (ilspy)":
                language = DecompilerLanguage.IL;
                return true;
            case "vb":
            case "vb.net":
            case "visualbasic":
            case "visual basic":
            case "vb_ilspy":
            case "visual basic (ilspy)":
                language = DecompilerLanguage.VisualBasic;
                return true;
            case "mixed":
            case "il with c#":
            case "ilwithcsharp":
            case "il+c#":
                language = DecompilerLanguage.Mixed;
                return true;
            default:
                language = DecompilerLanguage.CSharp;
                return false;
        }

        static bool GuidMatches(Guid candidate, params string[] values)
        {
            foreach (var value in values)
                if (Guid.TryParse(value, out var expected) && expected == candidate)
                    return true;
            return false;
        }
    }
}

/// <summary>Read-only document shown in the editor area: decompiled code, IL, metadata or a resource.</summary>
public sealed class CodeDocumentViewModel : ObservableObject
{
    private const int MaxTextUndoEntries = 200;

    // Baseline dnSpy keeps the search/replace strings in global editor search settings, so opening
    // find on another document starts with the previous query. Options are left per-document for
    // host settings wiring (see ViewerParityP0 integration notes).
    private static string s_lastFindQuery = "";
    private static string s_lastReplaceText = "";
    private static bool s_lastFindMatchCase;
    private static bool s_lastFindWholeWord;
    private static bool s_lastFindUseRegex;
    private static Action<bool, bool, bool, string, string>? s_persistFindSettings;
    private bool _incrementalForward = true;
    private bool _incrementalWrapped;

    private HighlightedDocument _highlighted;
    private string _originalText;
    private bool _isActive;
    private bool _isFindVisible;
    private bool _isReplaceMode;
    private bool _isIncrementalSearchActive;
    private string _findQuery = "";
    private string _replaceText = "";
    private bool _findMatchCase;
    private bool _findWholeWord;
    private bool _findUseRegex;
    private IReadOnlyList<TextMatch> _matches = Array.Empty<TextMatch>();
    private int _activeMatchIndex = -1;
    private int _caretLine = 1;
    private int _caretColumn = 1;
    private string _editableText = "";
    private string _originalEditableText = "";
    private bool _isModified;
    private bool _wordWrap = true;

    private readonly List<string> _undoTexts = new();
    private readonly List<string> _redoTexts = new();

    private int _incrementalStartLine = 1;
    private int _incrementalStartColumn = 1;
    private int _incrementalOriginalLine = 1;
    private int _incrementalOriginalColumn = 1;
    private int _pendingCaretLine;
    private int _pendingCaretColumn;
    private double _scrollOffset;

    public CodeDocumentViewModel(
        LoadedAssembly assembly,
        AssemblyTreeNode? node,
        int entityToken,
        CodeDocumentKind kind,
        string title,
        string iconHint,
        HighlightedDocument highlighted,
        TimeSpan elapsed,
        string? error = null,
        string? toolTip = null)
    {
        Assembly = assembly;
        Node = node;
        EntityToken = entityToken;
        Kind = kind;
        Title = title;
        IconHint = iconHint;
        _highlighted = highlighted;
        _originalText = highlighted.Text;
        Elapsed = elapsed;
        Error = error;
        ToolTip = toolTip ?? title;
        _editableText = highlighted.Text;
        _originalEditableText = highlighted.Text;
        _findQuery = s_lastFindQuery;
        _replaceText = s_lastReplaceText;
        _findMatchCase = s_lastFindMatchCase;
        _findWholeWord = s_lastFindWholeWord;
        _findUseRegex = s_lastFindUseRegex;
    }

    public LoadedAssembly Assembly { get; }
    public AssemblyTreeNode? Node { get; }
    public int EntityToken { get; }
    public CodeDocumentKind Kind { get; }
    public string Title { get; }
    public string IconHint { get; }
    /// <summary>Token → 1-based declaration line map captured during decompilation (when token comments are enabled).</summary>
    public IReadOnlyDictionary<int, int>? TokenLines { get; internal set; }
    /// <summary>Member token most recently revealed in this document (restored by Back/Forward).</summary>
    public int RevealToken { get; set; }
    public int? GetTokenLine(int token) =>
        TokenLines is not null && TokenLines.TryGetValue(token, out var line) ? line : null;
    public Bitmap? Icon => IconProvider.Get(IconHint);
    private IReadOnlyList<SemanticTokenSpan>? _semanticTokens;
    public IReadOnlyList<SemanticTokenSpan>? SemanticTokens
    {
        get => _semanticTokens;
        set => SetProperty(ref _semanticTokens, value);
    }

    public HighlightedDocument Highlighted => _highlighted;
    public string Text => _highlighted.Text;
    public int LineCount => _highlighted.Lines.Count;
    public TimeSpan Elapsed { get; }
    public string? Error { get; }
    public bool IsError => Error is not null;
    public string ToolTip { get; }

    /// <summary>Original decompiled text (before viewer-level Replace/Revert edits).</summary>
    public string OriginalText => _originalText;

    /// <summary>True for whole-module IL documents opened in the editable editor (AsmEditor).</summary>
    public bool IsEditableIl { get; init; }

    /// <summary>Per-tab viewer zoom percentage (0 = inherit the global default TextViewerZoom).</summary>
    public double ZoomLevel { get; set; }
    public int SelectionAnchorLine { get; set; }
    public int SelectionAnchorColumn { get; set; }

    /// <summary>Binary payload for <see cref="CodeDocumentKind.Hex"/> documents (owned by the document).</summary>
    private HexDocument? _hexDocument;
    public HexDocument? HexDocument
    {
        get => _hexDocument;
        init
        {
            _hexDocument = value;
            if (value is not null)
                value.DirtyChanged += (_, _) => IsModified = value.IsDirty;
        }
    }
    private HexStructureMap? _structureMap;
    /// <summary>PE/metadata structure map for hex documents (tooltips/references). Built lazily so memory-mapped hex files stay unmaterialized until needed.</summary>
    public HexStructureMap? StructureMap
    {
        get
        {
            if (_structureMap is null && HexDocument is { } hex)
                _structureMap = HexStructureMap.TryBuild(Assembly, hex.Bytes);
            return _structureMap;
        }
        set => _structureMap = value;
    }
    /// <summary>The structure map without forcing it to build (keeps memory-mapped files unmaterialized on view attach).</summary>
    public HexStructureMap? StructureMapIfBuilt => _structureMap;
    /// <summary>Pending byte offset to reveal in a hex document when its view is attached.</summary>
    public long? PendingHexOffset { get; set; }
    /// <summary>Current hex view selection snapshot (updated by CodeDocumentView for save-selection).</summary>
    public byte[]? HexSelectionBytes { get; set; }
    public long HexSelectionStart { get; set; }
    public long HexSelectionEnd { get; set; }

    /// <summary>BAML document metadata: container resource name, BAML entry name and raw bytes.</summary>
    public string? BamlResourceName { get; init; }
    public string? BamlEntryName { get; init; }
    public byte[]? BamlRawBytes { get; init; }
    public byte[]? BamlEntryBytes => BamlRawBytes;
    public string? BamlTypeName { get; init; }
    private bool _bamlDisassemble;
    public bool BamlDisassemble
    {
        get => _bamlDisassemble;
        set
        {
            if (SetProperty(ref _bamlDisassemble, value))
            {
                OnPropertyChanged(nameof(DisassembleBaml));
                OnPropertyChanged(nameof(CodeLanguage));
                OnPropertyChanged(nameof(DisplayLanguage));
            }
        }
    }
    public bool DisassembleBaml
    {
        get => BamlDisassemble;
        set => BamlDisassemble = value;
    }

    /// <summary>Optional reference spans for BAML hover tooltips (0-based line/column).</summary>
    public IReadOnlyList<BamlTooltipSpan>? BamlTooltips { get; set; }
    public IReadOnlyList<string>? BamlReferencedAssemblies { get; init; }

    public bool IsHex => Kind == CodeDocumentKind.Hex;
    public bool IsCodeViewVisible => !IsEditableIl && Kind != CodeDocumentKind.Hex && !HasResourcePreviewImages;
    /// <summary>Decoded images shown in the resource preview (raw images, serialized images or ImageListStreamer frames).</summary>
    public IReadOnlyList<Bitmap> ResourcePreviewImages { get; init; } = Array.Empty<Bitmap>();
    public bool HasResourcePreviewImages => Kind == CodeDocumentKind.Resource && ResourcePreviewImages.Count > 0;
    public bool CanInlineSaveResource => Kind is CodeDocumentKind.Resource or CodeDocumentKind.Baml && Node is not null;
    public string ResourcePreviewSummary { get; init; } = string.Empty;
    public bool HasResourcePreviewSummary => !string.IsNullOrEmpty(ResourcePreviewSummary);

    /// <summary>
    /// Word wrap setting for the read-only viewer (default on, baseline behavior). Bound two-way to
    /// <see cref="Controls.CodeView.WordWrap"/> and to the host's View ▸ Word Wrap / Text Viewer setting.
    /// </summary>
    public bool WordWrap
    {
        get => _wordWrap;
        set => SetProperty(ref _wordWrap, value);
    }

    /// <summary>Text bound to the editable AvaloniaEdit view for AsmEditor IL documents.</summary>
    public string EditableText
    {
        get => _editableText;
        set
        {
            if (!SetProperty(ref _editableText, value ?? ""))
                return;
            if (IsEditableIl)
                IsModified = !string.Equals(_editableText, _originalEditableText, StringComparison.Ordinal);
        }
    }

    public bool IsModified
    {
        get => _isModified;
        private set
        {
            if (SetProperty(ref _isModified, value))
                OnPropertyChanged(nameof(TabTitle));
        }
    }

    public string TabTitle => IsModified ? Title + " *" : Title;

    public void MarkSaved(string? text = null)
    {
        if (text is not null)
        {
            _editableText = text;
            OnPropertyChanged(nameof(EditableText));
        }
        _originalEditableText = _editableText;
        IsModified = false;
    }

    /// <summary>Marks viewer Replace/undo text as saved (used by future Save Code wiring).</summary>
    public void MarkCodeSaved()
    {
        _originalText = Text;
        IsModified = false;
    }

    /// <summary>Replaces the rendered text after a decompiler-settings refresh, preserving view state where possible.</summary>
    public void ReplaceDecompiledContent(HighlightedDocument highlighted, IReadOnlyDictionary<int, int>? tokenLines)
    {
        _highlighted = highlighted;
        _originalText = highlighted.Text;
        _editableText = highlighted.Text;
        _originalEditableText = highlighted.Text;
        TokenLines = tokenLines;
        _undoTexts.Clear();
        _redoTexts.Clear();
        _matches = Array.Empty<TextMatch>();
        ActiveMatchIndex = -1;
        IsModified = false;
        CaretLine = Math.Clamp(CaretLine, 1, Math.Max(1, highlighted.Lines.Count));
        OnPropertyChanged(nameof(Highlighted));
        OnPropertyChanged(nameof(Text));
        OnPropertyChanged(nameof(LineCount));
        OnPropertyChanged(nameof(OriginalText));
        OnPropertyChanged(nameof(EditableText));
        OnPropertyChanged(nameof(WordWrap));
    }

    public DecompilerLanguage? Language => Kind switch
    {
        CodeDocumentKind.CSharp => DecompilerLanguage.CSharp,
        CodeDocumentKind.IL => DecompilerLanguage.IL,
        CodeDocumentKind.VisualBasic => DecompilerLanguage.VisualBasic,
        CodeDocumentKind.Mixed => DecompilerLanguage.Mixed,
        _ => null,
    };

    public CodeLanguage CodeLanguage => Kind == CodeDocumentKind.Baml && BamlDisassemble ? DnSpy.Core.Text.CodeLanguage.Text : Kind.ToCodeLanguage();

    public string DisplayLanguage => Kind switch
    {
        CodeDocumentKind.CSharp => "C#",
        CodeDocumentKind.IL => "IL",
        CodeDocumentKind.Mixed => Localization.T("IL with C#"),
        CodeDocumentKind.VisualBasic => "VB",
        CodeDocumentKind.Baml => BamlDisassemble ? Localization.T("Disassembly") : "XAML",
        CodeDocumentKind.Metadata => Localization.T("Metadata"),
        CodeDocumentKind.Hex => Localization.T("Hex"),
        _ => Localization.T("Text"),
    };

    public bool CanSwitchLanguage => EntityToken != 0 && Kind is CodeDocumentKind.CSharp or CodeDocumentKind.IL or CodeDocumentKind.VisualBasic or CodeDocumentKind.Mixed;

    public string Breadcrumb
    {
        get
        {
            if (Node is not null)
                return Node.Breadcrumb;
            return $"{Assembly.DisplayName} / {Title}";
        }
    }

    public string StatusDetail
    {
        get
        {
            if (IsError)
                return string.Format(Localization.T("Error: {0}"), Error);
            return Kind switch
            {
                CodeDocumentKind.Metadata => string.Format(Localization.T("{0:N0} lines  ·  PE / metadata overview"), LineCount),
                CodeDocumentKind.Baml => string.Format(Localization.T("{0:N0} lines  ·  BAML decompiled to XAML"), LineCount),
                CodeDocumentKind.Resource => string.Format(Localization.T("{0:N0} lines  ·  Resource preview"), LineCount),
                CodeDocumentKind.Hex => string.Format(Localization.T("{0:N0} bytes  ·  Hex view"), HexDocument?.ByteCount ?? 0),
                _ => string.Format(Localization.T("Decompiled in {0:0} ms  ·  {1:N0} lines"), Elapsed.TotalMilliseconds, LineCount),
            };
        }
    }

    public bool IsActive
    {
        get => _isActive;
        set => SetProperty(ref _isActive, value);
    }

    public int CaretLine
    {
        get => _caretLine;
        set => SetProperty(ref _caretLine, value);
    }

    public int CaretColumn
    {
        get => _caretColumn;
        set => SetProperty(ref _caretColumn, value);
    }

    /// <summary>Last vertical scroll offset of the read-only viewer, preserved across tab switches.</summary>
    public double ScrollOffset
    {
        get => _scrollOffset;
        set => SetProperty(ref _scrollOffset, value);
    }

    // ---------------------------------------------------------------------
    // Find / Replace
    // ---------------------------------------------------------------------

    public bool IsFindVisible
    {
        get => _isFindVisible;
        set
        {
            if (!SetProperty(ref _isFindVisible, value))
                return;
            OnPropertyChanged(nameof(IsFindBarVisible));
            OnPropertyChanged(nameof(IsReplaceRowVisible));
        }
    }

    /// <summary>Visible normal find/replace bar (hidden while the incremental-search box is active).</summary>
    public bool IsFindBarVisible => IsFindVisible && !IsIncrementalSearchActive && Kind != CodeDocumentKind.Hex;

    /// <summary>True when the replace input row is shown below the find row.</summary>
    public bool IsReplaceMode
    {
        get => _isReplaceMode;
        set
        {
            if (!SetProperty(ref _isReplaceMode, value))
                return;
            OnPropertyChanged(nameof(IsReplaceRowVisible));
            OnPropertyChanged(nameof(CanReplace));
        }
    }

    /// <summary>True when the host should show the replace row (find bar visible and replace mode on).</summary>
    public bool IsReplaceRowVisible => IsFindBarVisible && IsReplaceMode;

    public bool IsIncrementalSearchActive => _isIncrementalSearchActive;

    public string FindQuery
    {
        get => _findQuery;
        set
        {
            string v = value ?? "";
            if (!SetProperty(ref _findQuery, v)) {
                if (!_isIncrementalSearchActive && v.Length > 0 && _matches.Count == 0 &&
                    (_isFindVisible || !string.IsNullOrEmpty(s_lastFindQuery)))
                    UpdateMatches();
                return;
            }
            s_lastFindQuery = v;
            PersistFindSettings();
            if (_isIncrementalSearchActive)
                RunIncrementalSearch();
            else
                UpdateMatches();
        }
    }

    /// <summary>Replacement text used by Replace Next / Replace All.</summary>
    public string ReplaceText
    {
        get => _replaceText;
        set
        {
            string v = value ?? "";
            if (!SetProperty(ref _replaceText, v))
                return;
            s_lastReplaceText = v;
            PersistFindSettings();
        }
    }

    public bool FindMatchCase
    {
        get => _findMatchCase;
        set
        {
            if (SetProperty(ref _findMatchCase, value)) {
                s_lastFindMatchCase = value;
                PersistFindSettings();
                if (_isIncrementalSearchActive)
                    RunIncrementalSearch();
                else
                    UpdateMatches();
            }
        }
    }

    /// <summary>Only match occurrences bounded by identifier characters.</summary>
    public bool FindWholeWord
    {
        get => _findWholeWord;
        set
        {
            if (SetProperty(ref _findWholeWord, value)) {
                s_lastFindWholeWord = value;
                PersistFindSettings();
                if (_isIncrementalSearchActive)
                    RunIncrementalSearch();
                else
                    UpdateMatches();
            }
        }
    }

    /// <summary>Interpret <see cref="FindQuery"/> as a regular expression.</summary>
    public bool FindUseRegex
    {
        get => _findUseRegex;
        set
        {
            if (SetProperty(ref _findUseRegex, value)) {
                s_lastFindUseRegex = value;
                PersistFindSettings();
                if (_isIncrementalSearchActive)
                    RunIncrementalSearch();
                else
                    UpdateMatches();
            }
        }
    }

    /// <summary>True while plain incremental search started forward (Ctrl+I).</summary>
    public bool IncrementalSearchForward => _incrementalForward;

    public bool CanReplace => IsReplaceMode && !string.IsNullOrEmpty(FindQuery);

    public IReadOnlyList<TextMatch> Matches
    {
        get => _matches;
        private set
        {
            _matches = value;
            OnPropertyChanged();
        }
    }

    public int ActiveMatchIndex
    {
        get => _activeMatchIndex;
        private set
        {
            if (SetProperty(ref _activeMatchIndex, value))
                OnPropertyChanged(nameof(FindStatus));
        }
    }

    public string FindStatus
    {
        get
        {
            if (string.IsNullOrEmpty(FindQuery))
                return "";
            if (Matches.Count == 0)
                return Localization.T("No results");
            var status = string.Format(Localization.T("{0} of {1}"), Math.Max(0, ActiveMatchIndex) + 1, Matches.Count);
            if (_isIncrementalSearchActive && _incrementalWrapped)
                status += _incrementalForward ? Localization.T(" (wrapped to start)") : Localization.T(" (wrapped to end)");
            return status;
        }
    }

    public event EventHandler<int>? ActiveMatchChanged;
    public event EventHandler<(int Line, int Column)>? CaretNavigationRequested;

    /// <summary>Raised when find/replace/incremental UI should take keyboard focus.</summary>
    public event EventHandler? FindFocusRequested;

    /// <summary>Resets the cross-document search/replace strings and options (used by tests).</summary>
    public static void ResetSharedSearchState()
    {
        s_lastFindQuery = "";
        s_lastReplaceText = "";
        s_lastFindMatchCase = false;
        s_lastFindWholeWord = false;
        s_lastFindUseRegex = false;
    }

    /// <summary>Seeds the cross-document search/replace strings (for host settings persistence).</summary>
    public static void SetSharedSearchState(string? query, string? replaceText)
    {
        s_lastFindQuery = query ?? "";
        s_lastReplaceText = replaceText ?? "";
    }

    /// <summary>Loads the shared find/replace options from persisted settings.</summary>
    public static void ConfigureSharedSearchState(string? query, string? replaceText, bool matchCase, bool wholeWord, bool useRegex)
    {
        s_lastFindQuery = query ?? "";
        s_lastReplaceText = replaceText ?? "";
        s_lastFindMatchCase = matchCase;
        s_lastFindWholeWord = wholeWord;
        s_lastFindUseRegex = useRegex;
    }

    /// <summary>Callback invoked whenever shared find/replace state changes so the host can persist settings.</summary>
    public static void SetFindSettingsPersistence(Action<bool, bool, bool, string, string>? persist) =>
        s_persistFindSettings = persist;

    private static void PersistFindSettings()
    {
        try { s_persistFindSettings?.Invoke(s_lastFindMatchCase, s_lastFindWholeWord, s_lastFindUseRegex, s_lastFindQuery, s_lastReplaceText); }
        catch { /* best effort */ }
    }

    /// <summary>Asks the code view to move the caret to a 1-based line/column and scroll it into view.</summary>
    public void RequestCaretMove(int line, int column)
    {
        line = Math.Clamp(line, 1, Math.Max(1, LineCount));
        column = Math.Max(1, column);
        _pendingCaretLine = line;
        _pendingCaretColumn = column;
        CaretNavigationRequested?.Invoke(this, (line, column));
    }

    /// <summary>Returns and clears a pending caret move that was requested before the view attached.</summary>
    public (int Line, int Column)? ConsumePendingCaret()
    {
        if (_pendingCaretLine <= 0)
            return null;
        var result = (_pendingCaretLine, Math.Max(1, _pendingCaretColumn));
        _pendingCaretLine = 0;
        _pendingCaretColumn = 0;
        return result;
    }

    public void OpenFind(string? initialQuery = null)
    {
        if (IsEditableIl || Kind == CodeDocumentKind.Hex)
            return;
        if (_isIncrementalSearchActive)
            CancelIncrementalSearch(restoreCaret: true);
        IsReplaceMode = false;
        IsFindVisible = true;
        if (initialQuery is not null && initialQuery != _findQuery)
        {
            _findQuery = initialQuery;
            s_lastFindQuery = initialQuery;
            OnPropertyChanged(nameof(FindQuery));
        }
        UpdateMatches(selectFirst: true);
        FindFocusRequested?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Opens the find bar with the replace row visible (Ctrl+H).</summary>
    public void OpenReplace(string? initialQuery = null)
    {
        if (IsEditableIl)
            return;
        if (_isIncrementalSearchActive)
            CancelIncrementalSearch(restoreCaret: true);
        IsReplaceMode = true;
        IsFindVisible = true;
        if (initialQuery is not null && initialQuery != _findQuery)
        {
            _findQuery = initialQuery;
            s_lastFindQuery = initialQuery;
            OnPropertyChanged(nameof(FindQuery));
        }
        UpdateMatches(selectFirst: true);
        OnPropertyChanged(nameof(CanReplace));
        FindFocusRequested?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Toggles the replace row in the visible find bar.</summary>
    public void ToggleReplaceMode()
    {
        if (IsEditableIl)
            return;
        if (!IsFindVisible || _isIncrementalSearchActive) {
            OpenReplace();
            return;
        }
        IsReplaceMode = !IsReplaceMode;
    }

    public void CloseFind()
    {
        if (_isIncrementalSearchActive) {
            CancelIncrementalSearch(restoreCaret: true);
            return;
        }
        IsFindVisible = false;
    }

    /// <summary>
    /// Opens the baseline-style incremental search box (Ctrl+I). Search starts at the caret and
    /// case-sensitivity follows whether the query contains an uppercase character.
    /// </summary>
    public void OpenIncrementalSearch(string? initialQuery = null) => OpenIncrementalSearchCore(initialQuery, forward: true);

    /// <summary>Opens the incremental search box searching backwards from the caret (Ctrl+Shift+I).</summary>
    public void OpenIncrementalSearchBackward(string? initialQuery = null) => OpenIncrementalSearchCore(initialQuery, forward: false);

    private void OpenIncrementalSearchCore(string? initialQuery, bool forward)
    {
        if (IsEditableIl)
            return;
        _incrementalForward = forward;
        _incrementalWrapped = false;

        if (_isIncrementalSearchActive && string.IsNullOrEmpty(initialQuery)) {
            // Pressing Ctrl+I again with an active selection advances from the current match.
            int currentLine;
            int currentColumn;
            if (ActiveMatchIndex >= 0 && ActiveMatchIndex < Matches.Count) {
                var active = Matches[ActiveMatchIndex];
                int offset = forward ? active.Start + active.Length : active.Start;
                var (line, column) = TextSearch.GetLineColumn(Text, offset);
                currentLine = line + 1;
                currentColumn = column + 1;
            }
            else {
                currentLine = Math.Clamp(CaretLine, 1, Math.Max(1, LineCount));
                currentColumn = Math.Clamp(CaretColumn, 1, Math.Max(1, GetLineLength(currentLine)));
            }
            _incrementalStartLine = currentLine;
            _incrementalStartColumn = currentColumn;
            IsFindVisible = true;
            RunIncrementalSearch();
            return;
        }

        int originLine = Math.Clamp(CaretLine, 1, Math.Max(1, LineCount));
        int originColumn = Math.Clamp(CaretColumn, 1, Math.Max(1, GetLineLength(originLine)));
        _incrementalOriginalLine = originLine;
        _incrementalOriginalColumn = originColumn;
        _incrementalStartLine = originLine;
        _incrementalStartColumn = originColumn;

        bool wasIncremental = _isIncrementalSearchActive;
        _isIncrementalSearchActive = true;
        IsReplaceMode = false;
        IsFindVisible = true;
        if (!wasIncremental) {
            OnPropertyChanged(nameof(IsIncrementalSearchActive));
            OnPropertyChanged(nameof(IsFindBarVisible));
            OnPropertyChanged(nameof(IsReplaceRowVisible));
        }

        if (initialQuery is null) {
            _findQuery = "";
            s_lastFindQuery = "";
            OnPropertyChanged(nameof(FindQuery));
            _matches = Array.Empty<TextMatch>();
            OnPropertyChanged(nameof(Matches));
            ActiveMatchIndex = -1;
            OnPropertyChanged(nameof(FindStatus));
            ActiveMatchChanged?.Invoke(this, -1);
            FindFocusRequested?.Invoke(this, EventArgs.Empty);
            return;
        }

        if (!string.Equals(_findQuery, initialQuery, StringComparison.Ordinal)) {
            _findQuery = initialQuery;
            s_lastFindQuery = initialQuery;
            OnPropertyChanged(nameof(FindQuery));
        }
        RunIncrementalSearch();
        FindFocusRequested?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Accepts the current incremental search (Enter/F3) and moves to the next/previous match.
    /// The incremental box closes while the search query and matches stay available to F3.
    /// </summary>
    public bool AcceptIncrementalSearch(bool forward = true)
    {
        if (!_isIncrementalSearchActive)
            return false;
        int acceptedIndex = ActiveMatchIndex;
        _isIncrementalSearchActive = false;
        _incrementalWrapped = false;
        IsFindVisible = false;
        IsReplaceMode = false;
        OnPropertyChanged(nameof(IsIncrementalSearchActive));
        OnPropertyChanged(nameof(IsFindBarVisible));
        OnPropertyChanged(nameof(IsReplaceRowVisible));

        if (Matches.Count == 0) {
            OnPropertyChanged(nameof(FindStatus));
            return false;
        }

        int index;
        if (acceptedIndex < 0)
            index = forward ? 0 : Matches.Count - 1;
        else if (forward)
            index = (acceptedIndex + 1) % Matches.Count;
        else
            index = acceptedIndex <= 0 ? Matches.Count - 1 : acceptedIndex - 1;
        ActiveMatchIndex = index;
        OnPropertyChanged(nameof(FindStatus));
        ActiveMatchChanged?.Invoke(this, index);
        return true;
    }

    /// <summary>
    /// Cancels incremental search (Esc/click outside), clears highlights and restores the caret to
    /// where incremental search started.
    /// </summary>
    public void CancelIncrementalSearch(bool restoreCaret = true)
    {
        if (!_isIncrementalSearchActive)
            return;
        _isIncrementalSearchActive = false;
        _incrementalWrapped = false;
        IsFindVisible = false;
        IsReplaceMode = false;
        OnPropertyChanged(nameof(IsIncrementalSearchActive));
        OnPropertyChanged(nameof(IsFindBarVisible));
        OnPropertyChanged(nameof(IsReplaceRowVisible));

        _matches = Array.Empty<TextMatch>();
        OnPropertyChanged(nameof(Matches));
        ActiveMatchIndex = -1;
        OnPropertyChanged(nameof(FindStatus));
        ActiveMatchChanged?.Invoke(this, -1);
        if (restoreCaret)
            CaretNavigationRequested?.Invoke(this, (_incrementalOriginalLine, _incrementalOriginalColumn));
    }

    private void RunIncrementalSearch()
    {
        if (!_isIncrementalSearchActive)
            return;
        string query = _findQuery;
        if (string.IsNullOrEmpty(query)) {
            _matches = Array.Empty<TextMatch>();
            OnPropertyChanged(nameof(Matches));
            ActiveMatchIndex = -1;
            OnPropertyChanged(nameof(FindStatus));
            ActiveMatchChanged?.Invoke(this, -1);
            CaretNavigationRequested?.Invoke(this, (_incrementalOriginalLine, _incrementalOriginalColumn));
            return;
        }

        bool matchCase = query.Any(char.IsUpper);
        var matches = TextSearch.FindAll(Text, query, matchCase, wholeWord: false, useRegex: false);
        _matches = matches;
        OnPropertyChanged(nameof(Matches));
        if (matches.Count == 0) {
            ActiveMatchIndex = -1;
            OnPropertyChanged(nameof(FindStatus));
            ActiveMatchChanged?.Invoke(this, -1);
            return;
        }

        int startOffset = LineColumnToOffset(_incrementalStartLine, _incrementalStartColumn);
        int chosen = -1;
        _incrementalWrapped = false;
        if (_incrementalForward) {
            for (int i = 0; i < matches.Count; i++) {
                if (matches[i].Start >= startOffset) {
                    chosen = i;
                    break;
                }
            }
            if (chosen < 0) {
                chosen = 0;
                _incrementalWrapped = true;
            }
        }
        else {
            for (int i = matches.Count - 1; i >= 0; i--) {
                if (matches[i].Start < startOffset) {
                    chosen = i;
                    break;
                }
            }
            if (chosen < 0) {
                chosen = matches.Count - 1;
                _incrementalWrapped = true;
            }
        }
        ActiveMatchIndex = chosen;
        OnPropertyChanged(nameof(FindStatus));
        ActiveMatchChanged?.Invoke(this, chosen);
    }

    public void ClearFind()
    {
        _findQuery = "";
        s_lastFindQuery = "";
        OnPropertyChanged(nameof(FindQuery));
        Matches = Array.Empty<TextMatch>();
        ActiveMatchIndex = -1;
        OnPropertyChanged(nameof(FindStatus));
        OnPropertyChanged(nameof(CanReplace));
    }

    public void UpdateMatches(bool selectFirst = true)
    {
        var query = FindQuery;
        IReadOnlyList<TextMatch> matches;
        if (string.IsNullOrEmpty(query))
            matches = Array.Empty<TextMatch>();
        else
            matches = TextSearch.FindAll(Text, query, FindMatchCase, wholeWord: FindWholeWord, useRegex: FindUseRegex);

        _matches = matches;
        OnPropertyChanged(nameof(Matches));
        if (matches.Count == 0) {
            ActiveMatchIndex = -1;
            OnPropertyChanged(nameof(FindStatus));
            ActiveMatchChanged?.Invoke(this, -1);
            return;
        }

        var index = selectFirst ? 0 : Math.Clamp(ActiveMatchIndex, 0, matches.Count - 1);
        _activeMatchIndex = index;
        OnPropertyChanged(nameof(ActiveMatchIndex));
        OnPropertyChanged(nameof(FindStatus));
        ActiveMatchChanged?.Invoke(this, index);
    }

    private bool EnsureMatchesAvailable()
    {
        if (Matches.Count > 0)
            return true;
        if (string.IsNullOrEmpty(FindQuery))
            return false;
        var matches = TextSearch.FindAll(Text, FindQuery, FindMatchCase, wholeWord: FindWholeWord, useRegex: FindUseRegex);
        _matches = matches;
        OnPropertyChanged(nameof(Matches));
        _activeMatchIndex = -1;
        OnPropertyChanged(nameof(ActiveMatchIndex));
        OnPropertyChanged(nameof(FindStatus));
        return matches.Count > 0;
    }

    public void FindNext() => FindNextCore(forward: true);

    public void FindPrevious() => FindNextCore(forward: false);

    private bool FindNextCore(bool forward)
    {
        if (IsEditableIl || !EnsureMatchesAvailable())
            return false;
        var index = forward
            ? (ActiveMatchIndex < 0 ? 0 : (ActiveMatchIndex + 1) % Matches.Count)
            : (ActiveMatchIndex <= 0 ? Matches.Count - 1 : ActiveMatchIndex - 1);
        ActiveMatchIndex = index;
        OnPropertyChanged(nameof(FindStatus));
        ActiveMatchChanged?.Invoke(this, index);
        return true;
    }

    /// <summary>
    /// Ctrl+F3 / Ctrl+Shift+F3: searches (case-sensitively) for the selected text or word at the
    /// caret and selects the next/previous occurrence.
    /// </summary>
    public bool FindNextSelected(string? query, bool forward = true,
        int? selectionStartLine = null, int? selectionStartColumn = null,
        int? selectionEndLine = null, int? selectionEndColumn = null)
    {
        if (IsEditableIl || string.IsNullOrWhiteSpace(query))
            return false;
        query = query.Trim();
        if (query.IndexOfAny(new[] { '\r', '\n' }) >= 0)
            return false;
        if (_isIncrementalSearchActive)
            CancelIncrementalSearch(restoreCaret: true);

        if (!string.Equals(_findQuery, query, StringComparison.Ordinal)) {
            _findQuery = query;
            s_lastFindQuery = query;
            OnPropertyChanged(nameof(FindQuery));
        }
        IsReplaceMode = false;
        IsFindVisible = true;

        var matches = TextSearch.FindAll(Text, query, matchCase: true, wholeWord: false, useRegex: false);
        _matches = matches;
        OnPropertyChanged(nameof(Matches));
        if (matches.Count == 0) {
            ActiveMatchIndex = -1;
            OnPropertyChanged(nameof(FindStatus));
            ActiveMatchChanged?.Invoke(this, -1);
            return false;
        }

        int caretOffset = LineColumnToOffset(CaretLine, CaretColumn);
        int searchStartOffset = selectionStartLine.HasValue && selectionStartColumn.HasValue
            ? LineColumnToOffset(selectionStartLine.Value, selectionStartColumn.Value)
            : caretOffset;
        int searchEndOffset = selectionEndLine.HasValue && selectionEndColumn.HasValue
            ? LineColumnToOffset(selectionEndLine.Value, selectionEndColumn.Value)
            : caretOffset;
        int chosen = -1;
        if (forward) {
            for (int i = 0; i < matches.Count; i++) {
                if (matches[i].Start >= searchEndOffset) {
                    chosen = i;
                    break;
                }
            }
            if (chosen < 0)
                chosen = 0;
        }
        else {
            for (int i = matches.Count - 1; i >= 0; i--) {
                if (matches[i].Start < searchStartOffset) {
                    chosen = i;
                    break;
                }
            }
            if (chosen < 0)
                chosen = matches.Count - 1;
        }
        ActiveMatchIndex = chosen;
        OnPropertyChanged(nameof(FindStatus));
        ActiveMatchChanged?.Invoke(this, chosen);
        return true;
    }

    /// <summary>
    /// Replaces the active match with <see cref="ReplaceText"/>, pushes an undo snapshot and selects
    /// the next match. Regex queries expand <c>$1</c>/<c>${name}</c> in the replacement and unescape
    /// <c>\n</c>/<c>\t</c>/<c>\r</c> like the baseline search service.
    /// </summary>
    public bool ReplaceNext()
    {
        if (IsEditableIl || string.IsNullOrEmpty(FindQuery))
            return false;
        if (!EnsureMatchesAvailable())
            return false;
        int index = ActiveMatchIndex;
        if (index < 0 || index >= Matches.Count)
            index = 0;
        var match = Matches[index];
        string current = Text;
        if (match.Start < 0 || match.Length <= 0 || match.Start + match.Length > current.Length)
            return false;
        if (!TryGetReplacementText(match, out string replacement))
            return false;

        string newText = current.Substring(0, match.Start) + replacement + current.Substring(match.Start + match.Length);
        PushUndoSnapshot(current);
        ApplyViewerText(newText);

        int newPosition = match.Start + replacement.Length;
        var newMatches = TextSearch.FindAll(newText, FindQuery, FindMatchCase, FindWholeWord, FindUseRegex);
        _matches = newMatches;
        OnPropertyChanged(nameof(Matches));
        if (newMatches.Count == 0) {
            ActiveMatchIndex = -1;
            OnPropertyChanged(nameof(FindStatus));
            ActiveMatchChanged?.Invoke(this, -1);
            return true;
        }
        int nextIndex = 0;
        for (int i = 0; i < newMatches.Count; i++) {
            if (newMatches[i].Start >= newPosition) {
                nextIndex = i;
                break;
            }
        }
        _activeMatchIndex = nextIndex;
        OnPropertyChanged(nameof(ActiveMatchIndex));
        OnPropertyChanged(nameof(FindStatus));
        ActiveMatchChanged?.Invoke(this, nextIndex);
        return true;
    }

    /// <summary>Replaces every non-overlapping match; returns the replacement count.</summary>
    public int ReplaceAll()
    {
        if (IsEditableIl || string.IsNullOrEmpty(FindQuery))
            return 0;
        string oldText = Text;
        string replacementPattern = ReplaceText ?? "";
        int count = 0;
        string newText;
        if (FindUseRegex)
        {
            if (!TryReplaceAllRegex(oldText, replacementPattern, out newText, out count))
                return 0;
        }
        else
        {
            newText = ReplaceAllLiteral(oldText, out count);
        }
        if (count == 0)
            return 0;
        PushUndoSnapshot(oldText);
        ApplyViewerText(newText);
        RecomputeMatchesAfterTextEdit(selectFirst: false);
        return count;
    }

    private string ReplaceAllLiteral(string oldText, out int count)
    {
        count = 0;
        string query = FindQuery;
        var comparison = FindMatchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        string replacement = ReplaceText ?? "";
        var sb = new StringBuilder(oldText.Length);
        int position = 0;
        int lastCopied = 0;
        while (position <= oldText.Length - query.Length) {
            int found = oldText.IndexOf(query, position, comparison);
            if (found < 0)
                break;
            bool accept = true;
            if (FindWholeWord) {
                if (found > 0 && TextSearch.IsIdentifierChar(oldText[found - 1]))
                    accept = false;
                int after = found + query.Length;
                if (after < oldText.Length && TextSearch.IsIdentifierChar(oldText[after]))
                    accept = false;
            }
            if (!accept) {
                position = found + 1;
                continue;
            }
            sb.Append(oldText, lastCopied, found - lastCopied);
            sb.Append(replacement);
            count++;
            position = found + query.Length;
            lastCopied = found + query.Length;
        }
        sb.Append(oldText, lastCopied, oldText.Length - lastCopied);
        return sb.ToString();
    }

    private bool TryReplaceAllRegex(string oldText, string replacementPattern, out string newText, out int count)
    {
        newText = oldText;
        count = 0;
        Regex regex;
        try {
            var options = RegexOptions.Multiline | RegexOptions.CultureInvariant;
            if (!FindMatchCase)
                options |= RegexOptions.IgnoreCase;
            var pattern = FindWholeWord ? TextSearch.WrapRegexWholeWord(FindQuery) : FindQuery;
            regex = new Regex(pattern, options);
        }
        catch (ArgumentException) {
            return false;
        }
        try {
            string pattern = UnescapeRegexReplacement(replacementPattern);
            var matches = regex.Matches(oldText);
            var sb = new StringBuilder(oldText.Length);
            int lastCopied = 0;
            foreach (Match match in matches) {
                if (!match.Success || match.Length == 0)
                    continue;
                sb.Append(oldText, lastCopied, match.Index - lastCopied);
                sb.Append(match.Result(pattern));
                count++;
                lastCopied = match.Index + match.Length;
            }
            if (count == 0)
                return false;
            sb.Append(oldText, lastCopied, oldText.Length - lastCopied);
            newText = sb.ToString();
            return true;
        }
        catch (ArgumentException) {
            return false;
        }
        catch (RegexMatchTimeoutException) {
            return false;
        }
    }

    private bool TryGetReplacementText(TextMatch match, out string replacement)
    {
        if (!FindUseRegex) {
            replacement = ReplaceText ?? "";
            return true;
        }
        replacement = "";
        try {
            var options = RegexOptions.Multiline | RegexOptions.CultureInvariant;
            if (!FindMatchCase)
                options |= RegexOptions.IgnoreCase;
            var regexPattern = FindWholeWord ? TextSearch.WrapRegexWholeWord(FindQuery) : FindQuery;
            var regex = new Regex(regexPattern, options);
            var m = regex.Match(Text, match.Start);
            if (!m.Success || m.Index != match.Start || m.Length != match.Length)
                return false;
            string pattern = UnescapeRegexReplacement(ReplaceText ?? "");
            replacement = m.Result(pattern);
            return true;
        }
        catch (ArgumentException) {
            return false;
        }
        catch (RegexMatchTimeoutException) {
            return false;
        }
    }

    private static string UnescapeRegexReplacement(string s)
    {
        if (s.IndexOf('\\') < 0)
            return s;
        var sb = new StringBuilder(s.Length);
        for (int i = 0; i < s.Length; i++) {
            char c = s[i];
            if (c == '\\' && i + 1 < s.Length) {
                i++;
                c = s[i];
                switch (c) {
                    case 't': sb.Append('\t'); break;
                    case 'n': sb.Append('\n'); break;
                    case 'r': sb.Append('\r'); break;
                    default:
                        sb.Append('\\');
                        sb.Append(c);
                        break;
                }
            }
            else sb.Append(c);
        }
        return sb.ToString();
    }

    // ---------------------------------------------------------------------
    // Viewer text overrides, undo/redo and revert
    // ---------------------------------------------------------------------

    public bool CanUndoTextEdit => _undoTexts.Count > 0;
    public bool CanRedoTextEdit => _redoTexts.Count > 0;

    private void PushUndoSnapshot(string previousText)
    {
        _undoTexts.Add(previousText);
        if (_undoTexts.Count > MaxTextUndoEntries)
            _undoTexts.RemoveAt(0);
        _redoTexts.Clear();
        OnPropertyChanged(nameof(CanUndoTextEdit));
        OnPropertyChanged(nameof(CanRedoTextEdit));
    }

    private void ApplyViewerText(string newText)
    {
        if (string.Equals(_highlighted.Text, newText, StringComparison.Ordinal))
            return;
        _highlighted = HighlightedDocument.Create(newText, CodeLanguage);
        OnPropertyChanged(nameof(Highlighted));
        OnPropertyChanged(nameof(Text));
        OnPropertyChanged(nameof(LineCount));
        OnPropertyChanged(nameof(StatusDetail));
        if (!IsEditableIl)
            IsModified = !string.Equals(_highlighted.Text, _originalText, StringComparison.Ordinal);
    }

    private void RecomputeMatchesAfterTextEdit(bool selectFirst)
    {
        if (string.IsNullOrEmpty(FindQuery)) {
            _matches = Array.Empty<TextMatch>();
            OnPropertyChanged(nameof(Matches));
            ActiveMatchIndex = -1;
            OnPropertyChanged(nameof(FindStatus));
            ActiveMatchChanged?.Invoke(this, -1);
            return;
        }
        var matches = TextSearch.FindAll(Text, FindQuery, FindMatchCase, FindWholeWord, FindUseRegex);
        _matches = matches;
        OnPropertyChanged(nameof(Matches));
        int index = selectFirst && matches.Count > 0 ? 0 : -1;
        _activeMatchIndex = index;
        OnPropertyChanged(nameof(ActiveMatchIndex));
        OnPropertyChanged(nameof(FindStatus));
        ActiveMatchChanged?.Invoke(this, index);
    }

    /// <summary>Undoes the last viewer Replace/Revert edit (Ctrl+Z in the read-only viewer).</summary>
    public bool UndoTextEdit()
    {
        if (IsEditableIl || _undoTexts.Count == 0)
            return false;
        string current = Text;
        string previous = _undoTexts[^1];
        _undoTexts.RemoveAt(_undoTexts.Count - 1);
        _redoTexts.Add(current);
        ApplyViewerText(previous);
        RecomputeMatchesAfterTextEdit(selectFirst: true);
        OnPropertyChanged(nameof(CanUndoTextEdit));
        OnPropertyChanged(nameof(CanRedoTextEdit));
        return true;
    }

    /// <summary>Redoes the last undone viewer Replace/Revert edit (Ctrl+Y / Ctrl+Shift+Z).</summary>
    public bool RedoTextEdit()
    {
        if (IsEditableIl || _redoTexts.Count == 0)
            return false;
        string current = Text;
        string next = _redoTexts[^1];
        _redoTexts.RemoveAt(_redoTexts.Count - 1);
        _undoTexts.Add(current);
        ApplyViewerText(next);
        RecomputeMatchesAfterTextEdit(selectFirst: true);
        OnPropertyChanged(nameof(CanUndoTextEdit));
        OnPropertyChanged(nameof(CanRedoTextEdit));
        return true;
    }

    /// <summary>Restores the original decompiled text (undoable through <see cref="UndoTextEdit"/>).</summary>
    public void RevertText()
    {
        if (IsEditableIl)
            return;
        if (string.Equals(Text, _originalText, StringComparison.Ordinal))
            return;
        PushUndoSnapshot(Text);
        ApplyViewerText(_originalText);
        RecomputeMatchesAfterTextEdit(selectFirst: true);
        OnPropertyChanged(nameof(CanUndoTextEdit));
        OnPropertyChanged(nameof(CanRedoTextEdit));
    }

    private int GetLineLength(int line1Based)
    {
        var lines = _highlighted.Lines;
        if (lines.Count == 0)
            return 0;
        int index = Math.Clamp(line1Based - 1, 0, lines.Count - 1);
        return lines[index]?.Length ?? 0;
    }

    private int LineColumnToOffset(int line1Based, int column1Based)
    {
        var lines = _highlighted.Lines;
        if (lines.Count == 0)
            return 0;
        int line = Math.Clamp(line1Based - 1, 0, lines.Count - 1);
        int column = Math.Clamp(column1Based - 1, 0, lines[line]?.Length ?? 0);
        var hl = _highlighted.HighlightedLines;
        if (hl is not null && hl.Count == lines.Count)
            return hl[line].Start + column;
        int offset = 0;
        for (int i = 0; i < line; i++)
            offset += (lines[i]?.Length ?? 0) + 1;
        return offset + column;
    }

    public override string ToString() => Title;
}

/// <summary>One hover reference span in a BAML document.</summary>
public sealed record BamlTooltipSpan(int Line, int Column, int Length, string Kind, string Text);
