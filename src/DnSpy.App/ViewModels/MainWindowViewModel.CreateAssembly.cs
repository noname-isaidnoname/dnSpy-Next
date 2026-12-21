using DnSpy.Core;

namespace DnSpy.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    /// <summary>Raised when File → Create Assembly… / Create NetModule… asks the shell to show its dialog.</summary>
    public event EventHandler<CreateAssemblyDialogRequest>? CreateAssemblyDialogRequested;

    public sealed record CreateAssemblyDialogRequest(bool NetModule);

    public AsyncRelayCommand CreateAssemblyCommand { get; private set; } = null!;
    public AsyncRelayCommand CreateNetModuleCommand { get; private set; } = null!;

    private void InitializeCreateAssemblyCommands()
    {
        CreateAssemblyCommand = new AsyncRelayCommand(() => CreateNewModuleFromDialogAsync(netModule: false));
        CreateNetModuleCommand = new AsyncRelayCommand(() => CreateNewModuleFromDialogAsync(netModule: true));
    }

    private async Task CreateNewModuleFromDialogAsync(bool netModule)
    {
        var kind = netModule ? "NetModule" : "Assembly";
        if (CreateAssemblyDialogRequested is not null)
        {
            CreateAssemblyDialogRequested.Invoke(this, new CreateAssemblyDialogRequest(netModule));
            return;
        }

        // Fallback for hosts without a dialog view (headless/custom shells): prompt for name and path.
        var extension = netModule ? ".netmodule" : ".dll";
        var suggestedName = netModule ? "NewModule" : "NewAssembly";
        var name = await _dialogs.PromptAsync(
            $"Create {kind}",
            $"{kind} name:",
            suggestedName,
            "Simple name (no path)");
        if (name is null)
        {
            StatusMessage = $"{kind} creation cancelled.";
            return;
        }
        string suggestedPath;
        try
        {
            suggestedPath = Path.GetFullPath(Path.Combine(Directory.GetCurrentDirectory(), (name ?? "").Trim() + extension));
        }
        catch
        {
            suggestedPath = suggestedName + extension;
        }
        var path = await _dialogs.PromptAsync(
            $"Create {kind}",
            "Output path (virtual until saved):",
            suggestedPath,
            "Path");
        if (path is null)
        {
            StatusMessage = $"{kind} creation cancelled.";
            return;
        }
        await CreateNewModuleAsync(name ?? "", string.IsNullOrWhiteSpace(path) ? null : path, netModule);
    }

    /// <summary>Creates an empty in-memory assembly and adds it to the explorer.</summary>
    public Task<LoadedAssembly?> CreateAssemblyAsync(string name, string? path = null) =>
        CreateNewModuleAsync(name, path, netModule: false);

    /// <summary>Creates an empty in-memory netmodule and adds it to the explorer.</summary>
    public Task<LoadedAssembly?> CreateNetModuleAsync(string name, string? path = null) =>
        CreateNewModuleAsync(name, path, netModule: true);

    private async Task<LoadedAssembly?> CreateNewModuleAsync(string name, string? path, bool netModule)
    {
        var kind = netModule ? "NetModule" : "Assembly";
        SetBusy(true, $"Creating {kind.ToLowerInvariant()}…");
        StatusMessage = $"Creating {kind} {name}…";
        try
        {
            var assembly = await Task.Run(() => netModule
                ? Workspace.CreateNetModule(name, path)
                : Workspace.CreateAssembly(name, path));
            var root = Explorer.AddAssembly(assembly, expandRoot: true);
            if (root.Children.Count > 0 && !root.Children[0].IsPlaceholder)
                root.Children[0].ExpandAndLoad();
            root.IsSelected = true;
            Explorer.SelectedNode = root;
            RestoreBookmarksForAssembly(assembly);
            var message = $"Created {kind} '{assembly.Name}' in memory at {assembly.Path}. Use Save Assembly As or Save Module to write it.";
            Output.Add(message, OutputLevel.Success);
            StatusMessage = message;
            OnPropertyChanged(nameof(CurrentAssembly));
            OnPropertyChanged(nameof(HasModifiedDocumentsOrAssemblies));
            UpdateWindowTitle();
            RaiseCommandStates();
            return assembly;
        }
        catch (Exception ex)
        {
            var message = $"Failed to create {kind} '{name}': {ex.Message}";
            Output.Add(message, OutputLevel.Error);
            StatusMessage = message;
            await _dialogs.ShowMessageAsync($"Create {kind}", message, isError: true);
            return null;
        }
        finally
        {
            SetBusy(false, "");
        }
    }
}
