using dnlib.DotNet;
using dnlib.DotNet.Writer;

namespace DnSpy.Core;

/// <summary>A collection of loaded assemblies and the services that operate on them.</summary>
public sealed class AssemblyWorkspace : IDisposable
{
    private readonly object _lock = new();
    private readonly List<LoadedAssembly> _assemblies = new();
    private readonly Dictionary<string, LoadedAssembly> _byPath = new(StringComparer.OrdinalIgnoreCase);
    private readonly WorkspaceAssemblyResolver _resolver = new();

    public AssemblyWorkspace()
    {
        Decompiler.ReferenceAssemblyProvider = () => Assemblies.Select(a => a.Path).ToArray();
    }

    public DecompilerService Decompiler { get; } = new();
    public MetadataService Metadata { get; } = new();
    /// <summary>Enables classic .NET Framework/Mono GAC lookup in the workspace assembly resolver.</summary>
    public bool UseClassicGac
    {
        get => _resolver.UseClassicGac;
        set => _resolver.UseClassicGac = value;
    }
    public IReadOnlyList<string> SearchDirectories { get; private set; } = [];

    public event EventHandler<LoadedAssembly>? AssemblyLoaded;
    public event EventHandler<LoadedAssembly>? AssemblyUnloaded;

    public IReadOnlyList<LoadedAssembly> Assemblies
    {
        get { lock (_lock) return _assemblies.ToArray(); }
    }

    public LoadedAssembly LoadAssembly(string path, AssemblyLoadOptions? options = null)
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new ArgumentException("Assembly path is required.", nameof(path));
        var fullPath = Path.GetFullPath(path);
        if (!File.Exists(fullPath))
            throw new FileNotFoundException($"Assembly file not found: {fullPath}", fullPath);

