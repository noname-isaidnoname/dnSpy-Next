using DnSpy.Core;
using DnSpy.Extension.AsmEditor;
using dnlib.DotNet;
using Xunit;
using dnSpySample = DnSpy.SampleLibrary;

namespace DnSpy.Tests;

public sealed class AsmEditorAttributesTests
{
	[Fact]
	public async Task EditAssemblyAttributes_CreateSource_CompileAndApply_ReplacesAssemblyAttributes()
	{
		var dir = Path.Combine(Path.GetTempPath(), "dnspy-asmattrs", Guid.NewGuid().ToString("N"));
		Directory.CreateDirectory(dir);
		try
		{
			var path = Path.Combine(dir, "DnSpy.SampleLibrary.dll");
			File.Copy(typeof(dnSpySample.TaskBoard).Assembly.Location, path, overwrite: true);
			using var workspace = new AssemblyWorkspace();
			var assembly = workspace.LoadAssembly(path);
			var service = new CSharpEditorService();
			var doc = service.CreateAssemblySource(assembly);
			Assert.Contains("[assembly:", doc.Text, StringComparison.Ordinal);
			var edited = doc with { Text = doc.Text + "\n[assembly: System.Reflection.AssemblyTrademark(\"attributes-edited\")]\n" };
			var result = await service.CompileAndApplyAssemblyAsync(assembly, new[] { edited });
			Assert.True(result.Success, string.Join(" | ", result.Diagnostics.Select(d => d.Message)));
			Assert.NotNull(assembly.GetInMemoryModuleBytes());
			using var saved = ModuleDefMD.Load(assembly.GetInMemoryModuleBytes()!, new ModuleCreationOptions { TryToLoadPdbFromDisk = false });
			Assert.Contains(saved.Assembly!.CustomAttributes, ca => ca.TypeFullName == "System.Reflection.AssemblyTrademarkAttribute" && ca.ConstructorArguments[0].Value?.ToString() == "attributes-edited");
			// Module attributes and declarative security survive too.
			Assert.True(saved.Assembly.CustomAttributes.Count > 1);
			Assert.NotEmpty(saved.Assembly.DeclSecurities);
		}
		finally
		{
			try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { }
		}
	}
}
