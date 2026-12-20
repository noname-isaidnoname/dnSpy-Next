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

/// <summary>Theme-aware hover/keyboard quick-info popup showing a signature and XML documentation.</summary>
internal sealed class QuickInfoPopupView
{
	private readonly IResourceHost _resources;
	private readonly Popup _popup;
	private readonly Border _panel;
	private readonly StackPanel _content;
	private CSharpQuickInfo? _info;

	public QuickInfoPopupView(IResourceHost resources, Control placementTarget)
	{
		_resources = resources;
		_content = new StackPanel
		{
			Orientation = Orientation.Vertical,
			Spacing = 4,
			Focusable = false,
		};
		_panel = new Border
		{
			Child = _content,
			BorderThickness = new Thickness(1),
			CornerRadius = new CornerRadius(3),
			Padding = new Thickness(8, 6, 8, 6),
			MinWidth = 180,
			MaxWidth = 560,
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

	public CSharpQuickInfo? Info => _info;

	public string? Text => _info?.Text;

	public string? Documentation => _info?.Documentation;

	public void Open(CSharpQuickInfo info, Point anchorPoint)
	{
		_info = info;
		Render();
		_popup.HorizontalOffset = anchorPoint.X;
		_popup.VerticalOffset = anchorPoint.Y;
		_panel.IsVisible = true;
		if (!_popup.IsOpen)
			_popup.IsOpen = true;
	}

	public void Close()
	{
		if (_popup.IsOpen)
			_popup.IsOpen = false;
		_panel.IsVisible = false;
	}

	public void Clear()
	{
		_info = null;
		_content.Children.Clear();
		_panel.IsVisible = false;
	}

	public void ApplyTheme(ThemePalette palette)
	{
		if (_info is not null)
			Render();
	}

	private void Render()
	{
		if (_info is null)
		{
			Clear();
			return;
		}
		var palette = ThemeManager.Current;
		_content.Children.Clear();
		var signature = string.IsNullOrWhiteSpace(_info.Signature) ? _info.Text : _info.Signature;
		_content.Children.Add(SyntaxTooltipBuilder.BuildSignatureAndDocumentation(
			signature,
			_info.Documentation,
			palette,
			signatureFontSize: 12.5,
			documentationFontSize: 11.5,
			wrap: true));
	}

	private IDisposable BindResource(AvaloniaObject target, AvaloniaProperty property, string resourceKey)
		=> target.Bind(property, _resources.GetResourceObservable(resourceKey));
}
