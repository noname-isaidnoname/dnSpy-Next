using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using DnSpy.App.Services;
using DnSpy.App.ViewModels;

namespace DnSpy.App.Views;

/// <summary>Analyzer tool window: multi-root analyzed targets, extended Core categories, token/
/// syntax-highlight toggles, context menu, tab-indented copy and Del-to-remove.</summary>
public partial class AnalyzerPanelView : UserControl
{
	private MainWindowViewModel? _vm;

	public AnalyzerPanelView()
	{
		InitializeComponent();
		AddHandler(KeyDownEvent, OnPreviewKeyDown, RoutingStrategies.Tunnel);
		DataContextChanged += (_, _) => _vm = DataContext as MainWindowViewModel;
	}

	public bool ContainsFocus()
	{
		if (TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is Visual focused)
			return ReferenceEquals(focused, this) || this.IsVisualAncestorOf(focused);
		return false;
	}

	private void OnPreviewKeyDown(object? sender, KeyEventArgs e)
	{
		if (_vm is null)
			return;
		bool ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control);
		bool shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
		bool alt = e.KeyModifiers.HasFlag(KeyModifiers.Alt);
		if (ctrl && !shift && !alt && e.Key == Key.C)
		{
			if (_vm.Analyzer.CopySelectedCommand.CanExecute(null))
				_vm.Analyzer.CopySelectedCommand.Execute(null);
			e.Handled = true;
			return;
		}
		if (e.Key == Key.Enter && !alt)
		{
			var item = _vm.Analyzer.SelectedItem;
			if (item is not null)
			{
				_ = _vm.OpenAnalysisItemAsync(item.Item, newTab: ctrl || shift);
				e.Handled = true;
				return;
			}
		}
		if (e.Key == Key.Delete && !ctrl && !shift && !alt)
		{
			var root = _vm.Analyzer.SelectedRoot ?? _vm.Analyzer.ActiveRoot;
			if (root is not null)
			{
				_vm.Analyzer.RemoveRoot(root);
				e.Handled = true;
			}
		}
	}

	private void RootHeader_PointerPressed(object? sender, PointerPressedEventArgs e)
	{
		if (_vm is not null && sender is Control { DataContext: AnalysisRootViewModel root })
			_vm.Analyzer.SelectRoot(root);
	}

	private void ToggleRoot_Click(object? sender, RoutedEventArgs e)
	{
		if (sender is Control { DataContext: AnalysisRootViewModel root })
		{
			root.IsExpanded = !root.IsExpanded;
			e.Handled = true;
		}
	}

	private void RemoveRoot_Click(object? sender, RoutedEventArgs e)
	{
		if (_vm is not null && sender is Control { DataContext: AnalysisRootViewModel root })
		{
			_vm.Analyzer.RemoveRoot(root);
			e.Handled = true;
		}
	}

	private void Item_GotFocus(object? sender, RoutedEventArgs e)
	{
		if (_vm is not null && sender is Control { DataContext: AnalysisItemViewModel item })
			_vm.Analyzer.SelectItem(item);
	}

	private void Item_PointerPressed(object? sender, PointerPressedEventArgs e)
	{
		if (_vm is not null && sender is Control { DataContext: AnalysisItemViewModel item })
		{
			_vm.Analyzer.SelectItem(item);
			if (e.GetCurrentPoint(sender as Visual).Properties.IsRightButtonPressed)
			{
				// ContextRequested builds and opens the item menu; selecting first ensures copy/
				// analyze actions target the clicked row.
			}
		}
	}

	private void GroupHeader_PointerPressed(object? sender, PointerPressedEventArgs e)
	{
		if (_vm is not null && sender is Control { DataContext: AnalysisGroupViewModel group })
			_vm.Analyzer.SelectGroup(group);
	}

	private void GroupHeader_Click(object? sender, RoutedEventArgs e)
	{
		if (_vm is null || sender is not Control { DataContext: AnalysisGroupViewModel group })
			return;
		if (_vm.Analyzer.SingleClickExpands)
			group.IsExpanded = !group.IsExpanded;
	}

	private void GroupHeader_DoubleTapped(object? sender, TappedEventArgs e)
	{
		if (_vm is null || sender is not Control { DataContext: AnalysisGroupViewModel group })
			return;
		if (!_vm.Analyzer.SingleClickExpands)
		{
			group.IsExpanded = !group.IsExpanded;
			e.Handled = true;
		}
	}

	private void Group_ContextRequested(object? sender, ContextRequestedEventArgs e)
	{
		if (_vm is null || sender is not Control { DataContext: AnalysisGroupViewModel group } control)
			return;
		_vm.Analyzer.SelectGroup(group);
		var menu = new ContextMenu();
		var copy = new MenuItem { Header = Localization.T("Copy") };
		copy.Click += (_, _) => _vm?.Analyzer.CopySelectedCommand.Execute(null);
		menu.Items.Add(copy);
		menu.Items.Add(new Separator());
		AddOptionItems(menu);
		menu.Placement = PlacementMode.Pointer;
		control.ContextMenu = menu;
		menu.Open(control);
		e.Handled = true;
	}

	private void Root_ContextRequested(object? sender, ContextRequestedEventArgs e)
	{
		if (_vm is null || sender is not Control { DataContext: AnalysisRootViewModel root })
			return;
		_vm.Analyzer.SelectRoot(root);
		var menu = BuildRootContextMenu(root);
		menu.Placement = PlacementMode.Pointer;
		((Control)sender).ContextMenu = menu;
		menu.Open((Control)sender);
		e.Handled = true;
	}

	private void Item_ContextRequested(object? sender, ContextRequestedEventArgs e)
	{
		if (_vm is null || sender is not Control { DataContext: AnalysisItemViewModel item } control)
			return;
		_vm.Analyzer.SelectItem(item);
		var menu = BuildItemContextMenu(item);
		menu.Placement = PlacementMode.Pointer;
		control.ContextMenu = menu;
		menu.Open(control);
		e.Handled = true;
	}

	/// <summary>Builds the item context menu (also used by tests).</summary>
	public ContextMenu BuildItemContextMenu(AnalysisItemViewModel item)
	{
		MenuItem Item(string header, System.Windows.Input.ICommand command, KeyGesture? gesture = null)
		{
			var menuItem = new MenuItem { Header = Localization.T(header), Command = command };
			if (gesture is not null)
				menuItem.InputGesture = gesture;
			return menuItem;
		}

		var menu = new ContextMenu();
		menu.Items.Add(Item("Go to Reference", item.OpenCommand, new KeyGesture(Key.Enter)));
		menu.Items.Add(Item("Go to Reference in Code", item.GoToReferenceInCodeCommand));
		menu.Items.Add(Item("Go to Reference in Code (New Tab)", item.GoToReferenceInCodeNewTabCommand));
		menu.Items.Add(Item("Open in New Tab", item.OpenInNewTabCommand));
		menu.Items.Add(Item("Analyze", item.AnalyzeCommand, new KeyGesture(Key.R, KeyModifiers.Control | KeyModifiers.Shift)));
		menu.Items.Add(new Separator());
		menu.Items.Add(Item("Copy", item.CopyCommand, new KeyGesture(Key.C, KeyModifiers.Control)));
		menu.Items.Add(Item("Copy MD Token", item.CopyMDTokenCommand));
		menu.Items.Add(Item("Copy Full Name", item.CopyFullNameCommand));
		menu.Items.Add(Item("Search MSDN", item.SearchMsdnCommand));
		if (item.Root is not null)
		{
			var root = item.Root;
			var remove = new MenuItem { Header = Localization.T("Remove") };
			remove.Click += (_, _) => _vm?.Analyzer.RemoveRoot(root);
			menu.Items.Add(remove);
		}
		menu.Items.Add(new Separator());
		AddOptionItems(menu);
		return menu;
	}

	/// <summary>Builds the analyzed-target root context menu (also used by tests).</summary>
	public ContextMenu BuildRootContextMenu(AnalysisRootViewModel root)
	{
		var menu = new ContextMenu();
		var copy = new MenuItem { Header = Localization.T("Copy"), Command = _vm?.Analyzer.CopySelectedCommand };
		menu.Items.Add(copy);
		menu.Items.Add(new MenuItem { Header = Localization.T("Copy MD Token"), Command = root.CopyMDTokenCommand });
		menu.Items.Add(new MenuItem { Header = Localization.T("Copy Full Name"), Command = root.CopyFullNameCommand });
		menu.Items.Add(new MenuItem { Header = Localization.T("Search MSDN"), Command = root.SearchMsdnCommand });
		var remove = new MenuItem { Header = Localization.T("Remove") };
		remove.Click += (_, _) => _vm?.Analyzer.RemoveRoot(root);
		menu.Items.Add(remove);
		menu.Items.Add(new Separator());
		AddOptionItems(menu);
		return menu;
	}

	private void AddOptionItems(ContextMenu menu)
	{
		if (_vm is null)
			return;
		var tokens = new MenuItem { Header = Localization.T("Show Metadata Tokens"), ToggleType = MenuItemToggleType.CheckBox, IsChecked = _vm.Analyzer.ShowTokens };
		tokens.Click += (_, _) => _vm.Analyzer.ShowTokens = !_vm.Analyzer.ShowTokens;
		menu.Items.Add(tokens);
		var highlight = new MenuItem { Header = Localization.T("Syntax Highlight"), ToggleType = MenuItemToggleType.CheckBox, IsChecked = _vm.Analyzer.SyntaxHighlight };
		highlight.Click += (_, _) => _vm.Analyzer.SyntaxHighlight = !_vm.Analyzer.SyntaxHighlight;
		menu.Items.Add(highlight);
		var singleClick = new MenuItem { Header = Localization.T("Single-click Expand"), ToggleType = MenuItemToggleType.CheckBox, IsChecked = _vm.Analyzer.SingleClickExpands };
		singleClick.Click += (_, _) => _vm.Analyzer.SingleClickExpands = !_vm.Analyzer.SingleClickExpands;
		menu.Items.Add(singleClick);
	}
}
