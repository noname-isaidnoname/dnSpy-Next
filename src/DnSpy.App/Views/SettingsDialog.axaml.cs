using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Threading;
using DnSpy.App.Services;
using DnSpy.App.ViewModels;
using DnSpy.Core;
using DnSpy.Extensions;

namespace DnSpy.App.Views;

public partial class SettingsDialog : Window
{
    // Keep the historical preset indices stable (existing automation/tests select 16 by index)
    // and expose the complete 6..24 baseline preset set.
    private static readonly double[] FontSizes =
        [9, 10, 11, 12, 12.5, 13, 13.5, 14, 15, 16, 18, 20, 22, 24, 6, 7, 8, 17, 19, 21, 23];
    private static readonly string[] FontFamilyPresets =
    [
        AppSettings.DefaultEditorFontFamily,
        "DejaVu Sans Mono, monospace",
        "Liberation Mono, monospace",
        "Fira Code, DejaVu Sans Mono, monospace",
        "Cascadia Mono, DejaVu Sans Mono, monospace",
        "JetBrains Mono, DejaVu Sans Mono, monospace",
        "Ubuntu Mono, DejaVu Sans Mono, monospace",
        "Noto Sans Mono, monospace",
        "monospace",
    ];
    private static readonly string[] CompilerLanguageValues =
        ["Latest", "Preview", "CSharp15", "CSharp14", "CSharp13", "CSharp12", "CSharp11", "CSharp10", "CSharp9", "CSharp8"];
    private static readonly string[] NullableContextValues = ["Disable", "Warnings", "Annotations", "Enable"];

    private static readonly Dictionary<string, string> PageSearchKeywords = new(StringComparer.Ordinal)
    {
        ["environment.general"] = "appearance theme dark light blue restore assemblies tabs startup decompile enclosing class member full type recent files language default decompiler csharp il vb visual basic",
        ["environment.fonts"] = "font family size text editor output window monospace custom preset 6 24 200 category",
        ["decompiler.csharp"] = "csharp c# decompiler ilspy show xml documentation tokens rvas offsets debug symbols pdb deconstruction members using foreach lock switch query automatic properties events anonymous expression trees yield async await string interpolation patterns ranges function pointers required init record params ref readonly scoped utf8 span primary constructor nullable file scoped fold braces expand always braces sort attributes sort members field initializers system using directives internal private modifier constructor fully qualify namespaces all types same name ambiguous force show hidden compiler generated one custom attribute per line hexadecimal numbers readability parentheses source code order decompilation order",
        ["decompiler.il"] = "il ilspy disassembler xml documentation tokens rvas file offsets instruction bytes opcode comments sort members line numbers filenames hexadecimal metadata tokens base10 raw rva expand decode custom attribute blobs control flow sequence points pdb",
        ["compiler.autocompile"] = "compiler auto compile automatically compile delay milliseconds roslyn edit code",
        ["compiler.csharp"] = "compiler csharp c# roslyn language version preview preprocessor symbols trace unsafe overflow optimize nullable context",
        ["codeeditor.general"] = "code editor editable csharp il line numbers word wrap highlight current line scroll past end hyperlinks font override",
        ["codeeditor.tabs"] = "code editor tabs tab size indentation size convert tabs spaces",
        ["codeeditor.advanced"] = "code editor advanced whitespace show spaces tabs end of line eol",
        ["textviewer.general"] = "text viewer decompiled code read-only line numbers highlight current line word wrap zoom percent",
        ["textviewer.tabs"] = "text viewer tabs tab size",
        ["textviewer.advanced"] = "text viewer advanced brace matching braces brackets parentheses mouse wheel zoom",
        ["output.general"] = "output window log timestamps timestamp format word wrap line numbers hh:mm:ss.fff source selector",
        ["assemblerexplorer.general"] = "assembly explorer tree metadata tokens assembly version public key token single click expands syntax highlight compiler generated member order methods properties events fields nested types dragged items filter all supported dotnet",
        ["debugger.general"] = "debugger netcoredbg stop entry log session output stdout stderr debugger messages modules threads process exceptions categories hexadecimal digit separators syntax highlight full strings locals anti debug IsDebuggerPresent CheckRemoteDebuggerPresent NtRaiseHardError CloseHandle property evaluation function calls string conversion step over properties operators ignore break instructions process memory break all async focus foreground console output MDA Just My Code system modules primary module raw structure unhandled exceptions JIT optimization hide compiler generated respect hide member attributes deprecated sort parameters locals group variables return values highlight changed public members call stack module names parameter types names values declaring type namespace return type tokens intrinsic keywords panes",
        ["baml.general"] = "baml xaml wpf decompiler resources auto decompile one attribute per line use tabs disassemble errors comments",
        ["repl.general"] = "repl c# interactive scripting font family size word wrap line numbers highlight current line tab size",
        ["bookmarks.general"] = "bookmarks bookmark syntax highlight colorize names labels markers tool window",
        ["extensions"] = "extensions loaded plugins features",
        ["mcp.general"] = "mcp model context protocol server http sse streamable enable host port log loopback",
        ["about"] = "about version runtime framework decompiler metadata profile gpl license",
    };

