using System.Collections.ObjectModel;
using System.Windows.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Media.Immutable;
using DnSpy.App.Controls;
using DnSpy.App.Services;
using DnSpy.Core;

namespace DnSpy.App.ViewModels;

/// <summary>
/// One user bookmark. Persisted fields live in <see cref="SavedBookmark"/>; runtime-only
/// <see cref="Document"/> points at the open document the bookmark is currently resolved into.
/// </summary>
public sealed class BookmarkEntry : ObservableObject
{
    private string _id = Guid.NewGuid().ToString("N");
    private string _assemblyPath = "";
    private string _moduleName = "";
    private int _token;
    private string _documentKey = "";
    private string _documentTitle = "";
    private string _documentKind = "";
    private int _line = 1;
    private int _column = 1;
    private int _tokenLine;
    private int _lineOffset;
    private string _name = "";
    private string _labelsText = "";
    private bool _enabled = true;
    private bool _syntaxHighlight = true;
    private CodeDocumentViewModel? _document;

    public BookmarkEntry()
    {
        GoToCommand = new RelayCommand(() => Owner?.RequestGoTo(this));
        RemoveCommand = new RelayCommand(() => Owner?.RequestRemove(this));
        ToggleEnabledCommand = new RelayCommand(() => Enabled = !Enabled);
    }

    internal BookmarkPanelViewModel? Owner { get; set; }

    public string Id
    {
        get => _id;
        set => SetProperty(ref _id, value ?? "");
    }

    public string AssemblyPath
    {
        get => _assemblyPath;
        set => SetProperty(ref _assemblyPath, value ?? "");
    }

    public string ModuleName
    {
        get => _moduleName;
        set
        {
            if (SetProperty(ref _moduleName, value ?? ""))
                OnPropertyChanged(nameof(ModuleText));
        }
    }

    public int Token
    {
        get => _token;
        set => SetProperty(ref _token, value);
    }

    public string DocumentKey
    {
        get => _documentKey;
        set
        {
            if (SetProperty(ref _documentKey, value ?? ""))
                OnPropertyChanged(nameof(LocationText));
        }
    }

    public string DocumentTitle
    {
        get => _documentTitle;
        set
        {
            if (SetProperty(ref _documentTitle, value ?? ""))
            {
                OnPropertyChanged(nameof(TitleText));
                OnPropertyChanged(nameof(LocationText));
                OnPropertyChanged(nameof(DisplayName));
            }
        }
    }

    public string DocumentKind
    {
        get => _documentKind;
        set => SetProperty(ref _documentKind, value ?? "");
    }

    public int Line
    {
        get => _line;
        set
        {
            if (SetProperty(ref _line, Math.Max(1, value)))
            {
                OnPropertyChanged(nameof(LocationText));
                OnPropertyChanged(nameof(DisplayName));
            }
        }
    }

    public int Column
    {
        get => _column;
        set
        {
            if (SetProperty(ref _column, Math.Max(1, value)))
                OnPropertyChanged(nameof(LocationText));
        }
    }

    public int TokenLine
    {
        get => _tokenLine;
        set => SetProperty(ref _tokenLine, Math.Max(0, value));
    }

    public int LineOffset
    {
        get => _lineOffset;
        set => SetProperty(ref _lineOffset, value);
    }

    public string Name
    {
        get => _name;
        set
        {
            if (SetProperty(ref _name, value ?? ""))
            {
                OnPropertyChanged(nameof(DisplayName));
                OnPropertyChanged(nameof(ToolTipText));
            }
        }
    }

    /// <summary>Comma-separated labels edited in the Bookmarks tool window.</summary>
    public string LabelsText
    {
        get => _labelsText;
        set
        {
            string v = value ?? "";
            if (!SetProperty(ref _labelsText, v))
                return;
            OnPropertyChanged(nameof(Labels));
            OnPropertyChanged(nameof(LabelsDisplay));
            OnPropertyChanged(nameof(ToolTipText));
        }
    }

    public IReadOnlyList<string> Labels => ParseLabels(_labelsText);

    public string LabelsDisplay => Labels.Count == 0 ? "" : string.Join(", ", Labels);

