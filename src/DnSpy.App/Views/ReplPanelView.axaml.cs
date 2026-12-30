using System.Collections.Specialized;
using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DnSpy.App.ViewModels;

namespace DnSpy.App.Views;

/// <summary>C# Interactive (REPL) panel: syntax-highlighted input editor, output transcript,
/// baseline history/commands/context menu and toolbar.</summary>
public partial class ReplPanelView : UserControl
{
	private MainWindowViewModel? _vm;
	private ContextMenu? _contextMenu;
	private MenuItem? _lineNumbersItem;
	private MenuItem? _wordWrapItem;

	public ReplPanelView()
	{
		InitializeComponent();
		AddHandler(KeyDownEvent, OnPreviewKeyDown, RoutingStrategies.Tunnel);
		BuildContextMenu();
		ReplInput.EditorContextMenu = _contextMenu;
		AddHandler(PointerWheelChangedEvent, OnReplPointerWheel, RoutingStrategies.Tunnel, handledEventsToo: true);
		OutputHost.ContextMenu = _contextMenu;
		DataContextChanged += OnDataContextChanged;
	}

	private void OnDataContextChanged(object? sender, EventArgs e)
	{
		if (_vm is not null)
			_vm.ScriptOutputLines.CollectionChanged -= OnOutputLinesChanged;
		_vm = DataContext as MainWindowViewModel;
		if (_vm is not null)
		{
			_vm.ScriptOutputLines.CollectionChanged += OnOutputLinesChanged;
			_vm.PropertyChanged += OnVmPropertyChanged;
			_lineNumbersItem!.IsChecked = _vm.ReplLineNumbers;
			_wordWrapItem!.IsChecked = _vm.ReplWordWrap;
			ApplyOutputScrollBars();
		}
	}

	private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
	{
		if (e.PropertyName is nameof(MainWindowViewModel.ReplHorizontalScrollBar) or nameof(MainWindowViewModel.ReplVerticalScrollBar))
			ApplyOutputScrollBars();
	}

	private void ApplyOutputScrollBars()
	{
		if (_vm is null || OutputScroll is null)
			return;
		OutputScroll.HorizontalScrollBarVisibility = _vm.ReplHorizontalScrollBar ? Avalonia.Controls.Primitives.ScrollBarVisibility.Auto : Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled;
		OutputScroll.VerticalScrollBarVisibility = _vm.ReplVerticalScrollBar ? Avalonia.Controls.Primitives.ScrollBarVisibility.Auto : Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled;
	}

	private void OnOutputLinesChanged(object? sender, NotifyCollectionChangedEventArgs e)
	{
		Dispatcher.UIThread.Post(() =>
		{
			try { OutputScroll.ScrollToEnd(); } catch { }
		}, DispatcherPriority.Background);
	}

	/// <summary>The input editor control (tests/automation).</summary>
	private void OnReplPointerWheel(object? sender, PointerWheelEventArgs e)
	{
		if (_vm is null || (e.KeyModifiers & KeyModifiers.Control) == 0 || !_vm.ReplMouseWheelZoom)
			return;
		if (e.Delta.Y > 0)
			_vm.ReplZoom = DnSpy.App.Controls.CodeView.GetNextZoomInLevel(_vm.ReplZoom);
		else if (e.Delta.Y < 0)
			_vm.ReplZoom = DnSpy.App.Controls.CodeView.GetNextZoomOutLevel(_vm.ReplZoom);
		e.Handled = true;
	}

	public DnSpy.App.Controls.ReplEditorView Editor => ReplInput;

	/// <summary>The REPL context menu (tests/automation).</summary>
	public ContextMenu? ReplContextMenu => _contextMenu;

	public bool ContainsFocus()
	{
		if (TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is Visual focused)
			return ReferenceEquals(focused, this) || this.IsVisualAncestorOf(focused) || ReferenceEquals(focused, ReplInput);
		return false;
	}

	public bool IsEditorFocused() =>
		TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is Visual focused &&
		(ReferenceEquals(focused, ReplInput) || ReplInput.IsVisualAncestorOf(focused));

