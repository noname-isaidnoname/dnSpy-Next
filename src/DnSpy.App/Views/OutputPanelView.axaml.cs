using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using DnSpy.App.ViewModels;

namespace DnSpy.App.Views;

/// <summary>Output tool window with real source selector, Clear All/Save/Word Wrap/line numbers/
/// timestamps toolbar, selectable rows and baseline context menu.</summary>
public partial class OutputPanelView : UserControl
{
	private MainWindowViewModel? _vm;
	private readonly ContextMenu _contextMenu;
	private readonly MenuItem _lineNumbersItem;
	private readonly MenuItem _timestampsItem;
	private readonly MenuItem _wordWrapItem;

	public OutputPanelView()
	{
		InitializeComponent();
		AddHandler(KeyDownEvent, OnPreviewKeyDown, RoutingStrategies.Tunnel);
		DataContextChanged += (_, _) => _vm = DataContext as MainWindowViewModel;

		MenuItem Item(string header, Action action, KeyGesture? gesture = null)
		{
			var item = new MenuItem { Header = header };
			if (gesture is not null)
				item.InputGesture = gesture;
			item.Click += (_, _) => action();
			return item;
		}

		var menu = new ContextMenu();
		menu.Items.Add(Item("Copy", () => _ = CopySelectionAsync(), new KeyGesture(Key.C, KeyModifiers.Control)));
		menu.Items.Add(Item("Copy All", () => _ = (_vm?.CopyOutputAsync(FilteredEntries()) ?? Task.CompletedTask)));
		menu.Items.Add(new Separator());
		menu.Items.Add(Item("Clear All", () =>
		{
			if (_vm?.ClearOutputCommand.CanExecute(null) == true)
				_vm.ClearOutputCommand.Execute(null);
		}, new KeyGesture(Key.L, KeyModifiers.Control)));
		menu.Items.Add(new Separator());
		_lineNumbersItem = Item("Show Line Numbers", () =>
		{
			if (_vm is not null)
				_vm.Output.ShowLineNumbers = !_vm.Output.ShowLineNumbers;
		});
		_lineNumbersItem.ToggleType = MenuItemToggleType.CheckBox;
		menu.Items.Add(_lineNumbersItem);
		_timestampsItem = Item("Show Timestamps", () =>
		{
			if (_vm is not null)
				_vm.Output.ShowTimestamps = !_vm.Output.ShowTimestamps;
		});
		_timestampsItem.ToggleType = MenuItemToggleType.CheckBox;
		menu.Items.Add(_timestampsItem);
		_wordWrapItem = Item("Word Wrap", () =>
		{
			if (_vm is not null)
				_vm.Output.WordWrap = !_vm.Output.WordWrap;
		}, new KeyGesture(Key.W, KeyModifiers.Control));
		_wordWrapItem.ToggleType = MenuItemToggleType.CheckBox;
		menu.Items.Add(_wordWrapItem);
		menu.Opening += (_, _) =>
		{
			if (_vm is null)
				return;
			_lineNumbersItem.IsChecked = _vm.Output.ShowLineNumbers;
			_timestampsItem.IsChecked = _vm.Output.ShowTimestamps;
			_wordWrapItem.IsChecked = _vm.Output.WordWrap;
		};
		_contextMenu = menu;
		OutputList.ContextMenu = menu;
	}

	/// <summary>The Output context menu (tests/automation).</summary>
	public ContextMenu? OutputContextMenu => _contextMenu;

	/// <summary>The Show output from source selector (tests/automation).</summary>
	public ComboBox SourceSelector => SourceCombo;

	/// <summary>The output list control (tests/automation).</summary>
	public ListBox EntriesList => OutputList;

	public bool ContainsFocus()
	{
		if (TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is Visual focused)
			return ReferenceEquals(focused, this) || this.IsVisualAncestorOf(focused);
		return false;
	}

	private IReadOnlyList<OutputEntry> FilteredEntries() =>
		(_vm?.Output.FilteredEntries ?? Enumerable.Empty<OutputEntry>()).ToList();

	private IReadOnlyList<OutputEntry> SelectedEntries() =>
		OutputList.SelectedItems?.OfType<OutputEntry>().ToList() ?? new List<OutputEntry>();

	private async Task CopySelectionAsync()
	{
		if (_vm is null)
			return;
		var selected = SelectedEntries();
		if (selected.Count > 0)
			await _vm.CopyOutputAsync(selected);
		else
			await _vm.CopyOutputAsync(null);
	}

	private async void OnPreviewKeyDown(object? sender, KeyEventArgs e)
	{
		if (_vm is null)
			return;
		var ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control);
		var shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
		var alt = e.KeyModifiers.HasFlag(KeyModifiers.Alt);
		if (ctrl && !shift && !alt && e.Key == Key.C)
		{
			e.Handled = true;
			await CopySelectionAsync();
			return;
		}
		if (ctrl && !shift && !alt && e.Key == Key.L)
		{
			e.Handled = true;
			if (_vm.ClearOutputCommand.CanExecute(null))
				_vm.ClearOutputCommand.Execute(null);
			return;
		}
		if (ctrl && !shift && !alt && e.Key == Key.A)
		{
			OutputList.SelectAll();
			e.Handled = true;
			return;
		}
		if (ctrl && !shift && !alt && e.Key == Key.S)
		{
			e.Handled = true;
			await _vm.SaveOutputAsync();
			return;
		}
	}

	private async void SaveOutput_Click(object? sender, RoutedEventArgs e)
	{
		if (_vm is not null)
			await _vm.SaveOutputAsync();
	}
}
