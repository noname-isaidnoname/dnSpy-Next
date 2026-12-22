using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Primitives.PopupPositioning;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Threading;
using DnSpy.App.Services;
using DnSpy.Extensions;

namespace DnSpy.App.Controls;

/// <summary>
/// Theme-aware completion popup anchored below the editor caret. Shows the item list with icons,
/// the 16 category filter toggles and a separate syntax-highlighted description panel containing
/// the selected item's signature and XML documentation.
/// </summary>
internal sealed class CompletionPopupView
{
	private const double MaxListHeight = 220;
	private const double MinPopupWidth = 280;
	private const double MaxPopupWidth = 500;
	private const double DescriptionMaxWidth = 520;

	private readonly IResourceHost _resources;
	private readonly Popup _popup;
	private readonly Border _listPanel;
	private readonly Border _descriptionPanel;
	private readonly StackPanel _descriptionPanelContent;
	private readonly ScrollViewer _scrollViewer;
	private readonly StackPanel _rowsPanel;
	private readonly WrapPanel _filtersPanel;
	private readonly List<Border> _rows = new();
	private readonly List<TextBlock> _rowTexts = new();
	private readonly List<string> _rowKinds = new();
	private readonly List<IDisposable?> _backgroundBindings = new();
	private readonly List<CompletionFilterItem> _filters;
	private readonly List<ToggleButton> _filterButtons = new();
	private IReadOnlyList<CSharpCompletionItem> _items = Array.Empty<CSharpCompletionItem>();
	private CSharpCompletionItem? _selectedItem;
	private TextBlock? _descriptionSignature;
	private TextBlock? _descriptionDocumentation;
	private string? _descriptionText;
	private bool _suppressFilterEvents;
	private CancellationTokenSource? _descriptionCts;
	private int _descriptionGeneration;

	public CompletionPopupView(IResourceHost resources, Control placementTarget)
	{
		_resources = resources;
		_filters = CSharpCompletionFilterCatalog.Create().ToList();

		_rowsPanel = new StackPanel
		{
			Orientation = Orientation.Vertical,
			Spacing = 0,
			Focusable = false,
		};
		_scrollViewer = new ScrollViewer
		{
			Content = _rowsPanel,
			MaxHeight = MaxListHeight,
			HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
			VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
			Focusable = false,
			Padding = new Thickness(0),
		};

		_filtersPanel = new WrapPanel
		{
			Orientation = Orientation.Horizontal,
			Focusable = false,
		};
		BuildFilterButtons();

		var listGrid = new Grid
		{
			RowDefinitions = new RowDefinitions("*,Auto"),
			Focusable = false,
		};
		listGrid.Children.Add(_scrollViewer);
		Grid.SetRow(_filtersPanel, 1);
		listGrid.Children.Add(_filtersPanel);

		_listPanel = new Border
		{
			Child = listGrid,
			BorderThickness = new Thickness(1),
			CornerRadius = new CornerRadius(3),
			MinWidth = MinPopupWidth,
			MaxWidth = MaxPopupWidth,
			ClipToBounds = true,
			Focusable = false,
			BoxShadow = new BoxShadows(new BoxShadow
			{
				Blur = 10,
				OffsetY = 2,
				Color = Color.FromArgb(90, 0, 0, 0),
			}),
		};
		BindResource(_listPanel, Border.BackgroundProperty, "PanelBackgroundBrush");
		BindResource(_listPanel, Border.BorderBrushProperty, "BorderBrushX");

		_descriptionPanelContent = new StackPanel
		{
			Orientation = Orientation.Vertical,
			Spacing = 4,
			Focusable = false,
		};
		_descriptionPanel = new Border
		{
			Child = _descriptionPanelContent,
			BorderThickness = new Thickness(1),
			CornerRadius = new CornerRadius(3),
			Padding = new Thickness(8, 6),
			MinWidth = 220,
			MaxWidth = DescriptionMaxWidth,
			IsVisible = false,
			Focusable = false,
			VerticalAlignment = VerticalAlignment.Top,
			Margin = new Thickness(2, 0, 0, 0),
			BoxShadow = new BoxShadows(new BoxShadow
			{
				Blur = 10,
				OffsetY = 2,
				Color = Color.FromArgb(90, 0, 0, 0),
			}),
		};
		BindResource(_descriptionPanel, Border.BackgroundProperty, "PanelBackgroundBrush");
		BindResource(_descriptionPanel, Border.BorderBrushProperty, "BorderBrushX");

		var root = new StackPanel
		{
			Orientation = Orientation.Horizontal,
			Focusable = false,
			Background = Brushes.Transparent,
		};
		root.Children.Add(_listPanel);
		root.Children.Add(_descriptionPanel);

		_popup = new Popup
		{
			Child = root,
			PlacementTarget = placementTarget,
			Placement = PlacementMode.AnchorAndGravity,
			PlacementAnchor = PopupAnchor.TopLeft,
			PlacementGravity = PopupGravity.BottomRight,
			IsLightDismissEnabled = false,
			ShouldUseOverlayLayer = true,
			Focusable = false,
		};
	}

