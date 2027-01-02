using System.Globalization;
using System.Reflection;
using System.Text;
using System.Xml.Linq;

namespace DnSpy.App.Services;

/// <summary>A selectable UI language.</summary>
public sealed record CultureOption(string Code, string DisplayName);

/// <summary>
/// UI culture framework. Ports the baseline dnSpy resx files as embedded resources and resolves
/// strings through a ResourceManager-style dictionary lookup with English fallback. The embedded
/// resources cover all baseline keys (en source + de/es-ES/fr etc.); the visual tree currently
/// binds the most visible shell/settings strings incrementally.
/// </summary>
public static class CultureService
{
    private const string ResourcePrefix = "Locales/dnSpy.Resources";
    private static readonly Dictionary<string, Dictionary<string, string>> Catalogs = new(StringComparer.OrdinalIgnoreCase);
    private static readonly object Sync = new();
    private static bool _loaded;
    private static string _currentCode = "";
    private static string _resolvedCatalogCode = "en";

    public static event EventHandler? Changed;
    /// <summary>The selected culture id (empty string means "operating system language").</summary>
    public static string CurrentCode => _currentCode;
    /// <summary>The catalog code actually used for lookups (resolved OS locale when <see cref="CurrentCode"/> is empty).</summary>
    public static string ResolvedCatalogCode => _resolvedCatalogCode;
    public static CultureInfo CurrentCulture => Thread.CurrentThread.CurrentUICulture;

    public static IReadOnlyList<CultureOption> AvailableCultures
    {
        get
        {
            EnsureLoaded();
            var list = new List<CultureOption> { new("", "Operating system language") };
            foreach (var code in Catalogs.Keys.Where(c => !IsEnglish(c))
                         .OrderBy(c => SafeNativeName(c), StringComparer.CurrentCultureIgnoreCase))
            {
                list.Add(new CultureOption(code, SafeNativeName(code)));
            }
            if (!list.Any(o => string.Equals(o.Code, "en", StringComparison.OrdinalIgnoreCase)))
                list.Add(new CultureOption("en", "English"));
            return list;
        }
    }

    private static bool IsEnglish(string code) =>
        string.Equals(code, "en", StringComparison.OrdinalIgnoreCase) ||
        code.StartsWith("en-", StringComparison.OrdinalIgnoreCase);

    private static string SafeNativeName(string code)
    {
        try
        {
            var ci = CultureInfo.GetCultureInfo(code);
            return ci.NativeName;
        }
        catch
        {
            return code;
        }
    }

