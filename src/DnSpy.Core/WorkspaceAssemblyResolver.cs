using dnlib.DotNet;

namespace DnSpy.Core;

/// <summary>
/// dnlib assembly resolver that searches workspace directories, the directory containing the
/// requesting module, and the running .NET runtime directory.
/// </summary>
public sealed class WorkspaceAssemblyResolver : AssemblyResolver, IAssemblyResolver
{
    private readonly object _lock = new();
    private readonly List<string> _searchDirectories = new();
    private readonly HashSet<string> _seen = new(StringComparer.OrdinalIgnoreCase);
    private ModuleDef? _coreLibFallbackModule;

    public WorkspaceAssemblyResolver()
    {
        // Classic/managed GAC lookup is handled by ClassicGacCatalog (and disabled by
        // UseClassicGac for --no-gac); dnlib's built-in GAC search must not bypass it.
        UseGAC = false;
        AddSearchDirectory(Path.GetDirectoryName(typeof(object).Assembly.Location));
        AddSearchDirectory(AppContext.BaseDirectory);
    }

    /// <summary>When true, classic .NET Framework/Mono GAC assemblies are preferred when resolving references.</summary>
    public bool UseClassicGac { get; set; } = true;

    public IReadOnlyList<string> SearchDirectories
    {
        get { lock (_lock) return _searchDirectories.ToArray(); }
    }

    public void AddSearchDirectory(string? directory)
    {
        if (string.IsNullOrWhiteSpace(directory))
            return;
        try
        {
            directory = Path.GetFullPath(directory);
        }
        catch
        {
            return;
        }
        lock (_lock)
        {
            if (_seen.Add(directory))
                _searchDirectories.Add(directory);
        }
    }

    /// <summary>
    /// Classic .NET Framework modules that reference <c>mscorlib</c> must resolve to the real classic
    /// GAC mscorlib when present, and otherwise map to the running CoreLib rather than the runtime
    /// mscorlib facade. dnlib's closest-match logic cannot map another assembly name, so intercept the
    /// request here.
    /// </summary>
    public new AssemblyDef? Resolve(IAssembly assembly, ModuleDef? sourceModule)
    {
        if (assembly is not null &&
            string.Equals(UTF8String.ToSystemStringOrEmpty(assembly.Name), "mscorlib", StringComparison.OrdinalIgnoreCase) &&
            IsClassicFramework(sourceModule))
        {
            string? gacPath = null;
            if (UseClassicGac)
            {
                var dirs = GetSearchDirectories(sourceModule);
                gacPath = ClassicGacCatalog.FindInGac(BuildSpec(assembly), dirs, includeSystemRoots: true, exactVersion: true);
            }
            if (gacPath is null)
                return GetOrLoadCoreLibFallback();
        }
        return base.Resolve(assembly, sourceModule);
    }

    internal void DisposeCachedModules()
    {
        lock (_lock)
        {
            _coreLibFallbackModule?.Dispose();
            _coreLibFallbackModule = null;
        }
    }

    private AssemblyDef? GetOrLoadCoreLibFallback()
    {
        lock (_lock)
        {
            if (_coreLibFallbackModule is not null)
                return _coreLibFallbackModule.Assembly;
            var path = typeof(object).Assembly.Location;
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
                return null;
            _coreLibFallbackModule = ModuleDefMD.Load(path);
            return _coreLibFallbackModule.Assembly;
        }
    }

    private static bool IsClassicFramework(ModuleDef? sourceModule) =>
        sourceModule is null || sourceModule.GetAssemblyRef("mscorlib") is not null;

    private static string BuildSpec(IAssembly assembly)
    {
        var pkt = PublicKeyBase.ToPublicKeyToken(assembly.PublicKeyOrToken);
        var culture = UTF8String.ToSystemStringOrEmpty(assembly.Culture);
        return $"{assembly.Name}, Version={assembly.Version}, Culture={(culture.Length == 0 ? "neutral" : culture)}, PublicKeyToken={(pkt is null ? "null" : pkt.ToString())}";
    }

    private List<string> GetSearchDirectories(ModuleDef? sourceModule)
    {
        var dirs = new List<string>();
        lock (_lock)
            dirs.AddRange(_searchDirectories);
        if (sourceModule is not null)
        {
            var moduleDir = Path.GetDirectoryName(sourceModule.Location);
            if (!string.IsNullOrEmpty(moduleDir))
                dirs.Insert(0, moduleDir);
        }
        return dirs;
    }

    protected override IEnumerable<string> FindAssemblies(IAssembly assembly, ModuleDef sourceModule, bool matchExactly)
    {
        var simpleName = assembly.Name?.String;
        if (!string.IsNullOrEmpty(simpleName))
        {
            var dirs = GetSearchDirectories(sourceModule);

            var classicFramework = IsClassicFramework(sourceModule);
            var isMscorlib = string.Equals(simpleName, "mscorlib", StringComparison.OrdinalIgnoreCase);
            string? classicGacPath = null;
            if (UseClassicGac &&
                !string.Equals(simpleName, "System.Private.CoreLib", StringComparison.OrdinalIgnoreCase) &&
                classicFramework)
            {
                // Classic .NET Framework modules (mscorlib) and Mono-targeted modules resolve
                // through the GAC before the running runtime; modern .NET modules keep resolving
                // to CoreLib. Search directories can also hold a classic GAC/user-GAC layout.
                // Assembly references are full identities: require the exact version/culture/token
                // in the classic GAC layout (partial-name matching is only for --gac-file).
                classicGacPath = ClassicGacCatalog.FindInGac(BuildSpec(assembly), dirs, includeSystemRoots: true, exactVersion: true);
            }
            if (classicGacPath is not null)
                yield return classicGacPath;
            else if (classicFramework && isMscorlib)
            {
                // The runtime's mscorlib.dll is a CoreLib facade; classic .NET Framework inputs need
                // the real GAC mscorlib when present, otherwise map to the running CoreLib instead
                // of binding unresolved types through the facade.
                var coreLib = typeof(object).Assembly.Location;
                if (!string.IsNullOrEmpty(coreLib) && File.Exists(coreLib))
                    yield return coreLib;
            }
            else
            {
                foreach (var dir in dirs)
                {
                    foreach (var ext in new[] { ".dll", ".exe" })
                    {
                        var candidate = Path.Combine(dir, simpleName + ext);
                        if (File.Exists(candidate))
                            yield return candidate;
                    }
                }
            }
        }

        foreach (var path in base.FindAssemblies(assembly, sourceModule, matchExactly))
            yield return path;
    }
}
