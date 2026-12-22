using DnSpy.Core;

namespace DnSpy.App.Services;

/// <summary>Core fallback implementations used when the corresponding extension is disabled/failed.</summary>
internal static class CoreExtensionFallbacks
{
    private static readonly Lazy<AssemblyAnalyzer> s_analyzer = new(() => new AssemblyAnalyzer());
    private static readonly Lazy<AssemblySearchService> s_search = new(() => new AssemblySearchService());

    public static AssemblyAnalyzer Analyzer => s_analyzer.Value;
    public static AssemblySearchService Search => s_search.Value;
}
