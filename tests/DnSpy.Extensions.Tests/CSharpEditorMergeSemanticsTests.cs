using System.Reflection;
using System.Runtime.Loader;
using DnSpy.Core;
using DnSpy.Extension.AsmEditor;
using dnlib.DotNet;
using Xunit;
using dnSpySample = DnSpy.SampleLibrary;

namespace DnSpy.Extensions.Tests;

public sealed class CSharpEditorMergeSemanticsTests
{
	private readonly CSharpEditorService _service = new();

	private static string CreateTempDir()
	{
		var path = Path.Combine(Path.GetTempPath(), "dnspy-csharp-merge-semantics-tests", Guid.NewGuid().ToString("N"));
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

	private static MethodDef? FindMethodOrDefault(TypeDef type, string name) =>
		type.Methods.FirstOrDefault(m => m.Name?.String == name);

	private static MethodDef FindMethod(TypeDef type, string name) =>
		type.Methods.First(m => m.Name?.String == name);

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

	private static string RemoveLineContaining(string text, string needle)
	{
		var index = text.IndexOf(needle, StringComparison.Ordinal);
		Assert.True(index >= 0, $"Expected to find line containing: {needle}");
		var lineStart = text.LastIndexOf('\n', index);
		lineStart = lineStart < 0 ? 0 : lineStart + 1;
		var lineEnd = text.IndexOf('\n', index);
		lineEnd = lineEnd < 0 ? text.Length : lineEnd + 1;
		return text.Remove(lineStart, lineEnd - lineStart);
	}

	private static string RemoveMethodBlock(string text, string signatureStart)
	{
		var index = text.IndexOf(signatureStart, StringComparison.Ordinal);
		Assert.True(index >= 0, $"Expected to find method starting with: {signatureStart}");
		var brace = text.IndexOf('{', index);
		Assert.True(brace >= 0);
		var depth = 0;
		var end = -1;
		for (var i = brace; i < text.Length; i++)
		{
			if (text[i] == '{')
				depth++;
			else if (text[i] == '}')
			{
				depth--;
				if (depth == 0)
				{
					end = i + 1;
					break;
				}
			}
		}
		Assert.True(end > 0, $"Unbalanced braces removing: {signatureStart}");
		var start = text.LastIndexOf('\n', index);
		start = start < 0 ? 0 : start + 1;
		while (end < text.Length && (text[end] == ' ' || text[end] == '\t'))
			end++;
		if (end < text.Length && text[end] == '\r')
			end++;
		if (end < text.Length && text[end] == '\n')
			end++;
		return text.Remove(start, end - start);
	}

	private static string ReplaceMethodBlock(string text, string signatureStart, string newMethodWithoutIndent)
	{
		var index = text.IndexOf(signatureStart, StringComparison.Ordinal);
		Assert.True(index >= 0, $"Expected to find method starting with: {signatureStart}");
		var brace = text.IndexOf('{', index);
		Assert.True(brace >= 0);
		var depth = 0;
		var end = -1;
		for (var i = brace; i < text.Length; i++)
		{
			if (text[i] == '{')
				depth++;
			else if (text[i] == '}')
			{
				depth--;
				if (depth == 0)
				{
					end = i + 1;
					break;
				}
			}
		}
		Assert.True(end > 0, $"Unbalanced braces replacing: {signatureStart}");
		var start = text.LastIndexOf('\n', index);
		start = start < 0 ? 0 : start + 1;
		var indentEnd = start;
		while (indentEnd < text.Length && (text[indentEnd] == ' ' || text[indentEnd] == '\t'))
			indentEnd++;
		var indent = text[start..indentEnd];
		var lines = newMethodWithoutIndent.Replace("\r\n", "\n").Split('\n');
		var replacement = string.Join("\n", lines.Select((line, i) => i == 0 ? indent + line : line.Length == 0 ? "" : indent + line));
		return text.Remove(start, end - start).Insert(start, replacement);
	}

	private static string InsertIntoTypeBody(string text, string typeHeaderNeedle, string memberText)
	{
		var typeIndex = text.IndexOf(typeHeaderNeedle, StringComparison.Ordinal);
		Assert.True(typeIndex >= 0, $"Expected type header: {typeHeaderNeedle}");
		var brace = text.IndexOf('{', typeIndex);
		Assert.True(brace >= 0);
		var depth = 0;
		var close = -1;
		for (var i = brace; i < text.Length; i++)
		{
			if (text[i] == '{')
				depth++;
			else if (text[i] == '}')
			{
				depth--;
				if (depth == 0)
				{
					close = i;
					break;
				}
			}
		}
		Assert.True(close >= 0, $"Unbalanced braces in type: {typeHeaderNeedle}");
		return text.Insert(close, "\n\t\t" + memberText + "\n\t");
	}

	private static void AssertNoDummyTypes(LoadedAssembly assembly)
	{
		foreach (var type in assembly.Module.GetTypes())
		{
			var name = type.Name?.String ?? "";
			Assert.DoesNotContain("dummy", name, StringComparison.OrdinalIgnoreCase);
			if (type.Namespace is not null)
				Assert.DoesNotContain("dummy", type.Namespace.String, StringComparison.OrdinalIgnoreCase);
		}
	}

	private sealed class SavedAssembly : IDisposable
	{
		public SavedAssembly(string path)
		{
			Context = new AssemblyLoadContext("DnSpyMergeTest_" + Guid.NewGuid().ToString("N"), isCollectible: true);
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

	private static object CreateWorkItem(SavedAssembly saved, int id, string title, string priority)
	{
		var workItemType = saved.GetType("DnSpy.SampleLibrary.WorkItem");
		var priorityType = saved.GetType("DnSpy.SampleLibrary.Priority");
		return Activator.CreateInstance(workItemType, id, title, Enum.Parse(priorityType, priority))!;
	}

	private static object CreateTaskBoard(SavedAssembly saved)
	{
		var boardType = saved.GetType("DnSpy.SampleLibrary.TaskBoard");
		var repositoryType = saved.GetType("DnSpy.SampleLibrary.InMemoryTaskRepository");
		var repository = Activator.CreateInstance(repositoryType)!;
		return Activator.CreateInstance(boardType, repository)!;
	}

	private static object InvokeClassify(SavedAssembly saved, object board, params object?[] args)
	{
		var method = board.GetType()
			.GetMethods(BindingFlags.Public | BindingFlags.Instance)
			.Single(m => m.Name == "Classify" && m.GetParameters().Length == args.Length);
		return method.Invoke(board, args)!;
	}

	[Fact]
	public async Task EditClass_DeletesMethod_Notify_RemovesFromMetadataTreeDecompilation_AndSavedAssemblyRuns()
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
			var previousNotify = FindMethod(taskBoard, "Notify");
			var notifyToken = previousNotify.MDToken.Raw;

			var source = _service.CreateTypeSource(assembly, typeToken);
			var editedText = RemoveLineContaining(source.Text, "Notify($\"Imported");
			editedText = RemoveMethodBlock(editedText, "private void Notify(string message)");
			Assert.NotEqual(source.Text, editedText);
			Assert.DoesNotContain("private void Notify(", editedText);

			var result = await _service.CompileAndApplyAsync(assembly, typeToken, [source with { Text = editedText }]);
			AssertNoErrors(result);

			var boardAfter = FindType(assembly, "TaskBoard");
			Assert.Null(FindMethodOrDefault(boardAfter, "Notify"));
			Assert.NotNull(assembly.FindTypeNode("DnSpy.SampleLibrary.TaskBoard"));
			var node = assembly.FindTypeNode("DnSpy.SampleLibrary.TaskBoard")!;
			Assert.DoesNotContain(node.GetChildren(), n => n.Kind == AssemblyNodeKind.Method && n.Name == "Notify");
			var decompiled = DecompileType(workspace, assembly, boardAfter);
			Assert.DoesNotContain("Notify", decompiled);
			Assert.Contains("Classify", decompiled);
			AssertNoDummyTypes(assembly);

			outputPath = Path.Combine(dir, "delete-method.dll");
			new AssemblyEditor().SaveAs(assembly, outputPath);
			saved = new SavedAssembly(outputPath);
			Assert.Null(saved.GetType("DnSpy.SampleLibrary.TaskBoard").GetMethod("Notify", BindingFlags.NonPublic | BindingFlags.Instance));
			var board = CreateTaskBoard(saved);
			var workItem = CreateWorkItem(saved, 1, "hello", "Critical");
			Assert.Equal("critical: hello", InvokeClassify(saved, board, workItem));
		}
		finally
		{
			saved?.Dispose();
			workspace.Dispose();
			TryDeleteDirectory(dir);
		}
	}

	[Fact]
	public async Task EditClass_DeletesPrivateField_WithDependentMembers_RemovesFieldAndRunsSavedAssembly()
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
			var repositoryFieldToken = taskBoard.Fields.First(f => f.Name?.String == "_repository").MDToken.Raw;

			var source = _service.CreateTypeSource(assembly, typeToken);
			var editedText = RemoveLineContaining(source.Text, "private readonly List<Action<string>> _listeners");
			editedText = RemoveMethodBlock(editedText, "public void Subscribe(Action<string> listener)");
			editedText = RemoveLineContaining(editedText, "Notify($\"Imported");
			editedText = RemoveMethodBlock(editedText, "private void Notify(string message)");
			Assert.NotEqual(source.Text, editedText);

			var result = await _service.CompileAndApplyAsync(assembly, typeToken, [source with { Text = editedText }]);
			AssertNoErrors(result);

			var boardAfter = FindType(assembly, "TaskBoard");
			Assert.DoesNotContain(boardAfter.Fields, f => f.Name?.String == "_listeners");
			Assert.NotNull(boardAfter.Fields.FirstOrDefault(f => f.Name?.String == "_repository"));
			Assert.Equal(repositoryFieldToken, boardAfter.Fields.First(f => f.Name?.String == "_repository").MDToken.Raw);
			Assert.Null(FindMethodOrDefault(boardAfter, "Subscribe"));
			Assert.Null(FindMethodOrDefault(boardAfter, "Notify"));
			AssertNoDummyTypes(assembly);

			outputPath = Path.Combine(dir, "delete-field.dll");
			new AssemblyEditor().SaveAs(assembly, outputPath);
			saved = new SavedAssembly(outputPath);
			var boardType = saved.GetType("DnSpy.SampleLibrary.TaskBoard");
			Assert.Null(boardType.GetField("_listeners", BindingFlags.NonPublic | BindingFlags.Instance));
			Assert.NotNull(boardType.GetField("_repository", BindingFlags.NonPublic | BindingFlags.Instance));
			var board = CreateTaskBoard(saved);
			var workItem = CreateWorkItem(saved, 7, "field", "Normal");
			Assert.Equal("unassigned #7", InvokeClassify(saved, board, workItem));
		}
		finally
		{
			saved?.Dispose();
			workspace.Dispose();
			TryDeleteDirectory(dir);
		}
	}

	[Fact]
	public async Task EditClass_DeletesEvent_FromInMemoryTaskRepository_AndAccessors()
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
			var repository = FindType(assembly, "InMemoryTaskRepository");
			var typeToken = unchecked((int)repository.MDToken.Raw);
			var itemAddedToken = FindMethod(repository, "add_ItemAdded").MDToken.Raw;

			var source = _service.CreateTypeSource(assembly, typeToken);
			var editedText = RemoveLineContaining(source.Text, "ItemRemoved?.Invoke");
			editedText = RemoveLineContaining(editedText, "public event EventHandler<int>? ItemRemoved");
			Assert.NotEqual(source.Text, editedText);

			var result = await _service.CompileAndApplyAsync(assembly, typeToken, [source with { Text = editedText }]);
			AssertNoErrors(result);

			var repositoryAfter = FindType(assembly, "InMemoryTaskRepository");
			Assert.DoesNotContain(repositoryAfter.Events, e => e.Name?.String == "ItemRemoved");
			Assert.Contains(repositoryAfter.Events, e => e.Name?.String == "ItemAdded");
			Assert.Null(FindMethodOrDefault(repositoryAfter, "add_ItemRemoved"));
			Assert.Null(FindMethodOrDefault(repositoryAfter, "remove_ItemRemoved"));
			Assert.DoesNotContain(repositoryAfter.Fields, f => f.Name?.String == "ItemRemoved");
			Assert.Equal(itemAddedToken, FindMethod(repositoryAfter, "add_ItemAdded").MDToken.Raw);
			Assert.NotNull(FindMethodOrDefault(repositoryAfter, "RemoveAsync"));
			AssertNoDummyTypes(assembly);

			outputPath = Path.Combine(dir, "delete-event.dll");
			new AssemblyEditor().SaveAs(assembly, outputPath);
			saved = new SavedAssembly(outputPath);
			var repoType = saved.GetType("DnSpy.SampleLibrary.InMemoryTaskRepository");
			Assert.Null(repoType.GetEvent("ItemRemoved", BindingFlags.Public | BindingFlags.Instance));
			Assert.NotNull(repoType.GetEvent("ItemAdded", BindingFlags.Public | BindingFlags.Instance));
			var repo = Activator.CreateInstance(repoType)!;
			var workItem = CreateWorkItem(saved, 0, "event", "Low");
			var addTask = (Task)repoType.GetMethod("AddAsync")!.Invoke(repo, [workItem, CancellationToken.None])!;
			await addTask;
			Assert.Equal(1, (int)repoType.GetProperty("Count")!.GetValue(repo)!);
		}
		finally
		{
			saved?.Dispose();
			workspace.Dispose();
			TryDeleteDirectory(dir);
		}
	}

	[Fact]
	public async Task EditClass_ChangesMethodParameterList_ReplacesInPlace_PreservesToken_NoOldOverload()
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
			var classifyBefore = FindMethod(taskBoard, "Classify");
			var classifyToken = classifyBefore.MDToken.Raw;
			var classifyParamToken = classifyBefore.ParamDefs.First(p => p.Sequence == 1).MDToken.Raw;

			var source = _service.CreateTypeSource(assembly, typeToken);
			var editedText = source.Text.Replace(
				"public string Classify(object? value)",
				"public string Classify(object? value, string prefix)",
				StringComparison.Ordinal);
			Assert.NotEqual(source.Text, editedText);

			var result = await _service.CompileAndApplyAsync(assembly, typeToken, [source with { Text = editedText }]);
			AssertNoErrors(result);

			var boardAfter = FindType(assembly, "TaskBoard");
			var classifyMethods = boardAfter.Methods.Where(m => m.Name?.String == "Classify").ToList();
			var classifyAfter = Assert.Single(classifyMethods);
			Assert.Equal(2, classifyAfter.MethodSig.Params.Count);
			Assert.Equal(classifyToken, classifyAfter.MDToken.Raw);
			Assert.Equal(classifyParamToken, classifyAfter.ParamDefs.First(p => p.Sequence == 1).MDToken.Raw);
			Assert.Equal(2, classifyAfter.ParamDefs.Count(p => p.Sequence >= 1));
			AssertNoDummyTypes(assembly);

			outputPath = Path.Combine(dir, "signature-change.dll");
			new AssemblyEditor().SaveAs(assembly, outputPath);
			saved = new SavedAssembly(outputPath);
			var savedType = saved.GetType("DnSpy.SampleLibrary.TaskBoard");
			Assert.Null(savedType.GetMethod("Classify", BindingFlags.Public | BindingFlags.Instance, null, [typeof(object)], null));
			var savedMethods = savedType.GetMethods(BindingFlags.Public | BindingFlags.Instance).Where(m => m.Name == "Classify").ToList();
			Assert.Single(savedMethods);
			Assert.Equal(2, savedMethods[0].GetParameters().Length);
			var board = CreateTaskBoard(saved);
			var workItem = CreateWorkItem(saved, 3, "sig", "Critical");
			Assert.Equal("critical: sig", InvokeClassify(saved, board, workItem, "prefix: "));
		}
		finally
		{
			saved?.Dispose();
			workspace.Dispose();
			TryDeleteDirectory(dir);
		}
	}

	[Fact]
	public async Task EditClass_AddsGenuineOverload_KeepsExistingMethodAndToken_InvokesBoth()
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
			var classifyToken = FindMethod(taskBoard, "Classify").MDToken.Raw;

			var source = _service.CreateTypeSource(assembly, typeToken);
			var editedText = source.Text.Replace(
				"private void Notify(string message)",
				"public string Classify(object? value, string prefix) => prefix + value;\n\n\tprivate void Notify(string message)",
				StringComparison.Ordinal);
			Assert.NotEqual(source.Text, editedText);

			var result = await _service.CompileAndApplyAsync(assembly, typeToken, [source with { Text = editedText }]);
			AssertNoErrors(result);

			var boardAfter = FindType(assembly, "TaskBoard");
			var classifyMethods = boardAfter.Methods.Where(m => m.Name?.String == "Classify").ToList();
			Assert.Equal(2, classifyMethods.Count);
			Assert.Contains(classifyMethods, m => m.MethodSig.Params.Count == 1 && m.MDToken.Raw == classifyToken);
			Assert.Contains(classifyMethods, m => m.MethodSig.Params.Count == 2);
			AssertNoDummyTypes(assembly);

			outputPath = Path.Combine(dir, "overload.dll");
			new AssemblyEditor().SaveAs(assembly, outputPath);
			saved = new SavedAssembly(outputPath);
			var board = CreateTaskBoard(saved);
			var workItem = CreateWorkItem(saved, 4, "overload", "Critical");
			Assert.Equal("critical: overload", InvokeClassify(saved, board, workItem));
			Assert.Equal("new: new", InvokeClassify(saved, board, "new", "new: "));
		}
		finally
		{
			saved?.Dispose();
			workspace.Dispose();
			TryDeleteDirectory(dir);
		}
	}

	[Fact]
	public async Task EditMethodPartial_AndAddClassMembers_PreserveOtherMembers()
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
			var classify = FindMethod(taskBoard, "Classify");
			var classifyToken = unchecked((int)classify.MDToken.Raw);
			var methodCountBefore = taskBoard.Methods.Count;
			var fieldCountBefore = taskBoard.Fields.Count;

			var methodDoc = _service.CreateTypeSource(assembly, typeToken, classifyToken);
			Assert.False(string.IsNullOrWhiteSpace(methodDoc.ContextText));
			var methodEdited = methodDoc.Text.Replace("\"critical: \"", "\"partial-critical: \"", StringComparison.Ordinal);
			Assert.NotEqual(methodDoc.Text, methodEdited);
			var methodResult = await _service.CompileAndApplyAsync(assembly, typeToken, [methodDoc with { Text = methodEdited }]);
			AssertNoErrors(methodResult);

			var boardAfterMethod = FindType(assembly, "TaskBoard");
			Assert.Equal(methodCountBefore, boardAfterMethod.Methods.Count);
			Assert.Equal(fieldCountBefore, boardAfterMethod.Fields.Count);
			Assert.NotNull(FindMethodOrDefault(boardAfterMethod, "Notify"));
			Assert.NotNull(FindMethodOrDefault(boardAfterMethod, "Subscribe"));
			Assert.NotNull(FindMethodOrDefault(boardAfterMethod, "BuildReportAsync"));
			Assert.NotNull(boardAfterMethod.Fields.FirstOrDefault(f => f.Name?.String == "_listeners"));
			Assert.Equal(classifyToken, unchecked((int)FindMethod(boardAfterMethod, "Classify").MDToken.Raw));

			var addDoc = _service.CreateAddMembersSource(assembly, typeToken);
			Assert.False(string.IsNullOrWhiteSpace(addDoc.ContextText));
			var addText = InsertIntoTypeBody(addDoc.Text, "class TaskBoard", "public int AddedAcrossPartial() => 123;");
			var addResult = await _service.CompileAndApplyAsync(assembly, typeToken, [addDoc with { Text = addText }]);
			AssertNoErrors(addResult);

			var boardAfterAdd = FindType(assembly, "TaskBoard");
			Assert.NotNull(FindMethodOrDefault(boardAfterAdd, "AddedAcrossPartial"));
			Assert.NotNull(FindMethodOrDefault(boardAfterAdd, "Notify"));
			Assert.NotNull(FindMethodOrDefault(boardAfterAdd, "BuildReportAsync"));
			Assert.NotNull(boardAfterAdd.Fields.FirstOrDefault(f => f.Name?.String == "_listeners"));
			Assert.Contains("partial-critical: ", DecompileType(workspace, assembly, boardAfterAdd));
			AssertNoDummyTypes(assembly);

			outputPath = Path.Combine(dir, "partial-members.dll");
			new AssemblyEditor().SaveAs(assembly, outputPath);
			saved = new SavedAssembly(outputPath);
			var board = CreateTaskBoard(saved);
			var workItem = CreateWorkItem(saved, 2, "partial", "Critical");
			Assert.Equal("partial-critical: partial", InvokeClassify(saved, board, workItem));
			var boardType = saved.GetType("DnSpy.SampleLibrary.TaskBoard");
			Assert.Equal(123, (int)boardType.GetMethod("AddedAcrossPartial", BindingFlags.Public | BindingFlags.Instance)!.Invoke(board, null)!);
		}
		finally
		{
			saved?.Dispose();
			workspace.Dispose();
			TryDeleteDirectory(dir);
		}
	}

	[Fact]
	public async Task EditClass_StaleCompilerGeneratedNestedTypes_AreReusedOrRemoved_WithoutDummies()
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
			var nestedBefore = taskBoard.NestedTypes.Select(t => t.Name?.String ?? "").ToList();
			Assert.Contains(nestedBefore, n => n.StartsWith("<ImportAsync>d__", StringComparison.Ordinal));

			var source = _service.CreateTypeSource(assembly, typeToken);
			var editedText = source.Text.Replace(
				"public void Subscribe(Action<string> listener)",
				"public int ShiftedHelper(int x) => x + 1;\n\n\tpublic void Subscribe(Action<string> listener)",
				StringComparison.Ordinal);
			editedText = editedText.Replace(
				"_listeners.Add(listener);",
				"Action<string> wrapped = m => listener(m + \"!\");\n\t\t_listeners.Add(wrapped);",
				StringComparison.Ordinal);
			Assert.NotEqual(source.Text, editedText);
			Assert.Contains("Action<string> wrapped", editedText);

			var result = await _service.CompileAndApplyAsync(assembly, typeToken, [source with { Text = editedText }]);
			AssertNoErrors(result);

			var boardAfter = FindType(assembly, "TaskBoard");
			AssertNoDummyTypes(assembly);
			Assert.NotNull(FindMethodOrDefault(boardAfter, "ShiftedHelper"));
			var oldImportStateName = nestedBefore.Single(n => n.StartsWith("<ImportAsync>d__", StringComparison.Ordinal));
			var newImportStateName = boardAfter.NestedTypes.Single(t => (t.Name?.String ?? "").StartsWith("<ImportAsync>d__", StringComparison.Ordinal)).Name.String;
			Assert.NotEqual(oldImportStateName, newImportStateName);
			Assert.Equal(1, boardAfter.NestedTypes.Count(t => (t.Name?.String ?? "").StartsWith("<ImportAsync>d__", StringComparison.Ordinal)));
			Assert.Equal(1, boardAfter.NestedTypes.Count(t => (t.Name?.String ?? "").StartsWith("<BuildReportAsync>d__", StringComparison.Ordinal)));
			Assert.Equal(1, boardAfter.NestedTypes.Count(t => (t.Name?.String ?? "").StartsWith("<StreamAsync>d__", StringComparison.Ordinal)));
			Assert.Equal(1, boardAfter.NestedTypes.Count(t => (t.Name?.String ?? "").StartsWith("<>c__DisplayClass", StringComparison.Ordinal)));
			Assert.NotNull(FindMethodOrDefault(boardAfter, "Notify"));

			var wholeCSharp = workspace.Decompiler.DecompileAssembly(assembly, DecompilerLanguage.CSharp);
			Assert.True(wholeCSharp.Success, wholeCSharp.Error);
			Assert.DoesNotContain("dummy_ptr", wholeCSharp.Text);
			Assert.DoesNotContain("dummy", wholeCSharp.Text);

			outputPath = Path.Combine(dir, "stale-generated.dll");
			new AssemblyEditor().SaveAs(assembly, outputPath);
			saved = new SavedAssembly(outputPath);
			var savedType = saved.GetType("DnSpy.SampleLibrary.TaskBoard");
			Assert.DoesNotContain(savedType.GetNestedTypes(BindingFlags.Public | BindingFlags.NonPublic), t =>
				(t.Name ?? "").Contains("dummy", StringComparison.OrdinalIgnoreCase));
			var board = CreateTaskBoard(saved);
			string? captured = null;
			Action<string> listener = value => captured = value;
			savedType.GetMethod("Subscribe", BindingFlags.Public | BindingFlags.Instance)!.Invoke(board, [listener]);
			savedType.GetMethod("Notify", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(board, ["hi"]);
			Assert.Equal("hi!", captured);
			Assert.Equal(11, (int)savedType.GetMethod("ShiftedHelper", BindingFlags.Public | BindingFlags.Instance)!.Invoke(board, [10])!);
		}
		finally
		{
			saved?.Dispose();
			workspace.Dispose();
			TryDeleteDirectory(dir);
		}
	}

	[Fact]
	public async Task RepeatedEdits_ClassThenMethodThenAddMembers_StayConsistentWithInMemoryDecompilation()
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

			var firstSource = _service.CreateTypeSource(assembly, typeToken);
			var firstText = firstSource.Text.Replace("\"critical: \"", "\"class-edit: \"", StringComparison.Ordinal);
			var first = await _service.CompileAndApplyAsync(assembly, typeToken, [firstSource with { Text = firstText }]);
			AssertNoErrors(first);
			Assert.Contains("class-edit: ", DecompileType(workspace, assembly, FindType(assembly, "TaskBoard")));

			var classifyAfterFirst = FindMethod(FindType(assembly, "TaskBoard"), "Classify");
			var methodSource = _service.CreateTypeSource(assembly, typeToken, unchecked((int)classifyAfterFirst.MDToken.Raw));
			var methodText = methodSource.Text.Replace("\"class-edit: \"", "\"method-edit: \"", StringComparison.Ordinal);
			Assert.NotEqual(methodSource.Text, methodText);
			var second = await _service.CompileAndApplyAsync(assembly, typeToken, [methodSource with { Text = methodText }]);
			AssertNoErrors(second);
			var boardAfterSecond = FindType(assembly, "TaskBoard");
			Assert.NotNull(FindMethodOrDefault(boardAfterSecond, "Notify"));
			Assert.Contains("method-edit: ", DecompileType(workspace, assembly, boardAfterSecond));

			var addSource = _service.CreateAddMembersSource(assembly, typeToken);
			var addText = InsertIntoTypeBody(addSource.Text, "class TaskBoard", "public int AddedAfterRepeatedEdits() => 77;");
			var third = await _service.CompileAndApplyAsync(assembly, typeToken, [addSource with { Text = addText }]);
			AssertNoErrors(third);
			var boardAfterThird = FindType(assembly, "TaskBoard");
			Assert.NotNull(FindMethodOrDefault(boardAfterThird, "AddedAfterRepeatedEdits"));
			Assert.NotNull(FindMethodOrDefault(boardAfterThird, "Notify"));
			Assert.Contains("method-edit: ", DecompileType(workspace, assembly, boardAfterThird));
			AssertNoDummyTypes(assembly);

			outputPath = Path.Combine(dir, "repeated-semantics.dll");
			new AssemblyEditor().SaveAs(assembly, outputPath);
			saved = new SavedAssembly(outputPath);
			var board = CreateTaskBoard(saved);
			var workItem = CreateWorkItem(saved, 5, "repeated", "Critical");
			Assert.Equal("method-edit: repeated", InvokeClassify(saved, board, workItem));
			var boardType = saved.GetType("DnSpy.SampleLibrary.TaskBoard");
			Assert.Equal(77, (int)boardType.GetMethod("AddedAfterRepeatedEdits", BindingFlags.Public | BindingFlags.Instance)!.Invoke(board, null)!);
		}
		finally
		{
			saved?.Dispose();
			workspace.Dispose();
			TryDeleteDirectory(dir);
		}
	}

	[Fact]
	public async Task EditClass_StaleClosureNestedType_IsDeleted_OnSecondEdit_WithoutDummyTypes()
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
			var subscribeToken = FindMethod(taskBoard, "Subscribe").MDToken.Raw;

			var firstSource = _service.CreateTypeSource(assembly, typeToken);
			var firstEdited = firstSource.Text.Replace(
				"_listeners.Add(listener);",
				"Action<string> wrapped = m => listener(m + \"!\");\n\t\t_listeners.Add(wrapped);",
				StringComparison.Ordinal);
			Assert.NotEqual(firstSource.Text, firstEdited);
			var first = await _service.CompileAndApplyAsync(assembly, typeToken, [firstSource with { Text = firstEdited }]);
			AssertNoErrors(first);
			Assert.Equal(1, FindType(assembly, "TaskBoard").NestedTypes.Count(t => (t.Name?.String ?? "").StartsWith("<>c__DisplayClass", StringComparison.Ordinal)));

			var secondSource = _service.CreateTypeSource(assembly, typeToken);
			var secondEdited = ReplaceMethodBlock(
				secondSource.Text,
				"public void Subscribe(Action<string> listener)",
				"public void Subscribe(Action<string> listener)\n{\n\t_listeners.Add(listener);\n}");
			Assert.NotEqual(secondSource.Text, secondEdited);
			var second = await _service.CompileAndApplyAsync(assembly, typeToken, [secondSource with { Text = secondEdited }]);
			AssertNoErrors(second);

			var boardAfter = FindType(assembly, "TaskBoard");
			Assert.Equal(subscribeToken, FindMethod(boardAfter, "Subscribe").MDToken.Raw);
			Assert.Equal(0, boardAfter.NestedTypes.Count(t => (t.Name?.String ?? "").StartsWith("<>c__DisplayClass", StringComparison.Ordinal)));
			Assert.Equal(1, boardAfter.NestedTypes.Count(t => (t.Name?.String ?? "").StartsWith("<ImportAsync>d__", StringComparison.Ordinal)));
			AssertNoDummyTypes(assembly);
			var wholeCSharp = workspace.Decompiler.DecompileAssembly(assembly, DecompilerLanguage.CSharp);
			Assert.True(wholeCSharp.Success, wholeCSharp.Error);
			Assert.DoesNotContain("dummy_ptr", wholeCSharp.Text);

			outputPath = Path.Combine(dir, "stale-closure.dll");
			new AssemblyEditor().SaveAs(assembly, outputPath);
			saved = new SavedAssembly(outputPath);
			var savedType = saved.GetType("DnSpy.SampleLibrary.TaskBoard");
			Assert.DoesNotContain(savedType.GetNestedTypes(BindingFlags.Public | BindingFlags.NonPublic), t =>
				(t.Name ?? "").StartsWith("<>c__DisplayClass", StringComparison.Ordinal));
			var board = CreateTaskBoard(saved);
			string? captured = null;
			Action<string> listener = value => captured = value;
			savedType.GetMethod("Subscribe", BindingFlags.Public | BindingFlags.Instance)!.Invoke(board, [listener]);
			savedType.GetMethod("Notify", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(board, ["plain"]);
			Assert.Equal("plain", captured);
		}
		finally
		{
			saved?.Dispose();
			workspace.Dispose();
			TryDeleteDirectory(dir);
		}
	}

	[Fact]
	public async Task EditClass_DeletesProperty_Count_AndGetter_WithoutDummyTypes()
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
			var repository = FindType(assembly, "InMemoryTaskRepository");
			var typeToken = unchecked((int)repository.MDToken.Raw);
			var source = _service.CreateTypeSource(assembly, typeToken);
			var editedText = RemoveLineContaining(source.Text, "public int Count => _items.Count;");
			Assert.NotEqual(source.Text, editedText);
			var result = await _service.CompileAndApplyAsync(assembly, typeToken, [source with { Text = editedText }]);
			AssertNoErrors(result);

			var repositoryAfter = FindType(assembly, "InMemoryTaskRepository");
			Assert.DoesNotContain(repositoryAfter.Properties, p => p.Name?.String == "Count");
			Assert.Null(FindMethodOrDefault(repositoryAfter, "get_Count"));
			Assert.NotNull(repositoryAfter.Fields.FirstOrDefault(f => f.Name?.String == "_items"));
			AssertNoDummyTypes(assembly);

			outputPath = Path.Combine(dir, "delete-property.dll");
			new AssemblyEditor().SaveAs(assembly, outputPath);
			saved = new SavedAssembly(outputPath);
			var repoType = saved.GetType("DnSpy.SampleLibrary.InMemoryTaskRepository");
			Assert.Null(repoType.GetProperty("Count", BindingFlags.Public | BindingFlags.Instance));
			Assert.NotNull(Activator.CreateInstance(repoType));
		}
		finally
		{
			saved?.Dispose();
			workspace.Dispose();
			TryDeleteDirectory(dir);
		}
	}

	[Fact]
	public async Task EditClass_RemovesParameter_ChangesStaticAndReturnType_PreservesMethodToken()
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
			var classify = FindMethod(taskBoard, "Classify");
			var classifyToken = classify.MDToken.Raw;

			// Shrink the parameter list: this removes a ParamDef row and exercises RID compaction.
			var shrinkSource = _service.CreateTypeSource(assembly, typeToken);
			var shrinkEdited = ReplaceMethodBlock(
				shrinkSource.Text,
				"public string Classify(object? value)",
				"public string Classify()\n{\n\treturn \"nothing\";\n}");
			Assert.NotEqual(shrinkSource.Text, shrinkEdited);
			var shrinkResult = await _service.CompileAndApplyAsync(assembly, typeToken, [shrinkSource with { Text = shrinkEdited }]);
			AssertNoErrors(shrinkResult);

			var boardAfterShrink = FindType(assembly, "TaskBoard");
			var classifyAfterShrink = Assert.Single(boardAfterShrink.Methods, m => m.Name?.String == "Classify");
			Assert.Equal(classifyToken, classifyAfterShrink.MDToken.Raw);
			Assert.Empty(classifyAfterShrink.MethodSig.Params);
			AssertNoDummyTypes(assembly);

			// Change a static method to instance + change return type + add a parameter with a default.
			var changeSource = _service.CreateTypeSource(assembly, typeToken);
			var changeEdited = changeSource.Text.Replace(
				"public static IReadOnlyDictionary<string, int> CountByPriority(IEnumerable<WorkItem> items)",
				"public Dictionary<string, int> CountByPriority(IEnumerable<WorkItem> items, string label = \"L\")",
				StringComparison.Ordinal);
			Assert.NotEqual(changeSource.Text, changeEdited);
			var changeResult = await _service.CompileAndApplyAsync(assembly, typeToken, [changeSource with { Text = changeEdited }]);
			AssertNoErrors(changeResult);

			var boardAfterChange = FindType(assembly, "TaskBoard");
			var countByPriority = Assert.Single(boardAfterChange.Methods, m => m.Name?.String == "CountByPriority");
			Assert.False(countByPriority.IsStatic);
			Assert.Equal(2, countByPriority.MethodSig.Params.Count);
			Assert.Equal("label", countByPriority.ParamDefs.First(p => p.Sequence == 2).Name?.String);
			Assert.NotNull(countByPriority.ParamDefs.First(p => p.Sequence == 2).Constant);
			AssertNoDummyTypes(assembly);

			outputPath = Path.Combine(dir, "param-and-modifiers.dll");
			new AssemblyEditor().SaveAs(assembly, outputPath);
			saved = new SavedAssembly(outputPath);
			var savedType = saved.GetType("DnSpy.SampleLibrary.TaskBoard");
			var classifyMethod = Assert.Single(savedType.GetMethods(BindingFlags.Public | BindingFlags.Instance), m => m.Name == "Classify");
			Assert.Empty(classifyMethod.GetParameters());
			var board = CreateTaskBoard(saved);
			Assert.Equal("nothing", classifyMethod.Invoke(board, null));
			var countMethod = Assert.Single(savedType.GetMethods(BindingFlags.Public | BindingFlags.Instance), m => m.Name == "CountByPriority");
			Assert.Equal(2, countMethod.GetParameters().Length);
			var workItemType = saved.GetType("DnSpy.SampleLibrary.WorkItem");
			var emptyItems = Array.CreateInstance(workItemType, 0);
			var result = countMethod.Invoke(board, [emptyItems, "L"]);
			Assert.NotNull(result);
		}
		finally
		{
			saved?.Dispose();
			workspace.Dispose();
			TryDeleteDirectory(dir);
		}
	}

	[Fact]
	public async Task EditClass_DeletesUserNestedType_WithoutDummyTypes()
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

			var firstSource = _service.CreateTypeSource(assembly, typeToken);
			var firstEdited = InsertIntoTypeBody(firstSource.Text, "class TaskBoard", "public class Nested { public int Value => 5; }");
			var first = await _service.CompileAndApplyAsync(assembly, typeToken, [firstSource with { Text = firstEdited }]);
			AssertNoErrors(first);
			Assert.Contains(FindType(assembly, "TaskBoard").NestedTypes, t => t.Name?.String == "Nested");

			var secondSource = _service.CreateTypeSource(assembly, typeToken);
			var secondEdited = RemoveMethodBlock(secondSource.Text, "public class Nested");
			Assert.NotEqual(secondSource.Text, secondEdited);
			var second = await _service.CompileAndApplyAsync(assembly, typeToken, [secondSource with { Text = secondEdited }]);
			AssertNoErrors(second);

			var boardAfter = FindType(assembly, "TaskBoard");
			Assert.DoesNotContain(boardAfter.NestedTypes, t => t.Name?.String == "Nested");
			Assert.Equal(typeToken, unchecked((int)boardAfter.MDToken.Raw));
			AssertNoDummyTypes(assembly);

			outputPath = Path.Combine(dir, "delete-nested-type.dll");
			new AssemblyEditor().SaveAs(assembly, outputPath);
			saved = new SavedAssembly(outputPath);
			var savedType = saved.GetType("DnSpy.SampleLibrary.TaskBoard");
			Assert.DoesNotContain(savedType.GetNestedTypes(BindingFlags.Public | BindingFlags.NonPublic), t => t.Name == "Nested");
			var board = CreateTaskBoard(saved);
			var workItem = CreateWorkItem(saved, 5, "nested", "Critical");
			Assert.Equal("critical: nested", InvokeClassify(saved, board, workItem));
		}
		finally
		{
			saved?.Dispose();
			workspace.Dispose();
			TryDeleteDirectory(dir);
		}
	}

	[Fact]
	public async Task EditClass_ChangesMethodGenericArity_PreservesMethodToken_AndRuns()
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

			var firstSource = _service.CreateTypeSource(assembly, typeToken);
			var firstEdited = InsertIntoTypeBody(firstSource.Text, "class TaskBoard", "public static T Identity<T>(T value) => value;");
			var first = await _service.CompileAndApplyAsync(assembly, typeToken, [firstSource with { Text = firstEdited }]);
			AssertNoErrors(first);
			var identityToken = unchecked((int)FindMethod(FindType(assembly, "TaskBoard"), "Identity").MDToken.Raw);

			var secondSource = _service.CreateTypeSource(assembly, typeToken);
			var secondEdited = secondSource.Text.Replace(
				"public static T Identity<T>(T value)",
				"public static T Identity<T, U>(T value, U extra)",
				StringComparison.Ordinal);
			Assert.NotEqual(secondSource.Text, secondEdited);
			var second = await _service.CompileAndApplyAsync(assembly, typeToken, [secondSource with { Text = secondEdited }]);
			AssertNoErrors(second);
			var identityWidened = Assert.Single(FindType(assembly, "TaskBoard").Methods, m => m.Name?.String == "Identity");
			Assert.Equal(identityToken, unchecked((int)identityWidened.MDToken.Raw));
			Assert.Equal(2, identityWidened.GenericParameters.Count);
			AssertNoDummyTypes(assembly);

			var thirdSource = _service.CreateTypeSource(assembly, typeToken);
			var thirdEdited = thirdSource.Text.Replace(
				"public static T Identity<T, U>(T value, U extra)",
				"public static T Identity<T>(T value)",
				StringComparison.Ordinal);
			Assert.NotEqual(thirdSource.Text, thirdEdited);
			var third = await _service.CompileAndApplyAsync(assembly, typeToken, [thirdSource with { Text = thirdEdited }]);
			AssertNoErrors(third);
			var identityNarrowed = Assert.Single(FindType(assembly, "TaskBoard").Methods, m => m.Name?.String == "Identity");
			Assert.Equal(identityToken, unchecked((int)identityNarrowed.MDToken.Raw));
			Assert.Single(identityNarrowed.GenericParameters);
			AssertNoDummyTypes(assembly);

			outputPath = Path.Combine(dir, "generic-arity.dll");
			new AssemblyEditor().SaveAs(assembly, outputPath);
			saved = new SavedAssembly(outputPath);
			var savedType = saved.GetType("DnSpy.SampleLibrary.TaskBoard");
			var identityMethod = savedType.GetMethod("Identity", BindingFlags.Public | BindingFlags.Static)!;
			Assert.Single(identityMethod.GetGenericArguments());
			Assert.Equal(42, (int)identityMethod.MakeGenericMethod(typeof(int)).Invoke(null, [42])!);
		}
		finally
		{
			saved?.Dispose();
			workspace.Dispose();
			TryDeleteDirectory(dir);
		}
	}
}