    private MainWindowViewModel? _vm;
    private AppSettings? _original;
    private AppSettings _working = new();
    private bool _loading = true;
    private bool _closedWithDecision;
    private int _lastThemeIndex;
    private string _currentPageKey = "";
    private bool _isFiltering;
    private readonly Dictionary<string, bool> _savedGroupExpanded = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _pageSearchText = new(StringComparer.Ordinal);
    private readonly List<string> _filteredPageKeys = new();

    private readonly ObservableCollection<SettingsCategoryNode> _categoryRoots = new();
    private readonly List<string> _pageKeys = new();
    private readonly Dictionary<string, Control> _pageControls = new();
    private readonly Dictionary<string, SettingsCategoryNode> _nodesByKey = new();

    public SettingsDialog()
    {
        InitializeComponent();
        InitializeCombos();
        BuildCategoryTree();
        BuildSearchIndex();
        DataContext = _working;
        ShowPage("environment.general");
        AddHandler(KeyDownEvent, OnDialogKeyDown, RoutingStrategies.Tunnel);
        Closing += (_, _) =>
        {
            if (!_closedWithDecision && _vm is not null && _original is not null)
            {
                DecompilerLayoutSettingsSync.Apply(_original, _vm.Workspace.Decompiler.Preferences);
                _vm.ApplySettings(_original);
                PersistLastPageKey();
            }
        };
    }

