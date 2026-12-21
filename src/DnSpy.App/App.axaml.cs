using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using DnSpy.App.Automation;
using DnSpy.App.Services;
using DnSpy.App.ViewModels;
using DnSpy.App.Views;
using DnSpy.Core;

namespace DnSpy.App;

public partial class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            StartupProfiler.Mark("app: framework initialization started");
            var options = Program.Options;
            var (profileDirectory, isTemporaryProfile) = AutomationProfile.Resolve(options);
            var settingsService = new SettingsService(profileDirectory);
            var initialSettings = settingsService.Load();
            if (Enum.TryParse<ThemeKind>(initialSettings.Theme, ignoreCase: true, out var initialTheme))
                ThemeManager.Apply(initialTheme);
            var window = new MainWindow();
            StartupProfiler.Mark("app: MainWindow constructed");
            IFileDialogService dialogs = options.HasAutomation || options.HasDirectActions
                ? new HeadlessDialogService()
                : new AvaloniaFileDialogService(window);
            var viewModel = new MainWindowViewModel(settingsService, dialogs);
            StartupProfiler.Mark("app: MainWindowViewModel constructed");
            window.DataContext = viewModel;
            StartupProfiler.Mark("app: DataContext assigned");

            if (options.Width is { } width)
                window.Width = width;
            if (options.Height is { } height)
                window.Height = height;
            if (options.Theme is not null && Enum.TryParse<ThemeKind>(options.Theme, ignoreCase: true, out var theme))
                viewModel.ApplyTheme(theme);
            if (options.Language is not null)
                viewModel.SelectedLanguageIndex = string.Equals(options.Language, "il", StringComparison.OrdinalIgnoreCase) ? 1 : 0;

            desktop.MainWindow = window;
            var runner = new AutomationRunner(window, viewModel);

            window.Opened += async (_, _) =>
            {
                StartupProfiler.Mark("app: window Opened");
                Avalonia.Threading.Dispatcher.UIThread.Post(
                    () => StartupProfiler.Mark("app: first post-open dispatcher pass"),
                    Avalonia.Threading.DispatcherPriority.Render);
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
