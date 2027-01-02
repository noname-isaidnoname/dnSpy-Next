using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;

namespace DnSpy.App.Services;

/// <summary>Targets supported by background images (baseline dnSpy profile ids).</summary>
public enum BackgroundImageTarget
{
    Default,
    DocumentViewer,
    Repl,
    CodeEditor,
    Logger,
    HexEditor,
}

/// <summary>
/// Loads and renders configurable background images for each target surface. Supports multiple
/// images and folders, theme-filtered entries, placement, stretch/direction, offsets, margins,
/// max size, zoom, random order and interval rotation.
/// </summary>
public static class BackgroundImageService
{
    private sealed class TargetState : IDisposable
    {
        public BackgroundImageTarget Target;
        public BackgroundImageProfileSettings Profile = new();
        public List<string> Files = new();
        public int Index = -1;
        public Bitmap? Image;
        public string? LoadedFile;
        public DispatcherTimer? Timer;
        public int Generation;
        // Flat compatibility toggles for the shared Hex Editor profile: main Hex Editor
        // (File > Open Hex Editor) vs the Debugger Memory hex views.
        public bool AllowHexEditor = true;
        public bool AllowHexViewer = true;

        public void DisposeTimer()
        {
            if (Timer is null)
                return;
            try { Timer.Stop(); } catch { }
            Timer = null;
        }

        public void Dispose()
        {
            DisposeTimer();
            Image = null;
            LoadedFile = null;
        }
    }

    private static readonly object Sync = new();
    private static readonly Dictionary<BackgroundImageTarget, TargetState> States = new();
    private static bool _subscribedTheme;

    public static event EventHandler? Changed;

    public static bool HasImage => GetState(BackgroundImageTarget.DocumentViewer).Image is not null;
    public static bool HasImageFor(BackgroundImageTarget target) => GetState(target).Image is not null;
    public static Bitmap? Image => GetState(BackgroundImageTarget.DocumentViewer).Image;

    /// <summary>Path of the currently displayed image for a target (null when none).</summary>
    public static string? CurrentImagePath(BackgroundImageTarget target)
    {
        var state = GetState(target);
        lock (Sync)
            return state.Image is null ? null : state.LoadedFile;
    }

    /// <summary>True when a target has an active loaded image.</summary>
    public static bool HasLoadedImage(BackgroundImageTarget target) => GetState(target).Image is not null;
    public static double Opacity => GetState(BackgroundImageTarget.DocumentViewer).Profile.Opacity;
    public static string Stretch => GetState(BackgroundImageTarget.DocumentViewer).Profile.Stretch;

    public static string TargetId(BackgroundImageTarget target) => target switch
    {
        BackgroundImageTarget.DocumentViewer => BackgroundImageProfileSettings.DocumentViewerId,
        BackgroundImageTarget.Repl => BackgroundImageProfileSettings.ReplId,
        BackgroundImageTarget.CodeEditor => BackgroundImageProfileSettings.CodeEditorId,
        BackgroundImageTarget.Logger => BackgroundImageProfileSettings.LoggerId,
        BackgroundImageTarget.HexEditor => BackgroundImageProfileSettings.HexEditorId,
        _ => BackgroundImageProfileSettings.DefaultId,
    };

    public static BackgroundImageTarget TargetFromId(string? id) => id switch
    {
        BackgroundImageProfileSettings.DocumentViewerId => BackgroundImageTarget.DocumentViewer,
        BackgroundImageProfileSettings.ReplId => BackgroundImageTarget.Repl,
        BackgroundImageProfileSettings.CodeEditorId => BackgroundImageTarget.CodeEditor,
        BackgroundImageProfileSettings.LoggerId => BackgroundImageTarget.Logger,
        BackgroundImageProfileSettings.HexEditorId => BackgroundImageTarget.HexEditor,
        _ => BackgroundImageTarget.Default,
    };

    private static TargetState GetState(BackgroundImageTarget target)
    {
        lock (Sync)
        {
            if (!States.TryGetValue(target, out var state))
            {
                state = new TargetState { Target = target, Profile = new BackgroundImageProfileSettings { Id = TargetId(target) } };
                States[target] = state;
            }
            return state;
        }
    }