    /// <summary>
    /// Applies a UI culture code (empty = operating system language). Invalid codes are ignored.
    /// </summary>
    /// <param name="code">Culture name/catalog code or empty for the OS UI language.</param>
    /// <param name="systemCultureOverride">Optional OS UI culture (used by hosts/tests); defaults to <see cref="CultureInfo.InstalledUICulture"/>.</param>
    public static bool Apply(string? code, CultureInfo? systemCultureOverride = null)
    {
        EnsureLoaded();
        code = (code ?? "").Trim();
        if (code.Length == 0)
        {
            _currentCode = "";
            var system = systemCultureOverride ?? ResolveSystemUICulture();
            var resolved = ResolveCatalogCode(system.Name) ?? ResolveCatalogCode(system.TwoLetterISOLanguageName) ?? "en";
            _resolvedCatalogCode = resolved;
            Thread.CurrentThread.CurrentUICulture = system;
            CultureInfo.DefaultThreadCurrentUICulture = system;
            Changed?.Invoke(null, EventArgs.Empty);
            return true;
        }
        var resolvedCode = ResolveCatalogCode(code);
        if (resolvedCode is null)
            return false;
        try
        {
            var ci = CultureInfo.GetCultureInfo(code);
            _currentCode = resolvedCode;
            _resolvedCatalogCode = resolvedCode;
            Thread.CurrentThread.CurrentUICulture = ci;
            CultureInfo.DefaultThreadCurrentUICulture = ci;
            Changed?.Invoke(null, EventArgs.Empty);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static CultureInfo ResolveSystemUICulture()
    {
        try
        {
            if (!string.IsNullOrEmpty(CultureInfo.InstalledUICulture.Name))
                return CultureInfo.InstalledUICulture;
        }
        catch
        {
            // fall through to the thread/default UI culture
        }
        try
        {
            if (!string.IsNullOrEmpty(CultureInfo.CurrentUICulture.Name))
                return CultureInfo.CurrentUICulture;
            if (CultureInfo.DefaultThreadCurrentUICulture is { } defaultCulture && !string.IsNullOrEmpty(defaultCulture.Name))
                return defaultCulture;
        }
        catch
        {
            // fall through to invariant
        }
        return CultureInfo.InvariantCulture;
    }

    /// <summary>Resolves a culture name (e.g. <c>de-DE</c>, <c>zh-Hans-CN</c>) to an available catalog code.</summary>
    public static string? ResolveCatalogCode(string? code)
    {
        EnsureLoaded();
        if (string.IsNullOrWhiteSpace(code))
            return null;
        var normalized = code.Trim().Replace('_', '-');
        var exact = Catalogs.Keys.FirstOrDefault(c => string.Equals(c, normalized, StringComparison.OrdinalIgnoreCase));
        if (exact is not null)
            return exact;
        try
        {
            var ci = CultureInfo.GetCultureInfo(normalized);
            for (var current = ci.Parent; current is not null && !string.IsNullOrEmpty(current.Name); current = current.Parent)
            {
                exact = Catalogs.Keys.FirstOrDefault(c => string.Equals(c, current.Name, StringComparison.OrdinalIgnoreCase));
                if (exact is not null)
                    return exact;
            }
        }
        catch
        {
            // Unknown culture names fall back to prefix matching below.
        }
        var shortName = normalized.Split('-')[0];
        var shortExact = Catalogs.Keys.FirstOrDefault(c => string.Equals(c, shortName, StringComparison.OrdinalIgnoreCase));
        if (shortExact is not null)
            return shortExact;
        return Catalogs.Keys
            .OrderBy(c => c, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault(c => c.StartsWith(shortName + "-", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Returns the localized string for <paramref name="key"/> or the supplied fallback.</summary>
    public static string GetString(string key, string? fallback = null)
    {
        EnsureLoaded();
        var catalogCode = _resolvedCatalogCode;
        if (!string.IsNullOrEmpty(catalogCode) &&
            Catalogs.TryGetValue(catalogCode, out var catalog) &&
            catalog.TryGetValue(key, out var value) && value.Length > 0)
            return value;
        if (!IsEnglish(catalogCode))
        {
            var resolved = ResolveCatalogCode(catalogCode);
            if (!string.IsNullOrEmpty(resolved) && !IsEnglish(resolved) &&
                Catalogs.TryGetValue(resolved, out catalog) &&
                catalog.TryGetValue(key, out value) && value.Length > 0)
                return value;
        }
        if (Catalogs.TryGetValue("en", out var english) && english.TryGetValue(key, out var enValue) && enValue.Length > 0)
            return enValue;
        return fallback ?? key;
    }

    public static bool HasKey(string key)
    {
        EnsureLoaded();
        return Catalogs.TryGetValue("en", out var english) && english.ContainsKey(key);
    }

    public static int KeyCount => Catalogs.TryGetValue("en", out var en) ? en.Count : 0;

    /// <summary>Returns the English source catalog (used to map English strings to baseline keys).</summary>
    public static IReadOnlyDictionary<string, string> GetEnglishCatalog()
    {
        EnsureLoaded();
        return Catalogs.TryGetValue("en", out var en)
            ? new Dictionary<string, string>(en, StringComparer.Ordinal)
            : new Dictionary<string, string>(StringComparer.Ordinal);
    }

    private static void EnsureLoaded()
    {
        if (_loaded)
            return;
        lock (Sync)
        {
            if (_loaded)
                return;
            var assembly = typeof(CultureService).Assembly;
            foreach (var resourceName in assembly.GetManifestResourceNames())
            {
                var normalized = resourceName.Replace('\\', '/');
                if (!normalized.StartsWith(ResourcePrefix, StringComparison.OrdinalIgnoreCase) ||
                    !normalized.EndsWith(".xml", StringComparison.OrdinalIgnoreCase))
                    continue;
                var stem = normalized.Substring(ResourcePrefix.Length, normalized.Length - ResourcePrefix.Length - ".xml".Length);
                var code = stem.StartsWith(".", StringComparison.Ordinal) ? stem[1..] : "en";
                try
                {
                    using var stream = assembly.GetManifestResourceStream(resourceName);
                    if (stream is null)
                        continue;
                    var doc = XDocument.Load(stream);
                    var map = new Dictionary<string, string>(StringComparer.Ordinal);
                    foreach (var data in doc.Root?.Elements("data") ?? Enumerable.Empty<XElement>())
                    {
                        var name = data.Attribute("name")?.Value;
                        if (string.IsNullOrEmpty(name))
                            continue;
                        var value = data.Element("value")?.Value ?? "";
                        map[name] = value;
                    }
                    Catalogs[code] = map;
                }
                catch
                {
                    // Skip malformed embedded resource files.
                }
            }
            // Also scan optional external locales/ directories next to the app and in the profile.
            var baseDir = AppContext.BaseDirectory;
            foreach (var dir in new[] { Path.Combine(baseDir, "locales"), Path.Combine(baseDir, "Locales") })
                LoadExternalLocales(dir);
            _loaded = true;
        }
    }

    private static void LoadExternalLocales(string dir)
    {
        try
        {
            if (!Directory.Exists(dir))
                return;
            foreach (var file in Directory.EnumerateFiles(dir, "*.resx"))
            {
                var fileName = Path.GetFileNameWithoutExtension(file);
                var code = fileName.StartsWith("dnSpy.Resources.", StringComparison.OrdinalIgnoreCase)
                    ? fileName["dnSpy.Resources.".Length..]
                    : "en";
                if (Catalogs.ContainsKey(code))
                    continue;
                var doc = XDocument.Load(file);
                var map = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var data in doc.Root?.Elements("data") ?? Enumerable.Empty<XElement>())
                {
                    var name = data.Attribute("name")?.Value;
                    if (!string.IsNullOrEmpty(name))
                        map[name] = data.Element("value")?.Value ?? "";
                }
                Catalogs[code] = map;
            }
        }
        catch
        {
            // external locales are optional
        }
    }
}
