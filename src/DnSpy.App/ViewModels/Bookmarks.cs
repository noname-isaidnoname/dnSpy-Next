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
    private bool _showTokens = true;
    private bool _showModuleNames;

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
        set
        {
            if (SetProperty(ref _token, value))
            {
                OnPropertyChanged(nameof(LocationText));
                OnPropertyChanged(nameof(ToolTipText));
            }
        }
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

    public string LocationText
    {
        get
        {
            var text = $"{TitleText}:{Line}:{Column}";
            if (_showTokens && Token != 0)
                text += $" @0x{Token:X8}";
            return text;
        }
    }

    public bool ShowTokens
    {
        get => _showTokens;
        internal set
        {
            if (SetProperty(ref _showTokens, value))
            {
                OnPropertyChanged(nameof(LocationText));
                OnPropertyChanged(nameof(ToolTipText));
                OnPropertyChanged(nameof(DisplayName));
            }
        }
    }

    public bool ShowModuleNames
    {
        get => _showModuleNames;
        internal set { if (SetProperty(ref _showModuleNames, value)) OnPropertyChanged(nameof(ToolTipText)); }
    }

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
            if (_showModuleNames && !string.IsNullOrWhiteSpace(ModuleText))
                sb.Append("\nModule: ").Append(ModuleText);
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
    private string _filterText = "";
    private string _sortColumn = "";
    private bool _sortAscending = true;
    private bool _showTokens = true;
    private bool _showModuleNames;
    private bool _showParameterTypes = true;
    private bool _showParameterNames = true;
    private bool _showDeclaringTypes = true;
    private bool _showReturnTypes = true;
    private bool _showNamespaces;
    private bool _showIntrinsicTypeKeywords = true;
    private bool _sortingFiltered;

    public BookmarkPanelViewModel(SettingsService settings)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
    }

    public ObservableCollection<BookmarkEntry> Items { get; } = new();
    /// <summary>Filtered/sorted view bound by the Bookmarks tool window list.</summary>
    public ObservableCollection<BookmarkEntry> FilteredItems { get; } = new();
    /// <summary>Extended multi-selection in the Bookmarks tool window.</summary>
    public ObservableCollection<BookmarkEntry> SelectedItems { get; } = new();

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

    public string FilterText
    {
        get => _filterText;
        set
        {
            value ??= "";
            if (SetProperty(ref _filterText, value))
            {
                RefreshFiltered();
                OnPropertyChanged(nameof(FilterStatusText));
                if (_loaded)
                {
                    _settings.Current.BookmarksSearchText = value;
                    _settings.Save();
                }
            }
        }
    }

    public string FilterHelpText =>
        "Column filters (prefix a term with a column and a space; add ! to invert):\n" +
        "-n <text>  Name\n-l <text>  Labels\n-o <text>  Location\n-m <text>  Module\n\n" +
        "Also accepted: n:<text>, l:<text>, o:<text>, m:<text>. Terms without a column match all columns. All terms are ANDed.";

    public string FilterStatusText
    {
        get
        {
            if (string.IsNullOrWhiteSpace(_filterText))
                return CountText;
            return $"{FilteredItems.Count} of {Items.Count} bookmark(s)";
        }
    }

    public string SortColumn => _sortColumn;
    public bool SortAscending => _sortAscending;
    public string NameSortGlyph => SortGlyph("Name");
    public string LabelsSortGlyph => SortGlyph("Labels");
    public string LocationSortGlyph => SortGlyph("Location");
    public string ModuleSortGlyph => SortGlyph("Module");

    public bool ShowTokens { get => _showTokens; set { if (SetProperty(ref _showTokens, value)) ApplyDisplayOptions(); } }
    public bool ShowModuleNames { get => _showModuleNames; set { if (SetProperty(ref _showModuleNames, value)) ApplyDisplayOptions(); } }
    public bool ShowParameterTypes { get => _showParameterTypes; set { if (SetProperty(ref _showParameterTypes, value)) ApplyDisplayOptions(); } }
    public bool ShowParameterNames { get => _showParameterNames; set { if (SetProperty(ref _showParameterNames, value)) ApplyDisplayOptions(); } }
    public bool ShowDeclaringTypes { get => _showDeclaringTypes; set { if (SetProperty(ref _showDeclaringTypes, value)) ApplyDisplayOptions(); } }
    public bool ShowReturnTypes { get => _showReturnTypes; set { if (SetProperty(ref _showReturnTypes, value)) ApplyDisplayOptions(); } }
    public bool ShowNamespaces { get => _showNamespaces; set { if (SetProperty(ref _showNamespaces, value)) ApplyDisplayOptions(); } }
    public bool ShowIntrinsicTypeKeywords { get => _showIntrinsicTypeKeywords; set { if (SetProperty(ref _showIntrinsicTypeKeywords, value)) ApplyDisplayOptions(); } }

    private string SortGlyph(string column) =>
        string.Equals(_sortColumn, column, StringComparison.OrdinalIgnoreCase) ? (_sortAscending ? "▲" : "▼") : "";

    public void ApplyDisplaySettings(AppSettings settings)
    {
        if (settings is null)
            return;
        _filterText = settings.BookmarksSearchText ?? "";
        _showTokens = settings.BookmarksShowTokens;
        _showModuleNames = settings.BookmarksShowModuleNames;
        _showParameterTypes = settings.BookmarksShowParameterTypes;
        _showParameterNames = settings.BookmarksShowParameterNames;
        _showDeclaringTypes = settings.BookmarksShowDeclaringTypes;
        _showReturnTypes = settings.BookmarksShowReturnTypes;
        _showNamespaces = settings.BookmarksShowNamespaces;
        _showIntrinsicTypeKeywords = settings.BookmarksShowIntrinsicTypeKeywords;
        OnPropertyChanged(nameof(FilterText));
        OnPropertyChanged(nameof(ShowTokens));
        OnPropertyChanged(nameof(ShowModuleNames));
        OnPropertyChanged(nameof(ShowParameterTypes));
        OnPropertyChanged(nameof(ShowParameterNames));
        OnPropertyChanged(nameof(ShowDeclaringTypes));
        OnPropertyChanged(nameof(ShowReturnTypes));
        OnPropertyChanged(nameof(ShowNamespaces));
        OnPropertyChanged(nameof(ShowIntrinsicTypeKeywords));
        ApplyDisplayOptions();
    }

    private void ApplyDisplayOptions()
    {
        foreach (var item in Items)
        {
            item.ShowTokens = _showTokens;
            item.ShowModuleNames = _showModuleNames;
        }
        if (_loaded)
        {
            var s = _settings.Current;
            s.BookmarksShowTokens = _showTokens;
            s.BookmarksShowModuleNames = _showModuleNames;
            s.BookmarksShowParameterTypes = _showParameterTypes;
            s.BookmarksShowParameterNames = _showParameterNames;
            s.BookmarksShowDeclaringTypes = _showDeclaringTypes;
            s.BookmarksShowReturnTypes = _showReturnTypes;
            s.BookmarksShowNamespaces = _showNamespaces;
            s.BookmarksShowIntrinsicTypeKeywords = _showIntrinsicTypeKeywords;
            _settings.Save();
        }
        RefreshFiltered();
    }

    public void SortBy(string column)
    {
        if (string.Equals(_sortColumn, column, StringComparison.OrdinalIgnoreCase))
            _sortAscending = !_sortAscending;
        else
        {
            _sortColumn = column;
            _sortAscending = true;
        }
        OnPropertyChanged(nameof(SortColumn));
        OnPropertyChanged(nameof(SortAscending));
        OnPropertyChanged(nameof(NameSortGlyph));
        OnPropertyChanged(nameof(LabelsSortGlyph));
        OnPropertyChanged(nameof(LocationSortGlyph));
        OnPropertyChanged(nameof(ModuleSortGlyph));
        RefreshFiltered();
    }

    /// <summary>Parses baseline bookmark search syntax (-n/-l/-o/-m columns, ! inversion, AND terms).</summary>
    public static bool MatchesFilter(BookmarkEntry entry, string? filterText)
    {
        var query = (filterText ?? "").Trim();
        if (query.Length == 0)
            return true;
        var tokens = TokenizeFilter(query);
        foreach (var term in tokens)
        {
            string? column = null;
            bool negate = false;
            string text = term;
            if (term.Length >= 2 && term[0] == '-' && "nlomNLOM".Contains(term[1]))
            {
                column = char.ToLowerInvariant(term[1]).ToString();
                int idx = 2;
                if (idx < term.Length && term[idx] == '!')
                {
                    negate = true;
                    idx++;
                }
                text = term[idx..];
            }
            else if (term.Length >= 2 && "nlomNLOM".Contains(term[0]) && term[1] == ':')
            {
                column = char.ToLowerInvariant(term[0]).ToString();
                text = term[2..];
            }
            if (text.Length == 0)
                continue;
            bool match;
            if (column is null)
            {
                match = entry.Name.Contains(text, StringComparison.CurrentCultureIgnoreCase) ||
                        entry.LabelsText.Contains(text, StringComparison.CurrentCultureIgnoreCase) ||
                        entry.LocationText.Contains(text, StringComparison.CurrentCultureIgnoreCase) ||
                        entry.ModuleText.Contains(text, StringComparison.CurrentCultureIgnoreCase);
            }
            else
            {
                var haystack = column switch
                {
                    "n" => entry.Name,
                    "l" => entry.LabelsText,
                    "o" => entry.LocationText,
                    "m" => entry.ModuleText,
                    _ => "",
                };
                match = haystack.Contains(text, StringComparison.CurrentCultureIgnoreCase);
            }
            if (negate)
                match = !match;
            if (!match)
                return false;
        }
        return true;
    }

    private static List<string> TokenizeFilter(string query)
    {
        var result = new List<string>();
        var current = new System.Text.StringBuilder();
        bool quoted = false;
        foreach (char c in query)
        {
            if (c == '"')
            {
                quoted = !quoted;
                continue;
            }
            if (char.IsWhiteSpace(c) && !quoted)
            {
                if (current.Length > 0)
                {
                    result.Add(current.ToString());
                    current.Clear();
                }
                continue;
            }
            current.Append(c);
        }
        if (current.Length > 0)
            result.Add(current.ToString());
        return result;
    }

    internal void RefreshFiltered()
    {
        if (_sortingFiltered)
            return;
        _sortingFiltered = true;
        try
        {
            IEnumerable<BookmarkEntry> query = Items.Where(b => MatchesFilter(b, _filterText));
            if (!string.IsNullOrEmpty(_sortColumn))
            {
                Func<BookmarkEntry, string> key = _sortColumn.ToLowerInvariant() switch
                {
                    "name" => b => b.Name + "\u0000" + b.DisplayName,
                    "labels" => b => b.LabelsDisplay,
                    "location" => b => b.LocationText,
                    "module" => b => b.ModuleText,
                    _ => b => b.DisplayName,
                };
                query = _sortAscending
                    ? query.OrderBy(key, StringComparer.CurrentCultureIgnoreCase)
                    : query.OrderByDescending(key, StringComparer.CurrentCultureIgnoreCase);
            }
            var selected = SelectedItem;
            var wanted = SelectedItems.ToList();
            FilteredItems.Clear();
            foreach (var entry in query)
                FilteredItems.Add(entry);
            if (!FilteredItems.Contains(SelectedItems.FirstOrDefault() ?? selected!) && selected is not null && Items.Contains(selected))
                SelectedItem = selected;
            OnPropertyChanged(nameof(FilterStatusText));
        }
        finally
        {
            _sortingFiltered = false;
        }
    }

    public void SetFilteredSelection(IEnumerable<BookmarkEntry> selected)
    {
        SelectedItems.Clear();
        foreach (var entry in selected)
            if (Items.Contains(entry))
                SelectedItems.Add(entry);
        if (SelectedItems.Count > 0)
            SelectedItem = SelectedItems[0];
    }

    public void SetAllEnabled(bool enabled)
    {
        BeginResolution();
        try
        {
            foreach (var item in Items)
                item.Enabled = enabled;
            _resolutionChanged = true;
        }
        finally { EndResolution(); }
        RefreshFiltered();
    }

    public void SetMatchingEnabled(bool enabled)
    {
        BeginResolution();
        try
        {
            foreach (var item in FilteredItems)
                item.Enabled = enabled;
            _resolutionChanged = true;
        }
        finally { EndResolution(); }
        RefreshFiltered();
    }

    public int RemoveMatching()
    {
        var doomed = FilteredItems.ToList();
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
                SelectedItems.Remove(entry);
                _resolutionChanged = true;
            }
        }
        finally { EndResolution(); }
        NotifyCounts();
        RefreshFiltered();
        return doomed.Count;
    }

    public int ImportFromFile(string path)
    {
        var saved = BookmarksSerializer.Import(path);
        if (saved.Count == 0)
            return 0;
        int added = 0;
        var existingIds = new HashSet<string>(Items.Select(b => b.Id), StringComparer.OrdinalIgnoreCase);
        BeginResolution();
        try
        {
            foreach (var record in saved)
            {
                if (string.IsNullOrWhiteSpace(record.AssemblyPath))
                    continue;
                if (string.IsNullOrWhiteSpace(record.Id) || existingIds.Contains(record.Id))
                    record.Id = Guid.NewGuid().ToString("N");
                existingIds.Add(record.Id);
                var entry = BookmarkEntry.FromSaved(record);
                BindEntry(entry);
                entry.ShowTokens = _showTokens;
                entry.ShowModuleNames = _showModuleNames;
                Items.Add(entry);
                added++;
            }
            _resolutionChanged = added > 0;
        }
        finally { EndResolution(); }
        NotifyCounts();
        RefreshFiltered();
        return added;
    }

    public int ExportToFile(IEnumerable<BookmarkEntry> entries, string path)
    {
        var list = entries.ToList();
        BookmarksSerializer.Export(list.Select(e => e.ToSaved()), path);
        return list.Count;
    }

    public static string FormatEntries(IEnumerable<BookmarkEntry> entries)
    {
        var sb = new System.Text.StringBuilder();
        foreach (var entry in entries)
        {
            sb.Append(entry.DisplayName);
            if (!string.IsNullOrWhiteSpace(entry.LabelsDisplay))
                sb.Append(" [").Append(entry.LabelsDisplay).Append(']');
            sb.Append(" — ").Append(entry.LocationText);
            if (!string.IsNullOrWhiteSpace(entry.ModuleText))
                sb.Append(" (").Append(entry.ModuleText).Append(')');
            sb.AppendLine();
        }
        return sb.ToString();
    }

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
        _filterText = settings.BookmarksSearchText ?? "";
        _showTokens = settings.BookmarksShowTokens;
        _showModuleNames = settings.BookmarksShowModuleNames;
        _showParameterTypes = settings.BookmarksShowParameterTypes;
        _showParameterNames = settings.BookmarksShowParameterNames;
        _showDeclaringTypes = settings.BookmarksShowDeclaringTypes;
        _showReturnTypes = settings.BookmarksShowReturnTypes;
        _showNamespaces = settings.BookmarksShowNamespaces;
        _showIntrinsicTypeKeywords = settings.BookmarksShowIntrinsicTypeKeywords;
        SelectedItems.Clear();
        foreach (var saved in settings.Bookmarks ?? new List<SavedBookmark>())
        {
            var entry = BookmarkEntry.FromSaved(saved);
            entry.ShowTokens = _showTokens;
            entry.ShowModuleNames = _showModuleNames;
            BindEntry(entry);
            Items.Add(entry);
        }
        OnPropertyChanged(nameof(SyntaxHighlight));
        OnPropertyChanged(nameof(FilterText));
        _loaded = true;
        NotifyCounts();
        RefreshFiltered();
        RaiseChanged();
    }

    private void BindEntry(BookmarkEntry entry)
    {
        entry.Owner = this;
        entry.SyntaxHighlight = _syntaxHighlight;
        entry.ShowTokens = _showTokens;
        entry.ShowModuleNames = _showModuleNames;
        entry.PropertyChanged += OnEntryPropertyChanged;
    }

    private void OnEntryPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (_resolutionDepth > 0)
        {
            _resolutionChanged = true;
            return;
        }
        RefreshFiltered();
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
        RefreshFiltered();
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
        SelectedItems.Remove(entry);
        NotifyCounts();
        RefreshFiltered();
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
        RefreshFiltered();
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
        SelectedItems.Clear();
        NotifyCounts();
        RefreshFiltered();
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
