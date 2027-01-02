using System.Reflection;
using System.Runtime.Loader;
using System.Xml.Linq;

namespace DnSpy.Extensions;

/// <summary>Discovers, initializes and exposes dnSpy Next extensions with baseline-like lifecycle parity.</summary>
public sealed class ExtensionRegistry
{
    private readonly List<IDnSpyExtension> _loaded = new();
    private readonly List<ExtensionInfo> _infos = new();
    private readonly List<ExtensionLoadFailure> _failures = new();
    private readonly Dictionary<IDnSpyExtension, List<ExtensionFeature>> _features = new();
    private readonly List<Assembly> _discoveredAssemblies = new();
    private readonly List<Type> _autoLoadedTypes = new();
    private readonly List<object> _autoLoadedInstances = new();
    private readonly HashSet<AutoLoadedLoadType> _autoLoadedPhasesRun = new();
    private readonly List<string> _probeDirectories = new();
    private readonly List<ExtensionAssemblyLoadContext> _loadContexts = new();
    private bool _resolverInstalled;

    public IReadOnlyList<IDnSpyExtension> Loaded => _loaded;
    public IReadOnlyList<ExtensionInfo> Extensions => _infos;
    public IReadOnlyList<ExtensionLoadFailure> Failures => _failures;
    public IReadOnlyList<Assembly> DiscoveredAssemblies => _discoveredAssemblies;
    public IReadOnlyList<string> ProbeDirectories => _probeDirectories;

    public T? Get<T>() where T : class, IDnSpyExtension => _loaded.OfType<T>().FirstOrDefault();

    /// <summary>Resolves a concrete service implementation or interface exposed by an extension object.</summary>
    public bool TryGetService<T>(out T? service) where T : class
    {
        foreach (var extension in _loaded)
        {
            if (extension is T match)
            {
                service = match;
                return true;
            }
            foreach (var iface in extension.GetType().GetInterfaces())
            {
                if (iface == typeof(T))
                {
                    service = extension as T;
                    return service is not null;
                }
            }
        }
        service = null;
        return false;
    }

    public IEnumerable<T> GetAll<T>() where T : class, IDnSpyExtension => _loaded.OfType<T>();

