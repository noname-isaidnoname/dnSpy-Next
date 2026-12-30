using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using DnSpy.App.Services;
using DnSpy.App.ViewModels;

namespace DnSpy.App.Views;

/// <summary>Search Results tool window with baseline options, kinds, locations, live search,
/// result cap status and per-result context menu.</summary>
public partial class SearchPanelView : UserControl
{
	private MainWindowViewModel? _vm;

	public SearchPanelView()
	{
		InitializeComponent();
		DataContextChanged += (_, _) => _vm = DataContext as MainWindowViewModel;
		AddHandler(KeyDownEvent, OnPreviewKeyDown, RoutingStrategies.Tunnel);
	}

	public Expander OptionsExpanderControl => OptionsExpander;
	public ComboBox KindComboBox => KindCombo;
	public ComboBox ScopeComboBox => ScopeCombo;
	public TextBox SearchInput => SearchBox;

	public void FocusSearchBox()
	{
		SearchBox.Focus();
		SearchBox.SelectAll();
	}

	public bool ContainsFocus()
	{
		if (TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is Visual focused)
			return ReferenceEquals(focused, this) || this.IsVisualAncestorOf(focused);
		return false;
	}

	private bool IsSearchInputFocused()
	{
		var focused = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() as Visual;
		return focused is TextBox && this.IsVisualAncestorOf(focused);
	}

	private bool IsResultRowFocused()
	{
		var focused = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() as Visual;
		if (focused is null)
			return false;
		if (focused is Button { DataContext: SearchResultItemViewModel })
			return true;
		if (focused.FindAncestorOfType<Button>() is { DataContext: SearchResultItemViewModel })
			return true;
		return false;
	}

	/// <summary>Handles baseline Ctrl+letter search-type/location shortcuts while the Search panel has focus.</summary>
	public bool HandleSearchShortcut(KeyEventArgs e)
	{
		if (_vm is null)
			return false;
		if ((e.KeyModifiers & KeyModifiers.Control) == 0 || (e.KeyModifiers & KeyModifiers.Alt) != 0 || (e.KeyModifiers & KeyModifiers.Shift) != 0)
			return false;
		int? kind = e.Key switch
		{
			Key.T => 1,   // TypeDef
			Key.F => 14,  // FieldDef
			Key.M => 15,  // MethodDef
			Key.P => 16,  // PropertyDef
			Key.E => 17,  // EventDef
			Key.J => 18,  // ParamDef
			Key.I => 24,  // Local
			Key.N => 25,  // ParamLocal
			Key.R => 20,  // Resource
			Key.U => 19,  // Member
			Key.B => 0,   // Any/All
			Key.L => 21,  // Literal
			_ => null,
		};
		int? scope = e.Key switch
		{
			Key.G => 0, // All files
			Key.S => 1, // Selected files
			Key.D => 2, // Files in same folder
			Key.Q => 3, // Selected type
			_ => null,
		};
		if (kind is null && scope is null)
			return false;
		if (kind is { } k)
			_vm.Search.KindIndex = k;
		if (scope is { } s)
			_vm.Search.ScopeIndex = s;
		var focused = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() as Visual;
		if (focused is null || !(ReferenceEquals(focused, SearchBox) || SearchBox.IsVisualAncestorOf(focused)))
			SearchBox.SelectAll();
		SearchBox.Focus();
		e.Handled = true;
		return true;
	}

