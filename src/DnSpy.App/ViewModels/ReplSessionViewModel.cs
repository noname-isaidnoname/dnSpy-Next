using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using Avalonia.Media;
using DnSpy.App.Services;
using DnSpy.Core;
using DnSpy.Extensions;

namespace DnSpy.App.ViewModels;

/// <summary>
/// State for one Interactive tool window (C# Interactive or Visual Basic Interactive).
/// Each language has its own editor text, transcript, history, Roslyn session and per-language
/// display settings; commands and panels bind directly to this object.
/// </summary>
public sealed class ReplSessionViewModel : ObservableObject
{
    private readonly MainWindowViewModel _owner;
    private readonly ReplHistory _history = new();
    private readonly List<string> _extraReferences = new();
    private IScriptingSession? _session;
    private CancellationTokenSource? _runCts;
    private string? _historySearchText;
    private bool _firstRunAnnounced;
    private string _language;
    private string _scriptCode = "";
    private string _scriptOutput = "";
    private bool _isScriptRunning;
    private string _scriptStatus = "";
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

    public ReplSessionViewModel(MainWindowViewModel owner, string language)
    {
        _owner = owner;
        _language = NormalizeLanguage(language);
        _scriptCode = IsVisualBasic ? "" : "1 + 2";
        _scriptStatus = IsVisualBasic
            ? Localization.T("Visual Basic Interactive — type code and press Run (Ctrl+Enter).")
            : Localization.T("C# Interactive — type code and press Run (Ctrl+Enter).");
        RunScriptCommand = new AsyncRelayCommand(RunScriptAsync, () => !IsScriptRunning && !string.IsNullOrWhiteSpace(ScriptCode));
        ResetScriptCommand = new RelayCommand(() => _ = ResetScriptAsync(loadConfig: true), () => !IsScriptRunning);
        ClearScriptOutputCommand = new RelayCommand(ClearScriptScreen, () => ScriptOutput.Length > 0);
        ReplHistoryPreviousCommand = new RelayCommand(() => { ReplHistoryPrevious(); }, () => _history.CanSelectPrevious);
        ReplHistoryNextCommand = new RelayCommand(() => { ReplHistoryNext(); }, () => _history.CanSelectNext);
        ReplHistorySearchPreviousCommand = new RelayCommand(() => { ReplHistorySearchPrevious(); }, () => _history.CanSelectPrevious);
        ReplHistorySearchNextCommand = new RelayCommand(() => { ReplHistorySearchNext(); }, () => _history.CanSelectNext);
        CancelScriptCommand = new AsyncRelayCommand(CancelAsync, () => IsScriptRunning);
    }

    public string Language
    {
        get => _language;
        private set
        {
            var normalized = NormalizeLanguage(value);
            if (!SetProperty(ref _language, normalized))
                return;
            OnPropertyChanged(nameof(IsVisualBasic));
            OnPropertyChanged(nameof(DisplayName));
        }
    }

    public bool IsVisualBasic => string.Equals(_language, "VB", StringComparison.OrdinalIgnoreCase);
    public string DisplayName => IsVisualBasic ? Localization.T("Visual Basic Interactive") : Localization.T("C# Interactive");
    public bool IsVisualBasicRepl => IsVisualBasic;
    public bool IsScriptingAvailable => _owner.Extensions.GetAll<IScriptingExtension>().Any();
    public string ScriptingUnavailableMessage => IsScriptingAvailable ? "" : Localization.T("The Scripting extension is not loaded.");

    public ReplHistory ReplHistory => _history;
    public ObservableCollection<ReplOutputLine> ScriptOutputLines { get; } = new();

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
    public string ScriptStatus { get => _scriptStatus; internal set => SetProperty(ref _scriptStatus, value ?? ""); }

    public string ReplFontFamily
    {
        get => _replFontFamily;
        set
        {
            if (SetProperty(ref _replFontFamily, string.IsNullOrWhiteSpace(value) ? AppSettings.DefaultReplFontFamily : value))
                OnPropertyChanged(nameof(ReplFontFamilyValue));
        }
    }

    public FontFamily ReplFontFamilyValue => ParseFontFamily(ReplFontFamily, AppSettings.DefaultReplFontFamily);

