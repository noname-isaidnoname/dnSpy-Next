using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using DnSpy.App.Controls;
using DnSpy.App.Services;

namespace DnSpy.App.Views;

/// <summary>
/// Metadata table document view: table selector, row list with decoded columns and baseline
/// metadata table operations (sort whole/selection, copy/paste records, Go to RID, show in hex).
/// </summary>
public sealed class HexMetadataTableView : UserControl
{
	private readonly ComboBox _tableCombo;
	private readonly ListBox _rowsList;
	private readonly Grid _headerGrid;
	private readonly TextBlock _statusText;
	private readonly Button _sortButton;
	private readonly Button _sortSelectionButton;
	private readonly Button _copyButton;
	private readonly Button _copyTextButton;
	private readonly Button _pasteButton;
	private readonly Button _goToRidButton;
	private readonly Button _showInHexButton;
	private readonly Dictionary<string, double> _columnWidths = new(StringComparer.Ordinal);
	private bool _suppressTableCombo;
	private HexMetadataTable? _model;
	private bool _hasInfo;

	private const string MonoFont = "JetBrains Mono, Cascadia Mono, Fira Code, DejaVu Sans Mono, Liberation Mono, monospace";

	public event EventHandler<(long Offset, long Length)>? GoToOffsetRequested;
	/// <summary>Optional test/host clipboard hook.</summary>
	public Func<string, Task>? ClipboardWriter { get; set; }
	/// <summary>Optional test/host clipboard read hook.</summary>
	public Func<Task<string?>>? ClipboardReader { get; set; }
	/// <summary>Optional prompt hook used by Go to RID when invoked interactively.</summary>
	public Func<string, string, string?, Task<string?>>? PromptAsync { get; set; }

	public HexMetadataTable? Model => _model;
	public string StatusMessage { get; private set; } = string.Empty;
	public bool CanSort => _model?.CanSort == true;
	public IReadOnlyList<HexMetadataTableRow> SelectedRows => _rowsList.SelectedItems?.OfType<HexMetadataTableRow>().ToList() ?? new List<HexMetadataTableRow>();
	public IReadOnlyList<string> TableNames => _model?.TableNames ?? Array.Empty<string>();
	public string? SelectedTableName => _model?.TableName;
	public int RowCount => _model?.Rows.Count ?? 0;
	public Control RowsControl => _rowsList;
	public ComboBox TableSelector => _tableCombo;

