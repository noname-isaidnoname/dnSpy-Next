using System.Reflection;
using System.Runtime.Loader;
using DnSpy.Core;
using DnSpy.Extension.AsmEditor;
using DnSpy.Extensions;
using dnlib.DotNet;
using dnSpySample = DnSpy.SampleLibrary;
using Xunit;

namespace DnSpy.Extensions.Tests;

public sealed class CSharpEditorTests
{
	private readonly CSharpEditorService _service = new();

	private static string CreateTempDir()
	{
		var path = Path.Combine(Path.GetTempPath(), "dnspy-csharp-editor-tests", Guid.NewGuid().ToString("N"));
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

	private static string CopySampleToTemp(string dir)
	{
		var source = typeof(dnSpySample.TaskBoard).Assembly.Location;
		var destination = Path.Combine(dir, "DnSpy.SampleLibrary.dll");
		File.Copy(source, destination, overwrite: true);
		return destination;
	}

	private static AssemblyWorkspace LoadWorkspace(string path, out LoadedAssembly assembly)
	{
		var workspace = new AssemblyWorkspace();
		assembly = workspace.LoadAssembly(path, new AssemblyLoadOptions { LoadSymbols = false });
		return workspace;
	}

	private static TypeDef FindType(LoadedAssembly assembly, string simpleName, string? ns = "DnSpy.SampleLibrary")
	{
		foreach (var type in assembly.Module.GetTypes())
		{
			if (type.Name?.String == simpleName && type.Namespace?.String == ns)
				return type;
		}
		throw new InvalidOperationException($"Type {ns}.{simpleName} not found.");
	}

	private static TypeDef FindTypeByReflectionName(LoadedAssembly assembly, string reflectionName)
	{
		foreach (var type in assembly.Module.GetTypes())
		{
			if (type.ReflectionFullName == reflectionName)
				return type;
		}
		throw new InvalidOperationException($"Type {reflectionName} not found.");
	}

	private static MethodDef FindMethod(TypeDef type, string name)
	{
		return type.Methods.First(m => m.Name?.String == name);
	}

	private static void AssertNoErrors(CSharpCompileResult result)
	{
		Assert.True(result.Success, string.Join(Environment.NewLine, result.Diagnostics.Select(d => $"{d.Severity} {d.Id} {d.File}({d.Line},{d.Column}): {d.Message}")));
		Assert.DoesNotContain(result.Diagnostics, d => d.Severity == "Error");
	}

	private static string DecompileType(AssemblyWorkspace workspace, LoadedAssembly assembly, TypeDef type)
	{
		var csharp = workspace.Decompiler.Decompile(assembly, unchecked((int)type.MDToken.Raw), DecompilerLanguage.CSharp);
		Assert.True(csharp.Success, csharp.Error);
		return csharp.Text;
	}

	private sealed class SavedAssembly : IDisposable
	{
		public SavedAssembly(string path)
		{
			Context = new AssemblyLoadContext("DnSpyTest_" + Guid.NewGuid().ToString("N"), isCollectible: true);
			Assembly = Context.LoadFromAssemblyPath(Path.GetFullPath(path));
		}

		public AssemblyLoadContext Context { get; }
		public Assembly Assembly { get; }

		public Type GetType(string fullName)
		{
			var type = Assembly.GetType(fullName, throwOnError: false);
			Assert.NotNull(type);
			return type!;
		}

		public void Dispose() => Context.Unload();
	}

	private static object CreateTaskBoard(SavedAssembly saved)
	{
		var boardType = saved.GetType("DnSpy.SampleLibrary.TaskBoard");
		var repositoryType = saved.GetType("DnSpy.SampleLibrary.InMemoryTaskRepository");
		var repository = Activator.CreateInstance(repositoryType)!;
		return Activator.CreateInstance(boardType, repository)!;
	}

	private static string ClassifyWorkItem(SavedAssembly saved, object board, int id, string title, string priority)
	{
		var workItemType = saved.GetType("DnSpy.SampleLibrary.WorkItem");
		var priorityType = saved.GetType("DnSpy.SampleLibrary.Priority");
		var workItem = Activator.CreateInstance(workItemType, id, title, Enum.Parse(priorityType, priority))!;
		var classify = board.GetType().GetMethod("Classify", BindingFlags.Public | BindingFlags.Instance)!;
		return (string)classify.Invoke(board, [workItem])!;
	}

	[Fact]
	public void CreateTypeSource_DecompilesTaskBoard_WithUsingsAndFocusPosition()
	{
		var dir = CreateTempDir();
		var workspace = new AssemblyWorkspace();
		try
		{
			var dll = CopySampleToTemp(dir);
			workspace.Dispose();
			workspace = LoadWorkspace(dll, out var assembly);
			var taskBoard = FindType(assembly, "TaskBoard");
			var typeToken = unchecked((int)taskBoard.MDToken.Raw);
			var buildReport = FindMethod(taskBoard, "BuildReportAsync");
			var buildReportToken = unchecked((int)buildReport.MDToken.Raw);

			var doc = _service.CreateTypeSource(assembly, typeToken);
			Assert.Equal("main.cs", doc.FileName);
			Assert.Contains("class TaskBoard", doc.Text);
			Assert.Contains("BuildReportAsync", doc.Text);
			Assert.Contains("using System;", doc.Text);
			Assert.Contains("using System.Threading.Tasks;", doc.Text);
			Assert.Equal(1, doc.TargetLine);
			Assert.Equal(1, doc.TargetColumn);
			Assert.DoesNotContain("\r", doc.Text);

			var focused = _service.CreateTypeSource(assembly, typeToken, buildReportToken);
			Assert.True(focused.TargetLine > 1);
			var lines = focused.Text.Split('\n');
			var targetLine = lines[focused.TargetLine - 1];
			Assert.Contains("BuildReportAsync", targetLine);
			Assert.Contains("(", targetLine);
			var leading = targetLine.Length - targetLine.TrimStart().Length;
			Assert.Equal(leading + 1, focused.TargetColumn);

			// Passing a member token as the primary token maps to the declaring type and focuses the member.
			var fromMemberToken = _service.CreateTypeSource(assembly, buildReportToken);
			Assert.Contains("class TaskBoard", fromMemberToken.Text);
			Assert.Equal(focused.TargetLine, fromMemberToken.TargetLine);

			var repositoryField = taskBoard.Fields.First(f => f.Name?.String == "_repository");
			var fieldFocused = _service.CreateTypeSource(assembly, typeToken, unchecked((int)repositoryField.MDToken.Raw));
			Assert.True(fieldFocused.TargetLine > 1);
			Assert.Contains("_repository", fieldFocused.Text.Split('\n')[fieldFocused.TargetLine - 1]);

			var workItem = FindType(assembly, "WorkItem");
			var titleProperty = workItem.Properties.First(p => p.Name?.String == "Title");
			var propertyFocused = _service.CreateTypeSource(assembly, unchecked((int)workItem.MDToken.Raw), unchecked((int)titleProperty.MDToken.Raw));
			Assert.True(propertyFocused.TargetLine > 1);
			Assert.Contains("Title", propertyFocused.Text.Split('\n')[propertyFocused.TargetLine - 1]);

			var fresh = _service.CreateNewTypeSource("DnSpy.SampleLibrary", "My Class!");
			Assert.Contains("namespace DnSpy.SampleLibrary", fresh.Text);
			Assert.Contains("public class MyClass", fresh.Text);
			Assert.True(fresh.TargetLine > 1);
			var freshLines = fresh.Text.Split('\n');
			Assert.Contains("public class MyClass", freshLines[fresh.TargetLine - 1]);
			Assert.NotEqual(1, fresh.TargetColumn);

			var sanitized = _service.CreateNewTypeSource("My.Ns", "123 bad name");
			Assert.Contains("public class _123badname", sanitized.Text);
			var fallback = _service.CreateNewTypeSource("My.Ns", "   ");
			Assert.Contains("public class NewClass", fallback.Text);
		}
		finally
		{
			workspace.Dispose();
			TryDeleteDirectory(dir);
		}
	}

	[Fact]
	public void CreateTypeSource_EditMethod_PreservesNestedIndentation()
	{
		var dir = CreateTempDir();
		var workspace = new AssemblyWorkspace();
		try
		{
			var dll = CopySampleToTemp(dir);
			workspace.Dispose();
			workspace = LoadWorkspace(dll, out var assembly);
			var taskBoard = FindType(assembly, "TaskBoard");
			var typeToken = unchecked((int)taskBoard.MDToken.Raw);
			var importMethod = FindMethod(taskBoard, "ImportAsync");
			var importToken = unchecked((int)importMethod.MDToken.Raw);

			var doc = _service.CreateTypeSource(assembly, typeToken, importToken);
			var lines = doc.Text.Split('\n');

			int Leading(string line) => line.Length - line.TrimStart(' ', '\t').Length;
			string LineContaining(string text) => lines.First(l => l.Contains(text, StringComparison.Ordinal));

			var signature = LineContaining("ImportAsync(");
			var signatureIndent = Leading(signature);
			Assert.Equal(1, signatureIndent);
			Assert.Equal("\t", signature[..signatureIndent]);
			Assert.Equal(signatureIndent + 1, Leading(LineContaining("int count = 0;")));
			Assert.Equal(signatureIndent + 1, Leading(LineContaining("foreach (var (title, priority) in rows)")));
			Assert.Equal(signatureIndent + 2, Leading(LineContaining("ct.ThrowIfCancellationRequested();")));
			Assert.Equal(signatureIndent + 4, Leading(LineContaining("\"imported\",")));
		}
		finally
		{
			workspace.Dispose();
			TryDeleteDirectory(dir);
		}
	}

	[Fact]
	public void CreateTypeSource_EditMethod_TargetsClickedLineOffset()
	{
		var dir = CreateTempDir();
		var workspace = new AssemblyWorkspace();
		try
		{
			var dll = CopySampleToTemp(dir);
			workspace.Dispose();
			workspace = LoadWorkspace(dll, out var assembly);
			var taskBoard = FindType(assembly, "TaskBoard");
			var typeToken = unchecked((int)taskBoard.MDToken.Raw);
			var importMethod = FindMethod(taskBoard, "ImportAsync");
			var importToken = unchecked((int)importMethod.MDToken.Raw);

			var plain = _service.CreateTypeSource(assembly, typeToken, importToken);
			Assert.Contains("ImportAsync(", plain.Text.Split('\n')[plain.TargetLine - 1]);

			// ImportAsync's declaration -> "CreatedAt = DateTime.UtcNow," is 8 lines down.
			var offsetDoc = _service.CreateTypeSource(assembly, typeToken, importToken, memberLineOffset: 8);
			var targetLine = offsetDoc.Text.Split('\n')[offsetDoc.TargetLine - 1];
			Assert.Contains("CreatedAt = DateTime.UtcNow", targetLine);
			var leading = targetLine.Length - targetLine.TrimStart().Length;
			Assert.Equal(leading + 1, offsetDoc.TargetColumn);
		}
		finally
		{
			workspace.Dispose();
			TryDeleteDirectory(dir);
		}
	}

	[Fact]
	public async Task EditClass_ReplacesStringLiteral_PreservesTokens_AndRunsSavedAssembly()
	{
		var dir = CreateTempDir();
		string? outputPath = null;
		SavedAssembly? saved = null;
		var workspace = new AssemblyWorkspace();
		try
		{
			var dll = CopySampleToTemp(dir);
			workspace.Dispose();
			workspace = LoadWorkspace(dll, out var assembly);
			var taskBoard = FindType(assembly, "TaskBoard");
			var typeToken = unchecked((int)taskBoard.MDToken.Raw);
			var typeTokenBefore = taskBoard.MDToken.Raw;
			var existingMethodTokens = taskBoard.Methods.ToDictionary(m => m.Name?.String ?? m.FullName, m => m.MDToken.Raw);
			var fieldTokens = taskBoard.Fields.ToDictionary(f => f.Name?.String ?? "", f => f.MDToken.Raw);
			var classifyParameterBefore = FindMethod(taskBoard, "Classify").ParamDefs.First(p => p.Sequence == 1).MDToken.Raw;

			var doc = _service.CreateTypeSource(assembly, typeToken);
			var editedText = doc.Text.Replace("\"critical: \"", "\"edited-critical: \"", StringComparison.Ordinal);
			Assert.NotEqual(doc.Text, editedText);
			var editedDoc = doc with { Text = editedText };

			var result = await _service.CompileAndApplyAsync(assembly, typeToken, [editedDoc]);
			AssertNoErrors(result);
			Assert.NotNull(result.AssemblyBytes);
			Assert.True(result.AssemblyBytes!.Length > 0);
			Assert.True(assembly.HasInMemoryEdits);
			Assert.True(assembly.IsDirty);

			var decompiledAfter = DecompileType(workspace, assembly, FindType(assembly, "TaskBoard"));
			Assert.Contains("edited-critical: ", decompiledAfter);

			var taskBoardAfter = FindType(assembly, "TaskBoard");
			Assert.Equal(typeTokenBefore, taskBoardAfter.MDToken.Raw);
			foreach (var method in taskBoardAfter.Methods)
			{
				var name = method.Name?.String ?? method.FullName;
				if (existingMethodTokens.TryGetValue(name, out var before))
					Assert.Equal(before, method.MDToken.Raw);
			}
			foreach (var field in taskBoardAfter.Fields)
			{
				var name = field.Name?.String ?? "";
				if (fieldTokens.TryGetValue(name, out var before))
					Assert.Equal(before, field.MDToken.Raw);
			}
			Assert.Equal(classifyParameterBefore, FindMethod(taskBoardAfter, "Classify").ParamDefs.First(p => p.Sequence == 1).MDToken.Raw);
			Assert.DoesNotContain(assembly.Module.GetAssemblyRefs(), r => r.Name?.String == "DnSpy.SampleLibrary");

			outputPath = Path.Combine(dir, "saved.dll");
			new AssemblyEditor().SaveAs(assembly, outputPath);
			Assert.True(File.Exists(outputPath));
			Assert.False(assembly.IsDirty);

			saved = new SavedAssembly(outputPath);
			var board = CreateTaskBoard(saved);
			Assert.Equal("edited-critical: hello", ClassifyWorkItem(saved, board, 1, "hello", "Critical"));
		}
		finally
		{
			saved?.Dispose();
			workspace.Dispose();
			TryDeleteDirectory(dir);
		}
	}

	[Fact]
	public async Task EditMethod_WithLambdaImportsNewCompilerGeneratedDisplayClass()
	{
		var dir = CreateTempDir();
		string? outputPath = null;
		SavedAssembly? saved = null;
		var workspace = new AssemblyWorkspace();
		try
		{
			var dll = CopySampleToTemp(dir);
			workspace.Dispose();
			workspace = LoadWorkspace(dll, out var assembly);
			var taskBoard = FindType(assembly, "TaskBoard");
			var typeToken = unchecked((int)taskBoard.MDToken.Raw);
			var subscribe = FindMethod(taskBoard, "Subscribe");
			var subscribeToken = unchecked((int)subscribe.MDToken.Raw);
			var source = _service.CreateTypeSource(assembly, typeToken, subscribeToken);
			Assert.True(source.TargetLine > 1);
			var editedText = source.Text.Replace(
				"_listeners.Add(listener);",
				"_listeners.Add(m => listener(m + \"!\"));",
				StringComparison.Ordinal);
			Assert.NotEqual(source.Text, editedText);

			var result = await _service.CompileAndApplyAsync(assembly, typeToken, [source with { Text = editedText }]);
			AssertNoErrors(result);
			Assert.Equal(subscribeToken, unchecked((int)FindMethod(FindType(assembly, "TaskBoard"), "Subscribe").MDToken.Raw));

			outputPath = Path.Combine(dir, "lambda.dll");
			new AssemblyEditor().SaveAs(assembly, outputPath);
			saved = new SavedAssembly(outputPath);
			var board = CreateTaskBoard(saved);
			var boardType = board.GetType();
			string? captured = null;
			Action<string> listener = value => captured = value;
			boardType.GetMethod("Subscribe", BindingFlags.Public | BindingFlags.Instance)!.Invoke(board, [listener]);
			boardType.GetMethod("Notify", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(board, ["hi"]);
			Assert.Equal("hi!", captured);
		}
		finally
		{
			saved?.Dispose();
			workspace.Dispose();
			TryDeleteDirectory(dir);
		}
	}

	[Fact]
	public async Task EditMethod_AsyncAndAsyncIteratorStateMachines_MergeAndRun()
	{
		var dir = CreateTempDir();
		string? outputPath = null;
		SavedAssembly? saved = null;
		var workspace = new AssemblyWorkspace();
		try
		{
			var dll = CopySampleToTemp(dir);
			workspace.Dispose();
			workspace = LoadWorkspace(dll, out var assembly);
			var taskBoard = FindType(assembly, "TaskBoard");
			var typeToken = unchecked((int)taskBoard.MDToken.Raw);
			var buildReport = FindMethod(taskBoard, "BuildReportAsync");
			var stateMachineBefore = taskBoard.NestedTypes.FirstOrDefault(t => (t.Name?.String ?? "").StartsWith("<BuildReportAsync>d__", StringComparison.Ordinal));
			Assert.NotNull(stateMachineBefore);
			var stateMachineToken = stateMachineBefore!.MDToken.Raw;

			var source = _service.CreateTypeSource(assembly, typeToken);
			var editedText = source.Text.Replace("\"Overdue: \"", "\"Overdue-ASYNC: \"", StringComparison.Ordinal);
			Assert.NotEqual(source.Text, editedText);

			var result = await _service.CompileAndApplyAsync(assembly, typeToken, [source with { Text = editedText }]);
			AssertNoErrors(result);

			var taskBoardAfter = FindType(assembly, "TaskBoard");
			var stateMachineAfter = taskBoardAfter.NestedTypes.FirstOrDefault(t => (t.Name?.String ?? "").StartsWith("<BuildReportAsync>d__", StringComparison.Ordinal));
			if (stateMachineAfter is not null && stateMachineAfter.Name?.String == stateMachineBefore.Name?.String)
				Assert.Equal(stateMachineToken, stateMachineAfter.MDToken.Raw);

			outputPath = Path.Combine(dir, "async.dll");
			new AssemblyEditor().SaveAs(assembly, outputPath);
			saved = new SavedAssembly(outputPath);
			var board = CreateTaskBoard(saved);
			var method = board.GetType().GetMethod("BuildReportAsync", BindingFlags.Public | BindingFlags.Instance)!;
			var taskObject = method.Invoke(board, [DateTime.UtcNow, CancellationToken.None])!;
			await (Task)taskObject;
			var report = (string)taskObject.GetType().GetProperty("Result")!.GetValue(taskObject)!;
			Assert.Contains("Overdue-ASYNC: ", report);
			Assert.Contains("Task board report", report);
		}
		finally
		{
			saved?.Dispose();
			workspace.Dispose();
			TryDeleteDirectory(dir);
		}
	}

	[Fact]
	public async Task CompileErrors_ReturnDiagnostics_AndBothCompileAndApplyDoNotMutateOnFailure()
	{
		var dir = CreateTempDir();
		var workspace = new AssemblyWorkspace();
		try
		{
			var dll = CopySampleToTemp(dir);
			workspace.Dispose();
			workspace = LoadWorkspace(dll, out var assembly);
			var taskBoard = FindType(assembly, "TaskBoard");
			var typeToken = unchecked((int)taskBoard.MDToken.Raw);
			var source = _service.CreateTypeSource(assembly, typeToken);

			var brokenText = source.Text.Replace(
				"public sealed class TaskBoard",
				"public sealed class TaskBoard { this is broken",
				StringComparison.Ordinal);
			Assert.NotEqual(source.Text, brokenText);
			var brokenResult = await _service.CompileAndApplyAsync(assembly, typeToken, [source with { Text = brokenText }]);
			Assert.False(brokenResult.Success);
			Assert.Null(brokenResult.AssemblyBytes);
			var error = Assert.Single(brokenResult.Diagnostics.Where(d => d.Severity == "Error").Take(1));
			Assert.False(string.IsNullOrWhiteSpace(error.Id));
			Assert.False(string.IsNullOrWhiteSpace(error.Message));
			Assert.True(error.Line > 0);
			Assert.True(error.Column > 0);
			Assert.Equal("main.cs", error.File);
			Assert.False(assembly.HasInMemoryEdits);
			Assert.False(assembly.IsDirty);
			var decompiledAfterFailure = DecompileType(workspace, assembly, FindType(assembly, "TaskBoard"));
			Assert.Contains("\"critical: \"", decompiledAfterFailure);
			Assert.DoesNotContain("edited-critical", decompiledAfterFailure);

			var multiDocError = await _service.CompileAsync(assembly, typeToken,
			[
				source,
				new CSharpSourceDocument("second.cs", "namespace DnSpy.SampleLibrary { public class Bad { this is broken } }"),
			]);
			Assert.False(multiDocError.Success);
			var secondDocError = Assert.Single(multiDocError.Diagnostics.Where(d => d.Severity == "Error").Take(1));
			Assert.Equal("second.cs", secondDocError.File);
			Assert.True(secondDocError.Line > 0);
			Assert.True(secondDocError.Column > 0);
			Assert.False(string.IsNullOrWhiteSpace(secondDocError.Id));

			var previewText = source.Text.Replace("\"critical: \"", "\"preview-critical: \"", StringComparison.Ordinal);
			var previewResult = await _service.CompileAsync(assembly, typeToken, [source with { Text = previewText }]);
			AssertNoErrors(previewResult);
			Assert.NotNull(previewResult.AssemblyBytes);
			Assert.False(assembly.HasInMemoryEdits);
			var decompiledAfterPreview = DecompileType(workspace, assembly, FindType(assembly, "TaskBoard"));
			Assert.Contains("\"critical: \"", decompiledAfterPreview);
			Assert.DoesNotContain("preview-critical", decompiledAfterPreview);
		}
		finally
		{
			workspace.Dispose();
			TryDeleteDirectory(dir);
		}
	}

	[Fact]
	public async Task EditClass_AddsNewMethodFieldAndProperty()
	{
		var dir = CreateTempDir();
		string? outputPath = null;
		SavedAssembly? saved = null;
		var workspace = new AssemblyWorkspace();
		try
		{
			var dll = CopySampleToTemp(dir);
			workspace.Dispose();
			workspace = LoadWorkspace(dll, out var assembly);
			var taskBoard = FindType(assembly, "TaskBoard");
			var typeToken = unchecked((int)taskBoard.MDToken.Raw);
			var source = _service.CreateTypeSource(assembly, typeToken);
			var partialText = source.Text.Replace(
				"public sealed class TaskBoard",
				"public sealed partial class TaskBoard",
				StringComparison.Ordinal);
			Assert.NotEqual(source.Text, partialText);
			const string extraMembersDoc = """
				namespace DnSpy.SampleLibrary
				{
					public sealed partial class TaskBoard
					{
						public int DoubleIt(int x) => x * 2;

						private int _extra;

						public int Extra
						{
							get { return _extra; }
							set { _extra = value; }
						}
					}
				}
				""";

			var result = await _service.CompileAndApplyAsync(assembly, typeToken,
			[
				source with { Text = partialText },
				new CSharpSourceDocument("members.cs", extraMembersDoc),
			]);
			AssertNoErrors(result);

			var taskBoardAfter = FindType(assembly, "TaskBoard");
			var doubleItMethod = FindMethod(taskBoardAfter, "DoubleIt");
			Assert.True(doubleItMethod.MDToken.Raw != 0);
			var extraField = taskBoardAfter.Fields.First(f => f.Name?.String == "_extra");
			Assert.True(extraField.MDToken.Raw != 0);
			var extraProperty = taskBoardAfter.Properties.First(p => p.Name?.String == "Extra");
			Assert.True(extraProperty.MDToken.Raw != 0);
			Assert.Contains("DoubleIt", DecompileType(workspace, assembly, taskBoardAfter));

			outputPath = Path.Combine(dir, "members.dll");
			new AssemblyEditor().SaveAs(assembly, outputPath);
			saved = new SavedAssembly(outputPath);
			var board = CreateTaskBoard(saved);
			var boardType = board.GetType();
			var doubleIt = boardType.GetMethod("DoubleIt", BindingFlags.Public | BindingFlags.Instance)!;
			Assert.Equal(42, (int)doubleIt.Invoke(board, [21])!);
			var extra = boardType.GetProperty("Extra", BindingFlags.Public | BindingFlags.Instance)!;
			extra.SetValue(board, 17);
			Assert.Equal(17, (int)extra.GetValue(board)!);
		}
		finally
		{
			saved?.Dispose();
			workspace.Dispose();
			TryDeleteDirectory(dir);
		}
	}

	[Fact]
	public async Task AddTypes_CompilesNewClassReferencingExistingTypes_AndRunsSavedAssembly()
	{
		var dir = CreateTempDir();
		string? outputPath = null;
		SavedAssembly? saved = null;
		var workspace = new AssemblyWorkspace();
		try
		{
			var dll = CopySampleToTemp(dir);
			workspace.Dispose();
			workspace = LoadWorkspace(dll, out var assembly);
			var typeCountBefore = assembly.Module.GetTypes().Count();
			const string sourceText = """
				using System;

				namespace DnSpy.SampleLibrary
				{
					public static class Calc
					{
						public static int Add(int a, int b) => a + b;

						public static string Describe(WorkItem item) => item.Title + "!";
					}
				}
				""";
			var docs = new[] { new CSharpSourceDocument("main.cs", sourceText) };
			var result = await _service.CompileAndAddTypesAsync(assembly, docs);
			AssertNoErrors(result);
			Assert.NotNull(result.AssemblyBytes);
			Assert.True(assembly.HasInMemoryEdits);
			Assert.True(assembly.IsDirty);
			var calc = FindType(assembly, "Calc");
			Assert.NotNull(calc);
			Assert.Equal(typeCountBefore + 1, assembly.Module.GetTypes().Count());
			Assert.Null(calc.DeclaringType);
			var calcToken = unchecked((int)calc.MDToken.Raw);
			Assert.NotEqual(0x02000000, calcToken);
			Assert.NotEqual(0, calcToken);
			var calcNode = assembly.FindTypeNode("DnSpy.SampleLibrary.Calc");
			Assert.NotNull(calcNode);
			Assert.Equal(calcToken, calcNode!.Token);

			// Decompiling the new in-memory type (which serializes a snapshot of the edited module)
			// must work right after apply, before the file is saved.
			var calcSource = workspace.Decompiler.Decompile(assembly, calcToken, DecompilerLanguage.CSharp);
			Assert.True(calcSource.Success, calcSource.Error);
			Assert.Contains("class Calc", calcSource.Text);
			Assert.Contains("Add", calcSource.Text);
			Assert.Contains("Describe", calcSource.Text);
			var addMethod = FindMethod(calc, "Add");
			Assert.NotEqual(0x06000000, unchecked((int)addMethod.MDToken.Raw));
			var addMethodSource = workspace.Decompiler.Decompile(assembly, unchecked((int)addMethod.MDToken.Raw), DecompilerLanguage.CSharp);
			Assert.True(addMethodSource.Success, addMethodSource.Error);
			Assert.Contains("Add", addMethodSource.Text);
			Assert.Contains("int a", addMethodSource.Text.Replace("System.Int32", "int"));
			var wholeCSharp = workspace.Decompiler.DecompileAssembly(assembly, DecompilerLanguage.CSharp);
			Assert.True(wholeCSharp.Success, wholeCSharp.Error);
			Assert.Contains("Calc", wholeCSharp.Text);
			Assert.Contains("Describe", wholeCSharp.Text);
			var wholeIl = workspace.Decompiler.DecompileAssembly(assembly, DecompilerLanguage.IL);
			Assert.True(wholeIl.Success, wholeIl.Error);
			Assert.Contains("Calc", wholeIl.Text);

			outputPath = Path.Combine(dir, "addtypes.dll");
			new AssemblyEditor().SaveAs(assembly, outputPath);
			saved = new SavedAssembly(outputPath);
			var calcType = saved.GetType("DnSpy.SampleLibrary.Calc");
			Assert.Equal(5, (int)calcType.GetMethod("Add", BindingFlags.Public | BindingFlags.Static)!.Invoke(null, [2, 3])!);
			var workItemType = saved.GetType("DnSpy.SampleLibrary.WorkItem");
			var workItem = Activator.CreateInstance(workItemType, 9, "title", Enum.Parse(saved.GetType("DnSpy.SampleLibrary.Priority"), "Normal"))!;
			Assert.Equal("title!", (string)calcType.GetMethod("Describe", BindingFlags.Public | BindingFlags.Static)!.Invoke(null, [workItem])!);
		}
		finally
		{
			saved?.Dispose();
			workspace.Dispose();
			TryDeleteDirectory(dir);
		}
	}

	[Fact]
	public async Task AddTypes_DuplicateType_ReturnsDiagnosticWithoutMutating()
	{
		var dir = CreateTempDir();
		var workspace = new AssemblyWorkspace();
		try
		{
			var dll = CopySampleToTemp(dir);
			workspace.Dispose();
			workspace = LoadWorkspace(dll, out var assembly);
			var typeCountBefore = assembly.Module.GetTypes().Count();
			const string duplicateSource = """
				namespace DnSpy.SampleLibrary
				{
					public sealed class TaskBoard
					{
					}
				}
				""";
			var result = await _service.CompileAndAddTypesAsync(assembly, [new CSharpSourceDocument("main.cs", duplicateSource)]);
			Assert.False(result.Success);
			Assert.Null(result.AssemblyBytes);
			var error = Assert.Single(result.Diagnostics, d => d.Severity == "Error");
			Assert.Contains("already exists", error.Message, StringComparison.OrdinalIgnoreCase);
			Assert.Contains("DnSpy.SampleLibrary.TaskBoard", error.Message);
			Assert.False(assembly.HasInMemoryEdits);
			Assert.False(assembly.IsDirty);
			Assert.Equal(typeCountBefore, assembly.Module.GetTypes().Count());
		}
		finally
		{
			workspace.Dispose();
			TryDeleteDirectory(dir);
		}
	}

	[Fact]
	public async Task EditClass_AddsNestedUserType_AndRunsSavedAssembly()
	{
		var dir = CreateTempDir();
		string? outputPath = null;
		SavedAssembly? saved = null;
		var workspace = new AssemblyWorkspace();
		try
		{
			var dll = CopySampleToTemp(dir);
			workspace.Dispose();
			workspace = LoadWorkspace(dll, out var assembly);
			var taskBoard = FindType(assembly, "TaskBoard");
			var typeToken = unchecked((int)taskBoard.MDToken.Raw);
			var typeTokenBefore = taskBoard.MDToken.Raw;
			var source = _service.CreateTypeSource(assembly, typeToken);
			const string nestedSource = """
				public class Nested
				{
					public int Value => 5;
				}

				private void Notify(string message)
				""";
			var editedText = source.Text.Replace("private void Notify(string message)", nestedSource, StringComparison.Ordinal);
			Assert.NotEqual(source.Text, editedText);

			var result = await _service.CompileAndApplyAsync(assembly, typeToken, [source with { Text = editedText }]);
			AssertNoErrors(result);
			var taskBoardAfter = FindType(assembly, "TaskBoard");
			Assert.Equal(typeTokenBefore, taskBoardAfter.MDToken.Raw);
			var nested = FindTypeByReflectionName(assembly, "DnSpy.SampleLibrary.TaskBoard+Nested");
			Assert.NotNull(nested);

			Assert.True(nested.MDToken.Raw != 0);
			var nestedAssemblySource = workspace.Decompiler.Decompile(assembly, unchecked((int)taskBoardAfter.MDToken.Raw), DecompilerLanguage.CSharp);
			Assert.True(nestedAssemblySource.Success, nestedAssemblySource.Error);
			Assert.Contains("class Nested", nestedAssemblySource.Text);
			outputPath = Path.Combine(dir, "nested.dll");
			new AssemblyEditor().SaveAs(assembly, outputPath);
			saved = new SavedAssembly(outputPath);
			var nestedType = saved.GetType("DnSpy.SampleLibrary.TaskBoard+Nested");
			var instance = Activator.CreateInstance(nestedType)!;
			Assert.Equal(5, (int)nestedType.GetProperty("Value", BindingFlags.Public | BindingFlags.Instance)!.GetValue(instance)!);

			// Edit the existing nested type after saving/reloading it.
			using var secondWorkspace = LoadWorkspace(outputPath, out var reloadedAssembly);
			var nestedReloaded = FindTypeByReflectionName(reloadedAssembly, "DnSpy.SampleLibrary.TaskBoard+Nested");
			var nestedDoc = _service.CreateTypeSource(reloadedAssembly, unchecked((int)nestedReloaded.MDToken.Raw));
			Assert.Contains("class Nested", nestedDoc.Text);
			var nestedEditedText = nestedDoc.Text.Replace("public int Value => 5;", "public int Value => 9;", StringComparison.Ordinal);
			Assert.NotEqual(nestedDoc.Text, nestedEditedText);
			var nestedResult = await _service.CompileAndApplyAsync(
				reloadedAssembly,
				unchecked((int)nestedReloaded.MDToken.Raw),
				[nestedDoc with { Text = nestedEditedText }]);
			AssertNoErrors(nestedResult);
			var nestedOutput = Path.Combine(dir, "nested-edited.dll");
			new AssemblyEditor().SaveAs(reloadedAssembly, nestedOutput);
			using var savedEdited = new SavedAssembly(nestedOutput);
			var editedNestedType = savedEdited.GetType("DnSpy.SampleLibrary.TaskBoard+Nested");
			var editedInstance = Activator.CreateInstance(editedNestedType)!;
			Assert.Equal(9, (int)editedNestedType.GetProperty("Value", BindingFlags.Public | BindingFlags.Instance)!.GetValue(editedInstance)!);
		}
		finally
		{
			saved?.Dispose();
			workspace.Dispose();
			TryDeleteDirectory(dir);
		}
	}

	[Fact]
	public async Task CreateTypeSource_ReflectsInMemoryEdits_AndRepeatedEditsApply()
	{
		var dir = CreateTempDir();
		string? outputPath = null;
		SavedAssembly? saved = null;
		var workspace = new AssemblyWorkspace();
		try
		{
			var dll = CopySampleToTemp(dir);
			workspace.Dispose();
			workspace = LoadWorkspace(dll, out var assembly);
			var taskBoard = FindType(assembly, "TaskBoard");
			var typeToken = unchecked((int)taskBoard.MDToken.Raw);
			var original = _service.CreateTypeSource(assembly, typeToken);

			var firstText = original.Text.Replace("\"critical: \"", "\"first-edit: \"", StringComparison.Ordinal);
			var first = await _service.CompileAndApplyAsync(assembly, typeToken, [original with { Text = firstText }]);
			AssertNoErrors(first);

			var secondSource = _service.CreateTypeSource(assembly, typeToken);
			Assert.Contains("first-edit: ", secondSource.Text);
			var secondText = secondSource.Text.Replace("\"first-edit: \"", "\"second-edit: \"", StringComparison.Ordinal);
			var second = await _service.CompileAndApplyAsync(assembly, typeToken, [secondSource with { Text = secondText }]);
			AssertNoErrors(second);

			outputPath = Path.Combine(dir, "repeated.dll");
			new AssemblyEditor().SaveAs(assembly, outputPath);
			saved = new SavedAssembly(outputPath);
			var board = CreateTaskBoard(saved);
			Assert.Equal("second-edit: hi", ClassifyWorkItem(saved, board, 4, "hi", "Critical"));
		}
		finally
		{
			saved?.Dispose();
			workspace.Dispose();
			TryDeleteDirectory(dir);
		}
	}

	[Fact]
	public async Task InvalidTokensAndMissingCompiledType_FailClearly_AndCancellationIsRespected()
	{
		var dir = CreateTempDir();
		var workspace = new AssemblyWorkspace();
		try
		{
			var dll = CopySampleToTemp(dir);
			workspace.Dispose();
			workspace = LoadWorkspace(dll, out var assembly);
			var taskBoard = FindType(assembly, "TaskBoard");
			var typeToken = unchecked((int)taskBoard.MDToken.Raw);

			Assert.ThrowsAny<Exception>(() => _service.CreateTypeSource(assembly, 0));
			Assert.ThrowsAny<Exception>(() => _service.CreateTypeSource(assembly, unreachableTypeToken));
			await Assert.ThrowsAnyAsync<Exception>(() => _service.CompileAndApplyAsync(assembly, unreachableTypeToken, [new CSharpSourceDocument("main.cs", "public class X { }")]));

			var source = _service.CreateTypeSource(assembly, typeToken);
			const string otherTypeSource = """
				namespace DnSpy.SampleLibrary
				{
					public class OtherType
					{
					}
				}
				""";
			var missingResult = await _service.CompileAndApplyAsync(assembly, typeToken, [new CSharpSourceDocument("main.cs", otherTypeSource)]);
			Assert.False(missingResult.Success);
			Assert.Contains(missingResult.Diagnostics, d => d.Severity == "Error" && !string.IsNullOrWhiteSpace(d.Message));
			Assert.False(assembly.HasInMemoryEdits);

			using var cts = new CancellationTokenSource();
			cts.Cancel();
			await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
				_service.CompileAsync(assembly, typeToken, [source], cts.Token));
			await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
				_service.CompileAndApplyAsync(assembly, typeToken, [source], cts.Token));
		}
		finally
		{
			workspace.Dispose();
			TryDeleteDirectory(dir);
		}
	}