	private void BuildContextMenu()
	{
		MenuItem Item(string header, Action action, KeyGesture? gesture = null)
		{
			var item = new MenuItem { Header = header };
			if (gesture is not null)
				item.InputGesture = gesture;
			item.Click += (_, _) => action();
			return item;
		}

		var menu = new ContextMenu();
		menu.Items.Add(Item("Reset", () =>
		{
			if (_vm?.ResetScriptCommand.CanExecute(null) == true)
				_vm.ResetScriptCommand.Execute(null);
		}));
		menu.Items.Add(new Separator());
		menu.Items.Add(Item("Cut", () => ReplInput.Cut(), new KeyGesture(Key.X, KeyModifiers.Control)));
		menu.Items.Add(Item("Copy", () => ReplInput.Copy(), new KeyGesture(Key.C, KeyModifiers.Control)));
		menu.Items.Add(Item("Copy Code", () => _ = (_vm?.CopyReplCodeAsync() ?? Task.CompletedTask), new KeyGesture(Key.C, KeyModifiers.Control | KeyModifiers.Shift)));
		menu.Items.Add(Item("Paste", () => ReplInput.Paste(), new KeyGesture(Key.V, KeyModifiers.Control)));
		menu.Items.Add(new Separator());
		menu.Items.Add(Item("Save", () => _ = (_vm?.SaveReplTextAsync() ?? Task.CompletedTask), new KeyGesture(Key.S, KeyModifiers.Control)));
		menu.Items.Add(Item("Save Code", () => _ = (_vm?.SaveReplCodeAsync() ?? Task.CompletedTask), new KeyGesture(Key.S, KeyModifiers.Control | KeyModifiers.Shift)));
		menu.Items.Add(new Separator());
		menu.Items.Add(Item("Clear Screen", () =>
		{
			_vm?.ClearScriptScreen();
			ReplInput.FocusEditor();
		}, new KeyGesture(Key.L, KeyModifiers.Control)));
		menu.Items.Add(new Separator());
		_lineNumbersItem = Item("Show Line Numbers", () => _vm?.ToggleReplLineNumbers());
		_lineNumbersItem.ToggleType = MenuItemToggleType.CheckBox;
		menu.Items.Add(_lineNumbersItem);
		_wordWrapItem = Item("Word Wrap", () => _vm?.ToggleReplWordWrap());
		_wordWrapItem.ToggleType = MenuItemToggleType.CheckBox;
		_wordWrapItem.InputGesture = new KeyGesture(Key.W, KeyModifiers.Control);
		menu.Items.Add(_wordWrapItem);
		menu.Opening += (_, _) =>
		{
			if (_vm is null)
				return;
			if (_lineNumbersItem is not null)
				_lineNumbersItem.IsChecked = _vm.ReplLineNumbers;
			if (_wordWrapItem is not null)
				_wordWrapItem.IsChecked = _vm.ReplWordWrap;
		};
		_contextMenu = menu;
	}

	private async Task SubmitInputAsync()
	{
		if (_vm is null || _vm.IsScriptRunning)
			return;
		_vm.ScriptCode = ReplInput.Text ?? "";
		if (!string.IsNullOrWhiteSpace(_vm.ScriptCode))
			await _vm.RunScriptAsync();
		ReplInput.FocusEditor();
	}

	private async void OnPreviewKeyDown(object? sender, KeyEventArgs e)
	{
		if (_vm is null)
			return;
		var ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control);
		var shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
		var alt = e.KeyModifiers.HasFlag(KeyModifiers.Alt);

		if (e.Key == Key.Enter && !alt)
		{
			if (shift)
				return; // Shift+Enter inserts a newline in the editor.
			var text = ReplInput.Text ?? _vm.ScriptCode;
			if (!ctrl && !_vm.IsReplCompleteSubmission(text))
			{
				// Incomplete submission: let the editor insert a newline (continuation).
				return;
			}
			e.Handled = true;
			await SubmitInputAsync();
			return;
		}
		if (e.Key == Key.Escape && !ctrl && !shift && !alt)
		{
			_vm.ClearReplInput();
			e.Handled = true;
			ReplInput.FocusEditor();
			return;
		}
		if (e.Key == Key.Up && alt)
		{
			e.Handled = true;
			if (ctrl)
				_vm.ReplHistorySearchPrevious();
			else
				_vm.ReplHistoryPrevious();
			ReplInput.SetCaretToEnd();
			return;
		}
		if (e.Key == Key.Down && alt)
		{
			e.Handled = true;
			if (ctrl)
				_vm.ReplHistorySearchNext();
			else
				_vm.ReplHistoryNext();
			ReplInput.SetCaretToEnd();
			return;
		}
		if (ctrl && shift && !alt && e.Key == Key.C)
		{
			e.Handled = true;
			await _vm.CopyReplCodeAsync();
			return;
		}
		if (ctrl && !shift && !alt && e.Key == Key.L)
		{
			e.Handled = true;
			_vm.ClearScriptScreen();
			ReplInput.FocusEditor();
			return;
		}
		if (ctrl && !alt && e.Key == Key.S)
		{
			e.Handled = true;
			if (shift)
				await _vm.SaveReplCodeAsync();
			else
				await _vm.SaveReplTextAsync();
			return;
		}
	}

	private void WordWrap_Click(object? sender, RoutedEventArgs e)
	{
		if (_vm is null)
			return;
		_vm.SetReplWordWrap(WordWrapCheck.IsChecked == true);
	}

	private void LineNumbers_Click(object? sender, RoutedEventArgs e)
	{
		if (_vm is null)
			return;
		_vm.SetReplLineNumbers(LineNumbersCheck.IsChecked == true);
	}

	private async void SaveRepl_Click(object? sender, RoutedEventArgs e)
	{
		if (_vm is not null)
			await _vm.SaveReplTextAsync();
	}

	private async void SaveCode_Click(object? sender, RoutedEventArgs e)
	{
		if (_vm is not null)
			await _vm.SaveReplCodeAsync();
	}
}
