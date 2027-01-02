using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Diagnostics;
using Avalonia.Threading;
using DnSpy.App.Services;
using DnSpy.App.Views;
using DnSpy.Core;
using DnSpy.Extensions;
using dnlib.DotNet;

namespace DnSpy.App.ViewModels;

/// <summary>Severity filter for the Edit Code diagnostics panel.</summary>
public enum DiagnosticFilter
{
    All,
    Errors,
    Warnings,
}

/// <summary>One row in the Edit Code diagnostics list.</summary>
public sealed class DiagnosticItemViewModel
{
    private readonly string _fallbackFileName;
    public DiagnosticItemViewModel(CSharpDiagnosticInfo info, string fallbackFileName = "main.cs")
    {
        _fallbackFileName = string.IsNullOrWhiteSpace(fallbackFileName) ? "main.cs" : fallbackFileName;
        Severity = info.Severity ?? "";
        Id = info.Id ?? "";
        Message = info.Message ?? "";
        File = info.File ?? "";
        FullPath = string.IsNullOrWhiteSpace(info.File) ? _fallbackFileName : info.File;
        HelpUri = info.HelpUri;
        Line = info.Line;
        Column = info.Column;

        if (Severity.Equals("Error", StringComparison.OrdinalIgnoreCase) ||
            Severity.Equals("Err", StringComparison.OrdinalIgnoreCase))
        {
            IsError = true;
            SeverityLabel = Localization.T("Error");
            Glyph = "✕";
        }
        else if (Severity.Equals("Warning", StringComparison.OrdinalIgnoreCase) ||
                 Severity.Equals("Warn", StringComparison.OrdinalIgnoreCase))
        {
            IsWarning = true;
            SeverityLabel = Localization.T("Warning");
            Glyph = "▲";
        }
        else
        {
            IsInfo = true;
            SeverityLabel = string.IsNullOrWhiteSpace(Severity) ? Localization.T("Info") : Capitalize(Severity);
            Glyph = "ℹ";
        }
    }

    public string Severity { get; }
    public string Id { get; }
    public string Message { get; }
    public string File { get; }
    public string FullPath { get; }
    public string? HelpUri { get; }
    public bool HasHelpUri => !string.IsNullOrWhiteSpace(HelpUri);
    public bool HasNoHelpUri => !HasHelpUri;
    public int Line { get; }
    public int Column { get; }

    public bool IsError { get; }
    public bool IsWarning { get; }
    public bool IsInfo { get; }
    public string SeverityLabel { get; }
    public string Glyph { get; }

    public string FileDisplay
    {
        get
        {
            if (string.IsNullOrWhiteSpace(File))
                return _fallbackFileName;
            try
            {
                var name = Path.GetFileName(File);
                return string.IsNullOrWhiteSpace(name) ? File : name;
            }
            catch
            {
                return File;
            }
        }
    }

    public string CopyLine => $"{FileDisplay}({Line},{Column}): {SeverityLabel.ToLowerInvariant()} {Id}: {Message}";

    private static string Capitalize(string value) =>
        value.Length == 0 ? value : char.ToUpperInvariant(value[0]) + value[1..].ToLowerInvariant();
}

/// <summary>One editable document in the Edit Code window (main.cs, main.g.cs or added sources).</summary>
public sealed class EditCodeDocumentViewModel : ObservableObject
{
    private string _text;

    public EditCodeDocumentViewModel(string name, string text, bool isMain = false, bool isGenerated = false)
    {
        Name = string.IsNullOrWhiteSpace(name) ? "main.cs" : name;
        _text = text ?? "";
        OriginalText = _text;
        IsMain = isMain;
        IsGenerated = isGenerated;
    }

    public string Name { get; }
    public bool IsMain { get; }
    public bool IsGenerated { get; }
    public string DisplayName => IsGenerated ? string.Format(CultureInfo.CurrentCulture, Localization.T("{0} (generated)"), Name) : Name;
    public string OriginalText { get; }

    public string Text
    {
        get => _text;
        set
        {
            var text = value ?? "";
            if (string.Equals(_text, text, StringComparison.Ordinal))
                return;
            _text = text;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsModified));
        }
    }

    public bool IsModified => !string.Equals(_text, OriginalText, StringComparison.Ordinal);

    public override string ToString() => DisplayName;
}

/// <summary>
/// View model behind the top-level Edit Code window. Decompiles a type/member (or creates a new
/// type template), runs the AsmEditor C# compile/merge service and exposes diagnostics and status
/// to the view.
/// </summary>
public sealed class EditCodeWindowViewModel : ObservableObject
{
    private readonly MainWindowViewModel _main;
    private readonly LoadedAssembly _assembly;
    private readonly int? _typeToken;
    private readonly int? _memberToken;
    private readonly int _memberLineOffset;
    private readonly string _namespace;
    private readonly string? _suggestedName;
    private readonly NewTypeOptions? _newTypeOptions;
    private readonly ICSharpEditorService? _service;
    private readonly DecompilerLanguage _language;
    private readonly CancellationTokenSource _lifetimeCts = new();

    private CSharpSourceDocument? _sourceDocument;
    private EditCodeDocumentViewModel? _selectedDocument;
    private string _originalCode = "";
    private string _codeText = "";
    private bool _hasSource;
    private bool _isLoading;
    private bool _isCompiling;
    private bool _isAutoCompiling;
    private bool _hasCompiled;
    private bool _lastCompileSucceeded;
    private bool _hasDiagnosticsResult;

    private bool _disposed;
    private DiagnosticFilter _filter = DiagnosticFilter.All;
    private string _filterText = "";
    private DiagnosticItemViewModel? _selectedDiagnostic;
    private CancellationTokenSource? _autoCompileCts;
    private Task _autoCompileTask = Task.CompletedTask;
    private int _autoCompileGeneration;
    private bool _autoCompileRunning;
    private int _autoCompileRunningGeneration;

    private string _statusText = Localization.T("Loading…");
    private string _elapsedText = "";
    private string _summaryText = string.Format(CultureInfo.CurrentCulture, Localization.T("{0} error(s), {1} warning(s)"), 0, 0);
    private string _caretText = string.Format(CultureInfo.CurrentCulture, Localization.T("Ln {0}, Col {1}"), 1, 1);
    private string _emptyStateText = Localization.T("Compile to check for errors.");
    private bool _isFindVisible;
    private bool _isReplaceMode;
    private bool _isIncrementalSearchActive;
    private string _findQuery = "";
    private string _replaceText = "";
    private bool _findMatchCase;
    private bool _findWholeWord;
    private bool _findUseRegex;
    private string _findStatus = "";

    public EditCodeWindowViewModel(MainWindowViewModel main, LoadedAssembly assembly, int typeToken, int? memberToken = null, bool addMembersOnly = false, int memberLineOffset = 0, DecompilerLanguage language = DecompilerLanguage.CSharp)
    {
        _main = main;
        _assembly = assembly;
        _language = language;
        _typeToken = typeToken;
        _memberToken = memberToken;
        _memberLineOffset = Math.Max(0, memberLineOffset);
        _namespace = "";
        _newTypeOptions = null;
        Mode = addMembersOnly ? EditCodeMode.AddMembers : EditCodeMode.EditType;
        var langName = LanguageDisplayName;

        var typeNode = assembly.FindNodeByToken(typeToken);
        var typeName = typeNode?.MetadataObject is TypeDef typeDef
            ? DisplayFormatter.FormatTypeDefName(typeDef)
            : typeNode?.DisplayName ?? $"0x{typeToken:X8}";

        MemberDisplay = null;
        if (addMembersOnly)
        {
            TypeName = typeName;
            Title = string.Format(CultureInfo.CurrentCulture, Localization.T("Add Class Members - {0} @{1:X8}"), typeName, typeToken);
            ModeDescription = string.Format(CultureInfo.CurrentCulture, Localization.T("Add Class Members — {0} ({1})"), typeName, langName);
            ModeShortText = string.Format(CultureInfo.CurrentCulture, Localization.T("{0} · Add Class Members"), langName);
            ModeLogText = Localization.T("Add Class Members");
        }
        else if (memberToken is { } mt)
        {
            var memberNode = assembly.FindNodeByToken(mt);
            var memberDisplay = FormatMemberNodeDisplay(memberNode, mt);
            MemberDisplay = memberDisplay;
            TypeName = typeName;
            Title = string.Format(CultureInfo.CurrentCulture, Localization.T("Edit Code - {0} @{1:X8}"), memberDisplay, mt);
            ModeDescription = string.Format(CultureInfo.CurrentCulture, Localization.T("Edit Method — {0}.{1} ({2})"), typeName, memberDisplay, langName);
            ModeShortText = string.Format(CultureInfo.CurrentCulture, Localization.T("{0} · Edit Method"), langName);
            ModeLogText = Localization.T("Edit Method");
        }
        else
        {
            TypeName = typeName;
            Title = string.Format(CultureInfo.CurrentCulture, Localization.T("Edit Class - {0} @{1:X8}"), typeName, typeToken);
            ModeDescription = string.Format(CultureInfo.CurrentCulture, Localization.T("Edit Class — {0} ({1})"), typeName, langName);
            ModeShortText = string.Format(CultureInfo.CurrentCulture, Localization.T("{0} · Edit Class"), langName);
            ModeLogText = Localization.T("Edit Class");
        }

        _service = ResolveService(main, language);
        _isLoading = _service is not null;

        _main.PropertyChanged += OnMainPropertyChanged;
        _main.Settings.Changed += OnAppSettingsChanged;
        InitializationTask = InitializeCoreAsync();
    }

    public EditCodeWindowViewModel(MainWindowViewModel main, LoadedAssembly assembly, string @namespace, string? suggestedName = null, DecompilerLanguage language = DecompilerLanguage.CSharp)
        : this(main, assembly, new NewTypeOptions
        {
            Namespace = @namespace ?? "",
            Name = suggestedName ?? "NewClass",
        }, language)
    {
    }

