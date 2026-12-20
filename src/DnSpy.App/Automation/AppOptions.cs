using System.Text;

namespace DnSpy.App.Automation;

/// <summary>Command line options for the desktop application.</summary>
public sealed class AppOptions
{
    public List<string> Files { get; } = new();
    public string? AutomationScript { get; set; }
    public bool AutomationNoExit { get; set; }
    public string? ProfileDirectory { get; set; }
    public string? Theme { get; set; }
    public string? Language { get; set; }
    public string? Select { get; set; }
    public string? Search { get; set; }
    public string? Analyze { get; set; }
    public string? Find { get; set; }
    public string? ExportDirectory { get; set; }
    public string? ScreenshotPath { get; set; }
    public string? MetadataAssembly { get; set; }
    public string? ModuleAssembly { get; set; }
    public double? Width { get; set; }
    public double? Height { get; set; }
    public bool ShowHelp { get; set; }
    public bool ShowVersion { get; set; }
    public bool CloseAfterActions { get; set; }

    public bool HasAutomation => AutomationScript is not null;
    public bool HasDirectActions =>
        Select is not null || Search is not null || Analyze is not null || Find is not null ||
        ExportDirectory is not null || ScreenshotPath is not null || MetadataAssembly is not null || ModuleAssembly is not null;

    public static AppOptions Parse(string[] args)
    {
        var o = new AppOptions();
        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            string? Next() => i + 1 < args.Length ? args[++i] : null;
            switch (arg)
            {
                case "--automation":
                    o.AutomationScript = Next() ?? throw new ArgumentException("--automation requires a script path");
                    break;
                case "--automation-noexit":
                    o.AutomationNoExit = true;
                    break;
                case "--profile":
                    o.ProfileDirectory = Next() ?? throw new ArgumentException("--profile requires a directory");
                    break;
                case "--theme":
                    o.Theme = Next();
                    break;
                case "--language":
                    o.Language = Next();
                    break;
                case "--select":
                    o.Select = Next();
                    break;
                case "--search":
                    o.Search = Next();
                    break;
                case "--analyze":
                    o.Analyze = Next();
                    break;
                case "--find":
                    o.Find = Next();
                    break;
                case "--export":
                    o.ExportDirectory = Next();
                    break;
                case "--screenshot":
                    o.ScreenshotPath = Next();
                    break;
                case "--metadata":
                    o.MetadataAssembly = i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal) ? args[++i] : "";
                    break;
                case "--module":
                    o.ModuleAssembly = i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal) ? args[++i] : "";
                    break;
                case "--width":
                    if (double.TryParse(Next(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var w))
                        o.Width = w;
                    break;
                case "--height":
                    if (double.TryParse(Next(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var h))
                        o.Height = h;
                    break;
                case "--help":
                case "-h":
                case "-?":
                    o.ShowHelp = true;
                    break;
                case "--version":
                    o.ShowVersion = true;
                    break;
                default:
                    if (arg.StartsWith("--", StringComparison.Ordinal))
                        throw new ArgumentException($"Unknown option: {arg}");
                    o.Files.Add(arg);
                    break;
            }
        }
        return o;
    }

    public static string HelpText =>
        """
        dnSpy Next — native cross-platform .NET assembly explorer and decompiler

        Usage:
          dnSpy [assemblies...] [options]

        Options:
          --theme <dark|light|blue>     Start with a specific visual theme
          --language <csharp|il>        Default decompiler output language
          --select <type-or-member>     Open a type (Namespace.Type) or member (Namespace.Type::Member)
          --analyze <type-or-member>    Run call-graph analysis for a type or member
          --search <query>              Search types, members and strings in loaded assemblies
          --find <query>                Open find-in-document in the active document
          --metadata [assembly]         Open the metadata overview (assembly name/path optional)
          --module [assembly]           Decompile the whole module into a document
          --export <directory>          Export the current assembly to a C# project
          --screenshot <file.png>       Save a window screenshot and exit
          --width <px> --height <px>    Window size
          --profile <directory>         Use an isolated settings/recent-files profile
          --automation <script.txt>     Run a UI automation script (see docs/AUTOMATION.md)
          --automation-noexit           Keep the window open after the automation script
          --version                     Print version and exit
          --help                        Show this help

        Examples:
          dnSpy samples/DnSpy.SampleLibrary/bin/Debug/net11.0/DnSpy.SampleLibrary.dll
          dnSpy MyLib.dll --select MyLib.TaskBoard --language il --screenshot /tmp/il.png
          dnSpy MyLib.dll --search StreamAsync --width 1440 --height 900
        """;
}

/// <summary>Creates and removes the temporary profile used by automation runs.</summary>
public static class AutomationProfile
{
    public static (string Directory, bool IsTemporary) Resolve(AppOptions options)
    {
        if (!string.IsNullOrWhiteSpace(options.ProfileDirectory))
            return (Path.GetFullPath(options.ProfileDirectory), false);
        var env = Environment.GetEnvironmentVariable("DNSPY_PROFILE");
        if (!string.IsNullOrWhiteSpace(env))
            return (Path.GetFullPath(env), false);
        if (options.HasAutomation || options.ScreenshotPath is not null)
        {
            var dir = Path.Combine(Path.GetTempPath(), "dnSpyNext-automation-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            return (dir, true);
        }
        return (Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "dnSpyNext"), false);
    }
}