    public double ReplFontSize
    {
        get => _replFontSize;
        set
        {
            var clamped = double.IsFinite(value) ? Math.Clamp(value, 1, 200) : 12.5;
            if (SetProperty(ref _replFontSize, clamped))
                OnPropertyChanged(nameof(ReplEffectiveFontSize));
        }
    }

    public bool ReplWordWrap
    {
        get => _replWordWrap;
        set
        {
            if (SetProperty(ref _replWordWrap, value))
                OnPropertyChanged(nameof(ReplTextWrapping));
        }
    }

    public TextWrapping ReplTextWrapping => ReplWordWrap ? TextWrapping.Wrap : TextWrapping.NoWrap;

    public bool ReplLineNumbers
    {
        get => _replLineNumbers;
        set => SetProperty(ref _replLineNumbers, value);
    }

    public bool ReplHighlightCurrentLine
    {
        get => _replHighlightCurrentLine;
        set => SetProperty(ref _replHighlightCurrentLine, value);
    }

    public int ReplTabSize
    {
        get => _replTabSize;
        set => SetProperty(ref _replTabSize, Math.Clamp(value, 1, 60));
    }

    public int ReplIndentationSize
    {
        get => _replIndentationSize;
        set => SetProperty(ref _replIndentationSize, Math.Clamp(value, 1, 16));
    }

    public bool ReplConvertTabsToSpaces
    {
        get => _replConvertTabsToSpaces;
        set => SetProperty(ref _replConvertTabsToSpaces, value);
    }

    public bool ReplMouseWheelZoom
    {
        get => _replMouseWheelZoom;
        set => SetProperty(ref _replMouseWheelZoom, value);
    }

    public bool ReplUseVirtualSpace
    {
        get => _replUseVirtualSpace;
        set => SetProperty(ref _replUseVirtualSpace, value);
    }

    public bool ReplWordWrapVisualGlyphs
    {
        get => _replWordWrapVisualGlyphs;
        set => SetProperty(ref _replWordWrapVisualGlyphs, value);
    }

    public bool ReplCutOrCopyBlankLineIfNoSelection
    {
        get => _replCutOrCopyBlankLineIfNoSelection;
        set => SetProperty(ref _replCutOrCopyBlankLineIfNoSelection, value);
    }

    public bool ReplDisplayUrlsAsHyperlinks
    {
        get => _replDisplayUrlsAsHyperlinks;
        set => SetProperty(ref _replDisplayUrlsAsHyperlinks, value);
    }

    public bool ReplForceClearTypeIfNeeded
    {
        get => _replForceClearTypeIfNeeded;
        set => SetProperty(ref _replForceClearTypeIfNeeded, value);
    }

    public bool ReplHorizontalScrollBar
    {
        get => _replHorizontalScrollBar;
        set => SetProperty(ref _replHorizontalScrollBar, value);
    }

    public bool ReplVerticalScrollBar
    {
        get => _replVerticalScrollBar;
        set => SetProperty(ref _replVerticalScrollBar, value);
    }

    public bool ReplHighlightReferences
    {
        get => _replHighlightReferences;
        set => SetProperty(ref _replHighlightReferences, value);
    }

    public bool ReplHighlightRelatedKeywords
    {
        get => _replHighlightRelatedKeywords;
        set => SetProperty(ref _replHighlightRelatedKeywords, value);
    }

    public bool ReplBraceMatching
    {
        get => _replBraceMatching;
        set => SetProperty(ref _replBraceMatching, value);
    }

    public bool ReplLineSeparators
    {
        get => _replLineSeparators;
        set => SetProperty(ref _replLineSeparators, value);
    }

    public bool ReplShowBlockStructure
    {
        get => _replShowBlockStructure;
        set => SetProperty(ref _replShowBlockStructure, value);
    }

    public int ReplBlockStructureLineKind
    {
        get => _replBlockStructureLineKind;
        set => SetProperty(ref _replBlockStructureLineKind, Math.Clamp(value, 0, 4));
    }

    public bool ReplCompressEmptyOrWhitespaceLines
    {
        get => _replCompressEmptyOrWhitespaceLines;
        set => SetProperty(ref _replCompressEmptyOrWhitespaceLines, value);
    }

    public bool ReplCompressNonLetterLines
    {
        get => _replCompressNonLetterLines;
        set => SetProperty(ref _replCompressNonLetterLines, value);
    }

    public bool ReplMinimumLineSpacing
    {
        get => _replMinimumLineSpacing;
        set => SetProperty(ref _replMinimumLineSpacing, value);
    }

