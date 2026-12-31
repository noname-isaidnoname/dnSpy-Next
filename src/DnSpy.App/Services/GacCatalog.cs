using System.Diagnostics;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace DnSpy.App.Services;

public enum GacAssemblySource
{
    Runtime,
    SharedFramework,
    ClassicGac,
    ReferenceAssembly,
    FileList,
}

/// <summary>One assembly discovered from runtime/TPA, shared frameworks, classic GAC, reference assemblies or FileLists.</summary>
public sealed class GacCatalogEntry
{
    public string Name { get; init; } = "";
    public string Version { get; init; } = "";
    public string Culture { get; init; } = "";
    public string PublicKeyToken { get; init; } = "";
    public string Path { get; init; } = "";
    public GacAssemblySource Source { get; init; }
    public string Company { get; init; } = "";
    public string FileVersion { get; init; } = "";

    public string DisplayName => string.IsNullOrEmpty(Version) ? Name : $"{Name} ({Version})";
    public string SourceLabel => Source switch
    {
        GacAssemblySource.ClassicGac => Localization.T("GAC (.NET Framework)"),
        GacAssemblySource.SharedFramework => Localization.T("Shared framework"),
        GacAssemblySource.ReferenceAssembly => Localization.T("Reference assembly"),
        GacAssemblySource.FileList => Localization.T("File list"),
        _ => Localization.T("Runtime"),
    };
}

/// <summary>
/// Port of the baseline GacInfo implementation plus the old FileLists/default document list
/// scanner. Classic .NET Framework GAC roots are scanned on Windows (and Mono's GAC when present);
/// runtime/TPA/shared-framework assemblies are scanned on every platform.
/// </summary>
public static class GacCatalog
{
    private static readonly Regex Gac2Regex = new(@"^([^_]+)_([^_]*)_([a-fA-F0-9]{16})$", RegexOptions.Compiled);
    private static readonly Regex Gac4Regex = new(@"^v[^_]+_([^_]+)_([^_]*)_([a-fA-F0-9]{16})$", RegexOptions.Compiled);
    private static readonly Regex MonoGacRegex = new(@"^([^_]+)(?:_([^_]*))?__([a-fA-F0-9]{16})$", RegexOptions.Compiled);
    private static readonly string[] GacSubDirs64 = { "GAC_MSIL", "GAC_64", "GAC_32", "GAC" };
    private static readonly string[] GacSubDirs32 = { "GAC_MSIL", "GAC_32", "GAC_64", "GAC" };
    private static readonly string[] GacSubDirsV2 = { "GAC_MSIL", "GAC_32", "GAC_64", "GAC" };

    /// <summary>Returns the directory roots of classic .NET Framework/Mono GACs (e.g. %WINDIR%\assembly).</summary>
    public static IReadOnlyList<string> GetClassicGacRoots()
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

