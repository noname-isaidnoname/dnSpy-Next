using DnSpy.Core;
using DnSpy.Extensions;
using DnSpy.Extension.AsmEditor;
using dnlib.DotNet;
using dnSpySample = DnSpy.SampleLibrary;
using Xunit;

namespace DnSpy.Tests;

public sealed class VisualBasicEditorTests
{
	private static string CopySample()
	{
		var dir = Path.Combine(Path.GetTempPath(), "dnspy-vb-editor", Guid.NewGuid().ToString("N"));
		Directory.CreateDirectory(dir);
		var path = Path.Combine(dir, "DnSpy.SampleLibrary.dll");
		File.Copy(typeof(dnSpySample.TaskBoard).Assembly.Location, path, overwrite: true);
		return path;
	}

	private static void AssertNoErrors(CSharpCompileResult result)
	{
		Assert.True(result.Success, string.Join(Environment.NewLine, result.Diagnostics.Select(d => $"{d.Severity} {d.Id} {d.File}({d.Line},{d.Column}): {d.Message}")));
	}

	[Fact]
	public async Task VisualBasic_AddType_CompileAndMerge()
	{
		var path = CopySample();
		try
		{
			using var workspace = new AssemblyWorkspace();
			var assembly = workspace.LoadAssembly(path, new AssemblyLoadOptions { LoadSymbols = false });
			var service = new VisualBasicEditorService();
			var doc = service.CreateNewTypeSource(new NewTypeOptions
			{
				Namespace = "VbAdded",
				Name = "Generated",
				Kind = NewTypeKind.Class,
				BaseType = "System.Object",
			});
			Assert.Contains("Namespace VbAdded", doc.Text);
			Assert.Contains("Class Generated", doc.Text);
			var withMember = doc with
			{
				Text = doc.Text.Replace("End Class", "\tPublic Function Value() As Integer\n\t\tReturn 123\n\tEnd Function\n\tEnd Class"),
			};
			var result = await service.CompileAndAddTypesAsync(assembly, new[] { withMember });
			AssertNoErrors(result);
			var added = assembly.Module.GetTypes().FirstOrDefault(t => t.Namespace == "VbAdded" && t.Name == "Generated");
			Assert.NotNull(added);
			Assert.Contains(added!.Methods, m => m.Name == "Value");
		}
		finally
		{
			try { Directory.Delete(Path.GetDirectoryName(path)!, true); } catch { }
		}
	}

	[Fact]
	public async Task VisualBasic_EditType_SourceConversionAndCompileApply()
	{
		var path = CopySample();
		try
		{
			using var workspace = new AssemblyWorkspace();
			var assembly = workspace.LoadAssembly(path, new AssemblyLoadOptions { LoadSymbols = false });
			var service = new VisualBasicEditorService();
			var type = assembly.Module.GetTypes().First(t => t.Namespace == "DnSpy.SampleLibrary" && t.Name == "WorkItem");
			var doc = service.CreateTypeSource(assembly, unchecked((int)type.MDToken.Raw));
			Assert.Contains("Class WorkItem", doc.Text, StringComparison.OrdinalIgnoreCase);
			var lines = doc.Text.Replace("\r\n", "\n").Split('\n').ToList();
			int endClass = lines.FindLastIndex(l => l.Trim().Equals("End Class", StringComparison.OrdinalIgnoreCase));
			Assert.True(endClass >= 0, "VB source has no End Class:\n" + doc.Text);
			lines.Insert(endClass, "    Public Function VbParityMethod() As Integer");
			lines.Insert(endClass + 1, "        Return 77");
			lines.Insert(endClass + 2, "    End Function");
			var edited = doc with { Text = string.Join("\n", lines) };
			var result = await service.CompileAndApplyAsync(assembly, unchecked((int)type.MDToken.Raw), new[] { edited });
			AssertNoErrors(result);
			var updated = assembly.Module.GetTypes().First(t => t.Namespace == "DnSpy.SampleLibrary" && t.Name == "WorkItem");
			Assert.Contains(updated.Methods, m => m.Name == "VbParityMethod");
		}
		finally
		{
			try { Directory.Delete(Path.GetDirectoryName(path)!, true); } catch { }
		}
	}

	[Fact]
	public async Task VisualBasic_EditAssemblyAttributes_CompileAndApply()
	{
		var path = CopySample();
		try
		{
			using var workspace = new AssemblyWorkspace();
			var assembly = workspace.LoadAssembly(path, new AssemblyLoadOptions { LoadSymbols = false });
			var service = new VisualBasicEditorService();
			var doc = service.CreateAssemblySource(assembly);
			Assert.Contains("<Assembly:", doc.Text, StringComparison.Ordinal);
			var edited = doc with { Text = doc.Text + "\n<Assembly: System.Reflection.AssemblyTrademark(\"vb-edited\")>\n" };
			var result = await service.CompileAndApplyAssemblyAsync(assembly, new[] { edited });
			AssertNoErrors(result);
			using var saved = ModuleDefMD.Load(assembly.GetInMemoryModuleBytes()!, new ModuleCreationOptions { TryToLoadPdbFromDisk = false });
			Assert.Contains(saved.Assembly!.CustomAttributes, ca => ca.TypeFullName == "System.Reflection.AssemblyTrademarkAttribute" && ca.ConstructorArguments[0].Value?.ToString() == "vb-edited");
		}
		finally
		{
			try { Directory.Delete(Path.GetDirectoryName(path)!, true); } catch { }
		}
	}

	[Fact]
	public async Task VisualBasic_AddMembersAndCompletions()
	{
		var path = CopySample();
		try
		{
			using var workspace = new AssemblyWorkspace();
			var assembly = workspace.LoadAssembly(path, new AssemblyLoadOptions { LoadSymbols = false });
			var service = new VisualBasicEditorService();
			var type = assembly.Module.GetTypes().First(t => t.Namespace == "DnSpy.SampleLibrary" && t.Name == "WorkItem");
			var doc = service.CreateAddMembersSource(assembly, unchecked((int)type.MDToken.Raw));
			Assert.Contains("Class WorkItem", doc.Text, StringComparison.OrdinalIgnoreCase);
			var lines = doc.Text.Replace("\r\n", "\n").Split('\n').ToList();
			int endClass = lines.FindLastIndex(l => l.Trim().Equals("End Class", StringComparison.OrdinalIgnoreCase));
			lines.Insert(endClass, "    Public Function VbExtra() As Integer");
			lines.Insert(endClass + 1, "        Return 5");
			lines.Insert(endClass + 2, "    End Function");
			var edited = doc with { Text = string.Join("\n", lines) };
			var result = await service.CompileAndApplyAsync(assembly, unchecked((int)type.MDToken.Raw), new[] { edited });
			AssertNoErrors(result);
			var updated = assembly.Module.GetTypes().First(t => t.Namespace == "DnSpy.SampleLibrary" && t.Name == "WorkItem");
			Assert.Contains(updated.Methods, m => m.Name == "VbExtra");
			var completionDoc = new CSharpSourceDocument("main.vb", "Public Module CompletionTest\n    Public Sub Main()\n        Dim x As Str\n    End Sub\nEnd Module");
			var items = await service.GetCompletionsAsync(assembly, 0, new[] { completionDoc }, 3, 21);
			Assert.NotEmpty(items);
			Assert.Contains(items, i => i.DisplayText.Contains("String", StringComparison.OrdinalIgnoreCase));
		}
		finally
		{
			try { Directory.Delete(Path.GetDirectoryName(path)!, true); } catch { }
		}
	}
}
