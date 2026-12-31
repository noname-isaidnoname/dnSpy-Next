using System.Collections.ObjectModel;
using System.Reflection;
using System.Text;
using Avalonia.Threading;
using DnSpy.App.ViewModels;
using DnSpy.Core;
using DnSpy.Extensions;

namespace DnSpy.App.Services;

/// <summary>Application-side host that discovers native extensions and exposes host services and contribution registries.</summary>
public sealed class ExtensionHost : IExtensionHost
{
    private static readonly string[] KnownExtensionAssemblies =
    [
        "DnSpy.Extension.Analyzer",
        "DnSpy.Extension.AsmEditor",
        "DnSpy.Extension.BamlDecompiler",
        "DnSpy.Extension.Debugger",
        "DnSpy.Extension.Examples",
        "DnSpy.Extension.Mcp",
        "DnSpy.Extension.Scripting",
        "DnSpy.Extension.StringSearcher",
    ];

    private readonly Action<string, OutputLevel> _log;
    private readonly List<ExtensionFeature> _features = new();
    private readonly Dictionary<string, JsonExtensionSettings> _settings = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<Type, object> _services = new();
    private readonly List<string> _loadErrors = new();
    private readonly List<string> _extraDirectories = new();
    private AssemblyWorkspace? _workspace;
    private IFileDialogService? _dialogs;
    private Func<LoadedAssembly?>? _activeAssembly;
    private Func<AssemblyTreeNode?>? _selectedNode;
    private Func<string, Task>? _setClipboard;
    private Func<Task<string?>>? _getClipboard;
    private Action<string, OutputLevel, string>? _outputSink;
    private object? _viewModel;
    private MainWindowViewModel? _owner;
    private LegacyExtensionHost? _legacyHost;
    private readonly List<LegacyDecompilerDescriptor> _legacyDecompilers = new();
    private readonly HashSet<string> _openToolWindows = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<LegacyKeyBinding> _legacyKeyBindings = new();
    private sealed record LegacyKeyBinding(Avalonia.Input.Key Key, Avalonia.Input.KeyModifiers Modifiers, Func<bool> CanExecute, Action Execute, string Description);
    internal MainWindowViewModel? OwnerViewModel => _owner;
    public IReadOnlyList<LegacyDecompilerDescriptor> LegacyDecompilers => _legacyDecompilers;

    public ExtensionHost(Action<string, OutputLevel> log, string? profileDirectory = null)
    {
        _log = log ?? throw new ArgumentNullException(nameof(log));
        ProfileDirectory = profileDirectory;
    }

    /// <summary>Called by the main view model once constructed so extension host callbacks reach the workspace.</summary>
    public void AttachOwner(MainWindowViewModel owner)
    {
        _viewModel = owner;
        _owner = owner;
    }

    public string AppVersion => ProductInfo.Version;
    public ExtensionRegistry Registry { get; private set; } = new();
    public ObservableCollection<ExtensionInfo> Extensions { get; } = new();
    public ObservableCollection<ExtensionLoadFailure> FailedExtensions { get; } = new();
    public IReadOnlyList<ExtensionFeature> Features => _features;
    public ObservableCollection<ExtensionCommand> Commands { get; } = new();
    public ObservableCollection<ExtensionMenuItem> MenuItems { get; } = new();
    public ObservableCollection<ExtensionPanelContribution> Panels { get; } = new();
    public ObservableCollection<IAppSettingsPageProvider> SettingsPages { get; } = new();
    public ObservableCollection<ExtensionToolWindow> ToolWindows { get; } = new();
    public ObservableCollection<ExtensionTreeColorizer> TreeColorizers { get; } = new();
    public ObservableCollection<ExtensionToolBarItem> ToolBarItems { get; } = new();
    public ObservableCollection<ExtensionContextMenuEntry> ContextMenuItems { get; } = new();
    public static Func<AssemblyTreeNode, string?>? GlobalNodeColorizer { get; private set; }
    public static Func<AssemblyTreeNode, bool>? GlobalNodeUnderline { get; private set; }
    public string? ProfileDirectory { get; private set; }
    public string? ExtraExtensionDirectory { get; set; }
    public IExtensionWorkspace? Workspace => _workspace is null ? null : new HostWorkspace(_workspace, _activeAssembly, _selectedNode);
    public event EventHandler? ContributionsChanged;
    /// <summary>Raised when an extension asks the shell to show a tool window id; the shell hosts it in its docking model.</summary>
    public event EventHandler<string>? ToolWindowOpenRequested;
    public event EventHandler<string>? ToolWindowCloseRequested;
    public event EventHandler<System.ComponentModel.CancelEventArgs>? MainWindowClosing;
    public event EventHandler? MainWindowClosed;
    public string? ActiveToolWindowId { get; private set; }
    public bool IsAppLoaded { get; private set; }
    public bool HasDialogService => _dialogs is not null;
    public IFileDialogService? DialogService => _dialogs;

