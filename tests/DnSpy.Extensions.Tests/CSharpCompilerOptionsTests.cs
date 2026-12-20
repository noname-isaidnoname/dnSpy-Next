using dnlib.DotNet;
using dnlib.DotNet.Emit;
using DnSpy.Core;
using DnSpy.Extension.AsmEditor;
using DnSpy.Extensions;
using Xunit;

namespace DnSpy.Extensions.Tests;

public sealed class CSharpCompilerOptionsTests
{
	private readonly CSharpEditorService _service = new();

	private static string CreateTempDir()
	{
		var path = Path.Combine(Path.GetTempPath(), "dnspy-csharp-options-tests", Guid.NewGuid().ToString("N"));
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
			// best-effort cleanup
		}
	}

	private static (string Dir, string Dll, AssemblyWorkspace Workspace, LoadedAssembly Assembly) LoadSampleCopy()
	{
		var dir = CreateTempDir();
		var source = typeof(DnSpy.SampleLibrary.TaskBoard).Assembly.Location;
		var destination = Path.Combine(dir, "DnSpy.SampleLibrary.dll");
		File.Copy(source, destination, overwrite: true);
		var workspace = new AssemblyWorkspace();
		var assembly = workspace.LoadAssembly(destination, new AssemblyLoadOptions { LoadSymbols = false });
		return (dir, destination, workspace, assembly);
	}

	private static void AssertSuccess(CSharpCompileResult result)
	{
		Assert.True(result.Success, string.Join(Environment.NewLine, result.Diagnostics.Select(d => $"{d.Severity} {d.Id}: {d.Message}")));
		Assert.DoesNotContain(result.Diagnostics, d => d.Severity == "Error");
	}

	private static int TaskBoardToken(LoadedAssembly assembly)
	{
		var node = assembly.FindTypeNode("DnSpy.SampleLibrary.TaskBoard");
		Assert.NotNull(node);
		return node!.Token;
	}

	[Fact]
	public async Task PreprocessorSymbols_AreHonoredByCompile()
	{
		var (dir, _, workspace, assembly) = LoadSampleCopy();
		try
		{
			const string source = """
				namespace DnSpy.SampleLibrary
				{
				#if MY_FEATURE
					public class ConditionalFeatureType
					{
					}
				#endif
				}
				""";
			var doc = new CSharpSourceDocument("main.cs", source);
			var without = await _service.CompileAsync(assembly, 0, [doc], options: new CSharpCompileOptions { PreprocessorSymbols = "" });
			Assert.False(without.Success);
			Assert.Contains(without.Diagnostics, d => d.Id == "CSED0004");

			var with = await _service.CompileAndAddTypesAsync(assembly, [doc], options: new CSharpCompileOptions { PreprocessorSymbols = "MY_FEATURE;TRACE" });
			AssertSuccess(with);
			Assert.NotNull(assembly.FindTypeNode("DnSpy.SampleLibrary.ConditionalFeatureType"));
		}
		finally
		{
			workspace.Dispose();
			TryDeleteDirectory(dir);
		}
	}

	[Fact]
	public async Task LanguageVersion_IsHonoredByCompile()
	{
		var (dir, _, workspace, assembly) = LoadSampleCopy();
		try
		{
			const string source = """
				namespace DnSpy.SampleLibrary;
				public class LangProbe
				{
					public int Value => 1;
				}
				""";
			var doc = new CSharpSourceDocument("main.cs", source);
			var old = await _service.CompileAsync(assembly, 0, [doc], options: new CSharpCompileOptions { LanguageVersion = "CSharp8" });
			Assert.False(old.Success);
			Assert.Contains(old.Diagnostics, d => d.Severity == "Error");

			var modern = await _service.CompileAndAddTypesAsync(assembly, [doc], options: new CSharpCompileOptions { LanguageVersion = "CSharp12" });
			AssertSuccess(modern);
			Assert.NotNull(assembly.FindTypeNode("DnSpy.SampleLibrary.LangProbe"));
		}
		finally
		{
			workspace.Dispose();
			TryDeleteDirectory(dir);
		}
	}

	[Fact]
	public async Task AllowUnsafe_IsHonoredByCompile()
	{
		var (dir, _, workspace, assembly) = LoadSampleCopy();
		try
		{
			const string source = """
				namespace DnSpy.SampleLibrary
				{
					public unsafe class UnsafeProbe
					{
						public static int* Pointer;
					}
				}
				""";
			var doc = new CSharpSourceDocument("main.cs", source);
			var disallowed = await _service.CompileAsync(assembly, 0, [doc], options: new CSharpCompileOptions { AllowUnsafe = false });
			Assert.False(disallowed.Success);
			Assert.Contains(disallowed.Diagnostics, d => d.Severity == "Error" && d.Message.Contains("unsafe", StringComparison.OrdinalIgnoreCase));

			var allowed = await _service.CompileAsync(assembly, 0, [doc], options: new CSharpCompileOptions { AllowUnsafe = true });
			AssertSuccess(allowed);
		}
		finally
		{
			workspace.Dispose();
			TryDeleteDirectory(dir);
		}
	}

	[Fact]
	public async Task CheckOverflow_EmitsCheckedArithmetic()
	{
		var (dir, _, workspace, assembly) = LoadSampleCopy();
		try
		{
			const string source = """
				namespace DnSpy.SampleLibrary
				{
					public class OverflowProbe
					{
						public static int Add(int a, int b) => a + b;
					}
				}
				""";
			var doc = new CSharpSourceDocument("main.cs", source);

			var uncheckedResult = await _service.CompileAsync(assembly, 0, [doc], options: new CSharpCompileOptions { CheckOverflow = false, Optimize = false });
			AssertSuccess(uncheckedResult);
			Assert.NotNull(uncheckedResult.AssemblyBytes);
			using (var module = ModuleDefMD.Load(uncheckedResult.AssemblyBytes!))
			{
				var add = module.Types.First(t => t.Name == "OverflowProbe").FindMethod("Add")!;
				Assert.Contains(add.Body.Instructions, i => i.OpCode == OpCodes.Add);
				Assert.DoesNotContain(add.Body.Instructions, i => i.OpCode == OpCodes.Add_Ovf || i.OpCode == OpCodes.Add_Ovf_Un);
			}

			var checkedResult = await _service.CompileAsync(assembly, 0, [doc], options: new CSharpCompileOptions { CheckOverflow = true, Optimize = false });
			AssertSuccess(checkedResult);
			Assert.NotNull(checkedResult.AssemblyBytes);
			using (var module = ModuleDefMD.Load(checkedResult.AssemblyBytes!))
			{
				var add = module.Types.First(t => t.Name == "OverflowProbe").FindMethod("Add")!;
				Assert.Contains(add.Body.Instructions, i => i.OpCode == OpCodes.Add_Ovf || i.OpCode == OpCodes.Add_Ovf_Un);
			}
		}
		finally
		{
			workspace.Dispose();
			TryDeleteDirectory(dir);
		}
	}

	[Fact]
	public async Task NullableContext_ControlsNullableWarnings()
	{
		var (dir, _, workspace, assembly) = LoadSampleCopy();
		try
		{
			const string source = """
				namespace DnSpy.SampleLibrary
				{
					public class NullableProbe
					{
						public string GetValue()
						{
							string value = null;
							return value;
						}
					}
				}
				""";
			var doc = new CSharpSourceDocument("main.cs", source);
			var enabled = await _service.CompileAsync(assembly, 0, [doc], options: new CSharpCompileOptions { NullableContext = CSharpNullableContext.Enable });
			AssertSuccess(enabled);
			Assert.Contains(enabled.Diagnostics, d => d.Severity == "Warning" && d.Id.StartsWith("CS86", StringComparison.Ordinal));

			var disabled = await _service.CompileAsync(assembly, 0, [doc], options: new CSharpCompileOptions { NullableContext = CSharpNullableContext.Disable });
			AssertSuccess(disabled);
			Assert.DoesNotContain(disabled.Diagnostics, d => d.Severity == "Warning" && d.Id.StartsWith("CS86", StringComparison.Ordinal));

			// Warnings mode is accepted and does not turn nullable annotations on by itself.
			var warnings = await _service.CompileAsync(assembly, 0, [doc], options: new CSharpCompileOptions { NullableContext = CSharpNullableContext.Warnings });
			AssertSuccess(warnings);

			const string annotationSource = """
				namespace DnSpy.SampleLibrary
				{
					public class NullableAnnotationProbe
					{
						public string? Value { get; set; }
					}
				}
				""";
			var annotationDoc = new CSharpSourceDocument("main.cs", annotationSource);
			var annotationsDisabled = await _service.CompileAsync(assembly, 0, [annotationDoc], options: new CSharpCompileOptions { NullableContext = CSharpNullableContext.Disable });
			AssertSuccess(annotationsDisabled);
			Assert.Contains(annotationsDisabled.Diagnostics, d => d.Id == "CS8632");
			var annotationsEnabled = await _service.CompileAsync(assembly, 0, [annotationDoc], options: new CSharpCompileOptions { NullableContext = CSharpNullableContext.Annotations });
			AssertSuccess(annotationsEnabled);
			Assert.DoesNotContain(annotationsEnabled.Diagnostics, d => d.Id == "CS8632");
		}
		finally
		{
			workspace.Dispose();
			TryDeleteDirectory(dir);
		}
	}

	[Fact]
	public async Task DefaultCompileOptions_AreUsedWhenNoExplicitOptionsPassed()
	{
		var (dir, _, workspace, assembly) = LoadSampleCopy();
		try
		{
			const string source = """
				namespace DnSpy.SampleLibrary
				{
				#if DEFAULT_OPTIONS_SYMBOL
					public class DefaultOptionsType
					{
					}
				#endif
				}
				""";
			_service.DefaultCompileOptions = new CSharpCompileOptions
			{
				PreprocessorSymbols = "DEFAULT_OPTIONS_SYMBOL",
				LanguageVersion = "CSharp12",
			};
			try
			{
				var result = await _service.CompileAndAddTypesAsync(assembly, [new CSharpSourceDocument("main.cs", source)]);
				AssertSuccess(result);
				Assert.NotNull(assembly.FindTypeNode("DnSpy.SampleLibrary.DefaultOptionsType"));
			}
			finally
			{
				_service.DefaultCompileOptions = CSharpCompileOptions.Default;
			}
		}
		finally
		{
			workspace.Dispose();
			TryDeleteDirectory(dir);
		}
	}

	[Fact]
	public async Task Completion_UsesCompilerOptionsPreprocessorSymbols()
	{
		var (dir, _, workspace, assembly) = LoadSampleCopy();
		try
		{
			var token = TaskBoardToken(assembly);
			const string source = """
				using System;
				namespace DnSpy.SampleLibrary
				{
					public class CompletionOptionsProbe
					{
				#if COMPLETION_SYMBOL
						public int ConditionalMember { get; set; }
				#endif
						private void Probe()
						{
							this./*caret*/
						}
					}
				}
				""";
			var marker = "/*caret*/";
			var index = source.IndexOf(marker, StringComparison.Ordinal);
			Assert.True(index >= 0);
			var text = source.Remove(index, marker.Length);
			var line = 1;
			var lastNewline = -1;
			for (int i = 0; i < index; i++)
			{
				if (text[i] == '\n')
				{
					line++;
					lastNewline = i;
				}
			}
			var column = index - lastNewline;
			var doc = new CSharpSourceDocument("main.cs", text);

			var withSymbol = await _service.GetCompletionsAsync(
				assembly, token, [doc], line, column, options: new CSharpCompileOptions { PreprocessorSymbols = "COMPLETION_SYMBOL" });
			Assert.Contains(withSymbol, i => i.InsertionText == "ConditionalMember");

			var withoutSymbol = await _service.GetCompletionsAsync(
				assembly, token, [doc], line, column, options: new CSharpCompileOptions { PreprocessorSymbols = "" });
			Assert.DoesNotContain(withoutSymbol, i => i.InsertionText == "ConditionalMember");
		}
		finally
		{
			workspace.Dispose();
			TryDeleteDirectory(dir);
		}
	}

	[Fact]
	public async Task CreateTypeSource_IncludesTokenComment_AndStillCompiles()
	{
		var (dir, _, workspace, assembly) = LoadSampleCopy();
		try
		{
			var token = TaskBoardToken(assembly);
			var source = _service.CreateTypeSource(assembly, token);
			Assert.Contains($"// Token: 0x{token:X8} RID: {token & 0x00FFFFFF}", source.Text);
			Assert.Contains("class TaskBoard", source.Text);

			var buildReport = assembly.FindTypeNode("DnSpy.SampleLibrary.TaskBoard")!.GetChildren()
				.First(n => n.Kind == AssemblyNodeKind.Method && n.Name == "BuildReportAsync");
			var methodSource = _service.CreateTypeSource(assembly, token, buildReport.Token);
			Assert.Contains($"// Token: 0x{token:X8} RID: {token & 0x00FFFFFF}", methodSource.Text);
			Assert.Contains("BuildReportAsync", methodSource.Text);
			var lines = methodSource.Text.Split('\n');
			Assert.Contains("BuildReportAsync", lines[methodSource.TargetLine - 1]);

			var result = await _service.CompileAsync(assembly, token, [source]);
			AssertSuccess(result);
		}
		finally
		{
			workspace.Dispose();
			TryDeleteDirectory(dir);
		}
	}

	[Fact]
	public void CreateNewTypeSource_GeneratesEachKindAndModifiers()
	{
		var classDoc = _service.CreateNewTypeSource(new NewTypeOptions
		{
			Namespace = "DnSpy.SampleLibrary",
			Name = "MyClass",
			Kind = NewTypeKind.Class,
			Accessibility = NewTypeAccessibility.Public,
			BaseType = "object",
			IsSealed = true,
			IsPartial = true,
		});
		Assert.Contains("namespace DnSpy.SampleLibrary", classDoc.Text);
		Assert.Contains("public sealed partial class MyClass : object", classDoc.Text);
		Assert.Contains("class MyClass", classDoc.Text.Split('\n')[classDoc.TargetLine - 1]);

		var structDoc = _service.CreateNewTypeSource(new NewTypeOptions
		{
			Namespace = "DnSpy.SampleLibrary",
			Name = "MyStruct",
			Kind = NewTypeKind.Struct,
			Accessibility = NewTypeAccessibility.Internal,
			BaseType = "System.IDisposable",
			IsPartial = true,
		});
		Assert.Contains("internal partial struct MyStruct : System.IDisposable", structDoc.Text);

		var interfaceDoc = _service.CreateNewTypeSource(new NewTypeOptions
		{
			Namespace = "DnSpy.SampleLibrary",
			Name = "IMyInterface",
			Kind = NewTypeKind.Interface,
			Accessibility = NewTypeAccessibility.Public,
			IsPartial = true,
		});
		Assert.Contains("public partial interface IMyInterface", interfaceDoc.Text);

		var enumDoc = _service.CreateNewTypeSource(new NewTypeOptions
		{
			Namespace = "DnSpy.SampleLibrary",
			Name = "MyEnum",
			Kind = NewTypeKind.Enum,
			Accessibility = NewTypeAccessibility.Private,
		});
		Assert.Contains("private enum MyEnum", enumDoc.Text);
		Assert.Contains("Value1,", enumDoc.Text);

		var delegateDoc = _service.CreateNewTypeSource(new NewTypeOptions
		{
			Namespace = "",
			Name = "MyDelegate",
			Kind = NewTypeKind.Delegate,
			Accessibility = NewTypeAccessibility.ProtectedInternal,
		});
		Assert.Contains("protected internal delegate void MyDelegate();", delegateDoc.Text);
		Assert.DoesNotContain("namespace", delegateDoc.Text);
	}
}
