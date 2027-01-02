using System.Reflection;
using DnSpy.Core;
using DnSpy.Extension.AsmEditor;
using DnSpy.Extensions;
using dnSpySample = DnSpy.SampleLibrary;
using Xunit;

namespace DnSpy.Extensions.Tests;

public sealed class AsmEditorExtensionTests
{
	private static string CreateTempDir()
	{
		var path = Path.Combine(Path.GetTempPath(), "dnspy-asm-editor-tests", Guid.NewGuid().ToString("N"));
		Directory.CreateDirectory(path);
		return path;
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

	private static (AssemblyWorkspace Workspace, LoadedAssembly Assembly) LoadSample()
	{
		var workspace = new AssemblyWorkspace();
		var assembly = workspace.LoadAssembly(typeof(dnSpySample.TaskBoard).Assembly.Location);
		return (workspace, assembly);
	}

	private static string DecompileWholeModuleIL(LoadedAssembly assembly, AssemblyWorkspace workspace)
	{
		var il = workspace.Decompiler.DecompileAssembly(assembly, DecompilerLanguage.IL);
		Assert.True(il.Success, il.Error);
		Assert.False(string.IsNullOrWhiteSpace(il.Text));
		return il.Text;
	}

	private static string DecompileTaskBoardCSharp(AssemblyWorkspace workspace, LoadedAssembly assembly)
	{
		var typeNode = assembly.FindTypeNode("DnSpy.SampleLibrary.TaskBoard");
		Assert.NotNull(typeNode);
		var csharp = workspace.Decompiler.Decompile(assembly, typeNode!.Token, DecompilerLanguage.CSharp);
		Assert.True(csharp.Success, csharp.Error);
		return csharp.Text;
	}

	[Fact]
	public async Task WholeModuleIL_RoundTrips_Through_ILAsm()
	{
		var dir = CreateTempDir();
		var originalWorkspace = new AssemblyWorkspace();
		var roundTripWorkspace = new AssemblyWorkspace();
		try
		{
			var original = originalWorkspace.LoadAssembly(typeof(dnSpySample.TaskBoard).Assembly.Location);
			var originalTypeCount = original.EnumerateTypeDefs().Count();
			var il = DecompileWholeModuleIL(original, originalWorkspace);
			Assert.Contains(".assembly extern System.Runtime", il);
			Assert.Contains("DnSpy.SampleLibrary.TaskBoard", il);

			var service = new ILAssemblyService();
			var outputPath = Path.Combine(dir, "nested", "roundtrip.dll");
			var result = await service.AssembleAsync(il, outputPath);

			Assert.True(result.Success, result.Error);
			Assert.Null(result.Error);
			Assert.Equal(Path.GetFullPath(outputPath), result.OutputPath);
			Assert.True(File.Exists(outputPath));
			Assert.True(new FileInfo(outputPath).Length > 1000);
			Assert.True(result.Elapsed >= TimeSpan.Zero);
			Assert.Equal("DnSpy.SampleLibrary", AssemblyName.GetAssemblyName(outputPath).Name);

			var reloaded = roundTripWorkspace.LoadAssembly(outputPath);
			Assert.Equal(originalTypeCount, reloaded.EnumerateTypeDefs().Count());

			var taskBoard = reloaded.FindTypeNode("DnSpy.SampleLibrary.TaskBoard");
			Assert.NotNull(taskBoard);
			var csharp = roundTripWorkspace.Decompiler.Decompile(reloaded, taskBoard!.Token, DecompilerLanguage.CSharp);
			Assert.True(csharp.Success, csharp.Error);
			Assert.Contains("BuildReportAsync", csharp.Text);
		}
		finally
		{
			originalWorkspace.Dispose();
			roundTripWorkspace.Dispose();
			TryDeleteDirectory(dir);
		}
	}

	[Fact]
	public async Task RoundTripEdit_ReplacesStringLiteral_In_IL()
	{
		var dir = CreateTempDir();
		var originalWorkspace = new AssemblyWorkspace();
		var editedWorkspace = new AssemblyWorkspace();
		try
		{
			var original = originalWorkspace.LoadAssembly(typeof(dnSpySample.TaskBoard).Assembly.Location);
			var il = DecompileWholeModuleIL(original, originalWorkspace);
			Assert.Contains("ldstr \"imported\"", il);
			const string marker = "roundtripped-marker-7f3a";
			var editedIl = il.Replace("ldstr \"imported\"", $"ldstr \"{marker}\"", StringComparison.Ordinal);
			Assert.NotEqual(il, editedIl);

			var service = new ILAssemblyService();
			var outputPath = Path.Combine(dir, "edited.dll");
			var result = await service.AssembleAsync(editedIl, outputPath);

			Assert.True(result.Success, result.Error);
			Assert.Null(result.Error);
			Assert.Equal(Path.GetFullPath(outputPath), result.OutputPath);

			var edited = editedWorkspace.LoadAssembly(outputPath);
			var csharp = DecompileTaskBoardCSharp(editedWorkspace, edited);
			Assert.Contains(marker, csharp);
			Assert.DoesNotContain("\"imported\"", csharp);
		}
		finally
		{
			originalWorkspace.Dispose();
			editedWorkspace.Dispose();
			TryDeleteDirectory(dir);
		}
	}

	[Fact]
	public async Task InvalidIL_ReturnsFailure_And_DoesNotClobberExistingOutput()
	{
		var dir = CreateTempDir();
		try
		{
			const string invalidIl = ".assembly Bad { .method public static void Foo() cil managed { this_is_not_an_opcode } }";
			var service = new ILAssemblyService();

			var newOutput = Path.Combine(dir, "bad-new.dll");
			var newResult = await service.AssembleAsync(invalidIl, newOutput);
			Assert.False(newResult.Success);
			Assert.False(string.IsNullOrWhiteSpace(newResult.Error));
			Assert.Null(newResult.OutputPath);
			Assert.False(File.Exists(newOutput));

			var existingOutput = Path.Combine(dir, "bad-existing.dll");
			var sentinel = new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 };
			await File.WriteAllBytesAsync(existingOutput, sentinel);
			var existingResult = await service.AssembleAsync(invalidIl, existingOutput);
			Assert.False(existingResult.Success);
			Assert.False(string.IsNullOrWhiteSpace(existingResult.Error));
			Assert.Null(existingResult.OutputPath);
			Assert.Equal(sentinel, await File.ReadAllBytesAsync(existingOutput));
		}
		finally
		{
			TryDeleteDirectory(dir);
		}
	}

