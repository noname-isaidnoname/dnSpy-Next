using DnSpy.Core;
using Xunit;
using SampleTaskBoard = DnSpy.SampleLibrary.TaskBoard;

namespace DnSpy.Core.Tests;

public sealed class SearchTests
{
	private static string SampleAssemblyPath => typeof(SampleTaskBoard).Assembly.Location;

	private static AssemblyWorkspace LoadSample(out LoadedAssembly assembly)
	{
		var workspace = new AssemblyWorkspace();
		assembly = workspace.LoadAssembly(SampleAssemblyPath);
		return workspace;
	}

	[Fact]
	public void LoadWorkspace_TreeContainsExpectedTypes()
	{
		using var workspace = LoadSample(out var assembly);

		Assert.Contains("DnSpy.SampleLibrary", assembly.DisplayName);
		var nodes = assembly.EnumerateAllNodes().ToList();
		Assert.Contains(nodes, n => n.Kind == AssemblyNodeKind.Type && n.DisplayName == "TaskBoard");
		Assert.Contains(nodes, n => n.Kind == AssemblyNodeKind.Type && n.DisplayName == "InMemoryTaskRepository");

		var taskBoard = assembly.FindTypeNode("DnSpy.SampleLibrary.TaskBoard");
		Assert.NotNull(taskBoard);
		Assert.Equal("TaskBoard", taskBoard.DisplayName);
		Assert.Equal("DnSpy.SampleLibrary.TaskBoard", taskBoard.FullName);
	}

	[Fact]
	public void Search_Types_FindsTaskBoard()
	{
		using var workspace = LoadSample(out var assembly);
		var service = new AssemblySearchService();

		var response = service.Search(workspace, new SearchOptions("TaskBoard", SearchKind.Types));

		Assert.Null(response.Error);
		Assert.False(response.Truncated);
		var hit = response.Results.First(r => r.Title == "DnSpy.SampleLibrary.TaskBoard");
		Assert.Equal(SearchResultKind.Type, hit.Kind);
		Assert.Equal(assembly, hit.Assembly);
		Assert.Equal("type in DnSpy.SampleLibrary", hit.Subtitle);
		Assert.NotNull(hit.Detail);
		Assert.Contains("0x", hit.Detail);
		Assert.NotNull(assembly.FindNodeByToken(hit.Token));
	}

	[Fact]
	public void Search_Members_FindsStreamAsync()
	{
		using var workspace = LoadSample(out var assembly);
		var service = new AssemblySearchService();

		var response = service.Search(workspace, new SearchOptions("StreamAsync", SearchKind.Members));

		Assert.Null(response.Error);
		var hit = response.Results.First(r => r.Kind == SearchResultKind.Method && r.Title.Contains("StreamAsync"));
		Assert.Contains("TaskBoard.StreamAsync", hit.Title);
		Assert.Contains("method in", hit.Subtitle);
		Assert.Contains("DnSpy.SampleLibrary.TaskBoard", hit.Subtitle);
		Assert.Contains("DnSpy.SampleLibrary", hit.Subtitle);
		var node = assembly.FindNodeByToken(hit.Token);
		Assert.NotNull(node);
		Assert.Equal(AssemblyNodeKind.Method, node.Kind);
		Assert.Equal("StreamAsync", node.Name);
	}

	[Fact]
	public void Search_Members_MatchesTypeAndMemberWords()
	{
		using var workspace = LoadSample(out _);
		var service = new AssemblySearchService();

		var response = service.Search(workspace, new SearchOptions("TaskBoard Import", SearchKind.Members));

		Assert.Null(response.Error);
		Assert.Contains(response.Results, r => r.Kind == SearchResultKind.Method && r.Title.Contains("ImportAsync"));
	}

	[Fact]
	public void Search_Strings_FindsCriticalLiteralWithUserStringToken()
	{
		using var workspace = LoadSample(out var assembly);
		var service = new AssemblySearchService();

		var response = service.Search(workspace, new SearchOptions("critical:", SearchKind.Strings));

		Assert.Null(response.Error);
		var hit = response.Results.First(r => r.Kind == SearchResultKind.String && r.Title.Contains("critical:"));
		Assert.Equal("critical: ", hit.Title);
		Assert.Contains("string in", hit.Subtitle);
		Assert.Contains("TaskBoard", hit.Subtitle);
		Assert.Contains("Classify", hit.Subtitle);
		Assert.NotNull(hit.StringToken);
		Assert.Equal(0x70000000u, unchecked((uint)hit.StringToken.Value) & 0xFF000000u);
		var classify = assembly.FindTypeNode("DnSpy.SampleLibrary.TaskBoard")!
			.GetChildren()
			.First(n => n.Kind == AssemblyNodeKind.Method && n.Name == "Classify");
		Assert.Equal(classify.Token, hit.Token);
	}

	[Fact]
	public void Search_Types_FindsNestedAndAllKindsOrdered()
	{
		using var workspace = LoadSample(out _);
		var service = new AssemblySearchService();

		var response = service.Search(workspace, new SearchOptions("Priority", SearchKind.Types));
		Assert.Contains(response.Results, r => r.Kind == SearchResultKind.Type && r.Title == "DnSpy.SampleLibrary.Priority");

		var all = service.Search(workspace, new SearchOptions("TaskBoard", SearchKind.All));
		Assert.NotEmpty(all.Results);
		var lastType = all.Results.ToList().FindLastIndex(r => r.Kind == SearchResultKind.Type);
		var firstMember = all.Results.ToList().FindIndex(r => r.Kind is SearchResultKind.Method or SearchResultKind.Field or SearchResultKind.Property or SearchResultKind.Event);
		Assert.True(lastType >= 0);
		Assert.True(firstMember < 0 || lastType < firstMember);
	}

