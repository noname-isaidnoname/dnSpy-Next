using DnSpy.Core;
using DnSpy.Core.Text;
using DnSpy.Extensions;

namespace DnSpy.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    private DebugProgramOptionsCache? _debuggerProgramOptionsCache;

    /// <summary>Returns the active Debugger window view-model (set by MainWindow; used by Modules/dialogs for Show in Memory).</summary>
    public Func<DebuggerWindowViewModel?>? ActiveDebuggerWindowProvider { get; set; }

    /// <summary>Opens the active Debugger window's Memory pane at a module address.</summary>
    public async Task<bool> ShowModuleInMemoryAsync(ulong address, string? moduleName = null, int? windowIndex = null, int byteCount = 256)
    {
        if (address == 0)
            return false;
        var vm = ActiveDebuggerWindowProvider?.Invoke();
        if (vm is null)
        {
            DebuggerWindowRequested?.Invoke(this, EventArgs.Empty);
            vm = ActiveDebuggerWindowProvider?.Invoke();
        }
        if (vm is null)
            return false;
        return await vm.ShowInModuleMemoryAsync(address, moduleName, windowIndex, byteCount).ConfigureAwait(true);
    }

    /// <summary>Shared Debug Program per-file options cache persisted in AppSettings (shared across windows).</summary>
    public DebugProgramOptionsCache DebuggerProgramOptionsCache
    {
        get
        {
            if (_debuggerProgramOptionsCache is not null)
                return _debuggerProgramOptionsCache;
            var cache = new DebugProgramOptionsCache();
            var settings = _settingsService.Current;
            var entries = new List<KeyValuePair<string, DebugProgramCachedOptions>>();
            foreach (var saved in settings.DebuggerProgramOptions ?? new List<SavedDebugProgramOptions>())
            {
                if (saved is null || string.IsNullOrWhiteSpace(saved.ProgramPath))
                    continue;
                Dictionary<string, string>? env = null;
                if (!string.IsNullOrWhiteSpace(saved.EnvironmentVariables))
                {
                    var parsed = EnvironmentStringParser.Parse(saved.EnvironmentVariables);
                    if (parsed.Success && parsed.Variables.Count > 0)
                    {
                        env = new Dictionary<string, string>(StringComparer.Ordinal);
                        foreach (var pair in parsed.Variables)
                            env[pair.Key] = pair.Value;
                    }
                }
                entries.Add(new KeyValuePair<string, DebugProgramCachedOptions>(
                    saved.ProgramPath,
                    new DebugProgramCachedOptions(
                        saved.Arguments,
                        saved.WorkingDirectory,
                        env,
                        Enum.IsDefined(typeof(DapBreakAtKind), saved.BreakAt) ? (DapBreakAtKind)saved.BreakAt : DapBreakAtKind.DontBreak,
                        saved.RuntimeVersion,
                        saved.EngineId ?? DebugProgramEngines.DotNet,
                        saved.UseHost,
                        saved.HostPath,
                        saved.HostArguments,
                        saved.ConnectionTimeoutSeconds)
                    {
                        ConnectionAddress = saved.ConnectionAddress,
                        ConnectionPort = saved.ConnectionPort,
                        ProcessIsSuspended = saved.ProcessIsSuspended,
                        MonoExecutablePath = saved.MonoExecutablePath,
                    }));
            }
            if (entries.Count > 0)
                cache.Load(entries);
            cache.OptionsStored += (programPath, options) => SaveDebuggerProgramOptions(programPath, options);
            _debuggerProgramOptionsCache = cache;
            return cache;
        }
    }

    private void SaveDebuggerProgramOptions(string programPath, DebugProgramCachedOptions options)
    {
        try
        {
            var settings = _settingsService.Current;
            string envText = "";
            if (options.EnvironmentVariables is { Count: > 0 })
            {
                var env = new EnvironmentVariablesViewModel();
                env.Load(options.EnvironmentVariables);
                envText = env.EnvironmentString;
            }
            var list = settings.DebuggerProgramOptions ?? new List<SavedDebugProgramOptions>();
            string fullPath = Path.GetFullPath(programPath);
            list.RemoveAll(o => string.Equals(SafeFullPath(o.ProgramPath), fullPath, StringComparison.Ordinal));
            list.Add(new SavedDebugProgramOptions
            {
                ProgramPath = fullPath,
                Arguments = options.Arguments,
                WorkingDirectory = options.WorkingDirectory,
                EnvironmentVariables = envText,
                BreakAt = (int)options.BreakAt,
                RuntimeVersion = options.RuntimeVersion,
                EngineId = options.EngineId,
                UseHost = options.UseHost,
                HostPath = options.HostPath,
                HostArguments = options.HostArguments,
                ConnectionTimeoutSeconds = options.ConnectionTimeoutSeconds,
                ConnectionAddress = options.ConnectionAddress,
                ConnectionPort = options.ConnectionPort,
                ProcessIsSuspended = options.ProcessIsSuspended,
                MonoExecutablePath = options.MonoExecutablePath,
            });
            if (list.Count > 200)
                list = list.Skip(list.Count - 200).ToList();
            settings.DebuggerProgramOptions = list;
            SaveSettings();
        }
        catch
        {
            // Settings persistence is best effort.
        }
    }

    private static string SafeFullPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return "";
        try
        {
            return Path.GetFullPath(path);
        }
        catch
        {
            return path;
        }
    }

    /// <summary>
    /// Opens a plain source file in a text document tab (used by debugger Go to Source Code / New Tab).
    /// Existing source documents are reused unless <paramref name="forceNewTab"/> is set.
    /// </summary>
    public async Task<CodeDocumentViewModel?> OpenSourceFileAsync(string filePath, int line = 1, bool forceNewTab = false)
    {
        if (string.IsNullOrWhiteSpace(filePath))
            return null;
        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(filePath);
        }
        catch
        {
            return null;
        }
        if (!File.Exists(fullPath))
            return null;
        string text;
        try
        {
            text = await File.ReadAllTextAsync(fullPath).ConfigureAwait(true);
        }
        catch
        {
            return null;
        }
        string key = "source|" + fullPath;
        if (_documentKeys.TryGetValue(key, out var existing) && existing is not null)
        {
            if (!forceNewTab)
            {
                ActivateDocument(existing);
                return existing;
            }
            CloseDocument(existing);
        }
        var assembly = CurrentAssembly ?? Workspace.Assemblies.FirstOrDefault();
        if (assembly is null)
            return null;
        var highlighted = await Task.Run(() => HighlightedDocument.Create(text, CodeLanguage.Text)).ConfigureAwait(true);
        var doc = new CodeDocumentViewModel(
            assembly,
            null,
            0,
            CodeDocumentKind.Resource,
            Path.GetFileName(fullPath),
            "ModuleFile",
            highlighted,
            TimeSpan.Zero);
        AddDocument(doc, key);
        ActivateDocument(doc);
        return doc;
    }
}