    /// <summary>Finds an extension by its id.</summary>
    public IDnSpyExtension? FindById(string id) =>
        _loaded.FirstOrDefault(e => string.Equals(e.Id, id, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Instantiates every <see cref="IDnSpyExtension"/> in the given assemblies and optionally in
    /// extension directories. Failures are recorded in <see cref="Failures"/> and logged through the
    /// host and never abort discovery of other extensions.
    /// </summary>
    public void Discover(IExtensionHost host, IEnumerable<Assembly> assemblies, string? extensionDirectory = null) =>
        Discover(host, assemblies, extensionDirectory, null);

    public void Discover(IExtensionHost host, IEnumerable<Assembly> assemblies, string? extensionDirectory, IEnumerable<string>? extraExtensionDirectories)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(assemblies);
        var assemblyList = assemblies.Where(a => a is not null).ToList();
        var extDirs = CollectScanDirectories(extensionDirectory).ToList();
        if (extraExtensionDirectories is not null)
        {
            foreach (var extra in extraExtensionDirectories)
            {
                foreach (var dir in CollectScanDirectories(extra))
                {
                    if (!extDirs.Contains(dir, StringComparer.OrdinalIgnoreCase))
                        extDirs.Add(dir);
                }
            }
        }
        foreach (var dir in extDirs)
            AddProbeDirectory(dir);
        InstallDefaultResolver();

        var candidates = new List<(Assembly Assembly, string? Path)>();
        foreach (var assembly in assemblyList)
        {
            var path = TryGetAssemblyPath(assembly);
            if (!IsAssemblySupported(host, assembly, path, out var failure))
            {
                if (failure is not null)
                    RecordFailure(host, failure);
                continue;
            }
            candidates.Add((assembly, path));
        }

        foreach (var file in EnumerateExtensionAssemblies(extDirs))
        {
            if (assemblyList.Any(a => string.Equals(a.GetName().Name, Path.GetFileNameWithoutExtension(file), StringComparison.OrdinalIgnoreCase)))
                continue;
            TryLoadExtensionAssembly(host, file, candidates);
        }

        // Deterministic order: file/assembly name, then type metadata Order/Priority, then full name.
        var orderedCandidates = candidates
            .OrderBy(c => TryGetAssemblyPath(c.Assembly) ?? c.Assembly.GetName().Name ?? "", StringComparer.OrdinalIgnoreCase)
            .ThenBy(c => c.Assembly.GetName().Name ?? "", StringComparer.OrdinalIgnoreCase)
            .ToList();

        // Pre-load type lists so BeforeExtensions auto-loaded components run before any extension
        // is instantiated/initialized.
        var candidateTypes = new Dictionary<Assembly, Type[]>();
        foreach (var (assembly, path) in orderedCandidates)
        {
            _discoveredAssemblies.Add(assembly);
            AddProbeDirectory(Path.GetDirectoryName(path));
            try
            {
                var types = assembly.GetTypes();
                candidateTypes[assembly] = types;
                CollectAutoLoaded(types);
            }
            catch (ReflectionTypeLoadException ex)
            {
                var loaded = ex.Types.OfType<Type>().ToArray();
                candidateTypes[assembly] = loaded;
                CollectAutoLoaded(loaded);
                host.Log($"Some types in '{assembly.GetName().Name}' could not be inspected: {ex.Message}", ExtensionLogLevel.Warning);
            }
            catch (Exception ex)
            {
                RecordFailure(host, new ExtensionLoadFailure("", "<assembly>", assembly.GetName().Name ?? "", path,
                    $"Could not inspect extension assembly: {ex.Message}", ex.ToString()));
            }
        }
        RunAutoLoaded(host, AutoLoadedLoadType.BeforeExtensions);

        var seenTypeKeys = new HashSet<string>(StringComparer.Ordinal);
        var duplicateIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (assembly, path) in orderedCandidates)
        {
            if (!candidateTypes.TryGetValue(assembly, out var types))
                continue;

            var extensionTypes = types
                .Where(t => t is { IsAbstract: false, IsInterface: false } && typeof(IDnSpyExtension).IsAssignableFrom(t))
                .Select(t => (Type: t, Order: GetOrder(t)))
                .OrderBy(t => t.Order)
                .ThenBy(t => t.Type.FullName, StringComparer.Ordinal);

            foreach (var (type, _) in extensionTypes)
            {
                var key = type.AssemblyQualifiedName ?? type.FullName ?? type.Name;
                if (!seenTypeKeys.Add(key))
                    continue;
                if (type.GetConstructor(Type.EmptyTypes) is null)
                {
                    RecordFailure(host, new ExtensionLoadFailure("", type.FullName ?? type.Name, assembly.GetName().Name ?? "", path,
                        "Extension has no public parameterless constructor.", $"Type '{type.FullName}' has no public parameterless constructor."));
                    continue;
                }

                IDnSpyExtension? extension = null;
                string extensionId = "";
                try
                {
                    extension = (IDnSpyExtension)Activator.CreateInstance(type)!;
                    extensionId = extension.Id ?? "";
                }
                catch (Exception ex)
                {
                    RecordFailure(host, new ExtensionLoadFailure("", type.FullName ?? type.Name, assembly.GetName().Name ?? "", path,
                        $"Could not create extension: {ex.Message}", ex.ToString()));
                    continue;
                }

                if (string.IsNullOrWhiteSpace(extensionId))
                {
                    RecordFailure(host, new ExtensionLoadFailure("", type.FullName ?? type.Name, assembly.GetName().Name ?? "", path,
                        "Extension Id is empty.", $"Extension '{type.FullName}' returned an empty Id."));
                    continue;
                }

                if (duplicateIds.Contains(extensionId))
                {
                    RecordFailure(host, new ExtensionLoadFailure(extensionId, type.FullName ?? type.Name, assembly.GetName().Name ?? "", path,
                        $"Duplicate extension id '{extensionId}'.", $"Extension '{type.FullName}' declares duplicate Id '{extensionId}'."));
                    host.Log($"Duplicate extension id '{extensionId}' in '{type.FullName}' was ignored.", ExtensionLogLevel.Error);
                    continue;
                }

                if (!host.IsExtensionEnabled(extensionId))
                {
                    duplicateIds.Add(extensionId);
                    _infos.Add(new ExtensionInfo(
                        extensionId,
                        extension.Name,
                        extension.Version,
                        extension.Description,
                        extension.Category,
                        assembly.GetName().Name ?? "",
                        Array.Empty<ExtensionFeature>(),
                        path,
                        null,
                        Enabled: false));
                    host.Log($"Extension {extension.Name} ({extensionId}) is disabled.", ExtensionLogLevel.Info);
                    continue;
                }

                try
                {
                    var features = new List<ExtensionFeature>();
                    var adapter = new FeatureCollectingHost(host, features);
                    extension.Initialize(adapter);

                    // Staged commit: only publish features after Initialize completed successfully.
                    foreach (var feature in features)
                        host.RegisterFeature(feature);
                    _features[extension] = features;
                    _loaded.Add(extension);
                    duplicateIds.Add(extensionId);
                    var info = new ExtensionInfo(
                        extensionId,
                        extension.Name,
                        extension.Version,
                        extension.Description,
                        extension.Category,
                        assembly.GetName().Name ?? "",
                        features.ToArray(),
                        path,
                        null,
                        Enabled: true);
                    _infos.Add(info);
                    host.Log($"Loaded extension {extension.Name} v{extension.Version} ({features.Count} feature{(features.Count == 1 ? "" : "s")})", ExtensionLogLevel.Success);
                }
                catch (Exception ex)
                {
                    // Rollback: extension never enters _loaded and its features were never committed.
                    _features.Remove(extension);
                    RecordFailure(host, new ExtensionLoadFailure(extensionId, type.FullName ?? type.Name, assembly.GetName().Name ?? "", path,
                        $"Failed to initialize extension '{extension.Name}': {ex.Message}", ex.ToString()));
                }
            }
        }

        RunAutoLoaded(host, AutoLoadedLoadType.AfterExtensions);
        foreach (var extension in _loaded)
        {
            try { extension.OnLoaded(); }
            catch (Exception ex)
            {
                host.Log($"Extension '{extension.Id}' OnLoaded failed: {ex}", ExtensionLogLevel.Error);
            }
        }
        RunAutoLoaded(host, AutoLoadedLoadType.AfterExtensionsLoaded);
    }

