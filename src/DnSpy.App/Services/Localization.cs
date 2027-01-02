using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;

namespace DnSpy.App.Services;

/// <summary>
/// Bridges XAML <c>{DynamicResource Loc_Key}</c> entries and code-generated strings to the
/// embedded dnSpy resx catalogs. English source strings are mapped to baseline resource keys by
/// matching their English values; recreated strings without a baseline key have Recreated_* keys
/// added to the en catalog and fall back to English in other cultures.
/// </summary>
public static class Localization
{
    public const string ResourcePrefix = "Loc_";
    private static bool _initialized;
    private static Application? _appliedApp;
    private static string? _appliedCulture;
    private static readonly Dictionary<string, string> EnglishByKey = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, string> KeyByEnglish = new(StringComparer.Ordinal);

    public static string T(string? english)
    {
        if (string.IsNullOrEmpty(english))
            return english ?? "";
        EnsureResources();
        if (KeyByEnglish.TryGetValue(english, out var key))
            return CultureService.GetString(key, english);
        return CultureService.GetString(english, english);
    }

    public static string Key(string? english)
    {
        if (string.IsNullOrEmpty(english))
            return "";
        EnsureResources();
        return KeyByEnglish.TryGetValue(english, out var key) ? key : "";
    }

    public static void EnsureResources()
    {
        var app = Application.Current;
        if (app is null)
            return;
        if (!_initialized)
        {
            _initialized = true;
            EnglishByKey.Clear();
            KeyByEnglish.Clear();
            foreach (var pair in CultureService.GetEnglishCatalog())
            {
                if (!EnglishByKey.ContainsKey(pair.Key))
                    EnglishByKey[pair.Key] = pair.Value ?? "";
                // Prefer the first key in catalog order for identical English values.
                if (!string.IsNullOrEmpty(pair.Value) && !KeyByEnglish.ContainsKey(pair.Value))
                    KeyByEnglish[pair.Value] = pair.Key;
            }
            CultureService.Changed += (_, _) => ApplyToResources(Application.Current, force: true);
        }
        ApplyToResources(app, force: false);
    }

    private static void ApplyToResources(Application? app, bool force = false)
    {
        if (app is null)
            return;
        var culture = CultureService.ResolvedCatalogCode ?? "en";
        if (!force && ReferenceEquals(app, _appliedApp) && string.Equals(culture, _appliedCulture, StringComparison.OrdinalIgnoreCase))
            return;
        _appliedApp = app;
        _appliedCulture = culture;
        void Apply()
        {
            var updates = new List<(string Key, string Value)>(EnglishByKey.Count);
            foreach (var pair in EnglishByKey)
                updates.Add((ResourcePrefix + pair.Key, CultureService.GetString(pair.Key, pair.Value)));
            var existingResources = app.Resources;
            bool changed = false;
            foreach (var (key, value) in updates)
            {
                if (existingResources.TryGetValue(key, out var existing) && existing is string s && string.Equals(s, value, StringComparison.Ordinal))
                    continue;
                changed = true;
                break;
            }
            if (!changed)
                return;
            // ResourceDictionary's indexer raises ResourcesChanged on every write; setting
            // ~1600 Loc_ keys one by one re-evaluates every DynamicResource in the visual tree
            // ~1600 times (tens of seconds on culture switches). Build an unowned replacement
            // dictionary and assign it once so Avalonia raises a single change notification.
            var replacement = new ResourceDictionary();
            foreach (var entry in existingResources)
                replacement[entry.Key] = entry.Value;
            foreach (var (key, value) in updates)
                replacement[key] = value;
            if (existingResources is ResourceDictionary existingRd)
            {
                foreach (var merged in existingRd.MergedDictionaries)
                    replacement.MergedDictionaries.Add(merged);
                foreach (var pair in existingRd.ThemeDictionaries)
                    replacement.ThemeDictionaries[pair.Key] = pair.Value;
            }
            app.Resources = replacement;
        }
        if (Dispatcher.UIThread.CheckAccess())
            Apply();
        else
            Dispatcher.UIThread.Post(Apply);
    }

    /// <summary>Returns the current translated value for a baseline resource key.</summary>
    public static string KeyText(string key, string? fallback = null) => CultureService.GetString(key, fallback);
}
