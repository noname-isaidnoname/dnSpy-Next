using Avalonia;
using DnSpy.App.Automation;
using DnSpy.App.Services;
using DnSpy.Core;

namespace DnSpy.App;

internal static class Program
{
    public static AppOptions Options { get; private set; } = new();

    [STAThread]
    public static int Main(string[] args)
    {
        try
        {
            Options = AppOptions.Parse(args);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"error: {ex.Message}");
            Console.Error.WriteLine();
            Console.Error.WriteLine(AppOptions.HelpText);
            return 2;
        }

        if (Options.ShowHelp)
        {
            Console.WriteLine(AppOptions.HelpText);
            return 0;
        }

        if (Options.ShowVersion)
        {
            Console.WriteLine($"dnSpy Next {ProductInfo.Version}");
            Console.WriteLine($".NET {Environment.Version}");
            Console.WriteLine("Avalonia 12.2.2");
            Console.WriteLine(DecompilerService.Version);
            return 0;
        }

        // Single-instance handling: forward raw arguments to the running instance when the profile
        // disallows multiple instances. --multiple and automation runs bypass the IPC path.
        if (!Options.Multiple && !Options.HasAutomation && Options.ScreenshotPath is null && Options.ImportSettingsPath is null)
        {
            try
            {
                var (profileDirectory, _) = AutomationProfile.Resolve(Options);
                var service = new SettingsService(profileDirectory, Options.SettingsFilePath);
                var loaded = service.Load();
                if (!loaded.AllowMoreThanOneInstance)
                {
                    using var probe = new SingleInstanceService();
                    if (probe.TryForward(Options.RawArgs, TimeSpan.FromSeconds(3)))
                        return 0;
                }
            }
            catch
            {
                // Single-instance IPC is best effort; never block startup.
            }
        }

        return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();
}