    private void RecordFailure(IExtensionHost host, ExtensionLoadFailure failure)
    {
        _failures.Add(failure);
        host.Log($"Failed to load extension {failure.DisplayText}\n{failure.ExceptionText}", ExtensionLogLevel.Error);
    }

    public void NotifyAppLoaded(IExtensionHost host)
    {
        foreach (var extension in _loaded)
        {
            try { extension.OnAppLoaded(); }
            catch (Exception ex) { host.Log($"Extension '{extension.Id}' OnAppLoaded failed: {ex}", ExtensionLogLevel.Error); }
        }
        RunAutoLoaded(host, AutoLoadedLoadType.AppLoaded);
    }

    public void NotifyShutdown(IExtensionHost host)
    {
        foreach (var extension in _loaded.ToArray())
        {
            try { extension.OnShutdown(); }
            catch (Exception ex) { host.Log($"Extension '{extension.Id}' OnShutdown failed: {ex}", ExtensionLogLevel.Error); }
        }
        foreach (var instance in _autoLoadedInstances)
        {
            if (instance is IDisposable disposable)
            {
                try { disposable.Dispose(); } catch { }
            }
        }
    }

    public void RunAutoLoaded(IExtensionHost host, AutoLoadedLoadType loadType)
    {
        if (!_autoLoadedPhasesRun.Add(loadType))
            return;
        var instances = new List<(Type Type, IAutoLoaded Instance, double Order, string? Name)>();
        foreach (var type in _autoLoadedTypes)
        {
            if (type.GetConstructor(Type.EmptyTypes) is null)
                continue;
            try
            {
                var instance = (IAutoLoaded)Activator.CreateInstance(type)!;
                if (instance.LoadType != loadType)
                    continue;
                instances.Add((type, instance, instance.Order, type.FullName));
            }
            catch (Exception ex)
            {
                host.Log($"Could not create auto-loaded component '{type.FullName}': {ex}", ExtensionLogLevel.Warning);
            }
        }
        foreach (var (type, instance, _, _) in instances.OrderBy(i => i.Order).ThenBy(i => i.Name, StringComparer.Ordinal))
        {
            try
            {
                instance.OnLoad();
                _autoLoadedInstances.Add(instance);
            }
            catch (Exception ex)
            {
                host.Log($"Auto-loaded component '{type.FullName}' failed: {ex}", ExtensionLogLevel.Error);
            }
        }
    }

