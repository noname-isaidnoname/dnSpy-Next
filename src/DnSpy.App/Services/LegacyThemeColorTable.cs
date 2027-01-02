using System.Globalization;
using System.Xml.Linq;
using Avalonia.Media;

namespace DnSpy.App.Services;

/// <summary>
/// Resolves color attributes from classic dnSpy <c>.dntheme</c> files. Classic themes use the
/// old ColorType names (lowercase element names), inherit text colors through
/// <c>text</c> -> <c>defaulttext</c>, treat omitted attributes as the ColorInfos defaults, and
/// accept <c>SystemColors.*</c> plus WPF named/hex colors. This table reproduces those rules for
/// the colors the Avalonia theme palette consumes.
/// </summary>
internal sealed class LegacyThemeColorTable
{
    private readonly record struct Entry(string? Fg, string? Bg);

    private sealed class ColorDefaults
    {
        public string? Fg { get; init; }
        public string? Bg { get; init; }
    }

    private static readonly Dictionary<string, ColorDefaults> UiDefaults = new(StringComparer.OrdinalIgnoreCase)
    {
        ["environmentbackgroundbrush"] = new() { Bg = "#FFEEEEF2" },
        ["environmentbackground"] = new() { Fg = "#FFEEEEF2", Bg = "#FFEEEEF2" },
        ["environmentforeground"] = new() { Fg = "#FF000000" },
        ["environmenttoolwindow"] = new() { Bg = "#FFFFFFFF" },
        ["treeview"] = new() { Fg = "#FF1E1E1E", Bg = "#FFF5F5F5" },
        ["treeviewborder"] = new() { Bg = "#CCCEDB" },
        ["listboxbackground"] = new() { Bg = "#F5F5F5" },
        ["listboxborder"] = new() { Bg = "#CCCEDB" },
        ["contextmenubackground"] = new() { Bg = "#F6F6F6" },
        ["contextmenuborderbrush"] = new() { Bg = "#FFCCCEDB" },
        ["toolbarsubmenubackground"] = new() { Bg = "#F6F6F6" },
        ["toolbarhorizontalbackground"] = new() { Fg = "#EEEEF2", Bg = "#EEEEF2" },
        ["toolbarbuttonhover"] = new() { Bg = "#C9DEF5" },
        ["toolbariconbackground"] = new() { Bg = "#EEEEF2" },
        ["toolbaropenheaderbackground"] = new() { Fg = "#F6F6F6", Bg = "#F6F6F6" },
        ["treeviewitemmouseover"] = new() { Fg = "Black", Bg = "#FFD8D8D8" },
        ["treeviewitemselected"] = new() { Fg = "Black", Bg = "#FFD0D0D0" },
        ["commoncontrolstextbox"] = new() { Fg = "#FF1E1E1E", Bg = "#FFFFFFFF" },
        ["commoncontrolstextboxborder"] = new() { Bg = "#FFCCCEDB" },
        ["commoncontrolsbutton"] = new() { Fg = "#FF1E1E1E", Bg = "#FFECECF0" },
        ["commoncontrolsbuttonhover"] = new() { Fg = "#FF1E1E1E", Bg = "#FFC9DEF5" },
        ["commoncontrolsbuttonborder"] = new() { Bg = "#FFACACAC" },
        ["commoncontrolsbuttonborderdefault"] = new() { Bg = "#FF3399FF" },
        ["commoncontrolsbuttonborderfocused"] = new() { Bg = "#FF3399FF" },
        ["selectedtext"] = new() { Bg = "#FF3399FF" },
        ["inactiveselectedtext"] = new() { Bg = "#FFBFCDDB" },
        ["currentline"] = new() { Fg = "#EAEAF2" },
        ["currentlinenofocus"] = new() { Fg = "#EEEEEE" },
        ["linenumber"] = new(),
        ["hyperlinknormal"] = new() { Bg = "#FF0066CC" },
        ["hyperlinkmouseover"] = new() { Bg = "Red" },
        ["statusbardebugging"] = new() { Fg = "White", Bg = "#CA5100" },
        ["environmentfiletabbackground"] = new() { Bg = "#FFEEEEF2" },
        ["environmentfiletabinactivetext"] = new() { Bg = "#FF717171" },
        ["environmentfiletabtext"] = new() { Bg = "#FF1E1E1E" },
        ["tabitemforeground"] = new() { Bg = "#FF000000" },
        ["tabitemstaticbackground"] = new() { Bg = "#FFF0F0F0" },
        ["tabitemselectedbackground"] = new() { Bg = "#FFFFFFFF" },
        ["tabitemmouseoverbackground"] = new() { Bg = "#FFC9DEF5" },
        ["environmentscrollbarthumbbackground"] = new() { Bg = "#FFC2C3C9" },
        ["environmentscrollbarthumbmouseoverbackground"] = new() { Bg = "#FF686868" },
        ["environmentscrollbarbackground"] = new() { Bg = "#FFF5F5F5" },
        ["listboxitemmouseoverbackground"] = new() { Bg = "#FFE0E0E0" },
        ["listboxitemselectedactivebackground"] = new() { Bg = "#FFE0E0E0" },
        ["menuitemseparatorfilltop"] = new() { Bg = "#E0E3E6" },
        ["menuitemhighlightedinnerborder"] = new() { Bg = "#C9DEF5" },
    };

