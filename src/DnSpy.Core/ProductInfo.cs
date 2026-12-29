using System.Reflection;

namespace DnSpy.Core;

/// <summary>Shared product identity, version and repository links.</summary>
public static class ProductInfo
{
    public const string Name = "dnSpy Next";
    public const string RepositoryUrl = "https://github.com/noname-isaidnoname/dnSpy-Next";
    public const string ReleasesUrl = RepositoryUrl + "/releases";
    public const string LatestReleaseUrl = ReleasesUrl + "/latest";

    /// <summary>Normalized X.Y.Z version from the assembly informational version (leading v stripped).</summary>
    public static string Version { get; } = GetVersion();

    private static string GetVersion()
    {
        var info = typeof(ProductInfo).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(info))
        {
            var version = info.Trim();
            if (version[0] is 'v' or 'V')
                version = version[1..];
            var plus = version.IndexOf('+');
            if (plus > 0)
                version = version[..plus];
            if (!string.IsNullOrWhiteSpace(version))
                return version;
        }
        var assemblyVersion = typeof(ProductInfo).Assembly.GetName().Version;
        return assemblyVersion is null
            ? "0.0.0"
            : $"{assemblyVersion.Major}.{assemblyVersion.Minor}.{Math.Max(assemblyVersion.Build, 0)}";
    }
}