	[Fact]
	public async Task AssembleFile_ReadsILFromDisk()
	{
		var dir = CreateTempDir();
		var originalWorkspace = new AssemblyWorkspace();
		try
		{
			var original = originalWorkspace.LoadAssembly(typeof(dnSpySample.TaskBoard).Assembly.Location);
			var il = DecompileWholeModuleIL(original, originalWorkspace);
			var ilPath = Path.Combine(dir, "module.il");
			await File.WriteAllTextAsync(ilPath, il);

			var service = new ILAssemblyService();
			var outputPath = Path.Combine(dir, "from-file.dll");
			var result = await service.AssembleFileAsync(ilPath, outputPath);

			Assert.True(result.Success, result.Error);
			Assert.Null(result.Error);
			Assert.True(File.Exists(outputPath));

			var missingResult = await service.AssembleFileAsync(Path.Combine(dir, "missing.il"), Path.Combine(dir, "nope.dll"));
			Assert.False(missingResult.Success);
			Assert.False(string.IsNullOrWhiteSpace(missingResult.Error));
		}
		finally
		{
			originalWorkspace.Dispose();
			TryDeleteDirectory(dir);
		}
	}

	[Fact]
	public void FindILAsmPath_ReturnsExistingExecutable()
	{
		var service = new ILAssemblyService();
		var path = service.FindILAsmPath();

		Assert.False(string.IsNullOrWhiteSpace(path));
		Assert.True(File.Exists(path));
		if (!OperatingSystem.IsWindows())
		{
			var mode = File.GetUnixFileMode(path!);
			const UnixFileMode executeBits = UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute;
			Assert.NotEqual(0, (int)(mode & executeBits));
		}
	}

	[Fact]
	public void ExtensionMetadata_And_Initialize_RegisterFeatures()
	{
		var extension = new AsmEditorExtension();
		Assert.Equal("DnSpy.AsmEditor", extension.Id);
		Assert.Equal("Assembly Editor", extension.Name);
		Assert.Equal(DnSpy.Core.ProductInfo.Version, extension.Version);
		Assert.Equal("Editing", extension.Category);
		Assert.False(string.IsNullOrWhiteSpace(extension.Description));
		Assert.NotNull(extension.ILAssembly);

		var host = new FakeExtensionHost();
		extension.Initialize(host);

		Assert.Equal(["asm-rename", "asm-save", "asm-il-roundtrip", "asm-csharp-edit", "asm-vb-edit"], host.Features.Select(f => f.Id).ToArray());
		Assert.Contains(host.Features, f => f.Id == "asm-save" && f.Title.Contains("Save", StringComparison.OrdinalIgnoreCase));
		Assert.Contains(host.Features, f => f.Id == "asm-il-roundtrip" && f.Title.Contains("IL", StringComparison.OrdinalIgnoreCase));
		Assert.Contains(host.Features, f => f.Id == "asm-csharp-edit" && f.Title.Contains("C#", StringComparison.OrdinalIgnoreCase));
		Assert.Contains(host.Features, f => f.Id == "asm-vb-edit" && f.Title.Contains("Visual Basic", StringComparison.OrdinalIgnoreCase));
		Assert.NotEmpty(host.Messages);
	}

	private sealed class FakeExtensionHost : IExtensionHost
	{
		public string AppVersion => "test";
		public List<ExtensionFeature> Features { get; } = new();
		public List<(string Message, ExtensionLogLevel Level)> Messages { get; } = new();

		public void RegisterFeature(ExtensionFeature feature) => Features.Add(feature);

		public void Log(string message, ExtensionLogLevel level = ExtensionLogLevel.Info) => Messages.Add((message, level));
	}
}