    private static readonly Dictionary<string, string> SystemColorHex = new(StringComparer.OrdinalIgnoreCase)
    {
        ["ActiveBorder"] = "#FFB4B4B4",
        ["ActiveCaption"] = "#FF99B4D1",
        ["ActiveCaptionText"] = "#FF000000",
        ["AppWorkspace"] = "#FFABABAB",
        ["ButtonFace"] = "#FFF0F0F0",
        ["ButtonHighlight"] = "#FFFFFFFF",
        ["ButtonShadow"] = "#FFA0A0A0",
        ["Control"] = "#FFF0F0F0",
        ["ControlDark"] = "#FFA0A0A0",
        ["ControlDarkDark"] = "#FF696969",
        ["ControlLight"] = "#FFE3E3E3",
        ["ControlLightLight"] = "#FFFFFFFF",
        ["ControlText"] = "#FF000000",
        ["Desktop"] = "#FF000000",
        ["GradientActiveCaption"] = "#FFB9D1EA",
        ["GradientInactiveCaption"] = "#FFD7E4F2",
        ["GrayText"] = "#FF6D6D6D",
        ["Highlight"] = "#FF3399FF",
        ["HighlightText"] = "#FFFFFFFF",
        ["HotTrack"] = "#FF0066CC",
        ["InactiveBorder"] = "#FFF4F7FC",
        ["InactiveCaption"] = "#FFBFCDDB",
        ["InactiveCaptionText"] = "#FF000000",
        ["InactiveSelectionHighlight"] = "#FFBFCDDB",
        ["InactiveSelectionHighlightText"] = "#FF000000",
        ["Info"] = "#FFFFFFE1",
        ["InfoText"] = "#FF000000",
        ["Menu"] = "#FFF0F0F0",
        ["MenuBar"] = "#FFF0F0F0",
        ["MenuHighlight"] = "#FF3399FF",
        ["MenuText"] = "#FF000000",
        ["ScrollBar"] = "#FFCDCDCD",
        ["Window"] = "#FFFFFFFF",
        ["WindowFrame"] = "#FF646464",
        ["WindowText"] = "#FF000000",
    };

    private readonly Dictionary<string, Entry> _entries = new(StringComparer.OrdinalIgnoreCase);