    public void SetLabels(IEnumerable<string>? labels)
    {
        string text = labels is null ? "" : string.Join(", ", labels.Where(l => !string.IsNullOrWhiteSpace(l)).Select(l => l.Trim()));
        LabelsText = text;
    }

    public static IReadOnlyList<string> ParseLabels(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return Array.Empty<string>();
        return text.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(l => l.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public bool Enabled
    {
        get => _enabled;
        set
        {
            if (SetProperty(ref _enabled, value))
            {
                OnPropertyChanged(nameof(Icon));
                OnPropertyChanged(nameof(GlyphKind));
                OnPropertyChanged(nameof(IconHint));
            }
        }
    }

    /// <summary>Runtime document this bookmark is currently mapped onto (null when no matching tab is open).</summary>
    public CodeDocumentViewModel? Document => _document;

    internal void SetDocument(CodeDocumentViewModel? document)
    {
        if (ReferenceEquals(_document, document))
            return;
        _document = document;
        OnPropertyChanged(nameof(Document));
        OnPropertyChanged(nameof(IsResolved));
        OnPropertyChanged(nameof(OpenDocumentTitle));
    }

    public bool IsResolved => _document is not null;

    public string OpenDocumentTitle => _document?.Title ?? DocumentTitle;

    public string TitleText => !string.IsNullOrWhiteSpace(DocumentTitle)
        ? DocumentTitle
        : (!string.IsNullOrWhiteSpace(DocumentKey) ? DocumentKey : "(document)");

    public string DisplayName => !string.IsNullOrWhiteSpace(Name) ? Name : $"Bookmark — {TitleText}:{Line}";

    public string LocationText => $"{TitleText}:{Line}:{Column}";

    public string ModuleText
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(ModuleName))
                return ModuleName;
            if (!string.IsNullOrWhiteSpace(AssemblyPath))
            {
                try { return Path.GetFileNameWithoutExtension(AssemblyPath); }
                catch { return AssemblyPath; }
            }
            return "";
        }
    }

    public string ToolTipText
    {
        get
        {
            var sb = new System.Text.StringBuilder();
            sb.Append(DisplayName).Append('\n').Append(LocationText);
            if (Token != 0)
                sb.Append("  ·  token 0x").Append(Token.ToString("X8"));
            if (Labels.Count > 0)
                sb.Append("\nLabels: ").Append(string.Join(", ", Labels));
            if (!Enabled)
                sb.Append("\nDisabled");
            return sb.ToString();
        }
    }

    public bool SyntaxHighlight
    {
        get => _syntaxHighlight;
        internal set
        {
            if (SetProperty(ref _syntaxHighlight, value))
            {
                OnPropertyChanged(nameof(NameBrush));
                OnPropertyChanged(nameof(LabelsBrush));
            }
        }
    }

    public IBrush NameBrush => _syntaxHighlight
        ? new ImmutableSolidColorBrush(ThemeManager.Current.IsDark ? Color.Parse("#4FC1FF") : ThemeManager.Current.Accent)
        : new ImmutableSolidColorBrush(ThemeManager.Current.TextPrimary);

    public IBrush LabelsBrush => new ImmutableSolidColorBrush(_syntaxHighlight ? ThemeManager.Current.Accent : ThemeManager.Current.TextSecondary);

    public string IconHint => Enabled ? "Bookmark" : "BookmarkDisabled";

    public Bitmap? Icon => IconProvider.Get(IconHint);

    public CodeGlyphKind GlyphKind => Enabled ? CodeGlyphKind.BookmarkEnabled : CodeGlyphKind.BookmarkDisabled;

    public ICommand GoToCommand { get; }
    public ICommand RemoveCommand { get; }
    public ICommand ToggleEnabledCommand { get; }

    internal static BookmarkEntry FromSaved(SavedBookmark saved)
    {
        var entry = new BookmarkEntry
        {
            Id = string.IsNullOrWhiteSpace(saved.Id) ? Guid.NewGuid().ToString("N") : saved.Id,
            AssemblyPath = saved.AssemblyPath ?? "",
            ModuleName = saved.ModuleName ?? "",
            Token = saved.Token,
            DocumentKey = saved.DocumentKey ?? "",
            DocumentTitle = saved.DocumentTitle ?? "",
            DocumentKind = saved.DocumentKind ?? "",
            Line = Math.Max(1, saved.Line),
            Column = Math.Max(1, saved.Column),
            TokenLine = Math.Max(0, saved.TokenLine),
            LineOffset = saved.LineOffset,
            Name = saved.Name ?? "",
            _labelsText = string.Join(", ", saved.Labels ?? new List<string>()),
            Enabled = saved.Enabled,
        };
        return entry;
    }

    internal SavedBookmark ToSaved() => new()
    {
        Id = Id,
        AssemblyPath = AssemblyPath,
        ModuleName = ModuleName,
        Token = Token,
        DocumentKey = DocumentKey,
        DocumentTitle = DocumentTitle,
        DocumentKind = DocumentKind,
        Line = Line,
        Column = Column,
        TokenLine = TokenLine,
        LineOffset = LineOffset,
        Name = Name,
        Labels = Labels.ToList(),
        Enabled = Enabled,
    };
}