    public bool ReplSelectionMargin
    {
        get => _replSelectionMargin;
        set => SetProperty(ref _replSelectionMargin, value);
    }

    public bool ReplGlyphMargin
    {
        get => _replGlyphMargin;
        set => SetProperty(ref _replGlyphMargin, value);
    }

    public bool ReplShowZoomControl
    {
        get => _replShowZoomControl;
        set => SetProperty(ref _replShowZoomControl, value);
    }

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
                if (IsVisualBasic)
                    _owner.Settings.ReplVbZoom = clamped;
                else
                    _owner.Settings.ReplZoom = clamped;
                _owner.SaveSettings();
            }
        }
    }

    private bool _applyingSettings;
    public double ReplEffectiveFontSize => Math.Round(ReplFontSize * ReplZoom / 100.0, 2);

    public AsyncRelayCommand RunScriptCommand { get; }
    public RelayCommand ResetScriptCommand { get; }
    public RelayCommand ClearScriptOutputCommand { get; }
    public RelayCommand ReplHistoryPreviousCommand { get; }
    public RelayCommand ReplHistoryNextCommand { get; }
    public RelayCommand ReplHistorySearchPreviousCommand { get; }
    public RelayCommand ReplHistorySearchNextCommand { get; }
    public AsyncRelayCommand CancelScriptCommand { get; }

    public void ApplyPerLanguageSettings(AppSettings s)
    {
        _applyingSettings = true;
        try
        {
            if (IsVisualBasic)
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
                ReplZoom = s.ReplVbZoom;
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
                ReplZoom = s.ReplZoom;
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
        }
        finally
        {
            _applyingSettings = false;
        }
    }

    private void PersistOption(Action<AppSettings> update)
    {
        update(_owner.Settings);
        _owner.SaveSettings();
    }

    public void SetWordWrap(bool value)
    {
        ReplWordWrap = value;
        PersistOption(s => { if (IsVisualBasic) s.ReplVbWordWrap = value; else s.ReplWordWrap = value; });
    }

    public void ToggleWordWrap() => SetWordWrap(!ReplWordWrap);

    public void SetLineNumbers(bool value)
    {
        ReplLineNumbers = value;
        PersistOption(s => { if (IsVisualBasic) s.ReplVbLineNumbers = value; else s.ReplLineNumbers = value; });
    }

    public void ToggleLineNumbers() => SetLineNumbers(!ReplLineNumbers);

    public void SetHighlightCurrentLine(bool value)
    {
        ReplHighlightCurrentLine = value;
        PersistOption(s => { if (IsVisualBasic) s.ReplVbHighlightCurrentLine = value; else s.ReplHighlightCurrentLine = value; });
    }

    public void ToggleHighlightCurrentLine() => SetHighlightCurrentLine(!ReplHighlightCurrentLine);

    private void RaiseHistoryCommands()
    {
        ReplHistoryPreviousCommand?.RaiseCanExecuteChanged();
        ReplHistoryNextCommand?.RaiseCanExecuteChanged();
        ReplHistorySearchPreviousCommand?.RaiseCanExecuteChanged();
        ReplHistorySearchNextCommand?.RaiseCanExecuteChanged();
    }

    public bool ReplHistoryPrevious()
    {
        if (!_history.CanSelectPrevious)
            return false;
        _historySearchText = null;
        if (!_history.SelectPrevious())
            return false;
        ScriptCode = _history.SelectedCommand ?? "";
        RaiseHistoryCommands();
        return true;
    }

    public bool ReplHistoryNext()
    {
        if (!_history.CanSelectNext)
            return false;
        _historySearchText = null;
        if (!_history.SelectNext())
            return false;
        ScriptCode = _history.SelectedCommand ?? "";
        RaiseHistoryCommands();
        return true;
    }

    public bool ReplHistorySearchPrevious()
    {
        if (!_history.CanSelectPrevious)
            return false;
        _historySearchText ??= ScriptCode;
        if (!_history.SelectPrevious(_historySearchText))
            return false;
        ScriptCode = _history.SelectedCommand ?? "";
        RaiseHistoryCommands();
        return true;
    }

    public bool ReplHistorySearchNext()
    {
        if (!_history.CanSelectNext)
            return false;
        var search = _historySearchText ?? ScriptCode;
        if (!_history.SelectNext(search))
            return false;
        ScriptCode = _history.SelectedCommand ?? "";
        RaiseHistoryCommands();
        return true;
    }

    public void ClearInput()
    {
        ScriptCode = "";
        _historySearchText = null;
        _history.ResetSelection();
        RaiseHistoryCommands();
    }

    private IScriptingExtension? FindScriptingExtension()
    {
        var all = _owner.Extensions.GetAll<IScriptingExtension>().ToList();
        if (all.Count == 0)
            return null;
        if (IsVisualBasic)
        {
            return all.FirstOrDefault(e =>
                       e.Language.Contains("VB", StringComparison.OrdinalIgnoreCase) ||
                       e.Language.Contains("Visual Basic", StringComparison.OrdinalIgnoreCase) ||
                       e.Name.Contains("Visual Basic", StringComparison.OrdinalIgnoreCase) ||
                       e.Id.Contains("VisualBasic", StringComparison.OrdinalIgnoreCase))
                   ?? all.FirstOrDefault(e => !e.Language.StartsWith("C#", StringComparison.OrdinalIgnoreCase));
        }
        return all.FirstOrDefault(e =>
                   e.Id.Equals("DnSpy.Scripting.Roslyn", StringComparison.OrdinalIgnoreCase) ||
                   e.Language.StartsWith("C#", StringComparison.OrdinalIgnoreCase) ||
                   e.Name.Contains("C#", StringComparison.OrdinalIgnoreCase))
               ?? all[0];
    }

    private IScriptingSession? GetSession()
    {
        if (_session is not null)
            return _session;
        var ext = FindScriptingExtension();
        if (ext is null)
            return null;
        _session = ext.CreateSession();
        return _session;
    }

    public bool IsCompleteSubmission(string code)
    {
        if (string.IsNullOrWhiteSpace(code))
            return true;
        var trimmed = code.TrimStart();
        if (trimmed.StartsWith("#", StringComparison.Ordinal))
            return true;
        var session = GetSession();
        return session?.IsCompleteSubmission(code) ?? true;
    }

    public void EnsureFirstRun()
    {
        if (_firstRunAnnounced)
            return;
        _firstRunAnnounced = true;
        var session = GetSession();
        var logo = session is not null && !string.IsNullOrEmpty(session.Logo)
            ? session.Logo
            : (IsVisualBasic
                ? "Microsoft (R) Roslyn Visual Basic Compiler version " + Environment.Version
                : "Microsoft (R) Roslyn C# Compiler version " + Environment.Version);
        AppendOutput(logo, ScriptColorKind.Muted);
        AppendOutput(HelpText);
    }

    public void AppendOutput(string text) => AppendOutput(text, ScriptColorKind.Text);

    public void AppendOutput(string text, ScriptColorKind color)
    {
        if (string.IsNullOrEmpty(text))
            return;
        AppendRuns(new[] { new ScriptTextRun(text, color) }, isError: false);
    }

    private void AppendOutput(string text, bool isError, bool isInput = false)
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
        AppendRuns(new[] { new ScriptTextRun(text, isError ? ScriptColorKind.Error : ScriptColorKind.Text) }, isError);
    }

    private void AppendErrorOutput(string text)
    {
        if (string.IsNullOrEmpty(text))
            return;
        AppendRuns(new[] { new ScriptTextRun(text, ScriptColorKind.Error) }, isError: true);
    }

    private void AppendRuns(IReadOnlyList<ScriptTextRun> runs, bool isError)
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
        _owner.StatusMessage = Localization.T("Interactive screen cleared.");
    }

    public string BuildTranscript()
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
                sb.Append(i == 0 ? "> " : "... ").Append(codeLines[i]).Append('\n');
        }
        return sb.ToString();
    }

    public async Task SaveTextAsync()
    {
        var title = IsVisualBasic ? Localization.T("Save Visual Basic Interactive") : Localization.T("Save C# Interactive");
        var defaultName = IsVisualBasic ? "VisualBasicScript.txt" : "CSharpScript.txt";
        var path = await _owner.Dialogs.PickSaveFileAsync(title, defaultName, ".txt");
        if (string.IsNullOrWhiteSpace(path))
            return;
        try
        {
            await File.WriteAllTextAsync(path, BuildTranscript());
            _owner.Output.Add(string.Format(Localization.T("Saved {0} text to {1}"), DisplayName, path), OutputLevel.Success);
            _owner.StatusMessage = string.Format(Localization.T("Saved {0} text to {1}"), DisplayName, path);
        }
        catch (Exception ex)
        {
            await _owner.Dialogs.ShowMessageAsync(title, string.Format(Localization.T("Failed to save '{0}': {1}"), path, ex.Message), isError: true);
            _owner.StatusMessage = string.Format(Localization.T("{0} failed: {1}"), title, ex.Message);
        }
    }

    public async Task SaveCodeAsync()
    {
        var defaultName = IsVisualBasic ? "VisualBasicScript.vbx" : "CSharpScript.csx";
        var extension = IsVisualBasic ? ".vbx" : ".csx";
        var title = IsVisualBasic ? Localization.T("Save Visual Basic Code") : Localization.T("Save Code");
        var path = await _owner.Dialogs.PickSaveFileAsync(title, defaultName, extension);
        if (string.IsNullOrWhiteSpace(path))
            return;
        try
        {
            await File.WriteAllTextAsync(path, ScriptCode);
            _owner.Output.Add(string.Format(Localization.T("Saved Interactive code to {0}"), path), OutputLevel.Success);
            _owner.StatusMessage = string.Format(Localization.T("Saved Interactive code to {0}"), path);
        }
        catch (Exception ex)
        {
            await _owner.Dialogs.ShowMessageAsync(title, string.Format(Localization.T("Failed to save '{0}': {1}"), path, ex.Message), isError: true);
            _owner.StatusMessage = string.Format(Localization.T("Save Interactive code failed: {0}"), ex.Message);
        }
    }

    public async Task CopyCodeAsync()
    {
        await _owner.CopyTextToClipboardAsync(ScriptCode);
        _owner.StatusMessage = Localization.T("Copied Interactive code to the clipboard.");
    }

    private List<string> BuildReferences()
    {
        var refs = new List<string>();
        foreach (var assembly in _owner.Workspace.Assemblies)
            if (!string.IsNullOrWhiteSpace(assembly.Path) && !refs.Contains(assembly.Path, StringComparer.OrdinalIgnoreCase))
                refs.Add(assembly.Path);
        foreach (var path in _extraReferences)
            if (!string.IsNullOrWhiteSpace(path) && File.Exists(path) && !refs.Contains(path, StringComparer.OrdinalIgnoreCase))
                refs.Add(path);
        return refs;
    }

    private List<string> BuildSearchDirectories()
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
        var profile = _owner.SettingsService.ProfileDirectory;
        Add(Path.Combine(profile, "scripts"));
        Add(profile);
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        Add(Path.Combine(appData, "scripts"));
        Add(appData);
        Add(Path.Combine(AppContext.BaseDirectory, "scripts"));
        Add(AppContext.BaseDirectory);
        foreach (var assembly in _owner.Workspace.Assemblies)
        {
            Add(assembly.Directory);
            foreach (var d in assembly.SearchDirectories)
                Add(d);
        }
        return dirs;
    }

    private static bool TryParseDirective(string code, out string name, out string argument)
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

    private static string ParseDirectiveArgument(string argument)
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

    private static List<string> SplitPaths(string argument)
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

    private string? ResolveFilePath(string argument, bool isLoad = false)
    {
        var raw = ParseDirectiveArgument(argument);
        if (string.IsNullOrWhiteSpace(raw))
            return null;
        try
        {
            raw = Environment.ExpandEnvironmentVariables(raw);
            if (Path.IsPathRooted(raw))
                return Path.GetFullPath(raw);
            var searchDirs = BuildSearchDirectories();
            var baseDirectory = _owner.Workspace.Assemblies.FirstOrDefault()?.Directory ?? Environment.CurrentDirectory;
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

    private string HelpText => Localization.T("Interactive commands and directives:\n  #help                 Show this help\n  #clear, #cls          Clear the screen\n  #reset [noconfig]     Reset the script execution engine (skip response file with noconfig)\n  #r \"path\"             Add one or more metadata references (semicolon separated; quoted paths)\n  #load \"path\"          Load and execute a script file\nKeyboard shortcuts:\n  Execution             Enter (complete submission) / Ctrl+Enter (force) / Shift+Enter (newline) / Esc (clear input)\n  History               Alt+Up / Alt+Down / Ctrl+Alt+Up / Ctrl+Alt+Down (search current text)\n  View                  Ctrl+E, Ctrl+W (word wrap) / Ctrl+L (clear screen)\n  Edit / File           Ctrl+Shift+C (copy code) / Ctrl+S (save text) / Ctrl+Shift+S (save code)");

    private async Task<bool> TryExecuteDirectiveAsync(IScriptingExtension ext, string code)
    {
        if (!TryParseDirective(code, out var name, out var argument))
            return false;
        switch (name.ToLowerInvariant())
        {
            case "help":
                AppendOutput(HelpText);
                ScriptStatus = Localization.T("Help");
                _owner.StatusMessage = Localization.T("Interactive help shown.");
                return true;
            case "clear":
            case "cls":
                ClearScriptScreen();
                ScriptStatus = Localization.T("Cleared");
                return true;
            case "reset":
            {
                var noConfig = argument.Contains("noconfig", StringComparison.OrdinalIgnoreCase);
                await ResetScriptAsync(loadConfig: !noConfig);
                ScriptStatus = noConfig
                    ? string.Format(Localization.T("{0} Interactive session reset (noconfig) — variables cleared."), Language)
                    : string.Format(Localization.T("{0} Interactive session reset — variables cleared."), Language);
                return true;
            }
            case "r":
            case "reference":
            {
                var rawPaths = SplitPaths(argument);
                if (rawPaths.Count == 0)
                {
                    AppendErrorOutput(Localization.T("error: #r requires a reference path."));
                    ScriptStatus = Localization.T("Error");
                    _owner.StatusMessage = Localization.T("Interactive: invalid #r reference path.");
                    return true;
                }
                var added = 0;
                foreach (var raw in rawPaths)
                {
                    var path = ResolveFilePath(raw);
                    if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
                    {
                        AppendErrorOutput(string.Format(Localization.T("error: reference not found: {0}"), raw));
                        continue;
                    }
                    if (!_extraReferences.Contains(path, StringComparer.OrdinalIgnoreCase))
                        _extraReferences.Add(path);
                    AppendOutput(string.Format(Localization.T("Added reference: {0}"), path));
                    added++;
                }
                ScriptStatus = added > 0 ? Localization.T("Reference added") : Localization.T("Error");
                _owner.StatusMessage = added > 0 ? string.Format(Localization.T("Added {0} reference(s)"), added) : Localization.T("Interactive reference not found.");
                return true;
            }
            case "load":
            {
                var rawPaths = SplitPaths(argument);
                if (rawPaths.Count == 0)
                {
                    AppendErrorOutput(Localization.T("error: #load requires a script path."));
                    ScriptStatus = Localization.T("Error");
                    return true;
                }
                foreach (var raw in rawPaths)
                {
                    var path = ResolveFilePath(raw, isLoad: true);
                    if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
                    {
                        AppendErrorOutput(string.Format(Localization.T("error: script file not found: {0}"), raw));
                        ScriptStatus = Localization.T("Error");
                        _owner.StatusMessage = Localization.T("Interactive script file not found.");
                        continue;
                    }
                    string fileText;
                    try
                    {
                        fileText = await File.ReadAllTextAsync(path);
                    }
                    catch (Exception ex)
                    {
                        AppendErrorOutput(string.Format(Localization.T("error: could not read script '{0}': {1}"), path, ex.Message));
                        ScriptStatus = Localization.T("Error");
                        _owner.StatusMessage = string.Format(Localization.T("Interactive load failed: {0}"), ex.Message);
                        continue;
                    }
                    await ExecuteSubmissionAsync(ext, fileText);
                }
                return true;
            }
            default:
                return false;
        }
    }

    private async Task ExecuteSubmissionAsync(IScriptingExtension ext, string code, CancellationToken cancellationToken = default)
    {
        try
        {
            var session = GetSession();
            if (session is null)
            {
                AppendErrorOutput(Localization.T("error: scripting session is unavailable."));
                ScriptStatus = Localization.T("Unavailable");
                return;
            }
            var options = new ScriptExecutionOptions
            {
                ReferencePaths = BuildReferences(),
                SearchDirectories = BuildSearchDirectories(),
                LoadConfig = true,
                OnOutput = null,
            };
            var result = await Task.Run(() => session.ExecuteAsync(code, options, cancellationToken), cancellationToken);
            if (result.OutputRuns is { Count: > 0 })
                AppendRuns(result.OutputRuns, isError: false);
            else if (!string.IsNullOrWhiteSpace(result.Output))
                AppendOutput(result.Output.TrimEnd());
            if (!result.Success)
            {
                if (result.ErrorRuns is { Count: > 0 })
                {
                    var errorRuns = result.ErrorRuns.ToList();
                    if (errorRuns.Count == 0 || !errorRuns[0].Text.StartsWith("error:", StringComparison.OrdinalIgnoreCase))
                        errorRuns.Insert(0, new ScriptTextRun("error: ", ScriptColorKind.Error));
                    AppendRuns(errorRuns, isError: true);
                }
                else if (!string.IsNullOrWhiteSpace(result.Error))
                    AppendErrorOutput(result.Error!.StartsWith("error:", StringComparison.OrdinalIgnoreCase) ? result.Error! : "error: " + result.Error);
            }
            ScriptStatus = result.Cancelled
                ? Localization.T("Cancelled")
                : (result.Success
                    ? string.Format(Localization.T("OK · {0} ms"), result.Elapsed.TotalMilliseconds.ToString("0", CultureInfo.CurrentCulture))
                    : string.Format(Localization.T("Error · {0} ms"), result.Elapsed.TotalMilliseconds.ToString("0", CultureInfo.CurrentCulture)));
            _owner.StatusMessage = result.Cancelled
                ? Localization.T("Script cancelled.")
                : (result.Success ? Localization.T("Script executed successfully.") : Localization.T("Script failed. See the Interactive panel."));
        }
        catch (OperationCanceledException)
        {
            ScriptStatus = Localization.T("Cancelled");
            _owner.StatusMessage = Localization.T("Script cancelled.");
        }
        catch (Exception ex)
        {
            AppendErrorOutput("error: " + ex.Message);
            ScriptStatus = Localization.T("Error");
            _owner.StatusMessage = string.Format(Localization.T("Script error: {0}"), ex.Message);
        }
    }

    public async Task CancelAsync()
    {
        try { _runCts?.Cancel(); } catch { }
        var session = GetSession();
        if (session is not null)
            await session.CancelAsync();
        ScriptStatus = Localization.T("Cancelling…");
    }

    public async Task RunScriptAsync()
    {
        var ext = FindScriptingExtension();
        if (ext is null)
        {
            AppendErrorOutput(string.Format(Localization.T("{0} Scripting extension is not loaded."), Language));
            ScriptStatus = Localization.T("Unavailable");
            return;
        }
        if (string.IsNullOrWhiteSpace(ScriptCode))
            return;
        EnsureFirstRun();
        IsScriptRunning = true;
        ScriptStatus = Localization.T("Running…");
        var code = ScriptCode;
        ScriptCode = "";
        _historySearchText = null;
        _history.Add(code);
        RaiseHistoryCommands();
        AppendOutput(code, isError: false, isInput: true);
        using var cts = new CancellationTokenSource();
        _runCts = cts;
        try
        {
            if (await TryExecuteDirectiveAsync(ext, code))
                return;
            await ExecuteSubmissionAsync(ext, code, cts.Token);
        }
        finally
        {
            if (ReferenceEquals(_runCts, cts))
                _runCts = null;
            IsScriptRunning = false;
        }
    }

    private async Task ResetScriptAsync(bool loadConfig)
    {
        var session = GetSession();
        if (session is not null)
            await session.ResetAsync(loadConfig);
        _extraReferences.Clear();
        _historySearchText = null;
        ScriptOutput = "";
        ScriptOutputLines.Clear();
        ScriptStatus = loadConfig
            ? string.Format(Localization.T("{0} Interactive session reset — variables cleared."), Language)
            : string.Format(Localization.T("{0} Interactive session reset (noconfig) — variables cleared."), Language);
        _owner.StatusMessage = string.Format(Localization.T("{0} Interactive session reset."), Language);
    }

    private static string NormalizeLanguage(string? language) =>
        string.Equals(language, "VB", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(language, "Visual Basic", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(language, "VisualBasic", StringComparison.OrdinalIgnoreCase)
            ? "VB"
            : "C#";

    private static FontFamily ParseFontFamily(string? value, string fallback)
    {
        try
        {
            var text = string.IsNullOrWhiteSpace(value) ? fallback : value!;
            return new FontFamily(text);
        }
        catch
        {
            return new FontFamily(fallback);
        }
    }
}
