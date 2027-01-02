using System.Globalization;
using System.Text;

namespace DnSpy.App.Automation;

/// <summary>Command line options for the desktop application (baseline dnSpy surface plus automation).</summary>
public sealed class AppOptions
{
    public List<string> Files { get; } = new();
    public string[] RawArgs { get; private set; } = Array.Empty<string>();
    public string? AutomationScript { get; set; }
    public bool AutomationNoExit { get; set; }
    public string? ProfileDirectory { get; set; }
    public string? SettingsFilePath { get; set; }
    public bool RunInSingleInstance { get; set; } = true;
    public bool Multiple { get; set; }
    public bool Activate { get; set; } = true;
    public string? Theme { get; set; }
    public string? Language { get; set; }
    public string? Culture { get; set; }
    public string? Select { get; set; }
    public string? Search { get; set; }
    public string? SearchFor { get; set; }
    public string? SearchIn { get; set; }
    public string? Analyze { get; set; }
    public string? Find { get; set; }
    public string? ExportDirectory { get; set; }
    public string? ScreenshotPath { get; set; }
    public string? MetadataAssembly { get; set; }
    public string? ModuleAssembly { get; set; }
    public double? Width { get; set; }
    public double? Height { get; set; }
    public bool? FullScreen { get; set; }
    public bool NewTab { get; set; }
    public bool LoadFiles { get; set; } = true;
    public bool ShowSettings { get; set; }
    public string? SettingsPageKey { get; set; }
    public bool ShowStartupTime { get; set; }
    public string? ExtensionDirectory { get; set; }
    public string? ImportSettingsPath { get; set; }
    public int? DebugAttachPid { get; set; }
    public string? DebugAttachProcess { get; set; }
    public uint? DebugEvent { get; set; }
    public ulong? JitDebugInfo { get; set; }
    public List<string> ShowToolWindows { get; } = new();
    public List<string> HideToolWindows { get; } = new();
    public Dictionary<string, string> UserArgs { get; } = new(StringComparer.OrdinalIgnoreCase);
    public bool ShowHelp { get; set; }
    public bool ShowVersion { get; set; }
    public bool CloseAfterActions { get; set; }

    public bool HasAutomation => AutomationScript is not null;

    public bool HasDirectActions =>
        Files.Count > 0 || Select is not null || Search is not null || SearchFor is not null ||
        Analyze is not null || Find is not null || ExportDirectory is not null ||
        ScreenshotPath is not null || MetadataAssembly is not null || ModuleAssembly is not null ||
        ShowSettings || NewTab || Culture is not null || FullScreen is not null ||
        ShowToolWindows.Count > 0 || HideToolWindows.Count > 0 || ShowStartupTime ||
        DebugAttachPid is not null || DebugAttachProcess is not null ||
        DebugEvent is not null || JitDebugInfo is not null;

    /// <summary>True when direct actions should run with the headless dialog service (automation/screenshots).</summary>
    public bool UseHeadlessDialogs => HasAutomation || ScreenshotPath is not null;

    public bool HasWindowsJitArguments => DebugEvent is not null || JitDebugInfo is not null;

    /// <summary>
    /// Maps the baseline <c>--search-for</c> search type aliases (for example <c>m</c>, <c>method</c>,
    /// <c>assembly</c>, <c>literal</c>) onto the Search panel kind index. Returns false for unknown values,
    /// matching the baseline handler which ignored invalid search types.
    /// </summary>
    public static bool TryMapSearchForKind(string? value, out int kindIndex)
    {
        kindIndex = 0;
        if (string.IsNullOrWhiteSpace(value))
            return false;
        switch (value.Trim().ToLowerInvariant())
        {
            case "asm":
            case "assembly":
                kindIndex = 4;
                return true;
            case "mod":
            case "module":
                kindIndex = 5;
                return true;
            case "ns":
            case "namespace":
                kindIndex = 6;
                return true;
            case "t":
            case "type":
                kindIndex = 1;
                return true;
            case "cl":
            case "class":
                kindIndex = 7;
                return true;
            case "if":
            case "iface":
            case "interface":
                kindIndex = 8;
                return true;
            case "st":
            case "struct":
                kindIndex = 9;
                return true;
            case "enum":
                kindIndex = 10;
                return true;
            case "del":
            case "delegate":
                kindIndex = 11;
                return true;
            case "generic":
                kindIndex = 12;
                return true;
            case "non-generic":
                kindIndex = 13;
                return true;
            case "f":
            case "field":
                kindIndex = 14;
                return true;
            case "m":
            case "method":
                kindIndex = 15;
                return true;
            case "p":
            case "prop":
            case "property":
                kindIndex = 16;
                return true;
            case "e":
            case "evt":
            case "event":
                kindIndex = 17;
                return true;
            case "pm":
            case "param":
                kindIndex = 18;
                return true;
            case "member":
                kindIndex = 19;
                return true;
            case "r":
            case "res":
            case "rsrc":
            case "resource":
                kindIndex = 20;
                return true;
            case "lit":
            case "literal":
            case "const":
            case "constant":
                kindIndex = 21;
                return true;
            case "ar":
            case "asmref":
            case "asm-ref":
            case "assembly-ref":
                kindIndex = 22;
                return true;
            case "mr":
            case "modref":
            case "mod-ref":
            case "module-ref":
                kindIndex = 23;
                return true;
            case "loc":
            case "local":
                kindIndex = 24;
                return true;
            case "pl":
            case "pmloc":
            case "pm-loc":
            case "paramlocal":
            case "param-local":
                kindIndex = 25;
                return true;
            case "any":
            case "all":
                kindIndex = 0;
                return true;
        }
        return false;
    }