    /// <summary>Configures all target profiles from the persisted settings model.</summary>
    public static void Configure(AppSettings settings)
    {
        if (settings is null)
            return;
        var profiles = settings.BackgroundImageProfiles?.Count > 0
            ? settings.BackgroundImageProfiles
            : BackgroundImageProfileSettings.CreateDefaultProfiles();
        EnsureThemeSubscription();
        foreach (var target in Enum.GetValues<BackgroundImageTarget>())
        {
            var id = TargetId(target);
            var profile = profiles.FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.Ordinal))
                ?? profiles.FirstOrDefault(p => string.Equals(p.Id, BackgroundImageProfileSettings.DefaultId, StringComparison.Ordinal))
                ?? new BackgroundImageProfileSettings { Id = id };
            var clone = profile.Clone();
            BackgroundImageProfileSettings.NormalizeProfile(clone);
            if (target == BackgroundImageTarget.DocumentViewer && !settings.BackgroundImageApplyToTextViewer)
                clone.IsEnabled = false;
            if (target == BackgroundImageTarget.HexEditor)
            {
                var state = GetState(target);
                lock (Sync)
                {
                    state.AllowHexEditor = settings.BackgroundImageApplyToHexEditor;
                    state.AllowHexViewer = settings.BackgroundImageApplyToHexViewer;
                }
            }
            ApplyProfile(target, clone);
        }
        Changed?.Invoke(null, EventArgs.Empty);
    }

    /// <summary>Compatibility overload for the pre-profile single background image settings.</summary>
    public static void Configure(bool enabled, string? path, double opacity, string? stretch, string? stretchDirection = null, string? placement = null)
    {
        EnsureThemeSubscription();
        var profile = new BackgroundImageProfileSettings
        {
            Id = BackgroundImageProfileSettings.DocumentViewerId,
            IsEnabled = enabled,
            Opacity = double.IsFinite(opacity) ? Math.Clamp(opacity, 0, 1) : 0.25,
            Stretch = stretch is "Uniform" or "UniformToFill" or "Fill" or "None" ? stretch! : "Uniform",
            StretchDirection = stretchDirection is "Both" or "UpOnly" or "DownOnly" ? stretchDirection! : "Both",
            ImagePlacement = placement ?? "BottomRight",
        };
        profile.Images = string.IsNullOrWhiteSpace(path) ? new List<string>() : new List<string> { path!.Trim() };
        BackgroundImageProfileSettings.NormalizeProfile(profile);
        ApplyProfile(BackgroundImageTarget.DocumentViewer, profile);
        Changed?.Invoke(null, EventArgs.Empty);
    }

    private static void EnsureThemeSubscription()
    {
        if (_subscribedTheme)
            return;
        _subscribedTheme = true;
        ThemeManager.Changed += (_, _) => RefreshThemeDependentImages();
    }

    private static void RefreshThemeDependentImages()
    {
        foreach (var target in Enum.GetValues<BackgroundImageTarget>())
        {
            var state = GetState(target);
            bool hasThemeFilters;
            lock (Sync)
                hasThemeFilters = state.Profile.Images.Any(i => ParseEntry(i).HasOptions);
            if (!hasThemeFilters)
                continue;
            lock (Sync)
            {
                ReloadFilesLocked(state);
                PickInitialImageLocked(state);
            }
        }
        Changed?.Invoke(null, EventArgs.Empty);
    }

    private static void ApplyProfile(BackgroundImageTarget target, BackgroundImageProfileSettings profile)
    {
        TargetState state = GetState(target);
        lock (Sync)
        {
            state.Generation++;
            state.Profile = profile.Clone();
            BackgroundImageProfileSettings.NormalizeProfile(state.Profile);
            state.Image = null;
            state.LoadedFile = null;
            state.Files.Clear();
            state.Index = -1;
            state.DisposeTimer();
            if (!state.Profile.IsEnabled)
                return;
            ReloadFilesLocked(state);
            PickInitialImageLocked(state);
            if (state.Profile.IsRandom)
                PickRandomImageLocked(state);
            else
                PickInitialImageLocked(state);
            UpdateTimerLocked(state);
        }
    }

    private sealed record ImageEntry(string Path, string[] ThemeFilters, bool HasOptions);

    private static ImageEntry ParseEntry(string raw)
    {
        var text = (raw ?? "").Trim();
        if (text.Length == 0)
            return new ImageEntry("", Array.Empty<string>(), false);
        int pipe = text.IndexOf('|');
        if (pipe < 0)
            return new ImageEntry(text, Array.Empty<string>(), false);
        var options = text[..pipe];
        var path = text[(pipe + 1)..].Trim();
        var filters = new List<string>();
        foreach (var part in options.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            int eq = part.IndexOf('=');
            string key = eq >= 0 ? part[..eq].Trim() : part.Trim();
            string value = eq >= 0 ? part[(eq + 1)..].Trim() : "";
            switch (key.ToLowerInvariant())
            {
                case "d":
                case "l":
                    filters.Add(key.ToLowerInvariant());
                    break;
                case "theme":
                case "t":
                    if (!string.IsNullOrWhiteSpace(value))
                        filters.Add(value);
                    break;
            }
        }
        return new ImageEntry(path, filters.ToArray(), filters.Count > 0);
    }

    private static bool MatchesTheme(ImageEntry entry, ThemePalette theme)
    {
        if (entry.ThemeFilters.Length == 0)
            return true;
        foreach (var filter in entry.ThemeFilters)
        {
            if (string.Equals(filter, "d", StringComparison.OrdinalIgnoreCase) && theme.IsDark)
                return true;
            if (string.Equals(filter, "l", StringComparison.OrdinalIgnoreCase) && !theme.IsDark)
                return true;
            if (string.Equals(filter, theme.Name, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(filter, theme.DisplayName, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(filter, theme.ThemeId, StringComparison.OrdinalIgnoreCase) ||
                (!string.IsNullOrEmpty(theme.ThemeGuid) && string.Equals(filter, theme.ThemeGuid, StringComparison.OrdinalIgnoreCase)))
                return true;
        }
        return false;
    }

    private static void ReloadFilesLocked(TargetState state)
    {
        state.Files.Clear();
        var theme = ThemeManager.Current;
        foreach (var image in state.Profile.Images)
        {
            var entry = ParseEntry(image);
            if (entry.Path.Length == 0 || !MatchesTheme(entry, theme))
                continue;
            if (File.Exists(entry.Path))
            {
                if (!state.Files.Contains(entry.Path, StringComparer.OrdinalIgnoreCase))
                    state.Files.Add(entry.Path);
            }
            else if (Directory.Exists(entry.Path))
            {
                try
                {
                    var files = new List<string>();
                    foreach (var pattern in new[] { "*.png", "*.bmp", "*.jpg", "*.jpeg", "*.gif", "*.webp" })
                    {
                        try { files.AddRange(Directory.GetFiles(entry.Path, pattern)); }
                        catch { }
                    }
                    files.Sort(StringComparer.OrdinalIgnoreCase);
                    foreach (var file in files)
                    {
                        if (!state.Files.Contains(file, StringComparer.OrdinalIgnoreCase))
                            state.Files.Add(file);
                    }
                }
                catch
                {
                    // ignore inaccessible folders
                }
            }
        }
    }

    private static void PickInitialImageLocked(TargetState state)
    {
        state.Index = -1;
        if (state.Files.Count == 0)
        {
            state.Image = null;
            state.LoadedFile = null;
            return;
        }
        TryLoadAtLocked(state, 0);
        if (state.Image is null)
        {
            for (int i = 1; i < state.Files.Count && state.Image is null; i++)
                TryLoadAtLocked(state, i);
        }
    }

    private static void PickRandomImageLocked(TargetState state)
    {
        if (state.Files.Count == 0)
            return;
        int start = state.Files.Count <= 1 ? 0 : Random.Shared.Next(state.Files.Count);
        for (int i = 0; i < state.Files.Count; i++)
        {
            int index = (start + i) % state.Files.Count;
            if (TryLoadAtLocked(state, index))
                return;
        }
        state.Image = null;
        state.LoadedFile = null;
    }

    private static void PickNextImageLocked(TargetState state)
    {
        if (state.Files.Count == 0)
            return;
        if (state.Profile.IsRandom)
        {
            PickRandomImageLocked(state);
            return;
        }
        int start = (state.Index + 1) % state.Files.Count;
        for (int i = 0; i < state.Files.Count; i++)
        {
            int index = (start + i) % state.Files.Count;
            if (TryLoadAtLocked(state, index))
                return;
        }
    }

    private static bool TryLoadAtLocked(TargetState state, int index)
    {
        if (index < 0 || index >= state.Files.Count)
            return false;
        var path = state.Files[index];
        var bitmap = BackgroundImageBitmapCache.Load(path);
        state.Index = index;
        if (bitmap is null)
        {
            state.Image = null;
            state.LoadedFile = path;
            return false;
        }
        state.Image = bitmap;
        state.LoadedFile = path;
        return true;
    }

    private static void UpdateTimerLocked(TargetState state)
    {
        state.DisposeTimer();
        var interval = state.Profile.Interval;
        const double minimumMilliseconds = 50;
        if (!state.Profile.IsEnabled || interval.TotalMilliseconds < minimumMilliseconds || state.Files.Count <= 1)
            return;
        var timer = new DispatcherTimer { Interval = interval };
        timer.Tick += (_, _) =>
        {
            lock (Sync)
            {
                if (!ReferenceEquals(state.Timer, timer) || !state.Profile.IsEnabled)
                    return;
                PickNextImageLocked(state);
            }
            Changed?.Invoke(null, EventArgs.Empty);
        };
        state.Timer = timer;
        timer.Start();
    }

    /// <summary>True when the profile for <paramref name="target"/> is enabled and its flat compatibility gate (if any) allows the given surface.</summary>
    public static bool IsEnabledFor(BackgroundImageTarget target, bool debuggerMemory = false)
    {
        TargetState state = GetState(target);
        lock (Sync)
        {
            if (!state.Profile.IsEnabled || state.Image is null)
                return false;
            if (target == BackgroundImageTarget.HexEditor)
                return debuggerMemory ? state.AllowHexViewer : state.AllowHexEditor;
            return true;
        }
    }

    /// <summary>Renders the active background for <paramref name="target"/> into <paramref name="bounds"/>.</summary>
    public static void Draw(DrawingContext context, Rect bounds, BackgroundImageTarget target = BackgroundImageTarget.DocumentViewer)
    {
        TargetState state = GetState(target);
        BackgroundImageProfileSettings profile;
        Bitmap? image;
        bool allowed = true;
        lock (Sync)
        {
            profile = state.Profile.Clone();
            image = state.Image;
            if (target == BackgroundImageTarget.HexEditor)
                allowed = state.AllowHexEditor;
        }
        if (!allowed || !profile.IsEnabled || image is null)
            return;
        RenderProfile(context, bounds, profile, image);
    }

    /// <summary>Compatibility wrapper drawing the Document Viewer background.</summary>
    public static void Draw(DrawingContext context, Rect bounds) =>
        Draw(context, bounds, BackgroundImageTarget.DocumentViewer);

    /// <summary>Draws a profile snapshot (used by the live settings preview).</summary>
    public static void RenderProfile(DrawingContext context, Rect bounds, BackgroundImageProfileSettings profile, Bitmap? image)
    {
        if (profile is null || !profile.IsEnabled || image is null || profile.Opacity <= 0)
            return;
        if (bounds.Width <= 0 || bounds.Height <= 0)
            return;
        double iw = image.PixelSize.Width;
        double ih = image.PixelSize.Height;
        if (iw <= 0 || ih <= 0)
            return;

        double left = double.IsFinite(profile.LeftMarginWidthPercent) ? Math.Clamp(profile.LeftMarginWidthPercent, 0, 100) / 100 : 0;
        double right = double.IsFinite(profile.RightMarginWidthPercent) ? Math.Clamp(profile.RightMarginWidthPercent, 0, 100) / 100 : 0;
        double top = double.IsFinite(profile.TopMarginHeightPercent) ? Math.Clamp(profile.TopMarginHeightPercent, 0, 100) / 100 : 0;
        double bottom = double.IsFinite(profile.BottomMarginHeightPercent) ? Math.Clamp(profile.BottomMarginHeightPercent, 0, 100) / 100 : 0;
        if (left + right > 1) { left = 0; right = 0; }
        if (top + bottom > 1) { top = 0; bottom = 0; }
        double vpX = bounds.X + left * bounds.Width;
        double vpY = bounds.Y + top * bounds.Height;
        double vpW = (1 - left - right) * bounds.Width;
        double vpH = (1 - top - bottom) * bounds.Height;
        if (vpW <= 0 || vpH <= 0)
            return;

        double scaleX = 1, scaleY = 1;
        string stretch = string.IsNullOrWhiteSpace(profile.Stretch) ? "None" : profile.Stretch;
        switch (stretch)
        {
            case "Fill":
                scaleX = ApplyDirection(vpW / iw, profile.StretchDirection);
                scaleY = ApplyDirection(vpH / ih, profile.StretchDirection);
                break;
            case "Uniform":
            {
                double s = Math.Min(vpW / iw, vpH / ih);
                s = ApplyDirection(s, profile.StretchDirection);
                scaleX = scaleY = s;
                break;
            }
            case "UniformToFill":
            {
                double s = Math.Max(vpW / iw, vpH / ih);
                s = ApplyDirection(s, profile.StretchDirection);
                scaleX = scaleY = s;
                break;
            }
            case "None":
            default:
                break;
        }

        double w = iw * scaleX;
        double h = ih * scaleY;
        if (profile.MaxWidth > 0 && w > profile.MaxWidth)
        {
            double f = profile.MaxWidth / w;
            w = profile.MaxWidth;
            h *= f;
        }
        if (profile.MaxHeight > 0 && h > profile.MaxHeight)
        {
            double f = profile.MaxHeight / h;
            h = profile.MaxHeight;
            w *= f;
        }
        // Baseline resizes too-big images with Stretch=None to fit the viewport.
        if (stretch == "None" && (w > vpW || h > vpH))
        {
            double s = Math.Min(vpW / w, vpH / h);
            w *= s;
            h *= s;
        }
        double zoom = double.IsFinite(profile.Zoom) && profile.Zoom > 0 ? profile.Zoom / 100.0 : 1.0;
        w *= zoom;
        h *= zoom;

        double x = vpX;
        double y = vpY;
        switch (profile.ImagePlacement)
        {
            case "TopLeft":
                break;
            case "TopRight":
                x += vpW - w;
                break;
            case "BottomLeft":
                y += vpH - h;
                break;
            case "BottomRight":
                x += vpW - w;
                y += vpH - h;
                break;
            case "Top":
                x += (vpW - w) / 2;
                break;
            case "Left":
                y += (vpH - h) / 2;
                break;
            case "Right":
                x += vpW - w;
                y += (vpH - h) / 2;
                break;
            case "Bottom":
                x += (vpW - w) / 2;
                y += vpH - h;
                break;
            case "Center":
                x += (vpW - w) / 2;
                y += (vpH - h) / 2;
                break;
            default:
                x += vpW - w;
                y += vpH - h;
                break;
        }
        x += double.IsFinite(profile.HorizontalOffset) ? profile.HorizontalOffset : 0;
        y += double.IsFinite(profile.VerticalOffset) ? profile.VerticalOffset : 0;

        var dest = new Rect(x, y, w, h);
        using (context.PushClip(bounds))
        using (context.PushOpacity(double.IsFinite(profile.Opacity) ? Math.Clamp(profile.Opacity, 0, 1) : 0.35))
            context.DrawImage(image, new Rect(0, 0, iw, ih), dest);
    }

    private static double ApplyDirection(double scale, string? direction)
    {
        if (string.Equals(direction, "UpOnly", StringComparison.OrdinalIgnoreCase))
            return Math.Max(1.0, scale);
        if (string.Equals(direction, "DownOnly", StringComparison.OrdinalIgnoreCase))
            return Math.Min(1.0, scale);
        return scale;
    }

    /// <summary>Loads the first usable image of a profile for live preview; null when none exists.</summary>
    public static Bitmap? TryLoadPreviewImage(BackgroundImageProfileSettings profile, out string? resolvedPath, out string? error)
    {
        resolvedPath = null;
        error = null;
        if (profile is null)
            return null;
        var state = new TargetState { Profile = profile.Clone() };
        ReloadFilesLocked(state);
        if (state.Files.Count == 0)
        {
            error = profile.Images.Count == 0 ? Localization.T("No images configured.") : Localization.T("No matching image files found.");
            return null;
        }
        foreach (var path in state.Files)
        {
            var bitmap = BackgroundImageBitmapCache.Load(path);
            if (bitmap is not null)
            {
                resolvedPath = path;
                return bitmap;
            }
        }
        error = Localization.T("Could not decode the configured image files.");
        return null;
    }

    /// <summary>Resolves the ordered eligible file list for a profile (used by tests/tools).</summary>
    public static IReadOnlyList<string> ResolveProfileFiles(BackgroundImageProfileSettings profile)
    {
        var state = new TargetState { Profile = profile?.Clone() ?? new BackgroundImageProfileSettings() };
        lock (Sync)
            ReloadFilesLocked(state);
        return state.Files.ToArray();
    }

    /// <summary>Stops timers and releases loaded images (test/profile reset helper).</summary>
    public static void Reset()
    {
        lock (Sync)
        {
            foreach (var state in States.Values)
                state.Dispose();
            States.Clear();
        }
        Changed?.Invoke(null, EventArgs.Empty);
    }

    /// <summary>
    /// Compatibility helper for legacy callers using the flat settings API. It only seeds the
    /// Hex Editor profile when no images are configured yet; a profile configured through
    /// <see cref="Configure(AppSettings)"/> is never overwritten.
    /// </summary>
    public static void ConfigureHex(bool enabled, string? path, double opacity, string? stretch)
    {
        var state = GetState(BackgroundImageTarget.HexEditor);
        lock (Sync)
        {
            if (state.Profile.Images is { Count: > 0 })
                return;
        }
        if (string.IsNullOrWhiteSpace(path))
            return;
        var profile = new BackgroundImageProfileSettings
        {
            Id = BackgroundImageProfileSettings.HexEditorId,
            IsEnabled = enabled,
            Opacity = double.IsFinite(opacity) ? Math.Clamp(opacity, 0, 1) : 0.35,
            Stretch = string.IsNullOrWhiteSpace(stretch) ? "Uniform" : stretch,
        };
        profile.Images.Add(path);
        BackgroundImageProfileSettings.NormalizeProfile(profile);
        ApplyProfile(BackgroundImageTarget.HexEditor, profile);
        Changed?.Invoke(null, EventArgs.Empty);
    }

    /// <summary>Draws the Hex Editor profile only when the requested hex surface is allowed by its flat toggle.</summary>
    public static void DrawHex(DrawingContext context, Rect bounds, bool debuggerMemory = false)
    {
        TargetState state = GetState(BackgroundImageTarget.HexEditor);
        BackgroundImageProfileSettings profile;
        Bitmap? image;
        bool allowed;
        lock (Sync)
        {
            profile = state.Profile.Clone();
            image = state.Image;
            allowed = debuggerMemory ? state.AllowHexViewer : state.AllowHexEditor;
        }
        if (!allowed || !profile.IsEnabled || image is null)
            return;
        RenderProfile(context, bounds, profile, image);
    }
}

internal static class BackgroundImageBitmapCache
{
    private static readonly object Sync = new();
    private static readonly Dictionary<string, (DateTime WriteTimeUtc, long Length, Bitmap? Bitmap)> Cache = new(StringComparer.OrdinalIgnoreCase);

    public static Bitmap? Load(string path)
    {
        try
        {
            if (!File.Exists(path))
                return null;
            var info = new FileInfo(path);
            lock (Sync)
            {
                if (Cache.TryGetValue(path, out var cached) &&
                    cached.WriteTimeUtc == info.LastWriteTimeUtc && cached.Length == info.Length)
                    return cached.Bitmap;
            }
            Bitmap? bitmap = null;
            try
            {
                using var stream = File.OpenRead(path);
                bitmap = new Bitmap(stream);
            }
            catch
            {
                bitmap = null;
            }
            lock (Sync)
            {
                if (Cache.Count > 64)
                    Cache.Clear();
                Cache[path] = (info.LastWriteTimeUtc, info.Length, bitmap);
            }
            return bitmap;
        }
        catch
        {
            return null;
        }
    }

    public static void Clear()
    {
        lock (Sync)
            Cache.Clear();
    }

}
