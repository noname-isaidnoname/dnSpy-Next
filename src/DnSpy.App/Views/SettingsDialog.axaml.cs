using System.Collections.ObjectModel;
using System.Globalization;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DnSpy.App.Controls;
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
        ["bookmarks.general"] = "bookmarks bookmark syntax highlight colorize names labels markers tool window show tokens module names parameter types names declaring return namespaces intrinsic keywords",
        ["hexeditor.default"] = "hex editor general bytes per row offset values ascii encoding group size lower case hex highlight current line value active column structure mouse colorization font family size offset format value format",
        ["hexeditor.scrollbars"] = "hex editor scroll bars horizontal vertical",
        ["hexeditor.advanced"] = "hex editor advanced column lines separators margin glyph zoom mouse wheel vertical pixels",
        ["hexeditor.memory"] = "hex editor debugger memory bytes per row ascii lowercase font",
        ["backgroundimage.general"] = "background image path opacity stretch uniform fill none text viewer",
        ["disassembler.general"] = "disassembler x86 masm nasm gas syntax style display options",
        ["codeeditor.csharp.general"] = "code editor csharp general line numbers word wrap highlight current line hyperlinks",
        ["codeeditor.csharp.scrollbars"] = "code editor csharp scroll bars scrollbars",
        ["codeeditor.csharp.tabs"] = "code editor csharp tabs tab size indentation convert spaces",
        ["codeeditor.csharp.advanced"] = "code editor csharp advanced show spaces tabs end of line eol scroll below document",
        ["codeeditor.visualbasic.general"] = "code editor visual basic vb general",
        ["codeeditor.visualbasic.scrollbars"] = "code editor visual basic vb scroll bars",
        ["codeeditor.visualbasic.tabs"] = "code editor visual basic vb tabs",
        ["codeeditor.visualbasic.advanced"] = "code editor visual basic vb advanced",
        ["textviewer.scrollbars"] = "text viewer scroll bars scrollbars",
        ["repl.csharp"] = "repl csharp interactive font family size word wrap line numbers highlight current line tab size indentation convert spaces mouse wheel zoom",
        ["repl.visualbasic"] = "repl visual basic vb interactive",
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
    private readonly List<ExtensionPageBinding> _extensionPageBindings = new();
    private readonly Dictionary<TextBlock, string> _highlightedPageTextBlocks = new();
    private ComboBox? _systemFontCombo;
    private TextBlock? _disassemblerPreviewText;
    private ComboBox? _disassemblerSyntaxCombo;
    private CheckBox? _monospacedOnlyCheck;
    private bool _updatingSystemFonts;

    private sealed class ExtensionPageBinding
    {
        public required IAppSettingsPageProvider Provider { get; init; }
        public object? View { get; init; }
    }

    public SettingsDialog()
    {
        Localization.EnsureResources();
        InitializeComponent();
        ApplyLocalization();
        InitializeCombos();
        BuildCategoryTree();
        BuildSearchIndex();
        RefreshSystemFonts();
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
        AddExtensionSettingsPages(vm);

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
        ProfileText.Text = vm.SettingsService.ProfileDirectory;

        var initialPage = vm.SettingsRequestedPageKey;
        if (string.IsNullOrWhiteSpace(initialPage))
            initialPage = _working.SettingsLastPageKey;
        if (!string.IsNullOrWhiteSpace(initialPage) && _nodesByKey.ContainsKey(initialPage))
            SelectCategoryByKey(initialPage);
        else
            SelectCategoryByKey("environment.general");
    }

    private void ApplyLocalization()
    {
        Localization.EnsureResources();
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

    /// <summary>Returns the indexed search text for a page (key, title, keywords, control labels).</summary>
    public string GetSearchStrings(string pageKey)
    {
        if (string.IsNullOrWhiteSpace(pageKey))
            return "";
        return _pageSearchText.TryGetValue(pageKey, out var text) ? text : "";
    }

    /// <summary>Search strings for every page key.</summary>
    public IReadOnlyDictionary<string, string> GetAllSearchStrings() => _pageSearchText;

    private void AddExtensionSettingsPages(MainWindowViewModel vm)
    {
        if (vm.Extensions.SettingsPages.Count == 0)
            return;
        var host = PageEnvironmentGeneral.Parent as Grid;
        var extensionsNode = _nodesByKey.TryGetValue("extensions", out var existingNode) ? existingNode : null;
        foreach (var provider in vm.Extensions.SettingsPages)
        {
            try
            {
                provider.Load();
                var view = provider.CreateView();
                var key = "extension." + new string(provider.Id.Select(c => char.IsLetterOrDigit(c) ? char.ToLowerInvariant(c) : '.').ToArray()).Trim('.');
                if (string.IsNullOrWhiteSpace(key) || key == "extension." || _pageControls.ContainsKey(key))
                    key = "extension.page." + (_pageKeys.Count + 1);
                var control = BuildExtensionPageControl(provider, view);
                control.IsVisible = false;
                host?.Children.Add(control);
                var node = new SettingsCategoryNode { Title = provider.Title, PageKey = key, IconHint = "AddReference" };
                extensionsNode?.Children.Add(node);
                if (extensionsNode is null)
                {
                    var group = new SettingsCategoryNode { Title = string.IsNullOrWhiteSpace(provider.Category) ? "Extensions" : provider.Category, IconHint = "AddReference" };
                    group.Children.Add(node);
                    _categoryRoots.Add(group);
                }
                _nodesByKey[key] = node;
                _pageKeys.Add(key);
                _pageControls[key] = control;
                _extensionPageBindings.Add(new ExtensionPageBinding { Provider = provider, View = view });
            }
            catch (Exception ex)
            {
                _vm?.Output.Add($"Settings page '{provider.Title}' failed to load: {ex.Message}", OutputLevel.Warning, "Extensions");
            }
        }
        if (_extensionPageBindings.Count > 0)
        {
            BuildSearchIndex();
            _filteredPageKeys.Clear();
            _filteredPageKeys.AddRange(_pageKeys);
            CategoryTree.ItemsSource = null;
            CategoryTree.ItemsSource = _categoryRoots;
        }
    }

    private Control BuildExtensionPageControl(IAppSettingsPageProvider provider, object? view)
    {
        if (view is Control existing)
            return existing;
        var panel = new StackPanel();
        panel.Children.Add(new TextBlock { Text = provider.Title, FontSize = 20, FontWeight = FontWeight.SemiBold });
        var description = string.IsNullOrWhiteSpace(provider.Description)
            ? "Settings contributed by an extension."
            : provider.Description;
        panel.Children.Add(new TextBlock { Text = description, TextWrapping = TextWrapping.Wrap, Foreground = new SolidColorBrush(ThemeManager.Current.TextSecondary), FontSize = 12 });
        if (view is not null)
        {
            foreach (var property in view.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                if (!property.CanRead || !property.CanWrite || property.GetIndexParameters().Length > 0)
                    continue;
                if (property.DeclaringType == typeof(object))
                    continue;
                var type = property.PropertyType;
                var label = new TextBlock { Text = property.Name, Width = 190, VerticalAlignment = VerticalAlignment.Center, FontSize = 12 };
                Control editor;
                if (type == typeof(bool))
                {
                    var cb = new CheckBox { MinHeight = 24 };
                    cb.Bind(ToggleButton.IsCheckedProperty, new Binding(property.Name) { Source = view, Mode = BindingMode.TwoWay });
                    editor = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
                    ((StackPanel)editor).Children.Add(label);
                    ((StackPanel)editor).Children.Add(cb);
                }
                else if (type == typeof(string))
                {
                    var tb = new TextBox { Width = 360, MinHeight = 28 };
                    tb.Bind(TextBox.TextProperty, new Binding(property.Name) { Source = view, Mode = BindingMode.TwoWay });
                    var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
                    row.Children.Add(label);
                    row.Children.Add(tb);
                    editor = row;
                }
                else if (type == typeof(int) || type == typeof(long) || type == typeof(double) || type == typeof(float) || type == typeof(decimal))
                {
                    var num = new NumericUpDown { Width = 140, Minimum = -1000000, Maximum = 1000000, Increment = 1, FormatString = type == typeof(int) || type == typeof(long) ? "0" : "0.##" };
                    num.Bind(NumericUpDown.ValueProperty, new Binding(property.Name) { Source = view, Mode = BindingMode.TwoWay });
                    var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
                    row.Children.Add(label);
                    row.Children.Add(num);
                    editor = row;
                }
                else if (type.IsEnum)
                {
                    var names = Enum.GetNames(type);
                    var combo = new ComboBox { Width = 220, ItemsSource = names };
                    combo.SelectedIndex = Math.Max(0, Array.IndexOf(names, property.GetValue(view)?.ToString()));
                    var capturedProperty = property;
                    combo.SelectionChanged += (_, _) =>
                    {
                        if (combo.SelectedIndex >= 0 && combo.SelectedIndex < names.Length)
                        {
                            try { capturedProperty.SetValue(view, Enum.Parse(type, names[combo.SelectedIndex])); } catch { }
                        }
                    };
                    var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
                    row.Children.Add(label);
                    row.Children.Add(combo);
                    editor = row;
                }
                else
                {
                    continue;
                }
                panel.Children.Add(editor);
            }
        }
        return WrapPage(panel);
    }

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
        foreach (var theme in ThemeManager.AllSelectableThemes)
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
            var node = new SettingsCategoryNode { Title = Localization.T(title), PageKey = key, IconHint = IconForPageKey(key, title) };
            parent.Children.Add(node);
            _nodesByKey[key] = node;
            _pageKeys.Add(key);
            _pageControls[key] = control;
        }

        SettingsCategoryNode Group(string title)
        {
            var node = new SettingsCategoryNode { Title = Localization.T(title), IconHint = IconForPageKey("", title) };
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

        var hex = Group("Hex Editor");
        RegisterPage(hex, "General", "hexeditor.default", CreateHexEditorPage());
        RegisterPage(hex, "Scroll Bars", "hexeditor.scrollbars", CreateHexScrollBarsPage());
        RegisterPage(hex, "Advanced", "hexeditor.advanced", CreateHexAdvancedPage());
        RegisterPage(hex, "Debugger Memory", "hexeditor.memory", CreateDebuggerMemoryPage());

        var background = Group("Background Image");
        RegisterPage(background, "General", "backgroundimage.general", CreateBackgroundImagePage());

        var disassembler = Group("Disassembler");
        RegisterPage(disassembler, "General", "disassembler.general", CreateDisassemblerPage());

        // Per-language Code Editor pages: C# pages bind the live C#/IL editor options; VB pages
        // document that VB source editing is unavailable instead of showing dead controls.
        RegisterPage(editor, "C# — General", "codeeditor.csharp.general", CreateCodeEditorCSharpGeneralPage());
        RegisterPage(editor, "C# — Scroll Bars", "codeeditor.csharp.scrollbars",
            CreateNotePage("Code Editor — C# — Scroll Bars",
                "Horizontal and vertical scroll bar visibility for the C# code editor are configured on the C# — General page."));
        RegisterPage(editor, "C# — Tabs", "codeeditor.csharp.tabs", CreateCodeEditorCSharpTabsPage());
        RegisterPage(editor, "C# — Advanced", "codeeditor.csharp.advanced", CreateCodeEditorCSharpAdvancedPage());
        const string vbEditorNote = "Visual Basic source editing is not available; Visual Basic documents are decompiled as read-only text and use the Text Viewer pages.";
        RegisterPage(editor, "VB — General", "codeeditor.visualbasic.general",
            CreateNotePage("Code Editor — VB — General", vbEditorNote));
        RegisterPage(editor, "VB — Scroll Bars", "codeeditor.visualbasic.scrollbars",
            CreateNotePage("Code Editor — VB — Scroll Bars", vbEditorNote));
        RegisterPage(editor, "VB — Tabs", "codeeditor.visualbasic.tabs",
            CreateNotePage("Code Editor — VB — Tabs", vbEditorNote));
        RegisterPage(editor, "VB — Advanced", "codeeditor.visualbasic.advanced",
            CreateNotePage("Code Editor — VB — Advanced", vbEditorNote));

        RegisterPage(viewer, "Scroll Bars", "textviewer.scrollbars",
            CreateNotePage("Text Viewer — Scroll Bars",
                "Horizontal and vertical scroll bar visibility for the read-only text viewer are configured on the Text Viewer — Advanced page."));

        RegisterPage(repl, "C# Interactive", "repl.csharp", CreateReplCSharpPage());
        RegisterPage(repl, "Visual Basic Interactive", "repl.visualbasic", CreateReplVisualBasicPage());

        ExtendExistingPages();

        _categoryRoots.Add(new SettingsCategoryNode { Title = Localization.T("Extensions"), PageKey = "extensions", IconHint = "Extensions" });
        _nodesByKey["extensions"] = _categoryRoots[^1];
        _pageKeys.Add("extensions");
        _pageControls["extensions"] = PageExtensions;

        var mcp = Group("MCP Server");
        RegisterPage(mcp, "General", "mcp.general", PageMcp);

        _categoryRoots.Add(new SettingsCategoryNode { Title = Localization.T("About"), PageKey = "about" });
        _nodesByKey["about"] = _categoryRoots[^1];
        _pageKeys.Add("about");
        _pageControls["about"] = PageAbout;

        if (PageEnvironmentGeneral.Parent is Grid pagesHost)
        {
            foreach (var control in _pageControls.Values.Distinct())
            {
                if (pagesHost.Children.Contains(control))
                    continue;
                control.IsVisible = false;
                pagesHost.Children.Add(control);
            }
        }
        CategoryTree.ItemsSource = _categoryRoots;
        _filteredPageKeys.AddRange(_pageKeys);
    }

    private static string IconForPageKey(string key, string title)
    {
        var k = key + " " + title;
        if (k.Contains("hex", StringComparison.OrdinalIgnoreCase)) return "Binary";
        if (k.Contains("background", StringComparison.OrdinalIgnoreCase)) return "TextFile";
        if (k.Contains("disassembl", StringComparison.OrdinalIgnoreCase)) return "DisassemblyWindow";
        if (k.Contains("font", StringComparison.OrdinalIgnoreCase)) return "TextFile";
        if (k.Contains("output", StringComparison.OrdinalIgnoreCase)) return "Output";
        if (k.Contains("search", StringComparison.OrdinalIgnoreCase)) return "Search";
        if (k.Contains("bookmark", StringComparison.OrdinalIgnoreCase)) return "Bookmark";
        if (k.Contains("debug", StringComparison.OrdinalIgnoreCase)) return "ExceptionSettings";
        if (k.Contains("explorer", StringComparison.OrdinalIgnoreCase)) return "Assembly";
        if (k.Contains("repl", StringComparison.OrdinalIgnoreCase) || k.Contains("interactive", StringComparison.OrdinalIgnoreCase)) return "CSInteractiveWindow";
        if (k.Contains("compiler", StringComparison.OrdinalIgnoreCase)) return "BuildSolution";
        if (k.Contains("decompiler", StringComparison.OrdinalIgnoreCase)) return "CSFileNode";
        if (k.Contains("editor", StringComparison.OrdinalIgnoreCase)) return "CSFileNode";
        if (k.Contains("viewer", StringComparison.OrdinalIgnoreCase)) return "TextFile";
        if (k.Contains("extension", StringComparison.OrdinalIgnoreCase)) return "AddReference";
        if (k.Contains("about", StringComparison.OrdinalIgnoreCase)) return "StatusInformation";
        return "Settings";
    }

    private static ScrollViewer WrapPage(StackPanel content)
    {
        content.Spacing = 6;
        content.MaxWidth = 700;
        content.HorizontalAlignment = HorizontalAlignment.Left;
        content.Margin = new Thickness(0, 0, 12, 12);
        return new ScrollViewer
        {
            Content = content,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        };
    }

    private static CheckBox BoundCheckBox(string content, string property, string? tooltip = null)
    {
        var cb = new CheckBox { Content = Localization.T(content), MinHeight = 24 };
        if (tooltip is not null)
            ToolTip.SetTip(cb, tooltip);
        cb.Bind(ToggleButton.IsCheckedProperty, new Binding(property) { Mode = BindingMode.TwoWay });
        return cb;
    }

    private static TextBox BoundTextBox(string property, string? placeholder = null, double width = 420)
    {
        var box = new TextBox { Width = width, PlaceholderText = Localization.T(placeholder ?? ""), MinHeight = 28 };
        box.Bind(TextBox.TextProperty, new Binding(property) { Mode = BindingMode.TwoWay });
        return box;
    }

    private static ComboBox BoundCombo(string property, params string[] items)
    {
        var combo = new ComboBox { Width = 220, ItemsSource = items.Select(Localization.T).ToArray() };
        combo.Bind(ComboBox.SelectedIndexProperty, new Binding(property) { Mode = BindingMode.TwoWay });
        return combo;
    }

    private static NumericUpDown BoundNumber(string property, decimal min, decimal max, decimal increment, string format = "0.##", double width = 130)
    {
        var num = new NumericUpDown { Width = width, Minimum = min, Maximum = max, Increment = increment, FormatString = format };
        num.Bind(NumericUpDown.ValueProperty, new Binding(property) { Mode = BindingMode.TwoWay });
        return num;
    }

    private static StackPanel Row(string label, params Control[] controls)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        row.Children.Add(new TextBlock { Text = Localization.T(label), Width = 190, VerticalAlignment = VerticalAlignment.Center, FontSize = 12 });
        foreach (var control in controls)
            row.Children.Add(control);
        return row;
    }

    private static Control CreateNotePage(string title, string note, bool disabled = false)
    {
        var panel = new StackPanel { Spacing = 8 };
        panel.Children.Add(new TextBlock { Text = Localization.T(title), FontSize = 20, FontWeight = FontWeight.SemiBold });
        panel.Children.Add(new Border
        {
            Background = new SolidColorBrush(ThemeManager.Current.CardBackground),
            BorderBrush = new SolidColorBrush(ThemeManager.Current.Border),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(14, 10),
            Child = new TextBlock
            {
                Text = Localization.T(note),
                TextWrapping = TextWrapping.Wrap,
                Foreground = new SolidColorBrush(ThemeManager.Current.TextSecondary),
                FontSize = 12,
                MaxWidth = 640,
            },
        });
        if (disabled)
            panel.IsEnabled = false;
        return WrapPage(panel);
    }

    private Control CreateDisassemblerPage()
    {
        var panel = new StackPanel();
        panel.Children.Add(new TextBlock { Text = Localization.T("Disassembler"), FontSize = 20, FontWeight = FontWeight.SemiBold });
        panel.Children.Add(new TextBlock
        {
            Text = Localization.T("x86 disassembler syntax style and display options. These options are shared with the disassembly pane and drive the live preview below."),
            TextWrapping = TextWrapping.Wrap,
            Foreground = new SolidColorBrush(ThemeManager.Current.TextSecondary),
            FontSize = 12,
        });
        panel.Children.Add(new TextBlock { Text = Localization.T("Syntax style"), FontSize = 12.5, FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 8, 0, 2) });
        var syntaxItems = new[] { "Masm", "Nasm", "GAS (AT&T)" };
        var syntaxCombo = new ComboBox { Width = 220, ItemsSource = syntaxItems.Select(Localization.T).ToArray() };
        syntaxCombo.Bind(ComboBox.SelectedIndexProperty, new Binding(nameof(AppSettings.DisassemblerSyntaxIndex)) { Mode = BindingMode.TwoWay });
        syntaxCombo.SelectionChanged += (_, _) =>
        {
            if (_loading)
                return;
            if (DataContext is AppSettings ws)
                ws.DisassemblerSyntaxIndex = Math.Clamp(syntaxCombo.SelectedIndex, 0, 2);
            UpdateDisassemblerPreview();
        };
        _disassemblerSyntaxCombo = syntaxCombo;
        panel.Children.Add(syntaxCombo);

        CheckBox MakeOption(string content, string property)
        {
            var cb = BoundCheckBox(content, property);
            cb.IsCheckedChanged += (_, _) =>
            {
                if (_loading)
                    return;
                if (DataContext is AppSettings ws)
                    typeof(AppSettings).GetProperty(property)?.SetValue(ws, cb.IsChecked == true);
                UpdateDisassemblerPreview();
            };
            return cb;
        }
        panel.Children.Add(new TextBlock { Text = Localization.T("Display"), FontSize = 12.5, FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 8, 0, 2) });
        panel.Children.Add(MakeOption("Show instruction address", nameof(AppSettings.DisassemblerShowInstructionAddress)));
        panel.Children.Add(MakeOption("Show instruction bytes", nameof(AppSettings.DisassemblerShowInstructionBytes)));
        panel.Children.Add(MakeOption("Show IL code", nameof(AppSettings.DisassemblerShowILCode)));
        panel.Children.Add(MakeOption("Empty line between basic blocks", nameof(AppSettings.DisassemblerEmptyLineBetweenBasicBlocks)));
        panel.Children.Add(MakeOption("Add labels", nameof(AppSettings.DisassemblerAddLabels)));
        panel.Children.Add(new TextBlock { Text = Localization.T("Preview"), FontSize = 12.5, FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 10, 0, 2) });
        var preview = new SelectableTextBlock
        {
            Name = "DisassemblerPreviewText",
            FontFamily = new FontFamily("DejaVu Sans Mono, monospace"),
            FontSize = 12,
            TextWrapping = TextWrapping.NoWrap,
            Foreground = new SolidColorBrush(ThemeManager.Current.TextPrimary),
        };
        _disassemblerPreviewText = preview;
        panel.Children.Add(new Border
        {
            Background = new SolidColorBrush(ThemeManager.Current.CodeBackground),
            BorderBrush = new SolidColorBrush(ThemeManager.Current.Border),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(10, 8),
            Child = preview,
        });
        return WrapPage(panel);
    }

    private void UpdateDisassemblerPreview()
    {
        if (_disassemblerPreviewText is null)
            return;
        try
        {
            var settings = DataContext is AppSettings current ? current : _working;
            var style = Enum.TryParse<DisassemblySyntaxStyle>(settings.DisassemblerSyntax, true, out var parsed)
                ? parsed
                : DisassemblySyntaxStyle.Masm;
            var disassembler = new DisassemblerSettings
            {
                SyntaxStyle = style,
                ShowInstructionAddress = settings.DisassemblerShowInstructionAddress,
                ShowInstructionBytes = settings.DisassemblerShowInstructionBytes,
                ShowILCode = settings.DisassemblerShowILCode,
                EmptyLineBetweenBasicBlocks = settings.DisassemblerEmptyLineBetweenBasicBlocks,
                AddLabels = settings.DisassemblerAddLabels,
            };
            DisassemblerSettingsStore.Update(disassembler);
            _disassemblerPreviewText.Text = DisassemblyPreviewFormatter.FormatSample(disassembler);
        }
        catch
        {
            // preview rendering is best effort
        }
    }

    private Control CreateHexEditorPage()
    {
        var panel = new StackPanel();
        panel.Children.Add(new TextBlock { Text = Localization.T("Hex Editor"), FontSize = 20, FontWeight = FontWeight.SemiBold });
        panel.Children.Add(new TextBlock { Text = Localization.T("Display defaults for the Hex Editor (File ▸ Open Hex Editor and the explorer Open Hex Editor action)."), TextWrapping = TextWrapping.Wrap, Foreground = new SolidColorBrush(ThemeManager.Current.TextSecondary), FontSize = 12 });

        panel.Children.Add(new TextBlock { Text = Localization.T("Display"), FontSize = 12.5, FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 8, 0, 2) });
        panel.Children.Add(Row("Bytes per line", BoundCombo(nameof(AppSettings.HexBytesPerRowIndex), "Fit to width", "8", "16", "32", "48", "64")));
        panel.Children.Add(Row("Value format", BoundCombo(nameof(AppSettings.HexValueFormatIndex), HexFormatCatalog.ValueFormatList.Select(v => v.Text).ToArray())));
        panel.Children.Add(Row("Offset format", BoundCombo(nameof(AppSettings.HexOffsetFormatIndex), HexFormatCatalog.OffsetFormatList.Select(v => v.Text).ToArray())));
        panel.Children.Add(Row("Group size in bytes", BoundNumber(nameof(AppSettings.HexGroupSize), 1, 1024, 1, "0", 130)));
        panel.Children.Add(Row("Encoding", BoundCombo(nameof(AppSettings.HexEncodingIndex), HexEncodingCatalog.All.Select(e => e.DisplayName).ToArray())));
        panel.Children.Add(BoundCheckBox("Show offset column", nameof(AppSettings.HexShowOffset)));
        panel.Children.Add(BoundCheckBox("Show values column", nameof(AppSettings.HexShowValues)));
        panel.Children.Add(BoundCheckBox("Show ASCII column", nameof(AppSettings.HexShowAscii)));
        panel.Children.Add(BoundCheckBox("Use lower-case hexadecimal digits (values)", nameof(AppSettings.HexLowerCaseHex)));
        panel.Children.Add(BoundCheckBox("Use lower-case hexadecimal digits (offset)", nameof(AppSettings.HexOffsetLowerCaseHex)));
        panel.Children.Add(BoundCheckBox("Highlight current line", nameof(AppSettings.HexHighlightCurrentLine)));
        panel.Children.Add(BoundCheckBox("Highlight current value", nameof(AppSettings.HexHighlightCurrentValue)));
        panel.Children.Add(BoundCheckBox("Highlight active column", nameof(AppSettings.HexHighlightActiveColumn)));
        panel.Children.Add(BoundCheckBox("Highlight structure under mouse cursor", nameof(AppSettings.HexHighlightStructureUnderMouseCursor)));
        panel.Children.Add(BoundCheckBox("Colorize the text", nameof(AppSettings.HexEnableColorization)));

        panel.Children.Add(new TextBlock { Text = Localization.T("Font"), FontSize = 12.5, FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 8, 0, 2) });
        var fontRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var fontBox = BoundTextBox(nameof(AppSettings.HexFontFamily), "Font family list", 380);
        var pick = new Button { Content = Localization.T("Pick Font…"), Classes = { "secondary" } };
        pick.Click += async (_, _) => await PickFontIntoAsync(fontBox, family => ((AppSettings)DataContext!).HexFontFamily = family);
        fontRow.Children.Add(fontBox);
        fontRow.Children.Add(pick);
        panel.Children.Add(fontRow);
        panel.Children.Add(Row("Font size", BoundNumber(nameof(AppSettings.HexFontSize), 1, 200, 0.5m, "0.##")));
        panel.Children.Add(BoundCheckBox("Apply background image to Hex Editor", nameof(AppSettings.BackgroundImageApplyToHexEditor)));
        return WrapPage(panel);
    }

    private Control CreateHexScrollBarsPage()
    {
        var panel = new StackPanel();
        panel.Children.Add(new TextBlock { Text = Localization.T("Hex Editor — Scroll Bars"), FontSize = 20, FontWeight = FontWeight.SemiBold });
        panel.Children.Add(new TextBlock { Text = Localization.T("Configure the hex editor scroll bar visibility."), TextWrapping = TextWrapping.Wrap, Foreground = new SolidColorBrush(ThemeManager.Current.TextSecondary), FontSize = 12 });
        panel.Children.Add(BoundCheckBox("Horizontal scroll bar", nameof(AppSettings.HexHorizontalScrollBar)));
        panel.Children.Add(BoundCheckBox("Vertical scroll bar", nameof(AppSettings.HexVerticalScrollBar)));
        return WrapPage(panel);
    }

    private Control CreateHexAdvancedPage()
    {
        var panel = new StackPanel();
        panel.Children.Add(new TextBlock { Text = Localization.T("Hex Editor — Advanced"), FontSize = 20, FontWeight = FontWeight.SemiBold });
        panel.Children.Add(new TextBlock { Text = Localization.T("Advanced hex editor rendering and input options."), TextWrapping = TextWrapping.Wrap, Foreground = new SolidColorBrush(ThemeManager.Current.TextSecondary), FontSize = 12 });
        panel.Children.Add(BoundCheckBox("Show column line separators", nameof(AppSettings.HexShowColumnLines)));
        panel.Children.Add(Row("Column line 0", BoundCombo(nameof(AppSettings.HexColumnLine0Index), HexFormatCatalog.ColumnLineKindNames)));
        panel.Children.Add(Row("Column line 1", BoundCombo(nameof(AppSettings.HexColumnLine1Index), HexFormatCatalog.ColumnLineKindNames)));
        panel.Children.Add(Row("Column group line 0", BoundCombo(nameof(AppSettings.HexColumnGroupLine0Index), HexFormatCatalog.ColumnLineKindNames)));
        panel.Children.Add(Row("Column group line 1", BoundCombo(nameof(AppSettings.HexColumnGroupLine1Index), HexFormatCatalog.ColumnLineKindNames)));
        panel.Children.Add(BoundCheckBox("Remove extra text line vertical pixels", nameof(AppSettings.HexRemoveExtraTextLineVerticalPixels)));
        panel.Children.Add(BoundCheckBox("Selection margin", nameof(AppSettings.HexSelectionMargin)));
        panel.Children.Add(BoundCheckBox("Glyph margin", nameof(AppSettings.HexGlyphMargin)));
        panel.Children.Add(BoundCheckBox("Zoom control", nameof(AppSettings.HexShowZoomControl)));
        panel.Children.Add(BoundCheckBox("Enable mouse wheel zoom", nameof(AppSettings.HexEnableMouseWheelZoom)));
        return WrapPage(panel);
    }

    private Control CreateDebuggerMemoryPage()
    {
        var panel = new StackPanel();
        panel.Children.Add(new TextBlock { Text = Localization.T("Debugger Memory"), FontSize = 20, FontWeight = FontWeight.SemiBold });
        panel.Children.Add(new TextBlock { Text = Localization.T("Display defaults for the Debugger Memory window. Live memory reads use DAP readMemory when the adapter supports it, otherwise the ClrMD fallback reads real process memory."), TextWrapping = TextWrapping.Wrap, Foreground = new SolidColorBrush(ThemeManager.Current.TextSecondary), FontSize = 12 });
        panel.Children.Add(new TextBlock { Text = Localization.T("Bytes per row"), FontSize = 12.5, FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 8, 0, 2) });
        panel.Children.Add(BoundCombo(nameof(AppSettings.DebuggerMemoryBytesPerRowIndex), "8 bytes", "16 bytes", "32 bytes"));
        panel.Children.Add(BoundCheckBox("Show ASCII column", nameof(AppSettings.DebuggerMemoryShowAscii)));
        panel.Children.Add(BoundCheckBox("Use lower-case hexadecimal digits", nameof(AppSettings.DebuggerMemoryLowerCaseHex)));
        return WrapPage(panel);
    }

    private Control CreateBackgroundImagePage()
    {
        var panel = new StackPanel();
        panel.Children.Add(new TextBlock { Text = Localization.T("Background Image"), FontSize = 20, FontWeight = FontWeight.SemiBold });
        panel.Children.Add(new TextBlock { Text = Localization.T("Shows an image behind the read-only text viewer (decompiled C#/IL/VB documents)."), TextWrapping = TextWrapping.Wrap, Foreground = new SolidColorBrush(ThemeManager.Current.TextSecondary), FontSize = 12 });
        panel.Children.Add(BoundCheckBox("Enable background image", nameof(AppSettings.BackgroundImageEnabled)));
        panel.Children.Add(BoundCheckBox("Apply to text viewer", nameof(AppSettings.BackgroundImageApplyToTextViewer)));
        panel.Children.Add(new TextBlock { Text = Localization.T("Image file"), FontSize = 12.5, FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 8, 0, 2) });
        var pathRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var pathBox = BoundTextBox(nameof(AppSettings.BackgroundImagePath), "Path to an image file", 420);
        var browse = new Button { Content = Localization.T("Browse…"), Classes = { "secondary" } };
        browse.Click += async (_, _) =>
        {
            try
            {
                var files = await StorageProvider.OpenFilePickerAsync(new Avalonia.Platform.Storage.FilePickerOpenOptions
                {
                    Title = "Select Background Image",
                    AllowMultiple = false,
                    FileTypeFilter = new[] { new Avalonia.Platform.Storage.FilePickerFileType("Images") { Patterns = new[] { "*.png", "*.jpg", "*.jpeg", "*.bmp", "*.webp" } } },
                });
                var path = files.Count > 0 ? files[0].TryGetLocalPath() : null;
                if (!string.IsNullOrWhiteSpace(path) && DataContext is AppSettings ws)
                {
                    ws.BackgroundImagePath = path;
                    pathBox.Text = path;
                }
            }
            catch
            {
                // file picker is best effort
            }
        };
        pathRow.Children.Add(pathBox);
        pathRow.Children.Add(browse);
        panel.Children.Add(pathRow);
        panel.Children.Add(Row("Opacity (0–1)", BoundNumber(nameof(AppSettings.BackgroundImageOpacity), 0, 1, 0.05m, "0.##")));
        panel.Children.Add(new TextBlock { Text = Localization.T("Stretch"), FontSize = 12.5, FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 8, 0, 2) });
        panel.Children.Add(BoundCombo(nameof(AppSettings.BackgroundImageStretchIndex), "Uniform", "Uniform to fill", "Fill", "None (center)"));
        panel.Children.Add(new TextBlock { Text = Localization.T("Settings are applied live when you press OK; the text viewer repaints with the configured image, opacity and stretch mode."), TextWrapping = TextWrapping.Wrap, Foreground = new SolidColorBrush(ThemeManager.Current.TextMuted), FontSize = 11.5 });
        return WrapPage(panel);
    }

    private Control CreateCodeEditorCSharpGeneralPage()
    {
        var panel = new StackPanel();
        panel.Children.Add(new TextBlock { Text = Localization.T("Code Editor — C# — General"), FontSize = 20, FontWeight = FontWeight.SemiBold });
        panel.Children.Add(new TextBlock { Text = Localization.T("Live options for the editable C#/IL code editor (Edit Code windows and the inline IL editor share these controls)."), TextWrapping = TextWrapping.Wrap, Foreground = new SolidColorBrush(ThemeManager.Current.TextSecondary), FontSize = 12 });
        panel.Children.Add(BoundCheckBox("Show line numbers", nameof(AppSettings.CodeEditorShowLineNumbers)));
        panel.Children.Add(BoundCheckBox("Word wrap", nameof(AppSettings.CodeEditorWordWrap)));
        panel.Children.Add(BoundCheckBox("Highlight current line", nameof(AppSettings.CodeEditorHighlightCurrentLine)));
        panel.Children.Add(BoundCheckBox("Enable hyperlinks", nameof(AppSettings.CodeEditorEnableHyperlinks)));
        return WrapPage(panel);
    }

    private Control CreateCodeEditorCSharpTabsPage()
    {
        var panel = new StackPanel();
        panel.Children.Add(new TextBlock { Text = Localization.T("Code Editor — C# — Tabs"), FontSize = 20, FontWeight = FontWeight.SemiBold });
        panel.Children.Add(Row("Tab size (1–60)", BoundNumber(nameof(AppSettings.CodeEditorTabSize), 1, 60, 1, "0")));
        panel.Children.Add(Row("Indentation size (1–16)", BoundNumber(nameof(AppSettings.CodeEditorIndentationSize), 1, 16, 1, "0")));
        panel.Children.Add(BoundCheckBox("Convert tabs to spaces", nameof(AppSettings.CodeEditorConvertTabsToSpaces)));
        return WrapPage(panel);
    }

    private Control CreateCodeEditorCSharpAdvancedPage()
    {
        var panel = new StackPanel();
        panel.Children.Add(new TextBlock { Text = Localization.T("Code Editor — C# — Advanced"), FontSize = 20, FontWeight = FontWeight.SemiBold });
        panel.Children.Add(BoundCheckBox("Allow scrolling below the document", nameof(AppSettings.CodeEditorAllowScrollBelowDocument)));
        panel.Children.Add(BoundCheckBox("Show spaces", nameof(AppSettings.CodeEditorShowSpaces)));
        panel.Children.Add(BoundCheckBox("Show tabs", nameof(AppSettings.CodeEditorShowTabs)));
        panel.Children.Add(BoundCheckBox("Show end of line", nameof(AppSettings.CodeEditorShowEndOfLine)));
        panel.Children.Add(new TextBlock { Text = Localization.T("The C# — General page configures virtual space, line separators, scroll bars and zoom; word-wrap visual glyphs, block-structure line kinds, minimum line spacing and selection-margin toggles are not offered by the editable editor."), TextWrapping = TextWrapping.Wrap, Foreground = new SolidColorBrush(ThemeManager.Current.TextMuted), FontSize = 11.5 });
        return WrapPage(panel);
    }

    private Control CreateReplCSharpPage()
    {
        var panel = new StackPanel();
        panel.Children.Add(new TextBlock { Text = Localization.T("REPL — C# Interactive"), FontSize = 20, FontWeight = FontWeight.SemiBold });
        panel.Children.Add(Row("Font family", BoundTextBox(nameof(AppSettings.ReplFontFamily), "DejaVu Sans Mono, monospace", 360)));
        panel.Children.Add(Row("Font size", BoundNumber(nameof(AppSettings.ReplFontSize), 1, 200, 0.5m, "0.##")));
        panel.Children.Add(BoundCheckBox("Word wrap", nameof(AppSettings.ReplWordWrap)));
        panel.Children.Add(BoundCheckBox("Show line numbers", nameof(AppSettings.ReplLineNumbers)));
        panel.Children.Add(BoundCheckBox("Highlight current line", nameof(AppSettings.ReplHighlightCurrentLine)));
        panel.Children.Add(Row("Tab size", BoundNumber(nameof(AppSettings.ReplTabSize), 1, 60, 1, "0")));
        panel.Children.Add(Row("Indentation size", BoundNumber(nameof(AppSettings.ReplIndentationSize), 1, 16, 1, "0")));
        panel.Children.Add(BoundCheckBox("Convert tabs to spaces", nameof(AppSettings.ReplConvertTabsToSpaces)));
        panel.Children.Add(BoundCheckBox("Ctrl+mouse wheel zoom", nameof(AppSettings.ReplMouseWheelZoom)));
        panel.Children.Add(Row("Zoom (%)", BoundNumber(nameof(AppSettings.ReplZoom), 20, 400, 10, "0")));
        return WrapPage(panel);
    }

    private Control CreateReplVisualBasicPage()
    {
        var panel = new StackPanel();
        panel.Children.Add(new TextBlock { Text = Localization.T("REPL — Visual Basic Interactive"), FontSize = 20, FontWeight = FontWeight.SemiBold });
        panel.Children.Add(new TextBlock { Text = Localization.T("Options for the Visual Basic Interactive REPL. The C# / VB selector in the REPL toolbar switches languages."), TextWrapping = TextWrapping.Wrap, Foreground = new SolidColorBrush(ThemeManager.Current.TextSecondary), FontSize = 12 });
        panel.Children.Add(Row("Font family", BoundTextBox(nameof(AppSettings.ReplVbFontFamily), "DejaVu Sans Mono, monospace", 360)));
        panel.Children.Add(Row("Font size", BoundNumber(nameof(AppSettings.ReplVbFontSize), 1, 200, 0.5m, "0.##")));
        panel.Children.Add(BoundCheckBox("Word wrap", nameof(AppSettings.ReplVbWordWrap)));
        panel.Children.Add(BoundCheckBox("Show line numbers", nameof(AppSettings.ReplVbLineNumbers)));
        panel.Children.Add(BoundCheckBox("Highlight current line", nameof(AppSettings.ReplVbHighlightCurrentLine)));
        panel.Children.Add(Row("Tab size", BoundNumber(nameof(AppSettings.ReplVbTabSize), 1, 60, 1, "0")));
        panel.Children.Add(new TextBlock { Text = Localization.T("Indentation size, tab conversion, mouse-wheel zoom and zoom apply to both REPL languages and are configured on the C# Interactive page."), TextWrapping = TextWrapping.Wrap, Foreground = new SolidColorBrush(ThemeManager.Current.TextMuted), FontSize = 11.5 });
        return WrapPage(panel);
    }

    private async Task PickFontIntoAsync(TextBox target, Action<string> assign)
    {
        var dialog = new FontPickerDialog(target.Text);
        try
        {
            var ok = await dialog.ShowDialog<bool>(this);
            if (ok && !string.IsNullOrWhiteSpace(dialog.SelectedFont))
            {
                target.Text = dialog.SelectedFont;
                assign(dialog.SelectedFont!);
            }
        }
        catch
        {
            // Non-modal/headless environments may not support ShowDialog.
        }
    }

    private void ExtendExistingPages()
    {
        // Environment > General additions: single-instance, updates, startup time, all themes and warning controls.
        if (PageEnvironmentGeneral.Content is StackPanel envPanel)
        {
            envPanel.Children.Add(new TextBlock { Classes = { "section" }, Text = Localization.T("Application") });
            envPanel.Children.Add(BoundCheckBox("Allow more than one instance", nameof(AppSettings.AllowMoreThanOneInstance),
                "When disabled, launching dnSpy again forwards its arguments to the running instance over the single-instance socket. The --multiple flag always starts a new instance."));
            envPanel.Children.Add(BoundCheckBox("Check for updates on startup", nameof(AppSettings.CheckForUpdatesOnStartup)));
            envPanel.Children.Add(BoundCheckBox("Show startup time in Output", nameof(AppSettings.ShowStartupTime)));
            envPanel.Children.Add(BoundCheckBox("Show all themes (including high contrast)", nameof(AppSettings.ShowAllThemes)));
            var explorerIntegration = BoundCheckBox("Windows Explorer integration (context menu \"Open with dnSpy\")", nameof(AppSettings.WindowsExplorerIntegration),
                OperatingSystem.IsWindows()
                    ? "Adds \"Open with dnSpy\" to the Explorer context menu for .exe, .dll, .netmodule and .winmd files (HKCU registry). Unchecking removes the entries."
                    : "Windows Explorer integration is only supported on Windows.");
            explorerIntegration.Name = "WindowsExplorerIntegrationCheckBox";
            explorerIntegration.IsEnabled = WindowsShellIntegrationService.Default.IsSupported;
            envPanel.Children.Add(explorerIntegration);
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 6, 0, 0) };
            var check = new Button { Content = Localization.T("Check for Updates"), Classes = { "secondary" }, MinHeight = 26 };
            check.Click += async (_, _) => { if (_vm is not null) await _vm.CheckForUpdatesAsync(manual: true); };
            var clear = new Button { Name = "ClearAllWarningsButton", Content = Localization.T("Clear All Warnings"), Classes = { "secondary" }, MinHeight = 26 };
            clear.Click += (_, _) => { _vm?.ClearAllWarnings(); };
            var reset = new Button { Name = "ResetIgnoredUpdatesButton", Content = Localization.T("Reset Ignored Updates"), Classes = { "secondary" }, MinHeight = 26 };
            reset.Click += (_, _) => { _vm?.ResetIgnoredUpdates(); };
            buttons.Children.Add(check);
            buttons.Children.Add(clear);
            buttons.Children.Add(reset);
            envPanel.Children.Add(buttons);
        }

        // Environment > Fonts: installed system font picker with monospaced-only filter.
        if (PageEnvironmentFonts.Content is StackPanel fontsPanel)
        {
            fontsPanel.Children.Add(new TextBlock { Classes = { "section" }, Text = Localization.T("Installed system fonts") });
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            _monospacedOnlyCheck = new CheckBox { Content = Localization.T("Monospaced only"), IsChecked = true, MinHeight = 24 };
            _monospacedOnlyCheck.IsCheckedChanged += (_, _) => RefreshSystemFonts();
            _systemFontCombo = new ComboBox { Width = 240 };
            _systemFontCombo.SelectionChanged += (_, _) => ApplySelectedSystemFont();
            row.Children.Add(_monospacedOnlyCheck);
            row.Children.Add(_systemFontCombo);
            fontsPanel.Children.Add(row);
            fontsPanel.Children.Add(new TextBlock
            {
                Classes = { "hint" },
                Text = Localization.T("Picked fonts apply to the category selected above (Text Editor or Output Window). Hex Editor fonts are configured on the Hex Editor page."),
            });
        }

        if (PageDecompilerIL.Content is StackPanel ilPanel)
            ilPanel.Children.Add(BoundCheckBox("Show decompiler-generated IL comments (tokens, RVAs, XML docs, opcode comments)", nameof(AppSettings.ILShowILComments)));

        if (PageBookmarks.Content is StackPanel bookmarksPanel)
        {
            bookmarksPanel.Children.Add(new TextBlock { Classes = { "section" }, Text = Localization.T("Display") });
            bookmarksPanel.Children.Add(BoundCheckBox("Show metadata tokens", nameof(AppSettings.BookmarksShowTokens)));
            bookmarksPanel.Children.Add(BoundCheckBox("Show module names", nameof(AppSettings.BookmarksShowModuleNames)));
            bookmarksPanel.Children.Add(BoundCheckBox("Show parameter types", nameof(AppSettings.BookmarksShowParameterTypes)));
            bookmarksPanel.Children.Add(BoundCheckBox("Show parameter names", nameof(AppSettings.BookmarksShowParameterNames)));
            bookmarksPanel.Children.Add(BoundCheckBox("Show declaring types", nameof(AppSettings.BookmarksShowDeclaringTypes)));
            bookmarksPanel.Children.Add(BoundCheckBox("Show return types", nameof(AppSettings.BookmarksShowReturnTypes)));
            bookmarksPanel.Children.Add(BoundCheckBox("Show namespaces", nameof(AppSettings.BookmarksShowNamespaces)));
            bookmarksPanel.Children.Add(BoundCheckBox("Show intrinsic type keywords", nameof(AppSettings.BookmarksShowIntrinsicTypeKeywords)));
            bookmarksPanel.Children.Add(new TextBlock
            {
                Classes = { "hint" },
                Text = Localization.T("Token and module display options are applied to bookmark labels and tooltips. Parameter/declaring/return/namespace/keyword options are persisted and applied where bookmark titles include decompiled metadata signatures."),
            });
        }

        // Text Viewer notes for read-only behavior.
        if (PageTextViewerGeneral.Content is StackPanel viewerGeneral)
        {
            viewerGeneral.Children.Add(new TextBlock
            {
                Classes = { "hint" },
                Text = Localization.T("The viewer renders tabs using the tab size on the Tabs page and does not convert tabs (read-only text cannot be edited)."),
            });
        }
    }

    private void RefreshSystemFonts()
    {
        if (_systemFontCombo is null)
            return;
        _updatingSystemFonts = true;
        try
        {
            var fonts = FontCatalog.Filter(_monospacedOnlyCheck?.IsChecked == true);
            _systemFontCombo.ItemsSource = fonts;
            _systemFontCombo.SelectedIndex = fonts.Count > 0 ? 0 : -1;
        }
        finally
        {
            _updatingSystemFonts = false;
        }
    }

    private void ApplySelectedSystemFont()
    {
        if (_updatingSystemFonts || _systemFontCombo?.SelectedItem is not string font)
            return;
        var outputSelected = FontCategoryCombo?.SelectedIndex == 1;
        if (outputSelected)
        {
            _working.OutputFontFamily = font;
            if (OutputFontFamilyBox is not null)
                OutputFontFamilyBox.Text = font;
        }
        else
        {
            _working.EditorFontFamily = font;
            if (EditorFontFamilyBox is not null)
                EditorFontFamilyBox.Text = font;
        }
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
        UpdateDisassemblerPreview();
    }

    private void LoadControlsFromWorking()
    {
        var themes = ThemeManager.AllSelectableThemes.ToList();
        var themeIndex = themes.FindIndex(t =>
            string.Equals(t.ThemeId, _working.Theme, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(t.ThemeGuid, _working.Theme, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(t.Name, _working.Theme, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(t.Kind.ToString(), _working.Theme, StringComparison.OrdinalIgnoreCase));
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
        if (key == "disassembler.general")
            UpdateDisassemblerPreview();
        HighlightPageControlText(SearchBox?.Text);
    }

    private void RestoreHighlightedPageText()
    {
        foreach (var pair in _highlightedPageTextBlocks)
        {
            if (pair.Key.Inlines is not null)
                pair.Key.Inlines.Clear();
            pair.Key.Text = pair.Value;
        }
        _highlightedPageTextBlocks.Clear();
    }

    /// <summary>Highlights search terms inside the static text labels of the selected page.</summary>
    private void HighlightPageControlText(string? rawQuery)
    {
        RestoreHighlightedPageText();
        var query = (rawQuery ?? "").Trim();
        if (query.Length == 0 || !_pageControls.TryGetValue(_currentPageKey, out var page))
            return;
        var terms = query.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (terms.Length == 0)
            return;
        var accent = new SolidColorBrush(ThemeManager.Current.Accent);
        IEnumerable<TextBlock> blocks;
        try { blocks = page.GetLogicalDescendants().OfType<TextBlock>().ToList(); }
        catch { return; }
        foreach (var block in blocks)
        {
            var text = block.Inlines is { Count: > 0 } ? null : (block.Text ?? "");
            if (string.IsNullOrWhiteSpace(text))
                continue;
            if (block.FindAncestorOfType<ComboBox>() is not null)
                continue;
            if (!terms.Any(t => text.Contains(t, StringComparison.OrdinalIgnoreCase)))
                continue;
            _highlightedPageTextBlocks[block] = text;
            var inlines = new Avalonia.Controls.Documents.InlineCollection();
            int index = 0;
            while (index < text.Length)
            {
                int matchStart = -1;
                string? matched = null;
                for (int i = index; i < text.Length && matchStart < 0; i++)
                {
                    foreach (var term in terms)
                    {
                        if (term.Length > 0 && i + term.Length <= text.Length &&
                            string.Compare(text, i, term, 0, term.Length, StringComparison.OrdinalIgnoreCase) == 0)
                        {
                            matchStart = i;
                            matched = term;
                            break;
                        }
                    }
                }
                if (matchStart < 0 || matched is null)
                {
                    inlines.Add(new Avalonia.Controls.Documents.Run(text[index..]));
                    break;
                }
                if (matchStart > index)
                    inlines.Add(new Avalonia.Controls.Documents.Run(text[index..matchStart]));
                inlines.Add(new Avalonia.Controls.Documents.Run(text.Substring(matchStart, matched.Length))
                {
                    FontWeight = FontWeight.Bold,
                    Foreground = accent,
                });
                index = matchStart + matched.Length;
            }
            block.Inlines ??= new Avalonia.Controls.Documents.InlineCollection();
            block.Inlines.Clear();
            foreach (var inline in inlines.ToList())
            {
                inlines.Remove(inline);
                block.Inlines.Add(inline);
            }
        }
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
            RestoreHighlightedPageText();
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
        HighlightPageControlText(query);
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
        var selectable = ThemeManager.AllSelectableThemes;
        if (_loading || ThemeCombo.SelectedIndex < 0 || ThemeCombo.SelectedIndex >= selectable.Count)
            return;
        _lastThemeIndex = ThemeCombo.SelectedIndex;
        var palette = selectable[_lastThemeIndex];
        _working.Theme = palette.ThemeId;
        ThemeManager.Apply(palette.ThemeId);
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
        foreach (var binding in _extensionPageBindings)
        {
            try { binding.Provider.Save(); } catch { }
        }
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
