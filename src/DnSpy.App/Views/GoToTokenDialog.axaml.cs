using DnSpy.App.Services;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Threading;
using DnSpy.App.ViewModels;
using DnSpy.Core;

namespace DnSpy.App.Views;

/// <summary>
/// Baseline-style "Go to MD Token" dialog with live uint validation. Accepts hex (<c>0x...</c>)
/// and decimal tokens and resolves TypeDef/Method/Field/Property/Event definitions in loaded tree
/// nodes; other metadata rows (TypeRef/MemberRef/TypeSpec/MethodSpec/StandAloneSig, ...) produce a
/// descriptive resolution so the viewer can report or open the matching definition.
/// </summary>
public partial class GoToTokenDialog : Window
{
	private readonly LoadedAssembly? _assembly;
	private readonly IReadOnlyList<LoadedAssembly> _otherAssemblies;
	private IBrush? _errorBrush;

	public GoToTokenDialog()
	{
		InitializeComponent();
		_otherAssemblies = Array.Empty<LoadedAssembly>();
		Opened += (_, _) => {
			Dispatcher.UIThread.Post(() => {
				InputBox.Focus();
				InputBox.SelectAll();
			}, DispatcherPriority.Input);
		};
	}

	public GoToTokenDialog(LoadedAssembly assembly, IEnumerable<LoadedAssembly>? otherAssemblies = null, string initialText = "")
		: this()
	{
		_assembly = assembly;
		_otherAssemblies = otherAssemblies?.Where(a => a is not null).ToList() ?? new List<LoadedAssembly>();
		InputBox.Text = initialText ?? string.Empty;
		UpdateValidationPreview();
	}

	/// <summary>Text currently entered in the token field.</summary>
	public string InputText
	{
		get => InputBox.Text ?? string.Empty;
		set
		{
			InputBox.Text = value ?? string.Empty;
			UpdateValidationPreview();
		}
	}

	/// <summary>True after <see cref="TryAccept"/> closed the dialog with a valid token.</summary>
	public bool Accepted { get; private set; }

	/// <summary>Parsed token after successful validation.</summary>
	public uint? ResultToken { get; private set; }

	/// <summary>Resolved token information after successful validation.</summary>
	public MetadataTokenInfo? ResultInfo { get; private set; }

	/// <summary>Current validation error, or null when the input is acceptable.</summary>
	public string? ValidationError { get; private set; }

	/// <summary>Whether the OK button is enabled (invalid/empty input disables it).</summary>
	public bool IsOkEnabled => OkButton?.IsEnabled == true;

	public void FocusInput()
	{
		InputBox.Focus();
		InputBox.SelectAll();
	}

	/// <summary>Validates the current text; updates inline error/info text and OK enablement.</summary>
	public bool Validate()
	{
		ResultToken = null;
		ResultInfo = null;
		uint token = 0;
		string? error;
		if (_assembly is null) {
			error = MetadataTokenParser.TryParseToken(InputText, out token, out string parseError) ? null : parseError;
		}
		else {
			error = MetadataTokenResolver.ValidateToken(_assembly, InputText, out token);
			if (error is null) {
				if (!MetadataTokenResolver.TryResolve(_assembly, token, _otherAssemblies, out var info, out error))
					error ??= string.Format(System.Globalization.CultureInfo.CurrentCulture, Localization.T("Invalid token: {0}"), MetadataTokenParser.FormatToken(token));
				else {
					ResultToken = token;
					ResultInfo = info;
				}
			}
		}
		if (error is not null) {
			SetError(error);
			SetInfo(null);
			UpdateOkEnabled(false);
			return false;
		}
		ResultToken = token;
		SetError(null);
		if (ResultInfo is { } resolved) {
			string suffix = resolved.IsDefinition ? "" : Localization.T(" (no definition loaded; shows metadata row)");
			SetInfo(string.Format(System.Globalization.CultureInfo.CurrentCulture, Localization.T("Resolves to {0}{1}"), resolved.Description, suffix));
		}
		else {
			SetInfo(string.Format(System.Globalization.CultureInfo.CurrentCulture, Localization.T("Token {0}"), MetadataTokenParser.FormatToken(token)));
		}
		UpdateOkEnabled(true);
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
		if (ErrorText is null)
			return;
		ErrorText.Text = error ?? string.Empty;
		ErrorText.IsVisible = !string.IsNullOrEmpty(error);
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

	private void SetInfo(string? info)
	{
		if (InfoText is null)
			return;
		InfoText.Text = info ?? string.Empty;
		InfoText.IsVisible = !string.IsNullOrEmpty(info);
	}

	private void UpdateOkEnabled(bool enabled)
	{
		if (OkButton is not null)
			OkButton.IsEnabled = enabled;
	}

	private void InputBox_TextChanged(object? sender, TextChangedEventArgs e) => UpdateValidationPreview();

	private void Ok_Click(object? sender, RoutedEventArgs e) => TryAccept();

	private void Cancel_Click(object? sender, RoutedEventArgs e) => Close();
}