	public HexMetadataTableView()
	{
		_tableCombo = new ComboBox { Width = 230, MinHeight = 26, HorizontalAlignment = HorizontalAlignment.Left };
		_tableCombo.SelectionChanged += (_, _) => OnTableChanged();

		_sortButton = MakeButton("Sort Table", "Sort the metadata table (Ctrl+Shift+T)", async () => { SortTable(); await Task.CompletedTask; });
		_sortSelectionButton = MakeButton("Sort Selection", "Sort the selected contiguous rows", async () => { SortSelection(); await Task.CompletedTask; });
		_copyButton = MakeButton("Copy", "Copy selected records as hex bytes (Ctrl+C)", async () => await CopySelectionAsync());
		_copyTextButton = MakeButton("Copy Text", "Copy selected records as text (Ctrl+Shift+C)", async () => await CopyTextAsync());
		_pasteButton = MakeButton("Paste", "Paste hex record bytes at the selected row (Ctrl+V)", async () => await PasteAsync());
		_goToRidButton = MakeButton("Go to RID", "Scroll to a row identifier (Ctrl+G)", async () => await PromptGoToRidAsync());
		_showInHexButton = MakeButton("Show in Hex", "Select the selected records in the hex editor (Ctrl+X)", async () => { ShowSelectionInHex(); await Task.CompletedTask; });

		var toolbar = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
		foreach (var control in new Control[] { _tableCombo, _sortButton, _sortSelectionButton, _copyButton, _copyTextButton, _pasteButton, _goToRidButton, _showInHexButton })
		{
			if (control is Button b)
				b.Margin = new Thickness(4, 0, 0, 0);
			toolbar.Children.Add(control);
		}

		_headerGrid = new Grid
		{
			Height = 26,
			Background = new SolidColorBrush(ThemeManager.Current.CardBackground),
			Margin = new Thickness(0, 0, 0, 2),
			HorizontalAlignment = HorizontalAlignment.Left,
		};
		_rowsList = new ListBox
		{
			SelectionMode = SelectionMode.Multiple,
			HorizontalAlignment = HorizontalAlignment.Stretch,
			VerticalAlignment = VerticalAlignment.Stretch,
			Background = new SolidColorBrush(ThemeManager.Current.CodeBackground),
			BorderBrush = new SolidColorBrush(ThemeManager.Current.Border),
			BorderThickness = new Thickness(1),
			Padding = new Thickness(0),
			IsTabStop = true,
		};
		_rowsList.Styles.Add(new Style(x => x.OfType<ListBoxItem>())
		{
			Setters =
			{
				new Setter(MinHeightProperty, 21.0),
				new Setter(PaddingProperty, new Thickness(0)),
			},
		});
		ScrollViewer.SetHorizontalScrollBarVisibility(_rowsList, ScrollBarVisibility.Auto);
		ScrollViewer.SetVerticalScrollBarVisibility(_rowsList, ScrollBarVisibility.Auto);
		_rowsList.ItemTemplate = new FuncDataTemplate<HexMetadataTableRow>((row, _) => BuildRow(row));
		_rowsList.SelectionChanged += (_, _) => UpdateButtons();
		_rowsList.KeyDown += OnRowsKeyDown;
		_rowsList.DoubleTapped += (_, _) => ShowSelectionInHex();

		var contextMenu = new ContextMenu();
		contextMenu.Items.Add(MakeMenuItem("Sort Table", "Ctrl+Shift+T", async () => { SortTable(); await Task.CompletedTask; }));
		contextMenu.Items.Add(MakeMenuItem("Sort Selection", "", async () => { SortSelection(); await Task.CompletedTask; }));
		contextMenu.Items.Add(new Separator());
		contextMenu.Items.Add(MakeMenuItem("Copy", "Ctrl+C", async () => await CopySelectionAsync()));
		contextMenu.Items.Add(MakeMenuItem("Copy as Text", "Ctrl+Shift+C", async () => await CopyTextAsync()));
		contextMenu.Items.Add(MakeMenuItem("Paste", "Ctrl+V", async () => await PasteAsync()));
		contextMenu.Items.Add(new Separator());
		contextMenu.Items.Add(MakeMenuItem("Go to RID...", "Ctrl+G", async () => await PromptGoToRidAsync()));
		contextMenu.Items.Add(MakeMenuItem("Show in Hex Editor", "Ctrl+X", async () => { ShowSelectionInHex(); await Task.CompletedTask; }));
		_rowsList.ContextMenu = contextMenu;

		var headerScroll = new ScrollViewer
		{
			Content = _headerGrid,
			HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
			VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
			Height = 28,
		};
		var listHost = new Border { Child = _rowsList };
		var grid = new Grid
		{
			RowDefinitions = new RowDefinitions("Auto,Auto,Auto,*,Auto"),
			Margin = new Thickness(8),
			RowSpacing = 4,
		};
		Grid.SetRow(toolbar, 0);
		grid.Children.Add(toolbar);
		Grid.SetRow(headerScroll, 1);
		grid.Children.Add(headerScroll);
		Grid.SetRow(listHost, 3);
		grid.Children.Add(listHost);
		_statusText = new TextBlock
		{
			FontSize = 11.5,
			Foreground = new SolidColorBrush(ThemeManager.Current.TextSecondary),
			TextWrapping = TextWrapping.Wrap,
			MinHeight = 18,
		};
		Grid.SetRow(_statusText, 4);
		grid.Children.Add(_statusText);
		Content = grid;
		UpdateButtons();
	}

	private static Button MakeButton(string label, string tooltip, Func<Task> action)
	{
		var button = new Button { Content = Localization.T(label), MinHeight = 26, Padding = new Thickness(8, 2), FontSize = 12 };
		ToolTip.SetTip(button, Localization.T(tooltip));
		button.Click += async (_, _) => await action();
		return button;
	}

	private static MenuItem MakeMenuItem(string header, string gesture, Func<Task> action)
	{
		var item = new MenuItem { Header = Localization.T(header) };
		item.Click += async (_, _) => await action();
		return item;
	}

	/// <summary>Binds the view to a metadata table model.</summary>
	public void SetModel(HexMetadataTable model)
	{
		if (_model is not null)
			_model.Changed -= OnModelChanged;
		_model = model ?? throw new ArgumentNullException(nameof(model));
		_model.Changed += OnModelChanged;
		_suppressTableCombo = true;
		try
		{
			_tableCombo.ItemsSource = _model.TableNames;
			_tableCombo.SelectedItem = _model.TableName;
		}
		finally
		{
			_suppressTableCombo = false;
		}
		RefreshView();
	}

