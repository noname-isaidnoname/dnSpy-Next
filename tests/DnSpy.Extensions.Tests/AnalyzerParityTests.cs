using DnSpy.Core;
using DnSpy.Extension.Analyzer;
using Xunit;
using SampleTaskBoard = DnSpy.SampleLibrary.TaskBoard;

namespace DnSpy.Extensions.Tests;

public sealed class AnalyzerParityTests
{
	private static string SamplePath => typeof(SampleTaskBoard).Assembly.Location;

	private static string? FindBaselineDir()
	{
		var candidates = new List<string>();
		var env = Environment.GetEnvironmentVariable("DNSPY_BASELINE_DIR");
		if (!string.IsNullOrWhiteSpace(env))
			candidates.Add(env);
		candidates.Add("/path/to/dnSpyEx/publish");
		foreach (var candidate in candidates) {
			if (Directory.Exists(candidate) &&
				File.Exists(Path.Combine(candidate, "dnSpy.Analyzer.x.dll")))
				return candidate;
		}
		return null;
	}

	private static AnalysisGroup Group(AnalysisResult result, string titlePrefix)
	{
		var group = result.Groups.FirstOrDefault(g => g.Title.StartsWith(titlePrefix, StringComparison.Ordinal));
		Assert.NotNull(group);
		return group!;
	}

	[Fact]
	public void Extension_DetailedAndReport_ExposeBaselineCategories()
	{
		var extension = new AnalyzerExtension();
		var host = new TestHost();
		extension.Initialize(host);
		Assert.Equal(2, host.Features.Count);

		using var workspace = new AssemblyWorkspace();
		var assembly = workspace.LoadAssembly(SamplePath);
		var repo = assembly.FindTypeNode("DnSpy.SampleLibrary.InMemoryTaskRepository")!;
		var evt = repo.GetChildren().First(n => n.Kind == AssemblyNodeKind.Event && n.Name == "ItemAdded");

		var defaultResult = extension.Analyze(workspace, evt);
		Assert.Single(defaultResult.Groups);
		var detailed = extension.AnalyzeDetailed(workspace, evt);
		Assert.Contains(Group(detailed, "Accessors").Items, i => i.Subtitle == "add");
		Assert.Contains(Group(detailed, "Raised By").Items, i => i.Title.Contains("AddAsync", StringComparison.Ordinal));

		var report = extension.AnalyzeReport(workspace, evt);
		Assert.Contains(report.Sections, s => s.Category == AnalysisCategory.EventAccessors);
		Assert.Contains(report.Sections, s => s.Category == AnalysisCategory.EventFiredBy);
		Assert.All(report.Sections, s => {
			Assert.False(string.IsNullOrWhiteSpace(s.Title));
			Assert.False(string.IsNullOrWhiteSpace(s.KindLabel));
			Assert.False(string.IsNullOrWhiteSpace(s.IconHint));
		});
		var fired = report.Sections.First(s => s.Category == AnalysisCategory.EventFiredBy);
		Assert.True(fired.CanAnalyzeFurther);
		Assert.All(fired.Items, i => Assert.True(AnalysisPresentation.CanAnalyzeFurther(i)));

		var workItem = assembly.FindTypeNode("DnSpy.SampleLibrary.WorkItem")!;
		var typeReport = extension.AnalyzeReport(workspace, workItem);
		Assert.Contains(typeReport.Sections, s => s.Category == AnalysisCategory.TypeInstantiations &&
			s.Items.Any(i => i.Title.Contains("ImportAsync", StringComparison.Ordinal)));
		Assert.Contains(typeReport.Sections, s => s.Category == AnalysisCategory.TypeExtensionMethods &&
			s.Items.Any(i => i.Title.Contains("Describe", StringComparison.Ordinal)));
		Assert.Contains(typeReport.Sections, s => s.Category == AnalysisCategory.TypeExposedBy);
		Assert.Contains(typeReport.Sections, s => s.Category == AnalysisCategory.TypeUsedBy);
	}

	[Fact]
	public void BaselineAssembly_AnalyzerParity_OverridesAndSubtypes()
	{
		var dir = FindBaselineDir();
		Assert.NotNull(dir);
		using var workspace = new AssemblyWorkspace();
		var assembly = workspace.LoadAssembly(Path.Combine(dir!, "dnSpy.Analyzer.x.dll"));
		var analyzer = new AssemblyAnalyzer();

		var methodNode = assembly.FindTypeNode("dnSpy.Analyzer.TreeNodes.MethodNode");
		Assert.NotNull(methodNode);
		var writeMethod = methodNode!.GetChildren().First(n =>
			n.Kind == AssemblyNodeKind.Method && n.Name == "Write" && n.DisplayName.Contains("ITextColorWriter", StringComparison.Ordinal));
		var methodResult = analyzer.Analyze(workspace, writeMethod);
		var overrides = Group(methodResult, "Overrides").Items;
		Assert.Contains(overrides, i => i.Title.Contains("AnalyzerTreeNodeData", StringComparison.Ordinal) && i.Title.Contains("Write", StringComparison.Ordinal));

		var baseTypeNode = assembly.FindTypeNode("dnSpy.Analyzer.TreeNodes.AnalyzerTreeNodeData");
		Assert.NotNull(baseTypeNode);
		var baseWrite = baseTypeNode!.GetChildren().First(n =>
			n.Kind == AssemblyNodeKind.Method && n.Name == "Write");
		var baseResult = analyzer.Analyze(workspace, baseWrite);
		var overriddenBy = Group(baseResult, "Overridden By").Items;
		Assert.Contains(overriddenBy, i => i.Title.Contains("MethodNode", StringComparison.Ordinal));
		Assert.Contains(overriddenBy, i => i.Title.Contains("TypeNode", StringComparison.Ordinal));

		var typeResult = analyzer.Analyze(workspace, baseTypeNode);
		var subtypes = Group(typeResult, "Subtypes").Items;
		Assert.Contains(subtypes, i => i.Title.EndsWith("MethodNode", StringComparison.Ordinal));
		Assert.Contains(subtypes, i => i.Title.EndsWith("EntityNode", StringComparison.Ordinal));
		Assert.Contains(subtypes, i => i.Title.EndsWith("SearchNode", StringComparison.Ordinal));
		// A baseline type-use query should also find relationship data.
		var usedBy = Group(typeResult, "Used By").Items;
		Assert.NotEmpty(usedBy);
	}

	private sealed class TestHost : IExtensionHost
	{
		public string AppVersion => "test";
		public List<ExtensionFeature> Features { get; } = new();
		public void RegisterFeature(ExtensionFeature feature) => Features.Add(feature);
		public void Log(string message, ExtensionLogLevel level = ExtensionLogLevel.Info) { }
	}
}
