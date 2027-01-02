using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Text.RegularExpressions;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Threading;
using DnSpy.App.Services;
using DnSpy.App.Views;
using DnSpy.Core;
using DnSpy.Extensions;

namespace DnSpy.App.ViewModels;

/// <summary>
/// String Searcher bottom-dock panel. The workspace is scanned once in the background; all
/// subsequent query/option/column changes filter and sort the cached results client-side.
/// </summary>
public sealed class StringSearcherPanelViewModel : ObservableObject
{
    private readonly MainWindowViewModel _main;
    private readonly List<StringReferenceInfo> _allResults = new();
    private readonly List<StringReferenceResultEntry> _allEntries = new();
    private readonly List<LoadedAssembly> _scope = new();
    private CancellationTokenSource? _scanCts;
    private int _generation;
    private bool _scanned;
    private bool _isScanning;
    private bool _hasSearched;
    private string _query = "";
    private string _filterText = "";
    private bool _matchCase;
    private bool _wholeWord;
    private bool _useRegex;
    private bool _matchFormattedString;
    private bool _showCompilerGenerated = true;
    private string _summary = "";
    private string _errorText = "";
    private string _regexError = "";
    private int _totalCount;
    private StringReferenceResultEntry? _selectedResult;
    private string _sortColumn = "";
    private bool _sortAscending = true;
    private bool _suppressOptionPersist;

    public StringSearcherPanelViewModel(MainWindowViewModel main)
    {
        _main = main;
        LoadSettings();
        SearchCommand = new AsyncRelayCommand(() => RunSearchAsync(), _ => !IsScanning);
        RefreshCommand = new AsyncRelayCommand(RefreshAsync, _ => !IsScanning);
        CopyFormattedCommand = new RelayCommand(() => _ = CopyFormattedAsync(), () => SelectedResult is not null);
        CopyRawCommand = new RelayCommand(() => _ = CopyRawAsync(), () => SelectedResult is not null);
        FollowReferenceCommand = new RelayCommand(() => _ = OpenSelectedAsync(false), () => SelectedResult is not null);
        FollowReferenceNewTabCommand = new RelayCommand(() => _ = OpenSelectedAsync(true), () => SelectedResult is not null);
        _main.Workspace.AssemblyLoaded += OnAssemblyLoaded;
        _main.Workspace.AssemblyUnloaded += OnAssemblyUnloaded;
    }

    public ObservableCollection<StringReferenceResultEntry> Results { get; } = new();
    public ObservableCollection<LoadedAssembly> ScopeAssemblies { get; } = new();
    public AsyncRelayCommand SearchCommand { get; }
    public AsyncRelayCommand RefreshCommand { get; }
    public RelayCommand CopyFormattedCommand { get; }
    public RelayCommand CopyRawCommand { get; }
    public RelayCommand FollowReferenceCommand { get; }
    public RelayCommand FollowReferenceNewTabCommand { get; }

    public string ScopeLabel => _scope.Count == 0
        ? (ScopeAssemblies.Count > 0 ? string.Join(", ", ScopeAssemblies.Select(a => a.Name)) : Localization.T("All loaded assemblies"))
        : (_scope.Count == 1 ? _scope[0].Name : string.Format(Localization.T("{0} assemblies"), _scope.Count));

    public string Query
    {
        get => _query;
        set
        {
            if (!SetProperty(ref _query, value ?? ""))
                return;
            if (!_suppressOptionPersist)
                _main.Settings.StringSearcherFilterText = _query;
            OnPropertyChanged(nameof(CanSearch));
            ValidateRegex();
            if (_scanned)
                ApplyFilterAndNotify();
            else
                StartSearchIfNotStarted();
        }
    }

    public string FilterText
    {
        get => _filterText;
        set
        {
            if (SetProperty(ref _filterText, value ?? ""))
                ApplyFilterAndNotify();
        }
    }

