using System.Reflection;
using DnSpy.Core;
using DnSpy.Extension.Analyzer;
using DnSpy.Extension.Examples;
using DnSpy.Extension.StringSearcher;
using Xunit;

namespace DnSpy.Extensions.Tests;

public sealed class SimpleExtensionsTests
{
	private static string SamplePath => typeof(DnSpy.SampleLibrary.TaskBoard).Assembly.Location;

	private sealed class TestHost : IExtensionHost
	{
		public string AppVersion => "1.0.0";
		public List<ExtensionFeature> Features { get; } = new();
		public List<(string Message, ExtensionLogLevel Level)> Logs { get; } = new();
		public void RegisterFeature(ExtensionFeature feature) => Features.Add(feature);
		public void Log(string message, ExtensionLogLevel level = ExtensionLogLevel.Info) => Logs.Add((message, level));
	}

	[Fact]
	public void AnalyzerExtension_AnalyzesSampleMethod()
	{
		var extension = new AnalyzerExtension();
		var host = new TestHost();
		extension.Initialize(host);
		Assert.Equal("DnSpy.Analyzer", extension.Id);
		Assert.Equal(2, host.Features.Count);
		Assert.NotEmpty(host.Logs);

		using var workspace = new AssemblyWorkspace();
		var assembly = workspace.LoadAssembly(SamplePath);
		var method = assembly.FindTypeNode("DnSpy.SampleLibrary.TaskBoard")!.GetChildren()
			.First(n => n.Kind == AssemblyNodeKind.Method && n.Name == "BuildReportAsync");
		var result = extension.Analyze(workspace, method);
		Assert.Contains(result.Groups, g => g.Title.StartsWith("Callees", StringComparison.Ordinal) && g.Items.Count > 0);
		Assert.Contains(result.Groups, g => g.Title.StartsWith("Fields Accessed", StringComparison.Ordinal));
		Assert.NotEmpty(result.Summary);
	}

	[Fact]
	public void StringSearcherExtension_FindsIlLiteralsWithOwnerAndOffset()
	{
		var extension = new StringSearcherExtension();
		var host = new TestHost();
		extension.Initialize(host);
		Assert.Equal("DnSpy.StringSearcher", extension.Id);
		Assert.Equal(2, host.Features.Count);

		using var workspace = new AssemblyWorkspace();
		var assembly = workspace.LoadAssembly(SamplePath);
		var hits = extension.SearchStrings(workspace, "critical:", assembly: assembly);
		Assert.NotEmpty(hits);
		var hit = hits.First();
		Assert.Equal("critical: ", hit.Value);
		Assert.Equal("DnSpy.SampleLibrary.TaskBoard", hit.ContainingType);
		Assert.StartsWith("Classify(", hit.ContainingMethod);
		Assert.True(hit.ILOffset > 0);
		Assert.NotNull(hit.UserStringToken);
		Assert.Equal(assembly, hit.Assembly);
		Assert.Contains(assembly.FindTypeNode("DnSpy.SampleLibrary.TaskBoard")!.GetChildren(),
			n => n.Kind == AssemblyNodeKind.Method && n.Token == hit.MethodToken);
	}

	[Fact]
	public void StringSearcherExtension_Options_Work()
	{
		using var workspace = new AssemblyWorkspace();
		var assembly = workspace.LoadAssembly(SamplePath);
		var extension = new StringSearcherExtension();

		Assert.Empty(extension.SearchStrings(workspace, "CRITICAL:", matchCase: true, assembly: assembly));
		Assert.NotEmpty(extension.SearchStrings(workspace, "CRITICAL:", matchCase: false, assembly: assembly));
		Assert.NotEmpty(extension.SearchStrings(workspace, "crit.*:", useRegex: true, assembly: assembly));
		Assert.Empty(extension.SearchStrings(workspace, "[", useRegex: true, assembly: assembly));
		Assert.Empty(extension.SearchStrings(workspace, "crit", wholeWord: true, assembly: assembly));
		Assert.NotEmpty(extension.SearchStrings(workspace, "critical", wholeWord: true, assembly: assembly));
		Assert.Empty(extension.SearchStrings(workspace, ""));
		var limited = extension.SearchStrings(workspace, "e", maxResults: 2, assembly: assembly);
		Assert.Equal(2, limited.Count);
	}

	[Fact]
	public void ExtensionRegistry_DiscoversSimpleExtensions_AndCollectsFeatures()
	{
		var host = new TestHost();
		var registry = new ExtensionRegistry();
		registry.Discover(host, new[]
		{
			typeof(AnalyzerExtension).Assembly,
			typeof(StringSearcherExtension).Assembly,
			typeof(Example1Extension).Assembly,
		});

		Assert.Equal(4, registry.Loaded.Count);
		Assert.Contains(registry.Extensions, e => e.Id == "DnSpy.Analyzer" && e.Features.Count == 2);
		Assert.Contains(registry.Extensions, e => e.Id == "DnSpy.StringSearcher" && e.Features.Count == 2);
		Assert.Contains(registry.Extensions, e => e.Id == "DnSpy.Examples.Example1" && e.Features.Count == 1);
		Assert.Contains(registry.Extensions, e => e.Id == "DnSpy.Examples.Example2" && e.Features.Count == 1);
		Assert.NotNull(registry.Get<AnalyzerExtension>());
		Assert.NotNull(registry.Get<StringSearcherExtension>());
		Assert.NotEmpty(host.Features);
		Assert.Contains(host.Logs, l => l.Level == ExtensionLogLevel.Info && l.Message.Contains("Hello from Example 1", StringComparison.Ordinal));

		// Discovery is idempotent for a fresh registry using duplicate assembly references.
		var secondHost = new TestHost();
		var secondRegistry = new ExtensionRegistry();
		secondRegistry.Discover(secondHost, new[] { typeof(Example1Extension).Assembly, typeof(Example1Extension).Assembly });
		Assert.Equal(2, secondRegistry.Extensions.Count); // Examples assembly defines Example1 and Example2
	}
}