	private void OnModelChanged(object? sender, EventArgs e) => RefreshView();

	private void OnTableChanged()
	{
		if (_suppressTableCombo || _model is null)
			return;
		if (_tableCombo.SelectedItem is string name && _model.SelectTable(name))
			SetStatus(string.Format(Localization.T("Table {0} ({1} rows)"), name, _model.RowCount));
	}

	/// <summary>Selects a metadata table by name.</summary>
	public bool SelectTable(string tableName)
	{
		if (_model is null || !_model.SelectTable(tableName))
			return false;
		_suppressTableCombo = true;
		try { _tableCombo.SelectedItem = _model.TableName; }
		finally { _suppressTableCombo = false; }
		SetStatus(string.Format(Localization.T("Table {0} ({1} rows)"), _model.TableName, _model.RowCount));
		return true;
	}

	private void RefreshView()
	{
		if (_model is null)
		{
			_rowsList.ItemsSource = null;
			_headerGrid.Children.Clear();
			_headerGrid.ColumnDefinitions.Clear();
			return;
		}
		_hasInfo = _model.Rows.Any(r => !string.IsNullOrEmpty(r.Info));
		BuildColumnWidths();
		BuildHeader();
		_rowsList.ItemsSource = null;
		_rowsList.ItemsSource = _model.Rows;
		UpdateButtons();
	}

	private void BuildColumnWidths()
	{
		_columnWidths.Clear();
		if (_model is null)
			return;
		_columnWidths["RID"] = 64;
		_columnWidths["Token"] = 96;
		_columnWidths["Offset"] = 100;
		int maxRows = Math.Min(_model.Rows.Count, 2000);
		for (int ci = 0; ci < _model.Columns.Count; ci++)
		{
			int maxLen = _model.Columns[ci].Name.Length;
			for (int r = 0; r < maxRows; r++)
				maxLen = Math.Max(maxLen, _model.Rows[r].GetCell(ci).Length);
			_columnWidths["C" + ci] = Math.Clamp(maxLen * 7.6 + 14, 52, 220);
		}
		if (_hasInfo)
		{
			int maxLen = 4;
			for (int r = 0; r < maxRows; r++)
				maxLen = Math.Max(maxLen, _model.Rows[r].Info.Length);
			_columnWidths["Info"] = Math.Clamp(maxLen * 7.6 + 14, 80, 260);
		}
	}

	private void BuildHeader()
	{
		_headerGrid.Children.Clear();
		_headerGrid.ColumnDefinitions.Clear();
		if (_model is null)
			return;
		double total = 0;
		void AddHeader(string text, string key, bool right = false)
		{
			double w = _columnWidths.TryGetValue(key, out var width) ? width : 80;
			_headerGrid.ColumnDefinitions.Add(new ColumnDefinition(w, GridUnitType.Pixel));
			var tb = new TextBlock
			{
				Text = text,
				FontFamily = new FontFamily(MonoFont),
				FontSize = 11.5,
				FontWeight = FontWeight.SemiBold,
				Foreground = new SolidColorBrush(ThemeManager.Current.TextSecondary),
				VerticalAlignment = VerticalAlignment.Center,
				Margin = new Thickness(4, 0),
				TextTrimming = TextTrimming.CharacterEllipsis,
			};
			if (right)
				tb.TextAlignment = TextAlignment.Right;
			Grid.SetColumn(tb, _headerGrid.ColumnDefinitions.Count - 1);
			_headerGrid.Children.Add(tb);
			total += w;
		}
		AddHeader(Localization.T("RID"), "RID");
		AddHeader(Localization.T("Token"), "Token");
		AddHeader(Localization.T("Offset"), "Offset");
		for (int ci = 0; ci < _model.Columns.Count; ci++)
			AddHeader(_model.Columns[ci].Name, "C" + ci);
		if (_hasInfo)
			AddHeader(Localization.T("Info"), "Info");
		_headerGrid.Width = total;
	}