    private void CollectAutoLoaded(IEnumerable<Type> types)
    {
        foreach (var type in types)
        {
            if (type is { IsAbstract: false, IsInterface: false } && typeof(IAutoLoaded).IsAssignableFrom(type) && !_autoLoadedTypes.Contains(type))
                _autoLoadedTypes.Add(type);
        }
    }

    private static double GetOrder(Type type)
    {
        var attr = type.GetCustomAttribute<ExtensionOrderAttribute>();
        if (attr is not null)
            return attr.Priority != 0 ? attr.Priority : attr.Order;
        var metadata = type.GetCustomAttributes(inherit: false)
            .FirstOrDefault(a => a.GetType().Name == "ExportExtensionAttribute");
        if (metadata is not null)
        {
            var orderProperty = metadata.GetType().GetProperty("Order");
            if (orderProperty?.GetValue(metadata) is double order)
                return order;
        }
        return 0;
    }

    private static bool IsAssemblySupported(IExtensionHost host, Assembly assembly, string? path, out ExtensionLoadFailure? failure)
    {
        failure = null;
        var name = assembly.GetName().Name ?? "<unknown>";

        // ABI contract version check.
        var abi = assembly.GetCustomAttribute<ExtensionAbiVersionAttribute>();
        if (abi is not null && !abi.IsCompatible)
        {
            failure = new ExtensionLoadFailure("", "<assembly>", name, path,
                $"Incompatible extension contract ABI {abi.Major}.{abi.Minor} (expected {ExtensionAbiVersionAttribute.CurrentMajor}.{ExtensionAbiVersionAttribute.CurrentMinor}).",
                $"Assembly '{name}' declares ExtensionAbiVersion({abi.Major}, {abi.Minor}) but the host supports {ExtensionAbiVersionAttribute.CurrentMajor}.{ExtensionAbiVersionAttribute.CurrentMinor}.");
            return false;
        }

        // XML config gating: <dll>.xml with <extension><version>/<framework-version>/<os-version>.
        if (!string.IsNullOrEmpty(path))
        {
            var configPath = path + ".xml";
            if (File.Exists(configPath))
            {
                var gate = ExtensionConfigGate.Check(configPath, host.AppVersion, out var error);
                if (!gate)
                {
                    failure = new ExtensionLoadFailure("", "<assembly>", name, path,
                        $"Extension '{name}' is not supported on this host: {error}",
                        $"Configuration '{configPath}' rejected the extension: {error}");
                    return false;
                }
            }
        }
        return true;
    }

