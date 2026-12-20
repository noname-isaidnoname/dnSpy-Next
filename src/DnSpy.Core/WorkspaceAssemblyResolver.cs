using dnlib.DotNet;

namespace DnSpy.Core;

/// <summary>
/// dnlib assembly resolver that searches workspace directories, the directory containing the
/// requesting module, and the running .NET runtime directory.
/// </summary>
public sealed class WorkspaceAssemblyResolver : AssemblyResolver
{
    private readonly object _lock = new();
    private readonly List<string> _searchDirectories = new();
    private readonly HashSet<string> _seen = new(StringComparer.OrdinalIgnoreCase);

    public WorkspaceAssemblyResolver()
    {
        AddSearchDirectory(Path.GetDirectoryName(typeof(object).Assembly.Location));
        AddSearchDirectory(AppContext.BaseDirectory);
    }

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

    protected override IEnumerable<string> FindAssemblies(IAssembly assembly, ModuleDef sourceModule, bool matchExactly)
    {
        var simpleName = assembly.Name?.String;
        if (!string.IsNullOrEmpty(simpleName))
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

        foreach (var path in base.FindAssemblies(assembly, sourceModule, matchExactly))
            yield return path;
    }
}
