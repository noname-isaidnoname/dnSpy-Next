using System.Collections.ObjectModel;
using System.Windows.Input;
using DnSpy.App.Automation;
using DnSpy.App.Services;
using DnSpy.Extensions;
using DnSpy.Core;

namespace DnSpy.App.ViewModels;

/// <summary>Top-of-window information bar (update notices, extension load errors, warnings).</summary>
public sealed class InfoBarItem : ObservableObject
{
    private bool _isVisible = true;
    public string Id { get; init; } = Guid.NewGuid().ToString("N");
    public string Title { get; init; } = "";
    public string Message { get; init; } = "";
    public string IconHint { get; init; } = "StatusInformation";
    public bool IsError { get; init; }
    public string? ActionText { get; init; }
    public ICommand? ActionCommand { get; init; }
    public object? ActionParameter { get; init; }
    public string? SecondaryActionText { get; init; }
    public ICommand? SecondaryActionCommand { get; init; }
    public object? SecondaryActionParameter { get; init; }
    public string? WarningId { get; init; }
    public ICommand? CloseCommand { get; init; }
    public bool HasAction => ActionCommand is not null && !string.IsNullOrWhiteSpace(ActionText);
    public Avalonia.Media.Imaging.Bitmap? Icon => Services.IconProvider.Get(IconHint);
    public bool HasSecondaryAction => SecondaryActionCommand is not null && !string.IsNullOrWhiteSpace(SecondaryActionText);
    public bool IsVisible
    {
        get => _isVisible;
        set => SetProperty(ref _isVisible, value);
    }
}

public sealed partial class MainWindowViewModel
{
    private bool _startupReported;

    public ObservableCollection<InfoBarItem> InfoBars { get; } = new();
    public ObservableCollection<string> AutoLoadedDependencyPaths { get; } = new();

    public InfoBarItem? LatestUpdateInfoBar { get; private set; }
    public UpdateInfo? LatestAvailableUpdate { get; private set; }

    public RelayCommand DismissInfoBarCommand { get; private set; } = null!;
    public AsyncRelayCommand CheckForUpdatesCommand { get; private set; } = null!;
    public AsyncRelayCommand OpenLatestReleaseCommand { get; private set; } = null!;
    public RelayCommand IgnoreUpdateCommand { get; private set; } = null!;
    public RelayCommand ClearAllWarningsCommand { get; private set; } = null!;
    public RelayCommand ResetIgnoredUpdatesCommand { get; private set; } = null!;
    public RelayCommand SetCultureCommand { get; private set; } = null!;

    public event EventHandler<string>? RequestOpenUrl;
    public event EventHandler<(int? Pid, string? ProcessName)>? DebugAttachRequested;
    public event EventHandler? RestartAsAdministratorStarted;
    public RelayCommand RestartAsAdministratorCommand { get; private set; } = null!;
    public IWindowsElevationService ElevationService { get; set; } = new DefaultWindowsElevationService();
    public bool IsRestartAsAdministratorVisible => ElevationService.IsCommandVisible;