/// <summary>
/// Bookmarks tool-window view model + per-profile store. Mutating a bookmark updates the profile
/// settings immediately (<see cref="SettingsService.Save"/>) so bookmarks survive restarts.
/// </summary>
public sealed class BookmarkPanelViewModel : ObservableObject
{
    private readonly SettingsService _settings;
    private bool _loaded;
    private int _resolutionDepth;
    private bool _resolutionChanged;
    private bool _syntaxHighlight = true;
    private BookmarkEntry? _selectedItem;

    public BookmarkPanelViewModel(SettingsService settings)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
    }

    public ObservableCollection<BookmarkEntry> Items { get; } = new();

    public event EventHandler? Changed;
    public event EventHandler<BookmarkEntry>? GoToRequested;

    public BookmarkEntry? SelectedItem
    {
        get => _selectedItem;
        set => SetProperty(ref _selectedItem, value);
    }

    public bool SyntaxHighlight
    {
        get => _syntaxHighlight;
        set
        {
            if (!SetProperty(ref _syntaxHighlight, value))
                return;
            foreach (var item in Items)
                item.SyntaxHighlight = value;
            if (_loaded)
            {
                _settings.Current.BookmarksSyntaxHighlight = value;
                _settings.Save();
            }
            OnPropertyChanged(nameof(HasBookmarks));
        }
    }

    public bool HasBookmarks => Items.Count > 0;
    public bool IsEmpty => Items.Count == 0;
    public int Count => Items.Count;
    public string CountText => Items.Count == 1 ? "1 bookmark" : $"{Items.Count:N0} bookmarks";

    /// <summary>Loads persisted bookmarks from the profile settings (called once after settings load).</summary>
    public void Initialize(AppSettings settings)
    {
        _loaded = false;
        foreach (var item in Items)
        {
            item.PropertyChanged -= OnEntryPropertyChanged;
            item.Owner = null;
        }
        Items.Clear();
        SelectedItem = null;
        _syntaxHighlight = settings.BookmarksSyntaxHighlight;
        foreach (var saved in settings.Bookmarks ?? new List<SavedBookmark>())
        {
            var entry = BookmarkEntry.FromSaved(saved);
            BindEntry(entry);
            Items.Add(entry);
        }
        OnPropertyChanged(nameof(SyntaxHighlight));
        _loaded = true;
        NotifyCounts();
        RaiseChanged();
    }

    private void BindEntry(BookmarkEntry entry)
    {
        entry.Owner = this;
        entry.SyntaxHighlight = _syntaxHighlight;
        entry.PropertyChanged += OnEntryPropertyChanged;
    }

    private void OnEntryPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (_resolutionDepth > 0)
        {
            _resolutionChanged = true;
            return;
        }
        PersistAndNotify();
    }

    public BookmarkEntry Add(BookmarkEntry entry, CodeDocumentViewModel? document = null)
    {
        ArgumentNullException.ThrowIfNull(entry);
        entry.Owner = this;
        entry.SyntaxHighlight = _syntaxHighlight;
        entry.PropertyChanged += OnEntryPropertyChanged;
        entry.SetDocument(document);
        Items.Add(entry);
        NotifyCounts();
        PersistAndNotify();
        return entry;
    }

    public bool Remove(BookmarkEntry? entry)
    {
        if (entry is null || !Items.Remove(entry))
            return false;
        entry.PropertyChanged -= OnEntryPropertyChanged;
        entry.Owner = null;
        entry.SetDocument(null);
        if (ReferenceEquals(SelectedItem, entry))
            SelectedItem = null;
        NotifyCounts();
        PersistAndNotify();
        return true;
    }

    public int RemoveForDocument(CodeDocumentViewModel document)
    {
        var doomed = Items.Where(b => ReferenceEquals(b.Document, document)).ToList();
        if (doomed.Count == 0)
            return 0;
        BeginResolution();
        try
        {
            foreach (var entry in doomed)
            {
                entry.PropertyChanged -= OnEntryPropertyChanged;
                entry.Owner = null;
                entry.SetDocument(null);
                Items.Remove(entry);
                if (ReferenceEquals(SelectedItem, entry))
                    SelectedItem = null;
                _resolutionChanged = true;
            }
        }
        finally
        {
            EndResolution();
        }
        NotifyCounts();
        return doomed.Count;
    }

    public void Clear()
    {
        if (Items.Count == 0)
            return;
        foreach (var entry in Items)
        {
            entry.PropertyChanged -= OnEntryPropertyChanged;
            entry.Owner = null;
            entry.SetDocument(null);
        }
        Items.Clear();
        SelectedItem = null;
        NotifyCounts();
        PersistAndNotify();
    }

    public void RequestGoTo(BookmarkEntry entry) => GoToRequested?.Invoke(this, entry);

    public void RequestRemove(BookmarkEntry entry) => Remove(entry);

    /// <summary>Marks runtime document resolution changes without persisting each property.</summary>
    public void BeginResolution()
    {
        if (_resolutionDepth++ == 0)
            _resolutionChanged = false;
    }

    public void EndResolution()
    {
        if (_resolutionDepth <= 0)
            return;
        _resolutionDepth--;
        if (_resolutionDepth == 0 && _resolutionChanged)
        {
            _resolutionChanged = false;
            PersistAndNotify();
        }
    }

    /// <summary>Updates only runtime resolution state; persists when called inside Begin/EndResolution.</summary>
    internal void ApplyResolvedLocation(BookmarkEntry entry, CodeDocumentViewModel? document, int line, int column, int tokenLine, int lineOffset)
    {
        entry.SetDocument(document);
        if (line > 0 && entry.Line != line)
            entry.Line = line;
        if (column > 0 && entry.Column != column)
            entry.Column = column;
        if (entry.TokenLine != tokenLine)
            entry.TokenLine = tokenLine;
        if (entry.LineOffset != lineOffset)
            entry.LineOffset = lineOffset;
    }

    public IReadOnlyList<BookmarkEntry> GetForDocument(CodeDocumentViewModel document) =>
        Items.Where(b => ReferenceEquals(b.Document, document)).OrderBy(b => b.Line).ThenBy(b => b.Column).ToList();

    public BookmarkEntry? FindAtDocumentLine(CodeDocumentViewModel document, int line)
    {
        return Items.FirstOrDefault(b => ReferenceEquals(b.Document, document) && b.Line == line);
    }

    public IReadOnlyList<CodeGlyphMarker> GetGlyphMarkers(CodeDocumentViewModel document)
    {
        var result = new List<CodeGlyphMarker>();
        foreach (var item in Items)
        {
            if (!ReferenceEquals(item.Document, document))
                continue;
            int line = Math.Clamp(item.Line, 1, Math.Max(1, document.LineCount));
            result.Add(new CodeGlyphMarker(line, item.GlyphKind, item.ToolTipText, item));
        }
        return result;
    }

    public void RaiseChanged() => Changed?.Invoke(this, EventArgs.Empty);

    public void SyncToSettings()
    {
        _settings.Current.Bookmarks = Items.Select(b => b.ToSaved()).ToList();
    }

    private void PersistAndNotify()
    {
        if (_loaded)
        {
            SyncToSettings();
            _settings.Save();
        }
        RaiseChanged();
    }

    private void NotifyCounts()
    {
        OnPropertyChanged(nameof(HasBookmarks));
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(Count));
        OnPropertyChanged(nameof(CountText));
    }
}