    public bool MatchCase
    {
        get => _matchCase;
        set
        {
            if (SetProperty(ref _matchCase, value))
            {
                PersistOption();
                if (_scanned) ApplyFilterAndNotify();
            }
        }
    }

    public bool WholeWord
    {
        get => _wholeWord;
        set
        {
            if (SetProperty(ref _wholeWord, value))
            {
                PersistOption();
                if (_scanned) ApplyFilterAndNotify();
            }
        }
    }

    public bool UseRegex
    {
        get => _useRegex;
        set
        {
            if (SetProperty(ref _useRegex, value))
            {
                PersistOption();
                ValidateRegex();
                if (_scanned) ApplyFilterAndNotify();
            }
        }
    }

    public bool MatchFormattedString
    {
        get => _matchFormattedString;
        set
        {
            if (SetProperty(ref _matchFormattedString, value))
            {
                PersistOption();
                if (_scanned) ApplyFilterAndNotify();
            }
        }
    }

    public bool ShowCompilerGenerated
    {
        get => _showCompilerGenerated;
        set
        {
            if (SetProperty(ref _showCompilerGenerated, value))
            {
                PersistOption();
                if (_scanned) ApplyFilterAndNotify();
            }
        }
    }

    public bool IsScanning
    {
        get => _isScanning;
        private set
        {
            if (SetProperty(ref _isScanning, value))
            {
                SearchCommand.RaiseCanExecuteChanged();
                RefreshCommand.RaiseCanExecuteChanged();
                OnPropertyChanged(nameof(CanSearch));
            }
        }
    }

    public bool HasSearched { get => _hasSearched; private set => SetProperty(ref _hasSearched, value); }
    public int TotalCount { get => _totalCount; private set => SetProperty(ref _totalCount, value); }
    public string Summary { get => _summary; private set => SetProperty(ref _summary, value ?? ""); }
    public string ErrorText { get => _errorText; private set => SetProperty(ref _errorText, value ?? ""); }
    public string RegexError { get => _regexError; private set { if (SetProperty(ref _regexError, value ?? "")) OnPropertyChanged(nameof(IsRegexValid)); } }
    public bool IsRegexValid => string.IsNullOrEmpty(_regexError);
    public bool CanSearch => !IsScanning;
    public bool HasResults => Results.Count > 0;
    public string SortColumn { get => _sortColumn; private set => SetProperty(ref _sortColumn, value); }
    public bool SortAscending { get => _sortAscending; private set => SetProperty(ref _sortAscending, value); }
    public string LiteralSortGlyph => _sortColumn == "Literal" ? (_sortAscending ? " ▲" : " ▼") : "";
    public string ReferrerSortGlyph => _sortColumn == "Referrer" ? (_sortAscending ? " ▲" : " ▼") : "";
    public string ModuleSortGlyph => _sortColumn == "Module" ? (_sortAscending ? " ▲" : " ▼") : "";
    public string KindSortGlyph => _sortColumn == "Kind" ? (_sortAscending ? " ▲" : " ▼") : "";
    public string LiteralHeader => Localization.T("Literal") + LiteralSortGlyph;
    public string ReferrerHeader => Localization.T("Referrer") + ReferrerSortGlyph;
    public string ModuleHeader => Localization.T("Module") + ModuleSortGlyph;
    public string KindHeader => Localization.T("Kind") + KindSortGlyph;

    public StringReferenceResultEntry? SelectedResult
    {
        get => _selectedResult;
        set
        {
            if (!SetProperty(ref _selectedResult, value))
                return;
            CopyFormattedCommand.RaiseCanExecuteChanged();
            CopyRawCommand.RaiseCanExecuteChanged();
            FollowReferenceCommand.RaiseCanExecuteChanged();
            FollowReferenceNewTabCommand.RaiseCanExecuteChanged();
            OnPropertyChanged(nameof(HasSelectedResult));
        }
    }

    public bool HasSelectedResult => _selectedResult is not null;

