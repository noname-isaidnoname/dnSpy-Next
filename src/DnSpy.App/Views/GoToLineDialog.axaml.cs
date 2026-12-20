using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Threading;
using DnSpy.App.Controls;

namespace DnSpy.App.Views;

/// <summary>Baseline-style modal-looking "Go to Line" prompt with row[,column] validation.</summary>
public partial class GoToLineDialog : Window
{
	public GoToLineDialog()
	{
		InitializeComponent();
		Opened += (_, _) => {
			Dispatcher.UIThread.Post(() => {
				InputBox.Focus();
				InputBox.SelectAll();
			}, DispatcherPriority.Input);
		};
	}

	public GoToLineDialog(int currentLine, int lineCount, string initialText = "")
		: this()
	{
		CurrentLine = currentLine;
		LineCount = lineCount;
		InputBox.Text = initialText ?? string.Empty;
		UpdateValidationPreview();
	}

	public int CurrentLine { get; }
	public int LineCount { get; }

	/// <summary>Text currently entered in the line field.</summary>
	public string InputText
	{
		get => InputBox.Text ?? string.Empty;
		set
		{
			InputBox.Text = value ?? string.Empty;
			UpdateValidationPreview();
		}
	}

	/// <summary>True after <see cref="TryAccept"/> closed the dialog with a valid line.</summary>
	public bool Accepted { get; private set; }

	/// <summary>1-based target line when <see cref="Accepted"/> is true.</summary>
	public int? ResultLine { get; private set; }

	/// <summary>1-based target column, or null when only a line was entered.</summary>
	public int? ResultColumn { get; private set; }

	/// <summary>Current validation error, or null when the input is acceptable.</summary>
	public string? ValidationError { get; private set; }

	/// <summary>Whether the OK button is enabled (invalid/empty input disables it).</summary>
	public bool IsOkEnabled => OkButton?.IsEnabled == true;

	private IBrush? _errorBrush;

	public void FocusInput()
	{
		InputBox.Focus();
		InputBox.SelectAll();
	}

	/// <summary>Validates the current text and returns whether it names a valid line/column.</summary>
	public bool Validate()
	{
		var result = GoToLineParser.Parse(InputText, CurrentLine, LineCount);
		if (!result.Success) {
			ResultLine = null;
			ResultColumn = null;
			SetError(result.Error);
			return false;
		}
		SetError(null);
		ResultLine = result.Line;
		ResultColumn = result.Column;
		return true;
	}

	/// <summary>Accepts the dialog when the input is valid; returns false and shows the error otherwise.</summary>
	public bool TryAccept()
	{
		if (!Validate())
			return false;
		Accepted = true;
		Close();
		return true;
	}

	private void UpdateValidationPreview()
	{
		if (ErrorText is null || InputBox is null)
			return;
		Validate();
	}

	private void SetError(string? error)
	{
		ValidationError = error;
		if (ErrorText is not null) {
			ErrorText.Text = error ?? string.Empty;
			ErrorText.IsVisible = !string.IsNullOrEmpty(error);
		}
		if (OkButton is not null)
			OkButton.IsEnabled = string.IsNullOrEmpty(error);
		if (InputBox is not null) {
			if (!string.IsNullOrEmpty(error)) {
				_errorBrush ??= ErrorText?.Foreground ?? (this.TryFindResource("ErrorBrush", out var resource) ? resource as IBrush : null) ?? new ImmutableSolidColorBrush(Color.Parse("#F14C4C"));
				if (InputBorder is not null && _errorBrush is not null) {
					InputBorder.BorderBrush = _errorBrush;
					InputBorder.BorderThickness = new Avalonia.Thickness(2);
					InputBorder.Padding = new Avalonia.Thickness(2);
					if (_errorBrush is ISolidColorBrush solid)
						InputBorder.Background = new ImmutableSolidColorBrush(solid.Color, 0.22);
				}
			}
			else if (InputBorder is not null) {
				InputBorder.ClearValue(Border.BorderBrushProperty);
				InputBorder.ClearValue(Border.BorderThicknessProperty);
				InputBorder.ClearValue(Border.BackgroundProperty);
				InputBorder.ClearValue(Border.PaddingProperty);
			}
		}
	}

	private void InputBox_TextChanged(object? sender, TextChangedEventArgs e) => UpdateValidationPreview();

	private void Ok_Click(object? sender, RoutedEventArgs e) => TryAccept();

	private void Cancel_Click(object? sender, RoutedEventArgs e) => Close();
}