    public SettingsDialog(MainWindowViewModel vm) : this()
    {
        _vm = vm;
        _original = vm.CreateSettingsSnapshot();
        _working = _original.Clone();
        DecompilerLayoutSettingsSync.Apply(_working, vm.Workspace.Decompiler.Preferences);
        AttachWorking();

        ExtensionsList.ItemsSource = vm.Extensions.Extensions;
        ExtensionsSummaryText.Text = $"{vm.Extensions.Extensions.Count} extension(s) loaded from the built-in extension assemblies and the extensions folder.";
        var extensionDir = Path.Combine(AppContext.BaseDirectory, "extensions");
        ExtensionsDirectoryText.Text = $"Scan folders: {AppContext.BaseDirectory}, {extensionDir}, Extensions/*/ and DNSPY_EXTENSION_DIRECTORY.";
        FailedExtensionsList.ItemsSource = vm.Extensions.FailedExtensions;
        McpLogText.Text = vm.McpLogText;
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainWindowViewModel.McpLogText))
                McpLogText.Text = vm.McpLogText;
        };
        RefreshExtensionManagementRows();
        AddExtensionSettingsPages();
        DecompilerInfoText.Text = DecompilerService.Version + " · " + DecompilerService.DescribeSettings();
        AboutDecompilerText.Text = DecompilerService.Version;
        RuntimeText.Text = $".NET {Environment.Version} · {System.Runtime.InteropServices.RuntimeInformation.OSDescription}";
        ProfileText.Text = vm.Dialogs is HeadlessDialogService ? "(isolated automation profile)" : "";

        var initialPage = vm.SettingsRequestedPageKey;
        if (string.IsNullOrWhiteSpace(initialPage))
            initialPage = _working.SettingsLastPageKey;
        if (!string.IsNullOrWhiteSpace(initialPage) && _nodesByKey.ContainsKey(initialPage))
            SelectCategoryByKey(initialPage);
        else
            SelectCategoryByKey("environment.general");
    }

    /// <summary>The mutable working copy bound to the dialog controls.</summary>
    public AppSettings WorkingSettings => _working;

    /// <summary>Stable page keys in the visual tree order.</summary>
    public IReadOnlyList<string> PageKeys => _pageKeys;

    public string CurrentPageKey => _currentPageKey;

    public IReadOnlyList<SettingsCategoryNode> Categories => _categoryRoots;

    /// <summary>Page keys matching the current search query (all pages when the query is empty).</summary>
    public IReadOnlyList<string> FilteredPageKeys => _filteredPageKeys;

    public string SearchQuery => SearchBox.Text ?? "";

    public bool IsSearchEmptyStateVisible => SearchEmptyState.IsVisible;

    /// <summary>Sets the Options search query and filters/highlights the category tree.</summary>
    public void SetSearchQuery(string? query)
    {
        var text = query ?? "";
        if (SearchBox.Text != text)
            SearchBox.Text = text;
        ApplySearch(text);
    }

    /// <summary>Focuses and selects the search box (Ctrl+F / Ctrl+E).</summary>
    public void FocusSearch()
    {
        SearchBox.Focus();
        SearchBox.SelectAll();
    }

    private void OnDialogKeyDown(object? sender, KeyEventArgs e)
    {
        var ctrl = (e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Meta)) != 0;
        if (ctrl && !e.KeyModifiers.HasFlag(KeyModifiers.Shift) && !e.KeyModifiers.HasFlag(KeyModifiers.Alt) &&
            (e.Key == Key.F || e.Key == Key.E))
        {
            FocusSearch();
            e.Handled = true;
        }
    }

    private void InitializeCombos()
    {
        foreach (var theme in ThemeManager.All)
            ThemeCombo.Items.Add(theme.DisplayName);
        foreach (var preset in FontFamilyPresets)
        {
            EditorFontFamilyPresetCombo.Items.Add(preset);
            OutputFontFamilyPresetCombo.Items.Add(preset);
        }
        foreach (var size in FontSizes)
        {
            var text = size.ToString("0.#", CultureInfo.InvariantCulture);
            FontSizeCombo.Items.Add(text);
            OutputFontSizeCombo.Items.Add(text);
            ReplFontSizeCombo.Items.Add(text);
        }
    }

    private void BuildCategoryTree()
    {
        void RegisterPage(SettingsCategoryNode parent, string title, string key, Control control)
        {
            var node = new SettingsCategoryNode { Title = title, PageKey = key };
            parent.Children.Add(node);
            _nodesByKey[key] = node;
            _pageKeys.Add(key);
            _pageControls[key] = control;
        }

        SettingsCategoryNode Group(string title)
        {
            var node = new SettingsCategoryNode { Title = title };
            _categoryRoots.Add(node);
            return node;
        }

        var env = Group("Environment");
        RegisterPage(env, "General", "environment.general", PageEnvironmentGeneral);
        RegisterPage(env, "Fonts", "environment.fonts", PageEnvironmentFonts);

        var dec = Group("Decompiler");
        RegisterPage(dec, "C#", "decompiler.csharp", PageDecompilerCSharp);
        RegisterPage(dec, "IL", "decompiler.il", PageDecompilerIL);

        var compiler = Group("Compiler");
        RegisterPage(compiler, "Auto Compile", "compiler.autocompile", PageCompilerAutoCompile);
        RegisterPage(compiler, "C#", "compiler.csharp", PageCompilerCSharp);

        var editor = Group("Code Editor");
        RegisterPage(editor, "General", "codeeditor.general", PageCodeEditorGeneral);
        RegisterPage(editor, "Tabs", "codeeditor.tabs", PageCodeEditorTabs);
        RegisterPage(editor, "Advanced", "codeeditor.advanced", PageCodeEditorAdvanced);

        var viewer = Group("Text Viewer");
        RegisterPage(viewer, "General", "textviewer.general", PageTextViewerGeneral);
        RegisterPage(viewer, "Tabs", "textviewer.tabs", PageTextViewerTabs);
        RegisterPage(viewer, "Advanced", "textviewer.advanced", PageTextViewerAdvanced);

        var output = Group("Output Window");
        RegisterPage(output, "General", "output.general", PageOutputWindow);

        var explorer = Group("Assembly Explorer");
        RegisterPage(explorer, "General", "assemblerexplorer.general", PageAssemblyExplorer);

        var debugger = Group("Debugger");
        RegisterPage(debugger, "General", "debugger.general", PageDebugger);

        var baml = Group("BAML Decompiler");
        RegisterPage(baml, "General", "baml.general", PageBamlDecompiler);

        var repl = Group("REPL");
        RegisterPage(repl, "General", "repl.general", PageRepl);

        var bookmarks = Group("Bookmarks");
        RegisterPage(bookmarks, "General", "bookmarks.general", PageBookmarks);

        _categoryRoots.Add(new SettingsCategoryNode { Title = "Extensions", PageKey = "extensions" });
        _nodesByKey["extensions"] = _categoryRoots[^1];
        _pageKeys.Add("extensions");
        _pageControls["extensions"] = PageExtensions;

        var mcp = Group("MCP Server");
        RegisterPage(mcp, "General", "mcp.general", PageMcp);

        _categoryRoots.Add(new SettingsCategoryNode { Title = "About", PageKey = "about" });
        _nodesByKey["about"] = _categoryRoots[^1];
        _pageKeys.Add("about");
        _pageControls["about"] = PageAbout;

        CategoryTree.ItemsSource = _categoryRoots;
        _filteredPageKeys.AddRange(_pageKeys);
    }

    private void BuildSearchIndex()
    {
        var groupTitles = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var root in _categoryRoots)
        {
            foreach (var child in root.Children)
            {
                if (child.PageKey is { } key)
                    groupTitles[key] = root.Title;
            }
            if (root.PageKey is { } rootKey)
                groupTitles[rootKey] = "";
        }

        foreach (var key in _pageKeys)
        {
            var text = new System.Text.StringBuilder();
            var title = _nodesByKey.TryGetValue(key, out var node) ? node.Title : key;
            text.Append(key).Append(' ').Append(title).Append(' ');
            if (groupTitles.TryGetValue(key, out var group) && !string.IsNullOrEmpty(group))
                text.Append(group).Append(' ');
            if (PageSearchKeywords.TryGetValue(key, out var keywords))
                text.Append(keywords).Append(' ');
            if (_pageControls.TryGetValue(key, out var control))
            {
                try
                {
                    foreach (var descendant in control.GetLogicalDescendants())
                    {
                        switch (descendant)
                        {
                            case TextBlock tb when !string.IsNullOrWhiteSpace(tb.Text):
                                text.Append(tb.Text).Append(' ');
                                break;
                            case CheckBox cb when cb.Content is string s && !string.IsNullOrWhiteSpace(s):
                                text.Append(s).Append(' ');
                                break;
                            case Button b when b.Content is string bs && !string.IsNullOrWhiteSpace(bs):
                                text.Append(bs).Append(' ');
                                break;
                            case TextBox box when !string.IsNullOrWhiteSpace(box.PlaceholderText):
                                text.Append(box.PlaceholderText).Append(' ');
                                break;
                            case ComboBox combo:
                                foreach (var item in combo.Items)
                                {
                                    if (item is ComboBoxItem ci && ci.Content is string cs && !string.IsNullOrWhiteSpace(cs))
                                        text.Append(cs).Append(' ');
                                    else if (item is string itemText && !string.IsNullOrWhiteSpace(itemText))
                                        text.Append(itemText).Append(' ');
                                }
                                break;
                        }
                    }
                }
                catch
                {
                    // Best-effort indexing; explicit keywords still make the page searchable.
                }
            }
            _pageSearchText[key] = text.ToString();
        }
    }

    private void AttachWorking()
    {
        _loading = true;
        DataContext = null;
        DataContext = _working;
        LoadControlsFromWorking();
        _loading = false;
        UpdateDependentStates();
    }

    private void LoadControlsFromWorking()
    {
        var themes = ThemeManager.All.ToList();
        var themeIndex = themes.FindIndex(t => string.Equals(t.Kind.ToString(), _working.Theme, StringComparison.OrdinalIgnoreCase));
        if (themeIndex < 0)
            themeIndex = 0;
        _lastThemeIndex = themeIndex;
        ThemeCombo.SelectedIndex = themeIndex;

        LanguageCombo.SelectedIndex = AppSettings.LanguageIndexFromSetting(_working.Language);
        EditorFontFamilyBox.Text = _working.EditorFontFamily;
        OutputFontFamilyBox.Text = _working.OutputFontFamily;
        var presetIndex = Array.FindIndex(FontFamilyPresets, p => string.Equals(p, _working.EditorFontFamily, StringComparison.OrdinalIgnoreCase));
        EditorFontFamilyPresetCombo.SelectedIndex = presetIndex;
        var outputPresetIndex = Array.FindIndex(FontFamilyPresets, p => string.Equals(p, _working.OutputFontFamily, StringComparison.OrdinalIgnoreCase));
        OutputFontFamilyPresetCombo.SelectedIndex = outputPresetIndex;
        FontSizeCombo.SelectedIndex = FindFontSizeIndex(_working.FontSize);
        OutputFontSizeCombo.SelectedIndex = FindFontSizeIndex(_working.OutputFontSize);
        ReplFontSizeCombo.SelectedIndex = FindFontSizeIndex(_working.ReplFontSize);
        FontSizeBox.Value = (decimal)_working.FontSize;
        OutputFontSizeBox.Value = (decimal)_working.OutputFontSize;
        ReplFontSizeBox.Value = (decimal)_working.ReplFontSize;

        var langIndex = Array.FindIndex(CompilerLanguageValues, v => string.Equals(v, _working.CSharpCompilerLanguageVersion, StringComparison.OrdinalIgnoreCase));
        CompilerLanguageCombo.SelectedIndex = langIndex >= 0 ? langIndex : 0;
        var nullableIndex = Array.FindIndex(NullableContextValues, v => string.Equals(v, _working.CSharpCompilerNullableContext, StringComparison.OrdinalIgnoreCase));
        CompilerNullableCombo.SelectedIndex = nullableIndex >= 0 ? nullableIndex : NullableContextValues.Length - 1;

        UpdateDependentStates();
    }

    private void UpdateDependentStates()
    {
        if (_loading)
            return;
        RestoreTabsCheckBox.IsEnabled = RestoreAssembliesCheckBox.IsChecked == true;
        var jmc = DebuggerJmcCheckBox.IsChecked == true;
        DebuggerStepOverSystemCheckBox.IsEnabled = jmc;
        DebuggerOnlyPrimaryCheckBox.IsEnabled = jmc;
        DebuggerStringConversionCheckBox.IsEnabled = false;
    }

    private static int FindFontSizeIndex(double size)
    {
        var exact = Array.FindIndex(FontSizes, s => Math.Abs(s - size) < 0.01);
        if (exact >= 0)
            return exact;
        var best = 0;
        var bestDelta = double.MaxValue;
        for (int i = 0; i < FontSizes.Length; i++)
        {
            var delta = Math.Abs(FontSizes[i] - size);
            if (delta < bestDelta)
            {
                bestDelta = delta;
                best = i;
            }
        }
        return best;
    }

    /// <summary>
    /// Legacy automation-compatible selector: 0 Environment > General (Appearance),
    /// 1 Code Editor > General (Editor), 2 Decompiler > C#, 3 Extensions, 4 About.
    /// Use <see cref="SelectCategoryByKey"/> or <see cref="SelectPageIndex"/> for all pages.
    /// </summary>
    public void SelectCategory(int index)
    {
        var key = index switch
        {
            0 => "environment.general",
            1 => "codeeditor.general",
            2 => "decompiler.csharp",
            3 => "extensions",
            4 => "about",
            _ => null,
        };
        if (key is not null)
            SelectCategoryByKey(key);
    }

    /// <summary>Selects a page by its stable key (see <see cref="PageKeys"/>).</summary>
    public bool SelectCategoryByKey(string key)
    {
        if (string.IsNullOrEmpty(key) || !_nodesByKey.TryGetValue(key, out var node))
            return false;
        ExpandParents(node);
        CategoryTree.SelectedItem = node;
        ShowPage(key);
        return true;
    }

    /// <summary>Selects a page by its zero-based index in <see cref="PageKeys"/>.</summary>
    public bool SelectPageIndex(int index)
    {
        if (index < 0 || index >= _pageKeys.Count)
            return false;
        return SelectCategoryByKey(_pageKeys[index]);
    }

    /// <summary>Selects a page by key or by its displayed leaf title (for example "environment.fonts" or "Fonts").</summary>
    public bool SelectCategoryByTitle(string titleOrKey)
    {
        if (string.IsNullOrWhiteSpace(titleOrKey))
            return false;
        if (SelectCategoryByKey(titleOrKey))
            return true;
        foreach (var pair in _nodesByKey)
        {
            if (string.Equals(pair.Value.Title, titleOrKey, StringComparison.OrdinalIgnoreCase))
                return SelectCategoryByKey(pair.Key);
        }
        return false;
    }

    private void ExpandParents(SettingsCategoryNode target)
    {
        foreach (var root in _categoryRoots)
        {
            root.IsExpanded = true;
            if (ExpandParentsCore(root, target))
                return;
        }
    }

    private static bool ExpandParentsCore(SettingsCategoryNode node, SettingsCategoryNode target)
    {
        if (ReferenceEquals(node, target))
            return true;
        foreach (var child in node.Children)
        {
            if (ExpandParentsCore(child, target))
            {
                node.IsExpanded = true;
                return true;
            }
        }
        return false;
    }

    private void ShowPage(string key)
    {
        if (!_pageControls.ContainsKey(key))
            return;
        foreach (var pair in _pageControls)
            pair.Value.IsVisible = pair.Key == key;
        _currentPageKey = key;
    }

    private void CategoryTree_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (CategoryTree.SelectedItem is SettingsCategoryNode { PageKey: { } key })
            ShowPage(key);
    }

    // ---------------------------------------------------------------------
    // Search / filtering
    // ---------------------------------------------------------------------

    private void SearchBox_TextChanged(object? sender, TextChangedEventArgs e)
    {
        ApplySearch(SearchBox.Text);
    }

    private void ApplySearch(string? rawQuery)
    {
        if (_pageKeys.Count == 0)
            return;
        var query = (rawQuery ?? "").Trim();
        if (query.Length == 0)
        {
            _isFiltering = false;
            SearchEmptyState.IsVisible = false;
            CategoryTree.IsVisible = true;
            foreach (var node in _nodesByKey.Values)
            {
                node.IsVisible = true;
                node.IsSearchMatch = false;
                node.SearchQuery = "";
            }
            foreach (var root in _categoryRoots)
            {
                root.IsVisible = true;
                root.IsSearchMatch = false;
                root.SearchQuery = "";
                if (nodeHasPageKey(root) && root.PageKey is not null)
                {
                    // Top-level pages (Extensions/About) keep their saved expansion state.
                }
                if (_savedGroupExpanded.TryGetValue(GroupKey(root), out var wasExpanded) && root.IsGroup)
                    root.IsExpanded = wasExpanded;
                foreach (var child in root.Children)
                    child.SearchQuery = "";
            }
            _savedGroupExpanded.Clear();
            _filteredPageKeys.Clear();
            _filteredPageKeys.AddRange(_pageKeys);
            return;
        }

        if (!_isFiltering)
        {
            _savedGroupExpanded.Clear();
            foreach (var root in _categoryRoots)
            {
                _savedGroupExpanded[GroupKey(root)] = root.IsExpanded;
                foreach (var child in root.Children)
                    _savedGroupExpanded[GroupKey(child)] = child.IsExpanded;
            }
        }
        _isFiltering = true;

        var terms = query.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var matchingKeys = new List<string>();
        foreach (var key in _pageKeys)
        {
            var text = _pageSearchText.TryGetValue(key, out var indexed) ? indexed : key;
            bool match = true;
            foreach (var term in terms)
            {
                if (text.IndexOf(term, StringComparison.OrdinalIgnoreCase) < 0)
                {
                    match = false;
                    break;
                }
            }
            if (match)
                matchingKeys.Add(key);
            if (_nodesByKey.TryGetValue(key, out var node))
            {
                node.IsVisible = match;
                node.IsSearchMatch = match;
                node.SearchQuery = query;
            }
        }
        var matchingSet = new HashSet<string>(matchingKeys, StringComparer.Ordinal);
        foreach (var root in _categoryRoots)
        {
            bool anyVisible = false;
            foreach (var child in root.Children)
            {
                bool visible = child.PageKey is { } key && matchingSet.Contains(key);
                child.IsVisible = visible;
                child.IsSearchMatch = visible;
                child.SearchQuery = query;
                // Nested child pages (future grouping) propagate visibility the same way.
                if (PropagateVisibility(child, matchingSet, query))
                    anyVisible = true;
                if (visible || child.Children.Count > 0 && ChildHasVisiblePage(child))
                    anyVisible = true;
            }
            bool rootVisible = root.PageKey is { } rootKey
                ? matchingSet.Contains(rootKey)
                : anyVisible;
            root.IsVisible = rootVisible;
            root.IsSearchMatch = rootVisible;
            root.SearchQuery = query;
            if (root.IsGroup)
                root.IsExpanded = rootVisible;
        }

        _filteredPageKeys.Clear();
        _filteredPageKeys.AddRange(matchingKeys);
        var empty = matchingKeys.Count == 0;
        SearchEmptyState.IsVisible = empty;
        CategoryTree.IsVisible = !empty;
        if (!empty && _pageControls.ContainsKey(_currentPageKey) && !matchingSet.Contains(_currentPageKey))
        {
            var firstKey = matchingKeys[0];
            if (_nodesByKey.TryGetValue(firstKey, out var firstNode))
            {
                CategoryTree.SelectedItem = firstNode;
                ShowPage(firstKey);
            }
        }
    }

    private static string GroupKey(SettingsCategoryNode node) => node.PageKey ?? "group:" + node.Title;

    private static bool nodeHasPageKey(SettingsCategoryNode node) => node.PageKey is not null;

    private static bool PropagateVisibility(SettingsCategoryNode node, HashSet<string> matchingSet, string query)
    {
        bool any = false;
        foreach (var child in node.Children)
        {
            bool visible = child.PageKey is { } key && matchingSet.Contains(key) ||
                           PropagateVisibility(child, matchingSet, query);
            child.IsVisible = visible;
            child.IsSearchMatch = visible;
            child.SearchQuery = query;
            any |= visible;
        }
        if (any)
            node.IsExpanded = true;
        return any;
    }

    private static bool ChildHasVisiblePage(SettingsCategoryNode node)
    {
        foreach (var child in node.Children)
        {
            if (child.IsVisible || ChildHasVisiblePage(child))
                return true;
        }
        return false;
    }

    // ---------------------------------------------------------------------
    // Combo / checkbox handlers
    // ---------------------------------------------------------------------

    private void ThemeCombo_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_loading || ThemeCombo.SelectedIndex < 0 || ThemeCombo.SelectedIndex >= ThemeManager.All.Count)
            return;
        _lastThemeIndex = ThemeCombo.SelectedIndex;
        _working.Theme = ThemeManager.All[_lastThemeIndex].Kind.ToString();
        ThemeManager.Apply(ThemeManager.All[_lastThemeIndex].Kind);
    }

    private void LanguageCombo_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_loading || LanguageCombo.SelectedIndex < 0)
            return;
        _working.Language = LanguageCombo.SelectedIndex switch
        {
            1 => "IL",
            2 => "VisualBasic",
            3 => "Mixed",
            _ => "CSharp",
        };
    }

    private void FontCategoryCombo_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (TextEditorFontPanel is null || OutputFontPanel is null)
            return;
        var outputSelected = FontCategoryCombo.SelectedIndex == 1;
        TextEditorFontPanel.IsVisible = !outputSelected;
        OutputFontPanel.IsVisible = outputSelected;
    }

    private void EditorFontFamilyPreset_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_loading || EditorFontFamilyPresetCombo.SelectedIndex < 0)
            return;
        var family = FontFamilyPresets[Math.Clamp(EditorFontFamilyPresetCombo.SelectedIndex, 0, FontFamilyPresets.Length - 1)];
        _working.EditorFontFamily = family;
        EditorFontFamilyBox.Text = family;
    }

    private void OutputFontFamilyPreset_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_loading || OutputFontFamilyPresetCombo.SelectedIndex < 0)
            return;
        var family = FontFamilyPresets[Math.Clamp(OutputFontFamilyPresetCombo.SelectedIndex, 0, FontFamilyPresets.Length - 1)];
        _working.OutputFontFamily = family;
        OutputFontFamilyBox.Text = family;
    }

    private void FontSizeCombo_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_loading || FontSizeCombo.SelectedIndex < 0)
            return;
        _working.FontSize = FontSizes[Math.Clamp(FontSizeCombo.SelectedIndex, 0, FontSizes.Length - 1)];
        FontSizeBox.Value = (decimal)_working.FontSize;
    }

    private void OutputFontSizeCombo_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_loading || OutputFontSizeCombo.SelectedIndex < 0)
            return;
        _working.OutputFontSize = FontSizes[Math.Clamp(OutputFontSizeCombo.SelectedIndex, 0, FontSizes.Length - 1)];
        OutputFontSizeBox.Value = (decimal)_working.OutputFontSize;
    }

    private void ReplFontSizeCombo_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_loading || ReplFontSizeCombo.SelectedIndex < 0)
            return;
        _working.ReplFontSize = FontSizes[Math.Clamp(ReplFontSizeCombo.SelectedIndex, 0, FontSizes.Length - 1)];
        ReplFontSizeBox.Value = (decimal)_working.ReplFontSize;
    }

    private void CompilerLanguageCombo_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_loading || CompilerLanguageCombo.SelectedIndex < 0)
            return;
        _working.CSharpCompilerLanguageVersion = CompilerLanguageValues[Math.Clamp(CompilerLanguageCombo.SelectedIndex, 0, CompilerLanguageValues.Length - 1)];
    }

    private void CompilerNullableCombo_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_loading || CompilerNullableCombo.SelectedIndex < 0)
            return;
        _working.CSharpCompilerNullableContext = NullableContextValues[Math.Clamp(CompilerNullableCombo.SelectedIndex, 0, NullableContextValues.Length - 1)];
    }

    private void RestoreAssemblies_Changed(object? sender, RoutedEventArgs e)
    {
        if (!_loading)
            UpdateDependentStates();
    }

    private void DebuggerJmc_Changed(object? sender, RoutedEventArgs e)
    {
        if (!_loading)
            UpdateDependentStates();
    }

    private void DebuggerPropertyEval_Changed(object? sender, RoutedEventArgs e)
    {
        if (!_loading)
            UpdateDependentStates();
    }

    private void ResetDefaults_Click(object? sender, RoutedEventArgs e)
    {
        _working = new AppSettings();
        _working.Normalize();
        AttachWorking();
        ThemeManager.Apply(ThemeKind.Dark);
    }

    private void PersistLastPageKey()
    {
        if (_vm is null)
            return;
        _vm.Settings.SettingsLastPageKey = _currentPageKey;
        _vm.SaveSettings();
    }

    /// <summary>Applies the working settings (same as pressing OK) and closes with true.</summary>
    public bool SaveSettings()
    {
        if (_vm is null)
        {
            _closedWithDecision = true;
            Close();
            return false;
        }
        var working = _working.Clone();
        working.SettingsLastPageKey = _currentPageKey;
        working.Normalize();
        var disabledChanged = !(working.DisabledExtensions ?? new List<string>())
            .OrderBy(x => x, StringComparer.OrdinalIgnoreCase)
            .SequenceEqual((_original?.DisabledExtensions ?? new List<string>())
                .OrderBy(x => x, StringComparer.OrdinalIgnoreCase));
        foreach (var provider in _vm.Extensions.SettingsPages)
        {
            try { provider.Save(); } catch { }
        }
        _closedWithDecision = true;
        DecompilerLayoutSettingsSync.Apply(working, _vm.Workspace.Decompiler.Preferences);
        _vm.ApplySettings(working);
        _vm.SaveSettings();
        if (disabledChanged)
        {
            try { _vm.Extensions.Discover(); } catch { }
        }
        Close(true);
        return true;
    }

    private void Save_Click(object? sender, RoutedEventArgs e) => SaveSettings();

    private void Cancel_Click(object? sender, RoutedEventArgs e)
    {
        _closedWithDecision = true;
        if (_vm is not null && _original is not null)
        {
            DecompilerLayoutSettingsSync.Apply(_original, _vm.Workspace.Decompiler.Preferences);
            _vm.ApplySettings(_original);
            PersistLastPageKey();
        }
        Close(false);
    }

    private void RefreshExtensionManagementRows()
    {
        if (_vm is null || ExtensionRowsPanel is null)
            return;
        ExtensionRowsPanel.Children.Clear();
        var disabled = _working.DisabledExtensions ?? new List<string>();
        foreach (var info in _vm.Extensions.Extensions.OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase))
        {
            var id = info.Id;
            var panel = new StackPanel { Spacing = 2 };
            var check = new CheckBox
            {
                Content = $"{info.Name}  v{info.Version}  [{info.Id}]",
                IsChecked = !disabled.Contains(id, StringComparer.OrdinalIgnoreCase),
            };
            check.IsCheckedChanged += (_, _) =>
            {
                var list = _working.DisabledExtensions ??= new List<string>();
                list.RemoveAll(x => string.Equals(x, id, StringComparison.OrdinalIgnoreCase));
                if (check.IsChecked != true)
                    list.Add(id);
            };
            panel.Children.Add(check);
            if (!string.IsNullOrEmpty(info.AssemblyPath))
                panel.Children.Add(new TextBlock
                {
                    Text = info.AssemblyPath,
                    FontSize = 10.5,
                    Foreground = ResourceBrush("TextMutedBrush") ?? Brushes.Gray,
                    TextWrapping = TextWrapping.Wrap,
                });
            if (!string.IsNullOrEmpty(info.Error))
                panel.Children.Add(new TextBlock
                {
                    Text = info.Error,
                    FontSize = 11,
                    Foreground = ResourceBrush("ErrorBrush") ?? Brushes.Red,
                    TextWrapping = TextWrapping.Wrap,
                });
            ExtensionRowsPanel.Children.Add(new Border
            {
                BorderBrush = ResourceBrush("BorderBrushX") ?? Brushes.DimGray,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(3),
                Padding = new Thickness(8, 5),
                Child = panel,
            });
        }
        var failed = _vm.Extensions.FailedExtensions;
        FailedExtensionsHeader.IsVisible = failed.Count > 0;
        FailedExtensionsList.ItemsSource = failed.ToList();
        ExtensionsSummaryText.Text = $"{_vm.Extensions.Extensions.Count} extension(s) ({_vm.Extensions.Extensions.Count(e => e.Enabled)} enabled, {_vm.Extensions.Extensions.Count(e => !e.Enabled)} disabled), {failed.Count} failed.";
        ExtensionsList.ItemsSource = _vm.Extensions.Extensions;
    }

    private void ReloadExtensions_Click(object? sender, RoutedEventArgs e)
    {
        if (_vm is null)
            return;
        _vm.Settings.DisabledExtensions = (_working.DisabledExtensions ?? new List<string>()).ToList();
        try { _vm.Extensions.Discover(); } catch { }
        RefreshExtensionManagementRows();
    }

    private void OpenExtensionsFolder_Click(object? sender, RoutedEventArgs e)
    {
        var dir = Path.Combine(AppContext.BaseDirectory, "extensions");
        if (!Directory.Exists(dir))
            Directory.CreateDirectory(dir);
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = dir,
                UseShellExecute = true,
            });
        }
        catch
        {
            // Headless environments have no shell; the path is displayed in the page.
        }
        ExtensionsDirectoryText.Text = $"Extension folder: {dir}";
    }

    private void CopyExtensionsLog_Click(object? sender, RoutedEventArgs e)
    {
        if (_vm is null)
            return;
        var text = _vm.Extensions.FormatSummary();
        if (_vm.Extensions.FailedExtensions.Count > 0)
        {
            text += "\n\nFailed extensions:\n";
            foreach (var failed in _vm.Extensions.FailedExtensions)
                text += $"--- {failed.DisplayText}\n{failed.ExceptionText}\n";
        }
        _ = _vm.CopyTextToClipboardAsync(text);
    }

    private void AddExtensionSettingsPages()
    {
        if (_vm is null || _vm.Extensions.SettingsPages.Count == 0)
            return;
        SettingsCategoryNode? group = null;
        foreach (var provider in _vm.Extensions.SettingsPages)
        {
            try
            {
                provider.Load();
                object? viewObject = provider.CreateView();
                Control view = BuildExtensionSettingsView(provider, viewObject);
                var scroll = new ScrollViewer { IsVisible = false, VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto };
                scroll.Content = view;
                if (PageExtensions.Parent is Panel pagesPanel)
                    pagesPanel.Children.Add(scroll);
                string key = "extensionpage." + provider.Id;
                if (group is null)
                {
                    group = new SettingsCategoryNode { Title = provider.Category.Length > 0 ? provider.Category : "Extension Settings" };
                    _categoryRoots.Add(group);
                }
                var node = new SettingsCategoryNode { Title = provider.Title, PageKey = key };
                group.Children.Add(node);
                _nodesByKey[key] = node;
                _pageKeys.Add(key);
                _pageControls[key] = scroll;
                _filteredPageKeys.Add(key);
                _pageSearchText[key] = string.Join(" ", provider.Id, provider.Title, provider.Category, provider.Description, provider.SearchKeywords);
            }
            catch
            {
                // A broken extension settings page must not break the Options dialog.
            }
        }
        if (group is not null)
        {
            CategoryTree.ItemsSource = null;
            CategoryTree.ItemsSource = _categoryRoots;
        }
    }

    private static Control BuildExtensionSettingsView(IAppSettingsPageProvider provider, object? viewObject)
    {
        if (viewObject is Control existingControl)
            return existingControl;
        var panel = new StackPanel { Spacing = 8, MaxWidth = 660, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left };
        panel.Children.Add(new TextBlock { Text = provider.Title, FontSize = 18, FontWeight = FontWeight.SemiBold });
        if (viewObject is null)
        {
            panel.Children.Add(new TextBlock { Text = "This extension settings page has no editable UI object.", Foreground = Brushes.Gray });
            return panel;
        }
        foreach (var property in viewObject.GetType().GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance))
        {
            if (!property.CanRead || property.CanWrite || property.GetIndexParameters().Length > 0)
                continue;
            if (property.PropertyType == typeof(bool))
            {
                var check = new CheckBox { Content = SplitWords(property.Name), IsChecked = property.GetValue(viewObject) is true };
                var captured = property;
                check.IsCheckedChanged += (_, _) => captured.SetValue(viewObject, check.IsChecked == true);
                panel.Children.Add(check);
            }
            else if (property.PropertyType == typeof(string))
            {
                panel.Children.Add(new TextBlock { Text = SplitWords(property.Name), FontSize = 11.5 });
                var textBox = new TextBox { Text = property.GetValue(viewObject) as string ?? "" };
                var captured = property;
                textBox.TextChanged += (_, _) => captured.SetValue(viewObject, textBox.Text ?? "");
                panel.Children.Add(textBox);
            }
        }
        return panel;
    }

    private static IBrush? ResourceBrush(string key)
    {
        try
        {
            if (Application.Current is not null && Application.Current.TryFindResource(key, out var value) && value is IBrush brush)
                return brush;
        }
        catch { }
        return null;
    }

    private static string SplitWords(string name)
    {
        var sb = new System.Text.StringBuilder();
        for (int i = 0; i < name.Length; i++)
        {
            if (i > 0 && char.IsUpper(name[i]) && !char.IsUpper(name[i - 1]))
                sb.Append(' ');
            sb.Append(name[i]);
        }
        return sb.ToString();
    }
}