	private void OnPreviewKeyDown(object? sender, KeyEventArgs e)
	{
		if (_vm is null)
			return;
		if (HandleSearchShortcut(e))
			return;
		if (e.Key == Key.Enter && !IsSearchInputFocused())
		{
			var item = _vm.Search.SelectedItem;
			if (item is null)
				return;
			var ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control);
			var shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
			if (!ctrl && !shift && !IsResultRowFocused())
				return;
			e.Handled = true;
			_ = _vm.OpenSearchResultAsync(item, newTab: ctrl || shift);
			return;
		}
	}

	private void SearchBox_KeyDown(object? sender, KeyEventArgs e)
	{
		if (_vm is null)
			return;
		if (e.Key == Key.Enter)
		{
			_vm.Search.Query = SearchBox.Text ?? "";
			if (_vm.Search.SearchCommand.CanExecute(null))
				_vm.Search.SearchCommand.Execute(null);
			e.Handled = true;
		}
		else if (e.Key == Key.Escape)
		{
			_vm.IsBottomDockVisible = false;
			e.Handled = true;
		}
	}

	private void ResultRow_GotFocus(object? sender, RoutedEventArgs e)
	{
		if (_vm is not null && sender is Control { DataContext: SearchResultItemViewModel item })
			_vm.Search.SelectedItem = item;
	}

	private void ResultRow_PointerPressed(object? sender, PointerPressedEventArgs e)
	{
		if (_vm is not null && sender is Control { DataContext: SearchResultItemViewModel item })
			_vm.Search.SelectedItem = item;
	}

	private void ResultRow_DoubleTapped(object? sender, TappedEventArgs e)
	{
		if (_vm is not null && sender is Control { DataContext: SearchResultItemViewModel item })
		{
			_vm.Search.SelectedItem = item;
			_ = _vm.OpenSearchResultAsync(item, newTab: false);
			e.Handled = true;
		}
	}

	private void ResultsArea_ContextRequested(object? sender, ContextRequestedEventArgs e)
	{
		if (_vm is null || sender is not Control control)
			return;
		var menu = new ContextMenu();
		AddOptionItems(menu);
		menu.Placement = Avalonia.Controls.PlacementMode.Pointer;
		control.ContextMenu = menu;
		menu.Open(control);
		e.Handled = true;
	}

	private void ResultRow_ContextRequested(object? sender, ContextRequestedEventArgs e)
	{
		if (sender is not Control { DataContext: SearchResultItemViewModel item } control)
			return;
		if (_vm is not null)
			_vm.Search.SelectedItem = item;
		var menu = BuildResultContextMenu(item);
		menu.Placement = Avalonia.Controls.PlacementMode.Pointer;
		control.ContextMenu = menu;
		menu.Open(control);
		e.Handled = true;
	}

	/// <summary>Builds the baseline result context menu (also used by tests).</summary>
	public ContextMenu BuildResultContextMenu(SearchResultItemViewModel item)
	{
		MenuItem Item(string header, System.Windows.Input.ICommand command, KeyGesture? gesture = null)
		{
			var menuItem = new MenuItem { Header = Localization.T(header), Command = command };
			if (gesture is not null)
				menuItem.InputGesture = gesture;
			return menuItem;
		}

		var menu = new ContextMenu();
		menu.Items.Add(Item("Open", item.OpenCommand));
		menu.Items.Add(Item("Open in New Tab", item.OpenInNewTabCommand));
		menu.Items.Add(new Separator());
		menu.Items.Add(Item("Copy MD Token", item.CopyMDTokenCommand));
		menu.Items.Add(Item("Copy Full Name", item.CopyFullNameCommand));
		menu.Items.Add(Item("Analyze", item.AnalyzeCommand, new KeyGesture(Key.R, KeyModifiers.Control | KeyModifiers.Shift)));
		menu.Items.Add(Item("Search MSDN", item.SearchMsdnCommand));
		menu.Items.Add(new Separator());
		AddOptionItems(menu);
		return menu;
	}

	private void AddOptionItems(ContextMenu menu)
	{
		if (_vm is null)
			return;
		MenuItem Toggle(string header, Func<bool> get, Action<bool> set, string? tip = null)
		{
			var item = new MenuItem
			{
				Header = Localization.T(header),
				ToggleType = MenuItemToggleType.CheckBox,
				IsChecked = get(),
			};
			if (!string.IsNullOrEmpty(tip))
				ToolTip.SetTip(item, tip);
			item.Click += (_, _) =>
			{
				if (_vm is null)
					return;
				set(!get());
				item.IsChecked = get();
			};
			return item;
		}
		menu.Items.Add(Toggle("Syntax Highlight", () => _vm.Search.SyntaxHighlight, v => _vm.Search.SyntaxHighlight = v));
		menu.Items.Add(Toggle("Match Whole Words", () => _vm.Search.WholeWord, v => _vm.Search.WholeWord = v));
		menu.Items.Add(Toggle("Case Sensitive Search", () => _vm.Search.MatchCase, v => _vm.Search.MatchCase = v));
		menu.Items.Add(Toggle("Match Any", () => _vm.Search.MatchAnyTerm, v => _vm.Search.MatchAnyTerm = v));
		menu.Items.Add(Toggle("Decompile Resources", () => _vm.Search.DecompileResources, v => _vm.Search.DecompileResources = v));
		menu.Items.Add(Toggle("Search Framework Assemblies", () => _vm.Search.SearchFrameworkAssemblies, v => _vm.Search.SearchFrameworkAssemblies = v));
		menu.Items.Add(Toggle("Search Compiler Generated Members", () => _vm.Search.SearchCompilerGeneratedMembers, v => _vm.Search.SearchCompilerGeneratedMembers = v));
	}
}
