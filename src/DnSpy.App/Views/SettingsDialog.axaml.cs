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
        ["environment.general"] = "appearance theme dark light blue high contrast restore assemblies tabs startup decompile enclosing class member full type recent files language default decompiler csharp il vb visual basic memory mapped io use memory mapped",
        ["environment.fonts"] = "font family size text editor output window hex editor ui user interface monospace custom preset 6 24 200 category",
        ["decompiler.csharp"] = "csharp c# decompiler ilspy show xml documentation tokens rvas offsets debug symbols pdb deconstruction members using foreach lock switch query automatic properties events anonymous expression trees yield async await string interpolation patterns ranges function pointers required init record params ref readonly scoped utf8 span primary constructor nullable file scoped fold braces expand always braces sort attributes sort members field initializers system using directives internal private modifier constructor fully qualify namespaces all types same name ambiguous force show hidden compiler generated one custom attribute per line hexadecimal numbers readability parentheses source code order decompilation order",
        ["decompiler.il"] = "il ilspy disassembler xml documentation tokens rvas file offsets instruction bytes opcode comments sort members line numbers filenames hexadecimal metadata tokens base10 raw rva expand decode custom attribute blobs control flow sequence points pdb",
        ["compiler.autocompile"] = "compiler auto compile automatically compile delay milliseconds roslyn edit code",
        ["compiler.csharp"] = "compiler csharp c# roslyn language version preview preprocessor symbols trace unsafe overflow optimize nullable context",
        ["compiler.visualbasic"] = "compiler visual basic vb roslyn preprocessor symbols trace optimize option explicit infer strict compare binary embed runtime",
        ["codeeditor.general"] = "code editor editable csharp il line numbers word wrap highlight current line scroll past end hyperlinks font override",
        ["codeeditor.tabs"] = "code editor tabs tab size indentation size convert tabs spaces",
        ["codeeditor.advanced"] = "code editor advanced whitespace show spaces tabs end of line eol highlight references related keywords brace matching block structure indent guides compress empty whitespace nonletter minimum line spacing selection margin glyph margin force cleartype word wrap visual glyphs urls hyperlinks",
        ["codeeditor.scrollbars"] = "code editor scroll bars scrollbars horizontal vertical",
        ["textviewer.general"] = "text viewer decompiled code read-only line numbers highlight current line word wrap zoom percent",
        ["textviewer.tabs"] = "text viewer tabs tab size",
        ["textviewer.advanced"] = "text viewer advanced brace matching braces brackets parentheses mouse wheel zoom",
        ["output.general"] = "output window log timestamps timestamp format word wrap line numbers current line virtual space hh:mm:ss.fff source selector font",
        ["output.scrollbars"] = "output scroll bars scrollbars horizontal vertical",
        ["output.tabs"] = "output tabs tab size indentation size convert tabs spaces",
        ["output.advanced"] = "output advanced highlight references related keywords brace matching line separators block structure compress empty whitespace nonletter minimum line spacing selection margin glyph margin mouse wheel zoom zoom control visual glyphs urls hyperlinks cleartype",
        ["assemblerexplorer.general"] = "assembly explorer tree metadata tokens assembly version public key token single click expands syntax highlight compiler generated member order methods properties events fields nested types dragged items filter all supported dotnet",
        ["debugger.general"] = "debugger netcoredbg stop entry log session output stdout stderr debugger messages modules threads process exceptions categories hexadecimal digit separators syntax highlight full strings locals anti debug IsDebuggerPresent CheckRemoteDebuggerPresent NtRaiseHardError CloseHandle property evaluation function calls string conversion step over properties operators ignore break instructions process memory break all async focus foreground console output MDA Just My Code system modules primary module raw structure unhandled exceptions JIT optimization hide compiler generated respect hide member attributes deprecated sort parameters locals group variables return values highlight changed public members call stack module names parameter types names values declaring type namespace return type tokens intrinsic keywords panes",
        ["baml.general"] = "baml xaml wpf decompiler resources auto decompile one attribute per line use tabs disassemble errors comments",
        ["repl.general"] = "repl c# interactive scripting font family size word wrap line numbers highlight current line virtual space visual glyphs urls hyperlinks cleartype",
        ["repl.scrollbars"] = "repl c# scroll bars scrollbars horizontal vertical",
        ["repl.tabs"] = "repl c# tabs tab size indentation size convert tabs spaces",
        ["repl.advanced"] = "repl c# advanced highlight references related keywords brace matching line separators block structure compress empty whitespace nonletter minimum line spacing selection margin glyph margin mouse wheel zoom zoom control cleartype",
        ["bookmarks.general"] = "bookmarks bookmark syntax highlight colorize names labels markers tool window show tokens module names parameter types names declaring return namespaces intrinsic keywords",
        ["hexeditor.default"] = "hex editor general bytes per row offset values ascii encoding group size lower case hex highlight current line value active column structure mouse colorization font family size offset format value format",
        ["hexeditor.scrollbars"] = "hex editor scroll bars horizontal vertical",
        ["hexeditor.advanced"] = "hex editor advanced column lines separators margin glyph zoom mouse wheel vertical pixels",
        ["hexeditor.memory"] = "hex editor debugger memory bytes per row ascii lowercase font",
        ["backgroundimage.general"] = "background image images folder random interval opacity stretch uniform fill direction placement offsets margins max width height zoom reset profiles text viewer document viewer repl code editor output logger hex editor",
        ["disassembler.general"] = "disassembler x86 masm nasm gas syntax style display options new tab show code il instruction address bytes empty line basic blocks labels",
        ["disassembler.masm"] = "disassembler masm x86 code style formatting options uppercase prefixes mnemonics registers keywords decorators all operands memory brackets scale segment displacement hex prefix suffix digit separator number base leading zeroes signed immediate branch pseudo ops symbol address",
        ["disassembler.nasm"] = "disassembler nasm x86 code style formatting options uppercase prefixes mnemonics registers keywords decorators all operands memory brackets scale segment displacement hex prefix suffix digit separator number base leading zeroes signed immediate branch pseudo ops symbol address sign extended immediate",
        ["disassembler.gas"] = "disassembler gas at&t x86 code style formatting options uppercase prefixes mnemonics registers keywords decorators all operands memory brackets scale segment displacement hex prefix suffix digit separator number base leading zeroes signed immediate branch pseudo ops symbol address naked registers mnemonic size suffix memory operand comma",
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
        ["repl.visualbasic"] = "repl visual basic vb interactive font family size word wrap line numbers highlight current line virtual space visual glyphs urls hyperlinks cleartype",
        ["repl.visualbasic.scrollbars"] = "repl visual basic vb scroll bars scrollbars horizontal vertical",
        ["repl.visualbasic.tabs"] = "repl visual basic vb tabs tab size indentation size convert tabs spaces",
        ["repl.visualbasic.advanced"] = "repl visual basic vb advanced highlight references related keywords brace matching line separators block structure compress empty whitespace nonletter minimum line spacing selection margin glyph margin mouse wheel zoom zoom control cleartype",
        ["extensions"] = "extensions loaded plugins features",
        ["mcp.general"] = "mcp model context protocol server http sse streamable enable host port log loopback copy all logs clipboard",
        ["about"] = "about version runtime framework decompiler metadata profile gpl license",
    };

    private MainWindowViewModel? _vm;
    private AppSettings? _original;
    private AppSettings _working = new();
    private bool _loading = true;
    private bool _closedWithDecision;
    private bool _settingsApplied;
    private bool _extensionPagesClosed;
    private bool _extensionSettingsNotified;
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
    private readonly Dictionary<string, SettingsCategoryNode> _groupNodes = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<ExtensionPageBinding> _extensionPageBindings = new();
    private readonly Dictionary<TextBlock, string> _highlightedPageTextBlocks = new();
    private ComboBox? _systemFontCombo;
    private TextBlock? _disassemblerPreviewText;
    private ComboBox? _disassemblerSyntaxCombo;
    private CheckBox? _monospacedOnlyCheck;
    private bool _updatingSystemFonts;
    private List<ThemePalette> _themeChoices = new();
    private CheckBox? _showAllThemesCheckBox;
    private ComboBox? _backgroundProfileCombo;
    private TextBox? _backgroundImagesBox;
    private StackPanel? _backgroundProfileEditor;
    private BackgroundImagePreviewControl? _backgroundPreview;
    private TextBlock? _backgroundPreviewStatus;
    private BackgroundImageProfileSettings? _selectedBackgroundProfile;
    private readonly List<Action> _backgroundFieldRefreshers = new();
    private bool _updatingBackgroundProfile;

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
        CultureService.Changed += OnCultureChanged;
        Closing += (_, _) => CultureService.Changed -= OnCultureChanged;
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
            CloseExtensionSettingsPages();
            if (_settingsApplied && !_extensionSettingsNotified)
            {
                _extensionSettingsNotified = true;
                NotifyExtensionSettingsApplied();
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
        ExtensionsSummaryText.Text = string.Format(Localization.T("{0} extension(s) loaded from the built-in extension assemblies and the extensions folder."), vm.Extensions.Extensions.Count);
        var extensionDir = Path.Combine(AppContext.BaseDirectory, "extensions");
        ExtensionsDirectoryText.Text = string.Format(Localization.T("Scan folders: {0}, {1}, Extensions/*/ and DNSPY_EXTENSION_DIRECTORY."), AppContext.BaseDirectory, extensionDir);
        FailedExtensionsList.ItemsSource = vm.Extensions.FailedExtensions;
        McpLogText.Text = vm.McpLogText;
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainWindowViewModel.McpLogText))
                McpLogText.Text = vm.McpLogText;
        };
        RefreshExtensionManagementRows();
        DecompilerInfoText.Text = DecompilerService.Version + " · " + DecompilerService.DescribeSettings();
        AboutDecompilerText.Text = DecompilerService.Version;
        RuntimeText.Text = string.Format(Localization.T(".NET {0} · {1}"), Environment.Version, System.Runtime.InteropServices.RuntimeInformation.OSDescription);
        ProfileText.Text = vm.SettingsService.ProfileDirectory;

        var initialPage = vm.SettingsRequestedPageKey;
        if (string.IsNullOrWhiteSpace(initialPage))
            initialPage = _working.SettingsLastPageKey;
        if (!string.IsNullOrWhiteSpace(initialPage) && _nodesByKey.ContainsKey(initialPage))
            SelectCategoryByKey(initialPage);
        else
            SelectCategoryByKey("environment.general");
    }

    private void OnCultureChanged(object? sender, EventArgs e)
    {
        if (Dispatcher.UIThread.CheckAccess())
            ApplyLocalization();
        else
            Dispatcher.UIThread.Post(ApplyLocalization);
    }

    private void ApplyLocalization()
    {
        Localization.EnsureResources();
        AboutVersionText.Text = string.Format(Localization.KeyText("Recreated_0531", "dnSpy Next {0}"), ProductInfo.Version);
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
        var created = new List<(IAppSettingsPageProvider Provider, SettingsCategoryNode Node, object? View)>();
        foreach (var provider in vm.Extensions.SettingsPages.OrderBy(p => p.Order))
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
                var node = new SettingsCategoryNode { Title = provider.Title, PageKey = key, IconHint = "AddReference", Order = provider.Order };
                _nodesByKey[key] = node;
                _pageKeys.Add(key);
                _pageControls[key] = control;
                _extensionPageBindings.Add(new ExtensionPageBinding { Provider = provider, View = view });
                created.Add((provider, node, view));
            }
            catch (Exception ex)
            {
                LogSettingsPageError(provider.Title, ex);
            }
        }
        // Extension pages can parent each other; register all page nodes before resolving parents.
        var pageNodesByGuid = new Dictionary<Guid, SettingsCategoryNode>();
        foreach (var item in created)
        {
            if (item.Provider.PageGuid != Guid.Empty)
                pageNodesByGuid[item.Provider.PageGuid] = item.Node;
            if (item.Provider.ParentGuid == Guid.Empty)
                _categoryRoots.Add(item.Node);
        }
        foreach (var item in created.Where(i => i.Provider.ParentGuid != Guid.Empty))
        {
            var parent = FindExtensionSettingsParent(item.Provider.ParentGuid, pageNodesByGuid, extensionsNode);
            parent?.Children.Add(item.Node);
            if (parent is not null)
                SortSettingsChildren(parent.Children);
        }
        foreach (var group in _categoryRoots)
            SortSettingsChildren(group.Children);
        SortSettingsRoots();
        if (_extensionPageBindings.Count > 0)
        {
            BuildSearchIndex();
            _filteredPageKeys.Clear();
            _pageKeys.Clear();
            CollectPageKeys(_categoryRoots, _pageKeys);
            _filteredPageKeys.AddRange(_pageKeys);
            CategoryTree.ItemsSource = null;
            CategoryTree.ItemsSource = _categoryRoots;
        }
    }

    private static void CollectPageKeys(IEnumerable<SettingsCategoryNode> nodes, List<string> keys)
    {
        foreach (var node in nodes)
        {
            if (node.PageKey is not null && !keys.Contains(node.PageKey, StringComparer.Ordinal))
                keys.Add(node.PageKey);
            CollectPageKeys(node.Children, keys);
        }
    }

    private static void SortSettingsChildren(ObservableCollection<SettingsCategoryNode> children)
    {
        if (children.Count < 2)
            return;
        var ordered = children.OrderBy(c => c.Order).ToList();
        for (int i = 0; i < ordered.Count; i++)
        {
            if (!ReferenceEquals(children[i], ordered[i]))
            {
                children.Clear();
                foreach (var child in ordered)
                    children.Add(child);
                return;
            }
        }
    }

    private void SortSettingsRoots()
    {
        var ordered = _categoryRoots.OrderBy(c => c.Order).ToList();
        _categoryRoots.Clear();
        foreach (var node in ordered)
            _categoryRoots.Add(node);
    }

    private SettingsCategoryNode? FindExtensionSettingsParent(Guid parentGuid, Dictionary<Guid, SettingsCategoryNode> pageNodesByGuid, SettingsCategoryNode? extensionsNode)
    {
        if (pageNodesByGuid.TryGetValue(parentGuid, out var extensionParent))
            return extensionParent;
        var key = parentGuid.ToString("D").ToUpperInvariant() switch
        {
            "66B8E553-3961-4B0D-8948-F399FA78A809" => "environment",
            "E380FC93-BACB-4125-8AF1-ADFAEA4D1307" => "decompiler",
            "3ABE6BCF-06FE-4D75-AFA0-1E75577D8BCD" => "compiler",
            "9B8D176A-7BEE-46B4-995A-727C82FF7DAF" => "disassembler",
            "48477544-423A-46CB-B9C4-AFBC73A1DBD3" => "disassembler",
            "E1BA254B-C5EA-4305-801A-9336BDFA33FB" => "codeeditor",
            "A5170115-EC2C-495E-BBAC-0A67E311CAF6" => "codeeditor",
            "A863FFDA-2AD2-4DB4-B5D4-B2363F3D450F" => "codeeditor",
            "DEFBC59F-8FB1-4DC1-8067-B006BE07B6DA" => "textviewer",
            "26FAD694-0964-476C-AA73-7EE94FBAFFA3" => "output",
            "6AF674BC-0AB4-4A0C-9F41-6F83ED992DAB" => "repl",
            "4A391B5A-8A9F-485E-9E48-76FEEAD0176B" => "repl",
            "7C275A4E-348E-4620-A292-60DAC69AFF7D" => "repl",
            "81B4DA71-3489-4A2D-BE18-9D0BA0D49E71" => "hexeditor",
            "1B88E778-3CF6-4E06-BCD1-12FC0E651089" => "hexeditor",
            "6C458D3B-4288-47F4-BD34-4F96AE98CEE6" => "hexeditor",
            _ => null,
        };
        if (key is not null && _groupNodes.TryGetValue(key, out var node))
            return node;
        _vm?.Output.Add(string.Format(Localization.T("Classic settings page parent '{0}' was not found; placing it under Extensions."), parentGuid), OutputLevel.Warning, "Extensions");
        return extensionsNode;
    }

    private void LogSettingsPageError(string title, Exception ex)
    {
        if (_vm is not null)
            _vm.Output.Add(string.Format(Localization.T("Settings page '{0}' failed: {1}"), title, ex.Message), OutputLevel.Warning, "Extensions");
        else
            Console.Error.WriteLine($"Settings page '{title}' failed: {ex.Message}");
    }

    private void CloseExtensionSettingsPages()
    {
        if (_extensionPagesClosed)
            return;
        _extensionPagesClosed = true;
        foreach (var binding in _extensionPageBindings)
        {
            try { binding.Provider.OnClosed(); }
            catch (Exception ex) { LogSettingsPageError(binding.Provider.Title, ex); }
        }
    }

    private void NotifyExtensionSettingsApplied()
    {
        foreach (var binding in _extensionPageBindings)
        {
            try { binding.Provider.OnAfterApply(); }
            catch (Exception ex) { LogSettingsPageError(binding.Provider.Title, ex); }
        }
    }

    private Control BuildExtensionPageControl(IAppSettingsPageProvider provider, object? view)
    {
        if (view is Control existing)
            return existing;
        var panel = new StackPanel();
        panel.Children.Add(new TextBlock { Text = provider.Title, FontSize = 20, FontWeight = FontWeight.SemiBold });
        var description = string.IsNullOrWhiteSpace(provider.Description)
            ? Localization.T("Settings contributed by an extension.")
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
        RefreshThemeComboItems();
        foreach (var preset in FontFamilyPresets)
        {
            EditorFontFamilyPresetCombo.Items.Add(preset);
            OutputFontFamilyPresetCombo.Items.Add(preset);
            HexFontFamilyPresetCombo.Items.Add(preset);
            UiFontFamilyPresetCombo.Items.Add(preset);
        }
        foreach (var size in FontSizes)
        {
            var text = size.ToString("0.#", CultureInfo.InvariantCulture);
            FontSizeCombo.Items.Add(text);
            OutputFontSizeCombo.Items.Add(text);
            HexFontSizeCombo.Items.Add(text);
            UiFontSizeCombo.Items.Add(text);
            ReplFontSizeCombo.Items.Add(text);
        }
    }

    private void RefreshThemeComboItems()
    {
        _themeChoices = ThemeManager.VisibleThemes.ToList();
        if (_working is not null && !_themeChoices.Any(t => ThemeManager.MatchesTheme(t, _working.Theme)))
        {
            var current = ThemeManager.FindTheme(_working.Theme) ?? ThemeManager.FindTheme(ThemeManager.CurrentThemeId);
            if (current is not null && !_themeChoices.Contains(current))
                _themeChoices.Add(current);
        }
        var previous = ThemeCombo.SelectedIndex;
        ThemeCombo.Items.Clear();
        foreach (var theme in _themeChoices)
            ThemeCombo.Items.Add(Localization.T(theme.DisplayName));
        if (previous >= 0 && previous < ThemeCombo.ItemCount)
            ThemeCombo.SelectedIndex = previous;
    }

    private int FindThemeChoiceIndex(string? theme)
    {
        if (string.IsNullOrWhiteSpace(theme))
            return 0;
        var idx = _themeChoices.FindIndex(t => ThemeManager.MatchesTheme(t, theme));
        return idx >= 0 ? idx : 0;
    }

    private void BuildCategoryTree()
    {
        void RegisterPage(SettingsCategoryNode parent, string title, string key, Control control)
        {
            if (string.IsNullOrEmpty(control.Name))
            {
                var pageName = "Page" + string.Join("", key.Split('.', StringSplitOptions.RemoveEmptyEntries)
                    .Select(part => char.ToUpperInvariant(part[0]) + part[1..]));
                control.Name = pageName;
            }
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

        SettingsCategoryNode SubGroup(SettingsCategoryNode parent, string title)
        {
            var node = new SettingsCategoryNode { Title = Localization.T(title), IconHint = IconForPageKey("", title) };
            parent.Children.Add(node);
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
        RegisterPage(compiler, "Visual Basic", "compiler.visualbasic", CreateVisualBasicCompilerPage());

        var editor = Group("Code Editor");
        RegisterPage(editor, "General", "codeeditor.general", PageCodeEditorGeneral);
        RegisterPage(editor, "Scroll Bars", "codeeditor.scrollbars", CreateCodeEditorScrollBarsPage("CodeEditor"));
        RegisterPage(editor, "Tabs", "codeeditor.tabs", PageCodeEditorTabs);
        RegisterPage(editor, "Advanced", "codeeditor.advanced", PageCodeEditorAdvanced);

        var viewer = Group("Text Viewer");
        RegisterPage(viewer, "General", "textviewer.general", PageTextViewerGeneral);
        RegisterPage(viewer, "Tabs", "textviewer.tabs", PageTextViewerTabs);
        RegisterPage(viewer, "Advanced", "textviewer.advanced", PageTextViewerAdvanced);

        var output = Group("Output Window");
        RegisterPage(output, "General", "output.general", PageOutputWindow);
        RegisterPage(output, "Scroll Bars", "output.scrollbars", CreateOutputScrollBarsPage());
        RegisterPage(output, "Tabs", "output.tabs", CreateOutputTabsPage());
        RegisterPage(output, "Advanced", "output.advanced", CreateOutputAdvancedPage());

        var explorer = Group("Assembly Explorer");
        RegisterPage(explorer, "General", "assemblerexplorer.general", PageAssemblyExplorer);

        var debugger = Group("Debugger");
        RegisterPage(debugger, "General", "debugger.general", PageDebugger);

        var baml = Group("BAML Decompiler");
        RegisterPage(baml, "General", "baml.general", PageBamlDecompiler);

        var repl = Group("REPL");
        var replCs = SubGroup(repl, "C# Interactive");
        RegisterPage(replCs, "General", "repl.general", PageRepl);
        RegisterPage(replCs, "Scroll Bars", "repl.scrollbars", CreateReplScrollBarsPage(false));
        RegisterPage(replCs, "Tabs", "repl.tabs", CreateReplTabsPage(false));
        RegisterPage(replCs, "Advanced", "repl.advanced", CreateReplAdvancedPage(false));
        var replVb = SubGroup(repl, "Visual Basic Interactive");
        RegisterPage(replVb, "General", "repl.visualbasic", CreateReplVisualBasicPage());
        RegisterPage(replVb, "Scroll Bars", "repl.visualbasic.scrollbars", CreateReplScrollBarsPage(true));
        RegisterPage(replVb, "Tabs", "repl.visualbasic.tabs", CreateReplTabsPage(true));
        RegisterPage(replVb, "Advanced", "repl.visualbasic.advanced", CreateReplAdvancedPage(true));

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
        RegisterPage(disassembler, "MASM", "disassembler.masm", CreateDisassemblerCodeStylePage("MASM", "DisassemblerMasmSettings", DisassemblySyntaxStyle.Masm));
        RegisterPage(disassembler, "NASM", "disassembler.nasm", CreateDisassemblerCodeStylePage("NASM", "DisassemblerNasmSettings", DisassemblySyntaxStyle.Nasm));
        RegisterPage(disassembler, "GAS (AT&T)", "disassembler.gas", CreateDisassemblerCodeStylePage("GAS (AT&T)", "DisassemblerGasSettings", DisassemblySyntaxStyle.Gas));

        // Per-language Code Editor pages (baseline C#/VB profile split).
        RegisterPage(editor, "C# — General", "codeeditor.csharp.general", CreateCodeEditorLanguageGeneralPage("C#", "CodeEditor"));
        RegisterPage(editor, "C# — Scroll Bars", "codeeditor.csharp.scrollbars", CreateCodeEditorScrollBarsPage("CodeEditor"));
        RegisterPage(editor, "C# — Tabs", "codeeditor.csharp.tabs", CreateCodeEditorLanguageTabsPage("C#", "CodeEditor"));
        RegisterPage(editor, "C# — Advanced", "codeeditor.csharp.advanced", CreateCodeEditorLanguageAdvancedPage("C#", "CodeEditor"));
        RegisterPage(editor, "VB — General", "codeeditor.visualbasic.general", CreateCodeEditorLanguageGeneralPage("VB", "CodeEditorVb"));
        RegisterPage(editor, "VB — Scroll Bars", "codeeditor.visualbasic.scrollbars", CreateCodeEditorScrollBarsPage("CodeEditorVb"));
        RegisterPage(editor, "VB — Tabs", "codeeditor.visualbasic.tabs", CreateCodeEditorLanguageTabsPage("VB", "CodeEditorVb"));
        RegisterPage(editor, "VB — Advanced", "codeeditor.visualbasic.advanced", CreateCodeEditorLanguageAdvancedPage("VB", "CodeEditorVb"));

        RegisterPage(viewer, "Scroll Bars", "textviewer.scrollbars", CreateTextViewerScrollBarsPage());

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

        _groupNodes["environment"] = env;
        _groupNodes["decompiler"] = dec;
        _groupNodes["compiler"] = compiler;
        _groupNodes["debugger"] = debugger;
        _groupNodes["mcp"] = mcp;
        _groupNodes["disassembler"] = disassembler;
        _groupNodes["textviewer"] = viewer;
        _groupNodes["codeeditor"] = editor;
        _groupNodes["repl"] = repl;
        _groupNodes["output"] = output;
        _groupNodes["assemblerexplorer"] = explorer;
        _groupNodes["baml"] = baml;
        _groupNodes["hexeditor"] = hex;
        _groupNodes["backgroundimage"] = background;
        _groupNodes["bookmarks"] = bookmarks;
        env.Order = 0;
        dec.Order = 1000;
        compiler.Order = 1500;
        debugger.Order = 2000;
        mcp.Order = 2000.3;
        disassembler.Order = 2500;
        viewer.Order = 3000;
        editor.Order = 4000;
        repl.Order = 5000;
        output.Order = 6000;
        explorer.Order = 7000;
        baml.Order = 8000;
        hex.Order = 9000;
        background.Order = 10000;
        bookmarks.Order = 11000;
        if (_nodesByKey.TryGetValue("extensions", out var extensionsRoot))
            extensionsRoot.Order = 12000;
        if (_nodesByKey.TryGetValue("about", out var aboutRoot))
            aboutRoot.Order = 13000;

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
            ToolTip.SetTip(cb, Localization.T(tooltip));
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
        panel.Children.Add(MakeOption("Open a new tab", nameof(AppSettings.DisassemblerOpenNewTab)));
        panel.Children.Add(MakeOption("Show instruction address", nameof(AppSettings.DisassemblerShowInstructionAddress)));
        panel.Children.Add(MakeOption("Show instruction bytes", nameof(AppSettings.DisassemblerShowInstructionBytes)));
        panel.Children.Add(MakeOption("Show IL code", nameof(AppSettings.DisassemblerShowILCode)));
        panel.Children.Add(MakeOption("Show code", nameof(AppSettings.DisassemblerShowCode)));
        panel.Children.Add(MakeOption("Empty line between basic blocks", nameof(AppSettings.DisassemblerEmptyLineBetweenBasicBlocks)));
        panel.Children.Add(MakeOption("Add labels", nameof(AppSettings.DisassemblerAddLabels)));
        panel.Children.Add(new TextBlock
        {
            Classes = { "hint" },
            Text = Localization.T("MASM, NASM and GAS (AT&T) code-style pages configure the full Iced formatter options used by the disassembly preview and Debugger disassembly pane."),
        });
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

    private DisassemblerSettings BuildDisassemblerSettingsFrom(AppSettings settings)
    {
        var style = Enum.TryParse<DisassemblySyntaxStyle>(settings.DisassemblerSyntax, true, out var parsed)
            ? parsed
            : DisassemblySyntaxStyle.Masm;
        var disassembler = new DisassemblerSettings
        {
            SyntaxStyle = style,
            ShowInstructionAddress = settings.DisassemblerShowInstructionAddress,
            ShowInstructionBytes = settings.DisassemblerShowInstructionBytes,
            ShowILCode = settings.DisassemblerShowILCode,
            ShowCode = settings.DisassemblerShowCode,
            EmptyLineBetweenBasicBlocks = settings.DisassemblerEmptyLineBetweenBasicBlocks,
            AddLabels = settings.DisassemblerAddLabels,
            OpenNewTab = settings.DisassemblerOpenNewTab,
            Masm = (settings.DisassemblerMasmSettings ?? DisassemblyCodeStyleSettings.CreateMasmDefaults()).Clone(),
            Nasm = (settings.DisassemblerNasmSettings ?? DisassemblyCodeStyleSettings.CreateNasmDefaults()).Clone(),
            Gas = (settings.DisassemblerGasSettings ?? DisassemblyCodeStyleSettings.CreateGasDefaults()).Clone(),
        };
        disassembler.Normalize();
        return disassembler;
    }

    private void UpdateDisassemblerPreview()
    {
        if (_disassemblerPreviewText is null)
            return;
        try
        {
            var settings = DataContext is AppSettings current ? current : _working;
            var disassembler = BuildDisassemblerSettingsFrom(settings);
            DisassemblerSettingsStore.Update(disassembler);
            _disassemblerPreviewText.Text = DisassemblyPreviewFormatter.FormatSample(disassembler);
        }
        catch
        {
            // preview rendering is best effort
        }
    }

    private Control CreateDisassemblerCodeStylePage(string title, string propertyPrefix, DisassemblySyntaxStyle style)
    {
        var panel = new StackPanel();
        panel.Children.Add(new TextBlock { Text = string.Format(Localization.T("{0} code style"), title), FontSize = 20, FontWeight = FontWeight.SemiBold });
        panel.Children.Add(new TextBlock
        {
            Text = string.Format(Localization.T("Iced formatter options for the {0} syntax. Changes apply to the live preview and to Debugger disassembly."), title),
            TextWrapping = TextWrapping.Wrap,
            Foreground = new SolidColorBrush(ThemeManager.Current.TextSecondary),
            FontSize = 12,
        });
        var preview = new SelectableTextBlock
        {
            FontFamily = new FontFamily("DejaVu Sans Mono, monospace"),
            FontSize = 12,
            TextWrapping = TextWrapping.NoWrap,
            Foreground = new SolidColorBrush(ThemeManager.Current.TextPrimary),
        };
        void UpdatePreview()
        {
            try
            {
                var settings = BuildDisassemblerSettingsFrom(_working);
                settings.SyntaxStyle = style;
                preview.Text = DisassemblyPreviewFormatter.FormatSample(settings);
            }
            catch
            {
                preview.Text = "";
            }
        }
        void Hook(Control control)
        {
            switch (control)
            {
                case CheckBox cb: cb.IsCheckedChanged += (_, _) => UpdatePreview(); break;
                case ComboBox combo: combo.SelectionChanged += (_, _) => UpdatePreview(); break;
                case TextBox box: box.TextChanged += (_, _) => UpdatePreview(); break;
                case NumericUpDown num: num.ValueChanged += (_, _) => UpdatePreview(); break;
            }
        }
        T Bound<T>(T control, string property) where T : Control
        {
            var path = propertyPrefix + "." + property;
            if (control is CheckBox cb)
                cb.Bind(ToggleButton.IsCheckedProperty, new Binding(path) { Mode = BindingMode.TwoWay });
            else if (control is TextBox tb)
                tb.Bind(TextBox.TextProperty, new Binding(path) { Mode = BindingMode.TwoWay });
            else if (control is NumericUpDown num)
                num.Bind(NumericUpDown.ValueProperty, new Binding(path) { Mode = BindingMode.TwoWay });
            else if (control is ComboBox combo)
                combo.Bind(ComboBox.SelectedIndexProperty, new Binding(path) { Mode = BindingMode.TwoWay });
            Hook(control);
            return control;
        }
        Control BoolOption(string label, string property) =>
            Bound(new CheckBox { Content = Localization.T(label), MinHeight = 24 }, property);
        Control TextOption(string label, string property, string placeholder = "", double width = 220) =>
            Row(label, Bound(new TextBox { Width = width, PlaceholderText = string.IsNullOrEmpty(placeholder) ? "" : Localization.T(placeholder), MinHeight = 28 }, property));
        Control NumberOption(string label, string property, decimal min, decimal max, string format = "0") =>
            Row(label, Bound(new NumericUpDown { Width = 130, Minimum = min, Maximum = max, Increment = 1, FormatString = format }, property));
        Control ComboOption(string label, string property, params string[] items)
        {
            var combo = new ComboBox { Width = 220, ItemsSource = items.Select(Localization.T).ToArray() };
            return Row(label, Bound(combo, property));
        }

        panel.Children.Add(new TextBlock { Classes = { "section" }, Text = Localization.T("Case") });
        panel.Children.Add(BoolOption("Upper-case prefixes", "UppercasePrefixes"));
        panel.Children.Add(BoolOption("Upper-case mnemonics", "UppercaseMnemonics"));
        panel.Children.Add(BoolOption("Upper-case registers", "UppercaseRegisters"));
        panel.Children.Add(BoolOption("Upper-case keywords", "UppercaseKeywords"));
        panel.Children.Add(BoolOption("Upper-case decorators", "UppercaseDecorators"));
        panel.Children.Add(BoolOption("Upper-case everything", "UppercaseAll"));
        panel.Children.Add(BoolOption("Upper-case hex digits", "UppercaseHex"));

        panel.Children.Add(new TextBlock { Classes = { "section" }, Text = Localization.T("Spacing and layout") });
        panel.Children.Add(NumberOption("First operand column (0 = after mnemonic)", "FirstOperandCharIndex", 0, 100));
        panel.Children.Add(NumberOption("Tab size (0 = use spaces)", "TabSize", 0, 60));
        panel.Children.Add(BoolOption("Space after operand separator", "SpaceAfterOperandSeparator"));
        panel.Children.Add(BoolOption("Space after memory bracket", "SpaceAfterMemoryBracket"));
        panel.Children.Add(BoolOption("Space between memory add operators", "SpaceBetweenMemoryAddOperators"));
        panel.Children.Add(BoolOption("Space between memory mul operators", "SpaceBetweenMemoryMulOperators"));
        panel.Children.Add(BoolOption("Scale before index", "ScaleBeforeIndex"));
        panel.Children.Add(BoolOption("Always show scale", "AlwaysShowScale"));
        panel.Children.Add(BoolOption("Always show segment register", "AlwaysShowSegmentRegister"));
        panel.Children.Add(BoolOption("Show zero displacements", "ShowZeroDisplacements"));

        panel.Children.Add(new TextBlock { Classes = { "section" }, Text = Localization.T("Number formatting") });
        panel.Children.Add(ComboOption("Number base", "NumberBaseIndex", "Hexadecimal", "Decimal", "Octal", "Binary"));
        panel.Children.Add(TextOption("Hex prefix", "HexPrefix", "e.g. 0x"));
        panel.Children.Add(TextOption("Hex suffix", "HexSuffix", "e.g. h"));
        panel.Children.Add(NumberOption("Hex digit group size", "HexDigitGroupSize", 0, 16));
        panel.Children.Add(TextOption("Decimal prefix", "DecimalPrefix"));
        panel.Children.Add(TextOption("Decimal suffix", "DecimalSuffix"));
        panel.Children.Add(NumberOption("Decimal digit group size", "DecimalDigitGroupSize", 0, 16));
        panel.Children.Add(TextOption("Octal prefix", "OctalPrefix"));
        panel.Children.Add(TextOption("Octal suffix", "OctalSuffix"));
        panel.Children.Add(NumberOption("Octal digit group size", "OctalDigitGroupSize", 0, 16));
        panel.Children.Add(TextOption("Binary prefix", "BinaryPrefix"));
        panel.Children.Add(TextOption("Binary suffix", "BinarySuffix"));
        panel.Children.Add(NumberOption("Binary digit group size", "BinaryDigitGroupSize", 0, 16));
        panel.Children.Add(TextOption("Digit separator", "DigitSeparator", "e.g. _"));
        panel.Children.Add(BoolOption("Leading zeroes", "LeadingZeroes"));
        panel.Children.Add(BoolOption("Small hex numbers in decimal", "SmallHexNumbersInDecimal"));
        panel.Children.Add(BoolOption("Add leading zero to hex numbers", "AddLeadingZeroToHexNumbers"));
        panel.Children.Add(BoolOption("Branch leading zeroes", "BranchLeadingZeroes"));
        panel.Children.Add(BoolOption("Signed immediate operands", "SignedImmediateOperands"));
        panel.Children.Add(BoolOption("Signed memory displacements", "SignedMemoryDisplacements"));
        panel.Children.Add(BoolOption("Displacement leading zeroes", "DisplacementLeadingZeroes"));

        panel.Children.Add(new TextBlock { Classes = { "section" }, Text = Localization.T("Operands and syntax") });
        panel.Children.Add(ComboOption("Memory size", "MemorySizeOptionsIndex", "Default", "Always", "Minimum", "Never"));
        panel.Children.Add(BoolOption("RIP-relative addresses", "RipRelativeAddresses"));
        panel.Children.Add(BoolOption("Show branch size", "ShowBranchSize"));
        panel.Children.Add(BoolOption("Use pseudo operations", "UsePseudoOps"));
        panel.Children.Add(BoolOption("Show symbol address", "ShowSymbolAddress"));
        panel.Children.Add(BoolOption("GAS: naked registers", "GasNakedRegisters"));
        panel.Children.Add(BoolOption("GAS: show mnemonic size suffix", "GasShowMnemonicSizeSuffix"));
        panel.Children.Add(BoolOption("GAS: space after memory operand comma", "GasSpaceAfterMemoryOperandComma"));
        panel.Children.Add(BoolOption("MASM: add DS segment prefix in 32-bit code", "MasmAddDsPrefix32"));
        panel.Children.Add(BoolOption("MASM: symbol displacement in brackets", "MasmSymbolDisplInBrackets"));
        panel.Children.Add(BoolOption("MASM: displacement in brackets", "MasmDisplInBrackets"));
        panel.Children.Add(BoolOption("NASM: show sign-extended immediate size", "NasmShowSignExtendedImmediateSize"));

        panel.Children.Add(new TextBlock { Classes = { "section" }, Text = Localization.T("Preview") });
        panel.Children.Add(new Border
        {
            Background = new SolidColorBrush(ThemeManager.Current.CodeBackground),
            BorderBrush = new SolidColorBrush(ThemeManager.Current.Border),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(10, 8),
            Child = preview,
        });
        UpdatePreview();
        return WrapPage(panel);
    }

    private Control CreateTextViewerScrollBarsPage()
    {
        var panel = new StackPanel();
        panel.Children.Add(new TextBlock { Text = Localization.T("Text Viewer — Scroll Bars"), FontSize = 20, FontWeight = FontWeight.SemiBold });
        panel.Children.Add(new TextBlock
        {
            Text = Localization.T("Show or hide the horizontal and vertical scroll bars of the read-only document viewer."),
            TextWrapping = TextWrapping.Wrap,
            Foreground = new SolidColorBrush(ThemeManager.Current.TextSecondary),
            FontSize = 12,
        });
        panel.Children.Add(BoundCheckBox("Horizontal scroll bar", nameof(AppSettings.TextViewerHorizontalScrollBar)));
        panel.Children.Add(BoundCheckBox("Vertical scroll bar", nameof(AppSettings.TextViewerVerticalScrollBar)));
        return WrapPage(panel);
    }

    private Control CreateCodeEditorScrollBarsPage(string prefix)
    {
        var panel = new StackPanel();
        panel.Children.Add(new TextBlock { Text = Localization.T("Code Editor — Scroll Bars"), FontSize = 20, FontWeight = FontWeight.SemiBold });
        panel.Children.Add(new TextBlock
        {
            Text = Localization.T("Show or hide the horizontal and vertical scroll bars of the editable code editor."),
            TextWrapping = TextWrapping.Wrap,
            Foreground = new SolidColorBrush(ThemeManager.Current.TextSecondary),
            FontSize = 12,
        });
        panel.Children.Add(BoundCheckBox("Horizontal scroll bar", prefix + "HorizontalScrollBar"));
        panel.Children.Add(BoundCheckBox("Vertical scroll bar", prefix + "VerticalScrollBar"));
        return WrapPage(panel);
    }

    private Control CreateCodeEditorLanguageGeneralPage(string language, string prefix)
    {
        var panel = new StackPanel();
        panel.Children.Add(new TextBlock { Text = string.Format(Localization.T("Code Editor — {0} — General"), language), FontSize = 20, FontWeight = FontWeight.SemiBold });
        panel.Children.Add(new TextBlock
        {
            Text = string.Format(Localization.T("General display options for the editable {0} code editor."), language),
            TextWrapping = TextWrapping.Wrap,
            Foreground = new SolidColorBrush(ThemeManager.Current.TextSecondary),
            FontSize = 12,
        });
        panel.Children.Add(BoundCheckBox("Use virtual space", prefix + "UseVirtualSpace"));
        panel.Children.Add(BoundCheckBox("Word wrap", prefix + "WordWrap"));
        panel.Children.Add(BoundCheckBox("Word wrap visual glyphs", prefix + "WordWrapVisualGlyphs"));
        panel.Children.Add(BoundCheckBox("Show line numbers", prefix + "ShowLineNumbers"));
        panel.Children.Add(BoundCheckBox("Highlight current line", prefix + "HighlightCurrentLine"));
        panel.Children.Add(BoundCheckBox("Cut or copy blank line if no selection", prefix + "CutOrCopyBlankLineIfNoSelection"));
        panel.Children.Add(BoundCheckBox("Display URLs as hyperlinks", prefix + "DisplayUrlsAsHyperlinks"));
        panel.Children.Add(BoundCheckBox("Allow scrolling below the document", prefix + "AllowScrollBelowDocument"));
        panel.Children.Add(BoundCheckBox("Enable hyperlinks", prefix + "EnableHyperlinks"));
        panel.Children.Add(BoundCheckBox("Ctrl+mouse wheel zoom", prefix + "MouseWheelZoom"));
        panel.Children.Add(BoundCheckBox("Show zoom control", prefix + "ShowZoomControl"));
        panel.Children.Add(BoundCheckBox("Line separators", prefix + "LineSeparators"));
        return WrapPage(panel);
    }

    private Control CreateCodeEditorLanguageTabsPage(string language, string prefix)
    {
        var panel = new StackPanel();
        panel.Children.Add(new TextBlock { Text = string.Format(Localization.T("Code Editor — {0} — Tabs"), language), FontSize = 20, FontWeight = FontWeight.SemiBold });
        panel.Children.Add(Row("Tab size (1–60)", BoundNumber(prefix + "TabSize", 1, 60, 1, "0")));
        panel.Children.Add(Row("Indentation size (1–16)", BoundNumber(prefix + "IndentationSize", 1, 16, 1, "0")));
        panel.Children.Add(BoundCheckBox("Convert tabs to spaces", prefix + "ConvertTabsToSpaces"));
        return WrapPage(panel);
    }

    private Control CreateCodeEditorLanguageAdvancedPage(string language, string prefix)
    {
        var panel = new StackPanel();
        panel.Children.Add(new TextBlock { Text = string.Format(Localization.T("Code Editor — {0} — Advanced"), language), FontSize = 20, FontWeight = FontWeight.SemiBold });
        panel.Children.Add(new TextBlock
        {
            Text = Localization.T("Advanced editor features, block structure, whitespace visibility and margins."),
            TextWrapping = TextWrapping.Wrap,
            Foreground = new SolidColorBrush(ThemeManager.Current.TextSecondary),
            FontSize = 12,
        });
        panel.Children.Add(new TextBlock { Classes = { "section" }, Text = Localization.T("Highlighting") });
        panel.Children.Add(BoundCheckBox("Highlight references", prefix + "HighlightReferences"));
        panel.Children.Add(BoundCheckBox("Highlight related keywords", prefix + "HighlightRelatedKeywords"));
        panel.Children.Add(BoundCheckBox("Highlight matching brace", prefix + "BraceMatching"));
        panel.Children.Add(BoundCheckBox("Line separators", prefix + "LineSeparators"));
        panel.Children.Add(BoundCheckBox("Show block structure", prefix + "ShowBlockStructure"));
        panel.Children.Add(Row("Block structure line kind", BoundCombo(prefix + "BlockStructureLineKind", "Solid lines", "Dashed lines (1px)", "Dashed lines (2px)", "Dashed lines (3px)", "Dashed lines (4px)")));
        panel.Children.Add(BoundCheckBox("Compress empty or whitespace lines", prefix + "CompressEmptyOrWhitespaceLines"));
        panel.Children.Add(BoundCheckBox("Compress lines without alphanumeric characters", prefix + "CompressNonLetterLines"));
        panel.Children.Add(BoundCheckBox("Minimum line spacing", prefix + "MinimumLineSpacing"));
        panel.Children.Add(BoundCheckBox("Show spaces", prefix + "ShowSpaces"));
        panel.Children.Add(BoundCheckBox("Show tabs", prefix + "ShowTabs"));
        panel.Children.Add(BoundCheckBox("Show end of line", prefix + "ShowEndOfLine"));
        panel.Children.Add(new TextBlock { Classes = { "section" }, Text = Localization.T("Margins and zoom") });
        panel.Children.Add(BoundCheckBox("Show selection margin", prefix + "SelectionMargin"));
        panel.Children.Add(BoundCheckBox("Show glyph margin", prefix + "GlyphMargin"));
        panel.Children.Add(BoundCheckBox("Force ClearType if needed", prefix + "ForceClearTypeIfNeeded"));
        return WrapPage(panel);
    }

    private Control CreateVisualBasicCompilerPage()
    {
        var panel = new StackPanel();
        panel.Children.Add(new TextBlock { Text = Localization.T("Visual Basic"), FontSize = 20, FontWeight = FontWeight.SemiBold });
        panel.Children.Add(new TextBlock
        {
            Text = Localization.T("Roslyn Visual Basic compiler options used by the VB compile path."),
            TextWrapping = TextWrapping.Wrap,
            Foreground = new SolidColorBrush(ThemeManager.Current.TextSecondary),
            FontSize = 12,
        });
        panel.Children.Add(Row("Preprocessor symbols", BoundTextBox(nameof(AppSettings.VisualBasicCompilerPreprocessorSymbols), "TRACE;MY_SYMBOL", 380)));
        panel.Children.Add(new TextBlock
        {
            Classes = { "hint" },
            Text = Localization.T("Conditional compilation symbols separated by ';' or ', '. Key=Value pairs are allowed."),
        });
        panel.Children.Add(new TextBlock { Classes = { "section" }, Text = Localization.T("Compilation") });
        panel.Children.Add(BoundCheckBox("Optimize (release builds)", nameof(AppSettings.VisualBasicCompilerOptimize)));
        panel.Children.Add(new TextBlock { Classes = { "section" }, Text = Localization.T("Language options") });
        panel.Children.Add(BoundCheckBox("Option Explicit", nameof(AppSettings.VisualBasicCompilerOptionExplicit)));
        panel.Children.Add(BoundCheckBox("Option Infer", nameof(AppSettings.VisualBasicCompilerOptionInfer)));
        panel.Children.Add(BoundCheckBox("Option Strict", nameof(AppSettings.VisualBasicCompilerOptionStrict)));
        panel.Children.Add(BoundCheckBox("Option Compare Binary", nameof(AppSettings.VisualBasicCompilerOptionCompareBinary)));
        panel.Children.Add(BoundCheckBox("Embed Visual Basic runtime", nameof(AppSettings.VisualBasicCompilerEmbedVbRuntime)));
        return WrapPage(panel);
    }

    private Control CreateOutputScrollBarsPage()
    {
        var panel = new StackPanel();
        panel.Children.Add(new TextBlock { Text = Localization.T("Output Window — Scroll Bars"), FontSize = 20, FontWeight = FontWeight.SemiBold });
        panel.Children.Add(BoundCheckBox("Horizontal scroll bar", nameof(AppSettings.OutputHorizontalScrollBar)));
        panel.Children.Add(BoundCheckBox("Vertical scroll bar", nameof(AppSettings.OutputVerticalScrollBar)));
        return WrapPage(panel);
    }

    private Control CreateOutputTabsPage()
    {
        var panel = new StackPanel();
        panel.Children.Add(new TextBlock { Text = Localization.T("Output Window — Tabs"), FontSize = 20, FontWeight = FontWeight.SemiBold });
        panel.Children.Add(Row("Tab size (1–60)", BoundNumber(nameof(AppSettings.OutputTabSize), 1, 60, 1, "0")));
        panel.Children.Add(Row("Indentation size (1–16)", BoundNumber(nameof(AppSettings.OutputIndentationSize), 1, 16, 1, "0")));
        panel.Children.Add(BoundCheckBox("Convert tabs to spaces", nameof(AppSettings.OutputConvertTabsToSpaces)));
        return WrapPage(panel);
    }

    private Control CreateOutputAdvancedPage()
    {
        var panel = new StackPanel();
        panel.Children.Add(new TextBlock { Text = Localization.T("Output Window — Advanced"), FontSize = 20, FontWeight = FontWeight.SemiBold });
        panel.Children.Add(new TextBlock { Classes = { "section" }, Text = Localization.T("Highlighting") });
        panel.Children.Add(BoundCheckBox("Highlight references", nameof(AppSettings.OutputHighlightReferences)));
        panel.Children.Add(BoundCheckBox("Highlight related keywords", nameof(AppSettings.OutputHighlightRelatedKeywords)));
        panel.Children.Add(BoundCheckBox("Highlight matching brace", nameof(AppSettings.OutputBraceMatching)));
        panel.Children.Add(BoundCheckBox("Line separators", nameof(AppSettings.OutputLineSeparators)));
        panel.Children.Add(BoundCheckBox("Show block structure", nameof(AppSettings.OutputShowBlockStructure)));
        panel.Children.Add(Row("Block structure line kind", BoundCombo(nameof(AppSettings.OutputBlockStructureLineKind), "Solid lines", "Dashed lines (1px)", "Dashed lines (2px)", "Dashed lines (3px)", "Dashed lines (4px)")));
        panel.Children.Add(BoundCheckBox("Compress empty or whitespace lines", nameof(AppSettings.OutputCompressEmptyOrWhitespaceLines)));
        panel.Children.Add(BoundCheckBox("Compress lines without alphanumeric characters", nameof(AppSettings.OutputCompressNonLetterLines)));
        panel.Children.Add(BoundCheckBox("Minimum line spacing", nameof(AppSettings.OutputMinimumLineSpacing)));
        panel.Children.Add(new TextBlock { Classes = { "section" }, Text = Localization.T("Margins and zoom") });
        panel.Children.Add(BoundCheckBox("Show selection margin", nameof(AppSettings.OutputSelectionMargin)));
        panel.Children.Add(BoundCheckBox("Show glyph margin", nameof(AppSettings.OutputGlyphMargin)));
        panel.Children.Add(BoundCheckBox("Ctrl+mouse wheel zoom", nameof(AppSettings.OutputMouseWheelZoom)));
        panel.Children.Add(BoundCheckBox("Show zoom control", nameof(AppSettings.OutputShowZoomControl)));
        panel.Children.Add(BoundCheckBox("Word wrap visual glyphs", nameof(AppSettings.OutputWordWrapVisualGlyphs)));
        panel.Children.Add(BoundCheckBox("Display URLs as hyperlinks", nameof(AppSettings.OutputDisplayUrlsAsHyperlinks)));
        panel.Children.Add(BoundCheckBox("Cut or copy blank line if no selection", nameof(AppSettings.OutputCutOrCopyBlankLineIfNoSelection)));
        panel.Children.Add(BoundCheckBox("Force ClearType if needed", nameof(AppSettings.OutputForceClearTypeIfNeeded)));
        return WrapPage(panel);
    }

    private Control CreateReplScrollBarsPage(bool visualBasic)
    {
        var prefix = visualBasic ? "ReplVb" : "Repl";
        var panel = new StackPanel();
        panel.Children.Add(new TextBlock { Text = string.Format(Localization.T("{0} — Scroll Bars"), visualBasic ? Localization.T("Visual Basic Interactive") : Localization.T("C# Interactive")), FontSize = 20, FontWeight = FontWeight.SemiBold });
        panel.Children.Add(BoundCheckBox("Horizontal scroll bar", prefix + "HorizontalScrollBar"));
        panel.Children.Add(BoundCheckBox("Vertical scroll bar", prefix + "VerticalScrollBar"));
        return WrapPage(panel);
    }

    private Control CreateReplTabsPage(bool visualBasic)
    {
        var prefix = visualBasic ? "ReplVb" : "Repl";
        var panel = new StackPanel();
        panel.Children.Add(new TextBlock { Text = string.Format(Localization.T("{0} — Tabs"), visualBasic ? Localization.T("Visual Basic Interactive") : Localization.T("C# Interactive")), FontSize = 20, FontWeight = FontWeight.SemiBold });
        var tabProp = visualBasic ? "ReplVbTabSize" : "ReplTabSize";
        var indentProp = visualBasic ? "ReplVbIndentationSize" : "ReplIndentationSize";
        panel.Children.Add(Row("Tab size (1–60)", BoundNumber(tabProp, 1, 60, 1, "0")));
        panel.Children.Add(Row("Indentation size (1–16)", BoundNumber(indentProp, 1, 16, 1, "0")));
        panel.Children.Add(BoundCheckBox("Convert tabs to spaces", prefix + "ConvertTabsToSpaces"));
        return WrapPage(panel);
    }

    private Control CreateReplAdvancedPage(bool visualBasic)
    {
        var prefix = visualBasic ? "ReplVb" : "Repl";
        var panel = new StackPanel();
        panel.Children.Add(new TextBlock { Text = string.Format(Localization.T("{0} — Advanced"), visualBasic ? Localization.T("Visual Basic Interactive") : Localization.T("C# Interactive")), FontSize = 20, FontWeight = FontWeight.SemiBold });
        panel.Children.Add(new TextBlock { Classes = { "section" }, Text = Localization.T("Highlighting") });
        panel.Children.Add(BoundCheckBox("Highlight references", prefix + "HighlightReferences"));
        panel.Children.Add(BoundCheckBox("Highlight related keywords", prefix + "HighlightRelatedKeywords"));
        panel.Children.Add(BoundCheckBox("Highlight matching brace", prefix + "BraceMatching"));
        panel.Children.Add(BoundCheckBox("Line separators", prefix + "LineSeparators"));
        panel.Children.Add(BoundCheckBox("Show block structure", prefix + "ShowBlockStructure"));
        panel.Children.Add(Row("Block structure line kind", BoundCombo(prefix + "BlockStructureLineKind", "Solid lines", "Dashed lines (1px)", "Dashed lines (2px)", "Dashed lines (3px)", "Dashed lines (4px)")));
        panel.Children.Add(BoundCheckBox("Compress empty or whitespace lines", prefix + "CompressEmptyOrWhitespaceLines"));
        panel.Children.Add(BoundCheckBox("Compress lines without alphanumeric characters", prefix + "CompressNonLetterLines"));
        panel.Children.Add(BoundCheckBox("Minimum line spacing", prefix + "MinimumLineSpacing"));
        panel.Children.Add(new TextBlock { Classes = { "section" }, Text = Localization.T("Margins and zoom") });
        panel.Children.Add(BoundCheckBox("Show selection margin", prefix + "SelectionMargin"));
        panel.Children.Add(BoundCheckBox("Show glyph margin", prefix + "GlyphMargin"));
        panel.Children.Add(BoundCheckBox("Ctrl+mouse wheel zoom", prefix + "MouseWheelZoom"));
        panel.Children.Add(BoundCheckBox("Show zoom control", prefix + "ShowZoomControl"));
        panel.Children.Add(BoundCheckBox("Force ClearType if needed", prefix + "ForceClearTypeIfNeeded"));
        return WrapPage(panel);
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
        panel.Children.Add(new TextBlock { Text = Localization.T("Hex Editor background images are configured on the Background Image page using the Hex Editor profile."), TextWrapping = TextWrapping.Wrap, Foreground = new SolidColorBrush(ThemeManager.Current.TextMuted), FontSize = 11.5 });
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
        panel.Children.Add(new TextBlock { Text = Localization.T("Group size"), FontSize = 12.5, FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 8, 0, 2) });
        panel.Children.Add(BoundCombo(nameof(AppSettings.DebuggerMemoryGroupSizeIndex), "No grouping", "4 bytes", "8 bytes"));
        panel.Children.Add(new TextBlock { Text = Localization.T("Font"), FontSize = 12.5, FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 8, 0, 2) });
        var fontRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var fontBox = BoundTextBox(nameof(AppSettings.DebuggerMemoryFontFamily), "Font family list", 380);
        var pick = new Button { Content = Localization.T("Pick Font…"), Classes = { "secondary" } };
        pick.Click += async (_, _) => await PickFontIntoAsync(fontBox, family => ((AppSettings)DataContext!).DebuggerMemoryFontFamily = family);
        fontRow.Children.Add(fontBox);
        fontRow.Children.Add(pick);
        panel.Children.Add(fontRow);
        panel.Children.Add(Row("Font size", BoundNumber(nameof(AppSettings.DebuggerMemoryFontSize), 1, 200, 0.5m, "0.##")));
        panel.Children.Add(BoundCheckBox("Apply background image to the Hex Editor / Debugger Memory window", nameof(AppSettings.BackgroundImageApplyToHexViewer)));
        return WrapPage(panel);
    }

    private Control CreateBackgroundImagePage()
    {
        var panel = new StackPanel();
        panel.Children.Add(new TextBlock { Text = Localization.T("Background Image"), FontSize = 20, FontWeight = FontWeight.SemiBold });
        panel.Children.Add(new TextBlock
        {
            Text = Localization.T("Shows configurable images behind the text viewer, REPL, code editor, output window and hex editor. Images can be files or folders; prefix an entry with options such as d|path, l|path or theme=Dark|path to filter by theme."),
            TextWrapping = TextWrapping.Wrap,
            Foreground = new SolidColorBrush(ThemeManager.Current.TextSecondary),
            FontSize = 12,
            MaxWidth = 640,
        });
        var profileRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        profileRow.Children.Add(new TextBlock { Text = Localization.T("Target profile"), Width = 190, VerticalAlignment = VerticalAlignment.Center, FontSize = 12 });
        _backgroundProfileCombo = new ComboBox { Width = 280 };
        _backgroundProfileCombo.SelectionChanged += (_, _) => SelectBackgroundProfile(_backgroundProfileCombo.SelectedIndex);
        profileRow.Children.Add(_backgroundProfileCombo);
        panel.Children.Add(profileRow);

        _backgroundProfileEditor = new StackPanel { Spacing = 6 };
        panel.Children.Add(_backgroundProfileEditor);

        _backgroundPreview = new BackgroundImagePreviewControl();
        panel.Children.Add(new TextBlock { Classes = { "section" }, Text = Localization.T("Preview") });
        panel.Children.Add(_backgroundPreview);
        _backgroundPreviewStatus = new TextBlock
        {
            FontSize = 11.5,
            Foreground = new SolidColorBrush(ThemeManager.Current.TextMuted),
            TextWrapping = TextWrapping.Wrap,
        };
        panel.Children.Add(_backgroundPreviewStatus);
        panel.Children.Add(new TextBlock
        {
            Classes = { "hint" },
            Text = Localization.T("Settings are applied live when you press OK. Each profile targets its matching viewer surface; Default is the fallback for any other text surface."),
        });
        RefreshBackgroundProfileCombo();
        return WrapPage(panel);
    }

    private void RefreshBackgroundProfileCombo()
    {
        if (_backgroundProfileCombo is null)
            return;
        var profiles = _working.BackgroundImageProfiles ??= BackgroundImageProfileSettings.CreateDefaultProfiles();
        var selectedId = _selectedBackgroundProfile?.Id ?? BackgroundImageProfileSettings.DocumentViewerId;
        _backgroundProfileCombo.Items.Clear();
        int selectedIndex = 0;
        for (int i = 0; i < profiles.Count; i++)
        {
            var p = profiles[i];
            var label = Localization.T(BackgroundImageProfileSettings.DisplayNames.TryGetValue(p.Id, out var dn) ? dn : p.Id);
            _backgroundProfileCombo.Items.Add(label);
            if (string.Equals(p.Id, selectedId, StringComparison.Ordinal))
                selectedIndex = i;
        }
        _updatingBackgroundProfile = true;
        try { _backgroundProfileCombo.SelectedIndex = Math.Clamp(selectedIndex, 0, Math.Max(0, profiles.Count - 1)); }
        finally { _updatingBackgroundProfile = false; }
        SelectBackgroundProfile(_backgroundProfileCombo.SelectedIndex);
    }

    private void SelectBackgroundProfile(int index)
    {
        if (_updatingBackgroundProfile || _backgroundProfileCombo is null || _backgroundProfileEditor is null)
            return;
        var profiles = _working.BackgroundImageProfiles ??= BackgroundImageProfileSettings.CreateDefaultProfiles();
        if (index < 0 || index >= profiles.Count)
            index = 0;
        if (profiles.Count == 0)
            return;
        _selectedBackgroundProfile = profiles[index];
        RebuildBackgroundProfileEditor(_selectedBackgroundProfile);
        RefreshBackgroundPreview();
    }

    private void RebuildBackgroundProfileEditor(BackgroundImageProfileSettings profile)
    {
        if (_backgroundProfileEditor is null)
            return;
        _backgroundProfileEditor.Children.Clear();
        _backgroundImagesBox = null;

        void Refresh() => RefreshBackgroundPreview();
        CheckBox Check(string label, string property)
        {
            var cb = new CheckBox { Content = Localization.T(label), MinHeight = 24 };
            cb.Bind(ToggleButton.IsCheckedProperty, new Binding(property) { Source = profile, Mode = BindingMode.TwoWay });
            cb.IsCheckedChanged += (_, _) => Refresh();
            return cb;
        }
        NumericUpDown Number(string property, decimal min, decimal max, decimal inc, string format = "0.##")
        {
            var num = new NumericUpDown { Width = 130, Minimum = min, Maximum = max, Increment = inc, FormatString = format };
            num.Bind(NumericUpDown.ValueProperty, new Binding(property) { Source = profile, Mode = BindingMode.TwoWay });
            num.ValueChanged += (_, _) => Refresh();
            return num;
        }
        ComboBox Combo(string property, params string[] items)
        {
            var combo = new ComboBox { Width = 220, ItemsSource = items.Select(Localization.T).ToArray() };
            combo.Bind(ComboBox.SelectedIndexProperty, new Binding(property) { Source = profile, Mode = BindingMode.TwoWay });
            combo.SelectionChanged += (_, _) => Refresh();
            return combo;
        }

        _backgroundProfileEditor.Children.Add(Check("Enable this background", nameof(BackgroundImageProfileSettings.IsEnabled)));
        _backgroundProfileEditor.Children.Add(Check("Random image order", nameof(BackgroundImageProfileSettings.IsRandom)));
        _backgroundProfileEditor.Children.Add(Row("Interval (seconds)", Number(nameof(BackgroundImageProfileSettings.IntervalSeconds), 0, 86400, 30, "0")));

        _backgroundProfileEditor.Children.Add(new TextBlock { Classes = { "section" }, Text = Localization.T("Images and folders") });
        _backgroundImagesBox = new TextBox
        {
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            MinHeight = 84,
            MaxHeight = 140,
            Width = 520,
            HorizontalAlignment = HorizontalAlignment.Left,
            PlaceholderText = Localization.T("One image file or folder per line (optional theme filter: d|path, l|path, theme=Dark|path)"),
            Text = string.Join(Environment.NewLine, profile.Images),
        };
        _backgroundImagesBox.TextChanged += (_, _) =>
        {
            if (_updatingBackgroundProfile || _selectedBackgroundProfile is null || _backgroundImagesBox is null)
                return;
            _selectedBackgroundProfile.Images = (_backgroundImagesBox.Text ?? "")
                .Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(s => s.Trim())
                .Where(s => s.Length > 0)
                .ToList();
            RefreshBackgroundPreview();
        };
        _backgroundProfileEditor.Children.Add(_backgroundImagesBox);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        var pickImages = new Button { Content = Localization.T("Add Images…"), Classes = { "secondary" }, MinHeight = 26 };
        pickImages.Click += async (_, _) => await PickBackgroundImagesAsync();
        var pickFolder = new Button { Content = Localization.T("Add Folder…"), Classes = { "secondary" }, MinHeight = 26 };
        pickFolder.Click += async (_, _) => await PickBackgroundFolderAsync();
        var reset = new Button { Content = Localization.T("Reset"), Classes = { "secondary" }, MinHeight = 26 };
        reset.Click += (_, _) =>
        {
            if (_selectedBackgroundProfile is null)
                return;
            var defaults = new BackgroundImageProfileSettings { Id = _selectedBackgroundProfile.Id };
            var keepImages = _selectedBackgroundProfile.Images;
            _selectedBackgroundProfile.CopyFrom(defaults);
            _selectedBackgroundProfile.Images = keepImages;
            RebuildBackgroundProfileEditor(_selectedBackgroundProfile);
            RefreshBackgroundPreview();
        };
        buttons.Children.Add(pickImages);
        buttons.Children.Add(pickFolder);
        buttons.Children.Add(reset);
        _backgroundProfileEditor.Children.Add(buttons);

        _backgroundProfileEditor.Children.Add(new TextBlock { Classes = { "section" }, Text = Localization.T("Layout") });
        _backgroundProfileEditor.Children.Add(Row("Opacity (0–1)", Number(nameof(BackgroundImageProfileSettings.Opacity), 0, 1, 0.05m, "0.##")));
        _backgroundProfileEditor.Children.Add(Row("Stretch", Combo(nameof(BackgroundImageProfileSettings.StretchIndex), "None", "Uniform", "Uniform to fill", "Fill")));
        _backgroundProfileEditor.Children.Add(Row("Stretch direction", Combo(nameof(BackgroundImageProfileSettings.StretchDirectionIndex), "Both", "Up only", "Down only")));
        _backgroundProfileEditor.Children.Add(Row("Image placement", Combo(nameof(BackgroundImageProfileSettings.ImagePlacementIndex),
            "Top left", "Top right", "Bottom left", "Bottom right", "Top", "Left", "Right", "Bottom", "Center")));
        _backgroundProfileEditor.Children.Add(Row("Horizontal offset", Number(nameof(BackgroundImageProfileSettings.HorizontalOffset), -10000, 10000, 1)));
        _backgroundProfileEditor.Children.Add(Row("Vertical offset", Number(nameof(BackgroundImageProfileSettings.VerticalOffset), -10000, 10000, 1)));
        _backgroundProfileEditor.Children.Add(Row("Left margin (%)", Number(nameof(BackgroundImageProfileSettings.LeftMarginWidthPercent), 0, 100, 1)));
        _backgroundProfileEditor.Children.Add(Row("Right margin (%)", Number(nameof(BackgroundImageProfileSettings.RightMarginWidthPercent), 0, 100, 1)));
        _backgroundProfileEditor.Children.Add(Row("Top margin (%)", Number(nameof(BackgroundImageProfileSettings.TopMarginHeightPercent), 0, 100, 1)));
        _backgroundProfileEditor.Children.Add(Row("Bottom margin (%)", Number(nameof(BackgroundImageProfileSettings.BottomMarginHeightPercent), 0, 100, 1)));
        _backgroundProfileEditor.Children.Add(Row("Max width (0 = none)", Number(nameof(BackgroundImageProfileSettings.MaxWidth), 0, 100000, 1)));
        _backgroundProfileEditor.Children.Add(Row("Max height (0 = none)", Number(nameof(BackgroundImageProfileSettings.MaxHeight), 0, 100000, 1)));
        _backgroundProfileEditor.Children.Add(Row("Zoom (%)", Number(nameof(BackgroundImageProfileSettings.Zoom), 1, 4000, 5)));
    }

    private async Task PickBackgroundImagesAsync()
    {
        if (_selectedBackgroundProfile is null)
            return;
        try
        {
            var files = await StorageProvider.OpenFilePickerAsync(new Avalonia.Platform.Storage.FilePickerOpenOptions
            {
                Title = Localization.T("Add Background Images"),
                AllowMultiple = true,
                FileTypeFilter = new[] { new Avalonia.Platform.Storage.FilePickerFileType(Localization.T("Images")) { Patterns = new[] { "*.png", "*.jpg", "*.jpeg", "*.bmp", "*.gif", "*.webp" } } },
            });
            bool changed = false;
            foreach (var file in files)
            {
                var path = file.TryGetLocalPath();
                if (string.IsNullOrWhiteSpace(path))
                    continue;
                _selectedBackgroundProfile.Images.Add(path);
                changed = true;
            }
            if (changed && _backgroundImagesBox is not null)
            {
                _backgroundImagesBox.Text = string.Join(Environment.NewLine, _selectedBackgroundProfile.Images);
                RefreshBackgroundPreview();
            }
        }
        catch
        {
            // file picker is best effort
        }
    }

    private async Task PickBackgroundFolderAsync()
    {
        if (_selectedBackgroundProfile is null)
            return;
        try
        {
            var folders = await StorageProvider.OpenFolderPickerAsync(new Avalonia.Platform.Storage.FolderPickerOpenOptions
            {
                Title = Localization.T("Add Background Image Folder"),
                AllowMultiple = false,
            });
            var path = folders.Count > 0 ? folders[0].TryGetLocalPath() : null;
            if (!string.IsNullOrWhiteSpace(path))
            {
                _selectedBackgroundProfile.Images.Add(path);
                if (_backgroundImagesBox is not null)
                    _backgroundImagesBox.Text = string.Join(Environment.NewLine, _selectedBackgroundProfile.Images);
                RefreshBackgroundPreview();
            }
        }
        catch
        {
            // folder picker is best effort
        }
    }

    private void RefreshBackgroundPreview()
    {
        if (_backgroundPreview is null)
            return;
        var profile = _selectedBackgroundProfile;
        if (profile is null)
        {
            _backgroundPreview.SetPreview(null, null);
            if (_backgroundPreviewStatus is not null)
                _backgroundPreviewStatus.Text = "";
            return;
        }
        BackgroundImageProfileSettings.NormalizeProfile(profile);
        var bitmap = BackgroundImageService.TryLoadPreviewImage(profile, out var resolvedPath, out var error);
        _backgroundPreview.SetPreview(profile, bitmap);
        if (_backgroundPreviewStatus is not null)
        {
            if (bitmap is null)
                _backgroundPreviewStatus.Text = error ?? Localization.T("No preview image available.");
            else
                _backgroundPreviewStatus.Text = profile.IsEnabled
                    ? profile.Images.Count == 1
                        ? string.Format(Localization.T("Preview: {0} ({1} entry)"), Path.GetFileName(resolvedPath), profile.Images.Count)
                        : string.Format(Localization.T("Preview: {0} ({1} entries)"), Path.GetFileName(resolvedPath), profile.Images.Count)
                    : Localization.T("Background is disabled for this target.");
        }
    }

    private Control CreateReplVisualBasicPage()
    {
        var panel = new StackPanel();
        panel.Children.Add(new TextBlock { Text = Localization.T("REPL — Visual Basic Interactive"), FontSize = 20, FontWeight = FontWeight.SemiBold });
        panel.Children.Add(new TextBlock { Text = Localization.T("Options for the Visual Basic Interactive REPL. The C# / VB selector in the REPL toolbar switches languages."), TextWrapping = TextWrapping.Wrap, Foreground = new SolidColorBrush(ThemeManager.Current.TextSecondary), FontSize = 12 });
        panel.Children.Add(Row("Font family", BoundTextBox(nameof(AppSettings.ReplVbFontFamily), "DejaVu Sans Mono, monospace", 360)));
        panel.Children.Add(Row("Font size", BoundNumber(nameof(AppSettings.ReplVbFontSize), 1, 200, 0.5m, "0.##")));
        panel.Children.Add(BoundCheckBox("Word wrap", nameof(AppSettings.ReplVbWordWrap)));
        panel.Children.Add(BoundCheckBox("Word wrap visual glyphs", nameof(AppSettings.ReplVbWordWrapVisualGlyphs)));
        panel.Children.Add(BoundCheckBox("Show line numbers", nameof(AppSettings.ReplVbLineNumbers)));
        panel.Children.Add(BoundCheckBox("Highlight current line", nameof(AppSettings.ReplVbHighlightCurrentLine)));
        panel.Children.Add(BoundCheckBox("Use virtual space", nameof(AppSettings.ReplVbUseVirtualSpace)));
        panel.Children.Add(BoundCheckBox("Cut or copy blank line if no selection", nameof(AppSettings.ReplVbCutOrCopyBlankLineIfNoSelection)));
        panel.Children.Add(BoundCheckBox("Display URLs as hyperlinks", nameof(AppSettings.ReplVbDisplayUrlsAsHyperlinks)));
        panel.Children.Add(BoundCheckBox("Force ClearType if needed", nameof(AppSettings.ReplVbForceClearTypeIfNeeded)));
        panel.Children.Add(new TextBlock { Text = Localization.T("Tabs, scroll bars, zoom and highlighting options are configured on the other Visual Basic Interactive pages."), TextWrapping = TextWrapping.Wrap, Foreground = new SolidColorBrush(ThemeManager.Current.TextMuted), FontSize = 11.5 });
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
            envPanel.Children.Add(BoundCheckBox("Use memory-mapped IO when opening files", nameof(AppSettings.UseMemoryMappedIO),
                "When disabled (default) files are read into memory; when enabled files are memory-mapped on open."));
            _showAllThemesCheckBox = new CheckBox { Content = Localization.T("Show all themes (including high contrast)"), MinHeight = 24 };
            _showAllThemesCheckBox.IsCheckedChanged += (_, _) =>
            {
                if (_loading || _showAllThemesCheckBox is null)
                    return;
                _working.ShowAllThemes = _showAllThemesCheckBox.IsChecked == true;
                ThemeManager.ShowAllThemes = _working.ShowAllThemes;
                RefreshThemeComboItems();
                ThemeCombo.SelectedIndex = FindThemeChoiceIndex(_working.Theme);
            };
            envPanel.Children.Add(_showAllThemesCheckBox);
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
            _monospacedOnlyCheck = new CheckBox { Content = Localization.T("Monospaced only"), IsChecked = false, MinHeight = 24 };
            _monospacedOnlyCheck.IsCheckedChanged += (_, _) => RefreshSystemFonts();
            _systemFontCombo = new ComboBox { Width = 240 };
            _systemFontCombo.SelectionChanged += (_, _) => ApplySelectedSystemFont();
            row.Children.Add(_monospacedOnlyCheck);
            row.Children.Add(_systemFontCombo);
            fontsPanel.Children.Add(row);
            fontsPanel.Children.Add(new TextBlock
            {
                Classes = { "hint" },
                Text = Localization.T("Picked fonts apply to the category selected above (Text Editor, Output Window, Hex Editor or User Interface)."),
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

        if (PageCodeEditorAdvanced.Content is StackPanel editorAdvanced)
        {
            editorAdvanced.Children.Add(new TextBlock { Classes = { "section" }, Text = Localization.T("Highlighting") });
            editorAdvanced.Children.Add(BoundCheckBox("Highlight references", nameof(AppSettings.CodeEditorHighlightReferences)));
            editorAdvanced.Children.Add(BoundCheckBox("Highlight related keywords", nameof(AppSettings.CodeEditorHighlightRelatedKeywords)));
            editorAdvanced.Children.Add(BoundCheckBox("Highlight matching brace", nameof(AppSettings.CodeEditorBraceMatching)));
            editorAdvanced.Children.Add(BoundCheckBox("Show block structure", nameof(AppSettings.CodeEditorShowBlockStructure)));
            editorAdvanced.Children.Add(Row("Block structure line kind", BoundCombo(nameof(AppSettings.CodeEditorBlockStructureLineKind), "Solid lines", "Dashed lines (1px)", "Dashed lines (2px)", "Dashed lines (3px)", "Dashed lines (4px)")));
            editorAdvanced.Children.Add(BoundCheckBox("Compress empty or whitespace lines", nameof(AppSettings.CodeEditorCompressEmptyOrWhitespaceLines)));
            editorAdvanced.Children.Add(BoundCheckBox("Compress lines without alphanumeric characters", nameof(AppSettings.CodeEditorCompressNonLetterLines)));
            editorAdvanced.Children.Add(BoundCheckBox("Minimum line spacing", nameof(AppSettings.CodeEditorMinimumLineSpacing)));
            editorAdvanced.Children.Add(BoundCheckBox("Word wrap visual glyphs", nameof(AppSettings.CodeEditorWordWrapVisualGlyphs)));
            editorAdvanced.Children.Add(BoundCheckBox("Display URLs as hyperlinks", nameof(AppSettings.CodeEditorDisplayUrlsAsHyperlinks)));
            editorAdvanced.Children.Add(BoundCheckBox("Cut or copy blank line if no selection", nameof(AppSettings.CodeEditorCutOrCopyBlankLineIfNoSelection)));
            editorAdvanced.Children.Add(new TextBlock { Classes = { "section" }, Text = Localization.T("Margins and zoom") });
            editorAdvanced.Children.Add(BoundCheckBox("Show selection margin", nameof(AppSettings.CodeEditorSelectionMargin)));
            editorAdvanced.Children.Add(BoundCheckBox("Show glyph margin", nameof(AppSettings.CodeEditorGlyphMargin)));
            editorAdvanced.Children.Add(BoundCheckBox("Force ClearType if needed", nameof(AppSettings.CodeEditorForceClearTypeIfNeeded)));
        }

        if (PageOutputWindow.Content is StackPanel outputGeneral)
        {
            outputGeneral.Children.Add(BoundCheckBox("Word wrap visual glyphs", nameof(AppSettings.OutputWordWrapVisualGlyphs)));
            outputGeneral.Children.Add(BoundCheckBox("Cut or copy blank line if no selection", nameof(AppSettings.OutputCutOrCopyBlankLineIfNoSelection)));
            outputGeneral.Children.Add(BoundCheckBox("Display URLs as hyperlinks", nameof(AppSettings.OutputDisplayUrlsAsHyperlinks)));
            outputGeneral.Children.Add(BoundCheckBox("Force ClearType if needed", nameof(AppSettings.OutputForceClearTypeIfNeeded)));
        }

        if (PageRepl.Content is StackPanel replGeneral)
        {
            replGeneral.Children.Add(Row("Indentation size (1–16)", BoundNumber(nameof(AppSettings.ReplIndentationSize), 1, 16, 1, "0")));
            replGeneral.Children.Add(BoundCheckBox("Convert tabs to spaces", nameof(AppSettings.ReplConvertTabsToSpaces)));
            replGeneral.Children.Add(BoundCheckBox("Ctrl+mouse wheel zoom", nameof(AppSettings.ReplMouseWheelZoom)));
            replGeneral.Children.Add(Row("Zoom (%)", BoundNumber(nameof(AppSettings.ReplZoom), 20, 400, 10, "0")));
            replGeneral.Children.Add(BoundCheckBox("Use virtual space", nameof(AppSettings.ReplUseVirtualSpace)));
            replGeneral.Children.Add(BoundCheckBox("Word wrap visual glyphs", nameof(AppSettings.ReplWordWrapVisualGlyphs)));
            replGeneral.Children.Add(BoundCheckBox("Cut or copy blank line if no selection", nameof(AppSettings.ReplCutOrCopyBlankLineIfNoSelection)));
            replGeneral.Children.Add(BoundCheckBox("Display URLs as hyperlinks", nameof(AppSettings.ReplDisplayUrlsAsHyperlinks)));
            replGeneral.Children.Add(BoundCheckBox("Force ClearType if needed", nameof(AppSettings.ReplForceClearTypeIfNeeded)));
        }

        if (PageDecompilerCSharp.Content is StackPanel csharpDecompiler)
        {
            csharpDecompiler.Children.Add(new TextBlock { Classes = { "section" }, Text = Localization.T("Baseline decompiler options") });
            csharpDecompiler.Children.Add(BoundCheckBox("Object and collection initializers", nameof(AppSettings.CSharpObjectOrCollectionInitializers),
                "Emit object/collection initializers when possible."));
            csharpDecompiler.Children.Add(BoundCheckBox("Introduce increment and decrement operators", nameof(AppSettings.CSharpIntroduceIncrementAndDecrement)));
            csharpDecompiler.Children.Add(BoundCheckBox("Make assignment expressions", nameof(AppSettings.CSharpMakeAssignmentExpressions)));
            csharpDecompiler.Children.Add(BoundCheckBox("Always create exception variable for typed catch clauses", nameof(AppSettings.CSharpAlwaysGenerateExceptionVariableForCatchBlocksUnlessTypeIsObject)));
            csharpDecompiler.Children.Add(BoundCheckBox("Remove new delegate class", nameof(AppSettings.CSharpRemoveNewDelegateClass)));
            csharpDecompiler.Children.Add(Row("Max array elements", BoundNumber(nameof(AppSettings.CSharpMaxArrayElements), 1, 1000000, 100, "0")));
            csharpDecompiler.Children.Add(Row("Max string length", BoundNumber(nameof(AppSettings.CSharpMaxStringLength), 1, 10000000, 1000, "0")));
        }

        if (PageDecompilerIL.Content is StackPanel ilDecompiler)
        {
            ilDecompiler.Children.Add(Row("Max string length", BoundNumber(nameof(AppSettings.ILMaxStringLength), 1, 10000000, 1000, "0")));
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
        switch (FontCategoryCombo?.SelectedIndex ?? 0)
        {
            case 1:
                _working.OutputFontFamily = font;
                if (OutputFontFamilyBox is not null)
                    OutputFontFamilyBox.Text = font;
                break;
            case 2:
                _working.HexFontFamily = font;
                if (HexFontFamilyBox is not null)
                    HexFontFamilyBox.Text = font;
                break;
            case 3:
                _working.UiFontFamily = font;
                if (UiFontFamilyBox is not null)
                    UiFontFamilyBox.Text = font;
                break;
            default:
                _working.EditorFontFamily = font;
                if (EditorFontFamilyBox is not null)
                    EditorFontFamilyBox.Text = font;
                break;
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
        if (_backgroundProfileCombo is not null)
            RefreshBackgroundProfileCombo();
    }

    private void LoadControlsFromWorking()
    {
        ThemeManager.ShowAllThemes = _working.ShowAllThemes;
        if (_showAllThemesCheckBox is not null)
            _showAllThemesCheckBox.IsChecked = _working.ShowAllThemes;
        RefreshThemeComboItems();
        var themeIndex = FindThemeChoiceIndex(_working.Theme);
        _lastThemeIndex = themeIndex;
        ThemeCombo.SelectedIndex = themeIndex;

        LanguageCombo.SelectedIndex = AppSettings.LanguageIndexFromSetting(_working.Language);
        EditorFontFamilyBox.Text = _working.EditorFontFamily;
        OutputFontFamilyBox.Text = _working.OutputFontFamily;
        HexFontFamilyBox.Text = _working.HexFontFamily;
        UiFontFamilyBox.Text = _working.UiFontFamily;
        EditorFontFamilyPresetCombo.SelectedIndex = Array.FindIndex(FontFamilyPresets, p => string.Equals(p, _working.EditorFontFamily, StringComparison.OrdinalIgnoreCase));
        OutputFontFamilyPresetCombo.SelectedIndex = Array.FindIndex(FontFamilyPresets, p => string.Equals(p, _working.OutputFontFamily, StringComparison.OrdinalIgnoreCase));
        HexFontFamilyPresetCombo.SelectedIndex = Array.FindIndex(FontFamilyPresets, p => string.Equals(p, _working.HexFontFamily, StringComparison.OrdinalIgnoreCase));
        UiFontFamilyPresetCombo.SelectedIndex = Array.FindIndex(FontFamilyPresets, p => string.Equals(p, _working.UiFontFamily, StringComparison.OrdinalIgnoreCase));
        FontSizeCombo.SelectedIndex = FindFontSizeIndex(_working.FontSize);
        OutputFontSizeCombo.SelectedIndex = FindFontSizeIndex(_working.OutputFontSize);
        HexFontSizeCombo.SelectedIndex = FindFontSizeIndex(_working.HexFontSize);
        UiFontSizeCombo.SelectedIndex = FindFontSizeIndex(_working.UiFontSize);
        ReplFontSizeCombo.SelectedIndex = FindFontSizeIndex(_working.ReplFontSize);
        FontSizeBox.Value = (decimal)_working.FontSize;
        OutputFontSizeBox.Value = (decimal)_working.OutputFontSize;
        HexFontSizeBox.Value = (decimal)_working.HexFontSize;
        UiFontSizeBox.Value = (decimal)_working.UiFontSize;
        ReplFontSizeBox.Value = (decimal)_working.ReplFontSize;

        var langIndex = Array.FindIndex(CompilerLanguageValues, v => string.Equals(v, _working.CSharpCompilerLanguageVersion, StringComparison.OrdinalIgnoreCase));
        CompilerLanguageCombo.SelectedIndex = langIndex >= 0 ? langIndex : 0;
        var nullableIndex = Array.FindIndex(NullableContextValues, v => string.Equals(v, _working.CSharpCompilerNullableContext, StringComparison.OrdinalIgnoreCase));
        CompilerNullableCombo.SelectedIndex = nullableIndex >= 0 ? nullableIndex : NullableContextValues.Length - 1;

        LoadDebuggerRuntimeLanguageCombos();
        UpdateDependentStates();
    }

    private static readonly string[] DebuggerRuntimes = { ".NET", ".NET Framework", "Unity", "Unity Connect" };
    private static readonly string[] DebuggerLanguages = { "C#", "Visual Basic" };

    private void LoadDebuggerRuntimeLanguageCombos()
    {
        if (DebuggerRuntimeCombo is null || DebuggerLanguageCombo is null)
            return;
        bool previous = _loading;
        _loading = true;
        try
        {
            if (DebuggerRuntimeCombo.ItemCount == 0)
            {
                foreach (string runtime in DebuggerRuntimes)
                    DebuggerRuntimeCombo.Items.Add(runtime);
            }
            string selectedRuntime = DebuggerRuntimes.Contains(_working.DebuggerRuntimeSelection) ? _working.DebuggerRuntimeSelection : ".NET";
            DebuggerRuntimeCombo.SelectedItem = selectedRuntime;
            PopulateDebuggerLanguageCombo(selectedRuntime);
        }
        finally
        {
            _loading = previous;
        }
    }

    private void PopulateDebuggerLanguageCombo(string runtime)
    {
        if (DebuggerLanguageCombo is null)
            return;
        bool previous = _loading;
        _loading = true;
        try
        {
            DebuggerLanguageCombo.Items.Clear();
            foreach (string language in DebuggerLanguages)
                DebuggerLanguageCombo.Items.Add(language);
            string selected = _working.DebuggerRuntimeLanguages.TryGetValue(runtime, out string? configured) && DebuggerLanguages.Contains(configured)
                ? configured
                : DebuggerLanguages.Contains(_working.DebuggerEvaluatorLanguage) ? _working.DebuggerEvaluatorLanguage : "C#";
            DebuggerLanguageCombo.SelectedItem = selected;
        }
        finally
        {
            _loading = previous;
        }
    }

    private void DebuggerRuntimeCombo_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_loading || DebuggerRuntimeCombo?.SelectedItem is not string runtime)
            return;
        _working.DebuggerRuntimeSelection = runtime;
        PopulateDebuggerLanguageCombo(runtime);
    }

    private void DebuggerLanguageCombo_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_loading || DebuggerLanguageCombo?.SelectedItem is not string language)
            return;
        string runtime = DebuggerRuntimeCombo?.SelectedItem as string ?? _working.DebuggerRuntimeSelection ?? ".NET";
        _working.DebuggerRuntimeLanguages[runtime] = language;
        if (string.Equals(runtime, ".NET", StringComparison.Ordinal) || string.Equals(runtime, _working.DebuggerRuntimeSelection, StringComparison.Ordinal))
            _working.DebuggerEvaluatorLanguage = language;
    }

    private void UpdateDependentStates()
    {
        if (_loading)
            return;
        RestoreTabsCheckBox.IsEnabled = RestoreAssembliesCheckBox.IsChecked == true;
        var jmc = DebuggerJmcCheckBox.IsChecked == true;
        DebuggerStepOverSystemCheckBox.IsEnabled = jmc;
        DebuggerOnlyPrimaryCheckBox.IsEnabled = jmc;
        DebuggerStringConversionCheckBox.IsEnabled = DebuggerPropertyEvalCheckBox.IsChecked == true;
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
            foreach (var root in _categoryRoots)
            {
                ResetNodeVisibility(root);
                if (_savedGroupExpanded.TryGetValue(GroupKey(root), out var wasExpanded) && root.IsGroup)
                    root.IsExpanded = wasExpanded;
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
                SaveExpandedState(root);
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
            root.IsVisible = VisitFilter(root);
            root.IsSearchMatch = root.IsVisible;
            root.SearchQuery = query;
            if (root.IsGroup)
                root.IsExpanded = root.IsVisible;
            if (_savedGroupExpanded.TryGetValue(GroupKey(root), out var wasExpanded) && !root.IsVisible)
                root.IsExpanded = wasExpanded;
        }

        bool VisitFilter(SettingsCategoryNode node)
        {
            if (node.PageKey is { } key)
            {
                bool visible = matchingSet.Contains(key);
                node.IsVisible = visible;
                node.IsSearchMatch = visible;
                node.SearchQuery = query;
                return visible;
            }
            bool any = false;
            foreach (var child in node.Children)
                any |= VisitFilter(child);
            node.IsVisible = any;
            node.IsSearchMatch = any;
            node.SearchQuery = query;
            if (node.IsGroup)
                node.IsExpanded = any;
            return any;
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

    private static void ResetNodeVisibility(SettingsCategoryNode node)
    {
        node.IsVisible = true;
        node.IsSearchMatch = false;
        node.SearchQuery = "";
        foreach (var child in node.Children)
            ResetNodeVisibility(child);
    }

    private void SaveExpandedState(SettingsCategoryNode node)
    {
        if (node.IsGroup)
            _savedGroupExpanded[GroupKey(node)] = node.IsExpanded;
        foreach (var child in node.Children)
            SaveExpandedState(child);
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
        if (_loading || ThemeCombo.SelectedIndex < 0 || ThemeCombo.SelectedIndex >= _themeChoices.Count)
            return;
        _lastThemeIndex = ThemeCombo.SelectedIndex;
        var palette = _themeChoices[_lastThemeIndex];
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
        int category = Math.Clamp(FontCategoryCombo.SelectedIndex, 0, 3);
        TextEditorFontPanel.IsVisible = category == 0;
        OutputFontPanel.IsVisible = category == 1;
        if (HexFontPanel is not null)
            HexFontPanel.IsVisible = category == 2;
        if (UiFontPanel is not null)
            UiFontPanel.IsVisible = category == 3;
        if (_monospacedOnlyCheck is not null)
            _monospacedOnlyCheck.IsChecked = category == 2;
        RefreshSystemFonts();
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

    private void HexFontFamilyPreset_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_loading || HexFontFamilyPresetCombo.SelectedIndex < 0)
            return;
        var family = FontFamilyPresets[Math.Clamp(HexFontFamilyPresetCombo.SelectedIndex, 0, FontFamilyPresets.Length - 1)];
        _working.HexFontFamily = family;
        HexFontFamilyBox.Text = family;
    }

    private void UiFontFamilyPreset_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_loading || UiFontFamilyPresetCombo.SelectedIndex < 0)
            return;
        var family = FontFamilyPresets[Math.Clamp(UiFontFamilyPresetCombo.SelectedIndex, 0, FontFamilyPresets.Length - 1)];
        _working.UiFontFamily = family;
        UiFontFamilyBox.Text = family;
    }

    private void HexFontSizeCombo_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_loading || HexFontSizeCombo.SelectedIndex < 0)
            return;
        _working.HexFontSize = FontSizes[Math.Clamp(HexFontSizeCombo.SelectedIndex, 0, FontSizes.Length - 1)];
        HexFontSizeBox.Value = (decimal)_working.HexFontSize;
    }

    private void UiFontSizeCombo_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_loading || UiFontSizeCombo.SelectedIndex < 0)
            return;
        _working.UiFontSize = FontSizes[Math.Clamp(UiFontSizeCombo.SelectedIndex, 0, FontSizes.Length - 1)];
        UiFontSizeBox.Value = (decimal)_working.UiFontSize;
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
        UpdateDependentStates();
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
        _closedWithDecision = true;
        foreach (var binding in _extensionPageBindings)
        {
            try { binding.Provider.Save(); }
            catch (Exception ex) { LogSettingsPageError(binding.Provider.Title, ex); }
        }
        DecompilerLayoutSettingsSync.Apply(working, _vm.Workspace.Decompiler.Preferences);
        _vm.ApplySettings(working);
        _vm.SaveSettings();
        if (disabledChanged)
        {
            try { _vm.Extensions.Discover(); }
            catch (Exception ex) { _vm.Output.Add(string.Format(Localization.T("Extension rediscovery failed: {0}"), ex.Message), OutputLevel.Warning, "Extensions"); }
        }
        _settingsApplied = true;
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
        ExtensionsSummaryText.Text = string.Format(Localization.T("{0} extension(s) ({1} enabled, {2} disabled), {3} failed."), _vm.Extensions.Extensions.Count, _vm.Extensions.Extensions.Count(e => e.Enabled), _vm.Extensions.Extensions.Count(e => !e.Enabled), failed.Count);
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
        ExtensionsDirectoryText.Text = string.Format(Localization.T("Extension folder: {0}"), dir);
    }

    private void CopyExtensionsLog_Click(object? sender, RoutedEventArgs e)
    {
        if (_vm is null)
            return;
        var text = _vm.Extensions.FormatSummary();
        if (_vm.Extensions.FailedExtensions.Count > 0)
        {
            text += "\n\n" + Localization.T("Failed extensions:") + "\n";
            foreach (var failed in _vm.Extensions.FailedExtensions)
                text += $"--- {failed.DisplayText}\n{failed.ExceptionText}\n";
        }
        _ = _vm.CopyTextToClipboardAsync(text);
    }

    private void McpCopyLogs_Click(object? sender, RoutedEventArgs e)
    {
        var text = McpLogText?.Text ?? _vm?.McpLogText ?? "";
        if (_vm is not null)
            _ = _vm.CopyTextToClipboardAsync(text);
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


}