	public event Action<int>? ItemClicked;

	public event Action<string>? FilterToggled;

	/// <summary>Raised when the pointer enters a row (hover selection without accepting).</summary>
	public event Action<int>? ItemHovered;

	public Popup Popup => _popup;

	public IReadOnlyList<Control> Rows => _rows;

	public IReadOnlyList<ToggleButton> FilterButtons => _filterButtons;

	public bool IsOpen => _popup.IsOpen;

	public int Count => _items.Count;

	public int SelectedIndex { get; private set; } = -1;

	public string? DescriptionText => _descriptionText;

	public bool IsDescriptionVisible => _descriptionPanel.IsVisible;

	public void Open(IReadOnlyList<CSharpCompletionItem> items, Point caretPoint, int selectedIndex)
	{
		SetItems(items);
		UpdatePosition(caretPoint);
		if (!_popup.IsOpen)
			_popup.IsOpen = true;
		Select(selectedIndex, ensureVisible: true);
	}

	public void SetItems(IReadOnlyList<CSharpCompletionItem> items)
	{
		Clear();
		_items = items;
		for (int i = 0; i < items.Count; i++)
			AddRow(i, items[i]);
		ApplyTheme(ThemeManager.Current);
	}

	public void UpdatePosition(Point caretPoint)
	{
		_popup.HorizontalOffset = caretPoint.X;
		_popup.VerticalOffset = caretPoint.Y;
	}

	public void Select(int index, bool ensureVisible)
	{
		if (_rows.Count == 0 || index < 0 || index >= _rows.Count)
		{
			SelectedIndex = -1;
			for (int i = 0; i < _rows.Count; i++)
			{
				_backgroundBindings[i]?.Dispose();
				_backgroundBindings[i] = BindResource(_rows[i], Border.BackgroundProperty, "PanelBackgroundBrush");
			}
			UpdateDescription(null);
			return;
		}
		index = Math.Clamp(index, 0, _rows.Count - 1);
		SelectedIndex = index;
		for (int i = 0; i < _rows.Count; i++)
		{
			_backgroundBindings[i]?.Dispose();
			var key = i == index ? "SelectedBackgroundBrush" : "PanelBackgroundBrush";
			_backgroundBindings[i] = BindResource(_rows[i], Border.BackgroundProperty, key);
		}
		UpdateDescription(_items.Count > index ? _items[index] : null);
		if (ensureVisible)
		{
			var row = _rows[index];
			Dispatcher.UIThread.Post(() =>
			{
				if (SelectedIndex == index && _popup.IsOpen)
					row.BringIntoView();
			}, DispatcherPriority.Background);
		}
	}

	public void Close()
	{
		if (_popup.IsOpen)
			_popup.IsOpen = false;
	}

	public void Clear()
	{
		CancelPendingDescription();
		foreach (var binding in _backgroundBindings)
			binding?.Dispose();
		_backgroundBindings.Clear();
		_rows.Clear();
		_rowTexts.Clear();
		_rowKinds.Clear();
		_rowsPanel.Children.Clear();
		_items = Array.Empty<CSharpCompletionItem>();
		SelectedIndex = -1;
		UpdateDescription(null);
	}

	public void ApplyTheme(ThemePalette palette)
	{
		for (int i = 0; i < _rowTexts.Count; i++)
			_rowTexts[i].Foreground = KindBrush(_rowKinds[i], palette);
		UpdateDescription(_selectedItem, palette);
	}

	public bool ToggleFilter(string accessKey)
	{
		foreach (var button in _filterButtons)
		{
			if (button.Tag is CompletionFilterItem filter &&
				string.Equals(filter.AccessKey, accessKey, StringComparison.OrdinalIgnoreCase))
			{
				button.IsChecked = button.IsChecked != true;
				return true;
			}
		}
		return false;
	}