    private void LoadSettings()
    {
        var s = _main.Settings;
        _suppressOptionPersist = true;
        try
        {
            _matchCase = s.StringSearcherMatchCase;
            _wholeWord = s.StringSearcherWholeWord;
            _useRegex = s.StringSearcherUseRegex;
            _matchFormattedString = s.StringSearcherMatchFormattedString;
            _showCompilerGenerated = s.StringSearcherShowCompilerGenerated;
            _query = s.StringSearcherFilterText ?? "";
        }
        finally
        {
            _suppressOptionPersist = false;
        }
        ValidateRegex();
    }

    private void PersistOption()
    {
        if (_suppressOptionPersist)
            return;
        var s = _main.Settings;
        s.StringSearcherMatchCase = _matchCase;
        s.StringSearcherWholeWord = _wholeWord;
        s.StringSearcherUseRegex = _useRegex;
        s.StringSearcherMatchFormattedString = _matchFormattedString;
        s.StringSearcherShowCompilerGenerated = _showCompilerGenerated;
        s.StringSearcherFilterText = _query;
        _main.SaveSettings();
    }

    public void ApplySettings()
    {
        LoadSettings();
        OnPropertyChanged(nameof(Query));
        OnPropertyChanged(nameof(FilterText));
        OnPropertyChanged(nameof(MatchCase));
        OnPropertyChanged(nameof(WholeWord));
        OnPropertyChanged(nameof(UseRegex));
        OnPropertyChanged(nameof(MatchFormattedString));
        OnPropertyChanged(nameof(ShowCompilerGenerated));
        ValidateRegex();
        if (_scanned) ApplyFilterAndNotify();
    }

    public void SetScope(IEnumerable<LoadedAssembly> assemblies)
    {
        _scope.Clear();
        _scope.AddRange(assemblies.Where(a => a is not null).Distinct());
        ScopeAssemblies.Clear();
        foreach (var a in _scope) ScopeAssemblies.Add(a);
        OnPropertyChanged(nameof(ScopeLabel));
        RefreshIfStarted();
    }

    public void SetScope(LoadedAssembly assembly)
    {
        if (assembly is null) return;
        SetScope(new[] { assembly });
    }

    public void SetScopeFromNode(AssemblyTreeNode? node)
    {
        if (node is null)
            return;
        var list = new List<LoadedAssembly> { node.Assembly };
        // Include sibling module-assemblies in the same folder / shared assembly hierarchy when the
        // selected node is an assembly or module root.
        if (node.Kind is AssemblyNodeKind.Assembly)
        {
            foreach (var assembly in _main.Workspace.Assemblies)
            {
                if (ReferenceEquals(assembly, node.Assembly))
                    continue;
                if (string.Equals(assembly.Directory, node.Assembly.Directory, StringComparison.OrdinalIgnoreCase))
                    list.Add(assembly);
            }
        }
        SetScope(list);
    }

    public void SetScopeFromSelection()
    {
        var nodes = _main.Explorer.SelectedNodes
            .Where(v => v is not null && !v.IsPlaceholder)
            .Select(v => v.Node)
            .Where(n => n is not null)
            .Distinct()
            .ToList();
        if (nodes.Count == 0 && _main.Explorer.SelectedNode?.Node is { } single)
            nodes.Add(single);
        if (nodes.Count > 1)
        {
            SetScope(nodes.Select(n => n.Assembly).Distinct());
            return;
        }
        if (nodes.Count == 1)
        {
            SetScopeFromNode(nodes[0]);
            return;
        }
        if (_main.CurrentAssembly is { } current)
            SetScope(current);
    }

    public void SetScopeFromNodes(IEnumerable<AssemblyTreeNode> nodes)
    {
        var assemblies = nodes?.Where(n => n is not null).Select(n => n.Assembly).Distinct().ToList() ?? new List<LoadedAssembly>();
        if (assemblies.Count > 0)
            SetScope(assemblies);
    }

