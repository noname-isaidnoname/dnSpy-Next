using System.Text.Json.Nodes;
using Avalonia.Threading;
using DnSpy.App.ViewModels;
using DnSpy.Core;
using DnSpy.Extensions;
using DnSpy.Extension.Mcp;

namespace DnSpy.App.Services;

/// <summary>
/// In-app <see cref="IMcpApplicationHost"/> adapter over <see cref="MainWindowViewModel"/>:
/// shares the app workspace, opens files through the app, uses app decompiler preferences and
/// refreshes the explorer/open documents after MCP mutations.
/// </summary>
public sealed class DnSpyMcpHost : IMcpApplicationHost
{
    private readonly MainWindowViewModel _main;
    private readonly Action<string>? _log;

    public DnSpyMcpHost(MainWindowViewModel main, Action<string>? log = null)
    {
        _main = main ?? throw new ArgumentNullException(nameof(main));
        _log = log;
    }

    public AssemblyWorkspace Workspace => _main.Workspace;

    public IReadOnlyList<LoadedAssembly> GetDocuments() => _main.Workspace.Assemblies;

    public LoadedAssembly? OpenDocument(string path)
    {
        var existing = _main.Workspace.FindByPath(path);
        if (existing is not null)
            return existing;
        try
        {
            return InvokeOnUiThread(() => _main.OpenDocumentForMcp(path));
        }
        catch (Exception ex)
        {
            _log?.Invoke($"open_files: could not open '{path}': {ex.Message}");
            return null;
        }
    }

    public void ConfigureDecompiler(DecompilerService decompiler)
    {
        // The tool service shares the app workspace, whose Decompiler already carries app prefs.
        // Ensure VB conversion can resolve loaded assemblies too.
        try
        {
            decompiler.ReferenceAssemblyProvider ??= () => _main.Workspace.Assemblies.Select(a => a.Path).ToArray();
        }
        catch { }
    }

    public T InvokeOnUiThread<T>(Func<T> action)
    {
        if (Dispatcher.UIThread.CheckAccess())
            return action();
        return Dispatcher.UIThread.Invoke(action);
    }

    public void ApplyRename(LoadedAssembly assembly, int token, Action rename, Action rollback, string operation)
    {
        InvokeOnUiThread(() =>
        {
            try
            {
                rename();
            }
            catch
            {
                try { rollback(); } catch { }
                throw;
            }
            try
            {
                assembly.RefreshTree();
                _main.Explorer.RefreshFromWorkspace(_main.Workspace.Assemblies);
                _main.OnPropertyChangedPublic(nameof(MainWindowViewModel.CurrentAssembly));
            }
            catch (Exception ex)
            {
                _log?.Invoke($"{operation} UI refresh warning: {ex.Message}");
            }
            RefreshDecompiledViews(assembly, operation);
            return true;
        });
    }

    public void RefreshTreeNode(LoadedAssembly assembly, int token, string operation)
    {
        try
        {
            InvokeOnUiThread(() =>
            {
                assembly.RefreshTree();
                _main.Explorer.RefreshFromWorkspace(_main.Workspace.Assemblies);
                return true;
            });
        }
        catch (Exception ex)
        {
            _log?.Invoke($"{operation} tree refresh warning: {ex.Message}");
        }
    }

    public void RefreshDecompiledViews(LoadedAssembly assembly, string operation)
    {
        try
        {
            Dispatcher.UIThread.Post(() =>
            {
                try
                {
                    _main.RefreshOpenDocumentsAfterMcpEditAsync(assembly).GetAwaiter();
                }
                catch (Exception ex)
                {
                    _log?.Invoke($"{operation} document refresh warning: {ex.Message}");
                }
            });
        }
        catch (Exception ex)
        {
            _log?.Invoke($"{operation} document refresh warning: {ex.Message}");
        }
    }

    public void Log(string message) => _log?.Invoke(message);
}