    public EditCodeWindowViewModel(MainWindowViewModel main, LoadedAssembly assembly, NewTypeOptions options, DecompilerLanguage language = DecompilerLanguage.CSharp)
    {
        _main = main;
        _assembly = assembly;
        _language = language;
        _typeToken = null;
        _memberToken = null;
        _memberLineOffset = 0;
        _newTypeOptions = options ?? new NewTypeOptions();
        _namespace = _newTypeOptions.Namespace ?? "";
        _suggestedName = _newTypeOptions.Name;
        Mode = EditCodeMode.AddType;
        var langName = LanguageDisplayName;

        var name = string.IsNullOrWhiteSpace(_newTypeOptions.Name) ? "NewClass" : _newTypeOptions.Name.Trim();
        TypeName = name;
        MemberDisplay = null;
        var fullName = string.IsNullOrEmpty(_namespace) ? name : $"{_namespace}.{name}";
        var assemblyName = assembly.Assembly?.Name?.String ?? Path.GetFileNameWithoutExtension(assembly.Path);
        var assemblyVersion = assembly.Assembly?.Version;
        var assemblyDisplay = assemblyVersion is null ? assemblyName : $"{assemblyName} ({assemblyVersion})";
        Title = string.Format(CultureInfo.CurrentCulture, Localization.T("Add Class - {0}"), assemblyDisplay);
        ModeDescription = string.Format(CultureInfo.CurrentCulture, Localization.T("Add Class — {0} ({1})"), fullName, langName);
        ModeShortText = string.Format(CultureInfo.CurrentCulture, Localization.T("{0} · Add Class"), langName);
        ModeLogText = Localization.T("Add Class");

        _service = ResolveService(main, language);
        _isLoading = _service is not null;

        _main.PropertyChanged += OnMainPropertyChanged;
        _main.Settings.Changed += OnAppSettingsChanged;
        InitializationTask = InitializeCoreAsync();
    }

    public EditCodeWindowViewModel(MainWindowViewModel main, LoadedAssembly assembly, CompilationKind kind, DecompilerLanguage language = DecompilerLanguage.CSharp)
    {
        _main = main;
        _assembly = assembly;
        _language = language;
        _typeToken = null;
        _memberToken = null;
        _memberLineOffset = 0;
        _namespace = "";
        _suggestedName = null;
        _newTypeOptions = null;
        Mode = kind == CompilationKind.EditAssembly ? EditCodeMode.EditAssembly : EditCodeMode.EditType;
        var langName = LanguageDisplayName;
        var assemblyName = assembly.Assembly?.Name?.String ?? Path.GetFileNameWithoutExtension(assembly.Path);
        var assemblyVersion = assembly.Assembly?.Version;
        var assemblyDisplay = assemblyVersion is null ? assemblyName : $"{assemblyName} ({assemblyVersion})";
        TypeName = assemblyName;
        MemberDisplay = null;
        Title = string.Format(CultureInfo.CurrentCulture, Localization.T("Edit Assembly Attributes - {0}"), assemblyDisplay);
        ModeDescription = string.Format(CultureInfo.CurrentCulture, Localization.T("Edit Assembly Attributes — {0} ({1})"), assemblyDisplay, langName);
        ModeShortText = string.Format(CultureInfo.CurrentCulture, Localization.T("{0} · Edit Assembly Attributes"), langName);
        ModeLogText = Localization.T("Edit Assembly Attributes");
        _service = ResolveService(main, language);
        _isLoading = _service is not null;
        _main.PropertyChanged += OnMainPropertyChanged;
        _main.Settings.Changed += OnAppSettingsChanged;
        InitializationTask = InitializeCoreAsync();
    }

    private static string FormatMemberNodeDisplay(AssemblyTreeNode? memberNode, int token)
    {
        if (memberNode?.MetadataObject is IMemberDef member)
        {
            switch (member)
            {
                case MethodDef method:
                    var signature = DisplayFormatter.FormatMethodSignature(method);
                    if (!method.IsConstructor && !method.IsStaticConstructor)
                        signature += " : " + DisplayFormatter.FormatType(method.ReturnType);
                    return signature;
                case PropertyDef property:
                    return $"{DisplayFormatter.StripArity(property.Name?.String ?? "")} : {DisplayFormatter.FormatType(property.PropertySig?.RetType)}";
                case EventDef evt:
                    return $"{DisplayFormatter.StripArity(evt.Name?.String ?? "")} : {DisplayFormatter.FormatType(evt.EventType?.ToTypeSig())}";
                case FieldDef field:
                    return $"{DisplayFormatter.StripArity(field.Name?.String ?? "")} : {DisplayFormatter.FormatType(field.FieldType)}";
            }
        }
        return memberNode?.DisplayName ?? $"0x{token:X8}";
    }

    private static ICSharpEditorService? ResolveService(MainWindowViewModel main, DecompilerLanguage language)
    {
        try
        {
            var ext = main.Extensions.Get<IAsmEditorExtension>();
            if (language == DecompilerLanguage.VisualBasic)
            {
                var vb = ext?.VisualBasicEditor;
                return vb is null ? null : new VisualBasicEditorAdapter(vb);
            }
            return ext?.CSharpEditor;
        }
        catch
        {
            return null;
        }
    }

    public bool IsVisualBasic => _language == DecompilerLanguage.VisualBasic;
    public DecompilerLanguage Language => _language;
    public string LanguageDisplayName => IsVisualBasic ? "VB" : "C#";
    public string LanguageLongName => IsVisualBasic ? "Visual Basic" : "C#";
    public DnSpy.Core.Text.CodeLanguage EditorCodeLanguage => IsVisualBasic ? DnSpy.Core.Text.CodeLanguage.VisualBasic : DnSpy.Core.Text.CodeLanguage.CSharp;
    public string SourceFileName => IsVisualBasic ? "main.vb" : "main.cs";
    public string GeneratedFileName => IsVisualBasic ? "main.g.vb" : "main.g.cs";

    public EditCodeMode Mode { get; }
    public LoadedAssembly Assembly => _assembly;
    public NewTypeOptions? AddTypeOptions => _newTypeOptions;
    public string Title { get; }
    public string TypeName { get; }
    public string? MemberDisplay { get; }
    public string ModeDescription { get; }
    public string ModeShortText { get; }
    public string ModeLogText { get; }
    public int? MemberToken => _memberToken;
    public int? TypeToken => _typeToken;
    public int SourceLineOffset => _memberLineOffset;
    public bool IsAddType => Mode == EditCodeMode.AddType;
    public bool IsAddMembers => Mode == EditCodeMode.AddMembers;
    public bool IsEditAssembly => Mode == EditCodeMode.EditAssembly;

    public Task InitializationTask { get; }

    public ObservableCollection<DiagnosticItemViewModel> AllDiagnostics { get; } = new();
    public ObservableCollection<DiagnosticItemViewModel> Diagnostics { get; } = new();

    public ObservableCollection<EditCodeDocumentViewModel> Documents { get; } = new();
    public ObservableCollection<string> AdditionalReferences { get; } = new();

