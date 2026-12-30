using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace DnSpy.App.Services;

/// <summary>Loads and renders the configurable text-viewer background image.</summary>
public static class BackgroundImageService
{
    private static Bitmap? _image;
    private static string _loadedPath = "";
    private static bool _enabled;
    private static bool _applyTextViewer = true;
    private static bool _applyHexEditor;
    private static double _opacity = 0.25;
    private static string _stretch = "Uniform";

    public static event EventHandler? Changed;
    public static bool HasImage => _enabled && _image is not null;
    public static bool TextViewerEnabled => _enabled && _applyTextViewer;
    public static bool HexEditorEnabled => _enabled && _applyHexEditor;
    public static Bitmap? Image => _image;
    public static double Opacity => _opacity;
    public static string Stretch => _stretch;

    public static void Configure(bool enabled, string? path, double opacity, string? stretch, bool applyToHexEditor = false, bool applyToTextViewer = true)
    {
        _enabled = enabled;
        _applyTextViewer = applyToTextViewer;
        _applyHexEditor = applyToHexEditor;
        _opacity = double.IsFinite(opacity) ? Math.Clamp(opacity, 0, 1) : 0.25;
        _stretch = string.IsNullOrWhiteSpace(stretch) ? "Uniform" : stretch;
        path ??= "";
        if (!enabled || string.IsNullOrWhiteSpace(path))
        {
            if (_image is not null || _loadedPath.Length > 0)
            {
                _image = null;
                _loadedPath = "";
                Changed?.Invoke(null, EventArgs.Empty);
            }
            return;
        }
        if (!string.Equals(path, _loadedPath, StringComparison.Ordinal) || _image is null)
        {
            try
            {
                if (File.Exists(path))
                {
                    using var stream = File.OpenRead(path);
                    _image = new Bitmap(stream);
                    _loadedPath = path;
                }
                else
                {
                    _image = null;
                    _loadedPath = path;
                }
            }
            catch
            {
                _image = null;
                _loadedPath = path;
            }
        }
        Changed?.Invoke(null, EventArgs.Empty);
    }

    public static void Draw(DrawingContext context, Rect bounds) => DrawCore(context, bounds, forHexEditor: false);

    public static void DrawForHexEditor(DrawingContext context, Rect bounds) => DrawCore(context, bounds, forHexEditor: true);

    private static void DrawCore(DrawingContext context, Rect bounds, bool forHexEditor)
    {
        if (!_enabled || _image is null || _opacity <= 0 || bounds.Width <= 0 || bounds.Height <= 0)
            return;
        if (forHexEditor ? !_applyHexEditor : !_applyTextViewer)
            return;
        double iw = _image.PixelSize.Width;
        double ih = _image.PixelSize.Height;
        if (iw <= 0 || ih <= 0)
            return;
        Rect dest;
        switch (_stretch)
        {
            case "Fill":
                dest = bounds;
                break;
            case "UniformToFill":
            {
                double scale = Math.Max(bounds.Width / iw, bounds.Height / ih);
                double w = iw * scale, h = ih * scale;
                dest = new Rect(bounds.X + (bounds.Width - w) / 2, bounds.Y + (bounds.Height - h) / 2, w, h);
                break;
            }
            case "None":
                dest = new Rect(bounds.X + (bounds.Width - iw) / 2, bounds.Y + (bounds.Height - ih) / 2, iw, ih);
                break;
            default:
            {
                double scale = Math.Min(bounds.Width / iw, bounds.Height / ih);
                double w = iw * scale, h = ih * scale;
                dest = new Rect(bounds.X + (bounds.Width - w) / 2, bounds.Y + (bounds.Height - h) / 2, w, h);
                break;
            }
        }
        using (context.PushOpacity(_opacity))
            context.DrawImage(_image, new Rect(0, 0, iw, ih), dest);
    }
}