    /// <summary>
    /// Maps the baseline <c>--search-in</c> search location aliases onto the Search panel scope index.
    /// </summary>
    public static bool TryMapSearchInScope(string? value, out int scopeIndex)
    {
        scopeIndex = 0;
        if (string.IsNullOrWhiteSpace(value))
            return false;
        switch (value.Trim().ToLowerInvariant())
        {
            case "a":
            case "all":
            case "all-files":
                scopeIndex = 0;
                return true;
            case "sel":
            case "selected":
            case "selected-files":
            case "current":
            case "currentassembly":
            case "files":
                scopeIndex = 1;
                return true;
            case "dir":
            case "folder":
            case "same-dir":
            case "same-folder":
            case "samefolder":
                scopeIndex = 2;
                return true;
            case "t":
            case "type":
            case "sel-type":
            case "selected-type":
            case "selectedtype":
                scopeIndex = 3;
                return true;
        }
        return false;
    }

    public static AppOptions Parse(string[] args)
    {
        var o = new AppOptions { RawArgs = args.ToArray() };
        bool canParseCommands = true;
        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            string? Next() => i + 1 < args.Length ? args[++i] : null;
            string NextValue(string option) => Next() ?? throw new ArgumentException($"{option} requires a value");
            if (canParseCommands && arg.Length > 0 && arg[0] == '-' && arg != "-")
            {
                switch (arg)
                {
                    case "--":
                        canParseCommands = false;
                        break;
                    case "--automation":
                    case "--automate":
                        if (arg == "--automate")
                        {
                            var script = i + 1 < args.Length && !args[i + 1].StartsWith("-", StringComparison.Ordinal)
                                ? args[++i]
                                : Path.Combine(AppContext.BaseDirectory, "automate.txt");
                            o.AutomationScript = script;
                        }
                        else
                        {
                            o.AutomationScript = NextValue(arg);
                        }
                        break;
                    case "--automation-noexit":
                    case "--automate-noexit":
                        o.AutomationNoExit = true;
                        break;
                    case "--profile":
                        o.ProfileDirectory = NextValue(arg);
                        break;
                    case "--settings-file":
                        o.SettingsFilePath = FullPath(NextValue(arg));
                        break;
                    case "--settings":
                        o.ShowSettings = true;
                        if (i + 1 < args.Length && LooksLikeSettingsPageKey(args[i + 1]))
                            o.SettingsPageKey = args[++i];
                        break;
                    case "--multiple":
                        o.Multiple = true;
                        o.RunInSingleInstance = false;
                        break;
                    case "--dont-activate":
                    case "--no-activate":
                        o.Activate = false;
                        break;
                    case "--culture":
                        o.Culture = NextValue(arg);
                        break;
                    case "--theme":
                        o.Theme = NextValue(arg);
                        break;
                    case "-l":
                    case "--language":
                        o.Language = NextValue(arg);
                        break;
                    case "--select":
                        o.Select = NextValue(arg);
                        break;
                    case "--new-tab":
                        o.NewTab = true;
                        break;
                    case "--search":
                        o.Search = NextValue(arg);
                        break;
                    case "--search-for":
                        o.SearchFor = NextValue(arg);
                        break;
                    case "--search-in":
                        o.SearchIn = NextValue(arg);
                        break;
                    case "--analyze":
                        o.Analyze = Next() ?? "";
                        break;
                    case "--find":
                        o.Find = NextValue(arg);
                        break;
                    case "--export":
                        o.ExportDirectory = NextValue(arg);
                        break;
                    case "--screenshot":
                        o.ScreenshotPath = NextValue(arg);
                        break;
                    case "--metadata":
                        o.MetadataAssembly = i + 1 < args.Length && !args[i + 1].StartsWith("-", StringComparison.Ordinal) ? args[++i] : "";
                        break;
                    case "--module":
                        o.ModuleAssembly = i + 1 < args.Length && !args[i + 1].StartsWith("-", StringComparison.Ordinal) ? args[++i] : "";
                        break;
                    case "--width":
                        if (double.TryParse(Next(), NumberStyles.Float, CultureInfo.InvariantCulture, out var w))
                            o.Width = w;
                        break;
                    case "--height":
                        if (double.TryParse(Next(), NumberStyles.Float, CultureInfo.InvariantCulture, out var h))
                            o.Height = h;
                        break;
                    case "--dont-load-files":
                    case "--no-load-files":
                        o.LoadFiles = false;
                        break;
                    case "--full-screen":
                        o.FullScreen = true;
                        break;
                    case "--not-full-screen":
                        o.FullScreen = false;
                        break;
                    case "--show-tool-window":
                        AddToolWindowSpec(o.ShowToolWindows, NextValue(arg));
                        break;
                    case "--hide-tool-window":
                        AddToolWindowSpec(o.HideToolWindows, NextValue(arg));
                        break;
                    case "--show-startup-time":
                        o.ShowStartupTime = true;
                        break;
                    case "--extension-directory":
                        o.ExtensionDirectory = FullPath(NextValue(arg));
                        break;
                    case "--import-settings":
                        o.ImportSettingsPath = FullPath(NextValue(arg));
                        break;
                    case "-p":
                    case "--pid":
                    {
                        var value = NextValue(arg);
                        if (TryParseUInt64(value, out var pid))
                            o.DebugAttachPid = (int)Math.Min(pid, int.MaxValue);
                        break;
                    }
                    case "-e":
                    {
                        var value = NextValue(arg);
                        if (TryParseUInt64(value, out var evt))
                            o.DebugEvent = (uint)evt;
                        break;
                    }
                    case "--jdinfo":
                    {
                        // Windows passes --jdinfo as bare hexadecimal address (baseline prepends "0x").
                        var value = NextValue(arg);
                        if (TryParseHexUInt64(value, out var info))
                            o.JitDebugInfo = info;
                        break;
                    }
                    case "-pn":
                    case "--process-name":
                        o.DebugAttachProcess = NextValue(arg);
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
                        if (arg.StartsWith("--automate:", StringComparison.Ordinal))
                        {
                            var value = arg["--automate:".Length..];
                            o.AutomationScript = string.IsNullOrEmpty(value) ? Path.Combine(AppContext.BaseDirectory, "automate.txt") : value;
                            break;
                        }
                        if (arg.StartsWith("--automation:", StringComparison.Ordinal))
                        {
                            var value = arg["--automation:".Length..];
                            o.AutomationScript = string.IsNullOrEmpty(value) ? Path.Combine(AppContext.BaseDirectory, "automate.txt") : value;
                            break;
                        }
                        if (arg.StartsWith("--", StringComparison.Ordinal))
                        {
                            var sep = arg.IndexOf('=');
                            if (sep > 2)
                            {
                                var name = arg[..sep];
                                var value = arg[(sep + 1)..];
                                if (name is "--automation")
                                {
                                    o.AutomationScript = value;
                                    break;
                                }
                                if (!o.UserArgs.ContainsKey(name))
                                    o.UserArgs[name] = value;
                                break;
                            }
                        }
                        // Classic dnSpy forwards unknown options (--name:value, --name and -name)
                        // verbatim in IAppCommandLineArgs so extensions can handle their own flags.
                        if (arg.Length > 1 && arg[0] == '-')
                        {
                            var colon = arg.IndexOf(':');
                            var name = colon < 0 ? arg : arg[..colon];
                            var value = colon < 0 ? string.Empty : arg[(colon + 1)..];
                            if (!o.UserArgs.ContainsKey(name))
                                o.UserArgs[name] = value;
                            break;
                        }
                        o.Files.Add(FullPath(arg));
                        break;
                }
            }
            else
            {
                o.Files.Add(FullPath(arg));
            }
        }
        if (o.HasAutomation)
        {
            o.Multiple = true;
            o.RunInSingleInstance = false;
        }
        return o;
    }

    private static void AddToolWindowSpec(List<string> list, string value)
    {
        foreach (var part in value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            list.Add(part);
    }

    private static bool LooksLikeSettingsPageKey(string value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.StartsWith("-", StringComparison.Ordinal))
            return false;
        if (Guid.TryParse(value, out _))
            return true;
        if (value.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ||
            value.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ||
            value.EndsWith(".winmd", StringComparison.OrdinalIgnoreCase) ||
            value.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
            return false;
        return value.Contains('.', StringComparison.Ordinal);
    }

    private static bool TryParseHexUInt64(string? s, out ulong value)
    {
        value = 0;
        if (string.IsNullOrWhiteSpace(s))
            return false;
        s = s.Trim();
        if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase) || s.StartsWith("&H", StringComparison.OrdinalIgnoreCase))
            s = s[2..];
        if (ulong.TryParse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out value))
            return true;
        if (long.TryParse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var signed))
        {
            value = unchecked((ulong)signed);
            return true;
        }
        return false;
    }

    private static bool TryParseUInt64(string? s, out ulong value)
    {
        value = 0;
        if (string.IsNullOrWhiteSpace(s))
            return false;
        s = s.Trim();
        if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase) || s.StartsWith("&H", StringComparison.OrdinalIgnoreCase))
            return ulong.TryParse(s[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out value);
        if (ulong.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out value))
            return true;
        if (long.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var signed))
        {
            value = unchecked((ulong)signed);
            return true;
        }
        return false;
    }

    private static string FullPath(string file)
    {
        try { return Path.GetFullPath(file); }
        catch { return file; }
    }

    public static string HelpText =>
        """
        dnSpy Next — native cross-platform .NET assembly explorer and decompiler

        Usage:
          dnSpy [assemblies...] [options]

        Options:
          --theme <name|guid>             Start with a specific visual theme
          -l, --language <csharp|il|vb>   Default decompiler output language (or decompiler GUID/name)
          --culture <culture>             UI culture (e.g. de, fr, es-ES)
          --settings [pagekey]            Open the Options dialog (optionally on a page key)
          --settings-file <path>          Use a settings file (JSON, or baseline dnSpy.xml import)
          --multiple                      Start a new instance even when single-instance is enabled
          --dont-activate                 Do not activate the running instance
          --select <type-or-member>       Open a type (Namespace.Type) or member (Namespace.Type::Member)
          --new-tab                       Open a new empty tab
          --analyze <type-or-member>      Run call-graph analysis for a type or member
          --search <query>                Search types, members and strings in loaded assemblies
          --search-for <type>             Search type (type, method, field, class, namespace, literal, ...)
          --search-in <location>          Search location (all, selected, folder, type)
          --find <query>                  Open find-in-document in the active document
          --metadata [assembly]           Open the metadata overview (assembly name/path optional)
          --module [assembly]             Decompile the whole module into a document
          --export <directory>            Export the current assembly to a C# project
          --dont-load-files               Do not open files passed on the command line
          --full-screen                   Start in full screen
          --not-full-screen               Start in normal window state
          --show-tool-window <spec>       Show a tool window (name or GUID, optional !left|right|bottom)
          --hide-tool-window <spec>       Hide a tool window (name or GUID)
          --show-startup-time             Report startup time in the Output window
          --extension-directory <dir>     Load extra extension assemblies from a directory
          --import-settings <dnSpy.xml>  Import old dnSpy XML settings into this profile
          -p, --pid <pid>                 Attach the debugger to the process id
          -pn, --process-name <name>      Attach the debugger to the first matching process
          -e <event> / --jdinfo <addr>    Windows JIT-debug invocation flags (AeDebug; hex --jdinfo)
          --screenshot <file.png>         Save a window screenshot and exit
          --width <px> --height <px>      Window size
          --profile <directory>           Use an isolated settings/recent-files profile
          --automation <script.txt>       Run a UI automation script (see docs/AUTOMATION.md)
          --automate <script.txt>         Baseline alias for --automation (also --automate:<script>)
          --automation-noexit             Keep the window open after the automation script
          --automate-noexit               Baseline alias for --automation-noexit
          --name:value / --name / -name   Forward custom arguments to classic extensions
          --                              Treat remaining arguments as file names
          --version                       Print version and exit
          --help                          Show this help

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
