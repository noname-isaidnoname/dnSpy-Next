using DnSpy.App.Services;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using DnSpy.App.Controls;
using DnSpy.Core;
using dnlib.DotNet;

namespace DnSpy.App.Views;

/// <summary>
/// Expanded hex editor Go To dialog: absolute/file offsets, RVA, current position, percentage,
/// metadata token and metadata table row, with optional range selection.
/// </summary>
public sealed class HexGoToDialog : Window
{
	public static readonly IReadOnlyList<string> ModeNames = new[]
	{
		"Absolute", "File Offset", "RVA", "Current Position", "Percentage", "Metadata Token", "Metadata Table Row",
	};

	private readonly LoadedAssembly? _assembly;
	private readonly byte[]? _bytes;
	private readonly HexDocument? _document;
	private readonly long _currentOffset;
	private readonly ComboBox _modeBox;
	private readonly TextBox _addressBox;
	private readonly TextBox _rangeLengthBox;
	private readonly CheckBox _selectRangeCheck;
	private readonly TextBlock _infoText;
	private readonly TextBlock _errorText;

	public HexGoToDialog()
	{
		Title = Localization.T("Go to Address");
		Width = 420;
		Height = 270;
		CanResize = false;
		WindowStartupLocation = WindowStartupLocation.CenterOwner;
		ShowInTaskbar = false;

		_modeBox = new ComboBox { ItemsSource = ModeNames.Select(Localization.T).ToArray(), SelectedIndex = 0, HorizontalAlignment = HorizontalAlignment.Stretch };
		_addressBox = new TextBox { PlaceholderText = Localization.T("Address / token / table row"), HorizontalAlignment = HorizontalAlignment.Stretch };
		_selectRangeCheck = new CheckBox { Content = Localization.T("Select range") };
		_rangeLengthBox = new TextBox { Text = "1", Width = 100, IsEnabled = false };
		_infoText = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = Brushes.Gray };
		_errorText = new TextBlock { TextWrapping = TextWrapping.Wrap, IsVisible = false };

		var okButton = new Button { Content = Localization.T("OK"), IsDefault = true, MinWidth = 80 };
		var cancelButton = new Button { Content = Localization.T("Cancel"), IsCancel = true, MinWidth = 80 };
		okButton.Click += (_, _) => TryAccept();
		cancelButton.Click += (_, _) => Close();
		_selectRangeCheck.IsCheckedChanged += (_, _) => _rangeLengthBox.IsEnabled = _selectRangeCheck.IsChecked == true;
		_modeBox.SelectionChanged += (_, _) => UpdateValidation();
		_addressBox.TextChanged += (_, _) => UpdateValidation();
		_rangeLengthBox.TextChanged += (_, _) => UpdateValidation();

		var grid = new Grid
		{
			RowDefinitions = new RowDefinitions("Auto,Auto,Auto,Auto,Auto,Auto"),
			Margin = new Thickness(14),
		};
		grid.RowDefinitions[0].Height = GridLength.Auto;
		var modeRow = new Grid { ColumnDefinitions = new ColumnDefinitions("110,*"), ColumnSpacing = 8 };
		modeRow.Children.Add(new TextBlock { Text = Localization.T("Mode"), VerticalAlignment = VerticalAlignment.Center });
		Grid.SetColumn(_modeBox, 1);
		modeRow.Children.Add(_modeBox);
		Grid.SetRow(modeRow, 0);
		grid.Children.Add(modeRow);

		var addrRow = new Grid { ColumnDefinitions = new ColumnDefinitions("110,*"), ColumnSpacing = 8, Margin = new Thickness(0, 8, 0, 0) };
		addrRow.Children.Add(new TextBlock { Text = Localization.T("Address"), VerticalAlignment = VerticalAlignment.Center });
		Grid.SetColumn(_addressBox, 1);
		addrRow.Children.Add(_addressBox);
		Grid.SetRow(addrRow, 1);
		grid.Children.Add(addrRow);

