using Avalonia;
using DnSpy.App.Automation;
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
            Console.WriteLine("dnSpy Next 1.0.0");
            Console.WriteLine($".NET {Environment.Version}");
            Console.WriteLine("Avalonia 12.2.2");
            Console.WriteLine(DecompilerService.Version);
            return 0;
        }

        return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();
}