        if (OperatingSystem.IsWindows())
        {
            var windir = Environment.GetEnvironmentVariable("WINDIR");
            if (string.IsNullOrWhiteSpace(windir))
                windir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            if (!string.IsNullOrWhiteSpace(windir))
            {
                Add(Path.Combine(windir, "assembly"));
                Add(Path.Combine(windir, "Microsoft.NET", "assembly"));
            }
        }
        // Mono GAC roots (also allows tests/imports to point at a fixture via MONO_GAC_PREFIX).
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
        // Test/override hook for a synthetic classic GAC tree on any platform.
        var fixture = Environment.GetEnvironmentVariable("DNSPY_CLASSIC_GAC_DIR");
        if (!string.IsNullOrWhiteSpace(fixture))
            Add(fixture);
        return roots;
    }

    public static IReadOnlyList<string> GetGacSubDirectories()
    {
        var list = new List<string>(GacSubDirs64);
        foreach (var sub in GacSubDirsV2)
            if (!list.Contains(sub, StringComparer.OrdinalIgnoreCase))
                list.Add(sub);
        return list;
    }

    /// <summary>Scans TPA/runtime, shared frameworks, classic GAC and FileLists/reference assemblies.</summary>
    public static IReadOnlyList<GacCatalogEntry> GetAssemblies(bool includeRuntime = true, bool includeClassicGac = true, bool includeFileLists = true)
    {
        var byPath = new Dictionary<string, GacCatalogEntry>(StringComparer.OrdinalIgnoreCase);
        void AddPath(string? path, GacAssemblySource source, string? fallbackName = null, string? fallbackVersion = null, string? fallbackCulture = null, string? fallbackPublicKeyToken = null)
        {
            if (string.IsNullOrWhiteSpace(path))
                return;
            try
            {
                var full = Path.GetFullPath(path);
                if (!File.Exists(full) || byPath.ContainsKey(full))
                    return;
                var entry = CreateEntry(full, source, fallbackName, fallbackVersion, fallbackCulture, fallbackPublicKeyToken);
                if (entry is null)
                    return;
                byPath[full] = entry;
            }
            catch { }
        }

        if (includeRuntime)
        {
            if (AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") is string tpa && tpa.Length > 0)
            {
                foreach (var path in tpa.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
                    AddPath(path, GacAssemblySource.Runtime);
            }
            try
            {
                foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
                {
                    var location = assembly.Location;
                    if (!string.IsNullOrEmpty(location))
                        AddPath(location, GacAssemblySource.Runtime);
                }
            }
            catch { }
            foreach (var dir in GetSharedFrameworkDirectories())
            {
                try
                {
                    foreach (var dll in Directory.EnumerateFiles(dir, "*.dll", SearchOption.TopDirectoryOnly))
                        AddPath(dll, GacAssemblySource.SharedFramework);
                }
                catch { }
            }
        }

        if (includeClassicGac)
        {
            foreach (var entry in EnumerateClassicGacAssemblies())
                AddPath(entry.Path, GacAssemblySource.ClassicGac, entry.Name, entry.Version, entry.Culture, entry.PublicKeyToken);
        }

        if (includeFileLists)
        {
            foreach (var referenceDir in GetReferenceAssemblyDirectories())
            {
                foreach (var file in EnumerateRedistListFiles(referenceDir))
                {
                    foreach (var resolved in ResolveFileList(file, GacAssemblySource.ReferenceAssembly))
                        AddPath(resolved, GacAssemblySource.ReferenceAssembly);
                }
            }
            foreach (var list in GetUserFileListFiles())
            {
                foreach (var resolved in ResolveFileList(list, GacAssemblySource.FileList))
                    AddPath(resolved, GacAssemblySource.FileList);
            }
            foreach (var winmd in GetWinmdDirectories())
            {
                try
                {
                    foreach (var file in Directory.EnumerateFiles(winmd, "*.winmd", SearchOption.TopDirectoryOnly))
                        AddPath(file, GacAssemblySource.ReferenceAssembly);
                }
                catch { }
            }
        }

        return byPath.Values
            .OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(e => e.Version, StringComparer.OrdinalIgnoreCase)
            .ThenBy(e => e.Path, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static GacCatalogEntry? CreateEntry(string path, GacAssemblySource source, string? fallbackName, string? fallbackVersion, string? fallbackCulture = null, string? fallbackPublicKeyToken = null)
    {
        var name = fallbackName ?? Path.GetFileNameWithoutExtension(path);
        var version = fallbackVersion ?? "";
        var culture = fallbackCulture ?? "";
        var publicKeyToken = fallbackPublicKeyToken?.ToLowerInvariant() ?? "";
        var company = "";
        var fileVersion = "";
        try
        {
            var asmName = AssemblyName.GetAssemblyName(path);
            if (!string.IsNullOrWhiteSpace(fallbackName))
                name = fallbackName!;
            else if (!string.IsNullOrWhiteSpace(asmName.Name))
                name = asmName.Name!;
            if (source == GacAssemblySource.ClassicGac && !string.IsNullOrWhiteSpace(fallbackVersion))
                version = fallbackVersion!;
            else if (asmName.Version is not null)
                version = asmName.Version.ToString();
            culture = !string.IsNullOrWhiteSpace(fallbackCulture) ? fallbackCulture! : (asmName.CultureName ?? "");
            if (source == GacAssemblySource.ClassicGac && !string.IsNullOrWhiteSpace(fallbackPublicKeyToken))
                publicKeyToken = fallbackPublicKeyToken!.ToLowerInvariant();
            else
            {
                var pkt = asmName.GetPublicKeyToken();
                if (pkt is { Length: > 0 })
                    publicKeyToken = Convert.ToHexString(pkt).ToLowerInvariant();
            }
        }
        catch
        {
            // Not a managed assembly (e.g. native DLL): keep filename-based entries out of the list
            // unless the classic GAC directory layout supplied the assembly identity.
            if (fallbackName is null)
                return null;
        }
        try
        {
            var fvi = FileVersionInfo.GetVersionInfo(path);
            fileVersion = fvi.FileVersion ?? "";
            company = fvi.CompanyName ?? "";
        }
        catch { }
        return new GacCatalogEntry
        {
            Name = name,
            Version = version,
            Culture = culture,
            PublicKeyToken = publicKeyToken,
            Path = path,
            Source = source,
            Company = string.IsNullOrWhiteSpace(company) && !string.IsNullOrWhiteSpace(publicKeyToken)
                ? string.Format(Localization.T("Public key token {0}"), publicKeyToken)
                : company,
            FileVersion = fileVersion,
        };
    }

    private static IEnumerable<string> GetSharedFrameworkDirectories()
    {
        var roots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void AddRoot(string? path)
        {
            if (string.IsNullOrWhiteSpace(path))
                return;
            try
            {
                var full = Path.GetFullPath(path);
                if (Directory.Exists(full))
                    roots.Add(full);
            }
            catch { }
        }
        try
        {
            var runtimeDir = Path.GetDirectoryName(typeof(object).Assembly.Location);
            if (!string.IsNullOrEmpty(runtimeDir))
            {
                var versionDir = Path.GetDirectoryName(runtimeDir);
                var frameworkDir = Path.GetDirectoryName(versionDir);
                var sharedRoot = Path.GetDirectoryName(frameworkDir);
                AddRoot(sharedRoot);
            }
        }
        catch { }
        AddRoot(Path.Combine(Environment.GetEnvironmentVariable("DOTNET_ROOT") ?? "", "shared"));
        try
        {
            var processPath = Environment.ProcessPath;
            if (!string.IsNullOrEmpty(processPath))
            {
                var root = Path.GetDirectoryName(processPath);
                if (!string.IsNullOrEmpty(root))
                    AddRoot(Path.Combine(root, "shared"));
            }
        }
        catch { }
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in roots)
        {
            IEnumerable<string> frameworks;
            try { frameworks = Directory.EnumerateDirectories(root); } catch { continue; }
            foreach (var framework in frameworks.OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
            {
                IEnumerable<string> versions;
                try { versions = Directory.EnumerateDirectories(framework); } catch { continue; }
                foreach (var version in versions.OrderByDescending(d => d, StringComparer.OrdinalIgnoreCase))
                {
                    if (seen.Add(version))
                        yield return version;
                }
            }
        }
    }

    private static IEnumerable<GacCatalogEntry> EnumerateClassicGacAssemblies()
    {
        foreach (var root in GetClassicGacRoots())
        {
            foreach (var sub in GacSubDirs64)
            {
                var subDir = Path.Combine(root, sub);
                if (!Directory.Exists(subDir))
                    continue;
                foreach (var entry in EnumerateGacAssembliesIn(subDir, useMonoVersionRegex: false))
                    yield return entry;
            }
            // Real Mono GAC layout: <root>/<AssemblyName>/<version>__<publicKeyToken>/<Assembly>.dll.
            // GetClassicGacRoots adds both <prefix>/lib/mono/gac and <prefix>/lib/mono; non-GAC
            // directories underneath those roots don't match the version-directory pattern.
            foreach (var entry in EnumerateGacAssembliesIn(root, useMonoVersionRegex: true))
                yield return entry;
        }
    }

    private static IEnumerable<GacCatalogEntry> EnumerateGacAssembliesIn(string assemblyRoot, bool useMonoVersionRegex)
    {
        IEnumerable<string> asmDirs;
        try { asmDirs = Directory.EnumerateDirectories(assemblyRoot); } catch { yield break; }
        foreach (var asmDir in asmDirs.OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
        {
            var asmName = Path.GetFileName(asmDir);
            if (string.Equals(asmName, "gac", StringComparison.OrdinalIgnoreCase) ||
                GacSubDirs64.Any(s => string.Equals(asmName, s, StringComparison.OrdinalIgnoreCase)))
                continue;
            IEnumerable<string> versionDirs;
            try { versionDirs = Directory.EnumerateDirectories(asmDir); } catch { continue; }
            foreach (var versionDir in versionDirs.OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
            {
                var dirName = Path.GetFileName(versionDir);
                string version;
                string culture;
                string pkt;
                if (useMonoVersionRegex)
                {
                    var match = MonoGacRegex.Match(dirName);
                    if (!match.Success)
                        continue;
                    version = match.Groups[1].Value;
                    culture = match.Groups[2].Success ? match.Groups[2].Value : "";
                    pkt = match.Groups[3].Value;
                }
                else
                {
                    var match = Gac4Regex.Match(dirName);
                    if (!match.Success)
                        match = Gac2Regex.Match(dirName);
                    if (!match.Success)
                        continue;
                    version = match.Groups[1].Value;
                    culture = match.Groups[2].Value;
                    pkt = match.Groups[3].Value;
                }
                var dll = Path.Combine(versionDir, asmName + ".dll");
                var exe = Path.Combine(versionDir, asmName + ".exe");
                var file = File.Exists(dll) ? dll : (File.Exists(exe) ? exe : null);
                if (file is null)
                    continue;
                yield return new GacCatalogEntry
                {
                    Name = asmName,
                    Version = version,
                    Culture = culture,
                    PublicKeyToken = pkt.ToLowerInvariant(),
                    Path = file,
                    Source = GacAssemblySource.ClassicGac,
                };
            }
        }
    }

    /// <summary>Finds a classic GAC assembly by simple name or full assembly display name.</summary>
    public static string? FindInClassicGac(string assemblyFullName)
    {
        if (string.IsNullOrWhiteSpace(assemblyFullName))
            return null;
        string simpleName;
        string? version = null;
        string? pkt = null;
        try
        {
            var asmName = new AssemblyName(assemblyFullName);
            simpleName = asmName.Name ?? "";
            version = asmName.Version?.ToString();
            var token = asmName.GetPublicKeyToken();
            if (token is { Length: > 0 })
                pkt = Convert.ToHexString(token).ToLowerInvariant();
        }
        catch
        {
            simpleName = assemblyFullName.Split(',', 2)[0].Trim();
            if (simpleName.Length == 0)
                return null;
        }
        foreach (var entry in EnumerateClassicGacAssemblies())
        {
            if (!string.Equals(entry.Name, simpleName, StringComparison.OrdinalIgnoreCase))
                continue;
            if (!string.IsNullOrEmpty(version) && !string.Equals(entry.Version, version, StringComparison.OrdinalIgnoreCase))
                continue;
            if (!string.IsNullOrEmpty(pkt) && !string.Equals(entry.PublicKeyToken, pkt, StringComparison.OrdinalIgnoreCase))
                continue;
            return entry.Path;
        }
        return null;
    }

    public static IReadOnlyList<(string Name, IReadOnlyList<string> Files)> GetFileLists()
    {
        var result = new List<(string Name, IReadOnlyList<string> Files)>();
        var seenNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // Built-in runtime/TPA list (matches old DefaultDocumentListFinder's DotnetReferenceFileFinder).
        var runtimeFiles = GetAssemblies(includeRuntime: true, includeClassicGac: false, includeFileLists: false)
            .Where(e => e.Source is GacAssemblySource.Runtime or GacAssemblySource.SharedFramework)
            .Select(e => e.Path)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (runtimeFiles.Count > 0)
        {
            result.Add(("Default (Core / Runtime)", runtimeFiles));
            seenNames.Add("Default (Core / Runtime)");
        }

        // Shared framework groups (one list per framework version, like baseline).
        foreach (var dir in GetSharedFrameworkDirectories())
        {
            List<string> files;
            try
            {
                files = Directory.EnumerateFiles(dir, "*.dll", SearchOption.TopDirectoryOnly)
                    .Where(IsManagedAssembly)
                    .OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToList();
            }
            catch { continue; }
            if (files.Count == 0)
                continue;
            var versionDir = Path.GetFileName(dir);
            var frameworkDir = Path.GetDirectoryName(dir);
            var frameworkName = Path.GetFileName(frameworkDir ?? "");
            var name = $"{frameworkName} {versionDir}";
            if (seenNames.Add(name))
                result.Add((name, files));
        }

        // Classic GAC lists per root/version.
        var gacEntries = EnumerateClassicGacAssemblies().GroupBy(e => Path.GetDirectoryName(Path.GetDirectoryName(e.Path)) ?? "", StringComparer.OrdinalIgnoreCase);
        foreach (var group in gacEntries)
        {
            var files = group.Select(e => e.Path).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToList();
            if (files.Count == 0)
                continue;
            var rootName = Path.GetFileName(group.Key);
            var name = string.IsNullOrWhiteSpace(rootName) ? Localization.T("GAC (.NET Framework)") : string.Format(Localization.T("GAC {0} (.NET Framework)"), rootName);
            var unique = name;
            var i = 2;
            while (!seenNames.Add(unique))
                unique = $"{name} ({i++})";
            result.Add((unique, files));
        }

        // Reference assemblies / user FileLists directories.
        foreach (var dir in GetReferenceAssemblyDirectories())
        {
            foreach (var file in EnumerateRedistListFiles(dir))
            {
                var list = TryReadFileList(file, out var name, out var files);
                if (!list || files.Count == 0)
                    continue;
                var unique = string.IsNullOrWhiteSpace(name) ? Path.GetFileNameWithoutExtension(file) : name!;
                var baseName = unique;
                var n = 2;
                while (!seenNames.Add(unique))
                    unique = $"{baseName} ({n++})";
                result.Add((unique, files));
            }
        }
        foreach (var file in GetUserFileListFiles())
        {
            var list = TryReadFileList(file, out var name, out var files);
            if (!list || files.Count == 0)
                continue;
            var unique = string.IsNullOrWhiteSpace(name) ? Path.GetFileNameWithoutExtension(file) : name!;
            var baseName = unique;
            var n = 2;
            while (!seenNames.Add(unique))
                unique = $"{baseName} ({n++})";
            result.Add((unique, files));
        }

        return result;
    }

    public static IReadOnlyList<string> GetUserFileListFiles()
    {
        var files = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var dir in GetFileListDirectories())
        {
            if (!Directory.Exists(dir))
                continue;
            try
            {
                foreach (var file in Directory.EnumerateFiles(dir, "*.FileList.xml", SearchOption.TopDirectoryOnly)
                    .OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
                {
                    if (seen.Add(file))
                        files.Add(file);
                }
            }
            catch { }
        }
        return files;
    }

    private static IEnumerable<string> GetFileListDirectories()
    {
        var dirs = new List<string>();
        void Add(string? dir)
        {
            if (string.IsNullOrWhiteSpace(dir))
                return;
            try
            {
                var full = Path.GetFullPath(dir);
                if (!dirs.Contains(full, StringComparer.OrdinalIgnoreCase))
                    dirs.Add(full);
            }
            catch { }
        }
        Add(Path.Combine(AppContext.BaseDirectory, "FileLists"));
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        if (!string.IsNullOrWhiteSpace(appData))
            Add(Path.Combine(appData, "dnSpy", "FileLists"));
        var env = Environment.GetEnvironmentVariable("DNSPY_FILELISTS_DIRECTORY");
        if (!string.IsNullOrWhiteSpace(env))
            Add(env);
        return dirs;
    }

    private static IEnumerable<string> GetReferenceAssemblyDirectories()
    {
        if (!OperatingSystem.IsWindows())
            yield break;
        var roots = new List<string>();
        var pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        if (!string.IsNullOrWhiteSpace(pf86))
            roots.Add(Path.Combine(pf86, "Reference Assemblies", "Microsoft", "Framework"));
        var pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        if (!string.IsNullOrWhiteSpace(pf))
            roots.Add(Path.Combine(pf, "Reference Assemblies", "Microsoft", "Framework"));
        var windir = Environment.GetEnvironmentVariable("WINDIR") ?? Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        if (!string.IsNullOrWhiteSpace(windir))
        {
            roots.Add(Path.Combine(windir, "Microsoft.NET", "Framework", "v2.0.50727", "RedistList"));
            roots.Add(Path.Combine(windir, "Microsoft.NET", "Framework64", "v2.0.50727", "RedistList"));
        }
        foreach (var root in roots.Distinct(StringComparer.OrdinalIgnoreCase))
            if (Directory.Exists(root))
                yield return root;
    }

    private static IEnumerable<string> GetWinmdDirectories()
    {
        if (!OperatingSystem.IsWindows())
            yield break;
        var sys = Environment.SystemDirectory;
        if (!string.IsNullOrWhiteSpace(sys))
        {
            var winmd = Path.Combine(sys, "WinMetadata");
            if (Directory.Exists(winmd))
                yield return winmd;
        }
    }

    private static IEnumerable<string> EnumerateRedistListFiles(string root)
    {
        var files = new List<string>();
        try
        {
            var isRedist = string.Equals(Path.GetFileName(root), "RedistList", StringComparison.OrdinalIgnoreCase);
            if (isRedist)
            {
                var f = Path.Combine(root, "FrameworkList.xml");
                if (File.Exists(f))
                    files.Add(f);
            }
            else
            {
                foreach (var file in Directory.EnumerateFiles(root, "FrameworkList.xml", SearchOption.AllDirectories))
                    files.Add(file);
            }
        }
        catch { }
        return files.OrderBy(f => f, StringComparer.OrdinalIgnoreCase);
    }

    private static IEnumerable<string> ResolveFileList(string file, GacAssemblySource source)
    {
        return TryReadFileList(file, out _, out var resolved) ? resolved : Array.Empty<string>();
    }

    private static bool TryReadFileList(string filename, out string? name, out List<string> files)
    {
        name = null;
        files = new List<string>();
        try
        {
            var doc = XDocument.Load(filename, LoadOptions.None);
            var root = doc.Root;
            if (root is null || root.Name != "FileList")
                return false;
            name = (string?)root.Attribute("name") ?? (string?)root.Attribute("Name");
            if (string.IsNullOrWhiteSpace(name))
            {
                // FrameworkList.xml: derive a friendly name from the parent directory chain.
                var parent = Path.GetDirectoryName(Path.GetDirectoryName(filename));
                name = string.IsNullOrWhiteSpace(parent) ? Path.GetFileNameWithoutExtension(filename) : Path.GetFileName(parent);
            }
            var baseDir = Path.GetDirectoryName(Path.GetDirectoryName(filename));
            foreach (var file in root.Elements("File"))
            {
                var entryName = (string?)file.Attribute("name") ?? (string?)file.Attribute("AssemblyName");
                if (string.IsNullOrWhiteSpace(entryName))
                    continue;
                var type = ((string?)file.Attribute("type") ?? "gac").Trim();
                string? resolved = null;
                if (string.Equals(type, "file", StringComparison.OrdinalIgnoreCase))
                {
                    resolved = Path.IsPathRooted(entryName!) ? entryName : (baseDir is not null ? Path.Combine(baseDir, entryName!) : null);
                }
                else if (string.Equals(type, "refasm", StringComparison.OrdinalIgnoreCase))
                {
                    // "AssemblyFullName|path"
                    var parts = entryName!.Split('|', 2);
                    if (parts.Length == 2 && File.Exists(parts[1]))
                        resolved = parts[1];
                    else
                        resolved = FindInClassicGac(parts[0]) ?? FindNextTo(baseDir, parts[0]);
                }
                else if (string.Equals(type, "user-file", StringComparison.OrdinalIgnoreCase))
                {
                    resolved = Path.IsPathRooted(entryName!) ? entryName : (baseDir is not null ? Path.Combine(baseDir, entryName!) : null);
                }
                else // gac
                {
                    resolved = FindInClassicGac(entryName!) ?? FindNextTo(baseDir, entryName!);
                }
                if (!string.IsNullOrWhiteSpace(resolved) && File.Exists(resolved))
                {
                    var full = Path.GetFullPath(resolved);
                    if (!files.Contains(full, StringComparer.OrdinalIgnoreCase))
                        files.Add(full);
                }
            }
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static bool IsManagedAssembly(string path)
    {
        try
        {
            AssemblyName.GetAssemblyName(path);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static string? FindNextTo(string? dir, string assemblyName)
    {
        if (string.IsNullOrWhiteSpace(dir))
            return null;
        var simple = assemblyName.Split(',', 2)[0].Trim();
        if (simple.Length == 0)
            return null;
        foreach (var ext in new[] { ".dll", ".exe" })
        {
            var candidate = Path.Combine(dir, simple + ext);
            if (File.Exists(candidate))
                return candidate;
        }
        return null;
    }
}