    public async Task<int> StartSearchIfNotStartedAsync()
    {
        if (_hasSearched || _isScanning)
            return Results.Count;
        if (string.IsNullOrWhiteSpace(Query))
        {
            // Auto-start once when shown for a selection with an empty query: scan all strings so
            // filtering works immediately.
            return await RunSearchAsync();
        }
        return await RunSearchAsync();
    }

    public void StartSearchIfNotStarted()
    {
        if (_hasSearched || _isScanning || string.IsNullOrWhiteSpace(Query))
            return;
        _ = RunSearchAsync();
    }

    public Task<int> RunSearchAsync()
    {
        PersistOption();
        if (_scanned)
        {
            ApplyFilterAndNotify();
            return Task.FromResult(Results.Count);
        }
        return ScanAndFilterAsync(force: false);
    }

    public Task<int> RefreshAsync()
    {
        PersistOption();
        return ScanAndFilterAsync(force: true);
    }

    public void RefreshIfStarted()
    {
        _scanned = false;
        if (_hasSearched || _isScanning)
            _ = ScanAndFilterAsync(force: true);
    }

    private void ValidateRegex()
    {
        if (!UseRegex || string.IsNullOrEmpty(Query))
        {
            RegexError = "";
            return;
        }
        try
        {
            _ = new Regex(Query, RegexOptions.CultureInvariant | (MatchCase ? RegexOptions.None : RegexOptions.IgnoreCase), TimeSpan.FromSeconds(2));
            RegexError = "";
        }
        catch (ArgumentException ex)
        {
            RegexError = string.Format(Localization.T("Invalid regular expression: {0}"), ex.Message);
        }
    }

    private async Task<int> ScanAndFilterAsync(bool force)
    {
        CancelScan();
        var cts = new CancellationTokenSource();
        _scanCts = cts;
        var generation = ++_generation;
        IsScanning = true;
        ErrorText = "";
        Summary = Localization.T("Scanning loaded assemblies…");
        try
        {
            if (!force && _scanned)
            {
                ApplyFilterAndNotify();
                return Results.Count;
            }
            var assemblies = _scope.Count > 0
                ? _scope.ToList()
                : (ScopeAssemblies.Count > 0 ? ScopeAssemblies.ToList() : _main.Workspace.Assemblies.ToList());
            var options = new StringReferenceSearchOptions
            {
                Query = "",
                Kinds = StringReferenceKinds.All,
                MaxResults = 100_000,
            };
            var extension = _main.Extensions.Get<IStringSearcherExtension>();
            StringReferenceSearchResponse Search(StringReferenceSearchOptions opts, CancellationToken ct) =>
                extension is not null
                    ? extension.SearchReferences(_main.Workspace, opts, ct)
                    : CoreExtensionFallbacks.Search.SearchStringReferences(_main.Workspace, opts, ct);
            var response = await Task.Run(() =>
            {
                if (assemblies.Count == 1)
                    return Search(new StringReferenceSearchOptions
                    {
                        Query = "",
                        Kinds = StringReferenceKinds.All,
                        Assembly = assemblies[0],
                        MaxResults = options.MaxResults,
                    }, cts.Token);
                // Search all workspace assemblies (Core supports multi-assembly when Assembly is null),
                // filtering to the selected scope if it is a proper subset.
                var all = Search(options, cts.Token);
                if (assemblies.Count == 0 || assemblies.Count == _main.Workspace.Assemblies.Count)
                    return all;
                var scopeIds = new HashSet<LoadedAssembly>(assemblies);
                var filtered = all.References.Where(r => scopeIds.Contains(r.Assembly)).ToList();
                return new StringReferenceSearchResponse(filtered, filtered.Count, all.Elapsed, all.Error, all.Truncated);
            }, cts.Token);
            if (generation != _generation || cts.IsCancellationRequested)
                return 0;
            _allResults.Clear();
            if (response.Error is not null)
            {
                ErrorText = response.Error;
                Summary = string.Format(Localization.T("Search error: {0}"), response.Error);
                Results.Clear();
                OnPropertyChanged(nameof(HasResults));
                return 0;
            }
            foreach (var reference in response.References)
            {
                if (ShouldHide(reference))
                    continue;
                _allResults.Add(reference);
            }
            _scanned = true;
            _hasSearched = true;
            ApplyFilterCore(response.Elapsed, response.Truncated);
            return Results.Count;
        }
        catch (OperationCanceledException)
        {
            return 0;
        }
        catch (Exception ex)
        {
            ErrorText = ex.Message;
            Summary = string.Format(Localization.T("Search failed: {0}"), ex.Message);
            return 0;
        }
        finally
        {
            if (generation == _generation)
                IsScanning = false;
            if (ReferenceEquals(_scanCts, cts))
                _scanCts = null;
            cts.Dispose();
        }
    }

