using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using DnSpy.App.Automation;
using DnSpy.App.Services;
using DnSpy.App.ViewModels;
using DnSpy.App.Views;
using DnSpy.Core;

namespace DnSpy.App;

public partial class App : Application
{
    private SingleInstanceService? _singleInstance;

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
        Localization.EnsureResources();
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            StartupProfiler.Mark("app: framework initialization started");
            var options = Program.Options;
            var (profileDirectory, isTemporaryProfile) = AutomationProfile.Resolve(options);
            var settingsService = new SettingsService(profileDirectory, options.SettingsFilePath);
            LegacySettingsImportResult? importResult = null;
            AppSettings initialSettings;
            if (!string.IsNullOrWhiteSpace(options.ImportSettingsPath))
            {
                importResult = settingsService.ImportLegacySettings(options.ImportSettingsPath!);
                Console.WriteLine(importResult.Summary);
                foreach (var warning in importResult.Warnings)
                    Console.Error.WriteLine($"warning: {warning}");
                initialSettings = settingsService.Load();
            }
            else
            {
                initialSettings = settingsService.Load();
            }
            var automaticLegacyImport = importResult is null ? settingsService.LastLegacyImport : null;
            ThemeManager.LoadThemes(profileDirectory);
            ThemeManager.ShowAllThemes = initialSettings.ShowAllThemes;
            ThemeManager.RefreshHighContrastDecision(initialSettings.ShowAllThemes.ToString());
            if (!ThemeManager.Apply(initialSettings.Theme) &&
                !Enum.TryParse<ThemeKind>(initialSettings.Theme, ignoreCase: true, out _))
                ThemeManager.Apply(ThemeKind.Dark);
            if (!string.IsNullOrWhiteSpace(options.Culture))
                CultureService.Apply(options.Culture);
            else
                CultureService.Apply(initialSettings.UICulture);

            var window = new MainWindow();
            StartupProfiler.Mark("app: MainWindow constructed");
            IFileDialogService dialogs = options.HasAutomation || options.ScreenshotPath is not null
                ? new HeadlessDialogService()
                : new AvaloniaFileDialogService(window);
            var extraExtensionDirs = string.IsNullOrWhiteSpace(options.ExtensionDirectory)
                ? null
                : new[] { options.ExtensionDirectory! };
            var viewModel = new MainWindowViewModel(settingsService, dialogs, extraExtensionDirs, suppressStartupRestore: !options.LoadFiles);
            if (importResult is not null)
            {
                viewModel.StatusMessage = importResult.Summary;
                viewModel.Output.Add(importResult.Summary, importResult.Imported ? OutputLevel.Success : OutputLevel.Warning, "Settings");
                foreach (var warning in importResult.Warnings)
                    viewModel.Output.Add(warning, OutputLevel.Warning, "Settings");
            }
            if (automaticLegacyImport is { Imported: true } automaticImport)
            {
                viewModel.Output.Add($"Imported legacy dnSpy settings from {automaticImport.SourcePath}.", OutputLevel.Info, "Settings");
            }
            StartupProfiler.Mark("app: MainWindowViewModel constructed");
            window.DataContext = viewModel;
            StartupProfiler.Mark("app: DataContext assigned");

            if (options.Width is not null || options.Height is not null)
                window.HasExplicitWindowSize = true;
            if (options.Width is { } width)
                window.Width = width;
            if (options.Height is { } height)
                window.Height = height;

            desktop.MainWindow = window;
            var runner = new AutomationRunner(window, viewModel);

            // Start the Unix-domain-socket listener when single-instance mode is active.
            if (!options.Multiple && !options.HasAutomation && options.ScreenshotPath is null &&
                !initialSettings.AllowMoreThanOneInstance && !isTemporaryProfile)
            {
                try
                {
                    _singleInstance = new SingleInstanceService();
                    _singleInstance.Start(async forwardedArgs =>
                    {
                        await Dispatcher.UIThread.InvokeAsync(async () =>
                        {
                            try
                            {
                                var forwarded = AppOptions.Parse(forwardedArgs ?? Array.Empty<string>());
                                if (forwarded.Files.Count == 0 && forwarded.Select is null && forwarded.Search is null &&
                                    forwarded.SearchFor is null && forwarded.Analyze is null && forwarded.Find is null &&
                                    forwarded.MetadataAssembly is null && forwarded.ModuleAssembly is null &&
                                    forwarded.ExportDirectory is null && !forwarded.ShowSettings && !forwarded.NewTab)
                                {
                                    forwarded.LoadFiles = false;
                                }
                                await viewModel.ApplyCommandLineOptionsAsync(forwarded);
                                if (forwarded.Activate)
                                {
                                    if (window.WindowState == Avalonia.Controls.WindowState.Minimized)
                                        window.WindowState = Avalonia.Controls.WindowState.Normal;
                                    window.Activate();
                                }
                            }
                            catch (Exception ex)
                            {
                                Console.Error.WriteLine($"Could not process forwarded command line: {ex.Message}");
                            }
                        });
                    });
                }
                catch
                {
                    _singleInstance?.Dispose();
                    _singleInstance = null;
                }
            }

            window.Opened += async (_, _) =>
            {
                StartupProfiler.Mark("app: window Opened");
                Dispatcher.UIThread.Post(
                    () => StartupProfiler.Mark("app: first post-open dispatcher pass"),
                    DispatcherPriority.Render);
                if (options.HasAutomation)
                {
                    var exitCode = await runner.RunScriptAsync(options.AutomationScript!);
                    if (!options.AutomationNoExit)
                        desktop.Shutdown(exitCode);
                }
                else if (options.HasDirectActions)
                {
                    var exitCode = await runner.RunDirectAsync(options);
                    if (options.ScreenshotPath is not null || options.CloseAfterActions)
                        desktop.Shutdown(exitCode);
                }
            };

            desktop.Exit += (_, _) =>
            {
                viewModel.SaveSettings();
                _singleInstance?.Dispose();
                _singleInstance = null;
                if (isTemporaryProfile)
                {
                    try
                    {
                        Directory.Delete(profileDirectory, recursive: true);
                    }
                    catch
                    {
                        // best effort cleanup
                    }
                }
            };
        }

        base.OnFrameworkInitializationCompleted();
    }
}
