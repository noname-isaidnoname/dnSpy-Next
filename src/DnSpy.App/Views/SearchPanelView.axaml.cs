using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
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
			var menuItem = new MenuItem { Header = header, Command = command };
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
		return menu;
	}
}