    private void CancelScan()
    {
        var cts = _scanCts;
        _scanCts = null;
        try { cts?.Cancel(); } catch { }
    }

    private void ApplyFilterAndNotify()
    {
        ValidateRegex();
        ApplyFilterCore(TimeSpan.Zero, false);
    }

    private void ApplyFilterCore(TimeSpan elapsed, bool truncated)
    {
        if (!IsRegexValid)
        {
            Results.Clear();
            TotalCount = 0;
            SelectedResult = null;
            Summary = RegexError;
            ErrorText = "";
            OnPropertyChanged(nameof(HasResults));
            return;
        }

        var filter = (FilterText ?? "").Trim();
        var query = string.IsNullOrEmpty(filter) ? Query.Trim() : filter;
        Regex? regex = null;
        if (UseRegex && query.Length > 0)
        {
            try
            {
                regex = new Regex(query, RegexOptions.CultureInvariant | (MatchCase ? RegexOptions.None : RegexOptions.IgnoreCase), TimeSpan.FromSeconds(2));
            }
            catch (Exception ex)
            {
                RegexError = string.Format(Localization.T("Invalid regular expression: {0}"), ex.Message);
                Results.Clear();
                TotalCount = 0;
                Summary = RegexError;
                OnPropertyChanged(nameof(HasResults));
                return;
            }
        }

        var matched = new List<StringReferenceInfo>();
        foreach (var info in _allResults)
        {
            if (!ShouldHide(info))
            {
                if (query.Length == 0 || Matches(info, query, regex, out _))
                    matched.Add(info);
            }
        }

        var entries = new List<StringReferenceResultEntry>(matched.Count);
        foreach (var info in matched)
        {
            var spans = query.Length == 0 ? Array.Empty<StringMatchSpan>() : ComputeSpans(info, query, regex);
            var text = MatchFormattedString ? info.FormattedLiteral : info.Literal;
            var updated = info with { MatchSpans = spans, MatchText = text };
            entries.Add(new StringReferenceResultEntry { Info = updated, Query = query });
        }

        IEnumerable<StringReferenceResultEntry> sorted = SortColumn switch
        {
            "Kind" => SortAscending ? entries.OrderBy(e => e.KindLabel, StringComparer.OrdinalIgnoreCase).ThenBy(e => e.LiteralDisplay, StringComparer.Ordinal) : entries.OrderByDescending(e => e.KindLabel, StringComparer.OrdinalIgnoreCase).ThenByDescending(e => e.LiteralDisplay, StringComparer.Ordinal),
            "Referrer" => SortAscending ? entries.OrderBy(e => e.Referrer, StringComparer.OrdinalIgnoreCase).ThenBy(e => e.LiteralDisplay, StringComparer.Ordinal) : entries.OrderByDescending(e => e.Referrer, StringComparer.OrdinalIgnoreCase).ThenByDescending(e => e.LiteralDisplay, StringComparer.Ordinal),
            "Module" => SortAscending ? entries.OrderBy(e => e.ModuleName, StringComparer.OrdinalIgnoreCase).ThenBy(e => e.Referrer, StringComparer.OrdinalIgnoreCase) : entries.OrderByDescending(e => e.ModuleName, StringComparer.OrdinalIgnoreCase).ThenByDescending(e => e.Referrer, StringComparer.OrdinalIgnoreCase),
            "" => entries,
            _ => SortAscending ? entries.OrderBy(e => e.LiteralDisplay, StringComparer.OrdinalIgnoreCase).ThenBy(e => e.Referrer, StringComparer.OrdinalIgnoreCase) : entries.OrderByDescending(e => e.LiteralDisplay, StringComparer.OrdinalIgnoreCase).ThenByDescending(e => e.Referrer, StringComparer.OrdinalIgnoreCase),
        };
        var selectedInfo = SelectedResult?.Info;
        Results.Clear();
        foreach (var entry in sorted)
            Results.Add(entry);
        TotalCount = matched.Count;
        SelectedResult = selectedInfo is not null
            ? Results.FirstOrDefault(e => ReferenceEquals(e.Info, selectedInfo) || (e.Info.Assembly == selectedInfo.Assembly && e.Info.ContainerToken == selectedInfo.ContainerToken && e.Info.ILOffset == selectedInfo.ILOffset && e.Info.Literal == selectedInfo.Literal))
            : Results.FirstOrDefault();
        var ms = elapsed.TotalMilliseconds;
        Summary = matched.Count == 0
            ? string.Format(Localization.T("No references match \"{0}\""), query)
            : truncated
                ? string.Format(Localization.T("{0:N0} reference(s) in {1:0} ms (truncated)"), matched.Count, ms)
                : string.Format(Localization.T("{0:N0} reference(s) in {1:0} ms"), matched.Count, ms);
        OnPropertyChanged(nameof(HasResults));
    }