        options ??= new AssemblyLoadOptions();
        lock (_lock)
        {
            if (_byPath.TryGetValue(fullPath, out var existing))
                return existing;

            var loaded = LoadAssemblyModulesLocked(fullPath, options);
            var assembly = new LoadedAssembly(fullPath, loaded.Modules, loaded.Paths, _resolver, loaded.SearchDirectories)
            {
                LoadedWithMemoryMappedIO = options.UseMemoryMappedIO,
                PathChangedHandler = OnAssemblyPathChanged,
            };
            _assemblies.Add(assembly);
            _byPath[fullPath] = assembly;
            SearchDirectories = loaded.SearchDirectories;
            AssemblyLoaded?.Invoke(this, assembly);
            return assembly;
        }
    }

    private sealed record LoadedModuleSet(List<ModuleDefMD> Modules, List<string> Paths, List<string> SearchDirectories);

    private LoadedModuleSet LoadAssemblyModulesLocked(string fullPath, AssemblyLoadOptions options)
    {
        var searchDirectories = new List<string>();
        void AddDirectory(string? directory)
        {
            if (string.IsNullOrWhiteSpace(directory))
                return;
            try
            {
                var full = Path.GetFullPath(directory);
                if (Directory.Exists(full) && !searchDirectories.Contains(full, StringComparer.OrdinalIgnoreCase))
                    searchDirectories.Add(full);
            }
            catch
            {
                // ignore invalid search directory
            }
        }

        AddDirectory(Path.GetDirectoryName(fullPath));
        foreach (var dir in options.SearchDirectories)
            AddDirectory(dir);
        foreach (var loadedAssembly in _assemblies)
            AddDirectory(loadedAssembly.Directory);
        AddDirectory(Path.GetDirectoryName(typeof(object).Assembly.Location));

        foreach (var dir in searchDirectories)
            _resolver.AddSearchDirectory(dir);

        var creationOptions = new ModuleCreationOptions
        {
            Context = new ModuleContext(_resolver),
            TryToLoadPdbFromDisk = options.LoadSymbols,
        };
        ModuleDefMD module;
        try
        {
            module = LoadModuleFromPath(fullPath, creationOptions, options.UseMemoryMappedIO);
        }
        catch (Exception ex)
        {
            throw new InvalidDataException($"Could not load '{fullPath}' as a .NET module: {ex.Message}", ex);
        }

        var loadedModules = new List<ModuleDefMD> { module };
        var loadedPaths = new List<string> { fullPath };
        // Multi-module assemblies list sibling netmodules in the manifest File table.
        try
        {
            if (module is ModuleDefMD md && md.Metadata?.TablesStream is { } tables)
            {
                var manifestAssembly = module.Assembly;
                var manifestDirectory = Path.GetDirectoryName(fullPath) ?? ".";
                for (uint rid = 1; rid <= tables.FileTable.Rows; rid++)
                {
                    FileDef? fileDef = null;
                    try { fileDef = md.ResolveFile(rid); }
                    catch { fileDef = null; }
                    var fileName = fileDef?.Name?.String;
                    if (string.IsNullOrWhiteSpace(fileName))
                        continue;
                    if (fileDef is not null && fileDef.ContainsNoMetadata)
                        continue;
                    var normalized = fileName!.Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar);
                    var extraPath = Path.IsPathRooted(normalized) ? normalized : Path.Combine(manifestDirectory, normalized);
                    if (!File.Exists(extraPath))
                        continue;
                    if (string.Equals(Path.GetFullPath(extraPath), fullPath, StringComparison.OrdinalIgnoreCase))
                        continue;
                    try
                    {
                        var extra = LoadModuleFromPath(extraPath, creationOptions, options.UseMemoryMappedIO);
                        if (extra.Assembly is not null || extra.Kind != ModuleKind.NetModule)
                        {
                            extra.Dispose();
                            continue;
                        }
                        if (manifestAssembly is not null && !manifestAssembly.Modules.Contains(extra))
                            manifestAssembly.Modules.Add(extra);
                        loadedModules.Add(extra);
                        loadedPaths.Add(Path.GetFullPath(extraPath));
                    }
                    catch
                    {
                        // Ignore File table entries that are not loadable .NET modules (for
                        // example native data files referenced by linked resources).
                    }
                }
            }
        }
        catch
        {
            // Best-effort File table autoload; the manifest module is still usable.
        }
        return new LoadedModuleSet(loadedModules, loadedPaths, searchDirectories);
    }

    /// <summary>
    /// Atomically replaces a loaded assembly with a fresh module loaded from its current path.
    /// The old assembly stays untouched (and its documents remain valid) if loading the replacement
    /// fails. On success the caller owns disposing the returned previous assembly after closing its
    /// documents.
    /// </summary>
    public LoadedAssembly ReloadAssembly(LoadedAssembly assembly, AssemblyLoadOptions? options = null)
    {
        if (assembly is null)
            throw new ArgumentNullException(nameof(assembly));
        var fullPath = Path.GetFullPath(assembly.Path);
        if (!File.Exists(fullPath))
            throw new FileNotFoundException($"Assembly file not found: {fullPath}", fullPath);
        options ??= new AssemblyLoadOptions();
        lock (_lock)
        {
            var index = _assemblies.IndexOf(assembly);
            if (index < 0)
                throw new InvalidOperationException("The assembly is not loaded in this workspace.");
            var oldModules = assembly.Modules.ToArray();
            foreach (var oldModule in oldModules)
                _resolver.Remove(oldModule);
            LoadedModuleSet loaded;
            try
            {
                loaded = LoadAssemblyModulesLocked(fullPath, options);
            }
            catch
            {
                foreach (var oldModule in oldModules)
                    _resolver.AddToCache(oldModule);
                throw;
            }
            LoadedAssembly replacement;
            try
            {
                replacement = new LoadedAssembly(fullPath, loaded.Modules, loaded.Paths, _resolver, loaded.SearchDirectories)
                {
                    LoadedWithMemoryMappedIO = options.UseMemoryMappedIO,
                    PathChangedHandler = OnAssemblyPathChanged,
                };
            }
            catch
            {
                foreach (var loadedModule in loaded.Modules)
                {
                    _resolver.Remove(loadedModule);
                    loadedModule.Dispose();
                }
                foreach (var oldModule in oldModules)
                    _resolver.AddToCache(oldModule);
                throw;
            }
            _assemblies[index] = replacement;
            _byPath[fullPath] = replacement;
            SearchDirectories = loaded.SearchDirectories;
            AssemblyUnloaded?.Invoke(this, assembly);
            AssemblyLoaded?.Invoke(this, replacement);
            return replacement;
        }
    }

    private void OnAssemblyPathChanged(LoadedAssembly assembly, string oldPath, string newPath)
    {
        lock (_lock)
        {
            if (_byPath.TryGetValue(oldPath, out var existing) && ReferenceEquals(existing, assembly))
                _byPath.Remove(oldPath);
            _byPath[newPath] = assembly;
            var directory = Path.GetDirectoryName(newPath);
            if (!string.IsNullOrWhiteSpace(directory) && Directory.Exists(directory))
            {
                var fullDirectory = Path.GetFullPath(directory);
                _resolver.AddSearchDirectory(fullDirectory);
                if (!SearchDirectories.Contains(fullDirectory, StringComparer.OrdinalIgnoreCase))
                    SearchDirectories = SearchDirectories.Append(fullDirectory).ToArray();
            }
        }
    }

    private static ModuleDefMD LoadModuleFromPath(string path, ModuleCreationOptions creationOptions, bool useMemoryMappedIO)
    {
        if (useMemoryMappedIO)
            return ModuleDefMD.Load(path, creationOptions);
        var bytes = File.ReadAllBytes(path);
        // Pass the original filename so module resolution and PDB lookup keep working when the
        // file was loaded into memory instead of memory-mapped.
        var peImage = new dnlib.PE.PEImage(bytes, path, dnlib.PE.ImageLayout.File, verify: true);
        return ModuleDefMD.Load(peImage, creationOptions);
    }

    /// <summary>
    /// Creates a new empty .NET assembly in memory (no file is written yet). The module is
    /// serialized to PE bytes, loaded as an edited in-memory document with a virtual path (the
    /// supplied path or <c>&lt;name&gt;.dll</c> in the current directory), and added to the workspace.
    /// </summary>
    public LoadedAssembly CreateAssembly(string name, string? path = null) =>
        CreateAssembly(new CreateAssemblyOptions { Name = name, Path = path });

    /// <summary>
    /// Creates a new .NET assembly in memory with full baseline options (MVID, CLR version,
    /// assembly identity, attributes and security declarations). No file is written until saved.
    /// </summary>
    public LoadedAssembly CreateAssembly(CreateAssemblyOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var simpleName = ValidateNewModuleName(options.Name);
        var fullPath = ResolveNewModulePath(options.Path, simpleName + ".dll");
        var bytes = CreateNewModuleImage(simpleName, options.Mvid, options.ClrVersion, netModule: false, options);
        return FinishCreateModule(simpleName, fullPath, bytes, netModule: false);
    }

    /// <summary>
    /// Creates a new empty .NET netmodule in memory (no AssemblyDef, no file written yet) with a
    /// virtual path (the supplied path or <c>&lt;name&gt;.netmodule</c> in the current directory).
    /// </summary>
    public LoadedAssembly CreateNetModule(string name, string? path = null) =>
        CreateNetModule(new CreateNetModuleOptions { Name = name, Path = path });

    /// <summary>Creates a new .NET netmodule in memory with full baseline options (MVID, CLR version).</summary>
    public LoadedAssembly CreateNetModule(CreateNetModuleOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var simpleName = ValidateNewModuleName(options.Name);
        var fullPath = ResolveNewModulePath(options.Path, simpleName + ".netmodule");
        var bytes = CreateNewModuleImage(simpleName, options.Mvid, options.ClrVersion, netModule: true, null);
        return FinishCreateModule(simpleName, fullPath, bytes, netModule: true);
    }

    private static string ResolveNewModulePath(string? path, string defaultFileName)
    {
        string fullPath;
        if (string.IsNullOrWhiteSpace(path))
        {
            fullPath = Path.GetFullPath(Path.Combine(Directory.GetCurrentDirectory(), defaultFileName));
        }
        else
        {
            try
            {
                fullPath = Path.GetFullPath(path);
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                throw new ArgumentException($"Invalid module path '{path}': {ex.Message}", nameof(path), ex);
            }
            if (Directory.Exists(fullPath))
                throw new IOException($"Module path points to an existing directory: {fullPath}");
        }
        return fullPath;
    }

    /// <summary>
    /// Loads a module from a process-memory image (used by the Debugger Modules window
    /// "Open Module from Memory" action). The module is backed by the serialized image bytes and
    /// gets a virtual path derived from <paramref name="displayPath"/> so it can be browsed,
    /// decompiled and saved without touching the original file on disk.
    /// </summary>
    public LoadedAssembly LoadAssemblyFromMemory(byte[] image, string displayPath)
    {
        if (image is null || image.Length == 0)
            throw new ArgumentException("Module image bytes are required.", nameof(image));
        string baseName = string.IsNullOrWhiteSpace(displayPath) ? "memory-module.dll" : Path.GetFileName(displayPath);
        string directory = "";
        try
        {
            if (!string.IsNullOrWhiteSpace(displayPath))
                directory = Path.GetDirectoryName(Path.GetFullPath(displayPath)) ?? "";
        }
        catch
        {
            directory = "";
        }
        ModuleDefMD module;
        try
        {
            module = ModuleDefMD.Load(image, new ModuleCreationOptions
            {
                Context = new ModuleContext(_resolver),
                TryToLoadPdbFromDisk = false,
            });
        }
        catch (Exception ex)
        {
            throw new InvalidDataException($"Could not load module image '{baseName}' from memory: {ex.Message}", ex);
        }
        lock (_lock)
        {
            string candidate = string.IsNullOrWhiteSpace(directory) ? baseName : Path.Combine(directory, baseName);
            candidate = Path.GetFullPath(candidate);
            if (_byPath.ContainsKey(candidate))
            {
                string nameOnly = Path.GetFileNameWithoutExtension(baseName);
                string ext = Path.GetExtension(baseName);
                int n = 1;
                do
                {
                    string tagged = nameOnly + " (memory " + n.ToString() + ")" + ext;
                    candidate = Path.GetFullPath(string.IsNullOrWhiteSpace(directory) ? tagged : Path.Combine(directory, tagged));
                    n++;
                } while (_byPath.ContainsKey(candidate));
            }
            var searchDirectories = new List<string>();
            void AddDirectory(string? dir)
            {
                if (string.IsNullOrWhiteSpace(dir))
                    return;
                try
                {
                    var full = Path.GetFullPath(dir);
                    if (Directory.Exists(full) && !searchDirectories.Contains(full, StringComparer.OrdinalIgnoreCase))
                        searchDirectories.Add(full);
                }
                catch
                {
                }
            }
            AddDirectory(Path.GetDirectoryName(candidate));
            foreach (var dir in SearchDirectories)
                AddDirectory(dir);
            var assembly = new LoadedAssembly(candidate, module, _resolver, searchDirectories)
            {
                PathChangedHandler = OnAssemblyPathChanged,
            };
            assembly.InitializeCreatedInMemoryImage(image);
            _assemblies.Add(assembly);
            _byPath[candidate] = assembly;
            SearchDirectories = searchDirectories;
            AssemblyLoaded?.Invoke(this, assembly);
            return assembly;
        }
    }

    private LoadedAssembly FinishCreateModule(string simpleName, string fullPath, byte[] image, bool netModule)
    {
        ModuleDefMD module;
        try
        {
            module = ModuleDefMD.Load(image, new ModuleCreationOptions
            {
                Context = new ModuleContext(_resolver),
                TryToLoadPdbFromDisk = false,
            });
        }
        catch (Exception ex)
        {
            throw new InvalidDataException($"Could not load newly created module '{simpleName}': {ex.Message}", ex);
        }

        lock (_lock)
        {
            if (_byPath.ContainsKey(fullPath))
            {
                module.Dispose();
                throw new InvalidOperationException($"A module is already loaded from '{fullPath}'.");
            }

            var searchDirectories = new List<string>();
            void AddDirectory(string? directory)
            {
                if (string.IsNullOrWhiteSpace(directory))
                    return;
                try
                {
                    var full = Path.GetFullPath(directory);
                    if (Directory.Exists(full) && !searchDirectories.Contains(full, StringComparer.OrdinalIgnoreCase))
                        searchDirectories.Add(full);
                }
                catch
                {
                    // ignore invalid search directory
                }
            }

            AddDirectory(Path.GetDirectoryName(fullPath));
            foreach (var dir in SearchDirectories)
                AddDirectory(dir);
            foreach (var loaded in _assemblies)
                AddDirectory(loaded.Directory);
            AddDirectory(Path.GetDirectoryName(typeof(object).Assembly.Location));

            foreach (var dir in searchDirectories)
                _resolver.AddSearchDirectory(dir);

            var assembly = new LoadedAssembly(fullPath, module, _resolver, searchDirectories)
            {
                PathChangedHandler = OnAssemblyPathChanged,
            };
            assembly.InitializeCreatedInMemoryImage(image);
            _assemblies.Add(assembly);
            _byPath[fullPath] = assembly;
            SearchDirectories = searchDirectories;
            AssemblyLoaded?.Invoke(this, assembly);
            return assembly;
        }
    }

    private static byte[] CreateNewModuleImage(string name, Guid mvid, ClrVersion clrVersion, bool netModule, CreateAssemblyOptions? assemblyOptions)
    {
        ModuleDef module;
        try
        {
            module = ModuleUtils.CreateModule(name, mvid, clrVersion, netModule ? ModuleKind.NetModule : ModuleKind.Dll);
            module.Types.Add(new TypeDefUser("<Module>"));
            if (!netModule)
            {
                var opts = assemblyOptions ?? new CreateAssemblyOptions { Name = name };
                var assembly = new AssemblyDefUser(name, opts.Version ?? new Version(1, 0, 0, 0));
                assembly.Culture = opts.Culture ?? "";
                assembly.HashAlgorithm = opts.HashAlgorithm;
                assembly.Attributes = opts.Attributes;
                assembly.PublicKey = new PublicKey(opts.PublicKey ?? Array.Empty<byte>());
                assembly.Modules.Add(module);
                MetadataEditor.ApplyAssemblyCreationMetadata(module, assembly, opts);
            }
            var bytes = ModuleUtils.SerializeModule(module, preserveAll: false);
            if (bytes.Length == 0)
                throw new InvalidOperationException("New module serialized to zero bytes.");
            return bytes;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException)
        {
            throw new InvalidOperationException($"Could not create {name}: {ex.Message}", ex);
        }
    }

    /// <summary>Validates and returns a trimmed simple name for a newly created assembly or netmodule.</summary>
    public static string ValidateNewModuleName(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("Assembly name is required.", nameof(name));
        var trimmed = name.Trim();
        if (trimmed is "." or "..")
            throw new ArgumentException("Assembly name cannot be '.' or '..'.", nameof(name));
        if (trimmed.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            trimmed.Contains('/') || trimmed.Contains('\\') ||
            trimmed.Contains(Path.DirectorySeparatorChar) || trimmed.Contains(Path.AltDirectorySeparatorChar))
        {
            throw new ArgumentException($"Assembly name '{trimmed}' must be a simple file name without directory separators or invalid characters.", nameof(name));
        }
        return trimmed;
    }

    public bool UnloadAssembly(LoadedAssembly assembly)
    {
        lock (_lock)
        {
            if (!_assemblies.Remove(assembly))
                return false;
            if (_byPath.TryGetValue(assembly.Path, out var mapped) && ReferenceEquals(mapped, assembly))
                _byPath.Remove(assembly.Path);
            AssemblyUnloaded?.Invoke(this, assembly);
            assembly.Dispose();
            return true;
        }
    }

    public void Clear()
    {
        List<LoadedAssembly> copy;
        lock (_lock)
        {
            copy = _assemblies.ToList();
            _assemblies.Clear();
            _byPath.Clear();
        }
        foreach (var assembly in copy)
        {
            AssemblyUnloaded?.Invoke(this, assembly);
            assembly.Dispose();
        }
    }

    public LoadedAssembly? FindByPath(string path)
    {
        try
        {
            path = Path.GetFullPath(path);
        }
        catch
        {
            return null;
        }
        lock (_lock)
            return _byPath.TryGetValue(path, out var assembly) ? assembly : null;
    }

    public LoadedAssembly? FindByName(string name)
    {
        lock (_lock)
        {
            return _assemblies.FirstOrDefault(a =>
                       string.Equals(a.Name, name, StringComparison.OrdinalIgnoreCase) ||
                       string.Equals(a.FileName, name, StringComparison.OrdinalIgnoreCase) ||
                       string.Equals(a.FileName, name + ".dll", StringComparison.OrdinalIgnoreCase) ||
                       string.Equals(a.FileName, name + ".exe", StringComparison.OrdinalIgnoreCase) ||
                       string.Equals(a.FileName, name + ".netmodule", StringComparison.OrdinalIgnoreCase));
        }
    }

    /// <summary>Finds a node by metadata token across all loaded assemblies.</summary>
    public AssemblyTreeNode? FindNodeByToken(LoadedAssembly assembly, int token) => assembly.FindNodeByToken(token);

    public void Dispose()
    {
        Clear();
        _resolver.DisposeCachedModules();
    }
}
