using Avalonia.Media;

namespace DnSpy.App.Services;

/// <summary>Enumerates installed system fonts through Avalonia's FontManager and filters monospaced families.</summary>
public static class FontCatalog
{
    private static IReadOnlyList<string>? _cached;
    private static readonly string[] MonoNameHints =
    [
        "mono", "monospace", "courier", "consolas", "menlo", "monaco", "fixed", "code", "console", "terminal", "cascadia", "jetbrains", "iosevka", "hack", "inconsolata", "source code", "ubuntu mono", "noto sans mono", "liberation mono", "dejavu sans mono", "fira"
    ];

    public static IReadOnlyList<string> SystemFonts
    {
        get
        {
            if (_cached is not null)
                return _cached;
            var names = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                var fonts = FontManager.Current.SystemFonts;
                if (fonts is IEnumerable<FontFamily> families)
                {
                    foreach (var family in families)
                    {
                        var name = family.Name;
                        if (!string.IsNullOrWhiteSpace(name) && !name.StartsWith('#'))
                            names.Add(name);
                    }
                }
                else if (fonts is System.Collections.IEnumerable enumerable)
                {
                    foreach (var item in enumerable)
                    {
                        if (item is FontFamily ff && !string.IsNullOrWhiteSpace(ff.Name))
                            names.Add(ff.Name);
                        else if (item is string s && !string.IsNullOrWhiteSpace(s))
                            names.Add(s);
                    }
                }
            }
            catch
            {
                // font enumeration is best effort; presets remain available
            }
            _cached = names.ToList();
            return _cached;
        }
    }

    public static bool IsMonospaced(string familyName, bool? glyphMeasured = null)
    {
        if (string.IsNullOrWhiteSpace(familyName))
            return false;
        if (glyphMeasured is { } measured)
            return measured;
        // Heuristic family-name detection (Avalonia's GlyphTypeface does not expose per-glyph advance widths).
        return MonoNameHints.Any(h => familyName.Contains(h, StringComparison.OrdinalIgnoreCase));
    }

    public static IReadOnlyList<string> Filter(bool monospacedOnly, string? query = null)
    {
        var q = (query ?? "").Trim();
        return SystemFonts.Where(f =>
            (!monospacedOnly || IsMonospaced(f)) &&
            (q.Length == 0 || f.Contains(q, StringComparison.OrdinalIgnoreCase))).ToList();
    }
}