	private const int unreachableTypeToken = 0x0200FFFF;

	[Fact]
	public async Task SaveAs_ReloadWorkspace_DecompilesMergedAssembly()
	{
		var dir = CreateTempDir();
		string? outputPath = null;
		var workspace = new AssemblyWorkspace();
		var reloadedWorkspace = new AssemblyWorkspace();
		try
		{
			var dll = CopySampleToTemp(dir);
			workspace.Dispose();
			workspace = LoadWorkspace(dll, out var assembly);
			var taskBoard = FindType(assembly, "TaskBoard");
			var typeToken = unchecked((int)taskBoard.MDToken.Raw);
			var source = _service.CreateTypeSource(assembly, typeToken);
			var editedText = source.Text.Replace("\"critical: \"", "\"roundtrip-marker: \"", StringComparison.Ordinal);
			var result = await _service.CompileAndApplyAsync(assembly, typeToken, [source with { Text = editedText }]);
			AssertNoErrors(result);

			outputPath = Path.Combine(dir, "roundtrip.dll");
			new AssemblyEditor().SaveAs(assembly, outputPath);
			var reloaded = reloadedWorkspace.LoadAssembly(outputPath, new AssemblyLoadOptions { LoadSymbols = false });
			var typeNode = reloaded.FindTypeNode("DnSpy.SampleLibrary.TaskBoard");
			Assert.NotNull(typeNode);
			var decompiled = reloadedWorkspace.Decompiler.Decompile(reloaded, typeNode!.Token, DecompilerLanguage.CSharp);
			Assert.True(decompiled.Success, decompiled.Error);
			Assert.Contains("roundtrip-marker: ", decompiled.Text);
			Assert.Contains("BuildReportAsync", decompiled.Text);
			var classified = reloadedWorkspace.Decompiler.DecompileAssembly(reloaded, DecompilerLanguage.IL);
			Assert.True(classified.Success, classified.Error);
			Assert.Contains("roundtrip-marker: ", classified.Text);
		}
		finally
		{
			reloadedWorkspace.Dispose();
			workspace.Dispose();
			TryDeleteDirectory(dir);
		}
	}

	[Fact]
	public void Extension_ExposesCSharpEditor_AndRegistersFeature()
	{
		var extension = new AsmEditorExtension();
		Assert.NotNull(extension.CSharpEditor);
		var host = new RecordingExtensionHost();
		extension.Initialize(host);
		Assert.Contains(host.Features, f => f.Id == "asm-csharp-edit" && f.Title == "Edit C# and apply" && !string.IsNullOrWhiteSpace(f.Description));
		Assert.Contains(host.Features, f => f.Id == "asm-rename");
		Assert.Contains(host.Features, f => f.Id == "asm-save");
		Assert.Contains(host.Features, f => f.Id == "asm-il-roundtrip");
	}

	private sealed class RecordingExtensionHost : IExtensionHost
	{
		public string AppVersion => "test";
		public List<ExtensionFeature> Features { get; } = new();
		public void RegisterFeature(ExtensionFeature feature) => Features.Add(feature);
		public void Log(string message, ExtensionLogLevel level = ExtensionLogLevel.Info) { }
	}
}
