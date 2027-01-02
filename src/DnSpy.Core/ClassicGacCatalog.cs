using System.Reflection;
using System.Text.RegularExpressions;
using dnlib.DotNet;

namespace DnSpy.Core;

/// <summary>One assembly found in a classic .NET Framework or Mono GAC directory.</summary>
public sealed record ClassicGacEntry(string Name, string Version, string Culture, string PublicKeyToken, string Path);

/// <summary>
/// Cross-platform lookup for classic .NET Framework (%WINDIR%\assembly and Microsoft.NET\assembly)
/// and Mono (gac/<name>/<version>__<pkt>) GAC layouts. DNSPY_CLASSIC_GAC_DIR can add a synthetic root.
/// </summary>
public static class ClassicGacCatalog
{
    private static readonly Regex Gac4Regex = new(@"^v[^_]+_([^_]+)_([^_]*)_([a-fA-F0-9]{16})$", RegexOptions.Compiled);
    private static readonly Regex Gac2Regex = new(@"^([^_]+)_([^_]*)_([a-fA-F0-9]{16})$", RegexOptions.Compiled);
    private static readonly string[] GacSubDirs = { "GAC_64", "GAC_32", "GAC_MSIL", "GAC" };

    public static IReadOnlyList<string> GetRoots()
    {
        var roots = new List<string>();
        void Add(string? path)
        {
            if (string.IsNullOrWhiteSpace(path))
                return;
            try
            {
                var full = Path.GetFullPath(path);
                if (Directory.Exists(full) && !roots.Contains(full, StringComparer.OrdinalIgnoreCase))
                    roots.Add(full);
            }
            catch { }
        }
        // Fixture/override root takes precedence over system roots so tests and user overrides
        // are deterministic on machines that also have a system Mono/Windows GAC.
        var fixture = Environment.GetEnvironmentVariable("DNSPY_CLASSIC_GAC_DIR");
        if (!string.IsNullOrWhiteSpace(fixture))
            Add(fixture);
        // WINDIR is honored on every OS so a classic .NET Framework GAC tree can be supplied
        // explicitly (and tested) even when the host is not Windows.
        var windir = Environment.GetEnvironmentVariable("WINDIR");
        if (string.IsNullOrWhiteSpace(windir) && OperatingSystem.IsWindows())
            windir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        if (!string.IsNullOrWhiteSpace(windir))
        {
            Add(Path.Combine(windir, "assembly"));
            Add(Path.Combine(windir, "Microsoft.NET", "assembly"));
        }
        var monoPrefix = Environment.GetEnvironmentVariable("MONO_GAC_PREFIX");
        if (!string.IsNullOrWhiteSpace(monoPrefix))
        {
            foreach (var prefix in monoPrefix.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                var trimmed = prefix.Trim();
                if (trimmed.Length == 0)
                    continue;
                Add(Path.Combine(trimmed, "lib", "mono", "gac"));
                Add(Path.Combine(trimmed, "lib", "mono"));
            }
        }
        Add("/usr/lib/mono/gac");
        Add("/usr/lib/mono");
        var monoPath = Environment.GetEnvironmentVariable("MONO_PATH");
        if (!string.IsNullOrWhiteSpace(monoPath))
        {
            foreach (var dir in monoPath.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
                Add(dir.Trim());
        }
        return roots;
    }

    public static IEnumerable<ClassicGacEntry> Enumerate() => Enumerate(GetRoots());

    public static IEnumerable<ClassicGacEntry> Enumerate(IEnumerable<string> extraRoots, bool includeSystemRoots = true)
    {
        var roots = new List<string>();
        foreach (var extra in extraRoots)
        {
            if (string.IsNullOrWhiteSpace(extra))
                continue;
            try
            {
                var full = Path.GetFullPath(extra);
                if (Directory.Exists(full) && !roots.Contains(full, StringComparer.OrdinalIgnoreCase))
                    roots.Add(full);
            }
            catch { }
        }
        if (includeSystemRoots)
        {
            foreach (var root in GetRoots())
                if (!roots.Contains(root, StringComparer.OrdinalIgnoreCase))
                    roots.Add(root);
        }
        var yieldedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in roots)
        {
            foreach (var subDir in GetGacSubDirectories(root))
            {
                foreach (var entry in EnumerateUnder(subDir))
                {
                    if (yieldedPaths.Add(entry.Path))
                        yield return entry;
                }
            }
            foreach (var entry in EnumerateUnder(root))
            {
                if (yieldedPaths.Add(entry.Path))
                    yield return entry;
            }
        }
    }

