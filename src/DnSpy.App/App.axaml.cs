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
            var options = Program.Options;
            var (profileDirectory, isTemporaryProfile) = AutomationProfile.Resolve(options);
            var settingsService = new SettingsService(profileDirectory);
            var window = new MainWindow();
            IFileDialogService dialogs = options.HasAutomation || options.HasDirectActions
                ? new HeadlessDialogService()
                : new AvaloniaFileDialogService(window);
            var viewModel = new MainWindowViewModel(settingsService, dialogs);
            window.DataContext = viewModel;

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
