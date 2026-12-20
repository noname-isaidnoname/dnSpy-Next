using System.Collections.ObjectModel;
using System.Reflection;
using System.Text;
using DnSpy.App.ViewModels;
using DnSpy.Extensions;

namespace DnSpy.App.Services;

/// <summary>Application-side host that discovers native extensions and forwards their features and logs to the UI.</summary>
public sealed class ExtensionHost : IExtensionHost
{
    private static readonly string[] KnownExtensionAssemblies =
    [
        "DnSpy.Extension.Analyzer",
        "DnSpy.Extension.AsmEditor",
        "DnSpy.Extension.BamlDecompiler",
        "DnSpy.Extension.Debugger",
        "DnSpy.Extension.Examples",
        "DnSpy.Extension.Mcp",
        "DnSpy.Extension.Scripting",
        "DnSpy.Extension.StringSearcher",
    ];

    private readonly Action<string, OutputLevel> _log;
    private readonly List<ExtensionFeature> _features = new();

    public ExtensionHost(Action<string, OutputLevel> log)
    {
        _log = log;
    }

    public string AppVersion => "1.0.0";
    public ExtensionRegistry Registry { get; } = new();
    public ObservableCollection<ExtensionInfo> Extensions { get; } = new();
    public IReadOnlyList<ExtensionFeature> Features => _features;

    public void RegisterFeature(ExtensionFeature feature)
    {
        _features.Add(feature);
    }

    public void Log(string message, ExtensionLogLevel level = ExtensionLogLevel.Info)
    {
        var outputLevel = level switch
        {
            ExtensionLogLevel.Success => OutputLevel.Success,
            ExtensionLogLevel.Warning => OutputLevel.Warning,
            ExtensionLogLevel.Error => OutputLevel.Error,
            _ => OutputLevel.Info,
        };
        _log(message, outputLevel);
    }

    /// <summary>Loads built-in extension assemblies, scans for other extensions and initializes them.</summary>
    public void Discover()
    {
        var assemblies = new List<Assembly> { typeof(ExtensionHost).Assembly };
        foreach (var name in KnownExtensionAssemblies)
        {
            try
            {
                var assembly = Assembly.Load(new AssemblyName(name));
                if (!assemblies.Contains(assembly))
                    assemblies.Add(assembly);
            }
            catch (Exception ex)
            {
                Log($"Extension assembly '{name}' is not available: {ex.Message}", ExtensionLogLevel.Warning);
            }
        }

        // Also pick up extension DLLs copied alongside the app if they weren't loaded by name.
        var baseDir = AppContext.BaseDirectory;
        foreach (var file in Directory.EnumerateFiles(baseDir, "DnSpy.Extension.*.dll", SearchOption.TopDirectoryOnly))
        {
            try
            {
                var assemblyName = AssemblyName.GetAssemblyName(file);
                if (assemblies.Any(a => string.Equals(a.GetName().Name, assemblyName.Name, StringComparison.OrdinalIgnoreCase)))
                    continue;
                assemblies.Add(Assembly.Load(assemblyName));
            }
            catch (Exception ex)
            {
                Log($"Could not load extension '{Path.GetFileName(file)}': {ex.Message}", ExtensionLogLevel.Warning);
            }
        }

        var externalDirectory = Path.Combine(baseDir, "extensions");
        Registry.Discover(this, assemblies, externalDirectory);
        Extensions.Clear();
        foreach (var info in Registry.Extensions.OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase))
            Extensions.Add(info);
    }

    public T? Get<T>() where T : class, IDnSpyExtension => Registry.Get<T>();

    public IEnumerable<T> GetAll<T>() where T : class, IDnSpyExtension => Registry.GetAll<T>();

    public string FormatSummary()
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Loaded extensions: {Extensions.Count}");
        foreach (var extension in Extensions)
        {
            sb.AppendLine();
            sb.AppendLine($"{extension.Name}  v{extension.Version}  [{extension.Id}]");
            sb.AppendLine($"  {extension.Description}");
            foreach (var feature in extension.Features)
                sb.AppendLine($"  • {feature.Title} — {feature.Description}");
        }
        return sb.ToString();
    }
}
