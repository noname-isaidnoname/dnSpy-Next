using dnlib.DotNet;

namespace DnSpy.Core;

/// <summary>A collection of loaded assemblies and the services that operate on them.</summary>
public sealed class AssemblyWorkspace : IDisposable
{
    private readonly object _lock = new();
    private readonly List<LoadedAssembly> _assemblies = new();
    private readonly Dictionary<string, LoadedAssembly> _byPath = new(StringComparer.OrdinalIgnoreCase);
    private readonly WorkspaceAssemblyResolver _resolver = new();

    public DecompilerService Decompiler { get; } = new();
    public MetadataService Metadata { get; } = new();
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
            foreach (var loaded in _assemblies)
                AddDirectory(loaded.Directory);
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
                module = ModuleDefMD.Load(fullPath, creationOptions);
            }
            catch (Exception ex)
            {
                throw new InvalidDataException($"Could not load '{fullPath}' as a .NET module: {ex.Message}", ex);
            }

            var assembly = new LoadedAssembly(fullPath, module, _resolver, searchDirectories);
            _assemblies.Add(assembly);
            _byPath[fullPath] = assembly;
            SearchDirectories = searchDirectories;
            AssemblyLoaded?.Invoke(this, assembly);
            return assembly;
        }
    }

    public bool UnloadAssembly(LoadedAssembly assembly)
    {
        lock (_lock)
        {
            if (!_assemblies.Remove(assembly))
                return false;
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
                       string.Equals(a.FileName, name + ".exe", StringComparison.OrdinalIgnoreCase));
        }
    }

    /// <summary>Finds a node by metadata token across all loaded assemblies.</summary>
    public AssemblyTreeNode? FindNodeByToken(LoadedAssembly assembly, int token) => assembly.FindNodeByToken(token);

    public void Dispose() => Clear();
}
