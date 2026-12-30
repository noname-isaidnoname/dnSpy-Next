using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Media.Imaging;
using DnSpy.App.Services;

namespace DnSpy.App.Controls;

/// <summary>Live preview for the Background Image settings page.</summary>
public sealed class BackgroundImagePreviewControl : Control
{
    private BackgroundImageProfileSettings? _profile;
    private Bitmap? _image;

    public BackgroundImagePreviewControl()
    {
        ClipToBounds = true;
        MinHeight = 170;
        Height = 190;
    }

    public void SetPreview(BackgroundImageProfileSettings? profile, Bitmap? image)
    {
        _profile = profile;
        _image = image;
        InvalidateVisual();
    }

    protected override Size MeasureOverride(Size availableSize) => new(380, 190);

    public override void Render(DrawingContext context)
    {
        var bounds = new Rect(0, 0, Bounds.Width, Bounds.Height);
        if (bounds.Width <= 0 || bounds.Height <= 0)
            return;
        var p = ThemeManager.Current;
        context.FillRectangle(new ImmutableSolidColorBrush(p.CodeBackground), bounds);
        if (_profile is not null && _image is not null)
        {
            try { BackgroundImageService.RenderProfile(context, bounds, _profile, _image); }
            catch { }
        }
        // Sample code lines so transparency/placement are visible.
        var lineBrush = new ImmutableSolidColorBrush(p.CodeBackground, 0.55);
        var textBrush = new ImmutableSolidColorBrush(p.SyntaxPlain, 0.9);
        string[] sample =
        [
            "class Preview",
            "{",
            "    // background image preview",
            "    public int Value => 42;",
            "}",
        ];
        var typeface = new Typeface(new FontFamily("DejaVu Sans Mono, monospace"));
        double y = 14;
        foreach (var line in sample)
        {
            var ft = new FormattedText(line, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, typeface, 12.5, textBrush);
            context.FillRectangle(lineBrush, new Rect(10, y - 1, Math.Min(bounds.Width - 20, ft.Width + 6), 17));
            context.DrawText(ft, new Point(13, y));
            y += 19;
        }
        context.DrawRectangle(null, new ImmutablePen(new ImmutableSolidColorBrush(p.Border), 1), new Rect(0.5, 0.5, Math.Max(0, bounds.Width - 1), Math.Max(0, bounds.Height - 1)));
    }
}
