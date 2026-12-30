using System.Reflection;
using DnSpy.Extensions;

namespace DnSpy.Cli;

/// <summary>Shared extension host for the headless CLI (mirrors the App host, logs to stderr).</summary>
internal sealed class CliExtensionHost : IExtensionHost
{
    private readonly Dictionary<string, JsonExtensionSettings> _settings = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<ExtensionFeature> _features = new();
    private readonly string _profileDirectory;

    public CliExtensionHost(string? profileDirectory = null)
    {
        _profileDirectory = profileDirectory ?? ResolveProfileDirectory();
        ProfileDirectory = _profileDirectory;
    }

    public string AppVersion => Program.AppVersion;
    public ExtensionRegistry Registry { get; } = new();
    public IReadOnlyList<ExtensionFeature> Features => _features;
    public bool Quiet { get; set; }

    public string? ProfileDirectory { get; }

    public void RegisterFeature(ExtensionFeature feature) => _features.Add(feature);

    public void Log(string message, ExtensionLogLevel level = ExtensionLogLevel.Info)
    {
        if (Quiet)
            return;
        var verbose = string.Equals(Environment.GetEnvironmentVariable("DNSPY_DEBUG"), "1", StringComparison.Ordinal);
        if (level is ExtensionLogLevel.Info or ExtensionLogLevel.Success && !verbose)
            return;
        var prefix = level switch
        {
            ExtensionLogLevel.Error => "error: ",
            ExtensionLogLevel.Warning => "warning: ",
            _ => "extension: ",
        };
        Console.Error.WriteLine(prefix + message);
    }

    public IExtensionSettings GetSettings(string extensionId)
    {
        lock (_settings)
        {
            if (_settings.TryGetValue(extensionId, out var existing))
                return existing;
            var safe = string.Concat(extensionId.Select(c => char.IsLetterOrDigit(c) || c is '.' or '-' or '_' ? c : '_'));
            var settings = new JsonExtensionSettings(Path.Combine(_profileDirectory, "extensions", safe + ".json"), extensionId);
            _settings[extensionId] = settings;
            return settings;
        }
    }

    public void Discover(string? extensionDirectory)
    {
        var assemblies = new List<Assembly>();
        void TryAddType(Type? type)
        {
            if (type?.Assembly is { } asm && !assemblies.Contains(asm))
                assemblies.Add(asm);
        }
        TryAddType(typeof(DnSpy.Extension.Analyzer.AnalyzerExtension));
        TryAddType(typeof(DnSpy.Extension.StringSearcher.StringSearcherExtension));
        TryAddType(typeof(DnSpy.Extension.BamlDecompiler.BamlDecompilerExtension));
        TryAddType(typeof(DnSpy.Extension.Scripting.ScriptingExtension));
        TryAddType(typeof(DnSpy.Extension.Examples.Example1Extension));
        TryAddType(typeof(DnSpy.Extension.Mcp.McpExtension));
        try { TryAddType(typeof(DnSpy.Extension.AsmEditor.AsmEditorExtension)); } catch { }

        // Pick up extension DLLs copied alongside the CLI that aren't statically referenced.
        try
        {
            foreach (var file in Directory.EnumerateFiles(AppContext.BaseDirectory, "DnSpy.Extension.*.dll", SearchOption.TopDirectoryOnly)
                         .OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
            {
                try
                {
                    var name = AssemblyName.GetAssemblyName(file);
                    if (assemblies.Any(a => string.Equals(a.GetName().Name, name.Name, StringComparison.OrdinalIgnoreCase)))
                        continue;
                    assemblies.Add(Assembly.Load(name));
                }
                catch { }
            }
        }
        catch { }

        var dir = extensionDirectory ?? Environment.GetEnvironmentVariable("DNSPY_EXTENSION_DIRECTORY");
        Registry.Discover(this, assemblies, dir);
    }

    public T? Get<T>() where T : class, IDnSpyExtension => Registry.Get<T>();

    private static string ResolveProfileDirectory()
    {
        var env = Environment.GetEnvironmentVariable("DNSPY_PROFILE_DIR");
        if (!string.IsNullOrWhiteSpace(env))
            return env;
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        if (OperatingSystem.IsWindows() && !string.IsNullOrWhiteSpace(appData))
            return Path.Combine(appData, "dnSpyNext", "cli-profile");
        var xdg = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
        if (!string.IsNullOrWhiteSpace(xdg))
            return Path.Combine(xdg, "dnspy-next", "cli-profile");
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config", "dnspy-next", "cli-profile");
    }
}

internal static class CliExtensions
{
    private static CliExtensionHost? _host;
    private static string? _extraDirectory;
    private static string? _profileDirectory;

    public static string? ExtraDirectory
    {
        get => _extraDirectory;
        set
        {
            _extraDirectory = value;
            _host = null;
        }
    }

    public static string? ProfileDirectory
    {
        get => _profileDirectory;
        set
        {
            _profileDirectory = value;
            _host = null;
        }
    }

    public static CliExtensionHost GetHost()
    {
        if (_host is not null)
            return _host;
        var host = new CliExtensionHost(_profileDirectory);
        host.Discover(_extraDirectory);
        _host = host;
        return host;
    }

    public static T? Get<T>() where T : class, IDnSpyExtension => GetHost().Get<T>();
}