    public void SortBy(string column)
    {
        if (string.Equals(SortColumn, column, StringComparison.OrdinalIgnoreCase))
            SortAscending = !SortAscending;
        else
        {
            SortColumn = column;
            SortAscending = true;
        }
        OnPropertyChanged(nameof(LiteralSortGlyph));
        OnPropertyChanged(nameof(ReferrerSortGlyph));
        OnPropertyChanged(nameof(ModuleSortGlyph));
        OnPropertyChanged(nameof(KindSortGlyph));
        OnPropertyChanged(nameof(LiteralHeader));
        OnPropertyChanged(nameof(ReferrerHeader));
        OnPropertyChanged(nameof(ModuleHeader));
        OnPropertyChanged(nameof(KindHeader));
        if (_scanned)
            ApplyFilterAndNotify();
    }

    private bool ShouldHide(StringReferenceInfo info) =>
        !ShowCompilerGenerated &&
        !_main.Workspace.Decompiler.Preferences.ForceShowAllMembers &&
        IsCompilerGenerated(info);

    private static bool IsCompilerGenerated(StringReferenceInfo info)
    {
        static bool Has(string? s) =>
            !string.IsNullOrEmpty(s) &&
            (s!.Contains('<') || s.Contains('>') ||
             s.Contains("__DisplayClass", StringComparison.Ordinal) ||
             s.Contains("d__", StringComparison.Ordinal) ||
             s.Contains("AnonymousType", StringComparison.Ordinal) ||
             s.Contains("CompilerGenerated", StringComparison.Ordinal));
        return Has(info.TypeFullName) || Has(info.MemberName) || Has(info.ContainerKind);
    }

    private bool Matches(StringReferenceInfo info, string query, Regex? regex, out string text)
    {
        text = "";
        if (string.IsNullOrEmpty(query))
            return true;
        var candidate = MatchFormattedString ? (info.FormattedLiteral ?? "") : (info.Literal ?? "");
        if (regex is not null)
        {
            try
            {
                if (regex.IsMatch(candidate))
                {
                    text = candidate;
                    return true;
                }
            }
            catch (RegexMatchTimeoutException) { }
            return false;
        }
        var comparison = MatchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        int index = 0;
        while (index <= candidate.Length - query.Length)
        {
            int found = candidate.IndexOf(query, index, comparison);
            if (found < 0)
                return false;
            if (!WholeWord || IsWholeWord(candidate, found, query.Length))
            {
                text = candidate;
                return true;
            }
            index = found + Math.Max(1, query.Length);
        }
        return false;
    }