    public EditCodeDocumentViewModel? SelectedDocument
    {
        get => _selectedDocument;
        set
        {
            if (ReferenceEquals(_selectedDocument, value))
                return;
            _selectedDocument = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(CodeText));
            OnPropertyChanged(nameof(OriginalCode));
            OnPropertyChanged(nameof(IsModified));
            OnPropertyChanged(nameof(FileName));
            OnPropertyChanged(nameof(HasContextDocument));
        }
    }

    public bool HasContextDocument => Documents.Any(d => d.IsGenerated);
    public bool HasAdditionalReferences => AdditionalReferences.Count > 0;
    public bool CanSwitchDocument => _hasSource && !_isCompiling && !_isAutoCompiling;
    public IReadOnlyList<EditCodeDocumentViewModel> DocumentList => Documents;
    public IReadOnlyList<string> AdditionalReferenceList => AdditionalReferences;

    public string FileName => _selectedDocument?.Name ?? _sourceDocument?.FileName ?? SourceFileName;
    public int TargetLine => _sourceDocument?.TargetLine ?? 1;
    public int TargetColumn => _sourceDocument?.TargetColumn ?? 1;

    private AppSettings VbSettings => _main.Settings;

    public string EditorFontFamily => IsVisualBasic
        ? (string.IsNullOrWhiteSpace(VbSettings.CodeEditorVbFontFamily) ? _main.EditorFontFamily : VbSettings.CodeEditorVbFontFamily)
        : _main.CodeEditorEffectiveFontFamily;
    public double EditorFontSize => IsVisualBasic
        ? (VbSettings.CodeEditorVbFontSize > 0 ? VbSettings.CodeEditorVbFontSize : _main.EditorFontSize)
        : _main.CodeEditorEffectiveFontSize;
    public bool ShowLineNumbers => IsVisualBasic ? VbSettings.CodeEditorVbShowLineNumbers : _main.CodeEditorShowLineNumbers;
    public bool WordWrap => IsVisualBasic ? VbSettings.CodeEditorVbWordWrap : _main.CodeEditorWordWrap;
    public bool HighlightCurrentLine => IsVisualBasic ? VbSettings.CodeEditorVbHighlightCurrentLine : _main.CodeEditorHighlightCurrentLine;
    public int TabSize => IsVisualBasic ? VbSettings.CodeEditorVbTabSize : _main.CodeEditorTabSize;
    public int IndentationSize => IsVisualBasic ? VbSettings.CodeEditorVbIndentationSize : _main.CodeEditorIndentationSize;
    public bool ConvertTabsToSpaces => IsVisualBasic ? VbSettings.CodeEditorVbConvertTabsToSpaces : _main.CodeEditorConvertTabsToSpaces;
    public bool AllowScrollBelowDocument => IsVisualBasic ? VbSettings.CodeEditorVbAllowScrollBelowDocument : _main.CodeEditorAllowScrollBelowDocument;
    public bool ShowSpaces => IsVisualBasic ? VbSettings.CodeEditorVbShowSpaces : _main.CodeEditorShowSpaces;
    public bool ShowTabs => IsVisualBasic ? VbSettings.CodeEditorVbShowTabs : _main.CodeEditorShowTabs;
    public bool ShowEndOfLine => IsVisualBasic ? VbSettings.CodeEditorVbShowEndOfLine : _main.CodeEditorShowEndOfLine;
    public bool EnableHyperlinks => IsVisualBasic ? VbSettings.CodeEditorVbEnableHyperlinks : _main.CodeEditorEnableHyperlinks;
    public bool MouseWheelZoomEnabled => IsVisualBasic ? VbSettings.CodeEditorVbMouseWheelZoom : _main.CodeEditorMouseWheelZoom;
    public bool ShowZoomControl => IsVisualBasic ? VbSettings.CodeEditorVbShowZoomControl : _main.CodeEditorShowZoomControl;
    public bool LineSeparators => IsVisualBasic ? VbSettings.CodeEditorVbLineSeparators : _main.CodeEditorLineSeparators;
    public bool UseVirtualSpace => IsVisualBasic ? VbSettings.CodeEditorVbUseVirtualSpace : _main.CodeEditorUseVirtualSpace;
    public int HorizontalScrollBarVisibility => IsVisualBasic ? VbSettings.CodeEditorVbHorizontalScrollBarVisibility : _main.CodeEditorHorizontalScrollBarVisibility;
    public int VerticalScrollBarVisibility => IsVisualBasic ? VbSettings.CodeEditorVbVerticalScrollBarVisibility : _main.CodeEditorVerticalScrollBarVisibility;
    public int BlockStructureLineKind => IsVisualBasic ? VbSettings.CodeEditorVbBlockStructureLineKind : _main.CodeEditorBlockStructureLineKind;
    public bool SelectionMargin => IsVisualBasic ? VbSettings.CodeEditorVbSelectionMargin : _main.CodeEditorSelectionMargin;
    public bool HighlightReferences => IsVisualBasic ? VbSettings.CodeEditorVbHighlightReferences : _main.CodeEditorHighlightReferences;
    public bool DisplayUrlsAsHyperlinks => IsVisualBasic ? VbSettings.CodeEditorVbDisplayUrlsAsHyperlinks : _main.CodeEditorDisplayUrlsAsHyperlinks;
    public bool WordWrapVisualGlyphs => IsVisualBasic ? VbSettings.CodeEditorVbWordWrapVisualGlyphs : _main.CodeEditorWordWrapVisualGlyphs;
    public bool HighlightRelatedKeywords => IsVisualBasic ? VbSettings.CodeEditorVbHighlightRelatedKeywords : _main.CodeEditorHighlightRelatedKeywords;
    public bool BraceMatching => IsVisualBasic ? VbSettings.CodeEditorVbBraceMatching : _main.CodeEditorBraceMatching;
    public bool ShowBlockStructure => IsVisualBasic ? VbSettings.CodeEditorVbShowBlockStructure : _main.CodeEditorShowBlockStructure;
    public bool CompressEmptyOrWhitespaceLines => IsVisualBasic ? VbSettings.CodeEditorVbCompressEmptyOrWhitespaceLines : _main.CodeEditorCompressEmptyOrWhitespaceLines;
    public bool CompressNonLetterLines => IsVisualBasic ? VbSettings.CodeEditorVbCompressNonLetterLines : _main.CodeEditorCompressNonLetterLines;
    public bool MinimumLineSpacing => IsVisualBasic ? VbSettings.CodeEditorVbMinimumLineSpacing : _main.CodeEditorMinimumLineSpacing;
    public bool GlyphMargin => IsVisualBasic ? VbSettings.CodeEditorVbGlyphMargin : _main.CodeEditorGlyphMargin;
    public bool CutOrCopyBlankLineIfNoSelection => IsVisualBasic ? VbSettings.CodeEditorVbCutOrCopyBlankLineIfNoSelection : _main.CodeEditorCutOrCopyBlankLineIfNoSelection;
    public bool ForceClearTypeIfNeeded => IsVisualBasic ? VbSettings.CodeEditorVbForceClearTypeIfNeeded : _main.CodeEditorForceClearTypeIfNeeded;
    public CSharpCompileOptions CompileOptions => CreateCompileOptionsWithReferences();
    public VisualBasicCompileOptions VisualBasicCompileOptions => CreateVisualBasicCompileOptionsWithReferences();
    public bool AutoCompileEnabled => _main.AutoCompileEnabled;
    public int AutoCompileDelayMilliseconds => _main.AutoCompileDelayMilliseconds;
    public Task AutoCompileTask => _autoCompileTask;

    public string OriginalCode => _selectedDocument?.OriginalText ?? _originalCode;

    public string CodeText
    {
        get => _selectedDocument?.Text ?? _codeText;
        set
        {
            var text = value ?? "";
            if (string.Equals(CodeText, text, StringComparison.Ordinal))
                return;
            if (_selectedDocument is not null)
                _selectedDocument.Text = text;
            if (_selectedDocument is null || _selectedDocument.IsMain)
                _codeText = text;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsModified));
            if (_hasSource)
                ResetForEdit();
        }
    }

    public bool HasSource => _hasSource;
    public bool IsModified => _hasSource && (_selectedDocument?.IsModified ?? !string.Equals(_codeText, _originalCode, StringComparison.Ordinal));

    public bool IsLoading
    {
        get => _isLoading;
        private set
        {
            if (SetProperty(ref _isLoading, value))
            {
                OnPropertyChanged(nameof(CanCompile));
                OnPropertyChanged(nameof(IsEmptyVisible));
                OnPropertyChanged(nameof(CanSwitchDocument));
            }
        }
    }

    public bool IsCompiling
    {
        get => _isCompiling;
        private set
        {
            if (SetProperty(ref _isCompiling, value))
            {
                OnPropertyChanged(nameof(CanCompile));
                OnPropertyChanged(nameof(IsEmptyVisible));
                OnPropertyChanged(nameof(IsBusy));
                OnPropertyChanged(nameof(CanSwitchDocument));
            }
        }
    }

    public bool IsAutoCompiling
    {
        get => _isAutoCompiling;
        private set
        {
            if (SetProperty(ref _isAutoCompiling, value))
            {
                OnPropertyChanged(nameof(IsBusy));
                OnPropertyChanged(nameof(CanSwitchDocument));
            }
        }
    }

    public bool IsBusy => _isCompiling || _isAutoCompiling;

    public bool CanCompile => !_disposed && _service is not null && _hasSource && !_isLoading && !_isCompiling;

    public string StatusText
    {
        get => _statusText;
        private set => SetProperty(ref _statusText, value ?? "");
    }

    public string ElapsedText
    {
        get => _elapsedText;
        private set
        {
            if (SetProperty(ref _elapsedText, value ?? ""))
                OnPropertyChanged(nameof(HasElapsedText));
        }
    }

    public bool HasElapsedText => !string.IsNullOrEmpty(_elapsedText);

    public string SummaryText
    {
        get => _summaryText;
        private set => SetProperty(ref _summaryText, value ?? "");
    }

    public string CaretText
    {
        get => _caretText;
        private set => SetProperty(ref _caretText, value ?? "");
    }

    // ---- Find / Replace / Incremental search (editor overlay) ----
    public bool IsFindVisible
    {
        get => _isFindVisible;
        set
        {
            if (SetProperty(ref _isFindVisible, value)) {
                OnPropertyChanged(nameof(IsFindBarVisible));
                OnPropertyChanged(nameof(IsReplaceRowVisible));
            }
        }
    }

    public bool IsReplaceMode
    {
        get => _isReplaceMode;
        set
        {
            if (SetProperty(ref _isReplaceMode, value)) {
                OnPropertyChanged(nameof(IsReplaceRowVisible));
                OnPropertyChanged(nameof(CanReplace));
            }
        }
    }

    public bool IsIncrementalSearchActive
    {
        get => _isIncrementalSearchActive;
        set
        {
            if (SetProperty(ref _isIncrementalSearchActive, value)) {
                OnPropertyChanged(nameof(IsFindBarVisible));
                OnPropertyChanged(nameof(IsReplaceRowVisible));
            }
        }
    }

    public bool IsFindBarVisible => IsFindVisible && !IsIncrementalSearchActive;
    public bool IsReplaceRowVisible => IsFindBarVisible && IsReplaceMode;
    public bool CanReplace => IsReplaceMode && !string.IsNullOrEmpty(FindQuery);

    public string FindQuery
    {
        get => _findQuery;
        set
        {
            if (SetProperty(ref _findQuery, value ?? "")) {
                OnPropertyChanged(nameof(CanReplace));
                OnPropertyChanged(nameof(FindStatus));
            }
        }
    }

    public string ReplaceText
    {
        get => _replaceText;
        set => SetProperty(ref _replaceText, value ?? "");
    }

    public bool FindMatchCase
    {
        get => _findMatchCase;
        set => SetProperty(ref _findMatchCase, value);
    }

    public bool FindWholeWord
    {
        get => _findWholeWord;
        set => SetProperty(ref _findWholeWord, value);
    }

    public bool FindUseRegex
    {
        get => _findUseRegex;
        set => SetProperty(ref _findUseRegex, value);
    }

    public string FindStatus
    {
        get => _findStatus;
        set => SetProperty(ref _findStatus, value ?? "");
    }

    public string EmptyStateText
    {
        get => _emptyStateText;
        private set => SetProperty(ref _emptyStateText, value ?? "");
    }

    public int ErrorCount => AllDiagnostics.Count(d => d.IsError);
    public int WarningCount => AllDiagnostics.Count(d => d.IsWarning);
    public int InfoCount => AllDiagnostics.Count(d => d.IsInfo);

    public string AllFilterLabel => string.Format(CultureInfo.CurrentCulture, Localization.T("All ({0})"), ErrorCount + WarningCount);
    public string ErrorsFilterLabel => string.Format(CultureInfo.CurrentCulture, Localization.T("Errors ({0})"), ErrorCount);
    public string WarningsFilterLabel => string.Format(CultureInfo.CurrentCulture, Localization.T("Warnings ({0})"), WarningCount);

    public bool HasDiagnostics => Diagnostics.Count > 0;
    public bool IsEmptyVisible => Diagnostics.Count == 0;
    public bool HasAnyDiagnostics => AllDiagnostics.Count > 0;

    public DiagnosticFilter Filter => _filter;

    public bool FilterAll
    {
        get => _filter == DiagnosticFilter.All;
        set
        {
            if (value && _filter != DiagnosticFilter.All)
                SetFilter(DiagnosticFilter.All);
        }
    }

    public bool FilterErrors
    {
        get => _filter == DiagnosticFilter.Errors;
        set
        {
            if (value && _filter != DiagnosticFilter.Errors)
                SetFilter(DiagnosticFilter.Errors);
        }
    }

    public bool FilterWarnings
    {
        get => _filter == DiagnosticFilter.Warnings;
        set
        {
            if (value && _filter != DiagnosticFilter.Warnings)
                SetFilter(DiagnosticFilter.Warnings);
        }
    }

    /// <summary>Text filter applied on top of the severity filter (code, message or file name).</summary>
    public string DiagnosticFilterText
    {
        get => _filterText;
        set
        {
            var text = value ?? "";
            if (!SetProperty(ref _filterText, text))
                return;
            RefreshFilteredDiagnostics();
        }
    }

    public DiagnosticItemViewModel? SelectedDiagnostic
    {
        get => _selectedDiagnostic;
        set => SetProperty(ref _selectedDiagnostic, value);
    }

    public bool NavigateDiagnostic(int delta)
    {
        if (Diagnostics.Count == 0)
            return false;
        int index = SelectedDiagnostic is null ? -1 : Diagnostics.IndexOf(SelectedDiagnostic);
        int next;
        if (index < 0)
            next = delta >= 0 ? 0 : Diagnostics.Count - 1;
        else
            next = (index + delta + Diagnostics.Count) % Diagnostics.Count;
        SelectedDiagnostic = Diagnostics[next];
        return true;
    }

    public void SetFilter(DiagnosticFilter filter)
    {
        if (_filter == filter)
            return;
        _filter = filter;
        RefreshFilteredDiagnostics();
        RaiseFilterProperties();
    }

    public void UpdateCaret(int line, int column)
    {
        CaretText = string.Format(CultureInfo.CurrentCulture, Localization.T("Ln {0}, Col {1}"), line, column);
    }

    public void NotifyRestored()
    {
        if (!_hasSource)
            return;
        StatusText = Localization.T("Restored original code.");
        _main.StatusMessage = string.Format(CultureInfo.CurrentCulture, Localization.T("Restored original {0} source."), LanguageLongName);
        OnPropertyChanged(nameof(IsModified));
    }

    public void RestoreSelectedDocument()
    {
        if (_selectedDocument is null)
            return;
        _selectedDocument.Text = _selectedDocument.OriginalText;
        if (_selectedDocument.IsMain)
            _codeText = _originalCode;
        OnPropertyChanged(nameof(CodeText));
        OnPropertyChanged(nameof(IsModified));
        NotifyRestored();
    }

    /// <summary>
    /// Copy all diagnostics in baseline TSV format:
    /// Severity\tCode\tDescription\tFullPath\tLine joined by '\n' (no header, ignores filter).
    /// </summary>
    public string FormatDiagnosticsForClipboard()
    {
        if (AllDiagnostics.Count == 0)
            return "";
        return string.Join("\n", AllDiagnostics.Select(d => FormatDiagnosticTsv(d)));
    }

    /// <summary>Copy selected diagnostics with the baseline column header row.</summary>
    public string FormatSelectedDiagnosticsForClipboard(IEnumerable<DiagnosticItemViewModel> diagnostics)
    {
        var list = diagnostics.ToList();
        if (list.Count == 0)
            return "";
        var header = Localization.T("Severity\tCode\tDescription\tFile\tLine");
        return header + "\n" + string.Join("\n", list.Select(d => FormatDiagnosticTsv(d)));
    }

    private static string FormatDiagnosticTsv(DiagnosticItemViewModel d) =>
        $"{d.SeverityLabel}\t{d.Id}\t{d.Message}\t{d.FullPath}\t{d.Line}";

    /// <summary>Selects the document referenced by a diagnostic path (main.cs/main.g.cs/added sources).</summary>
    public bool SelectDocumentForDiagnostic(string? file)
    {
        if (string.IsNullOrWhiteSpace(file))
            return false;
        var normalized = file!.Replace('\\', '/');
        var name = Path.GetFileName(normalized);
        var match = Documents.FirstOrDefault(d =>
            string.Equals(d.Name, name, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(Path.GetFileName(d.Name), name, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(d.Name, file, StringComparison.OrdinalIgnoreCase));
        if (match is null)
            return false;
        if (!ReferenceEquals(SelectedDocument, match))
            SelectedDocument = match;
        return true;
    }

    /// <summary>Shows the platform file picker and adds the selected assemblies as extra references.</summary>
    public async Task<int> PickAndAddAssemblyReferencesAsync()
    {
        var files = await _main.Dialogs.OpenAssembliesAsync();
        return files is null || files.Length == 0 ? 0 : AddReferencePaths(files);
    }

    /// <summary>Shows the platform file picker and adds the selected source files as extra documents.</summary>
    public async Task<int> PickAndAddSourceDocumentsAsync()
    {
        var files = await _main.Dialogs.PickFilesAsync(Localization.T("Add Source Code"));
        return files is null || files.Length == 0 ? 0 : AddSourceDocuments(files);
    }

    /// <summary>Adds extra metadata reference paths (deduplicated); returns how many were added.</summary>
    public int AddReferencePaths(IEnumerable<string> paths)
    {
        int added = 0;
        foreach (var rawPath in paths)
        {
            if (string.IsNullOrWhiteSpace(rawPath))
                continue;
            string fullPath;
            try
            {
                fullPath = Path.GetFullPath(rawPath.Trim());
            }
            catch
            {
                fullPath = rawPath.Trim();
            }
            if (!File.Exists(fullPath))
            {
                _main.Output.Add(string.Format(CultureInfo.CurrentCulture, Localization.T("Assembly reference not found: {0}"), fullPath), OutputLevel.Warning);
                continue;
            }
            if (AdditionalReferences.Any(r => string.Equals(r, fullPath, StringComparison.OrdinalIgnoreCase)))
                continue;
            AdditionalReferences.Add(fullPath);
            added++;
        }
        if (added > 0)
        {
            OnPropertyChanged(nameof(HasAdditionalReferences));
            _main.StatusMessage = string.Format(CultureInfo.CurrentCulture, Localization.T("Added {0} assembly reference(s)."), added);
            _main.Output.Add(string.Format(CultureInfo.CurrentCulture, Localization.T("Added {0} assembly reference(s) to {1} editor."), added, LanguageDisplayName), OutputLevel.Info);
            ScheduleAutoCompile();
        }
        return added;
    }

    /// <summary>Adds source files as additional editable documents; returns how many were added.</summary>
    public int AddSourceDocuments(IEnumerable<string> paths)
    {
        int added = 0;
        foreach (var rawPath in paths)
        {
            if (string.IsNullOrWhiteSpace(rawPath))
                continue;
            string fullPath;
            try
            {
                fullPath = Path.GetFullPath(rawPath.Trim());
            }
            catch
            {
                fullPath = rawPath.Trim();
            }
            if (!File.Exists(fullPath))
            {
                _main.Output.Add(string.Format(CultureInfo.CurrentCulture, Localization.T("Source file not found: {0}"), fullPath), OutputLevel.Warning);
                continue;
            }
            string text;
            try
            {
                text = File.ReadAllText(fullPath);
            }
            catch (Exception ex)
            {
                _main.Output.Add(string.Format(CultureInfo.CurrentCulture, Localization.T("Failed to read source file '{0}': {1}"), fullPath, ex.Message), OutputLevel.Error);
                continue;
            }
            var uniqueName = GetUniqueDocumentName(Path.GetFileName(fullPath));
            Documents.Add(new EditCodeDocumentViewModel(uniqueName, text));
            added++;
        }
        if (added > 0)
        {
            OnPropertyChanged(nameof(DocumentList));
            _main.StatusMessage = string.Format(CultureInfo.CurrentCulture, Localization.T("Added {0} source document(s)."), added);
            _main.Output.Add(string.Format(CultureInfo.CurrentCulture, Localization.T("Added {0} source document(s) to {1} editor."), added, LanguageDisplayName), OutputLevel.Info);
            ScheduleAutoCompile();
        }
        return added;
    }

    private string GetUniqueDocumentName(string desired)
    {
        if (string.IsNullOrWhiteSpace(desired))
            desired = IsVisualBasic ? "source.vb" : "source.cs";
        bool Conflicts(string name) => Documents.Any(d => string.Equals(d.Name, name, StringComparison.OrdinalIgnoreCase));
        if (!Conflicts(desired))
            return desired;
        var stem = Path.GetFileNameWithoutExtension(desired);
        var extension = Path.GetExtension(desired);
        for (int i = 2; i < 1000; i++)
        {
            var candidate = $"{stem}_{i}{extension}";
            if (!Conflicts(candidate))
                return candidate;
        }
        return desired;
    }

    public CSharpCompileOptions CreateCompileOptionsWithReferences()
    {
        var options = _main.CreateCSharpCompileOptions();
        if (AdditionalReferences.Count > 0)
            options = options with { AdditionalReferencePaths = AdditionalReferences.ToList() };
        return options;
    }

    private VisualBasicCompileOptions CreateVisualBasicCompileOptionsWithReferences()
    {
        var options = _main.CreateVisualBasicCompileOptions();
        if (AdditionalReferences.Count > 0)
            options = options with { AdditionalReferencePaths = AdditionalReferences.ToList() };
        return options;
    }

    private (ICSharpEditorService Service, CSharpCompileOptions Options) CreateServiceRequest()
    {
        var service = _service ?? throw new InvalidOperationException("The code editor service is unavailable.");
        if (service is VisualBasicEditorAdapter vb)
        {
            var vbOptions = CreateVisualBasicCompileOptionsWithReferences();
            return (vb.WithOptions(vbOptions), new CSharpCompileOptions { AdditionalReferencePaths = vbOptions.AdditionalReferencePaths });
        }
        return (service, CreateCompileOptionsWithReferences());
    }

    private CSharpSourceDocument CreateMainDocument(string mainText, string? generatedText)
    {
        var baseline = _sourceDocument ?? new CSharpSourceDocument(SourceFileName, mainText);
        return baseline with
        {
            FileName = SourceFileName,
            Text = mainText,
            ContextText = generatedText,
            ContextFileName = generatedText is null ? null : GeneratedFileName,
        };
    }

    private IReadOnlyList<CSharpSourceDocument> BuildCompileDocuments()
    {
        var main = Documents.FirstOrDefault(d => d.IsMain);
        var generated = Documents.FirstOrDefault(d => d.IsGenerated && d.Name == GeneratedFileName);
        var list = new List<CSharpSourceDocument>
        {
            CreateMainDocument(main?.Text ?? _codeText ?? "", generated?.Text),
        };
        foreach (var doc in Documents)
        {
            if (doc.IsMain || (doc.IsGenerated && doc.Name == GeneratedFileName))
                continue;
            list.Add(new CSharpSourceDocument(doc.Name, doc.Text));
        }
        return list;
    }

    private IReadOnlyList<CSharpSourceDocument> BuildCompletionDocuments(string activeText)
    {
        var active = _selectedDocument;
        var main = Documents.FirstOrDefault(d => d.IsMain);
        var generated = Documents.FirstOrDefault(d => d.IsGenerated && d.Name == GeneratedFileName);
        var list = new List<CSharpSourceDocument>();
        if (active is not null && active.IsMain)
        {
            list.Add(CreateMainDocument(activeText, generated?.Text));
        }
        else if (active is not null && active.IsGenerated && active.Name == GeneratedFileName)
        {
            list.Add(new CSharpSourceDocument(GeneratedFileName, activeText));
            var baseline = _sourceDocument ?? new CSharpSourceDocument(SourceFileName, main?.Text ?? "");
            list.Add(baseline with { FileName = SourceFileName, Text = main?.Text ?? "", ContextText = null, ContextFileName = null });
        }
        else if (active is not null)
        {
            list.Add(new CSharpSourceDocument(active.Name, activeText));
            list.Add(CreateMainDocument(main?.Text ?? "", generated?.Text));
        }
        else
        {
            list.Add(CreateMainDocument(activeText, generated?.Text));
        }
        foreach (var doc in Documents)
        {
            if (doc.IsMain || (doc.IsGenerated && doc.Name == GeneratedFileName) || ReferenceEquals(doc, active))
                continue;
            list.Add(new CSharpSourceDocument(doc.Name, doc.Text));
        }
        return list;
    }

    // ---------------------------------------------------------------------
    // IntelliSense completion
    // ---------------------------------------------------------------------

    /// <summary>
    /// Returns Roslyn completion items for the current visible text at the 1-based caret line/column.
    /// Preserves the hidden <see cref="CSharpSourceDocument.ContextText"/> of the loaded source
    /// document so Edit Method / Add Class Members completion sees the rest of the type.
    /// Errors are logged best-effort and yield an empty list instead of disrupting typing.
    /// </summary>
    public async Task<IReadOnlyList<CSharpCompletionItem>> GetCompletionsAsync(
        string text, int line, int column, CancellationToken cancellationToken = default)
    {
        var service = _service;
        if (_disposed || service is null || !_hasSource || _isLoading)
            return Array.Empty<CSharpCompletionItem>();

        CancellationTokenSource? linked = null;
        try
        {
            linked = CancellationTokenSource.CreateLinkedTokenSource(_lifetimeCts.Token, cancellationToken);
            var docs = BuildCompletionDocuments(text ?? "");
            var request = CreateServiceRequest();
            var items = await request.Service.GetCompletionsAsync(
                _assembly,
                _typeToken ?? 0,
                docs,
                line,
                column,
                linked.Token,
                request.Options);
            return items ?? Array.Empty<CSharpCompletionItem>();
        }
        catch (OperationCanceledException)
        {
            return Array.Empty<CSharpCompletionItem>();
        }
        catch (ObjectDisposedException)
        {
            return Array.Empty<CSharpCompletionItem>();
        }
        catch (Exception ex)
        {
            LogCompletionError(ex);
            return Array.Empty<CSharpCompletionItem>();
        }
        finally
        {
            linked?.Dispose();
        }
    }

    /// <summary>Returns Roslyn signature help (parameter info) at the 1-based caret line/column.</summary>
    public async Task<CSharpSignatureHelp?> GetSignatureHelpAsync(
        string text, int line, int column, CancellationToken cancellationToken = default)
    {
        var service = _service;
        if (_disposed || service is null || !_hasSource || _isLoading)
            return null;
        CancellationTokenSource? linked = null;
        try
        {
            linked = CancellationTokenSource.CreateLinkedTokenSource(_lifetimeCts.Token, cancellationToken);
            var docs = BuildCompletionDocuments(text ?? "");
            var request = CreateServiceRequest();
            return await request.Service.GetSignatureHelpAsync(
                _assembly, _typeToken ?? 0, docs, line, column, linked.Token, request.Options);
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        catch (ObjectDisposedException)
        {
            return null;
        }
        catch (Exception ex)
        {
            LogCompletionError(ex);
            return null;
        }
        finally
        {
            linked?.Dispose();
        }
    }

    /// <summary>Returns Roslyn quick info for the symbol or literal at the 1-based caret line/column.</summary>
    public async Task<CSharpQuickInfo?> GetQuickInfoAsync(
        string text, int line, int column, CancellationToken cancellationToken = default)
    {
        var service = _service;
        if (_disposed || service is null || !_hasSource || _isLoading)
            return null;
        CancellationTokenSource? linked = null;
        try
        {
            linked = CancellationTokenSource.CreateLinkedTokenSource(_lifetimeCts.Token, cancellationToken);
            var docs = BuildCompletionDocuments(text ?? "");
            var request = CreateServiceRequest();
            return await request.Service.GetQuickInfoAsync(
                _assembly, _typeToken ?? 0, docs, line, column, linked.Token, request.Options);
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        catch (ObjectDisposedException)
        {
            return null;
        }
        catch (Exception ex)
        {
            LogCompletionError(ex);
            return null;
        }
        finally
        {
            linked?.Dispose();
        }
    }

    private void LogCompletionError(Exception ex)
    {
        void Log()
        {
            try
            {
                StatusText = string.Format(CultureInfo.CurrentCulture, Localization.T("IntelliSense unavailable: {0}"), ex.Message);
                _main.Output.Add(string.Format(CultureInfo.CurrentCulture, Localization.T("{0} IntelliSense failed: {1}"), LanguageDisplayName, ex.Message), OutputLevel.Warning);
            }
            catch
            {
                // Logging must never break typing.
            }
        }

        if (Dispatcher.UIThread.CheckAccess())
            Log();
        else
            Dispatcher.UIThread.Post(Log);
    }

    // ---------------------------------------------------------------------
    // Initialization
    // ---------------------------------------------------------------------

    private async Task InitializeCoreAsync()
    {
        try
        {
            if (_service is null)
            {
                await RunOnUIAsync(ApplyMissingService);
                return;
            }

            CSharpSourceDocument doc;
            if (Mode == EditCodeMode.EditAssembly)
            {
                var service = _service;
                doc = await Task.Run(() => service.CreateAssemblySource(_assembly)).ConfigureAwait(false);
            }
            else if (Mode == EditCodeMode.EditType)
            {
                var token = _typeToken ?? 0;
                var service = _service;
                doc = await Task.Run(() => service.CreateTypeSource(_assembly, token, _memberToken, _memberLineOffset)).ConfigureAwait(false);
            }
            else if (Mode == EditCodeMode.AddMembers)
            {
                var token = _typeToken ?? 0;
                var service = _service;
                doc = await Task.Run(() => service.CreateAddMembersSource(_assembly, token)).ConfigureAwait(false);
            }
            else
            {
                var service = _service;
                var options = _newTypeOptions ?? new NewTypeOptions { Namespace = _namespace, Name = _suggestedName ?? "" };
                doc = await Task.Run(() => service.CreateNewTypeSource(options)).ConfigureAwait(false);
            }

            await RunOnUIAsync(() => ApplySourceDocument(doc));
            if (!AutoCompileEnabled)
                StartBackgroundPrewarm(doc);
        }
        catch (Exception ex)
        {
            await RunOnUIAsync(() => ApplyInitializationError(ex));
        }
    }

    /// <summary>
    /// Warms Roslyn, metadata references and the target snapshot while the user reads the code, so
    /// the first Compile click is fast. The result is cached; failures are ignored (Compile shows them).
    /// </summary>
    private void StartBackgroundPrewarm(CSharpSourceDocument originalDocument)
    {
        if (_service is null || Mode == EditCodeMode.EditAssembly)
            return;
        var request = CreateServiceRequest();
        var service = request.Service;
        var options = request.Options;
        var assembly = _assembly;
        var token = _typeToken ?? 0;
        var docs = BuildCompileDocuments();
        _ = Task.Run(async () =>
        {
            try
            {
                if (Mode == EditCodeMode.AddType)
                    await service.CompileAsync(assembly, 0, docs, default, options).ConfigureAwait(false);
                else
                    await service.CompileAsync(assembly, token, docs, default, options).ConfigureAwait(false);
            }
            catch
            {
                // Prewarm is strictly best effort.
            }
        });
    }

    private void ApplyMissingService()
    {
        var message = string.Format(CultureInfo.CurrentCulture, Localization.T("{0} editing is unavailable: the Assembly Editor extension ({1} compiler) is not loaded."), LanguageLongName, LanguageLongName);
        _isLoading = false;
        _hasCompiled = true;
        _lastCompileSucceeded = false;
        AllDiagnostics.Clear();
        AllDiagnostics.Add(CreateSyntheticError(message));
        RefreshAfterDiagnosticsChanged();
        StatusText = string.Format(CultureInfo.CurrentCulture, Localization.T("{0} compiler unavailable — Compile is disabled."), LanguageLongName);
        _main.StatusMessage = message;
        _main.Output.Add(message, OutputLevel.Error);
        OnPropertyChanged(nameof(IsLoading));
        OnPropertyChanged(nameof(CanCompile));
        OnPropertyChanged(nameof(CanSwitchDocument));
    }

    private void ApplyInitializationError(Exception ex)
    {
        var message = string.Format(CultureInfo.CurrentCulture, Localization.T("Failed to prepare {0} source: {1}"), LanguageLongName, ex.Message);
        _isLoading = false;
        _hasCompiled = true;
        _lastCompileSucceeded = false;
        AllDiagnostics.Clear();
        AllDiagnostics.Add(CreateSyntheticError(message));
        RefreshAfterDiagnosticsChanged();
        StatusText = message;
        _main.StatusMessage = message;
        _main.Output.Add(message, OutputLevel.Error);
        OnPropertyChanged(nameof(IsLoading));
        OnPropertyChanged(nameof(CanCompile));
        OnPropertyChanged(nameof(CanSwitchDocument));
    }

    private void ApplySourceDocument(CSharpSourceDocument doc)
    {
        _sourceDocument = doc;
        _originalCode = doc.Text ?? "";
        _codeText = _originalCode;
        Documents.Clear();
        var mainDocument = new EditCodeDocumentViewModel(SourceFileName, _originalCode, isMain: true);
        Documents.Add(mainDocument);
        if (!string.IsNullOrWhiteSpace(doc.ContextText))
        {
            var contextName = string.IsNullOrWhiteSpace(doc.ContextFileName) ? GeneratedFileName : doc.ContextFileName;
            Documents.Add(new EditCodeDocumentViewModel(contextName, doc.ContextText!, isGenerated: true));
        }
        _selectedDocument = mainDocument;
        _hasSource = true;
        _isLoading = false;
        _hasCompiled = false;
        _lastCompileSucceeded = false;
        _filter = DiagnosticFilter.All;
        AllDiagnostics.Clear();
        ElapsedText = "";

        OnPropertyChanged(nameof(Documents));
        OnPropertyChanged(nameof(DocumentList));
        OnPropertyChanged(nameof(SelectedDocument));
        OnPropertyChanged(nameof(HasContextDocument));
        OnPropertyChanged(nameof(CodeText));
        OnPropertyChanged(nameof(OriginalCode));
        OnPropertyChanged(nameof(IsModified));
        OnPropertyChanged(nameof(HasSource));
        OnPropertyChanged(nameof(IsLoading));
        OnPropertyChanged(nameof(CanCompile));
        OnPropertyChanged(nameof(CanSwitchDocument));
        OnPropertyChanged(nameof(FileName));
        OnPropertyChanged(nameof(EditorCodeLanguage));
        OnPropertyChanged(nameof(TargetLine));
        OnPropertyChanged(nameof(TargetColumn));
        RefreshAfterDiagnosticsChanged();

        StatusText = Localization.T("Ready");
        _main.StatusMessage = string.Format(CultureInfo.CurrentCulture, Localization.T("{0} — press Compile (Ctrl+Enter) to apply changes."), ModeDescription);

        // Baseline auto-compiles the decompiled code immediately so diagnostics are visible on open.
        if (AutoCompileEnabled)
            ScheduleAutoCompile(immediately: true);
    }

    // ---------------------------------------------------------------------
    // Compile
    // ---------------------------------------------------------------------

    public Task<bool> CompileAsync()
    {
        if (Dispatcher.UIThread.CheckAccess())
            return CompileAsyncCoreAsync();

        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        Dispatcher.UIThread.Post(async () =>
        {
            try
            {
                var result = await CompileAsyncCoreAsync();
                tcs.TrySetResult(result);
            }
            catch (Exception ex)
            {
                tcs.TrySetException(ex);
            }
        });
        return tcs.Task;
    }

    private async Task<bool> CompileAsyncCoreAsync()
    {
        if (!InitializationTask.IsCompleted)
        {
            try
            {
                await InitializationTask.ConfigureAwait(false);
            }
            catch
            {
                // Initialization already records its error into diagnostics.
            }
        }
        if (_disposed)
            return false;

        CancelAutoCompile();
        if (!_autoCompileTask.IsCompleted)
        {
            try
            {
                await _autoCompileTask.ConfigureAwait(false);
            }
            catch
            {
                // Auto compile failures are recorded in diagnostics; explicit compile continues.
            }
        }

        var start = await OnUIValueAsync(() =>
        {
            if (_disposed || _service is null || _isCompiling || !_hasSource)
                return (ok: false, docs: Array.Empty<CSharpSourceDocument>(), token: 0, service: (ICSharpEditorService?)null, options: (CSharpCompileOptions?)null);

            IsCompiling = true;
            ElapsedText = "";
            StatusText = Localization.T("Compiling…");

            var docs = BuildCompileDocuments();
            var request = CreateServiceRequest();
            return (ok: true, docs, token: _typeToken ?? 0, service: (ICSharpEditorService?)request.Service, options: (CSharpCompileOptions?)request.Options);
        });

        if (!start.ok || start.service is null)
            return false;

        var sw = Stopwatch.StartNew();
        CSharpCompileResult result;
        try
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(_lifetimeCts.Token);
            var ct = linked.Token;
            var service = start.service;
            var docs = start.docs;
            var options = start.options;
            if (Mode == EditCodeMode.EditAssembly)
            {
                result = await Task.Run(() => service.CompileAndApplyAssemblyAsync(_assembly, docs, ct, options), ct)
                    .ConfigureAwait(false);
            }
            else if (Mode != EditCodeMode.AddType)
            {
                var token = start.token;
                result = await Task.Run(() => service.CompileAndApplyAsync(_assembly, token, docs, ct, options), ct)
                    .ConfigureAwait(false);
            }
            else
            {
                result = await Task.Run(() => service.CompileAndAddTypesAsync(_assembly, docs, ct, options), ct)
                    .ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            await RunOnUIAsync(() =>
            {
                if (_disposed)
                    return;
                IsCompiling = false;
                StatusText = Localization.T("Compile cancelled.");
            });
            return false;
        }
        catch (Exception ex)
        {
            sw.Stop();
            await RunOnUIAsync(() => ApplyCompileException(ex, sw.Elapsed));
            return false;
        }

        sw.Stop();
        var elapsed = result.Elapsed > TimeSpan.Zero ? result.Elapsed : sw.Elapsed;
        return await RunOnUIWithResultAsync(() => CompleteCompileOnUIAsync(result, elapsed));
    }

    private async Task<bool> CompleteCompileOnUIAsync(CSharpCompileResult result, TimeSpan elapsed)
    {
        if (_disposed)
            return false;

        IsCompiling = false;

        SelectedDiagnostic = null;
        var diagnostics = result.Diagnostics ?? Array.Empty<CSharpDiagnosticInfo>();
        AllDiagnostics.Clear();
        foreach (var diagnostic in diagnostics)
            AllDiagnostics.Add(new DiagnosticItemViewModel(diagnostic, SourceFileName));

        var success = result.Success;
        if (!success && !AllDiagnostics.Any(d => d.IsError))
            AllDiagnostics.Add(CreateSyntheticError(Localization.T("Compile failed")));

        _hasCompiled = true;
        _lastCompileSucceeded = success;
        if (!success && ErrorCount > 0)
            _filter = DiagnosticFilter.Errors;

        RefreshAfterDiagnosticsChanged();
        ElapsedText = string.Format(CultureInfo.CurrentCulture, Localization.T("Compiled in {0:0} ms"), elapsed.TotalMilliseconds);

        if (!success)
        {
            StatusText = string.Format(CultureInfo.CurrentCulture, Localization.T("Compile failed: {0} error(s), {1} warning(s)"), ErrorCount, WarningCount);
            _main.StatusMessage = StatusText;
            _main.Output.Add(
                string.Format(CultureInfo.CurrentCulture, Localization.T("{0} compile failed: {1} error(s), {2} warning(s) ({3:0} ms)"), LanguageLongName, ErrorCount, WarningCount, elapsed.TotalMilliseconds),
                OutputLevel.Warning);
            OnPropertyChanged(nameof(CanCompile));
            return false;
        }

        StatusText = string.Format(CultureInfo.CurrentCulture, Localization.T("Compiled successfully in {0:0} ms"), elapsed.TotalMilliseconds);
        _main.Output.Add(string.Format(CultureInfo.CurrentCulture, Localization.T("Compiled and applied {0} ({1}) in {2:0} ms"), LanguageLongName, ModeLogText, elapsed.TotalMilliseconds), OutputLevel.Success);
        try
        {
            await _main.HandleCodeEditAppliedAsync(_assembly, Mode is not (EditCodeMode.AddType or EditCodeMode.EditAssembly) ? (int?)_typeToken : null);
        }
        catch (Exception ex)
        {
            _main.Output.Add(string.Format(CultureInfo.CurrentCulture, Localization.T("{0} changes were applied, but refreshing the main window failed: {1}"), LanguageLongName, ex.Message), OutputLevel.Error);
        }
        OnPropertyChanged(nameof(CanCompile));
        return true;
    }

    private void ApplyCompileException(Exception ex, TimeSpan elapsed)
    {
        if (_disposed)
            return;
        IsCompiling = false;
        AllDiagnostics.Clear();
        AllDiagnostics.Add(CreateSyntheticError(string.Format(CultureInfo.CurrentCulture, Localization.T("Compile failed: {0}"), ex.Message)));
        _hasCompiled = true;
        _lastCompileSucceeded = false;
        _filter = DiagnosticFilter.Errors;
        RefreshAfterDiagnosticsChanged();
        ElapsedText = string.Format(CultureInfo.CurrentCulture, Localization.T("Compiled in {0:0} ms"), elapsed.TotalMilliseconds);
        StatusText = string.Format(CultureInfo.CurrentCulture, Localization.T("Compile failed: {0} error(s), {1} warning(s)"), ErrorCount, WarningCount);
        _main.StatusMessage = StatusText;
        _main.Output.Add(string.Format(CultureInfo.CurrentCulture, Localization.T("{0} compile failed: {1}"), LanguageLongName, ex.Message), OutputLevel.Error);
        OnPropertyChanged(nameof(CanCompile));
    }

    private DiagnosticItemViewModel CreateSyntheticError(string message) =>
        new(new CSharpDiagnosticInfo(
            "Error",
            IsVisualBasic ? "BC0000" : "CS0000",
            message,
            _sourceDocument?.FileName ?? SourceFileName,
            1,
            1), SourceFileName);

    // ---------------------------------------------------------------------
    // Edits / diagnostics
    // ---------------------------------------------------------------------

    private void ResetForEdit()
    {
        if (_isCompiling)
            return;
        CancelAutoCompile();
        var hadResult = _hasCompiled || _hasDiagnosticsResult || AllDiagnostics.Count > 0 || !string.IsNullOrEmpty(_elapsedText);
        if (hadResult)
        {
            AllDiagnostics.Clear();
            _hasCompiled = false;
            _lastCompileSucceeded = false;
            _filter = DiagnosticFilter.All;
            ElapsedText = "";
            RefreshAfterDiagnosticsChanged();
        }
        StatusText = IsModified ? Localization.T("Modified — compile to apply changes.") : Localization.T("Ready");
    }

    private void RefreshAfterDiagnosticsChanged()
    {
        _hasDiagnosticsResult = AllDiagnostics.Count > 0;
        RefreshFilteredDiagnostics();
        RaiseCountsAndLabels();
        OnPropertyChanged(nameof(CanCompile));
    }

    private void RefreshFilteredDiagnostics()
    {
        Diagnostics.Clear();
        var filterText = _filterText.Trim();
        foreach (var diagnostic in AllDiagnostics)
        {
            var include = _filter switch
            {
                DiagnosticFilter.Errors => diagnostic.IsError,
                DiagnosticFilter.Warnings => diagnostic.IsWarning,
                _ => true,
            };
            if (include && filterText.Length > 0)
            {
                include = diagnostic.Id.Contains(filterText, StringComparison.OrdinalIgnoreCase) ||
                    diagnostic.Message.Contains(filterText, StringComparison.OrdinalIgnoreCase) ||
                    diagnostic.FileDisplay.Contains(filterText, StringComparison.OrdinalIgnoreCase) ||
                    diagnostic.File.Contains(filterText, StringComparison.OrdinalIgnoreCase) ||
                    diagnostic.SeverityLabel.Contains(filterText, StringComparison.OrdinalIgnoreCase);
            }
            if (include)
                Diagnostics.Add(diagnostic);
        }
        if (SelectedDiagnostic is not null && !Diagnostics.Contains(SelectedDiagnostic))
            SelectedDiagnostic = null;

        if (AllDiagnostics.Count == 0)
        {
            EmptyStateText = _hasCompiled && _lastCompileSucceeded
                ? Localization.T("No diagnostics — code compiles cleanly.")
                : Localization.T("Compile to check for errors.");
        }
        else
        {
            EmptyStateText = Localization.T("No diagnostics match the selected filter.");
        }

        OnPropertyChanged(nameof(HasDiagnostics));
        OnPropertyChanged(nameof(HasAnyDiagnostics));
        OnPropertyChanged(nameof(IsEmptyVisible));
        OnPropertyChanged(nameof(SummaryText));
    }

    private void RaiseCountsAndLabels()
    {
        SummaryText = string.Format(CultureInfo.CurrentCulture, Localization.T("{0} error(s), {1} warning(s)"), ErrorCount, WarningCount);
        OnPropertyChanged(nameof(ErrorCount));
        OnPropertyChanged(nameof(WarningCount));
        OnPropertyChanged(nameof(InfoCount));
        OnPropertyChanged(nameof(AllFilterLabel));
        OnPropertyChanged(nameof(ErrorsFilterLabel));
        OnPropertyChanged(nameof(WarningsFilterLabel));
        RaiseFilterProperties();
    }

    private void RaiseFilterProperties()
    {
        OnPropertyChanged(nameof(Filter));
        OnPropertyChanged(nameof(FilterAll));
        OnPropertyChanged(nameof(FilterErrors));
        OnPropertyChanged(nameof(FilterWarnings));
    }

    private static readonly string[] VbEditorOptionPropertyNames =
    [
        nameof(EditorFontFamily), nameof(EditorFontSize), nameof(ShowLineNumbers), nameof(WordWrap),
        nameof(HighlightCurrentLine), nameof(TabSize), nameof(IndentationSize), nameof(ConvertTabsToSpaces),
        nameof(AllowScrollBelowDocument), nameof(ShowSpaces), nameof(ShowTabs), nameof(ShowEndOfLine),
        nameof(EnableHyperlinks), nameof(MouseWheelZoomEnabled), nameof(ShowZoomControl), nameof(LineSeparators),
        nameof(UseVirtualSpace), nameof(HorizontalScrollBarVisibility), nameof(VerticalScrollBarVisibility),
        nameof(BlockStructureLineKind), nameof(SelectionMargin), nameof(HighlightReferences),
        nameof(DisplayUrlsAsHyperlinks), nameof(WordWrapVisualGlyphs), nameof(HighlightRelatedKeywords),
        nameof(BraceMatching), nameof(ShowBlockStructure), nameof(CompressEmptyOrWhitespaceLines),
        nameof(CompressNonLetterLines), nameof(MinimumLineSpacing), nameof(GlyphMargin),
        nameof(CutOrCopyBlankLineIfNoSelection), nameof(ForceClearTypeIfNeeded),
    ];

    private void OnAppSettingsChanged(object? sender, EventArgs e)
    {
        if (!IsVisualBasic)
            return;
        foreach (var propertyName in VbEditorOptionPropertyNames)
            OnPropertyChanged(propertyName);
        OnPropertyChanged(nameof(VisualBasicCompileOptions));
    }

    private void OnMainPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(MainWindowViewModel.CodeEditorEffectiveFontFamily) or
            nameof(MainWindowViewModel.EditorFontFamily) or nameof(MainWindowViewModel.CodeEditorFontFamily))
        {
            OnPropertyChanged(nameof(EditorFontFamily));
        }
        else if (e.PropertyName is nameof(MainWindowViewModel.CodeEditorEffectiveFontSize) or
                 nameof(MainWindowViewModel.EditorFontSize) or nameof(MainWindowViewModel.CodeEditorFontSize))
        {
            OnPropertyChanged(nameof(EditorFontSize));
        }
        else if (e.PropertyName is nameof(MainWindowViewModel.ShowLineNumbers) or nameof(MainWindowViewModel.CodeEditorShowLineNumbers))
            OnPropertyChanged(nameof(ShowLineNumbers));
        else if (e.PropertyName == nameof(MainWindowViewModel.CodeEditorWordWrap))
            OnPropertyChanged(nameof(WordWrap));
        else if (e.PropertyName == nameof(MainWindowViewModel.CodeEditorHighlightCurrentLine))
            OnPropertyChanged(nameof(HighlightCurrentLine));
        else if (e.PropertyName == nameof(MainWindowViewModel.CodeEditorTabSize))
            OnPropertyChanged(nameof(TabSize));
        else if (e.PropertyName == nameof(MainWindowViewModel.CodeEditorIndentationSize))
            OnPropertyChanged(nameof(IndentationSize));
        else if (e.PropertyName == nameof(MainWindowViewModel.CodeEditorConvertTabsToSpaces))
            OnPropertyChanged(nameof(ConvertTabsToSpaces));
        else if (e.PropertyName == nameof(MainWindowViewModel.CodeEditorAllowScrollBelowDocument))
            OnPropertyChanged(nameof(AllowScrollBelowDocument));
        else if (e.PropertyName == nameof(MainWindowViewModel.CodeEditorShowSpaces))
            OnPropertyChanged(nameof(ShowSpaces));
        else if (e.PropertyName == nameof(MainWindowViewModel.CodeEditorShowTabs))
            OnPropertyChanged(nameof(ShowTabs));
        else if (e.PropertyName == nameof(MainWindowViewModel.CodeEditorShowEndOfLine))
            OnPropertyChanged(nameof(ShowEndOfLine));
        else if (e.PropertyName == nameof(MainWindowViewModel.CodeEditorEnableHyperlinks))
            OnPropertyChanged(nameof(EnableHyperlinks));
        else if (e.PropertyName == nameof(MainWindowViewModel.CodeEditorMouseWheelZoom))
            OnPropertyChanged(nameof(MouseWheelZoomEnabled));
        else if (e.PropertyName == nameof(MainWindowViewModel.CodeEditorShowZoomControl))
            OnPropertyChanged(nameof(ShowZoomControl));
        else if (e.PropertyName == nameof(MainWindowViewModel.CodeEditorLineSeparators))
            OnPropertyChanged(nameof(LineSeparators));
        else if (e.PropertyName == nameof(MainWindowViewModel.CodeEditorUseVirtualSpace))
            OnPropertyChanged(nameof(UseVirtualSpace));
        else if (e.PropertyName == nameof(MainWindowViewModel.CodeEditorHorizontalScrollBarVisibility))
            OnPropertyChanged(nameof(HorizontalScrollBarVisibility));
        else if (e.PropertyName == nameof(MainWindowViewModel.CodeEditorVerticalScrollBarVisibility))
            OnPropertyChanged(nameof(VerticalScrollBarVisibility));
        else if (e.PropertyName == nameof(MainWindowViewModel.CodeEditorBlockStructureLineKind))
            OnPropertyChanged(nameof(BlockStructureLineKind));
        else if (e.PropertyName == nameof(MainWindowViewModel.CodeEditorSelectionMargin))
            OnPropertyChanged(nameof(SelectionMargin));
        else if (e.PropertyName == nameof(MainWindowViewModel.CodeEditorHighlightReferences))
            OnPropertyChanged(nameof(HighlightReferences));
        else if (e.PropertyName == nameof(MainWindowViewModel.CodeEditorDisplayUrlsAsHyperlinks))
            OnPropertyChanged(nameof(DisplayUrlsAsHyperlinks));
        else if (e.PropertyName == nameof(MainWindowViewModel.CodeEditorWordWrapVisualGlyphs))
            OnPropertyChanged(nameof(WordWrapVisualGlyphs));
        else if (e.PropertyName == nameof(MainWindowViewModel.CodeEditorHighlightRelatedKeywords))
            OnPropertyChanged(nameof(HighlightRelatedKeywords));
        else if (e.PropertyName == nameof(MainWindowViewModel.CodeEditorBraceMatching))
            OnPropertyChanged(nameof(BraceMatching));
        else if (e.PropertyName == nameof(MainWindowViewModel.CodeEditorShowBlockStructure))
            OnPropertyChanged(nameof(ShowBlockStructure));
        else if (e.PropertyName == nameof(MainWindowViewModel.CodeEditorCompressEmptyOrWhitespaceLines))
            OnPropertyChanged(nameof(CompressEmptyOrWhitespaceLines));
        else if (e.PropertyName == nameof(MainWindowViewModel.CodeEditorCompressNonLetterLines))
            OnPropertyChanged(nameof(CompressNonLetterLines));
        else if (e.PropertyName == nameof(MainWindowViewModel.CodeEditorMinimumLineSpacing))
            OnPropertyChanged(nameof(MinimumLineSpacing));
        else if (e.PropertyName == nameof(MainWindowViewModel.CodeEditorGlyphMargin))
            OnPropertyChanged(nameof(GlyphMargin));
        else if (e.PropertyName == nameof(MainWindowViewModel.CodeEditorCutOrCopyBlankLineIfNoSelection))
            OnPropertyChanged(nameof(CutOrCopyBlankLineIfNoSelection));
        else if (e.PropertyName == nameof(MainWindowViewModel.CodeEditorForceClearTypeIfNeeded))
            OnPropertyChanged(nameof(ForceClearTypeIfNeeded));
        else if (e.PropertyName is nameof(MainWindowViewModel.AutoCompileEnabled) or nameof(MainWindowViewModel.AutoCompileDelayMilliseconds))
        {
            OnPropertyChanged(nameof(AutoCompileEnabled));
            OnPropertyChanged(nameof(AutoCompileDelayMilliseconds));
        }
    }

    // ---------------------------------------------------------------------
    // Threading helpers
    // ---------------------------------------------------------------------

    private static Task RunOnUIAsync(Action action)
    {
        if (Dispatcher.UIThread.CheckAccess())
        {
            try
            {
                action();
                return Task.CompletedTask;
            }
            catch (Exception ex)
            {
                return Task.FromException(ex);
            }
        }
        return Dispatcher.UIThread.InvokeAsync(action).GetTask();
    }

    private static async Task<T> OnUIValueAsync<T>(Func<T> func)
    {
        if (Dispatcher.UIThread.CheckAccess())
            return func();
        return await Dispatcher.UIThread.InvokeAsync(func);
    }

    private static async Task<T> RunOnUIWithResultAsync<T>(Func<Task<T>> func)
    {
        if (Dispatcher.UIThread.CheckAccess())
            return await func();
        return await Dispatcher.UIThread.InvokeAsync(func);
    }

    // ---------------------------------------------------------------------
    // Automatic compilation (Compiler > Auto Compile)
    // ---------------------------------------------------------------------

    /// <summary>
    /// Called for user text edits. Schedules a debounced compile-only request that updates the
    /// diagnostics panel without applying the changes or closing the window.
    /// </summary>
    public void ScheduleAutoCompile(bool immediately = false)
    {
        if (_disposed || _service is null || !_hasSource || _isLoading)
            return;
        if (!_main.AutoCompileEnabled)
            return;
        CancelAutoCompile();
        var cts = new CancellationTokenSource();
        _autoCompileCts = cts;
        var generation = ++_autoCompileGeneration;
        var delay = immediately ? TimeSpan.Zero : TimeSpan.FromMilliseconds(Math.Clamp(_main.AutoCompileDelayMilliseconds, 50, 10000));
        _autoCompileTask = AutoCompileCoreAsync(generation, delay, cts);
    }

    public async Task WaitForAutoCompileAsync(int timeoutMs = 5000)
    {
        // Follow replacement tasks: loading the source can schedule a new auto-compile
        // after the task captured here has already completed.
        var deadline = Environment.TickCount64 + timeoutMs;
        while (true)
        {
            var task = _autoCompileTask;
            if (task.IsCompleted)
            {
                await Task.Yield();
                if (ReferenceEquals(_autoCompileTask, task) || Environment.TickCount64 >= deadline)
                    return;
                continue;
            }
            await task.ConfigureAwait(true);
            if (Environment.TickCount64 >= deadline && ReferenceEquals(_autoCompileTask, task))
                return;
        }
    }

    private void CancelAutoCompile()
    {
        _autoCompileGeneration++;
        var cts = _autoCompileCts;
        _autoCompileCts = null;
        if (cts is null)
            return;
        try
        {
            cts.Cancel();
        }
        catch
        {
            // ignore races
        }
    }

    private async Task AutoCompileCoreAsync(int generation, TimeSpan delay, CancellationTokenSource cts)
    {
        try
        {
            await Task.Delay(delay, cts.Token).ConfigureAwait(false);
            if (cts.IsCancellationRequested || generation != _autoCompileGeneration)
                return;

            var start = await OnUIValueAsync(() =>
            {
                if (_disposed || generation != _autoCompileGeneration || _isCompiling || _service is null || !_hasSource || !_main.AutoCompileEnabled)
                    return (ok: false, docs: Array.Empty<CSharpSourceDocument>(), token: 0, service: (ICSharpEditorService?)null, options: (CSharpCompileOptions?)null);

                IsAutoCompiling = true;
                _autoCompileRunning = true;
                _autoCompileRunningGeneration = generation;
                ElapsedText = "";
                StatusText = Localization.T("Auto compiling…");

                var docs = BuildCompileDocuments();
                var request = CreateServiceRequest();
                return (ok: true, docs, token: _typeToken ?? 0, service: (ICSharpEditorService?)request.Service, options: (CSharpCompileOptions?)request.Options);
            });
            if (!start.ok || start.service is null)
                return;

            var sw = Stopwatch.StartNew();
            CSharpCompileResult result;
            try
            {
                result = await Task.Run(() => start.service.CompileAsync(_assembly, start.token, start.docs, cts.Token, start.options), cts.Token)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                await RunOnUIAsync(() => EndAutoCompileBusy(generation));
                return;
            }
            catch (Exception ex)
            {
                sw.Stop();
                await RunOnUIAsync(() => EndAutoCompileWithException(generation, ex, sw.Elapsed));
                return;
            }
            sw.Stop();
            var elapsed = result.Elapsed > TimeSpan.Zero ? result.Elapsed : sw.Elapsed;
            await RunOnUIAsync(() => EndAutoCompileWithResult(generation, result, elapsed));
        }
        catch (OperationCanceledException)
        {
            // Cancelled by a newer edit or an explicit compile.
        }
        finally
        {
            if (ReferenceEquals(_autoCompileCts, cts))
                _autoCompileCts = null;
            cts.Dispose();
        }
    }

    private bool EndAutoCompileBusy(int generation)
    {
        if (!_autoCompileRunning || _autoCompileRunningGeneration != generation)
            return false;
        _autoCompileRunning = false;
        if (!_disposed)
        {
            IsAutoCompiling = false;
            OnPropertyChanged(nameof(CanCompile));
        }
        return true;
    }

    private void EndAutoCompileWithException(int generation, Exception ex, TimeSpan elapsed)
    {
        if (!EndAutoCompileBusy(generation) || _disposed || generation != _autoCompileGeneration)
            return;
        SelectedDiagnostic = null;
        AllDiagnostics.Clear();
        AllDiagnostics.Add(CreateSyntheticError(string.Format(CultureInfo.CurrentCulture, Localization.T("Compile failed: {0}"), ex.Message)));
        _hasCompiled = true;
        _lastCompileSucceeded = false;
        RefreshAfterDiagnosticsChanged();
        ElapsedText = string.Format(CultureInfo.CurrentCulture, Localization.T("Auto compiled in {0:0} ms"), elapsed.TotalMilliseconds);
        StatusText = string.Format(CultureInfo.CurrentCulture, Localization.T("Auto compile failed: {0} error(s), {1} warning(s)"), ErrorCount, WarningCount);
    }

    private void EndAutoCompileWithResult(int generation, CSharpCompileResult result, TimeSpan elapsed)
    {
        if (!EndAutoCompileBusy(generation) || _disposed || generation != _autoCompileGeneration)
            return;

        SelectedDiagnostic = null;
        var diagnostics = result.Diagnostics ?? Array.Empty<CSharpDiagnosticInfo>();
        AllDiagnostics.Clear();
        foreach (var diagnostic in diagnostics)
            AllDiagnostics.Add(new DiagnosticItemViewModel(diagnostic, SourceFileName));
        var success = result.Success;
        if (!success && !AllDiagnostics.Any(d => d.IsError))
            AllDiagnostics.Add(CreateSyntheticError(Localization.T("Compile failed")));
        _hasCompiled = true;
        _lastCompileSucceeded = success;
        RefreshAfterDiagnosticsChanged();
        ElapsedText = string.Format(CultureInfo.CurrentCulture, Localization.T("Auto compiled in {0:0} ms"), elapsed.TotalMilliseconds);
        StatusText = success
            ? string.Format(CultureInfo.CurrentCulture, Localization.T("Auto compile: no diagnostics ({0:0} ms)"), elapsed.TotalMilliseconds)
            : string.Format(CultureInfo.CurrentCulture, Localization.T("Auto compile: {0} error(s), {1} warning(s)"), ErrorCount, WarningCount);
        _main.StatusMessage = StatusText;
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _main.PropertyChanged -= OnMainPropertyChanged;
        _main.Settings.Changed -= OnAppSettingsChanged;
        CancelAutoCompile();
        try
        {
            _lifetimeCts.Cancel();
        }
        catch
        {
            // ignore cancellation races during shutdown
        }
        _lifetimeCts.Dispose();
        OnPropertyChanged(nameof(CanCompile));
    }
}
