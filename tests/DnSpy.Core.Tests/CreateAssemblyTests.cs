using dnlib.DotNet;
using Xunit;

namespace DnSpy.Core.Tests;

public sealed class CreateAssemblyTests
{
	private static string CreateTempDir()
	{
		var dir = Path.Combine(Path.GetTempPath(), "dnspy-create-assembly-tests", Guid.NewGuid().ToString("N"));
		Directory.CreateDirectory(dir);
		return dir;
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
			// best-effort cleanup
		}
	}

	[Fact]
	public void CreateAssembly_LoadsInMemory_SavesAndReloads()
	{
		var dir = CreateTempDir();
		using var workspace = new AssemblyWorkspace();
		try
		{
			var path = Path.Combine(dir, "NewLib.dll");
			var assembly = workspace.CreateAssembly("NewLib", path);

			Assert.Single(workspace.Assemblies);
			Assert.Same(assembly, workspace.FindByPath(path));
			Assert.Equal(Path.GetFullPath(path), assembly.Path);
			Assert.Equal("NewLib", assembly.Name);
			Assert.Equal(ModuleKind.Dll, assembly.ModuleKind);
			Assert.NotNull(assembly.Assembly);
			Assert.Equal("NewLib", assembly.Assembly!.Name.String);
			Assert.Contains(assembly.Module.Types, t => t.IsGlobalModuleType);
			Assert.True(assembly.IsDirty);
			Assert.True(assembly.HasInMemoryEdits);
			Assert.False(File.Exists(path));
			Assert.NotNull(assembly.GetInMemoryModuleBytes());
			Assert.Contains(workspace.Assemblies, a => ReferenceEquals(a, assembly));

			// Explorer exposes assembly -> module -> global namespace.
			var moduleNode = assembly.Tree.GetChildren().Single();
			Assert.Equal(AssemblyNodeCategory.Module, moduleNode.Category);
			var globalNamespace = moduleNode.GetChildren().Single(c => c.Kind == AssemblyNodeKind.Namespace);
			Assert.Equal("{ }", globalNamespace.Name);

			// Metadata editing and decompilation work before the file exists on disk.
			var editor = new MetadataEditor();
			var created = editor.CreateType(assembly, new TypeDefOptions { Namespace = "Demo", Name = "Widget" });
			Assert.True(created.Success, created.Error);
			var typeNode = assembly.FindTypeNode("Demo.Widget");
			Assert.NotNull(typeNode);
			var decompiled = workspace.Decompiler.Decompile(assembly, typeNode!.Token, DecompilerLanguage.CSharp);
			Assert.Null(decompiled.Error);
			Assert.Contains("class Widget", decompiled.Text);
			var il = workspace.Decompiler.DecompileAssembly(assembly, DecompilerLanguage.IL);
			Assert.Null(il.Error);
			Assert.Contains("NewLib", il.Text);

			// Saving to the virtual path writes a valid assembly and clears unsaved state.
			new AssemblyEditor().SaveAs(assembly, path);
			Assert.True(File.Exists(path));
			Assert.False(assembly.IsDirty);
			Assert.False(assembly.HasInMemoryEdits);

			// Save As to another path also round-trips, and the original assembly state is preserved.
			var copyPath = Path.Combine(dir, "Copy.dll");
			new AssemblyEditor().SaveAs(assembly, copyPath);
			Assert.True(File.Exists(copyPath));
			Assert.False(assembly.IsDirty);
			using (var copy = ModuleDefMD.Load(copyPath))
			{
				Assert.Equal("NewLib", copy.Assembly!.Name.String);
				Assert.Contains(copy.Types, t => t.Namespace == "Demo" && t.Name == "Widget");
			}

			using (var saved = ModuleDefMD.Load(path))
			{
				Assert.NotNull(saved.Assembly);
				Assert.Equal("NewLib", saved.Assembly!.Name.String);
				Assert.Contains(saved.Types, t => t.Namespace == "Demo" && t.Name == "Widget");
			}

			using var reloadedWorkspace = new AssemblyWorkspace();
			var reloaded = reloadedWorkspace.LoadAssembly(path);
			Assert.Equal("NewLib", reloaded.Name);
			Assert.NotNull(reloaded.Assembly);
			Assert.NotNull(reloaded.FindTypeNode("Demo.Widget"));
		}
		finally
		{
			TryDeleteDirectory(dir);
		}
	}

	[Fact]
	public void CreateNetModule_HasNoAssemblyDef_SavesAndReloadsWithSaveOptions()
	{
		var dir = CreateTempDir();
		using var workspace = new AssemblyWorkspace();
		try
		{
			var path = Path.Combine(dir, "NewMod.netmodule");
			var assembly = workspace.CreateNetModule("NewMod", path);

			Assert.Equal("NewMod", assembly.Name);
			Assert.Equal("NewMod", assembly.ModuleName);
			Assert.Equal(ModuleKind.NetModule, assembly.ModuleKind);
			Assert.Null(assembly.Module.Assembly);
			Assert.Null(assembly.Assembly);
			Assert.True(assembly.IsDirty);
			Assert.True(assembly.HasInMemoryEdits);
			Assert.False(File.Exists(path));

			var create = new MetadataEditor().CreateType(assembly, new TypeDefOptions { Namespace = "", Name = "ModuleType" });
			Assert.True(create.Success, create.Error);

			// Save Module path with default options.
			var options = ModuleSaveOptions.CreateDefault(assembly.Module);
			Assert.Equal(ModuleKind.NetModule, options.ModuleKind);
			new AssemblyEditor().SaveAs(assembly, path, options);
			Assert.True(File.Exists(path));
			Assert.False(assembly.IsDirty);
			Assert.False(assembly.HasInMemoryEdits);

			using (var saved = ModuleDefMD.Load(path))
			{
				Assert.Null(saved.Assembly);
				Assert.Equal(ModuleKind.NetModule, saved.Kind);
				Assert.Contains(saved.Types, t => t.Namespace == "" && t.Name == "ModuleType");
			}

			using var reloadedWorkspace = new AssemblyWorkspace();
			var reloaded = reloadedWorkspace.LoadAssembly(path);
			Assert.Equal("NewMod", reloaded.Name);
			Assert.Null(reloaded.Assembly);
			Assert.Equal(ModuleKind.NetModule, reloaded.ModuleKind);
			Assert.Equal(".netmodule", reloaded.DefaultFileExtension);
			Assert.Same(reloaded, reloadedWorkspace.FindByName("NewMod"));
			Assert.NotNull(reloaded.FindTypeNode("ModuleType"));
			var decompiled = reloadedWorkspace.Decompiler.Decompile(reloaded, reloaded.FindTypeNode("ModuleType")!.Token, DecompilerLanguage.CSharp);
			Assert.Null(decompiled.Error);
			Assert.Contains("class ModuleType", decompiled.Text);

			// Plain Save As (without explicit options) also writes a valid netmodule.
			using var plainWorkspace = new AssemblyWorkspace();
			var plainPath = Path.Combine(dir, "PlainMod.netmodule");
			var plain = plainWorkspace.CreateNetModule("PlainMod", plainPath);
			new AssemblyEditor().SaveAs(plain, plainPath);
			using (var savedPlain = ModuleDefMD.Load(plainPath))
			{
				Assert.Null(savedPlain.Assembly);
				Assert.Equal(ModuleKind.NetModule, savedPlain.Kind);
			}
		}
		finally
		{
			TryDeleteDirectory(dir);
		}
	}

	[Fact]
	public void CreateAssembly_DefaultVirtualPath_AndValidation()
	{
		using var workspace = new AssemblyWorkspace();
		var assembly = workspace.CreateAssembly("VirtualName");
		Assert.Equal(Path.GetFullPath(Path.Combine(Directory.GetCurrentDirectory(), "VirtualName.dll")), assembly.Path);
		Assert.False(File.Exists(assembly.Path));
		Assert.Equal(".dll", assembly.DefaultFileExtension);
		Assert.False(assembly.IsNetModule);
		var module = workspace.CreateNetModule("VirtualModule");
		Assert.Equal(Path.GetFullPath(Path.Combine(Directory.GetCurrentDirectory(), "VirtualModule.netmodule")), module.Path);
		Assert.True(module.IsNetModule);
		Assert.Equal(".netmodule", module.DefaultFileExtension);
		Assert.Throws<ArgumentException>(() => workspace.CreateAssembly(""));
		Assert.Throws<ArgumentException>(() => workspace.CreateAssembly("   "));
		Assert.Throws<ArgumentException>(() => workspace.CreateAssembly("../Bad"));
		Assert.Throws<ArgumentException>(() => workspace.CreateAssembly("Bad/Name"));
		Assert.Throws<ArgumentException>(() => workspace.CreateAssembly(".."));
		Assert.Throws<InvalidOperationException>(() => workspace.CreateAssembly("Another", assembly.Path));
		Assert.Equal("Trimmed", AssemblyWorkspace.ValidateNewModuleName("  Trimmed  "));
	}
}
