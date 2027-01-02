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

	[Fact]
	public async Task VisualBasic_CompileOptions_AffectCompileCompletionQuickInfoAndSignatureHelp()
	{
		var path = CopySample();
		try
		{
			using var workspace = new AssemblyWorkspace();
			var assembly = workspace.LoadAssembly(path, new AssemblyLoadOptions { LoadSymbols = false });
			var service = new VisualBasicEditorService();

			var explicitDoc = new CSharpSourceDocument("main.vb", @"Namespace VbOpts
    Public Class ExplicitProbe
        Public Function Value() As Integer
            x = 41
            Return x + 1
        End Function
    End Class
End Namespace");
			var explicitOn = await service.CompileAsync(assembly, 0, new[] { explicitDoc },
				options: VisualBasicCompileOptions.Default with { OptionExplicit = true });
			Assert.False(explicitOn.Success);
			Assert.Contains(explicitOn.Diagnostics, d => d.Id == "BC30451");
			var explicitOff = await service.CompileAsync(assembly, 0, new[] { explicitDoc },
				options: VisualBasicCompileOptions.Default with { OptionExplicit = false, EmbedVbCoreRuntime = false });
			AssertNoErrors(explicitOff);

			var strictDoc = new CSharpSourceDocument("main.vb", @"Namespace VbOpts
    Public Class StrictProbe
        Public Function ToInt(o As Object) As Integer
            Return o
        End Function
    End Class
End Namespace");
			var strictOn = await service.CompileAsync(assembly, 0, new[] { strictDoc },
				options: VisualBasicCompileOptions.Default with { OptionStrict = true });
			Assert.False(strictOn.Success);
			Assert.Contains(strictOn.Diagnostics, d => d.Id == "BC30512");
			var strictOff = await service.CompileAsync(assembly, 0, new[] { strictDoc },
				options: VisualBasicCompileOptions.Default with { OptionStrict = false });
			AssertNoErrors(strictOff);

			var preprocDoc = new CSharpSourceDocument("main.vb", @"Namespace VbOpts
    Public Class PreprocProbe
        Public Function Value() As Integer
#If VB_SYMBOL Then
            Return 1
#Else
            Return MissingVbSymbol
#End If
        End Function
    End Class
End Namespace");
			var withSymbol = await service.CompileAsync(assembly, 0, new[] { preprocDoc },
				options: VisualBasicCompileOptions.Default with { PreprocessorSymbols = "VB_SYMBOL" });
			AssertNoErrors(withSymbol);
			var withoutSymbol = await service.CompileAsync(assembly, 0, new[] { preprocDoc },
				options: VisualBasicCompileOptions.Default with { PreprocessorSymbols = "" });
			Assert.False(withoutSymbol.Success);
			Assert.Contains(withoutSymbol.Diagnostics, d => d.Id == "BC30451");

			var completionDoc = new CSharpSourceDocument("main.vb", @"Namespace VbOpts
    Public Class IntelProbe
#If VB_SYMBOL Then
        Public Sub UniqueFeatureMethod()
        End Sub
#End If
        Public Sub M()
            Dim result = UniqueFea
        End Sub
    End Class
End Namespace");
			var completionLines = completionDoc.Text.Replace("\r\n", "\n").Split('\n');
			var completionLine = Array.FindIndex(completionLines, l => l.Contains("Dim result = UniqueFea", StringComparison.Ordinal)) + 1;
			var completionColumn = completionLines[completionLine - 1].Length + 1;
			var completionOptions = VisualBasicCompileOptions.Default with { PreprocessorSymbols = "VB_SYMBOL" };
			var itemsWithSymbol = await service.GetCompletionsAsync(assembly, 0, new[] { completionDoc }, completionLine, completionColumn,
				options: completionOptions);
			Assert.Contains(itemsWithSymbol, i => i.DisplayText == "UniqueFeatureMethod");
			var itemsWithoutSymbol = await service.GetCompletionsAsync(assembly, 0, new[] { completionDoc }, completionLine, completionColumn,
				options: completionOptions with { PreprocessorSymbols = "" });
			Assert.DoesNotContain(itemsWithoutSymbol, i => i.DisplayText == "UniqueFeatureMethod");

			var fullDoc = new CSharpSourceDocument("main.vb", @"Namespace VbOpts
    Public Class IntelProbe
#If VB_SYMBOL Then
        Public Sub M()
            Dim value As String
            Dim n As Integer = System.Math.Max(1, 2)
        End Sub
#End If
    End Class
End Namespace");
			var fullLines = fullDoc.Text.Replace("\r\n", "\n").Split('\n');
			var valueLine = Array.FindIndex(fullLines, l => l.Contains("Dim value As String", StringComparison.Ordinal)) + 1;
			var valueColumn = fullLines[valueLine - 1].IndexOf("String", StringComparison.Ordinal) + 3;
			var quickInfo = await service.GetQuickInfoAsync(assembly, 0, new[] { fullDoc }, valueLine, valueColumn, options: completionOptions);
			Assert.NotNull(quickInfo);
			Assert.Contains("String", quickInfo!.Text, StringComparison.OrdinalIgnoreCase);
			var noQuickInfo = await service.GetQuickInfoAsync(assembly, 0, new[] { fullDoc }, valueLine, valueColumn,
				options: completionOptions with { PreprocessorSymbols = "" });
			Assert.DoesNotContain("String", noQuickInfo?.Text ?? "", StringComparison.OrdinalIgnoreCase);

			var callDoc = new CSharpSourceDocument("main.vb", @"Namespace VbOpts
    Public Class IntelProbe
#If VB_SYMBOL Then
        Public Sub M()
            Dim n As Integer = System.Math.Max(
        End Sub
#End If
    End Class
End Namespace");
			var callLines = callDoc.Text.Replace("\r\n", "\n").Split('\n');
			var callLine = Array.FindIndex(callLines, l => l.Contains("System.Math.Max(", StringComparison.Ordinal)) + 1;
			var callColumn = callLines[callLine - 1].Length + 1;
			var signatureHelp = await service.GetSignatureHelpAsync(assembly, 0, new[] { callDoc }, callLine, callColumn, options: completionOptions);
			Assert.NotNull(signatureHelp);
			Assert.Contains(signatureHelp!.Signatures, s => s.Signature.Contains("Max", StringComparison.Ordinal));
			var noSignatureHelp = await service.GetSignatureHelpAsync(assembly, 0, new[] { callDoc }, callLine, callColumn,
				options: completionOptions with { PreprocessorSymbols = "" });
			Assert.Null(noSignatureHelp);
		}
		finally
		{
			try { Directory.Delete(Path.GetDirectoryName(path)!, true); } catch { }
		}
	}

	[Fact]
	public async Task VisualBasic_EditMethodAndAddMembers_PartialSkeletonsPreserveContextAndOtherMembers()
	{
		var path = CopySample();
		try
		{
			using var workspace = new AssemblyWorkspace();
			var assembly = workspace.LoadAssembly(path, new AssemblyLoadOptions { LoadSymbols = false });
			var service = new VisualBasicEditorService();
			var workItem = assembly.Module.GetTypes().First(t => t.Namespace == "DnSpy.SampleLibrary" && t.Name == "WorkItem");
			var typeToken = unchecked((int)workItem.MDToken.Raw);
			var isOverdue = workItem.Methods.First(m => m.Name == "IsOverdue");
			var methodToken = unchecked((int)isOverdue.MDToken.Raw);
			var methodCountBefore = workItem.Methods.Count;

			var classDoc = service.CreateTypeSource(assembly, typeToken);
			Assert.True(string.IsNullOrEmpty(classDoc.ContextText));
			Assert.Contains("IsOverdue", classDoc.Text);

			var methodDoc = service.CreateTypeSource(assembly, typeToken, methodToken);
			Assert.False(string.IsNullOrWhiteSpace(methodDoc.ContextText));
			Assert.Contains("Partial", methodDoc.Text, StringComparison.OrdinalIgnoreCase);
			Assert.Contains("IsOverdue", methodDoc.Text);
			Assert.DoesNotContain("ToString", methodDoc.Text);
			Assert.Contains("ToString", methodDoc.ContextText);
			Assert.Contains("Partial", methodDoc.ContextText, StringComparison.OrdinalIgnoreCase);
			Assert.DoesNotContain("IsOverdue", methodDoc.ContextText);
			Assert.Contains("IsOverdue", methodDoc.Text.Split('\n')[methodDoc.TargetLine - 1]);
			var methodEdited = methodDoc.Text.Replace("TimeSpan.FromDays(7)", "TimeSpan.FromDays(14)", StringComparison.Ordinal);
			Assert.NotEqual(methodDoc.Text, methodEdited);
			var methodResult = await service.CompileAndApplyAsync(assembly, typeToken, new[] { methodDoc with { Text = methodEdited } });
			AssertNoErrors(methodResult);
			var itemAfterMethod = assembly.Module.GetTypes().First(t => t.Namespace == "DnSpy.SampleLibrary" && t.Name == "WorkItem");
			Assert.Equal(methodCountBefore, itemAfterMethod.Methods.Count);
			Assert.Contains(itemAfterMethod.Methods, m => m.Name == "ToString");
			Assert.Equal(methodToken, unchecked((int)itemAfterMethod.Methods.First(m => m.Name == "IsOverdue").MDToken.Raw));
			var decompiled = new DecompilerService().Decompile(assembly, unchecked((int)itemAfterMethod.MDToken.Raw), DecompilerLanguage.VisualBasic);
			Assert.True(decompiled.Success, decompiled.Error);
			Assert.Contains("FromDays(14)", decompiled.Text);

			var addDoc = service.CreateAddMembersSource(assembly, typeToken);
			Assert.False(string.IsNullOrWhiteSpace(addDoc.ContextText));
			Assert.Contains("Partial", addDoc.Text, StringComparison.OrdinalIgnoreCase);
			Assert.Contains("Class WorkItem", addDoc.Text, StringComparison.OrdinalIgnoreCase);
			Assert.DoesNotContain("IsOverdue", addDoc.Text);
			Assert.DoesNotContain("ToString", addDoc.Text);
			Assert.Contains("IsOverdue", addDoc.ContextText);
			Assert.Contains("ToString", addDoc.ContextText);
			var endClass = addDoc.Text.LastIndexOf("End Class", StringComparison.OrdinalIgnoreCase);
			Assert.True(endClass > 0, addDoc.Text);
			var addText = addDoc.Text.Insert(endClass,
				"    Public Function VbPartialAdded() As Integer\n" +
				"        Return 321\n" +
				"    End Function\n");
			var addResult = await service.CompileAndApplyAsync(assembly, typeToken, new[] { addDoc with { Text = addText } });
			AssertNoErrors(addResult);
			var itemAfterAdd = assembly.Module.GetTypes().First(t => t.Namespace == "DnSpy.SampleLibrary" && t.Name == "WorkItem");
			Assert.Contains(itemAfterAdd.Methods, m => m.Name == "VbPartialAdded");
			Assert.Contains(itemAfterAdd.Methods, m => m.Name == "ToString");
			Assert.Equal(methodToken, unchecked((int)itemAfterAdd.Methods.First(m => m.Name == "IsOverdue").MDToken.Raw));
		}
		finally
		{
			try { Directory.Delete(Path.GetDirectoryName(path)!, true); } catch { }
		}
	}

	[Fact]
	public async Task VisualBasic_TaskBoard_EditClassAndEditMethodSourcesCompile()
	{
		var path = CopySample();
		try
		{
			using var workspace = new AssemblyWorkspace();
			var assembly = workspace.LoadAssembly(path, new AssemblyLoadOptions { LoadSymbols = false });
			var service = new VisualBasicEditorService();
			var taskBoard = assembly.Module.GetTypes().First(t => t.Namespace == "DnSpy.SampleLibrary" && t.Name == "TaskBoard");
			var typeToken = unchecked((int)taskBoard.MDToken.Raw);
			var classify = taskBoard.Methods.First(m => m.Name == "Classify");
			var classifyToken = unchecked((int)classify.MDToken.Raw);

			var classDoc = service.CreateTypeSource(assembly, typeToken);
			Assert.Contains("With {", classDoc.Text, StringComparison.Ordinal);
			Assert.Contains("CreatedAt", classDoc.Text);
			Assert.DoesNotContain("Async Iterator Function", classDoc.Text);
			var classResult = await service.CompileAsync(assembly, typeToken, new[] { classDoc });
			AssertNoErrors(classResult);

			var methodDoc = service.CreateTypeSource(assembly, typeToken, classifyToken);
			Assert.False(string.IsNullOrWhiteSpace(methodDoc.ContextText));
			Assert.DoesNotContain("Async Iterator Function", methodDoc.ContextText);
			var methodResult = await service.CompileAsync(assembly, typeToken, new[] { methodDoc });
			AssertNoErrors(methodResult);
		}
		finally
		{
			try { Directory.Delete(Path.GetDirectoryName(path)!, true); } catch { }
		}
	}
}