    private static IEnumerable<string> GetGacSubDirectories(string root)
    {
        IEnumerable<string> dirs;
        try { dirs = Directory.EnumerateDirectories(root); }
        catch { yield break; }
        foreach (var dir in dirs.OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
        {
            var name = Path.GetFileName(dir);
            if (string.Equals(name, "gac", StringComparison.OrdinalIgnoreCase) ||
                GacSubDirs.Any(s => string.Equals(name, s, StringComparison.OrdinalIgnoreCase)))
                yield return dir;
        }
    }

    private static IEnumerable<ClassicGacEntry> EnumerateUnder(string assemblyRoot)
    {
        IEnumerable<string> asmDirs;
        try { asmDirs = Directory.EnumerateDirectories(assemblyRoot); } catch { yield break; }
        foreach (var asmDir in asmDirs.OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
        {
            var asmName = Path.GetFileName(asmDir);
            if (GacSubDirs.Any(s => string.Equals(asmName, s, StringComparison.OrdinalIgnoreCase)) ||
                string.Equals(asmName, "gac", StringComparison.OrdinalIgnoreCase))
                continue;
            IEnumerable<string> versionDirs;
            try { versionDirs = Directory.EnumerateDirectories(asmDir); } catch { continue; }
            foreach (var versionDir in versionDirs.OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
            {
                var dirName = Path.GetFileName(versionDir);
                var match = Gac4Regex.Match(dirName);
                if (!match.Success)
                    match = Gac2Regex.Match(dirName);
                if (!match.Success)
                    continue;
                var version = match.Groups[1].Value;
                var culture = match.Groups[2].Value;
                var pkt = match.Groups[3].Value.ToLowerInvariant();
                var dll = Path.Combine(versionDir, asmName + ".dll");
                var exe = Path.Combine(versionDir, asmName + ".exe");
                var file = File.Exists(dll) ? dll : (File.Exists(exe) ? exe : null);
                if (file is null)
                    continue;
                yield return new ClassicGacEntry(asmName, version, culture, pkt, Path.GetFullPath(file));
            }
        }
    }

    private sealed record AssemblySpec(string Name, string? Version, string? Culture, string? PublicKeyToken);

    private static AssemblySpec ParseSpec(string spec)
    {
        var parts = spec.Split(',', StringSplitOptions.TrimEntries);
        var name = parts.Length > 0 ? parts[0] : "";
        string? version = null;
        string? culture = null;
        string? pkt = null;
        foreach (var part in parts.Skip(1))
        {
            var eq = part.IndexOf('=');
            if (eq <= 0)
                continue;
            var key = part[..eq].Trim();
            var value = part[(eq + 1)..].Trim();
            if (key.Equals("Version", StringComparison.OrdinalIgnoreCase))
                version = value;
            else if (key.Equals("Culture", StringComparison.OrdinalIgnoreCase))
                culture = value.Equals("neutral", StringComparison.OrdinalIgnoreCase) ? "" : value;
            else if (key.Equals("PublicKeyToken", StringComparison.OrdinalIgnoreCase))
                pkt = value.Equals("null", StringComparison.OrdinalIgnoreCase) ? "" : value.ToLowerInvariant();
        }
        if (name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            name = Path.GetFileNameWithoutExtension(name);
        return new AssemblySpec(name, version, culture, pkt);
    }

    /// <summary>Finds a classic GAC assembly by simple or full display name; prefers an exact version match.</summary>
    public static string? FindInGac(string assemblySpec) => FindInGac(assemblySpec, Array.Empty<string>());

    /// <summary>
    /// Finds a classic GAC assembly. Full display names match version, culture and public key token;
    /// simple names pick the highest version. When <paramref name="exactVersion"/> is true a requested
    /// version must exist (used for assembly references); otherwise partial names fall back to the
    /// closest same-major/highest version, matching dnSpy.Console's FindExactMatch=false behavior.
    /// </summary>
    public static string? FindInGac(string assemblySpec, IEnumerable<string> extraRoots, bool includeSystemRoots = true, bool exactVersion = false)
    {
        if (string.IsNullOrWhiteSpace(assemblySpec))
            return null;
        var spec = ParseSpec(assemblySpec.Trim());
        if (spec.Name.Length == 0)
            return null;
        var matches = new List<ClassicGacEntry>();
        foreach (var entry in Enumerate(extraRoots, includeSystemRoots))
        {
            if (!string.Equals(entry.Name, spec.Name, StringComparison.OrdinalIgnoreCase))
                continue;
            if (spec.PublicKeyToken is not null && !string.Equals(entry.PublicKeyToken, spec.PublicKeyToken, StringComparison.OrdinalIgnoreCase))
                continue;
            if (spec.Culture is not null && !string.Equals(entry.Culture, spec.Culture, StringComparison.OrdinalIgnoreCase))
                continue;
            matches.Add(entry);
        }
        if (matches.Count > 0)
        {
            if (!string.IsNullOrEmpty(spec.Version))
            {
                var exact = matches.Where(m => string.Equals(m.Version, spec.Version, StringComparison.OrdinalIgnoreCase)).ToList();
                if (exact.Count > 0)
                    return Order(exact).First().Path;
                if (Version.TryParse(spec.Version, out var requested))
                {
                    var sameMajor = matches.Where(m => Version.TryParse(m.Version, out var v) && v.Major == requested.Major).ToList();
                    if (sameMajor.Count > 0)
                        return Order(sameMajor).First().Path;
                    // Baseline .NET Framework redirect maps 2.0-3.5 framework references to the
                    // available 4.x GAC when no v2 GAC exists.
                    if (requested.Major < 4)
                    {
                        var newer = matches.Where(m => Version.TryParse(m.Version, out var v) && v.Major >= 4).ToList();
                        if (newer.Count > 0)
                            return Order(newer).First().Path;
                    }
                }
                if (exactVersion)
                {
                    // Exact version requested but only other versions exist in the GAC layout; also allow
                    // flat Mono/runtime directories that actually contain the requested version.
                    return FindInFlatDirectories(spec, extraRoots, includeSystemRoots);
                }
            }
            else
            {
                return Order(matches).First().Path;
            }
            // Partial-name fallback only for simple names (no version); a versioned request that did
            // not match must not bind an unrelated older/newer major assembly.
            if (!string.IsNullOrEmpty(spec.Version))
                return FindInFlatDirectories(spec, extraRoots, includeSystemRoots);
        }
        // Mono also keeps flat reference/runtime assembly directories (for example
        // /usr/lib/mono/4.5/mscorlib.dll) next to the GAC; baseline's OtherGacPaths search
        // checks them after the versioned GAC layout.
        return FindInFlatDirectories(spec, extraRoots, includeSystemRoots);
    }

    private static string? FindInFlatDirectories(AssemblySpec spec, IEnumerable<string> extraRoots, bool includeSystemRoots)
    {
        var candidateDirs = new List<string>();
        foreach (var extra in extraRoots)
            if (!string.IsNullOrWhiteSpace(extra))
                candidateDirs.Add(extra);
        if (includeSystemRoots)
        {
            foreach (var root in GetRoots())
            {
                candidateDirs.Add(root);
                foreach (var ver in new[] { "4.5", "4.5Facades", "4.5-api", "4.5-api/Facades", "4.0", "4.0-api", "3.5", "3.5-api", "3.0", "3.0-api", "2.0", "2.0-api", "1.1", "1.0" })
                    candidateDirs.Add(Path.Combine(root, ver.Replace('/', Path.DirectorySeparatorChar)));
            }
        }
        var runtimeDir = Path.GetDirectoryName(typeof(object).Assembly.Location);
        foreach (var dir in candidateDirs)
        {
            string fullDir;
            try { fullDir = Path.GetFullPath(dir); }
            catch { continue; }
            if (!Directory.Exists(fullDir))
                continue;
            if (!string.IsNullOrEmpty(runtimeDir) &&
                string.Equals(fullDir, Path.GetFullPath(runtimeDir), StringComparison.OrdinalIgnoreCase))
                continue;
            // Skip .NET Core runtime/application directories containing the mscorlib/netstandard
            // facades: resolving classic .NET Framework references must not bind those facades.
            if (File.Exists(Path.Combine(fullDir, "System.Private.CoreLib.dll")) ||
                (File.Exists(Path.Combine(fullDir, "System.Runtime.dll")) && File.Exists(Path.Combine(fullDir, "netstandard.dll"))))
                continue;
            foreach (var ext in new[] { ".dll", ".exe" })
            {
                try
                {
                    var candidate = Path.Combine(fullDir, spec.Name + ext);
                    if (!File.Exists(candidate))
                        continue;
                    AssemblyName name;
                    try { name = AssemblyName.GetAssemblyName(candidate); }
                    catch { continue; }
                    if (!string.Equals(name.Name, spec.Name, StringComparison.OrdinalIgnoreCase))
                        continue;
                    if (!string.IsNullOrEmpty(spec.Version))
                    {
                        if (name.Version is null || !Version.TryParse(spec.Version, out var requestedVersion))
                            continue;
                        var actual = name.Version;
                        var matchesRequested = actual.Major == requestedVersion.Major && actual.Minor == requestedVersion.Minor &&
                            actual.Build == requestedVersion.Build && actual.Revision == requestedVersion.Revision;
                        var frameworkRedirect = requestedVersion.Major < 4 && actual.Major >= 4;
                        if (!matchesRequested && !frameworkRedirect)
                            continue;
                    }
                    if (spec.Culture is not null &&
                        !string.Equals(NormalizeCulture(name.CultureName), spec.Culture, StringComparison.OrdinalIgnoreCase))
                        continue;
                    if (spec.PublicKeyToken is not null)
                    {
                        var tokenBytes = name.GetPublicKeyToken();
                        var token = tokenBytes is { Length: > 0 } ? Convert.ToHexString(tokenBytes).ToLowerInvariant() : "";
                        if (!string.Equals(token, spec.PublicKeyToken, StringComparison.OrdinalIgnoreCase))
                            continue;
                    }
                    return Path.GetFullPath(candidate);
                }
                catch { }
            }
        }
        return null;
    }

    private static string NormalizeCulture(string? culture)
    {
        if (string.IsNullOrWhiteSpace(culture) || culture.Equals("neutral", StringComparison.OrdinalIgnoreCase))
            return "";
        return culture;
    }

    private static IEnumerable<ClassicGacEntry> Order(IEnumerable<ClassicGacEntry> entries) =>
        entries.OrderByDescending(e => Version.TryParse(e.Version, out var v) ? v : new Version(0, 0))
            .ThenBy(e => e.Path, StringComparer.OrdinalIgnoreCase);

    public static string? FindInGac(IAssembly assembly, bool exactVersion = false)
    {
        if (assembly?.Name is null)
            return null;
        var pkt = PublicKeyBase.ToPublicKeyToken(assembly.PublicKeyOrToken);
        var pktString = pkt is null ? "" : pkt.ToString();
        var culture = UTF8String.ToSystemStringOrEmpty(assembly.Culture);
        var spec = $"{UTF8String.ToSystemStringOrEmpty(assembly.Name)}, Version={assembly.Version}, Culture={(culture.Length == 0 ? "neutral" : culture)}, PublicKeyToken={(pktString.Length == 0 ? "null" : pktString)}";
        return FindInGac(spec, Array.Empty<string>(), includeSystemRoots: true, exactVersion: exactVersion && assembly.Version is not null);
    }
}