    private static bool IsWholeWord(string text, int start, int length)
    {
        if (start > 0 && IsWordChar(text[start - 1]))
            return false;
        int end = start + length;
        if (end < text.Length && IsWordChar(text[end]))
            return false;
        return true;
    }

    private static bool IsWordChar(char c) => char.IsLetterOrDigit(c) || c == '_';

    private IReadOnlyList<StringMatchSpan> ComputeSpans(StringReferenceInfo info, string query, Regex? regex)
    {
        var source = MatchFormattedString ? info.FormattedLiteral : info.Literal;
        if (string.IsNullOrEmpty(query))
            return Array.Empty<StringMatchSpan>();
        var spans = new List<StringMatchSpan>();
        if (regex is not null)
        {
            try
            {
                foreach (Match m in regex.Matches(source))
                {
                    if (m.Success && m.Length > 0)
                        spans.Add(new StringMatchSpan(m.Index, m.Length));
                }
            }
            catch (RegexMatchTimeoutException) { }
        }
        else
        {
            var comparison = MatchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
            int index = 0;
            while (index <= source.Length - query.Length)
            {
                int found = source.IndexOf(query, index, comparison);
                if (found < 0) break;
                spans.Add(new StringMatchSpan(found, query.Length));
                index = found + Math.Max(1, query.Length);
            }
        }
        return spans;
    }

    public async Task<bool> OpenSelectedAsync(bool newTab = false)
    {
        if (SelectedResult is null)
            return false;
        var info = SelectedResult.Info;
        var ok = await _main.GoToStringReferenceAsync(info, newTab);
        if (ok)
        {
            if (!string.IsNullOrEmpty(info.Literal))
                _main.ActiveDocument?.OpenFind(info.Literal);
            _main.StatusMessage = string.Format(Localization.T("Opened {0} for string reference {1}"), info.MemberName, info.Literal);
        }
        return ok;
    }

    public async Task<bool> CopyFormattedAsync()
    {
        if (SelectedResult is null) return false;
        await _main.CopyTextToClipboardAsync(SelectedResult.FormattedLiteral);
        _main.StatusMessage = Localization.T("Copied formatted string literal.");
        return true;
    }

    public async Task<bool> CopyRawAsync()
    {
        if (SelectedResult is null) return false;
        await _main.CopyTextToClipboardAsync(SelectedResult.RawLiteral);
        _main.StatusMessage = Localization.T("Copied raw string literal.");
        return true;
    }

    public async Task<bool> OpenReferenceAsync(StringReferenceInfo info, bool newTab = false)
    {
        var ok = await _main.GoToStringReferenceAsync(info, newTab);
        if (ok && !string.IsNullOrEmpty(info.Literal))
            _main.ActiveDocument?.OpenFind(info.Literal);
        return ok;
    }

    private void OnAssemblyLoaded(object? sender, LoadedAssembly assembly)
    {
        assembly.TreeChanged += OnAssemblyTreeChanged;
        if (_hasSearched || _isScanning)
            Dispatcher.UIThread.Post(RefreshIfStarted);
    }

    private void OnAssemblyUnloaded(object? sender, LoadedAssembly assembly)
    {
        assembly.TreeChanged -= OnAssemblyTreeChanged;
        bool removedFromScope = _scope.Remove(assembly);
        // An empty _scope means "all loaded assemblies"; unloading any assembly changes those results.
        if (removedFromScope || _scope.Count == 0)
            RefreshIfStarted();
    }

    private void OnAssemblyTreeChanged(object? sender, EventArgs e) => RefreshIfStarted();
}
