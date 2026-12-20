using dnSpySample = DnSpy.SampleLibrary;
using Xunit;

namespace DnSpy.Core.Tests;

public sealed class ExportTests
{
	private static string CreateTempTarget()
	{
		return Path.Combine(Path.GetTempPath(), "dnspy-export-tests", Guid.NewGuid().ToString("N"));
	}

	private static void TryDeleteDirectory(string path)
	{
		try
		{
			if (Directory.Exists(path))
				Directory.Delete(path, recursive: true);
		}
		catch
		{
			// best-effort cleanup of temp output
		}
	}

	[Fact]
	public void Export_SampleLibrary_ProducesProjectAndSourceFiles()
	{
		var target = CreateTempTarget();
		try
		{
			using var workspace = new AssemblyWorkspace();
			var assembly = workspace.LoadAssembly(typeof(dnSpySample.TaskBoard).Assembly.Location);

			var result = new ProjectExporter().Export(assembly, new ExportOptions(target));

			Assert.True(result.Success, string.Join(Environment.NewLine, result.Errors));
			Assert.Empty(result.Errors);
			Assert.Equal(Path.GetFullPath(target), result.ProjectDirectory);
			Assert.True(Directory.Exists(result.ProjectDirectory));
			Assert.NotEmpty(result.ProjectFile);
			Assert.True(File.Exists(result.ProjectFile), $"Project file missing: {result.ProjectFile}");
			Assert.EndsWith(".csproj", result.ProjectFile, StringComparison.OrdinalIgnoreCase);
			Assert.Equal(Path.GetFullPath(target), Path.GetDirectoryName(result.ProjectFile));

			var csFiles = result.Files.Where(f => f.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)).ToList();
			Assert.NotEmpty(csFiles);
			Assert.Contains(result.Files, f => f.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase));
			Assert.All(result.Files, f => Assert.False(Path.IsPathRooted(f)));
			Assert.Equal(result.Files.OrderBy(f => f, StringComparer.Ordinal), result.Files);

			var allCSharp = string.Join("\n", csFiles.Select(f => File.ReadAllText(Path.Combine(result.ProjectDirectory, f))));
			Assert.Contains("TaskBoard", allCSharp);
			Assert.Contains("BuildReportAsync", allCSharp);

			var projectText = File.ReadAllText(result.ProjectFile);
			Assert.Contains("Sdk", projectText);
			Assert.Contains("<Project", projectText);
		}
		finally
		{
			TryDeleteDirectory(target);
		}
	}

	[Fact]
	public void Export_NonEmptyTargetDirectory_Throws()
	{
		var target = CreateTempTarget();
		try
		{
			Directory.CreateDirectory(target);
			File.WriteAllText(Path.Combine(target, "existing.txt"), "data");

			using var workspace = new AssemblyWorkspace();
			var assembly = workspace.LoadAssembly(typeof(dnSpySample.TaskBoard).Assembly.Location);

			var ex = Assert.Throws<InvalidOperationException>(
				() => new ProjectExporter().Export(assembly, new ExportOptions(target)));
			Assert.Contains("not empty", ex.Message, StringComparison.OrdinalIgnoreCase);
		}
		finally
		{
			TryDeleteDirectory(target);
		}
	}

	[Fact]
	public void Export_Cancelled_ThrowsOperationCanceled()
	{
		var target = CreateTempTarget();
		try
		{
			using var workspace = new AssemblyWorkspace();
			var assembly = workspace.LoadAssembly(typeof(dnSpySample.TaskBoard).Assembly.Location);
			using var cts = new CancellationTokenSource();
			cts.Cancel();

			Assert.ThrowsAny<OperationCanceledException>(
				() => new ProjectExporter().Export(assembly, new ExportOptions(target), cts.Token));
		}
		finally
		{
			TryDeleteDirectory(target);
		}
	}
}