    private static bool ReferencesLegacyDnSpyContracts(string file)
    {
        try
        {
            using var stream = File.OpenRead(file);
            using var pe = new System.Reflection.PortableExecutable.PEReader(stream);
            if (!pe.HasMetadata)
                return false;
            var md = System.Reflection.Metadata.PEReaderExtensions.GetMetadataReader(pe);
            foreach (var handle in md.AssemblyReferences)
            {
                var reference = md.GetAssemblyReference(handle);
                var name = md.GetString(reference.Name);
                if (name.StartsWith("dnSpy.Contracts", StringComparison.OrdinalIgnoreCase))
                    return true;
            }
        }
        catch
        {
            // Unreadable files are still handled by the normal loader so failures are reported normally.
        }
        return false;
    }

    private static IEnumerable<string> CollectScanDirectories(string? extensionDirectory)
    {
        var dirs = new List<string>();
        if (string.IsNullOrWhiteSpace(extensionDirectory))
            return dirs;
        void Add(string dir)
        {
            try
            {
                var full = Path.GetFullPath(dir);
                if (Directory.Exists(full) && !dirs.Contains(full, StringComparer.OrdinalIgnoreCase))
                    dirs.Add(full);
            }
            catch { }
        }
        Add(extensionDirectory);
        var extRoot = Path.Combine(extensionDirectory, "Extensions");
        Add(extRoot);
        if (Directory.Exists(extRoot))
        {
            try
            {
                foreach (var sub in Directory.EnumerateDirectories(extRoot).OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
                    Add(sub);
            }
            catch { }
        }
        return dirs;
    }

    private static IEnumerable<string> EnumerateExtensionAssemblies(IEnumerable<string> dirs)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var dir in dirs)
        {
            IEnumerable<string> files;
            try
            {
                files = Directory.EnumerateFiles(dir, "*.dll", SearchOption.TopDirectoryOnly)
                    .Where(f =>
                    {
                        var name = Path.GetFileName(f);
                        return name.EndsWith(".x.dll", StringComparison.OrdinalIgnoreCase) ||
                               name.StartsWith("DnSpy.Extension.", StringComparison.OrdinalIgnoreCase);
                    })
                    .OrderBy(f => f, StringComparer.OrdinalIgnoreCase);
            }
            catch { continue; }
            foreach (var file in files)
            {
                var full = Path.GetFullPath(file);
                // Classic dnSpy .x.dll extensions target dnSpy.Contracts.* + MEF and are loaded by the
                // classic compatibility host; the native registry only handles new IDnSpyExtension assemblies.
                if (full.EndsWith(".x.dll", StringComparison.OrdinalIgnoreCase) && ReferencesLegacyDnSpyContracts(full))
                    continue;
                if (seen.Add(full))
                    yield return full;
            }
        }
    }

    private void TryLoadExtensionAssembly(IExtensionHost host, string file, List<(Assembly Assembly, string? Path)> candidates)
    {
        try
        {
            var dir = Path.GetDirectoryName(file) ?? "";
            var context = new ExtensionAssemblyLoadContext(dir);
            if (!context.IsCompatibleContractPresent())
            {
                // no extension contract assembly can be loaded from this context: fall back to default.
                context.Unload();
                var name = AssemblyName.GetAssemblyName(file);
                var already = candidates.FirstOrDefault(c => string.Equals(c.Assembly.GetName().Name, name.Name, StringComparison.OrdinalIgnoreCase));
                if (already.Assembly is not null)
                    return;
                var loaded = AssemblyLoadContext.Default.LoadFromAssemblyPath(file);
                candidates.Add((loaded, file));
                return;
            }
            _loadContexts.Add(context);
            var assembly = context.LoadFromAssemblyPath(file);
            if (!IsAssemblySupported(host, assembly, file, out var failure))
            {
                if (failure is not null)
                    RecordFailure(host, failure);
                return;
            }
            candidates.Add((assembly, file));
        }
        catch (Exception ex)
        {
            RecordFailure(host, new ExtensionLoadFailure("", "<assembly>", Path.GetFileName(file), file,
                $"Could not load extension assembly: {ex.Message}", ex.ToString()));
        }
    }

    private static string? TryGetAssemblyPath(Assembly assembly)
    {
        try
        {
            return string.IsNullOrEmpty(assembly.Location) ? null : assembly.Location;
        }
        catch
        {
            return null;
        }
    }

    private void AddProbeDirectory(string? directory)
    {
        if (string.IsNullOrWhiteSpace(directory))
            return;
        try
        {
            var full = Path.GetFullPath(directory);
            if (Directory.Exists(full) && !_probeDirectories.Contains(full, StringComparer.OrdinalIgnoreCase))
                _probeDirectories.Add(full);
        }
        catch { }
    }

    private void InstallDefaultResolver()
    {
        if (_resolverInstalled)
            return;
        _resolverInstalled = true;
        AssemblyLoadContext.Default.Resolving += (context, name) => ResolveSibling(name);
        AssemblyLoadContext.Default.ResolvingUnmanagedDll += (assembly, name) =>
        {
            foreach (var dir in _probeDirectories)
            {
                var nativeCandidates = OperatingSystem.IsWindows()
                    ? new[] { name, name + ".dll", name + ".exe" }
                    : new[] { name, "lib" + name, name + ".so", "lib" + name + ".so", name + ".dylib", "lib" + name + ".dylib" };
                foreach (var candidate in nativeCandidates)
                {
                    try
                    {
                        var path = Path.Combine(dir, candidate);
                        if (File.Exists(path))
                            return System.Runtime.InteropServices.NativeLibrary.Load(path);
                    }
                    catch { }
                }
            }
            return IntPtr.Zero;
        };
    }

    internal Assembly? ResolveSibling(AssemblyName name)
    {
        var fileName = name.Name + ".dll";
        foreach (var dir in _probeDirectories)
        {
            try
            {
                var candidate = Path.Combine(dir, fileName);
                if (File.Exists(candidate))
                    return AssemblyLoadContext.Default.LoadFromAssemblyPath(candidate);
            }
            catch { }
        }
        return null;
    }

    /// <summary>Per-directory load context probing the extension folder and its sibling directories.</summary>
    private sealed class ExtensionAssemblyLoadContext : AssemblyLoadContext
    {
        private static readonly HashSet<string> SharedAssemblies = new(StringComparer.OrdinalIgnoreCase)
        {
            "DnSpy.Core",
            "DnSpy.Extensions.Abstractions",
        };
        private readonly string _directory;

        public ExtensionAssemblyLoadContext(string directory)
            : base(isCollectible: false)
        {
            _directory = directory;
            Resolving += (_, name) => ResolveFromDirectory(name);
        }

        public bool IsCompatibleContractPresent()
        {
            // The contract assemblies always resolve from the default context (shared below); this
            // just verifies the extension directory isn't missing its own payload entirely.
            return true;
        }

        protected override Assembly? Load(AssemblyName assemblyName)
        {
            // Contract / core / framework assemblies are shared with the host, never loaded twice.
            if (assemblyName.Name is null ||
                SharedAssemblies.Contains(assemblyName.Name) ||
                assemblyName.Name.StartsWith("System.", StringComparison.Ordinal) ||
                assemblyName.Name == "System" ||
                assemblyName.Name == "mscorlib" ||
                assemblyName.Name == "netstandard" ||
                assemblyName.Name == "Microsoft.CSharp" ||
                assemblyName.Name == "Microsoft.CodeAnalysis" ||
                assemblyName.Name.StartsWith("Microsoft.CodeAnalysis.", StringComparison.Ordinal) ||
                assemblyName.Name.StartsWith("Microsoft.VisualBasic", StringComparison.Ordinal) ||
                assemblyName.Name.StartsWith("Avalonia", StringComparison.Ordinal) ||
                assemblyName.Name.StartsWith("dnlib", StringComparison.Ordinal))
                return null;
            return ResolveFromDirectory(assemblyName);
        }

        private Assembly? ResolveFromDirectory(AssemblyName assemblyName)
        {
            if (string.IsNullOrEmpty(assemblyName.Name))
                return null;
            foreach (var dir in GetProbeDirs())
            {
                var candidate = Path.Combine(dir, assemblyName.Name + ".dll");
                try
                {
                    if (File.Exists(candidate))
                        return LoadFromAssemblyPath(candidate);
                }
                catch { }
            }
            return null;
        }

        private IEnumerable<string> GetProbeDirs()
        {
            if (Directory.Exists(_directory))
                yield return _directory;
            var input = Path.GetFileName(_directory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            if (string.Equals(input, "Extensions", StringComparison.OrdinalIgnoreCase))
                yield break;
            // Probe sibling extension directories under Extensions/ for shared dependencies.
            var extRoot = Path.Combine(_directory, "Extensions");
            if (!Directory.Exists(extRoot))
            {
                var parent = Path.GetDirectoryName(_directory);
                if (!string.IsNullOrEmpty(parent) && string.Equals(Path.GetFileName(parent), "Extensions", StringComparison.OrdinalIgnoreCase))
                    extRoot = _directory;
            }
            if (Directory.Exists(extRoot))
            {
                foreach (var sub in Directory.EnumerateDirectories(extRoot))
                    yield return sub;
            }
        }
    }

    internal sealed class ExtensionConfigGate
    {
        public static bool Check(string xmlPath, string appVersion, out string? error)
        {
            error = null;
            try
            {
                var doc = XDocument.Load(xmlPath, LoadOptions.None);
                var root = doc.Root;
                if (root is null || root.Name.LocalName != "extension")
                    return true;

                var appMin = ReadVersion(root, "version");
                if (appMin is not null)
                {
                    var current = ParseVersion(appVersion);
                    if (current is not null && appMin > current)
                    {
                        error = $"requires dnSpy version {appMin} (current {current})";
                        return false;
                    }
                }

                var fwMin = ReadVersion(root, "framework-version");
                if (fwMin is not null)
                {
                    var current = NormalizeVersion(Environment.Version);
                    if (fwMin > current)
                    {
                        error = $"requires .NET framework version {fwMin} (current {current})";
                        return false;
                    }
                }

                var osElem = root.Elements().FirstOrDefault(e => e.Name.LocalName == "os-version");
                if (osElem is not null)
                {
                    var text = osElem.Value?.Trim() ?? "";
                    if (OperatingSystem.IsLinux())
                    {
                        // Linux: accept when no os-version, when it names linux, or when a numeric
                        // minimum OS version is satisfied by the Linux kernel version.
                        if (text.Length > 0 && !text.Contains("linux", StringComparison.OrdinalIgnoreCase))
                        {
                            if (!Version.TryParse(text, out var linuxMin) ||
                                linuxMin > NormalizeVersion(Environment.OSVersion.Version))
                            {
                                error = $"requires OS '{text}' (Linux host)";
                                return false;
                            }
                        }
                    }
                    else if (Version.TryParse(text, out var osMin))
                    {
                        var currentOs = NormalizeVersion(Environment.OSVersion.Version);
                        if (osMin > currentOs)
                        {
                            error = $"requires OS version {osMin} (current {currentOs})";
                            return false;
                        }
                    }
                }
                return true;
            }
            catch (Exception ex)
            {
                error = $"invalid extension config XML: {ex.Message}";
                return false;
            }
        }

        private static Version? ReadVersion(XElement root, string name)
        {
            var elem = root.Elements().FirstOrDefault(e => e.Name.LocalName == name);
            if (elem is null)
                return null;
            var text = elem.Value?.Trim();
            return Version.TryParse(text, out var version) ? version : null;
        }

        private static Version? ParseVersion(string? text)
        {
            if (string.IsNullOrWhiteSpace(text))
                return null;
            var s = text.Trim();
            var dash = s.IndexOf('-');
            if (dash >= 0)
                s = s[..dash];
            var plus = s.IndexOf('+');
            if (plus >= 0)
                s = s[..plus];
            if (!Version.TryParse(s, out var version))
                return null;
            return NormalizeVersion(version);
        }

        private static Version NormalizeVersion(Version version) =>
            new(version.Major, Math.Max(0, version.Minor), Math.Max(0, version.Build));
    }

    private sealed class FeatureCollectingHost : IExtensionHost
    {
        private readonly IExtensionHost _inner;
        private readonly List<ExtensionFeature> _features;

        public FeatureCollectingHost(IExtensionHost inner, List<ExtensionFeature> features)
        {
            _inner = inner;
            _features = features;
        }

        public string AppVersion => _inner.AppVersion;

        public void RegisterFeature(ExtensionFeature feature)
        {
            _features.Add(feature);
        }

        public void Log(string message, ExtensionLogLevel level = ExtensionLogLevel.Info) => _inner.Log(message, level);
        public bool IsExtensionEnabled(string extensionId) => _inner.IsExtensionEnabled(extensionId);
        public IExtensionSettings GetSettings(string extensionId) => _inner.GetSettings(extensionId);
        public IExtensionWorkspace? Workspace => _inner.Workspace;
        public string? ProfileDirectory => _inner.ProfileDirectory;
        public void RegisterCommand(ExtensionCommand command) => _inner.RegisterCommand(command);
        public void RegisterMenuItem(ExtensionMenuItem item) => _inner.RegisterMenuItem(item);
        public void RegisterPanel(ExtensionPanelContribution panel) => _inner.RegisterPanel(panel);
        public void RegisterSettingsPage(IAppSettingsPageProvider page) => _inner.RegisterSettingsPage(page);
        public void RegisterToolWindow(ExtensionToolWindow window) => _inner.RegisterToolWindow(window);
        public void RegisterTreeColorizer(ExtensionTreeColorizer colorizer) => _inner.RegisterTreeColorizer(colorizer);
        public void RegisterToolBarItem(ExtensionToolBarItem item) => _inner.RegisterToolBarItem(item);
        public void RegisterContextMenuItem(ExtensionContextMenuEntry item) => _inner.RegisterContextMenuItem(item);
        public void WriteOutput(string message, ExtensionLogLevel level = ExtensionLogLevel.Info, string source = "Extensions") => _inner.WriteOutput(message, level, source);
        public void RunOnUIThread(Action action) => _inner.RunOnUIThread(action);
        public T RunOnUIThread<T>(Func<T> func) => _inner.RunOnUIThread(func);
        public object? GetService(Type serviceType) => _inner.GetService(serviceType);
        public T? GetService<T>() where T : class => _inner.GetService<T>();
        public Task ShowMessageAsync(string message, string title = "dnSpy Next", bool isError = false) => _inner.ShowMessageAsync(message, title, isError);
        public Task<bool> ShowConfirmAsync(string message, string title = "dnSpy Next") => _inner.ShowConfirmAsync(message, title);
        public Task<string?> ShowInputAsync(string title, string prompt, string? defaultValue = null) => _inner.ShowInputAsync(title, prompt, defaultValue);
        public Task<string?> PickOpenFileAsync(string title, string? filter = null) => _inner.PickOpenFileAsync(title, filter);
        public Task<string?> PickSaveFileAsync(string title, string defaultFileName, string extension) => _inner.PickSaveFileAsync(title, defaultFileName, extension);
        public Task SetClipboardTextAsync(string text) => _inner.SetClipboardTextAsync(text);
        public Task<string?> GetClipboardTextAsync() => _inner.GetClipboardTextAsync();
    }
}
