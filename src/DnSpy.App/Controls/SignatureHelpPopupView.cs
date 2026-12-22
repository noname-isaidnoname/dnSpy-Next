using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Primitives.PopupPositioning;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using DnSpy.App.Services;
using DnSpy.Extensions;

namespace DnSpy.App.Controls;

/// <summary>Theme-aware parameter info / signature help popup anchored below the caret.</summary>
internal sealed class SignatureHelpPopupView
{
	private readonly IResourceHost _resources;
	private readonly Popup _popup;
	private readonly Border _panel;
	private readonly Grid _header;
	private readonly StackPanel _content;
	private readonly TextBlock _overloadBlock;
	private TextBlock? _signatureBlock;
	private TextBlock? _parameterInfoBlock;
	private CSharpSignatureHelp? _help;
	private int _selectedSignature;

	public SignatureHelpPopupView(IResourceHost resources, Control placementTarget)
	{
		_resources = resources;
		_content = new StackPanel
		{
			Orientation = Orientation.Vertical,
			Spacing = 4,
			Focusable = false,
		};
		_overloadBlock = new TextBlock
		{
			FontSize = 11,
			VerticalAlignment = VerticalAlignment.Top,
			Margin = new Thickness(8, 0, 0, 0),
			Foreground = new ImmutableSolidColorBrush(ThemeManager.Current.TextMuted),
		};
		_header = new Grid
		{
			ColumnDefinitions = new ColumnDefinitions("*,Auto"),
			Focusable = false,
		};
		_header.Children.Add(_content);
		Grid.SetColumn(_overloadBlock, 1);
		_header.Children.Add(_overloadBlock);

		_panel = new Border
		{
			Child = _header,
			BorderThickness = new Thickness(1),
			CornerRadius = new CornerRadius(3),
			Padding = new Thickness(8, 6, 8, 6),
			MinWidth = 240,
			MaxWidth = 720,
			IsVisible = false,
			Focusable = false,
			BoxShadow = new BoxShadows(new BoxShadow
			{
				Blur = 10,
				OffsetY = 2,
				Color = Color.FromArgb(90, 0, 0, 0),
			}),
		};
		BindResource(_panel, Border.BackgroundProperty, "PanelBackgroundBrush");
		BindResource(_panel, Border.BorderBrushProperty, "BorderBrushX");

		_popup = new Popup
		{
			Child = _panel,
			PlacementTarget = placementTarget,
			Placement = PlacementMode.AnchorAndGravity,
			PlacementAnchor = PopupAnchor.TopLeft,
			PlacementGravity = PopupGravity.BottomRight,
			IsLightDismissEnabled = false,
			ShouldUseOverlayLayer = true,
			Focusable = false,
		};
	}

	public Popup Popup => _popup;

	public bool IsOpen => _popup.IsOpen;

	public CSharpSignatureHelp? Help => _help;

	public int SelectedSignatureIndex => _selectedSignature;

	public string? SignatureText { get; private set; }

	public void Open(CSharpSignatureHelp help, Point caretPoint)
	{
		_help = help;
		_selectedSignature = Math.Clamp(help.ActiveSignature, 0, Math.Max(0, help.Signatures.Count - 1));
		Render();
		_popup.HorizontalOffset = caretPoint.X;
		_popup.VerticalOffset = caretPoint.Y;
		_panel.IsVisible = true;
		if (!_popup.IsOpen)
			_popup.IsOpen = true;
	}

	public void Update(CSharpSignatureHelp help, Point caretPoint)
	{
		_help = help;
		if (_help.Signatures.Count == 0)
		{
			Close();
			return;
		}
		_selectedSignature = Math.Clamp(_selectedSignature, 0, _help.Signatures.Count - 1);
		Render();
		_popup.HorizontalOffset = caretPoint.X;
		_popup.VerticalOffset = caretPoint.Y;
		_panel.IsVisible = true;
		if (!_popup.IsOpen)
			_popup.IsOpen = true;
	}

	public void SelectSignature(int index)
	{
		if (_help is null || _help.Signatures.Count == 0)
			return;
		int next = Math.Clamp(index, 0, _help.Signatures.Count - 1);
		if (next == _selectedSignature)
			return;
		_selectedSignature = next;
		Render();
	}

	public void CycleSignature(int delta)
	{
		if (_help is null || _help.Signatures.Count <= 1)
			return;
		int count = _help.Signatures.Count;
		int next = (_selectedSignature + delta + count) % count;
		SelectSignature(next);
	}

	public void Close()
	{
		if (_popup.IsOpen)
			_popup.IsOpen = false;
		_panel.IsVisible = false;
	}