    public bool RaiseMainWindowClosing(System.ComponentModel.CancelEventArgs args)
    {
        MainWindowClosing?.Invoke(this, args);
        return args.Cancel;
    }

    public void RaiseMainWindowClosed() => MainWindowClosed?.Invoke(this, EventArgs.Empty);

    public void NotifyContributionsChanged() => ContributionsChanged?.Invoke(this, EventArgs.Empty);

    public void RegisterLegacyKeyBinding(Avalonia.Input.Key key, Avalonia.Input.KeyModifiers modifiers, Func<bool> canExecute, Action execute, string description)
    {
        if (key == Avalonia.Input.Key.None)
            return;
        _legacyKeyBindings.RemoveAll(b => b.Key == key && b.Modifiers == modifiers);
        _legacyKeyBindings.Add(new LegacyKeyBinding(key, modifiers, canExecute, execute, description));
    }

    public bool TryExecuteLegacyKeyBinding(Avalonia.Input.Key key, Avalonia.Input.KeyModifiers modifiers)
    {
        for (int i = _legacyKeyBindings.Count - 1; i >= 0; i--)
        {
            var binding = _legacyKeyBindings[i];
            if (binding.Key != key || binding.Modifiers != modifiers)
                continue;
            try
            {
                if (binding.CanExecute())
                {
                    binding.Execute();
                    return true;
                }
            }
            catch (Exception ex)
            {
                Log(string.Format(Localization.T("Classic key binding '{0}' failed: {1}"), binding.Description, ex.Message), ExtensionLogLevel.Error);
            }
            return true;
        }
        return false;
    }

