using System.Globalization;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using DnSpy.App.Controls;
using DnSpy.Core;

namespace DnSpy.App.Views;

/// <summary>
/// Baseline "Go to Metadata" dialog (Ctrl+M): metadata token/table row, member RVA, #Blob,
/// #Strings, #US and #GUID navigation.
/// </summary>
public sealed class HexGoToMetadataDialog : Window
{
	public static readonly IReadOnlyList<string> ModeNames = new[]
	{
		"Metadata Token / Table Row", "Method Body (Member RVA)", "#Blob", "#Strings", "#US", "#GUID",
	};

	private readonly HexDocument? _document;
	private readonly HexStructureMap? _map;
	private readonly byte[]? _bytes;
	private readonly long _currentOffset;
	private readonly ComboBox _modeBox;
	private readonly TextBox _valueBox;
	private readonly TextBlock _infoText;
	private readonly TextBlock _errorText;
	private readonly Button _okButton;

	public HexGoToMetadataDialog() : this(null, null, null, 0) { }

	public HexGoToMetadataDialog(HexDocument? document, HexStructureMap? map, LoadedAssembly? assembly = null, long currentOffset = 0)
	{
		Title = "Go to Metadata";
		Width = 460;
		Height = 250;
		CanResize = false;
		WindowStartupLocation = WindowStartupLocation.CenterOwner;
		ShowInTaskbar = false;
		_document = document;
		_map = map ?? (document is not null ? HexStructureMap.TryBuild(assembly, document.Bytes) : null);
		_bytes = document?.Bytes;
		_currentOffset = currentOffset;

		_modeBox = new ComboBox { ItemsSource = ModeNames, SelectedIndex = 0, HorizontalAlignment = HorizontalAlignment.Stretch };
		_valueBox = new TextBox { PlaceholderText = "Token, offset, index or RVA", HorizontalAlignment = HorizontalAlignment.Stretch };
		_infoText = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = Brushes.Gray };
		_errorText = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = Brushes.OrangeRed, IsVisible = false };
		_okButton = new Button { Content = "OK", IsDefault = true, MinWidth = 80 };
		var cancelButton = new Button { Content = "Cancel", IsCancel = true, MinWidth = 80 };
		_okButton.Click += (_, _) => TryAccept();
		cancelButton.Click += (_, _) => Close();
		_modeBox.SelectionChanged += (_, _) => UpdateForMode();
		_valueBox.TextChanged += (_, _) => UpdateValidation();
		_valueBox.KeyDown += (_, e) => { if (e.Key == Avalonia.Input.Key.Enter) { TryAccept(); e.Handled = true; } };

		var grid = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,Auto,Auto"), Margin = new Thickness(14), RowSpacing = 8 };
		var modeRow = new Grid { ColumnDefinitions = new ColumnDefinitions("110,*"), ColumnSpacing = 8 };
		modeRow.Children.Add(new TextBlock { Text = "Kind", VerticalAlignment = VerticalAlignment.Center });
		Grid.SetColumn(_modeBox, 1);
		modeRow.Children.Add(_modeBox);
		Grid.SetRow(modeRow, 0);
		grid.Children.Add(modeRow);
		var valueRow = new Grid { ColumnDefinitions = new ColumnDefinitions("110,*"), ColumnSpacing = 8 };
		valueRow.Children.Add(new TextBlock { Text = "Value", VerticalAlignment = VerticalAlignment.Center });
		Grid.SetColumn(_valueBox, 1);
		valueRow.Children.Add(_valueBox);
		Grid.SetRow(valueRow, 1);
		grid.Children.Add(valueRow);
		var infoPanel = new StackPanel { Spacing = 4 };
		infoPanel.Children.Add(_infoText);
		infoPanel.Children.Add(_errorText);
		Grid.SetRow(infoPanel, 2);
		grid.Children.Add(infoPanel);
		var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
		buttons.Children.Add(_okButton);
		buttons.Children.Add(cancelButton);
		Grid.SetRow(buttons, 3);
		grid.Children.Add(buttons);
		Content = grid;

		// Seed the value with the 32-bit value at the caret (baseline behavior).
		if (_bytes is not null && currentOffset >= 0 && currentOffset + 4 <= _bytes.Length)
			_valueBox.Text = "0x" + BitConverter.ToUInt32(_bytes, (int)currentOffset).ToString("X8", CultureInfo.InvariantCulture);
		Opened += (_, _) => _valueBox.Focus();
		UpdateForMode();
	}

	public int ModeIndex
	{
		get => _modeBox.SelectedIndex;
		set { _modeBox.SelectedIndex = Math.Clamp(value, 0, ModeNames.Count - 1); UpdateForMode(); }
	}

	public string ModeName => ModeNames[Math.Clamp(ModeIndex, 0, ModeNames.Count - 1)];

	public string ValueText
	{
		get => _valueBox.Text ?? string.Empty;
		set { _valueBox.Text = value ?? string.Empty; UpdateValidation(); }
	}

	public long ResultOffset { get; private set; }
	public long ResultLength { get; private set; }
	public bool Accepted { get; private set; }
	public string? ValidationError { get; private set; }

	private void UpdateForMode()
	{
		switch (ModeName)
		{
			case "#Blob": _valueBox.PlaceholderText = "#Blob heap offset (e.g. 0x12)"; break;
			case "#Strings": _valueBox.PlaceholderText = "#Strings heap offset (e.g. 0x12)"; break;
			case "#US": _valueBox.PlaceholderText = "#US heap offset or 0x70 token"; break;
			case "#GUID": _valueBox.PlaceholderText = "#GUID heap index (1-based)"; break;
			case "Method Body (Member RVA)": _valueBox.PlaceholderText = "MethodDef/FieldRVA token (e.g. 0x06000001)"; break;
			default: _valueBox.PlaceholderText = "Metadata token / table row (e.g. 0x02000001 or TypeDef 1)"; break;
		}
		UpdateValidation();
	}

	private void UpdateValidation()
	{
		if (_modeBox is null)
			return;
		Validate();
	}

	public bool Validate()
	{
		ResultOffset = -1;
		ResultLength = 0;
		if (_document is null || _bytes is null || _map is null)
		{
			ValidationError = "No hex document.";
			ShowError();
			return false;
		}
		string text = ValueText.Trim();
		if (text.Length == 0)
		{
			ValidationError = "Enter a value.";
			ShowError();
			return false;
		}
		switch (ModeName)
		{
			case "Metadata Token / Table Row":
			{
				if (!TryParseUInt(text, out uint token))
				{
					if (HexAddressing.TryTableRowToFileOffset(_bytes, text, out long off, out string desc))
					{
						ResultOffset = off;
						ResultLength = 1;
						return Success(desc);
					}
					ValidationError = "Invalid metadata token or table row.";
					ShowError();
					return false;
				}
				if (!_map.TryTokenRowOffset(token, out long rowOffset))
				{
					ValidationError = $"Token 0x{token:X8} was not found in this image.";
					ShowError();
					return false;
				}
				if (!_map.TryGetTableInfo((dnlib.DotNet.MD.Table)(token >> 24), out var table) ||
					!_map.TryGetTableRowOffset(table.Table, token & 0x00FFFFFF, out rowOffset, out int rowSize))
				{
					ValidationError = $"Token 0x{token:X8} was not found in this image.";
					ShowError();
					return false;
				}
				ResultOffset = rowOffset;
				ResultLength = rowSize;
				return Success($"{table.Name} row {token & 0x00FFFFFF} (0x{rowOffset:X})");
			}
			case "Method Body (Member RVA)":
			{
				if (!TryParseUInt(text, out uint token))
				{
					ValidationError = "Invalid metadata token.";
					ShowError();
					return false;
				}
				var tableId = (dnlib.DotNet.MD.Table)(token >> 24);
				if (tableId != dnlib.DotNet.MD.Table.Method && tableId != dnlib.DotNet.MD.Table.FieldRVA)
				{
					ValidationError = "Token must be a MethodDef or FieldRVA token.";
					ShowError();
					return false;
				}
				uint rid = token & 0x00FFFFFF;
				if (!_map.TryGetTableRowOffset(tableId, rid, out long rowOffset, out int rowSize) ||
					rowOffset < 0 || rowOffset + 4 > _bytes.Length)
				{
					ValidationError = $"Token 0x{token:X8} was not found in this image.";
					ShowError();
					return false;
				}
				uint rva = BitConverter.ToUInt32(_bytes, (int)rowOffset);
				if (rva == 0)
				{
					ValidationError = "The member has no RVA/body.";
					ShowError();
					return false;
				}
				long target = HexAddressing.RvaToFileOffset(_bytes, rva);
				if (target < 0 || target >= _bytes.Length)
				{
					ValidationError = "The member RVA does not map into this file.";
					ShowError();
					return false;
				}
				ResultOffset = target;
				ResultLength = 0;
				return Success($"RVA 0x{rva:X} -> 0x{target:X}");
			}
			case "#Blob":
			case "#Strings":
			case "#US":
			{
				if (!TryParseUInt(text, out uint value))
				{
					ValidationError = "Invalid heap offset.";
					ShowError();
					return false;
				}
				string heap = ModeName;
				if (heap == "#US" && (value >> 24) == 0x70)
					value &= 0x00FFFFFF;
				if (!_map.TryGetHeap(heap, out long start, out long length) || value >= length)
				{
					ValidationError = $"{heap} offset 0x{value:X} is outside the heap.";
					ShowError();
					return false;
				}
				ResultOffset = start + value;
				ResultLength = 0;
				return Success($"{heap} + 0x{value:X} -> 0x{ResultOffset:X}");
			}
			case "#GUID":
			{
				if (!TryParseUInt(text, out uint index) || index == 0)
				{
					ValidationError = "GUID index must be a positive integer.";
					ShowError();
					return false;
				}
				if (!_map.TryGetHeap("#GUID", out long start, out long length) || (long)(index - 1) * 16 + 16 > length)
				{
					ValidationError = $"GUID index {index} is outside the #GUID heap.";
					ShowError();
					return false;
				}
				ResultOffset = start + (long)(index - 1) * 16;
				ResultLength = 16;
				return Success($"#GUID[{index}] -> 0x{ResultOffset:X}");
			}
			default:
				ValidationError = "Unsupported metadata kind.";
				ShowError();
				return false;
		}
	}

	private bool Success(string info)
	{
		ValidationError = null;
		_errorText.IsVisible = false;
		_infoText.Text = info;
		_okButton.IsEnabled = true;
		return true;
	}

	private void ShowError()
	{
		_errorText.Text = ValidationError ?? "Invalid value.";
		_errorText.IsVisible = true;
		_infoText.Text = string.Empty;
		_okButton.IsEnabled = false;
	}

	public bool TryAccept()
	{
		if (!Validate())
			return false;
		Accepted = true;
		Close(true);
		return true;
	}

	internal static bool TryParseUInt(string text, out uint value)
	{
		text = text.Trim();
		if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
			return uint.TryParse(text[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out value);
		return uint.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
	}

	internal static bool TryParseLong(string text, out long value)
	{
		text = text.Trim();
		if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
			return long.TryParse(text[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out value);
		if (text.EndsWith("h", StringComparison.OrdinalIgnoreCase) && text.Length > 1)
			return long.TryParse(text[..^1], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out value);
		return long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
	}
}

/// <summary>Baseline Select dialog (Ctrl+L): select range by position kinds and position/length.</summary>
public sealed class HexSelectDialog : Window
{
	public static readonly IReadOnlyList<string> PositionModeNames = new[] { "Position", "File", "RVA", "Current Position" };
	public static readonly IReadOnlyList<string> LengthModeNames = new[] { "Position", "Length" };

	private readonly byte[]? _bytes;
	private readonly long _documentLength;
	private readonly long _currentOffset;
	private readonly ComboBox _positionModeBox;
	private readonly ComboBox _lengthModeBox;
	private readonly TextBox _startBox;
	private readonly TextBox _endBox;
	private readonly TextBlock _infoText;
	private readonly TextBlock _errorText;
	private readonly Button _okButton;

	public HexSelectDialog() : this((byte[]?)null, 0, 0) { }

	public HexSelectDialog(HexDocument? document, long currentOffset = 0, long currentSelectionStart = 0)
		: this(document?.Bytes, document?.Length ?? 0, currentOffset)
	{
		StartText = currentSelectionStart.ToString(CultureInfo.InvariantCulture);
		EndText = currentOffset.ToString(CultureInfo.InvariantCulture);
	}

	private HexSelectDialog(byte[]? bytes, long documentLength, long currentOffset)
	{
		Title = "Select";
		Width = 520;
		Height = 230;
		CanResize = false;
		WindowStartupLocation = WindowStartupLocation.CenterOwner;
		ShowInTaskbar = false;
		_bytes = bytes;
		_documentLength = documentLength;
		_currentOffset = currentOffset;

		_positionModeBox = new ComboBox { ItemsSource = PositionModeNames, SelectedIndex = 0, Width = 160 };
		_lengthModeBox = new ComboBox { ItemsSource = LengthModeNames, SelectedIndex = 1, Width = 160 };
		_startBox = new TextBox { PlaceholderText = "Start (decimal or 0x hex)", HorizontalAlignment = HorizontalAlignment.Stretch };
		_endBox = new TextBox { PlaceholderText = "End position or length", HorizontalAlignment = HorizontalAlignment.Stretch };
		_infoText = new TextBlock { Foreground = Brushes.Gray, TextWrapping = TextWrapping.Wrap };
		_errorText = new TextBlock { Foreground = Brushes.OrangeRed, TextWrapping = TextWrapping.Wrap, IsVisible = false };
		_okButton = new Button { Content = "OK", IsDefault = true, MinWidth = 80 };
		var cancelButton = new Button { Content = "Cancel", IsCancel = true, MinWidth = 80 };
		_okButton.Click += (_, _) => TryAccept();
		cancelButton.Click += (_, _) => Close();
		_positionModeBox.SelectionChanged += (_, _) => UpdateValidation();
		_lengthModeBox.SelectionChanged += (_, _) => UpdateValidation();
		_startBox.TextChanged += (_, _) => UpdateValidation();
		_endBox.TextChanged += (_, _) => UpdateValidation();

		var grid = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,Auto,Auto,Auto"), Margin = new Thickness(14), RowSpacing = 8 };
		var modeRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
		modeRow.Children.Add(new TextBlock { Text = "Position", Width = 70, VerticalAlignment = VerticalAlignment.Center });
		modeRow.Children.Add(_positionModeBox);
		modeRow.Children.Add(new TextBlock { Text = "End", Width = 36, VerticalAlignment = VerticalAlignment.Center });
		modeRow.Children.Add(_lengthModeBox);
		Grid.SetRow(modeRow, 0);
		grid.Children.Add(modeRow);
		var startRow = new Grid { ColumnDefinitions = new ColumnDefinitions("70,*") };
		startRow.Children.Add(new TextBlock { Text = "Start", VerticalAlignment = VerticalAlignment.Center });
		Grid.SetColumn(_startBox, 1);
		startRow.Children.Add(_startBox);
		Grid.SetRow(startRow, 1);
		grid.Children.Add(startRow);
		var endRow = new Grid { ColumnDefinitions = new ColumnDefinitions("70,*") };
		endRow.Children.Add(new TextBlock { Text = "End", VerticalAlignment = VerticalAlignment.Center });
		Grid.SetColumn(_endBox, 1);
		endRow.Children.Add(_endBox);
		Grid.SetRow(endRow, 2);
		grid.Children.Add(endRow);
		var infoPanel = new StackPanel { Spacing = 4 };
		infoPanel.Children.Add(_infoText);
		infoPanel.Children.Add(_errorText);
		Grid.SetRow(infoPanel, 3);
		grid.Children.Add(infoPanel);
		var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
		buttons.Children.Add(_okButton);
		buttons.Children.Add(cancelButton);
		Grid.SetRow(buttons, 4);
		grid.Children.Add(buttons);
		Content = grid;
		Opened += (_, _) => _startBox.Focus();
		UpdateValidation();
	}

	public int PositionModeIndex
	{
		get => _positionModeBox.SelectedIndex;
		set { _positionModeBox.SelectedIndex = Math.Clamp(value, 0, PositionModeNames.Count - 1); UpdateValidation(); }
	}
	public string PositionModeName => PositionModeNames[Math.Clamp(PositionModeIndex, 0, PositionModeNames.Count - 1)];

	public int LengthModeIndex
	{
		get => _lengthModeBox.SelectedIndex;
		set { _lengthModeBox.SelectedIndex = Math.Clamp(value, 0, LengthModeNames.Count - 1); UpdateValidation(); }
	}
	public string LengthModeName => LengthModeNames[Math.Clamp(LengthModeIndex, 0, LengthModeNames.Count - 1)];

	public string StartText
	{
		get => _startBox.Text ?? string.Empty;
		set { _startBox.Text = value ?? string.Empty; UpdateValidation(); }
	}

	public string EndText
	{
		get => _endBox.Text ?? string.Empty;
		set { _endBox.Text = value ?? string.Empty; UpdateValidation(); }
	}

	public long ResultOffset { get; private set; }
	public long ResultLength { get; private set; }
	public bool Accepted { get; private set; }
	public string? ValidationError { get; private set; }

	private void UpdateValidation()
	{
		if (_startBox is null)
			return;
		Validate();
	}

	public bool Validate()
	{
		ResultOffset = 0;
		ResultLength = 0;
		if (_documentLength <= 0)
		{
			ValidationError = "No hex document.";
			ShowError();
			return false;
		}
		if (!HexGoToMetadataDialog.TryParseLong(StartText, out long startValue) || startValue < 0)
		{
			ValidationError = "Enter a valid start position.";
			ShowError();
			return false;
		}
		if (!HexGoToMetadataDialog.TryParseLong(EndText, out long endValue) || endValue < 0)
		{
			ValidationError = "Enter a valid end position or length.";
			ShowError();
			return false;
		}
		long start = ToPhysical(startValue, PositionModeName, _currentOffset);
		long endInclusive;
		if (LengthModeName == "Length")
		{
			if (endValue <= 0)
			{
				ValidationError = "Length must be positive.";
				ShowError();
				return false;
			}
			endInclusive = start + endValue - 1;
		}
		else
		{
			endInclusive = ToPhysical(endValue, PositionModeName, _currentOffset);
		}
		if (start < 0 || start >= _documentLength)
		{
			ValidationError = $"Start offset 0x{start:X} is outside the document (length 0x{_documentLength:X}).";
			ShowError();
			return false;
		}
		if (endInclusive < start)
		{
			ValidationError = "End position must be at or after the start position.";
			ShowError();
			return false;
		}
		if (endInclusive >= _documentLength)
			endInclusive = _documentLength - 1;
		ResultOffset = start;
		ResultLength = endInclusive - start + 1;
		ValidationError = null;
		_errorText.IsVisible = false;
		_infoText.Text = $"Select 0x{ResultOffset:X}..0x{ResultOffset + ResultLength - 1:X} ({ResultLength} bytes)";
		_okButton.IsEnabled = true;
		return true;
	}

	private long ToPhysical(long value, string mode, long currentOffset)
	{
		switch (mode)
		{
			case "RVA":
				return _bytes is not null ? HexAddressing.RvaToFileOffset(_bytes, value) : value;
			case "Current Position":
				return currentOffset + value;
			default:
				return value;
		}
	}

	private void ShowError()
	{
		ValidationError ??= "Invalid selection.";
		_errorText.Text = ValidationError;
		_errorText.IsVisible = true;
		_infoText.Text = string.Empty;
		_okButton.IsEnabled = false;
	}

	public bool TryAccept()
	{
		if (!Validate())
			return false;
		Accepted = true;
		Close(true);
		return true;
	}
}

/// <summary>Baseline Edit Local Settings dialog opened from the hex context menu.</summary>
public sealed class HexLocalSettingsDialog : Window
{
	private readonly HexLocalSettings _original;
	private readonly TextBox _startBox;
	private readonly TextBox _endBox;
	private readonly TextBox _baseBox;
	private readonly TextBox _bitSizeBox;
	private readonly ComboBox _bytesPerLineBox;
	private readonly ComboBox _valueFormatBox;
	private readonly CheckBox _showOffsetBox;
	private readonly CheckBox _showValuesBox;
	private readonly CheckBox _showAsciiBox;
	private readonly CheckBox _relativeBox;
	private readonly TextBlock _errorText;
	private readonly Button _okButton;

	public HexLocalSettingsDialog(HexLocalSettings current)
	{
		current ??= new HexLocalSettings();
		_original = current;
		Title = "Local Hex Editor Settings";
		Width = 560;
		Height = 360;
		CanResize = false;
		WindowStartupLocation = WindowStartupLocation.CenterOwner;
		ShowInTaskbar = false;

		_startBox = new TextBox { Text = FormatHexOrDec(current.StartPosition) };
		_endBox = new TextBox { Text = FormatHexOrDec(current.EndPosition) };
		_baseBox = new TextBox { Text = FormatHexOrDec(current.BasePosition) };
		_bitSizeBox = new TextBox { Text = current.OffsetBitSize.ToString(CultureInfo.InvariantCulture) };
		_bytesPerLineBox = new ComboBox
		{
			IsEditable = true,
			ItemsSource = HexFormatCatalog.BytesPerLineChoices.Select(c => c.Text).ToArray(),
			Text = current.BytesPerLine == 0 ? "Fit to width" : current.BytesPerLine.ToString(CultureInfo.InvariantCulture),
			HorizontalAlignment = HorizontalAlignment.Stretch,
		};
		_valueFormatBox = new ComboBox
		{
			ItemsSource = HexFormatCatalog.ValueFormatList.Select(v => v.Text).ToArray(),
			SelectedIndex = HexFormatCatalog.IndexOfValueFormat(current.ValueFormat),
			HorizontalAlignment = HorizontalAlignment.Stretch,
		};
		_showOffsetBox = new CheckBox { Content = "Show Offset", IsChecked = current.ShowOffsetColumn };
		_showValuesBox = new CheckBox { Content = "Show Values", IsChecked = current.ShowValuesColumn };
		_showAsciiBox = new CheckBox { Content = "Show ASCII", IsChecked = current.ShowAsciiColumn };
		_relativeBox = new CheckBox { Content = "Use Relative Offsets", IsChecked = current.UseRelativePositions };
		ToolTip.SetTip(_baseBox, "This value is added to the start offset before it is shown on the screen");
		ToolTip.SetTip(_relativeBox, "All offsets are relative to the start offset");
		_errorText = new TextBlock { Foreground = Brushes.OrangeRed, TextWrapping = TextWrapping.Wrap, IsVisible = false };
		_okButton = new Button { Content = "OK", IsDefault = true, MinWidth = 80 };
		var cancelButton = new Button { Content = "Cancel", IsCancel = true, MinWidth = 80 };
		var defaultsButton = new Button { Content = "Default Settings", MinWidth = 110 };
		var resetButton = new Button { Content = "Reset", MinWidth = 70 };
		_okButton.Click += (_, _) => TryAccept();
		cancelButton.Click += (_, _) => Close();
		defaultsButton.Click += (_, _) => ApplySettings(DefaultSettings(_original.EndPosition));
		resetButton.Click += (_, _) => ApplySettings(_original);
		foreach (var tb in new[] { _startBox, _endBox, _baseBox, _bitSizeBox })
			tb.TextChanged += (_, _) => Validate();
		_bytesPerLineBox.SelectionChanged += (_, _) => Validate();
		_bytesPerLineBox.LostFocus += (_, _) => Validate();

		var grid = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,Auto,Auto,Auto,Auto,Auto"), Margin = new Thickness(14), RowSpacing = 6 };
		void AddRow(int row, string label, Control control)
		{
			var g = new Grid { ColumnDefinitions = new ColumnDefinitions("150,*"), ColumnSpacing = 8 };
			g.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center });
			Grid.SetColumn(control, 1);
			g.Children.Add(control);
			Grid.SetRow(g, row);
			grid.Children.Add(g);
		}
		AddRow(0, "Start Offset", _startBox);
		AddRow(1, "End Offset", _endBox);
		AddRow(2, "Base Offset", _baseBox);
		AddRow(3, "Offset Bit Size", _bitSizeBox);
		AddRow(4, "Bytes per Line", _bytesPerLineBox);
		AddRow(5, "Value Format", _valueFormatBox);
		var checks = new WrapPanel { Orientation = Orientation.Horizontal };
		checks.Children.Add(_showOffsetBox);
		checks.Children.Add(_showValuesBox);
		checks.Children.Add(_showAsciiBox);
		checks.Children.Add(_relativeBox);

		var right = new StackPanel { Spacing = 6 };
		right.Children.Add(checks);
		right.Children.Add(_errorText);
		var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
		buttons.Children.Add(defaultsButton);
		buttons.Children.Add(resetButton);
		buttons.Children.Add(_okButton);
		buttons.Children.Add(cancelButton);
		right.Children.Add(buttons);
		Grid.SetRow(right, 7);
		grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
		grid.Children.Add(right);
		Content = grid;
		Opened += (_, _) => _startBox.Focus();
		Validate();
	}

	public HexLocalSettings? Result { get; private set; }
	public bool Accepted { get; private set; }
	public string? ValidationError { get; private set; }

	public string StartText { get => _startBox.Text ?? ""; set { _startBox.Text = value; Validate(); } }
	public string EndText { get => _endBox.Text ?? ""; set { _endBox.Text = value; Validate(); } }
	public string BaseText { get => _baseBox.Text ?? ""; set { _baseBox.Text = value; Validate(); } }
	public string OffsetBitSizeText { get => _bitSizeBox.Text ?? ""; set { _bitSizeBox.Text = value; Validate(); } }
	public string BytesPerLineText { get => _bytesPerLineBox.Text ?? ""; set { _bytesPerLineBox.Text = value; Validate(); } }
	public int ValueFormatIndex { get => _valueFormatBox.SelectedIndex; set { _valueFormatBox.SelectedIndex = Math.Clamp(value, 0, HexFormatCatalog.ValueFormatList.Length - 1); Validate(); } }
	public bool ShowOffsetColumn { get => _showOffsetBox.IsChecked == true; set => _showOffsetBox.IsChecked = value; }
	public bool ShowValuesColumn { get => _showValuesBox.IsChecked == true; set => _showValuesBox.IsChecked = value; }
	public bool ShowAsciiColumn { get => _showAsciiBox.IsChecked == true; set => _showAsciiBox.IsChecked = value; }
	public bool UseRelativePositions { get => _relativeBox.IsChecked == true; set => _relativeBox.IsChecked = value; }

	private static string FormatHexOrDec(long value) => "0x" + value.ToString("X", CultureInfo.InvariantCulture);

	private static HexLocalSettings DefaultSettings(long endPosition) => new()
	{
		ShowOffsetColumn = true,
		ShowValuesColumn = true,
		ShowAsciiColumn = true,
		StartPosition = 0,
		EndPosition = endPosition,
		BasePosition = 0,
		UseRelativePositions = false,
		OffsetBitSize = 0,
		ValueFormat = HexValueFormat.HexByte,
		BytesPerLine = 0,
	};

	private void ApplySettings(HexLocalSettings settings)
	{
		StartText = FormatHexOrDec(settings.StartPosition);
		EndText = FormatHexOrDec(settings.EndPosition);
		BaseText = FormatHexOrDec(settings.BasePosition);
		OffsetBitSizeText = settings.OffsetBitSize.ToString(CultureInfo.InvariantCulture);
		BytesPerLineText = settings.BytesPerLine == 0 ? "Fit to width" : settings.BytesPerLine.ToString(CultureInfo.InvariantCulture);
		ValueFormatIndex = HexFormatCatalog.IndexOfValueFormat(settings.ValueFormat);
		ShowOffsetColumn = settings.ShowOffsetColumn;
		ShowValuesColumn = settings.ShowValuesColumn;
		ShowAsciiColumn = settings.ShowAsciiColumn;
		UseRelativePositions = settings.UseRelativePositions;
		Validate();
	}

	private static bool TryParseOffset(string text, out long value)
	{
		return HexGoToMetadataDialog.TryParseLong(text, out value) && value >= 0;
	}

	private static bool TryParseBytesPerLine(string text, out int value)
	{
		text = text.Trim();
		if (text.StartsWith("Fit", StringComparison.OrdinalIgnoreCase))
		{
			value = 0;
			return true;
		}
		if (HexFormatCatalog.BytesPerLineChoices.FirstOrDefault(c => string.Equals(c.Text, text, StringComparison.OrdinalIgnoreCase)) is { Text: not null } choice)
		{
			value = choice.Bytes;
			return true;
		}
		return int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out value) && value >= 0 && value <= 1024;
	}

	public bool Validate()
	{
		if (_startBox is null)
			return false;
		if (!TryParseOffset(StartText, out long start) || !TryParseOffset(EndText, out long end) ||
			!TryParseOffset(BaseText, out long basePos))
		{
			return Fail("Offsets must be non-negative decimal or 0x-prefixed hexadecimal numbers.");
		}
		if (end < start)
			return Fail("End offset must be greater than or equal to the start offset.");
		if (!int.TryParse(OffsetBitSizeText.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int bitSize) ||
			bitSize < 0 || bitSize > 64)
			return Fail("Offset bit size must be between 0 and 64.");
		if (!TryParseBytesPerLine(BytesPerLineText, out int bytesPerLine))
			return Fail("Bytes per line must be Fit to width, 8, 16, 32, 48, 64 or a value between 0 and 1024.");
		if (ValueFormatIndex < 0 || ValueFormatIndex >= HexFormatCatalog.ValueFormatList.Length)
			return Fail("Select a value format.");
		ValidationError = null;
		_errorText.IsVisible = false;
		_okButton.IsEnabled = true;
		return true;
	}

	private bool Fail(string error)
	{
		ValidationError = error;
		_errorText.Text = error;
		_errorText.IsVisible = true;
		_okButton.IsEnabled = false;
		return false;
	}

	public HexLocalSettings? BuildSettings()
	{
		if (!Validate())
			return null;
		TryParseOffset(StartText, out long start);
		TryParseOffset(EndText, out long end);
		TryParseOffset(BaseText, out long basePos);
		int.TryParse(OffsetBitSizeText.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int bitSize);
		TryParseBytesPerLine(BytesPerLineText, out int bytesPerLine);
		return new HexLocalSettings
		{
			ShowOffsetColumn = ShowOffsetColumn,
			ShowValuesColumn = ShowValuesColumn,
			ShowAsciiColumn = ShowAsciiColumn,
			StartPosition = start,
			EndPosition = end,
			BasePosition = basePos,
			UseRelativePositions = UseRelativePositions,
			OffsetBitSize = bitSize,
			ValueFormat = HexFormatCatalog.ValueFormatFromIndex(ValueFormatIndex),
			BytesPerLine = bytesPerLine,
		};
	}

	public bool TryAccept()
	{
		Result = BuildSettings();
		if (Result is null)
			return false;
		Accepted = true;
		Close(true);
		return true;
	}
}