		var rangeRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 8, 0, 0) };
		rangeRow.Children.Add(_selectRangeCheck);
		rangeRow.Children.Add(new TextBlock { Text = Localization.T("Length"), VerticalAlignment = VerticalAlignment.Center });
		rangeRow.Children.Add(_rangeLengthBox);
		Grid.SetRow(rangeRow, 2);
		grid.Children.Add(rangeRow);

		Grid.SetRow(_infoText, 3);
		_infoText.Margin = new Thickness(0, 8, 0, 0);
		grid.Children.Add(_infoText);
		Grid.SetRow(_errorText, 4);
		_errorText.Margin = new Thickness(0, 8, 0, 0);
		_errorText.Foreground = Brushes.OrangeRed;
		grid.Children.Add(_errorText);

		var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
		buttons.Children.Add(okButton);
		buttons.Children.Add(cancelButton);
		Grid.SetRow(buttons, 5);
		buttons.Margin = new Thickness(0, 12, 0, 0);
		grid.Children.Add(buttons);
		Content = grid;
	}

	public HexGoToDialog(LoadedAssembly? assembly, byte[]? bytes, HexDocument? document, long currentOffset = 0) : this()
	{
		_assembly = assembly;
		_bytes = bytes;
		_document = document;
		_currentOffset = currentOffset;
		Opened += (_, _) => _addressBox.Focus();
		UpdateValidation();
	}

	public int KindIndex
	{
		get => _modeBox.SelectedIndex;
		set { _modeBox.SelectedIndex = Math.Clamp(value, 0, ModeNames.Count - 1); UpdateValidation(); }
	}

	public string ModeName => Localization.T(ModeNames[Math.Clamp(KindIndex, 0, ModeNames.Count - 1)]);

	public string AddressText
	{
		get => _addressBox.Text ?? string.Empty;
		set { _addressBox.Text = value ?? string.Empty; UpdateValidation(); }
	}

	public bool SelectRange
	{
		get => _selectRangeCheck.IsChecked == true;
		set { _selectRangeCheck.IsChecked = value; _rangeLengthBox.IsEnabled = value; UpdateValidation(); }
	}

	public string RangeLengthText
	{
		get => _rangeLengthBox.Text ?? string.Empty;
		set { _rangeLengthBox.Text = value ?? string.Empty; UpdateValidation(); }
	}

	public long ResultOffset { get; private set; }
	public long ResultLength { get; private set; }
	public bool Accepted { get; private set; }
	public string? ValidationError { get; private set; }

	public bool Validate()
	{
		ResultOffset = 0;
		ResultLength = 0;
		var error = ComputeOffset(out long offset, out string description);
		if (error is not null)
		{
			ValidationError = error;
			_errorText.Text = error;
			_errorText.IsVisible = true;
			_infoText.Text = string.Empty;
			return false;
		}
		long rangeLength = 0;
		if (SelectRange)
		{
			if (!TryParseLong(RangeLengthText, out rangeLength) || rangeLength <= 0)
			{
				ValidationError = Localization.T("Range length must be a positive number.");
				_errorText.Text = ValidationError;
				_errorText.IsVisible = true;
				_infoText.Text = string.Empty;
				return false;
			}
		}
		if (_document is not null && offset >= _document.Length)
		{
			ValidationError = string.Format(CultureInfo.CurrentCulture, Localization.T("Offset 0x{0:X} is outside the buffer (length 0x{1:X})."), offset, _document.Length);
			_errorText.Text = ValidationError;
			_errorText.IsVisible = true;
			_infoText.Text = string.Empty;
			return false;
		}
		ResultOffset = offset;
		ResultLength = rangeLength;
		ValidationError = null;
		_errorText.IsVisible = false;
		_infoText.Text = string.IsNullOrEmpty(description)
			? string.Format(CultureInfo.CurrentCulture, Localization.T("Offset: 0x{0:X} ({1})"), offset, offset)
			: string.Format(CultureInfo.CurrentCulture, Localization.T("Offset: 0x{0:X} ({1}) — {2}"), offset, offset, description);
		return true;
	}

	private string? ComputeOffset(out long offset, out string description)
	{
		offset = 0;
		description = string.Empty;
		var text = AddressText.Trim();
		switch (ModeNames[Math.Clamp(KindIndex, 0, ModeNames.Count - 1)])
		{
			case "Absolute":
			case "File Offset":
				if (string.IsNullOrEmpty(text))
					return Localization.T("Enter an address.");
				if (!TryParseLong(text, out offset) || offset < 0)
					return Localization.T("Enter a decimal or 0x-prefixed hexadecimal address.");
				return null;
			case "RVA":
				if (string.IsNullOrEmpty(text) || !TryParseLong(text, out long rva) || rva < 0)
					return Localization.T("Enter a decimal or 0x-prefixed RVA.");
				offset = HexAddressing.RvaToFileOffset(_bytes ?? Array.Empty<byte>(), rva);
				description = string.Format(CultureInfo.CurrentCulture, Localization.T("RVA 0x{0:X} -> file offset 0x{1:X}"), rva, offset);
				return null;
			case "Current Position":
				offset = _currentOffset;
				if (!string.IsNullOrEmpty(text))
				{
					if (!TryParseLong(text, out long delta))
						return Localization.T("Enter a valid position or leave empty for the current caret.");
					offset = string.IsNullOrEmpty(text) ? _currentOffset : delta;
				}
				description = Localization.T("Current position");
				return null;
			case "Percentage":
				if (string.IsNullOrEmpty(text) || !double.TryParse(text.TrimEnd('%'), NumberStyles.Float, CultureInfo.InvariantCulture, out double pct))
					return Localization.T("Enter a percentage between 0 and 100.");
				if (pct < 0 || pct > 100)
					return Localization.T("Percentage must be between 0 and 100.");
				long length = _document?.Length ?? _bytes?.Length ?? 0;
				offset = (long)Math.Floor(length * (pct / 100.0));
				if (offset >= length && length > 0)
					offset = length - 1;
				description = $"{pct:0.##}%";
				return null;
			case "Metadata Token":
				if (string.IsNullOrEmpty(text) || !TryParseUInt(text, out uint token))
					return Localization.T("Enter a decimal or 0x-prefixed metadata token.");
				if (_bytes is null || !HexAddressing.TryTokenToFileOffset(_bytes, token, out offset, out description))
					return string.Format(CultureInfo.CurrentCulture, Localization.T("Token 0x{0:X8} was not found in this image."), token);
				return null;
			case "Metadata Table Row":
				if (string.IsNullOrEmpty(text))
					return Localization.T("Enter a table row (for example TypeDef 6 or 0x02000006).");
				if (_bytes is null || !HexAddressing.TryTableRowToFileOffset(_bytes, text, out offset, out description))
					return string.Format(CultureInfo.CurrentCulture, Localization.T("Metadata row '{0}' was not found in this image."), text);
				return null;
			default:
				return Localization.T("Unsupported Go To mode.");
		}
	}

	private void UpdateValidation()
	{
		if (_modeBox is null)
			return;
		Validate();
	}

	public bool TryAccept()
	{
		if (!Validate())
			return false;
		Accepted = true;
		Close(true);
		return true;
	}

	private static bool TryParseLong(string text, out long value)
	{
		text = text.Trim();
		if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
			return long.TryParse(text[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out value);
		return long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
	}

	private static bool TryParseUInt(string text, out uint value)
	{
		text = text.Trim();
		if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
			return uint.TryParse(text[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out value);
		return uint.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
	}
}
