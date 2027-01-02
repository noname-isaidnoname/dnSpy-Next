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
/// Baseline-style "Go to MD Table Row" dialog. Accepts table-name row syntax (<c>TypeDef 6</c>),
/// table id/row (<c>0x02 6</c>) or a hex/decimal token and resolves the row's definition where one
/// exists in the loaded metadata.
/// </summary>
public partial class GoToMetadataTableRowDialog : Window
{
	private readonly LoadedAssembly? _assembly;
	private readonly IReadOnlyList<LoadedAssembly> _otherAssemblies;
	private IBrush? _errorBrush;

	public GoToMetadataTableRowDialog()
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

	public GoToMetadataTableRowDialog(LoadedAssembly assembly, IEnumerable<LoadedAssembly>? otherAssemblies = null, string initialText = "")
		: this()
	{
		_assembly = assembly;
		_otherAssemblies = otherAssemblies?.Where(a => a is not null).ToList() ?? new List<LoadedAssembly>();
		InputBox.Text = initialText ?? string.Empty;
		UpdateValidationPreview();
	}

	public string InputText
	{
		get => InputBox.Text ?? string.Empty;
		set
		{
			InputBox.Text = value ?? string.Empty;
			UpdateValidationPreview();
		}
	}

	public bool Accepted { get; private set; }
	public uint? ResultToken { get; private set; }
	public ParsedMetadataToken ParsedRow { get; private set; }
	public MetadataTokenInfo? ResultInfo { get; private set; }
	public string? ValidationError { get; private set; }
	public bool IsOkEnabled => OkButton?.IsEnabled == true;

	public void FocusInput()
	{
		InputBox.Focus();
		InputBox.SelectAll();
	}

	public bool Validate()
	{
		ResultToken = null;
		ResultInfo = null;
		ParsedRow = default;
		ParsedMetadataToken parsed = default;
		string? error;
		if (_assembly is null) {
			error = MetadataTokenParser.TryParseTableRow(InputText, out parsed, out string parseError) ? null : parseError;
		}
		else {
			error = MetadataTokenResolver.ValidateTableRow(_assembly, InputText, out parsed);
			if (error is null) {
				if (!MetadataTokenResolver.TryResolve(_assembly, parsed.Token, _otherAssemblies, out var info, out error))
					error ??= string.Format(System.Globalization.CultureInfo.CurrentCulture, Localization.T("Token {0} was not found."), MetadataTokenParser.FormatToken(parsed.Token));
				else {
					ParsedRow = parsed;
					ResultToken = parsed.Token;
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
		ParsedRow = parsed;
		ResultToken = parsed.Token;
		SetError(null);
		if (ResultInfo is { } resolved) {
			string suffix = resolved.IsDefinition ? "" : Localization.T(" (no definition loaded; shows metadata row)");
			SetInfo(string.Format(System.Globalization.CultureInfo.CurrentCulture, Localization.T("{0} row {1} → {2}{3}"), parsed.TableName, parsed.Rid, resolved.Description, suffix));
		}
		else {
			SetInfo($"{parsed.TableRowText} = {parsed.TokenText}");
		}
		UpdateOkEnabled(true);
		return true;
	}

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