    public bool CloseToolWindow(string id)
    {
        if (string.IsNullOrWhiteSpace(id))
            return false;
        var known = ToolWindows.Any(t => string.Equals(t.Id, id, StringComparison.OrdinalIgnoreCase)) ||
                    Panels.Any(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase)) ||
                    _openToolWindows.Contains(id);
        if (!known)
            return false;
        _openToolWindows.Remove(id);
        if (string.Equals(ActiveToolWindowId, id, StringComparison.OrdinalIgnoreCase))
            ActiveToolWindowId = null;
        ToolWindowCloseRequested?.Invoke(this, id);
        return true;
    }

    public bool IsToolWindowShown(string id) =>
        !string.IsNullOrWhiteSpace(id) && _openToolWindows.Contains(id);

    /// <summary>Sets the profile directory used for per-extension JSON settings.</summary>
    public void SetProfileDirectory(string directory)
    {
        ProfileDirectory = directory;
    }

    public IReadOnlyList<string> LoadErrors =>
        _loadErrors
            .Concat(FailedExtensions.Select(f => f.DisplayText + "\n" + f.ExceptionText))
            .Distinct()
            .ToArray();

    public void AddExtraDirectory(string directory)
    {
        if (string.IsNullOrWhiteSpace(directory))
            return;
        ExtraExtensionDirectory = directory;
        if (!_extraDirectories.Contains(directory, StringComparer.OrdinalIgnoreCase))
            _extraDirectories.Add(directory);
    }

    /// <summary>Supplies app services used by extension host adapters.</summary>
    public void Configure(
        AssemblyWorkspace workspace,
        IFileDialogService? dialogs = null,
        Func<LoadedAssembly?>? activeAssembly = null,
        Func<AssemblyTreeNode?>? selectedNode = null,
        Action<string, OutputLevel, string>? outputSink = null,
        Func<string, Task>? setClipboard = null,
        Func<Task<string?>>? getClipboard = null,
        object? viewModel = null)
    {
        _workspace = workspace;
        _dialogs = dialogs;
        _activeAssembly = activeAssembly;
        _selectedNode = selectedNode;
        _outputSink = outputSink;
        _setClipboard = setClipboard;
        _getClipboard = getClipboard;
        _viewModel = viewModel;
        if (viewModel is MainWindowViewModel owner)
            _owner = owner;
    }

    public void RegisterService(object service)
    {
        if (service is null)
            return;
        _services[service.GetType()] = service;
        foreach (var iface in service.GetType().GetInterfaces())
            _services[iface] = service;
    }

    public void RegisterFeature(ExtensionFeature feature) => _features.Add(feature);

    public void Log(string message, ExtensionLogLevel level = ExtensionLogLevel.Info)
    {
        var outputLevel = level switch
        {
            ExtensionLogLevel.Success => OutputLevel.Success,
            ExtensionLogLevel.Warning => OutputLevel.Warning,
            ExtensionLogLevel.Error => OutputLevel.Error,
            _ => OutputLevel.Info,
        };
        _log(message, outputLevel);
    }

    public void WriteOutput(string message, ExtensionLogLevel level = ExtensionLogLevel.Info, string source = "Extensions")
    {
        if (_outputSink is not null)
        {
            var outputLevel = level switch
            {
                ExtensionLogLevel.Success => OutputLevel.Success,
                ExtensionLogLevel.Warning => OutputLevel.Warning,
                ExtensionLogLevel.Error => OutputLevel.Error,
                _ => OutputLevel.Info,
            };
            _outputSink(message, outputLevel, source);
            return;
        }
        Log(message, level);
    }

    private readonly HashSet<string> _localDisabled = new(StringComparer.OrdinalIgnoreCase);

    public bool SetExtensionEnabled(string extensionId, bool enabled)
    {
        if (string.IsNullOrWhiteSpace(extensionId))
            return false;
        if (enabled)
            _localDisabled.Remove(extensionId);
        else
            _localDisabled.Add(extensionId);
        if (_viewModel is MainWindowViewModel vm)
        {
            var list = vm.Settings.DisabledExtensions;
            list.RemoveAll(x => string.Equals(x, extensionId, StringComparison.OrdinalIgnoreCase));
            if (!enabled)
                list.Add(extensionId);
        }
        return true;
    }

    public void Reload() => Discover();
    public void NotifyAppLoaded()
    {
        IsAppLoaded = true;
        Registry.NotifyAppLoaded(this);
        try { _legacyHost?.NotifyAppLoaded(); } catch { }
    }
    public void Shutdown()
    {
        Registry.NotifyShutdown(this);
        try { _legacyHost?.NotifyShutdown(); } catch { }
    }
    public void SaveLegacySettings()
    {
        try { _legacyHost?.SaveSettings(); } catch { }
    }
    internal void RegisterLegacyDecompiler(LegacyDecompilerDescriptor descriptor)
    {
        _legacyDecompilers.Add(descriptor);
        var commandId = "legacy-decompiler:" + descriptor.UniqueGuid.ToString("D") + ":" + descriptor.ExtensionId;
        var title = string.Format(Localization.T("Decompile with {0}"), descriptor.Name);
        RegisterCommand(new ExtensionCommand(commandId, title, () =>
        {
            var vm = _owner;
            if (vm is null)
                return;
            var node = vm.Explorer?.SelectedNode is { IsPlaceholder: false } selected ? selected.Node : null;
            var assembly = node?.Assembly ?? vm.CurrentAssembly;
            if (assembly is null)
            {
                Log(string.Format(Localization.T("Select an assembly before using the classic decompiler '{0}'."), descriptor.Name), ExtensionLogLevel.Warning);
                return;
            }
            _ = vm.OpenLegacyDecompiledAsync(descriptor, assembly, node);
        }, () => _owner?.CurrentAssembly is not null || (_owner?.Explorer?.SelectedNode is { IsPlaceholder: false }),
            null, descriptor.ExtensionId));
        RegisterMenuItem(new ExtensionMenuItem(descriptor.ExtensionId, "View/Legacy Decompilers/" + descriptor.Name, commandId, null, null, 0));
    }

    public bool IsExtensionEnabled(string extensionId)
    {
        if (string.IsNullOrWhiteSpace(extensionId))
            return true;
        if (_localDisabled.Contains(extensionId))
            return false;
        return !_disabledProvider().Contains(extensionId, StringComparer.OrdinalIgnoreCase);
    }

    private IReadOnlyList<string> _disabledProvider()
    {
        if (_viewModel is MainWindowViewModel vm)
            return vm.Settings.DisabledExtensions;
        return Array.Empty<string>();
    }

    public IExtensionSettings GetSettings(string extensionId)
    {
        lock (_settings)
        {
            if (_settings.TryGetValue(extensionId, out var existing))
                return existing;
            var profile = ProfileDirectory ?? Path.Combine(Path.GetTempPath(), "dnspy-next-profile");
            var safe = string.Concat((extensionId ?? "extension").Select(c => char.IsLetterOrDigit(c) || c is '.' or '-' or '_' ? c : '_'));
            var settings = new JsonExtensionSettings(Path.Combine(profile, "extensions", safe + ".json"), extensionId);
            _settings[extensionId ?? ""] = settings;
            return settings;
        }
    }

    public void RegisterCommand(ExtensionCommand command) => Commands.Add(command);
    public void RegisterMenuItem(ExtensionMenuItem item) => MenuItems.Add(item);
    public void RegisterToolBarItem(ExtensionToolBarItem item) => ToolBarItems.Add(item);
    public void RegisterContextMenuItem(ExtensionContextMenuEntry item) => ContextMenuItems.Add(item);
    public void RegisterPanel(ExtensionPanelContribution panel)
    {
        if (!Panels.Any(p => string.Equals(p.Id, panel.Id, StringComparison.OrdinalIgnoreCase)))
            Panels.Add(panel);
    }
    public void RegisterSettingsPage(IAppSettingsPageProvider page)
    {
        if (page is not null && !SettingsPages.Contains(page))
            SettingsPages.Add(page);
    }
    public void RegisterToolWindow(ExtensionToolWindow window)
    {
        if (window is null)
            return;
        ToolWindows.Add(window);
        // Also expose the tool window through the dock-panel registry so a docking shell can host
        // extension tool windows through one contribution model.
        if (!Panels.Any(p => string.Equals(p.Id, window.Id, StringComparison.OrdinalIgnoreCase)))
        {
            Panels.Add(new ExtensionPanelContribution(
                window.ExtensionId,
                window.Id,
                window.Title,
                "Right",
                window.CreateContent));
        }
    }

    /// <summary>
    /// Opens an extension tool window by id through the host dock. This is the single public entry
    /// point for extension tool windows; the shell may handle <see cref="ToolWindowOpenRequested"/>
    /// with its docking model while this branch maps the id to the generic dock-panel tab.
    /// </summary>
    public bool OpenToolWindow(string id)
    {
        if (string.IsNullOrWhiteSpace(id))
            return false;
        var known = ToolWindows.Any(t => string.Equals(t.Id, id, StringComparison.OrdinalIgnoreCase)) ||
                    Panels.Any(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase));
        if (!known)
            return false;
        ActiveToolWindowId = id;
        _openToolWindows.Add(id);
        ToolWindowOpenRequested?.Invoke(this, id);
        return true;
    }
    public void RegisterTreeColorizer(ExtensionTreeColorizer colorizer)
    {
        TreeColorizers.Add(colorizer);
        var previous = GlobalNodeColorizer;
        GlobalNodeColorizer = node => colorizer.ColorForNode(node) ?? previous?.Invoke(node);
        var prevUnderline = GlobalNodeUnderline;
        GlobalNodeUnderline = node => colorizer.Underline?.Invoke(node) == true || prevUnderline?.Invoke(node) == true;
    }

    public void RunOnUIThread(Action action)
    {
        if (Dispatcher.UIThread.CheckAccess())
            action();
        else
            Dispatcher.UIThread.Invoke(action);
    }

    public T RunOnUIThread<T>(Func<T> func) =>
        Dispatcher.UIThread.CheckAccess() ? func() : Dispatcher.UIThread.Invoke(func);

    public object? GetService(Type serviceType)
    {
        if (serviceType is null)
            return null;
        if (_services.TryGetValue(serviceType, out var service))
            return service;
        if (serviceType.IsInstanceOfType(this))
            return this;
        if (_workspace is not null && serviceType.IsInstanceOfType(_workspace))
            return _workspace;
        if (_workspace is not null && serviceType == typeof(DecompilerService))
            return _workspace.Decompiler;
        if (_dialogs is not null && serviceType.IsInstanceOfType(_dialogs))
            return _dialogs;
        if (_viewModel is not null && serviceType.IsInstanceOfType(_viewModel))
            return _viewModel;
        return null;
    }

    public async Task ShowMessageAsync(string message, string title = "dnSpy Next", bool isError = false)
    {
        if (_dialogs is not null)
            await _dialogs.ShowMessageAsync(title, message, isError);
        else
            Log(message, isError ? ExtensionLogLevel.Error : ExtensionLogLevel.Info);
    }

    public async Task<bool> ShowConfirmAsync(string message, string title = "dnSpy Next")
    {
        if (_dialogs is not null)
            return await _dialogs.ConfirmAsync(title, message);
        return false;
    }

    public async Task<string?> ShowInputAsync(string title, string prompt, string? defaultValue = null)
    {
        if (_dialogs is not null)
            return await _dialogs.PromptAsync(title, prompt, defaultValue ?? "");
        return null;
    }

    public async Task<string?> ShowInputValidatedAsync(string title, string prompt, string? defaultValue, Func<string, string?>? verifier)
    {
        if (_dialogs is not null)
            return await _dialogs.PromptValidatedAsync(title, prompt, defaultValue ?? "", verifier);
        return null;
    }

    public async Task<dnSpy.Contracts.App.MsgBoxButton> ShowMessageBoxAsync(string title, string message, dnSpy.Contracts.App.MsgBoxButton buttons)
    {
        if (_dialogs is not null)
            return await _dialogs.ShowMessageBoxAsync(title, message, buttons);
        Log(message, buttons.HasFlag(dnSpy.Contracts.App.MsgBoxButton.OK) && !buttons.HasFlag(dnSpy.Contracts.App.MsgBoxButton.Cancel) ? ExtensionLogLevel.Info : ExtensionLogLevel.Warning);
        return buttons.HasFlag(dnSpy.Contracts.App.MsgBoxButton.OK) ? dnSpy.Contracts.App.MsgBoxButton.OK :
            buttons.HasFlag(dnSpy.Contracts.App.MsgBoxButton.Yes) ? dnSpy.Contracts.App.MsgBoxButton.Yes :
            buttons.HasFlag(dnSpy.Contracts.App.MsgBoxButton.No) ? dnSpy.Contracts.App.MsgBoxButton.No :
            dnSpy.Contracts.App.MsgBoxButton.Cancel;
    }

    public async Task<string?> PickOpenFileAsync(string title, string? filter = null)
    {
        if (_dialogs is not null)
        {
            var files = await _dialogs.PickFilesAsync(title);
            return files is { Length: > 0 } ? files[0] : null;
        }
        return null;
    }

    public async Task<string?> PickSaveFileAsync(string title, string defaultFileName, string extension)
    {
        if (_dialogs is not null)
            return await _dialogs.PickSaveFileAsync(title, defaultFileName, extension);
        return null;
    }

    public Task SetClipboardTextAsync(string text)
    {
        if (_setClipboard is not null)
            return _setClipboard(text);
        return Task.CompletedTask;
    }

    public Task<string?> GetClipboardTextAsync() =>
        _getClipboard is not null ? _getClipboard() : Task.FromResult<string?>(null);

    /// <summary>Re-runs extension discovery (Reload button / startup).</summary>
    public void Discover() => Discover(null);

    public void Discover(string? extraDirectory)
    {
        if (!string.IsNullOrWhiteSpace(extraDirectory))
            ExtraExtensionDirectory = extraDirectory;
        _loadErrors.Clear();
        var assemblies = new List<Assembly> { typeof(ExtensionHost).Assembly };
        foreach (var name in KnownExtensionAssemblies)
        {
            try
            {
                var assembly = Assembly.Load(new AssemblyName(name));
                if (!assemblies.Contains(assembly))
                    assemblies.Add(assembly);
            }
            catch (Exception ex)
            {
                var message = string.Format(Localization.T("Extension assembly '{0}' is not available: {1}"), name, ex.Message);
                _loadErrors.Add(message);
                Log(message, ExtensionLogLevel.Warning);
            }
        }

        var baseDir = AppContext.BaseDirectory;
        foreach (var file in Directory.EnumerateFiles(baseDir, "DnSpy.Extension.*.dll", SearchOption.TopDirectoryOnly))
        {
            try
            {
                var assemblyName = AssemblyName.GetAssemblyName(file);
                if (assemblies.Any(a => string.Equals(a.GetName().Name, assemblyName.Name, StringComparison.OrdinalIgnoreCase)))
                    continue;
                assemblies.Add(Assembly.Load(assemblyName));
            }
            catch (Exception ex)
            {
                var message = string.Format(Localization.T("Could not load extension '{0}': {1}"), Path.GetFileName(file), ex.Message);
                _loadErrors.Add(message);
                Log(message, ExtensionLogLevel.Warning);
            }
        }

        var legacyAssemblyPaths = new List<string>();
        var previous = Registry;
        var registry = new ExtensionRegistry();
        // Clear contribution registries; re-discover publishes them freshly.
        _features.Clear();
        Commands.Clear();
        MenuItems.Clear();
        Panels.Clear();
        SettingsPages.Clear();
        ToolWindows.Clear();
        TreeColorizers.Clear();
        ToolBarItems.Clear();
        ContextMenuItems.Clear();
        _openToolWindows.Clear();
        _legacyKeyBindings.Clear();
        GlobalNodeColorizer = null;
        GlobalNodeUnderline = null;
        Extensions.Clear();
        FailedExtensions.Clear();

        var scanDirs = new List<string> { baseDir };
        var externalDirectory = Path.Combine(baseDir, "extensions");
        if (Directory.Exists(externalDirectory))
            scanDirs.Add(externalDirectory);
        var envDir = Environment.GetEnvironmentVariable("DNSPY_EXTENSION_DIRECTORY");
        if (!string.IsNullOrWhiteSpace(envDir))
            scanDirs.Add(envDir);
        if (!string.IsNullOrWhiteSpace(ExtraExtensionDirectory))
            scanDirs.Add(ExtraExtensionDirectory);
        foreach (var extra in _extraDirectories)
        {
            try
            {
                if (!Directory.Exists(extra))
                {
                    var message = string.Format(Localization.T("Extra extension directory not found: {0}"), extra);
                    _loadErrors.Add(message);
                    Log(message, ExtensionLogLevel.Warning);
                    continue;
                }
                if (!scanDirs.Contains(extra, StringComparer.OrdinalIgnoreCase))
                    scanDirs.Add(extra);
            }
            catch (Exception ex)
            {
                var message = string.Format(Localization.T("Failed to scan extension directory '{0}': {1}"), extra, ex.Message);
                _loadErrors.Add(message);
                Log(message, ExtensionLogLevel.Warning);
            }
        }
        var legacyFiles = CollectClassicExtensionFiles(baseDir, scanDirs);
        registry.Discover(this, assemblies, baseDir, scanDirs.Skip(1).ToArray());
        Registry = registry;

        foreach (var info in registry.Extensions.OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase))
            Extensions.Add(info);
        foreach (var failure in registry.Failures)
            FailedExtensions.Add(failure);

        // Classic dnSpy extensions (.x.dll + dnSpy.Contracts.* + MEF) load through the compatibility host.
        try { _legacyHost?.NotifyShutdown(); } catch { }
        _legacyDecompilers.Clear();
        _legacyHost = new LegacyExtensionHost(this);
        try
        {
            _legacyHost.Discover(legacyFiles, scanDirs);
            // Remove failures recorded by the native registry for files that were loaded as classic extensions.
            foreach (var info in _legacyHost.Extensions)
            {
                if (string.IsNullOrEmpty(info.AssemblyPath))
                    continue;
                for (int i = FailedExtensions.Count - 1; i >= 0; i--)
                {
                    if (string.Equals(FailedExtensions[i].AssemblyPath, info.AssemblyPath, StringComparison.OrdinalIgnoreCase))
                        FailedExtensions.RemoveAt(i);
                }
            }
        }
        catch (Exception ex)
        {
            _loadErrors.Add(string.Format(Localization.T("Classic extension host failed: {0}"), ex.Message));
            Log(string.Format(Localization.T("Classic extension host failed: {0}"), ex), ExtensionLogLevel.Warning);
        }
        ContributionsChanged?.Invoke(this, EventArgs.Empty);
    }

    private static List<string> CollectClassicExtensionFiles(string baseDir, IReadOnlyList<string> scanDirs)
    {
        var files = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void AddDir(string? dir, bool includeSubdirs)
        {
            if (string.IsNullOrWhiteSpace(dir))
                return;
            try
            {
                if (!Directory.Exists(dir))
                    return;
                foreach (var file in Directory.EnumerateFiles(dir, "*.x.dll", SearchOption.TopDirectoryOnly))
                {
                    var full = Path.GetFullPath(file);
                    if (seen.Add(full))
                        files.Add(full);
                }
                if (includeSubdirs)
                {
                    foreach (var sub in Directory.EnumerateDirectories(dir))
                    {
                        foreach (var file in Directory.EnumerateFiles(sub, "*.x.dll", SearchOption.TopDirectoryOnly))
                        {
                            var full = Path.GetFullPath(file);
                            if (seen.Add(full))
                                files.Add(full);
                        }
                    }
                }
            }
            catch { }
        }
        // Classic dnSpy layout: <bin>/*.x.dll, <bin>/Extensions/*.x.dll and <bin>/Extensions/<sub>/*.x.dll.
        AddDir(baseDir, includeSubdirs: false);
        AddDir(Path.Combine(baseDir, "Extensions"), includeSubdirs: true);
        foreach (var dir in scanDirs)
        {
            AddDir(dir, includeSubdirs: false);
            AddDir(Path.Combine(dir, "Extensions"), includeSubdirs: true);
        }
        return files;
    }

    public T? Get<T>() where T : class, IDnSpyExtension => Registry.Get<T>();

    public IEnumerable<T> GetAll<T>() where T : class, IDnSpyExtension => Registry.GetAll<T>();

    public string FormatSummary()
    {
        var sb = new StringBuilder();
        sb.AppendLine(string.Format(Localization.T("Loaded extensions: {0}"), Extensions.Count));
        if (FailedExtensions.Count > 0)
            sb.AppendLine(string.Format(Localization.T("Failed extensions: {0}"), FailedExtensions.Count));
        foreach (var extension in Extensions)
        {
            sb.AppendLine();
            sb.AppendLine($"{extension.Name}  v{extension.Version}  [{extension.Id}]" + (extension.Enabled ? "" : Localization.T(" (disabled)")));
            sb.AppendLine($"  {extension.Description}");
            if (!string.IsNullOrEmpty(extension.AssemblyPath))
                sb.AppendLine(string.Format(Localization.T("  Path: {0}"), extension.AssemblyPath));
            foreach (var feature in extension.Features)
                sb.AppendLine($"  • {feature.Title} — {feature.Description}");
        }
        if (FailedExtensions.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine(Localization.T("Failed extensions:"));
            foreach (var failure in FailedExtensions)
                sb.AppendLine($"  {failure.DisplayText}");
        }
        return sb.ToString();
    }

    private sealed class HostWorkspace : IExtensionWorkspace
    {
        private readonly AssemblyWorkspace _workspace;
        private readonly Func<LoadedAssembly?>? _active;
        private readonly Func<AssemblyTreeNode?>? _selected;

        public HostWorkspace(AssemblyWorkspace workspace, Func<LoadedAssembly?>? active, Func<AssemblyTreeNode?>? selected)
        {
            _workspace = workspace;
            _active = active;
            _selected = selected;
        }

        public IReadOnlyList<LoadedAssembly> Assemblies => _workspace.Assemblies;
        public LoadedAssembly? ActiveAssembly => _active?.Invoke();
        public AssemblyTreeNode? SelectedNode => _selected?.Invoke();
    }
}
