using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace DnSpy.App.Services;

/// <summary>Loads and renders the configurable text-viewer background image.</summary>
public static class BackgroundImageService
{
    private static Bitmap? _image;
    private static string _loadedPath = "";
    private static Bitmap? _hexImage;
    private static string _hexLoadedPath = "";
    private static bool _hexEnabled;
    private static bool _enabled;
    private static double _opacity = 0.25;
    private static string _stretch = "Uniform";

    public static event EventHandler? Changed;
    public static bool HasImage => _enabled && _image is not null;
    public static bool HasHexImage => _hexEnabled && _hexImage is not null;
    public static Bitmap? Image => _image;
    public static double Opacity => _opacity;
    public static string Stretch => _stretch;

    public static void Configure(bool enabled, string? path, double opacity, string? stretch)
    {
        _enabled = enabled;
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

    public static void ConfigureHex(bool enabled, string? path, double opacity, string? stretch)
    {
        _hexEnabled = enabled;
        path ??= "";
        if (!enabled || string.IsNullOrWhiteSpace(path))
        {
            if (_hexImage is not null || _hexLoadedPath.Length > 0)
            {
                _hexImage = null;
                _hexLoadedPath = "";
                Changed?.Invoke(null, EventArgs.Empty);
            }
            return;
        }
        if (!string.Equals(path, _hexLoadedPath, StringComparison.Ordinal) || _hexImage is null)
        {
            try
            {
                if (File.Exists(path))
                {
                    using var stream = File.OpenRead(path);
                    _hexImage = new Bitmap(stream);
                    _hexLoadedPath = path;
                }
                else
                {
                    _hexImage = null;
                    _hexLoadedPath = path;
                }
            }
            catch
            {
                _hexImage = null;
                _hexLoadedPath = path;
            }
        }
        Changed?.Invoke(null, EventArgs.Empty);
    }

    public static void DrawHex(DrawingContext context, Rect bounds)
    {
        if (!_hexEnabled || _hexImage is null || _opacity <= 0 || bounds.Width <= 0 || bounds.Height <= 0)
            return;
        double iw = _hexImage.PixelSize.Width;
        double ih = _hexImage.PixelSize.Height;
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
            context.DrawImage(_hexImage, new Rect(0, 0, iw, ih), dest);
    }

    public static void Draw(DrawingContext context, Rect bounds)
    {
        if (!_enabled || _image is null || _opacity <= 0 || bounds.Width <= 0 || bounds.Height <= 0)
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