	private Control BuildRow(HexMetadataTableRow? row)
	{
		var grid = new Grid { HorizontalAlignment = HorizontalAlignment.Left };
		if (row is null)
			return grid;
		double total = 0;
		void AddCell(string text, string key)
		{
			double w = _columnWidths.TryGetValue(key, out var width) ? width : 80;
			grid.ColumnDefinitions.Add(new ColumnDefinition(w, GridUnitType.Pixel));
			var tb = new TextBlock
			{
				Text = text,
				FontFamily = new FontFamily(MonoFont),
				FontSize = 11.5,
				Foreground = new SolidColorBrush(ThemeManager.Current.TextPrimary),
				VerticalAlignment = VerticalAlignment.Center,
				Margin = new Thickness(4, 1),
				TextTrimming = TextTrimming.CharacterEllipsis,
			};
			Grid.SetColumn(tb, grid.ColumnDefinitions.Count - 1);
			grid.Children.Add(tb);
			total += w;
		}
		AddCell(row.RidString, "RID");
		AddCell(row.TokenString, "Token");
		AddCell(row.OffsetString, "Offset");
		for (int ci = 0; ci < row.Cells.Length; ci++)
			AddCell(row.Cells[ci], "C" + ci);
		if (_hasInfo)
			AddCell(row.Info, "Info");
		grid.Width = total;
		return grid;
	}

	/// <summary>Selects rows by zero-based index.</summary>
	public void SelectRows(params int[] indices)
	{
		_rowsList.SelectedItems?.Clear();
		if (_model is null)
			return;
		foreach (int index in indices)
		{
			if (index >= 0 && index < _model.Rows.Count)
				_rowsList.SelectedItems?.Add(_model.Rows[index]);
		}
		UpdateButtons();
	}

	/// <summary>Selects a single row by RID and scrolls it into view.</summary>
	public bool GoToRid(uint rid)
	{
		if (_model is null)
			return false;
		if (!_model.TryGoToRid(rid, out var row, out var error) || row is null)
		{
			SetStatus(error ?? Localization.T("Row not found."));
			return false;
		}
		_rowsList.SelectedItems?.Clear();
		_rowsList.SelectedItems?.Add(row);
		_rowsList.ScrollIntoView(row);
		_rowsList.Focus();
		SetStatus(string.Format(Localization.T("RID {0} (token 0x{1}) at {2}"), rid, row.Token.ToString("X8", CultureInfo.InvariantCulture), row.OffsetString));
		return true;
	}

	public bool SortTable()
	{
		if (_model is null)
			return false;
		bool ok = _model.SortTable(out var error);
		SetStatus(ok ? string.Format(Localization.T("Sorted table {0}"), _model.TableName) : string.Format(Localization.T("Sort failed: {0}"), error));
		return ok;
	}

	public bool SortSelection()
	{
		if (_model is null)
			return false;
		bool ok = _model.SortSelection(SelectedRows, out var error);
		SetStatus(ok ? string.Format(Localization.T("Sorted selection in {0}"), _model.TableName) : string.Format(Localization.T("Sort selection failed: {0}"), error));
		return ok;
	}

	public string CopySelectionText()
	{
		if (_model is null)
			return string.Empty;
		var rows = SelectedRows;
		if (rows.Count == 0)
			rows = _model.Rows.Where(r => r.Index == 0).ToList();
		string text = _model.CopyRecordsHex(rows);
		return text;
	}

	public string CopyTextString()
	{
		if (_model is null)
			return string.Empty;
		var rows = SelectedRows;
		if (rows.Count == 0)
			rows = _model.Rows.Where(r => r.Index == 0).ToList();
		return _model.CopyRecordsText(rows);
	}

	public async Task<string> CopySelectionAsync()
	{
		string text = CopySelectionText();
		if (text.Length == 0)
		{
			SetStatus(Localization.T("Select metadata rows to copy."));
			return text;
		}
		await SetClipboardAsync(text);
		SetStatus(string.Format(Localization.T("Copied {0} record(s) as hex"), SelectedRows.Count));
		return text;
	}

	public async Task<string> CopyTextAsync()
	{
		string text = CopyTextString();
		if (text.Length == 0)
		{
			SetStatus(Localization.T("Select metadata rows to copy."));
			return text;
		}
		await SetClipboardAsync(text);
		SetStatus(string.Format(Localization.T("Copied {0} record(s) as text"), SelectedRows.Count));
		return text;
	}

	public bool PasteRecords(string? text)
	{
		if (_model is null)
			return false;
		var start = SelectedRows.FirstOrDefault() ?? _model.Rows.FirstOrDefault();
		bool ok = _model.PasteRecordsHex(text, start, out int pasted, out var error);
		SetStatus(ok ? string.Format(Localization.T("Pasted {0} record(s) at RID {1}"), pasted, start?.Rid) : string.Format(Localization.T("Paste failed: {0}"), error));
		return ok;
	}