	public bool IsFilterChecked(string accessKey)
	{
		foreach (var filter in _filters)
		{
			if (string.Equals(filter.AccessKey, accessKey, StringComparison.OrdinalIgnoreCase))
				return filter.IsChecked;
		}
		return false;
	}

	public void ResetFilterStates()
	{
		_suppressFilterEvents = true;
		try
		{
			for (int i = 0; i < _filterButtons.Count && i < _filters.Count; i++)
			{
				_filters[i].IsChecked = false;
				_filterButtons[i].IsChecked = false;
			}
		}
		finally
		{
			_suppressFilterEvents = false;
		}
	}

	public IReadOnlyList<CompletionFilterItem> Filters => _filters;

	private void BuildFilterButtons()
	{
		foreach (var filter in _filters)
		{
			var icon = new Image
			{
				Width = 16,
				Height = 16,
				Source = IconProvider.Get(filter.IconHint),
				Stretch = Stretch.Uniform,
			};
			var button = new ToggleButton
			{
				Width = 24,
				Height = 24,
				Padding = new Thickness(0),
				Margin = new Thickness(0),
				MinWidth = 0,
				MinHeight = 0,
				Focusable = false,
				Background = Brushes.Transparent,
				Content = icon,
				IsChecked = filter.IsChecked,
				Tag = filter,
			};
			ToolTip.SetTip(button, $"{filter.ToolTip} (Alt+{filter.AccessKey})");
			button.IsCheckedChanged += (_, _) =>
			{
				filter.IsChecked = button.IsChecked == true;
				if (!_suppressFilterEvents)
					FilterToggled?.Invoke(filter.AccessKey);
			};
			_filterButtons.Add(button);
			_filtersPanel.Children.Add(button);
		}
	}

	private void AddRow(int index, CSharpCompletionItem item)
	{
		var kind = string.IsNullOrWhiteSpace(item.Kind) ? "Symbol" : item.Kind.Trim();
		var iconHint = CSharpCompletionFilterCatalog.IconHintForKind(kind);
		var icon = new Image
		{
			Width = 16,
			Height = 16,
			Source = IconProvider.Get(iconHint),
			VerticalAlignment = VerticalAlignment.Center,
			Margin = new Thickness(0, 0, 5, 0),
			Stretch = Stretch.Uniform,
		};

		var displayText = GetListText(item);
		var displayBlock = new TextBlock
		{
			Text = displayText,
			FontSize = 12.5,
			MaxWidth = MaxPopupWidth - 42,
			TextTrimming = TextTrimming.CharacterEllipsis,
			VerticalAlignment = VerticalAlignment.Center,
			Foreground = KindBrush(kind, ThemeManager.Current),
		};

		var grid = new Grid
		{
			ColumnDefinitions = new ColumnDefinitions("Auto,*"),
			Focusable = false,
		};
		grid.Children.Add(icon);
		Grid.SetColumn(displayBlock, 1);
		grid.Children.Add(displayBlock);

		var row = new Border
		{
			Child = grid,
			Padding = new Thickness(8, 3),
			Focusable = false,
			Cursor = new Cursor(StandardCursorType.Hand),
			Tag = index,
			Background = Brushes.Transparent,
		};
		row.Classes.Add("completion-row");
		var tip = string.IsNullOrWhiteSpace(item.Signature) ? displayText : item.Signature;
		ToolTip.SetTip(row, tip);

		row.PointerPressed += (_, e) =>
		{
			if (!e.GetCurrentPoint(row).Properties.IsLeftButtonPressed)
				return;
			e.Handled = true;
			ItemClicked?.Invoke(index);
		};
		row.PointerEntered += (_, _) => ItemHovered?.Invoke(index);
		row.PointerMoved += (_, _) => ItemHovered?.Invoke(index);

		_rows.Add(row);
		_rowTexts.Add(displayBlock);
		_rowKinds.Add(kind);
		_backgroundBindings.Add(null);
		_rowsPanel.Children.Add(row);
	}

	private void UpdateDescription(CSharpCompletionItem? item, ThemePalette? palette = null)
	{
		_selectedItem = item;
		if (item is null)
		{
			_descriptionPanel.IsVisible = false;
			_descriptionText = null;
			_descriptionSignature = null;
			_descriptionDocumentation = null;
			_descriptionPanelContent.Children.Clear();
			return;
		}

		palette ??= ThemeManager.Current;
		string? signature = item.Signature;
		if (string.IsNullOrWhiteSpace(signature))
			signature = item.DisplayText;
		string? documentation = item.XmlDocumentation;

		_descriptionText = string.IsNullOrWhiteSpace(documentation)
			? signature
			: signature + Environment.NewLine + documentation;
		_descriptionPanel.IsVisible = true;
		_descriptionPanelContent.Children.Clear();
		RenderDescription(item, palette, signature, documentation);

		// Refresh the description asynchronously; a newer selection cancels the pending render.
		CancelPendingDescription();
		var cts = new CancellationTokenSource();
		_descriptionCts = cts;
		int generation = ++_descriptionGeneration;
		_ = RefreshDescriptionAsync(item, palette, signature, documentation, generation, cts.Token);
	}

