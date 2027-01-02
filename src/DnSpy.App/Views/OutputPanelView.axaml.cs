using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.VisualTree;
using DnSpy.App.Services;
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
	private readonly MenuItem _highlightLineItem;
	private readonly MenuItem _virtualSpaceItem;
	private ScrollViewer? _listScrollViewer;
	private OutputPanelViewModel? _subscribedOutput;

	public OutputPanelView()
	{
		InitializeComponent();
		AddHandler(KeyDownEvent, OnPreviewKeyDown, RoutingStrategies.Tunnel);
		AddHandler(PointerWheelChangedEvent, OnOutputPointerWheel, RoutingStrategies.Tunnel);
		DataContextChanged += OnDataContextChanged;
		AttachedToVisualTree += (_, _) => AttachScrollViewer();
		LayoutUpdated += (_, _) => UpdateVirtualSpacePadding();

		MenuItem Item(string header, Action action, KeyGesture? gesture = null)
		{
			var item = new MenuItem { Header = Localization.T(header) };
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
		});
		ChordGesture.TryAttach(_wordWrapItem, "Ctrl+E, Ctrl+W");
		_wordWrapItem.ToggleType = MenuItemToggleType.CheckBox;
		menu.Items.Add(_wordWrapItem);
		_highlightLineItem = Item("Highlight Current Line", () =>
		{
			if (_vm is not null)
				_vm.Output.HighlightCurrentLine = !_vm.Output.HighlightCurrentLine;
		});
		_highlightLineItem.ToggleType = MenuItemToggleType.CheckBox;
		menu.Items.Add(_highlightLineItem);
		_virtualSpaceItem = Item("Show Virtual Space", () =>
		{
			if (_vm is not null)
				_vm.Output.ShowVirtualSpace = !_vm.Output.ShowVirtualSpace;
		});
		_virtualSpaceItem.ToggleType = MenuItemToggleType.CheckBox;
		menu.Items.Add(_virtualSpaceItem);
		menu.Opening += (_, _) =>
		{
			if (_vm is null)
				return;
			_lineNumbersItem.IsChecked = _vm.Output.ShowLineNumbers;
			_timestampsItem.IsChecked = _vm.Output.ShowTimestamps;
			_wordWrapItem.IsChecked = _vm.Output.WordWrap;
			_highlightLineItem.IsChecked = _vm.Output.HighlightCurrentLine;
			_virtualSpaceItem.IsChecked = _vm.Output.ShowVirtualSpace;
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

	/// <summary>Internal row ScrollViewer, exposed for virtual-space state assertions.</summary>
	public ScrollViewer? EntriesScrollViewer => _listScrollViewer;

	/// <summary>Bottom padding applied to the output scroll extent when VirtualSpace is enabled.</summary>
	public double VirtualSpaceBottomPadding { get; private set; }

	private void OnDataContextChanged(object? sender, EventArgs e)
	{
		if (_subscribedOutput is not null)
		{
			_subscribedOutput.PropertyChanged -= Output_PropertyChanged;
			_subscribedOutput.OptionsChanged -= Output_OptionsChanged;
		}
		_vm = DataContext as MainWindowViewModel;
		_subscribedOutput = _vm?.Output;
		if (_subscribedOutput is not null)
		{
			_subscribedOutput.PropertyChanged += Output_PropertyChanged;
			_subscribedOutput.OptionsChanged += Output_OptionsChanged;
		}
		AttachScrollViewer();
		ApplyOutputOptionVisuals();
	}

	private void Output_PropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
	{
		if (e.PropertyName == nameof(OutputPanelViewModel.ShowVirtualSpace))
			UpdateVirtualSpacePadding();
		if (e.PropertyName is nameof(OutputPanelViewModel.ForceClearTypeIfNeeded) or nameof(OutputPanelViewModel.CurrentEntry) or
			nameof(OutputPanelViewModel.WordWrap) or nameof(OutputPanelViewModel.WordWrapVisualGlyphs))
			ApplyOutputOptionVisuals();
	}

	private void Output_OptionsChanged(object? sender, EventArgs e) => ApplyOutputOptionVisuals();

	private void ApplyOutputOptionVisuals()
	{
		var mode = _vm?.Output.ForceClearTypeIfNeeded == true
			? TextRenderingMode.SubpixelAntialias
			: TextRenderingMode.Unspecified;
		TextOptions.SetTextRenderingMode(this, mode);
		if (OutputList is not null)
			TextOptions.SetTextRenderingMode(OutputList, mode);
	}

	private void OnOutputPointerWheel(object? sender, PointerWheelEventArgs e)
	{
		if (_vm is null || (e.KeyModifiers & KeyModifiers.Control) == 0 || !_vm.Output.MouseWheelZoom)
			return;
		double next = e.Delta.Y > 0
			? DnSpy.App.Controls.CodeView.GetNextZoomInLevel(_vm.Output.Zoom)
			: DnSpy.App.Controls.CodeView.GetNextZoomOutLevel(_vm.Output.Zoom);
		_vm.Output.Zoom = next;
		e.Handled = true;
	}

	private void AttachScrollViewer()
	{
		AttachScrollViewerOnly();
		UpdateVirtualSpacePadding();
	}

	private void AttachScrollViewerOnly()
	{
		if (_listScrollViewer is not null || OutputList is null)
			return;
		_listScrollViewer = OutputList.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault();
	}

	private void UpdateVirtualSpacePadding()
	{
		if (_listScrollViewer is null)
			AttachScrollViewerOnly();
		if (_listScrollViewer is null || _vm is null)
			return;
		var viewport = _listScrollViewer.Viewport.Height > 0 ? _listScrollViewer.Viewport.Height : _listScrollViewer.Bounds.Height;
		var bottom = _vm.Output.ShowVirtualSpace ? Math.Max(0, viewport) : 0;
		VirtualSpaceBottomPadding = bottom;
		var padding = _listScrollViewer.Padding;
		if (!NearlyEqual(padding.Bottom, bottom))
			_listScrollViewer.Padding = new Thickness(padding.Left, padding.Top, padding.Right, bottom);
	}

	private static bool NearlyEqual(double a, double b) => Math.Abs(a - b) < 0.5;

	private void OutputList_SelectionChanged(object? sender, SelectionChangedEventArgs e)
	{
		if (_vm is null)
			return;
		var selected = OutputList.SelectedItems?.OfType<OutputEntry>().LastOrDefault();
		if (selected is null && OutputList.SelectedItem is OutputEntry single)
			selected = single;
		if (selected is not null)
			_vm.Output.CurrentEntry = selected;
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
		{
			await _vm.CopyOutputAsync(selected);
			return;
		}
		var current = _vm.Output.CurrentEntry ?? FilteredEntries().FirstOrDefault();
		if (current is null)
		{
			await _vm.CopyOutputAsync(null);
			return;
		}
		if (!_vm.Output.CutOrCopyBlankLineIfNoSelection && string.IsNullOrWhiteSpace(current.DisplayMessage))
			return;
		await _vm.CopyOutputAsync(new[] { current });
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