	private async Task PasteAsync()
	{
		string? text;
		if (ClipboardReader is not null)
		{
			try { text = await ClipboardReader(); }
			catch { text = null; }
		}
		else
		{
			var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
			text = clipboard is null ? null : await clipboard.TryGetTextAsync();
		}
		PasteRecords(text);
	}

	private async Task SetClipboardAsync(string text)
	{
		if (ClipboardWriter is not null)
		{
			await ClipboardWriter(text);
			return;
		}
		var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
		if (clipboard is not null)
		{
			try { await clipboard.SetTextAsync(text); }
			catch { }
		}
	}

	public void ShowSelectionInHex()
	{
		if (_model is null)
			return;
		var rows = SelectedRows;
		if (rows.Count == 0)
			return;
		var ordered = rows.OrderBy(r => r.Index).ToList();
		long start = ordered[0].FileOffset;
		long end = ordered[^1].FileOffset + ordered[^1].RowSize;
		GoToOffsetRequested?.Invoke(this, (start, Math.Max(1, end - start)));
		SetStatus(string.Format(Localization.T("Showing 0x{0}..0x{1} in hex editor"), start.ToString("X", CultureInfo.InvariantCulture), (end - 1).ToString("X", CultureInfo.InvariantCulture)));
	}

	private async Task PromptGoToRidAsync()
	{
		string? input = null;
		if (PromptAsync is not null)
			input = await PromptAsync(Localization.T("Go to RID"), string.Format(Localization.T("Row identifier (1..{0}):"), RowCount), "1");
		if (string.IsNullOrWhiteSpace(input))
			return;
		input = input.Trim();
		bool parsed = input.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
			? uint.TryParse(input[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint rid)
			: uint.TryParse(input, NumberStyles.Integer, CultureInfo.InvariantCulture, out rid);
		if (!parsed)
		{
			SetStatus(string.Format(Localization.T("Invalid row identifier: {0}"), input));
			return;
		}
		GoToRid(rid);
	}

	private void OnRowsKeyDown(object? sender, KeyEventArgs e)
	{
		bool ctrl = (e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Meta)) != 0;
		bool shift = (e.KeyModifiers & KeyModifiers.Shift) != 0;
		if (ctrl && !shift && e.Key == Key.C)
		{
			_ = CopySelectionAsync();
			e.Handled = true;
		}
		else if (ctrl && shift && e.Key == Key.C)
		{
			_ = CopyTextAsync();
			e.Handled = true;
		}
		else if (ctrl && !shift && e.Key == Key.V)
		{
			_ = PasteAsync();
			e.Handled = true;
		}
		else if (ctrl && !shift && e.Key == Key.G)
		{
			_ = PromptGoToRidAsync();
			e.Handled = true;
		}
		else if (ctrl && !shift && e.Key == Key.X)
		{
			ShowSelectionInHex();
			e.Handled = true;
		}
		else if (ctrl && shift && e.Key == Key.T)
		{
			SortTable();
			e.Handled = true;
		}
	}

	private void UpdateButtons()
	{
		if (_sortButton is null)
			return;
		bool sortable = CanSort;
		bool hasSelection = SelectedRows.Count > 0;
		_sortButton.IsEnabled = sortable && RowCount > 1;
		_sortSelectionButton.IsEnabled = sortable && SelectedRows.Count > 1;
		_copyButton.IsEnabled = RowCount > 0;
		_copyTextButton.IsEnabled = RowCount > 0;
		_pasteButton.IsEnabled = RowCount > 0 && _model?.Document.IsReadOnly == false;
		_goToRidButton.IsEnabled = RowCount > 0;
		_showInHexButton.IsEnabled = hasSelection;
	}

	private void SetStatus(string message)
	{
		StatusMessage = message;
		if (_statusText is not null)
			_statusText.Text = message;
	}
}

/// <summary>Non-modal window hosting a <see cref="HexMetadataTableView"/> for the active hex document.</summary>
public sealed class HexMetadataTableWindow : Window
{
	public HexMetadataTableView View { get; }

	public HexMetadataTableWindow(HexDocument document, string? tableName = null)
	{
		Title = Localization.T("Metadata Table");
		Width = 1080;
		Height = 680;
		MinWidth = 720;
		MinHeight = 420;
		WindowStartupLocation = WindowStartupLocation.CenterOwner;
		ShowInTaskbar = false;
		var model = new HexMetadataTable(document, tableName);
		View = new HexMetadataTableView();
		View.SetModel(model);
		Content = View;
		Opened += (_, _) => View.TableSelector.Focus();
	}
}
