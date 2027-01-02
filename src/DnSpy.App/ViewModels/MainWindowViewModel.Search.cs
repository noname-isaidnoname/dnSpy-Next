using System.Collections.Concurrent;
using DnSpy.Core;

namespace DnSpy.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    private readonly ConcurrentDictionary<string, bool> _autoLoadedAssemblyPaths = new(StringComparer.OrdinalIgnoreCase);
    private int _searchGeneration;

    /// <summary>Marks the next load of <paramref name="path"/> as an auto-loaded dependency (or explicit load).</summary>
    internal void SetAssemblyAutoLoaded(string path, bool autoLoaded)
    {
        if (string.IsNullOrWhiteSpace(path))
            return;
        var fullPath = Path.GetFullPath(path);
        if (autoLoaded)
            _autoLoadedAssemblyPaths[fullPath] = true;
        else
            _autoLoadedAssemblyPaths.TryRemove(fullPath, out _);
    }

    internal bool IsAssemblyAutoLoaded(LoadedAssembly assembly) =>
        assembly is not null && _autoLoadedAssemblyPaths.ContainsKey(assembly.Path);

    internal int BeginSearchGeneration() => ++_searchGeneration;

    internal bool IsSearchGenerationCurrent(int generation) => generation == _searchGeneration;

    /// <summary>Invalidates any in-flight search so its completion cannot overwrite newer/cleared results.</summary>
    internal void InvalidatePendingSearch() => _searchGeneration++;

    /// <summary>Clears the Search tool window when the workspace is cleared (Close All Assemblies / Reload All).</summary>
    internal void OnSearchWorkspaceCleared()
    {
        Search.ResetForWorkspaceClear();
    }

    /// <summary>Restarts the active search after a document/assembly edit without forcing the panel visible.</summary>
    internal void RestartSearchForWorkspaceChange()
    {
        Search.RestartForWorkspaceChange();
    }
}
