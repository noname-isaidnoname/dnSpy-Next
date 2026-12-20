using System.Reflection;
using System.Runtime.Loader;

namespace DnSpy.Extensions;

/// <summary>Discovers, initializes and exposes dnSpy Next extensions.</summary>
public sealed class ExtensionRegistry
{
    private readonly List<IDnSpyExtension> _loaded = new();
    private readonly List<ExtensionInfo> _infos = new();
    private readonly Dictionary<IDnSpyExtension, List<ExtensionFeature>> _features = new();

    public IReadOnlyList<IDnSpyExtension> Loaded => _loaded;
    public IReadOnlyList<ExtensionInfo> Extensions => _infos;

    public T? Get<T>() where T : class, IDnSpyExtension => _loaded.OfType<T>().FirstOrDefault();

    public IEnumerable<T> GetAll<T>() where T : class, IDnSpyExtension => _loaded.OfType<T>();

    /// <summary>
    /// Instantiates every <see cref="IDnSpyExtension"/> in the given assemblies and optionally in
    /// <c>*.dll</c> files from <paramref name="extensionDirectory"/>. Failures are logged through
    /// the host and never abort discovery of other extensions.
    /// </summary>
    public void Discover(IExtensionHost host, IEnumerable<Assembly> assemblies, string? extensionDirectory = null)
    {
        var candidates = new List<Assembly>(assemblies);
        if (!string.IsNullOrWhiteSpace(extensionDirectory) && Directory.Exists(extensionDirectory))
        {
            foreach (var file in Directory.EnumerateFiles(extensionDirectory, "*.dll", SearchOption.TopDirectoryOnly).OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
            {
                try
                {
                    var name = AssemblyName.GetAssemblyName(file);
                    if (candidates.Any(a => string.Equals(a.GetName().Name, name.Name, StringComparison.OrdinalIgnoreCase)))
                        continue;
                    candidates.Add(AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.GetFullPath(file)));
                }
                catch (Exception ex)
                {
                    host.Log($"Could not load extension assembly '{Path.GetFileName(file)}': {ex.Message}", ExtensionLogLevel.Warning);
                }
            }
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var assembly in candidates)
        {
            Type[] types;
            try
            {
                types = assembly.GetTypes();
            }
            catch (ReflectionTypeLoadException ex)
            {
                types = ex.Types.Where(t => t is not null).ToArray()!;
                host.Log($"Some types in '{assembly.GetName().Name}' could not be inspected: {ex.Message}", ExtensionLogLevel.Warning);
            }
            catch (Exception ex)
            {
                host.Log($"Could not inspect extension assembly '{assembly.GetName().Name}': {ex.Message}", ExtensionLogLevel.Warning);
                continue;
            }

            foreach (var type in types
                         .Where(t => t is { IsAbstract: false, IsInterface: false } && typeof(IDnSpyExtension).IsAssignableFrom(t))
                         .OrderBy(t => t.FullName, StringComparer.Ordinal))
            {
                var key = type.AssemblyQualifiedName ?? type.FullName ?? type.Name;
                if (!seen.Add(key))
                    continue;
                if (type.GetConstructor(Type.EmptyTypes) is null)
                {
                    host.Log($"Extension '{type.FullName}' has no public parameterless constructor.", ExtensionLogLevel.Warning);
                    continue;
                }
                try
                {
                    var extension = (IDnSpyExtension)Activator.CreateInstance(type)!;
                    var features = new List<ExtensionFeature>();
                    _features[extension] = features;
                    var adapter = new FeatureCollectingHost(host, features);
                    extension.Initialize(adapter);
                    _loaded.Add(extension);
                    var info = new ExtensionInfo(
                        extension.Id,
                        extension.Name,
                        extension.Version,
                        extension.Description,
                        extension.Category,
                        assembly.GetName().Name ?? "",
                        features.ToArray());
                    _infos.Add(info);
                    host.Log($"Loaded extension {extension.Name} v{extension.Version} ({features.Count} feature{(features.Count == 1 ? "" : "s")})", ExtensionLogLevel.Success);
                }
                catch (Exception ex)
                {
                    host.Log($"Failed to initialize extension '{type.FullName}': {ex.Message}", ExtensionLogLevel.Error);
                }
            }
        }
    }

    private sealed class FeatureCollectingHost : IExtensionHost
    {
        private readonly IExtensionHost _inner;
        private readonly List<ExtensionFeature> _features;

        public FeatureCollectingHost(IExtensionHost inner, List<ExtensionFeature> features)
        {
            _inner = inner;
            _features = features;
        }

        public string AppVersion => _inner.AppVersion;

        public void RegisterFeature(ExtensionFeature feature)
        {
            _features.Add(feature);
            _inner.RegisterFeature(feature);
        }

        public void Log(string message, ExtensionLogLevel level = ExtensionLogLevel.Info) => _inner.Log(message, level);
    }
}