    public LegacyThemeColorTable(XElement root)
    {
        foreach (var color in root.Element("colors")?.Elements("color") ?? Enumerable.Empty<XElement>())
        {
            var name = color.Attribute("name")?.Value;
            if (string.IsNullOrWhiteSpace(name))
                continue;
            _entries[name.Trim()] = new Entry(
                color.Attribute("fg")?.Value,
                color.Attribute("bg")?.Value);
        }
    }

    public bool TryGetExplicitForeground(string key, out Color color) => TryGetExplicit(key, foreground: true, out color);

    public bool TryGetExplicitBackground(string key, out Color color) => TryGetExplicit(key, foreground: false, out color);

    /// <summary>
    /// Reads a color explicitly present in the file. When a color element exists but omits one
    /// attribute, classic dnSpy fills that attribute from the ColorInfo default instead of
    /// inheriting another key.
    /// </summary>
    private bool TryGetExplicit(string key, bool foreground, out Color color)
    {
        color = default;
        if (!_entries.TryGetValue(key, out var entry))
            return false;
        var raw = foreground ? entry.Fg : entry.Bg;
        if (string.IsNullOrWhiteSpace(raw) && UiDefaults.TryGetValue(key, out var defaults))
            raw = foreground ? defaults.Fg : defaults.Bg;
        if (string.IsNullOrWhiteSpace(raw))
            return false;
        return TryParseSpec(raw!, out color);
    }

    /// <summary>Resolves a text color using ColorInfos inheritance: key -> text -> defaulttext.</summary>
    public bool TryGetTextForeground(string key, out Color color)
    {
        if (string.Equals(key, "defaulttext", StringComparison.OrdinalIgnoreCase))
            return TryParseOrInherit(key, foreground: true, "Black", out color);
        if (string.Equals(key, "text", StringComparison.OrdinalIgnoreCase))
        {
            if (TryGetRaw(key, foreground: true, out var raw) && TryParseSpec(raw!, out color))
                return true;
            return TryParseOrInherit("defaulttext", foreground: true, "Black", out color);
        }
        if (TryGetRaw(key, foreground: true, out var value) && TryParseSpec(value!, out color))
            return true;
        if (TryGetRaw("text", foreground: true, out value) && TryParseSpec(value!, out color))
            return true;
        return TryParseOrInherit("defaulttext", foreground: true, "Black", out color);
    }

    public Color GetTextForeground(string key) =>
        TryGetTextForeground(key, out var color) ? color : Colors.Black;

    public bool TryGetDefaultTextBackground(out Color color) =>
        TryParseOrInherit("defaulttext", foreground: false, "White", out color);

    private bool TryGetRaw(string key, bool foreground, out string? raw)
    {
        raw = null;
        if (!_entries.TryGetValue(key, out var entry))
            return false;
        raw = foreground ? entry.Fg : entry.Bg;
        return !string.IsNullOrWhiteSpace(raw);
    }

    private bool TryParseOrInherit(string key, bool foreground, string fallback, out Color color)
    {
        if (TryGetRaw(key, foreground, out var raw) && TryParseSpec(raw!, out color))
            return true;
        try
        {
            if (Color.TryParse(fallback, out color))
                return true;
        }
        catch
        {
            // fall through
        }
        color = foreground ? Colors.Black : Colors.White;
        return true;
    }

    private static bool TryParseSpec(string spec, out Color color)
    {
        var text = spec.Trim();
        if (text.StartsWith("SystemColors.", StringComparison.OrdinalIgnoreCase))
        {
            var name = text.Substring("SystemColors.".Length);
            if (name.EndsWith("Brush", StringComparison.OrdinalIgnoreCase))
                name = name[..^"Brush".Length];
            if (SystemColorHex.TryGetValue(name, out var hex))
                return Color.TryParse(hex, out color);
            color = default;
            return false;
        }
        if (Color.TryParse(text, out color))
            return true;
        throw new FormatException(string.Format(CultureInfo.InvariantCulture, "Invalid theme color '{0}'.", spec));
    }
}