	private void CancelPendingDescription()
	{
		var cts = _descriptionCts;
		_descriptionCts = null;
		if (cts is null)
			return;
		try { cts.Cancel(); } catch { }
		cts.Dispose();
	}

	private async Task RefreshDescriptionAsync(
		CSharpCompletionItem item,
		ThemePalette palette,
		string? signature,
		string? documentation,
		int generation,
		CancellationToken cancellationToken)
	{
		try {
			// Yield to let selection changes cancel stale description work before building UI.
			await Task.Yield();
			if (cancellationToken.IsCancellationRequested || generation != _descriptionGeneration || !ReferenceEquals(_selectedItem, item))
				return;
			if (Dispatcher.UIThread.CheckAccess()) {
				_descriptionPanelContent.Children.Clear();
				RenderDescription(item, palette, signature, documentation);
			}
		}
		catch (OperationCanceledException) {
			// Superseded by a newer selection.
		}
	}

	private void RenderDescription(CSharpCompletionItem item, ThemePalette palette, string? signature, string? documentation)
	{
		if (item.DescriptionParts is { Count: > 0 } parts) {
			_descriptionSignature = SyntaxTooltipBuilder.CreateTaggedText(parts, palette, 12.5, wrap: true);
			_descriptionPanelContent.Children.Add(_descriptionSignature);
			_descriptionDocumentation = null;
			if (!string.IsNullOrWhiteSpace(documentation)) {
				_descriptionDocumentation = SyntaxTooltipBuilder.CreateDocumentationText(documentation!, palette, 11.5, wrap: true);
				_descriptionPanelContent.Children.Add(_descriptionDocumentation);
			}
			return;
		}
		_descriptionSignature = SyntaxTooltipBuilder.CreateSignatureText(signature ?? string.Empty, palette, 12.5, wrap: true);
		_descriptionPanelContent.Children.Add(_descriptionSignature);
		_descriptionDocumentation = null;
		if (!string.IsNullOrWhiteSpace(documentation)) {
			_descriptionDocumentation = SyntaxTooltipBuilder.CreateDocumentationText(documentation!, palette, 11.5, wrap: true);
			_descriptionPanelContent.Children.Add(_descriptionDocumentation);
		}
	}

	internal static string GetListText(CSharpCompletionItem item)
	{
		if (!string.IsNullOrWhiteSpace(item.FilterText))
		{
			// FilterText is the bare symbol name, except for constructors where it is the type name.
			return item.FilterText;
		}
		var display = string.IsNullOrEmpty(item.DisplayText) ? item.InsertionText : item.DisplayText;
		var paren = display.IndexOf('(');
		if (paren > 0 && item.Kind is "Method" or "ExtensionMethod")
			return display[..paren];
		return display;
	}

	private IDisposable BindResource(AvaloniaObject target, AvaloniaProperty property, string resourceKey)
		=> target.Bind(property, _resources.GetResourceObservable(resourceKey));

	private static IBrush KindBrush(string kind, ThemePalette palette)
	{
		var color = kind switch
		{
			"Method" => palette.SyntaxMethodName,
			"ExtensionMethod" => palette.SyntaxExtensionMethod,
			"Property" => palette.SyntaxInstanceProperty,
			"Field" => palette.SyntaxInstanceField,
			"Event" => palette.SyntaxInstanceEvent,
			"Local" or "Parameter" or "TypeParameter" => palette.SyntaxLocal,
			"Constant" => palette.SyntaxNumber,
			"Interface" => palette.SyntaxInterface,
			"Enum" => palette.SyntaxEnum,
			"Struct" => palette.SyntaxValueType,
			"Delegate" => palette.SyntaxDelegate,
			"Class" or "Alias" => palette.SyntaxTypeName,
			"Namespace" => palette.SyntaxNamespace,
			"Keyword" => palette.SyntaxKeyword,
			_ => palette.TextPrimary,
		};
		return new ImmutableSolidColorBrush(color);
	}
}