    private void InitializeInfoBars()
    {
        DismissInfoBarCommand = new RelayCommand(p =>
        {
            if (p is InfoBarItem item)
                DismissInfoBar(item);
            else if (p is string id)
                DismissInfoBar(id);
        });
        CheckForUpdatesCommand = new AsyncRelayCommand(() => CheckForUpdatesAsync(manual: true));
        OpenLatestReleaseCommand = new AsyncRelayCommand(p => OpenUrlAsync(p as string ?? UpdateService.LatestReleaseUrl));
        IgnoreUpdateCommand = new RelayCommand(p => IgnoreUpdate(p as string));
        ClearAllWarningsCommand = new RelayCommand(ClearAllWarnings);
        ResetIgnoredUpdatesCommand = new RelayCommand(ResetIgnoredUpdates);
        SetCultureCommand = new RelayCommand(p => SetCulture(p as string));
        RestartAsAdministratorCommand = new RelayCommand(() => { _ = RestartAsAdministratorAsync(); });

        InfoBars.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasInfoBars));
    }

    private async Task RestartAsAdministratorAsync()
    {
        var elevation = ElevationService;
        if (elevation is null || !elevation.IsSupported)
        {
            ReportRestartFailure(Localization.T("Restart as Administrator is only supported on Windows."), showWarning: true);
            return;
        }
        try
        {
            if (HasModifiedDocumentsOrAssemblies)
            {
                var canClose = await DocumentSaver.AskUserToSaveIfModifiedAsync(AllDocuments.ToList(), Workspace.Assemblies.ToList());
                if (!canClose)
                {
                    StatusMessage = Localization.T("Restart as Administrator canceled.");
                    return;
                }
            }
            var result = elevation.RestartElevated();
            if (!result.Success)
            {
                ReportRestartFailure(result.Message, showWarning: !result.Canceled);
                return;
            }
            if (result.Started)
            {
                StatusMessage = result.Message;
                RestartAsAdministratorStarted?.Invoke(this, EventArgs.Empty);
            }
        }
        catch (Exception ex)
        {
            ReportRestartFailure(Localization.T("Could not restart as Administrator: ") + ex.Message, showWarning: true);
        }
    }

    private void ReportRestartFailure(string message, bool showWarning)
    {
        StatusMessage = message;
        if (showWarning)
            Output.Add(message, OutputLevel.Warning, "Application");
    }

    public bool HasInfoBars => InfoBars.Any(b => b.IsVisible);

    public async Task ApplyCommandLineOptionsAsync(AppOptions options)
    {
        if (options is null)
            return;
        if (!string.IsNullOrWhiteSpace(options.Culture))
        {
            if (CultureService.Apply(options.Culture))
            {
                _settingsService.Current.UICulture = CultureService.CurrentCode;
                OnPropertyChanged(nameof(CurrentCultureCode));
            }
            else
            {
                StatusMessage = string.Format(Localization.T("Unknown culture: {0}"), options.Culture);
                Output.Add(string.Format(Localization.T("Unknown culture: {0}"), options.Culture), OutputLevel.Warning, "Application");
            }
        }
        if (!string.IsNullOrWhiteSpace(options.Theme))
        {
            if (!ApplyTheme(options.Theme))
            {
                StatusMessage = string.Format(Localization.T("Unknown theme: {0}"), options.Theme);
                Output.Add(string.Format(Localization.T("Unknown theme: {0}"), options.Theme), OutputLevel.Warning, "Application");
            }
        }
        if (!string.IsNullOrWhiteSpace(options.Language))
        {
            if (DecompilerLanguageUi.TryParseLanguage(options.Language, out var parsedLanguage))
            {
                SelectedLanguageIndex = parsedLanguage.ToLanguageIndex();
                _settingsService.Current.Language = parsedLanguage.ToString();
            }
            else
            {
                StatusMessage = string.Format(Localization.T("Unknown language: {0}"), options.Language);
                Output.Add(string.Format(Localization.T("Unknown language: {0}"), options.Language), OutputLevel.Warning, "Application");
            }
        }
        if (options.FullScreen is { } fullScreen)
            SetFullScreen(fullScreen);
        if (options.LoadFiles && options.Files.Count > 0)
            await OpenAssemblyPathsAsync(options.Files);
        if (options.NewTab)
            NewTab();
        foreach (var spec in options.ShowToolWindows)
            ApplyToolWindowCliSpec(spec, show: true);
        foreach (var spec in options.HideToolWindows)
            ApplyToolWindowCliSpec(spec, show: false);
        bool showSearch = false;
        if (!string.IsNullOrWhiteSpace(options.SearchFor) &&
            AppOptions.TryMapSearchForKind(options.SearchFor, out var searchKind))
        {
            Search.KindIndex = searchKind;
            showSearch = true;
        }
        if (!string.IsNullOrWhiteSpace(options.SearchIn) &&
            AppOptions.TryMapSearchInScope(options.SearchIn, out var searchScope))
        {
            Search.ScopeIndex = searchScope;
            showSearch = true;
        }
        if (options.Search is { Length: > 0 } search)
        {
            Search.Query = search;
            showSearch = true;
        }
        if (showSearch)
        {
            ShowBottomDock(BottomDockTab.Search);
            if (!string.IsNullOrWhiteSpace(Search.Query))
                await RunSearchAsync();
        }
        if (options.Select is { Length: > 0 } select)
            await SelectByCliTextAsync(select);
        if (options.MetadataAssembly is not null)
            await OpenMetadataFromCliAsync(options.MetadataAssembly);
        if (options.ModuleAssembly is not null)
            await OpenModuleFromCliAsync(options.ModuleAssembly);
        if (options.Analyze is { Length: > 0 } analyze)
        {
            var target = FindCliNode(analyze);
            if (target is not null)
                await AnalyzeNodeAsync(target);
            else
                StatusMessage = string.Format(Localization.T("Analyze target not found: {0}"), analyze);
        }
        if (options.Find is { Length: > 0 } find)
        {
            if (ActiveDocument is { } doc)
            {
                doc.FindQuery = find;
                doc.OpenFind();
            }
            else
                StatusMessage = Localization.T("Open a document before using --find.");
        }
        if (options.ExportDirectory is { Length: > 0 } export)
            await ExportToDirectoryAsync(export);
        if (options.ShowSettings)
        {
            SettingsRequestedPageKey = options.SettingsPageKey;
            SettingsRequested?.Invoke(this, EventArgs.Empty);
        }
        if (options.HasWindowsJitArguments)
        {
            var jitResult = JitDebugService.Process(options);
            foreach (var jitWarning in jitResult.Warnings)
                Output.Add(jitWarning, OutputLevel.Warning, "Application");
            foreach (var jitMessage in jitResult.Messages)
                Output.Add(jitMessage, OutputLevel.Info, "Application");
            if (jitResult.Warnings.Count > 0)
                StatusMessage = jitResult.Warnings[0];
            else if (jitResult.Messages.Count > 0)
                StatusMessage = jitResult.Messages[^1];
        }
        if (options.DebugAttachPid is { } pid || !string.IsNullOrWhiteSpace(options.DebugAttachProcess))
        {
            if (FindExtension<IDebuggerExtension>() is null)
            {
                var message = options.DebugAttachPid is { } p
                    ? string.Format(Localization.T("Cannot attach to process {0}: the Debugger extension is not available."), p)
                    : string.Format(Localization.T("Cannot attach to process '{0}': the Debugger extension is not available."), options.DebugAttachProcess);
                StatusMessage = message;
                Output.Add(message, OutputLevel.Warning, "Application");
            }
            else
            {
                DebugAttachRequested?.Invoke(this, (options.DebugAttachPid, options.DebugAttachProcess));
            }
        }
        if (options.ShowStartupTime)
            ReportStartupTime();
        OnPropertyChanged(nameof(HasRecentFiles));
        OnPropertyChanged(nameof(HasNoRecentFiles));
    }

    private T? FindExtension<T>() where T : class, IDnSpyExtension => _extensionHost.Registry.Get<T>();

    private void ApplyToolWindowCliSpec(string spec, bool show)
    {
        if (string.IsNullOrWhiteSpace(spec))
            return;
        var parts = spec.Split('!', 2);
        var id = parts[0].Trim();
        var item = FindToolWindow(id);
        if (item is null)
        {
            StatusMessage = string.Format(Localization.T("Unknown tool window: {0}"), id);
            return;
        }
        if (parts.Length == 2)
        {
            var loc = parts[1].Trim().ToLowerInvariant();
            var side = loc switch
            {
                "l" or "left" => ToolWindowSide.Left,
                "r" or "right" => ToolWindowSide.Right,
                "t" or "top" => ToolWindowSide.Top,
                "b" or "bottom" => ToolWindowSide.Bottom,
                _ => item.Side,
            };
            item.Side = side;
        }
        if (show)
            ShowToolWindow(item.Id);
        else
            HideToolWindow(item.Id);
    }

    private async Task SelectByCliTextAsync(string text)
    {
        var node = FindCliNode(text);
        if (node is null)
        {
            StatusMessage = string.Format(Localization.T("Target not found: {0}"), text);
            Output.Add(string.Format(Localization.T("Target not found: {0}"), text), OutputLevel.Warning, "Application");
            return;
        }
        if (IsEntityNode(node))
            await OpenEntityAsync(node.Assembly, node, SelectedLanguage);
        else
            await OpenNodeAsync(node);
    }

    private AssemblyTreeNode? FindCliNode(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;
        var normalized = text.Trim();
        foreach (var assembly in Workspace.Assemblies)
        {
            var node = assembly.EnumerateAllNodes().FirstOrDefault(n =>
                string.Equals(n.FullName, normalized, StringComparison.Ordinal) ||
                string.Equals(n.FullName, normalized.Replace("::", "."), StringComparison.Ordinal) ||
                string.Equals(n.Name, normalized, StringComparison.Ordinal));
            if (node is not null)
                return node;
            if (normalized.Contains("::", StringComparison.Ordinal))
            {
                var parts = normalized.Split("::", 2);
                var type = assembly.FindTypeNode(parts[0]);
                if (type is not null)
                {
                    var member = type.GetChildren().FirstOrDefault(c =>
                        string.Equals(c.Name, parts[1], StringComparison.Ordinal) ||
                        string.Equals(c.DisplayName, parts[1], StringComparison.Ordinal) ||
                        (c.FullName ?? "").EndsWith("::" + parts[1], StringComparison.Ordinal));
                    if (member is not null)
                        return member;
                }
            }
        }
        return null;
    }

    private async Task OpenMetadataFromCliAsync(string nameOrPath)
    {
        LoadedAssembly? assembly = null;
        if (!string.IsNullOrWhiteSpace(nameOrPath))
        {
            if (File.Exists(nameOrPath))
            {
                await OpenAssemblyAsync(nameOrPath, showErrors: false);
                assembly = Workspace.FindByPath(nameOrPath);
            }
            else
            {
                assembly = Workspace.Assemblies.FirstOrDefault(a =>
                    string.Equals(a.Name, nameOrPath, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(a.FileName, nameOrPath, StringComparison.OrdinalIgnoreCase));
            }
        }
        assembly ??= CurrentAssembly;
        if (assembly is not null)
            await OpenMetadataAsync(assembly);
    }

    private async Task OpenModuleFromCliAsync(string nameOrPath)
    {
        LoadedAssembly? assembly = null;
        if (!string.IsNullOrWhiteSpace(nameOrPath))
        {
            if (File.Exists(nameOrPath))
            {
                await OpenAssemblyAsync(nameOrPath, showErrors: false);
                assembly = Workspace.FindByPath(nameOrPath);
            }
            else
            {
                assembly = Workspace.Assemblies.FirstOrDefault(a =>
                    string.Equals(a.Name, nameOrPath, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(a.FileName, nameOrPath, StringComparison.OrdinalIgnoreCase));
            }
        }
        assembly ??= CurrentAssembly;
        if (assembly is not null)
            await OpenModuleAsync(assembly, SelectedLanguage);
    }

    public void ReportStartupTime()
    {
        if (_startupReported)
            return;
        _startupReported = true;
        var elapsed = StartupProfiler.Elapsed;
        var message = string.Format(Localization.T("Startup time: {0:0} ms"), elapsed.TotalMilliseconds);
        StatusMessage = message;
        Output.Add(message, OutputLevel.Info, "Application");
    }

    // ---------------------------------------------------------------------
    // Info bars / updates / culture / warnings
    // ---------------------------------------------------------------------

    public InfoBarItem AddInfoBar(string title, string message, string? actionText = null, ICommand? action = null,
        object? actionParameter = null, string? warningId = null, bool isError = false,
        string? secondaryActionText = null, ICommand? secondaryAction = null, object? secondaryActionParameter = null)
    {
        if (!string.IsNullOrWhiteSpace(warningId) &&
            _settingsService.Current.IgnoredUpdateWarnings.Contains(warningId, StringComparer.OrdinalIgnoreCase))
            return new InfoBarItem { IsVisible = false };
        var item = new InfoBarItem
        {
            Title = title,
            Message = message,
            ActionText = actionText,
            ActionCommand = action,
            ActionParameter = actionParameter,
            SecondaryActionText = secondaryActionText,
            SecondaryActionCommand = secondaryAction,
            SecondaryActionParameter = secondaryActionParameter,
            WarningId = warningId,
            IsError = isError,
            IconHint = isError ? "StatusError" : "StatusInformation",
            CloseCommand = DismissInfoBarCommand,
        };
        InfoBars.Add(item);
        OnPropertyChanged(nameof(HasInfoBars));
        return item;
    }

    public void DismissInfoBar(InfoBarItem? item)
    {
        if (item is null)
            return;
        InfoBars.Remove(item);
        OnPropertyChanged(nameof(HasInfoBars));
    }

    public void DismissInfoBar(string? id)
    {
        var item = InfoBars.FirstOrDefault(b => string.Equals(b.Id, id, StringComparison.Ordinal));
        if (item is not null)
            DismissInfoBar(item);
    }

    public void IgnoreUpdate(string? version)
    {
        var v = string.IsNullOrWhiteSpace(version) ? LatestAvailableUpdate?.Version : version;
        if (!string.IsNullOrWhiteSpace(v))
        {
            _settingsService.Current.IgnoredUpdateVersion = v;
            SaveSettings();
        }
        if (LatestUpdateInfoBar is not null)
        {
            InfoBars.Remove(LatestUpdateInfoBar);
            LatestUpdateInfoBar = null;
        }
        OnPropertyChanged(nameof(HasInfoBars));
    }

    public void ClearAllWarnings()
    {
        _settingsService.Current.IgnoredUpdateWarnings.Clear();
        _settingsService.Current.IgnoredUpdateVersion = "";
        foreach (var item in InfoBars.Where(b => b.WarningId is not null).ToList())
            InfoBars.Remove(item);
        SaveSettings();
        StatusMessage = Localization.T("Cleared all ignored warnings.");
        OnPropertyChanged(nameof(HasInfoBars));
    }

    public void ResetIgnoredUpdates()
    {
        _settingsService.Current.IgnoredUpdateVersion = "";
        _settingsService.Current.IgnoredUpdateWarnings.Clear();
        SaveSettings();
        StatusMessage = Localization.T("Reset ignored updates and warnings.");
    }

    public async Task CheckForUpdatesAsync(bool manual)
    {
        var result = await new UpdateService().CheckForUpdatesAsync();
        if (!result.Success)
        {
            var msg = string.Format(Localization.T("Update check failed: {0}"), result.Error);
            StatusMessage = msg;
            Output.Add(msg, OutputLevel.Warning, "Application");
            if (manual)
                await _dialogs.ShowMessageAsync(Localization.T("Check for Updates"), msg, isError: true);
            return;
        }
        var info = result.Info!;
        if (!result.IsNewer)
        {
            StatusMessage = string.Format(Localization.T("dnSpy Next is up to date (v{0})."), UpdateService.CurrentVersion);
            if (manual)
                await _dialogs.ShowMessageAsync(Localization.T("Check for Updates"), string.Format(Localization.T("You are running the latest version (v{0})."), UpdateService.CurrentVersion));
            return;
        }
        LatestAvailableUpdate = info;
        if (string.Equals(_settingsService.Current.IgnoredUpdateVersion, info.Version, StringComparison.OrdinalIgnoreCase))
        {
            StatusMessage = string.Format(Localization.T("Update v{0} is available (ignored)."), info.Version);
            if (manual)
                await _dialogs.ShowMessageAsync(Localization.T("Check for Updates"), string.Format(Localization.T("A newer version v{0} is available.\n{1}"), info.Version, info.HtmlUrl));
            return;
        }
        ShowUpdateInfoBar(info);
        if (manual)
            StatusMessage = string.Format(Localization.T("Update v{0} is available."), info.Version);
    }

    private void ShowUpdateInfoBar(UpdateInfo info)
    {
        if (LatestUpdateInfoBar is not null)
            InfoBars.Remove(LatestUpdateInfoBar);
        LatestUpdateInfoBar = AddInfoBar(
            string.Format(Localization.T("Update available: v{0}"), info.Version),
            string.IsNullOrWhiteSpace(info.ReleaseName) ? string.Format(Localization.T("A new dnSpyEx release is available ({0})."), info.TagName) : info.ReleaseName,
            actionText: Localization.T("Open Release"),
            action: OpenLatestReleaseCommand,
            actionParameter: info.HtmlUrl,
            warningId: null,
            secondaryActionText: Localization.T("Ignore"),
            secondaryAction: IgnoreUpdateCommand,
            secondaryActionParameter: info.Version);
    }

    public void SetCulture(string? code)
    {
        var normalized = (code ?? "").Trim();
        if (CultureService.Apply(normalized))
        {
            _settingsService.Current.UICulture = CultureService.CurrentCode;
            SaveSettings();
            OnPropertyChanged(nameof(CurrentCultureCode));
            StatusMessage = string.IsNullOrEmpty(CultureService.CurrentCode)
                ? Localization.T("UI language set to operating system default.")
                : string.Format(Localization.T("UI language set to {0}."), CultureService.CurrentCulture.NativeName);
        }
    }

    public Task OpenUrlAsync(string url)
    {
        if (string.IsNullOrWhiteSpace(url))
            return Task.CompletedTask;
        RequestOpenUrl?.Invoke(this, url);
        return Task.CompletedTask;
    }

    private async Task StartupTasksAsync()
    {
        if (_settingsService.Current.ShowStartupTime)
            ReportStartupTime();
        // Extension load errors surface as dismissible info bars.
        foreach (var error in _extensionHost.LoadErrors.Take(5))
        {
            AddInfoBar(Localization.T("Extension load error"), error.Replace('\n', ' '), warningId: "extension-load:" + error.GetHashCode().ToString("X8"),
                isError: true);
        }
        if (_settingsService.Current.CheckForUpdatesOnStartup)
        {
            try { await CheckForUpdatesAsync(manual: false); }
            catch { }
        }
    }
}