	[Fact]
	public void Search_KindsAreIsolated()
	{
		using var workspace = LoadSample(out _);
		var service = new AssemblySearchService();

		Assert.Empty(service.Search(workspace, new SearchOptions("critical:", SearchKind.Types)).Results);
		Assert.Empty(service.Search(workspace, new SearchOptions("critical:", SearchKind.Members)).Results);
		Assert.Empty(service.Search(workspace, new SearchOptions("TaskBoard", SearchKind.Strings)).Results);
	}

	[Fact]
	public void Search_MatchCaseIsRespected()
	{
		using var workspace = LoadSample(out _);
		var service = new AssemblySearchService();

		var insensitive = service.Search(workspace, new SearchOptions("taskboard", SearchKind.Types));
		Assert.Contains(insensitive.Results, r => r.Title == "DnSpy.SampleLibrary.TaskBoard");

		var sensitive = service.Search(workspace, new SearchOptions("taskboard", SearchKind.Types, MatchCase: true));
		Assert.Null(sensitive.Error);
		Assert.Empty(sensitive.Results);

		var exact = service.Search(workspace, new SearchOptions("TaskBoard", SearchKind.Types, MatchCase: true));
		Assert.Contains(exact.Results, r => r.Title == "DnSpy.SampleLibrary.TaskBoard");
	}

	[Fact]
	public void Search_Regex_WorksAndReportsInvalidPatterns()
	{
		using var workspace = LoadSample(out _);
		var service = new AssemblySearchService();

		var regex = service.Search(workspace, new SearchOptions(@"^DnSpy\.SampleLibrary\.TaskBoard$", SearchKind.Types, UseRegex: true));
		Assert.Null(regex.Error);
		Assert.Contains(regex.Results, r => r.Title == "DnSpy.SampleLibrary.TaskBoard");

		var caseInsensitiveRegex = service.Search(workspace, new SearchOptions(@"^dnspy\.samplelibrary\.taskboard$", SearchKind.Types, UseRegex: true));
		Assert.Contains(caseInsensitiveRegex.Results, r => r.Title == "DnSpy.SampleLibrary.TaskBoard");

		var invalid = service.Search(workspace, new SearchOptions("[", SearchKind.Types, UseRegex: true));
		Assert.NotNull(invalid.Error);
		Assert.Empty(invalid.Results);
		Assert.Equal(0, invalid.TotalCount);
		Assert.False(invalid.Truncated);
	}

	[Fact]
	public void Search_WholeWordUsesIdentifierBoundaries()
	{
		using var workspace = LoadSample(out _);
		var service = new AssemblySearchService();

		var substring = service.Search(workspace, new SearchOptions("TaskBoard", SearchKind.Types));
		Assert.Contains(substring.Results, r => r.Title == "DnSpy.SampleLibrary.TaskBoard");

		var partial = service.Search(workspace, new SearchOptions("Task", SearchKind.Types, WholeWord: true));
		Assert.Empty(partial.Results);

		var whole = service.Search(workspace, new SearchOptions("TaskBoard", SearchKind.Types, WholeWord: true));
		Assert.Contains(whole.Results, r => r.Title == "DnSpy.SampleLibrary.TaskBoard");

		var memberPartial = service.Search(workspace, new SearchOptions("Import", SearchKind.Members, WholeWord: true));
		Assert.DoesNotContain(memberPartial.Results, r => r.Title.Contains("ImportAsync"));
	}

	[Fact]
	public void Search_MaxResultsTruncates()
	{
		using var workspace = LoadSample(out _);
		var service = new AssemblySearchService();

		var response = service.Search(workspace, new SearchOptions("a", SearchKind.All, MaxResults: 3));

		Assert.Null(response.Error);
		Assert.Equal(3, response.Results.Count);
		Assert.True(response.Truncated);
		Assert.True(response.TotalCount > 3);
	}

	[Fact]
	public void Search_ScopesToSelectedAssembly()
	{
		using var workspace = new AssemblyWorkspace();
		var sample = workspace.LoadAssembly(SampleAssemblyPath);
		var core = workspace.LoadAssembly(typeof(AssemblySearchService).Assembly.Location);
		var service = new AssemblySearchService();

		var unscoped = service.Search(workspace, new SearchOptions("AssemblySearchService", SearchKind.Types));
		Assert.Contains(unscoped.Results, r => r.Assembly == core);

		var scopedToSample = service.Search(workspace, new SearchOptions("AssemblySearchService", SearchKind.Types) { Assembly = sample });
		Assert.All(scopedToSample.Results, r => Assert.Equal(sample, r.Assembly));
		Assert.DoesNotContain(scopedToSample.Results, r => r.Assembly == core);

		var scopedToCore = service.Search(workspace, new SearchOptions("AssemblySearchService", SearchKind.Types) { Assembly = core });
		Assert.Contains(scopedToCore.Results, r => r.Assembly == core);
		Assert.All(scopedToCore.Results, r => Assert.Equal(core, r.Assembly));
	}

	[Fact]
	public void Search_EmptyQueryReturnsEmptyWithoutError()
	{
		using var workspace = LoadSample(out _);
		var service = new AssemblySearchService();

		var response = service.Search(workspace, new SearchOptions("", SearchKind.All));

		Assert.Null(response.Error);
		Assert.Empty(response.Results);
		Assert.Equal(0, response.TotalCount);
		Assert.False(response.Truncated);
		Assert.True(response.Elapsed >= TimeSpan.Zero);
	}
}
