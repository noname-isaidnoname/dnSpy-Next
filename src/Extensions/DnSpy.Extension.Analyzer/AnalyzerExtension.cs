using DnSpy.Core;
using DnSpy.Extensions;

namespace DnSpy.Extension.Analyzer;

/// <summary>
/// Native replacement for dnSpy.Analyzer. It exposes the Core call-graph and reference analysis
/// engine through the extension capability contract so the shell can prefer extension services.
/// </summary>
public sealed class AnalyzerExtension : IAnalyzerExtension
{
    private readonly AssemblyAnalyzer _analyzer = new();

    public string Id => "DnSpy.Analyzer";
    public string Name => "Analyzer";
    public string Version => ProductInfo.Version;
    public string Category => "Analysis";
    public string Description => "Call graph, field access, type reference, base type, interface and derived type analysis.";

    public void Initialize(IExtensionHost host)
    {
        host.RegisterFeature(new ExtensionFeature(
            "analyzer-callgraph",
            "Call graph",
            "Find callers and callees of any method across all loaded assemblies, including interface and base-class dispatch.",
            "Analysis"));
        host.RegisterFeature(new ExtensionFeature(
            "analyzer-references",
            "Type & field references",
            "Find fields accessed, types referenced, types instantiated, base types, interfaces and derived types.",
            "Analysis"));
        host.Log("Analyzer extension ready: callers, callees, fields, types and hierarchy.", ExtensionLogLevel.Info);
    }

    public AnalysisResult Analyze(AssemblyWorkspace workspace, AssemblyTreeNode node, CancellationToken cancellationToken = default) =>
        _analyzer.Analyze(workspace, node, cancellationToken);

    /// <summary>
    /// Extended analysis including baseline event accessor/raised-by/override sections. The
    /// default <see cref="Analyze"/> keeps the legacy event result shape (one Callers group).
    /// </summary>
    public AnalysisResult AnalyzeDetailed(AssemblyWorkspace workspace, AssemblyTreeNode node, CancellationToken cancellationToken = default) =>
        _analyzer.AnalyzeDetailed(workspace, node, cancellationToken);

    /// <summary>
    /// Full analysis report with category/tree-expansion metadata (for wiring a baseline-style
    /// expandable analyzer tree).
    /// </summary>
    public AnalysisReport AnalyzeReport(AssemblyWorkspace workspace, AssemblyTreeNode node, CancellationToken cancellationToken = default) =>
        _analyzer.AnalyzeReport(workspace, node, cancellationToken);
}
