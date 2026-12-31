using System.Collections.ObjectModel;
using System.Text.RegularExpressions;
using Avalonia.Threading;
using DnSpy.App.Services;
using DnSpy.Core;
using DnSpy.Extensions;
using DnSpy.Extension.Mcp;

namespace DnSpy.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    private StringSearcherPanelViewModel? _stringSearcher;

    public StringSearcherPanelViewModel StringSearcher => _stringSearcher ??= new StringSearcherPanelViewModel(this);

    private void InitializePanelExtensions()
    {
        _ = StringSearcher;
        ShowStringSearcherDockCommand = new RelayCommand(() =>
        {
            ShowBottomDock(BottomDockTab.StringSearcher);
            StringSearcher.SetScopeFromSelection();
            if (!StringSearcher.HasSearched)
                _ = StringSearcher.StartSearchIfNotStartedAsync();
        });
        ShowVisualBasicReplCommand = new RelayCommand(() => ShowToolWindow(ToolWindowIds.ReplVb));
        foreach (var line in _settingsService.Current.McpLogMessages)
            McpLog.Add(line);
    }

    public RelayCommand ShowVisualBasicReplCommand { get; private set; } = null!;

    // ---- MCP in-app HTTP host ----
    private readonly SemaphoreSlim _mcpSwitchGate = new(1, 1);
    private InAppMcpHost? _inAppMcpHost;
    private string? _mcpRunningKey;

    public ObservableCollection<string> McpLog { get; } = new();
    public string McpLogText => string.Join(Environment.NewLine, McpLog);
    public InAppMcpHost? McpHttpHost => _inAppMcpHost;
    public bool IsMcpServerRunning => _inAppMcpHost?.IsRunning == true;
    public string McpServerStatus => _inAppMcpHost?.IsRunning == true
        ? string.Format(Localization.T("Running on {0}"), _inAppMcpHost.Endpoint)
        : (Settings.McpEnabled ? Localization.T("Starting…") : Localization.T("Stopped"));

    public void AppendMcpLog(string message)
    {
        void Append()
        {
            McpLog.Add(message);
            while (McpLog.Count > 200)
                McpLog.RemoveAt(0);
            _settingsService.Current.McpLogMessages = McpLog.ToList();
            OnPropertyChanged(nameof(McpLogText));
            OnPropertyChanged(nameof(McpServerStatus));
            OnPropertyChanged(nameof(IsMcpServerRunning));
        }
        if (Dispatcher.UIThread.CheckAccess())
            Append();
        else
            Dispatcher.UIThread.Post(Append);
    }

    public void ApplyMcpSettings()
    {
        _ = RestartMcpHostAccordingToSettingsAsync();
    }

    public async Task RestartMcpHostAccordingToSettingsAsync()
    {
        await _mcpSwitchGate.WaitAsync().ConfigureAwait(true);
        try
        {
            var s = _settingsService.Current;
            var desiredKey = $"{s.McpEnabled}|{s.McpHost}|{s.McpPort}";
            if (!s.McpEnabled)
            {
                if (_inAppMcpHost is not null)
                {
                    await _inAppMcpHost.StopAsync().ConfigureAwait(true);
                    _inAppMcpHost.LogReceived -= OnMcpHostLog;
                    _inAppMcpHost = null;
                    _mcpRunningKey = null;
                    AppendMcpLog(Localization.T("MCP server disabled"));
                }
                OnPropertyChanged(nameof(McpServerStatus));
                OnPropertyChanged(nameof(IsMcpServerRunning));
                return;
            }
            if (_inAppMcpHost?.IsRunning == true && _mcpRunningKey == desiredKey)
                return;
            if (_inAppMcpHost is not null)
            {
                await _inAppMcpHost.StopAsync().ConfigureAwait(true);
                _inAppMcpHost.LogReceived -= OnMcpHostLog;
                _inAppMcpHost = null;
            }
            var host = new InAppMcpHost(this, AppendMcpLog);
            host.LogReceived += OnMcpHostLog;
            try
            {
                await host.StartAsync(s.McpHost, s.McpPort).ConfigureAwait(true);
                _inAppMcpHost = host;
                _mcpRunningKey = desiredKey;
                AppendMcpLog(string.Format(Localization.T("MCP HTTP server started: {0}"), host.Endpoint));
                var mcpExt = _extensionHost.Get<IMcpExtension>() as McpExtension;
                mcpExt?.AttachTransport(
                    _ => _inAppMcpHost is null ? Task.CompletedTask : _inAppMcpHost.StartAsync(s.McpHost, s.McpPort),
                    () => _inAppMcpHost is null ? Task.CompletedTask : _inAppMcpHost.StopAsync(),
                    () => _inAppMcpHost?.Endpoint);
            }
            catch (Exception ex)
            {
                try { await host.StopAsync().ConfigureAwait(true); } catch { }
                AppendMcpLog(string.Format(Localization.T("MCP HTTP server failed to start: {0}"), ex.Message));
            }
            OnPropertyChanged(nameof(McpServerStatus));
            OnPropertyChanged(nameof(IsMcpServerRunning));
        }
        finally
        {
            _mcpSwitchGate.Release();
        }
    }

    private void OnMcpHostLog(object? sender, string message) => AppendMcpLog(message);

    public async Task StopMcpHostAsync()
    {
        await _mcpSwitchGate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_inAppMcpHost is not null)
            {
                await _inAppMcpHost.StopAsync().ConfigureAwait(false);
                _inAppMcpHost.LogReceived -= OnMcpHostLog;
                _inAppMcpHost = null;
                _mcpRunningKey = null;
            }
        }
        finally
        {
            _mcpSwitchGate.Release();
        }
    }

    public void NotifyAppLoadedExtensions()
    {
        try { _extensionHost.NotifyAppLoaded(); } catch { }
        ApplyMcpSettings();
    }

    public void ShutdownExtensions()
    {
        try { SaveSettings(); } catch { }
        try { StopMcpHostAsync().GetAwaiter().GetResult(); } catch { }
        try { _extensionHost.Shutdown(); } catch { }
    }

    /// <summary>Synchronous open used by MCP open_files on the UI thread (no async-over-sync deadlock).</summary>
    public LoadedAssembly? OpenDocumentForMcp(string path)
    {
        var existing = Workspace.FindByPath(path);
        if (existing is not null)
            return existing;
        var assembly = Workspace.LoadAssembly(path, CreateAssemblyLoadOptions());
        try
        {
            Explorer.RefreshFromWorkspace(Workspace.Assemblies);
            OnPropertyChanged(nameof(CurrentAssembly));
            RaiseCommandStates();
        }
        catch { }
        Output.Add(string.Format(Localization.T("Opened {0} (MCP)."), assembly.Name), OutputLevel.Info);
        StatusMessage = string.Format(Localization.T("Opened {0}"), assembly.Name);
        return assembly;
    }

    public void OnPropertyChangedPublic(string propertyName) => OnPropertyChanged(propertyName);

    public Task RefreshOpenDocumentsAfterMcpEditAsync(LoadedAssembly assembly)
    {
        try { return RefreshOpenDecompilerDocumentsAsync(); }
        catch { return Task.CompletedTask; }
    }

    public RelayCommand ShowStringSearcherDockCommand { get; private set; } = null!;

    public AnalysisReport AnalyzeReport(AssemblyTreeNode node, CancellationToken cancellationToken = default)
    {
        var extension = _extensionHost.Get<IAnalyzerExtension>();
        return extension is not null
            ? extension.AnalyzeReport(Workspace, node, cancellationToken)
            : CoreExtensionFallbacks.Analyzer.AnalyzeReport(Workspace, node, cancellationToken);
    }

    public async Task<AnalysisReport?> AnalyzeReportForItemAsync(AnalysisItem item, CancellationToken cancellationToken = default)
    {
        if (item is null || item.Token == 0)
            return null;
        var node = AssemblyTreeLookup.FindNodeByToken(item.Assembly, item.Token);
        if (node is null)
            return null;
        try
        {
            return await Task.Run(() => AnalyzeReport(node, cancellationToken), cancellationToken);
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        catch
        {
            return null;
        }
    }


    /// <summary>Analyzes multiple explorer-selected nodes, adding one deduped root per entity.</summary>
    public async Task AnalyzeNodesAsync(IEnumerable<AssemblyTreeNode> nodes)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var node in nodes ?? Enumerable.Empty<AssemblyTreeNode>())
        {
            if (node is null)
                continue;
            var key = BuildAnalysisKey(node);
            if (!seen.Add(key))
                continue;
            await AnalyzeNodeAsync(node);
        }
    }

    public async Task RerunAnalysisRootAsync(AnalysisRootViewModel root)
    {
        if (root is null)
            return;
        AssemblyTreeNode? node = null;
        if (!string.IsNullOrEmpty(root.AssemblyId) && root.Token != 0)
        {
            var assembly = Workspace.Assemblies.FirstOrDefault(a => string.Equals(a.Id, root.AssemblyId, StringComparison.Ordinal));
            if (assembly is not null)
                node = AssemblyTreeLookup.FindNodeByToken(assembly, root.Token);
        }
        if (node is null)
        {
            // Resolve from the old title text as a best-effort fallback.
            var parts = root.Key.Split('|');
            if (parts.Length >= 3 && parts[2].StartsWith("0x", StringComparison.OrdinalIgnoreCase) &&
                int.TryParse(parts[2][2..], System.Globalization.NumberStyles.HexNumber, null, out var token))
            {
                var assembly = Workspace.Assemblies.FirstOrDefault(a => string.Equals(a.Id, parts[0], StringComparison.Ordinal));
                if (assembly is not null)
                    node = AssemblyTreeLookup.FindNodeByToken(assembly, token);
            }
        }
        if (node is null)
        {
            Analyzer.RemoveRoot(root);
            return;
        }
        try
        {
            var report = await Task.Run(() => AnalyzeReport(node));
            if (!Analyzer.Roots.Contains(root))
                return;
            Analyzer.AddReport(report, root.Key, node);
        }
        catch
        {
            // keep stale results when refresh fails
        }
    }

    /// <summary>Navigates to the exact statement/instruction that produced an analyzer reference.</summary>
    public async Task<bool> GoToAnalysisReferenceAsync(AnalysisItem item, bool newTab = false)
    {
        if (item is null || !item.IsLocal || item.Token == 0)
            return false;
        var node = AssemblyTreeLookup.FindNodeByToken(item.Assembly, item.Token);
        if (node is null)
        {
            Output.Add(string.Format(Localization.T("Analysis target 0x{0:X8} was not found in {1}."), item.Token, item.Assembly.Name), OutputLevel.Warning);
            return false;
        }
        if (item.ILOffset > 0)
        {
            if (await TryNavigateToOffsetAsync(item.Assembly, node, item.Token, item.ILOffset, newTab))
                return true;
        }
        await OpenEntityAsync(item.Assembly, node, SelectedLanguage, forceNewTab: newTab);
        return true;
    }

    public async Task<bool> GoToStringReferenceAsync(StringReferenceInfo info, bool newTab = false)
    {
        if (info is null)
            return false;
        var node = info.ContainerToken != 0
            ? AssemblyTreeLookup.FindNodeByToken(info.Assembly, info.ContainerToken)
            : null;
        if (node is null && info.ReferrerToken != 0)
            node = AssemblyTreeLookup.FindNodeByToken(info.Assembly, info.ReferrerToken);
        if (node is null)
        {
            if (info.Kind == StringReferenceKind.Attribute)
            {
                try
                {
                    var moduleDoc = await OpenModuleAsync(info.Assembly, DecompilerLanguage.IL);
                    if (moduleDoc is not null)
                        return true;
                }
                catch { }
            }
            Output.Add(string.Format(Localization.T("Containing member for string reference 0x{0:X8} was not found in {1}."), info.Token, info.Assembly.Name), OutputLevel.Warning);
            return false;
        }
        if (info.ILOffset > 0)
        {
            if (await TryNavigateToOffsetAsync(info.Assembly, node, info.ContainerToken, info.ILOffset, newTab))
                return true;
        }
        var doc = await OpenEntityAsync(info.Assembly, node, DecompilerLanguage.IL, forceNewTab: newTab);
        return doc is not null;
    }

    private async Task<bool> TryNavigateToOffsetAsync(LoadedAssembly assembly, AssemblyTreeNode node, int methodToken, int ilOffset, bool newTab)
    {
        // 1. Prefer C# decompiled document when a PDB/source mapping covers the offset.
        CodeDocumentViewModel? csharpDoc = null;
        try
        {
            csharpDoc = await OpenEntityAsync(assembly, node, DecompilerLanguage.CSharp, forceNewTab: newTab);
            if (csharpDoc is not null && csharpDoc.Kind == CodeDocumentKind.CSharp)
            {
                var map = await Task.Run(() => new DebugCodeMappingService().Build(csharpDoc, Workspace.Decompiler.Preferences));
                var candidates = map.Entries
                    .Where(e => e.ILOffset >= 0 && (e.MethodToken == 0 || e.ILOffset >= 0))
                    .Where(e => methodToken == 0 || e.MethodToken == 0 || e.MethodToken == methodToken)
                    .ToList();
                if (candidates.Count > 0)
                {
                    var best = candidates
                        .OrderBy(e => Math.Abs(e.ILOffset - ilOffset))
                        .ThenBy(e => e.ILOffset > ilOffset ? 1 : 0)
                        .FirstOrDefault();
                    if (best is not null && best.ILOffset >= 0)
                    {
                        csharpDoc.RequestCaretMove(best.DocumentStartLine, best.DocumentStartColumn);
                        StatusMessage = string.Format(Localization.T("Go to reference in code: line {0} (IL_{1:X4})"), best.DocumentStartLine, ilOffset);
                        return true;
                    }
                }
                // No PDB mapping: fall back to IL document below.
            }
        }
        catch
        {
            // fall through to IL navigation
        }

        // 2. IL document: locate the instruction line by its IL_XXXX offset.
        CodeDocumentViewModel? ilDoc = null;
        try
        {
            ilDoc = await OpenEntityAsync(assembly, node, DecompilerLanguage.IL, forceNewTab: newTab);
        }
        catch
        {
            return false;
        }
        if (ilDoc is null)
            return false;
        var lines = ilDoc.Text.Replace("\r\n", "\n").Split('\n');
        var needle = $"IL_{ilOffset:X4}";
        for (int i = 0; i < lines.Length; i++)
        {
            if (lines[i].Contains(needle, StringComparison.OrdinalIgnoreCase))
            {
                ilDoc.RequestCaretMove(i + 1, Math.Max(1, lines[i].IndexOf(needle, StringComparison.OrdinalIgnoreCase) + 1));
                StatusMessage = string.Format(Localization.T("Go to reference in code: line {0} ({1})"), i + 1, needle);
                return true;
            }
        }
        // If sequence-point/offset comments are hidden, fall back to member declaration line.
        ilDoc.RequestCaretMove(1, 1);
        return true;
    }
}