	public void Clear()
	{
		_help = null;
		_selectedSignature = 0;
		SignatureText = null;
		_content.Children.Clear();
		_signatureBlock = null;
		_parameterInfoBlock = null;
		_overloadBlock.Text = "";
		_panel.IsVisible = false;
	}

	public void ApplyTheme(ThemePalette palette)
	{
		_overloadBlock.Foreground = new ImmutableSolidColorBrush(palette.TextMuted);
		if (_help is not null)
			Render();
	}

	private void Render()
	{
		if (_help is null || _help.Signatures.Count == 0)
		{
			Clear();
			return;
		}
		var palette = ThemeManager.Current;
		var item = _help.Signatures[Math.Clamp(_selectedSignature, 0, _help.Signatures.Count - 1)];
		var signature = item.Signature ?? item.Name ?? "";
		SignatureText = signature;
		_content.Children.Clear();
		_signatureBlock = null;
		_parameterInfoBlock = null;

		int highlightStart = -1;
		int highlightLength = 0;
		CSharpSignatureParameter? activeParameter = null;
		if (item.Parameters is { Count: > 0 } parameters)
		{
			int activeIndex = Math.Clamp(_help.ActiveParameter, 0, parameters.Count - 1);
			activeParameter = parameters[activeIndex];
			highlightStart = FindParameterHighlightStart(signature, parameters, activeIndex);
			if (highlightStart >= 0)
				highlightLength = parameters[activeIndex].Name?.Length ?? 0;
		}
		_signatureBlock = SyntaxTooltipBuilder.CreateSignatureText(
			signature, palette, 12.5, wrap: true, highlightStart, highlightLength);
		_content.Children.Add(_signatureBlock);

		string? parameterInfo = null;
		if (activeParameter is not null)
		{
			var info = string.IsNullOrWhiteSpace(activeParameter.Type)
				? activeParameter.Name
				: $"{activeParameter.Type} {activeParameter.Name}";
			if (!string.IsNullOrWhiteSpace(activeParameter.Documentation))
				info += " — " + activeParameter.Documentation;
			parameterInfo = info;
		}
		if (!string.IsNullOrWhiteSpace(item.Documentation))
			parameterInfo = parameterInfo is null ? item.Documentation : parameterInfo;
		if (!string.IsNullOrWhiteSpace(parameterInfo))
		{
			_parameterInfoBlock = SyntaxTooltipBuilder.CreateDocumentationText(parameterInfo!, palette, 11.5, wrap: true);
			_content.Children.Add(_parameterInfoBlock);
		}
		_overloadBlock.Text = _help.Signatures.Count > 1
			? $"{_selectedSignature + 1} of {_help.Signatures.Count}"
			: "";
		_overloadBlock.Foreground = new ImmutableSolidColorBrush(palette.TextMuted);
	}

	private static int FindParameterHighlightStart(string signature, IReadOnlyList<CSharpSignatureParameter> parameters, int activeIndex)
	{
		if (string.IsNullOrEmpty(signature) || parameters.Count == 0)
			return -1;
		var activeName = parameters[Math.Clamp(activeIndex, 0, parameters.Count - 1)].Name;
		if (string.IsNullOrWhiteSpace(activeName))
			return -1;
		// Locate parameters in order inside the parameter list portion of the signature.
		int searchStart = signature.IndexOf('(');
		if (searchStart < 0)
			searchStart = signature.IndexOf('[');
		if (searchStart < 0)
			return -1;
		searchStart++;
		int found = -1;
		for (int i = 0; i < parameters.Count; i++)
		{
			var name = parameters[i].Name;
			if (string.IsNullOrWhiteSpace(name))
				continue;
			int index = FindIdentifier(signature, searchStart, name!);
			if (index < 0)
				continue;
			if (i == activeIndex)
			{
				found = index;
				break;
			}
			searchStart = index + name.Length;
		}
		return found;
	}

	private static int FindIdentifier(string text, int start, string identifier)
	{
		int index = start;
		while (index <= text.Length - identifier.Length)
		{
			index = text.IndexOf(identifier, index, StringComparison.Ordinal);
			if (index < 0)
				return -1;
			bool leftOk = index == 0 || !(char.IsLetterOrDigit(text[index - 1]) || text[index - 1] == '_');
			int end = index + identifier.Length;
			bool rightOk = end >= text.Length || !(char.IsLetterOrDigit(text[end]) || text[end] == '_');
			if (leftOk && rightOk)
				return index;
			index += identifier.Length;
		}
		return -1;
	}

	private IDisposable BindResource(AvaloniaObject target, AvaloniaProperty property, string resourceKey)
		=> target.Bind(property, _resources.GetResourceObservable(resourceKey));
}
