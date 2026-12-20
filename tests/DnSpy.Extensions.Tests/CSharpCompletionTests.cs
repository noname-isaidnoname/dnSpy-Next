using DnSpy.Core;
using DnSpy.Extension.AsmEditor;
using DnSpy.Extensions;
using dnlib.DotNet;
using dnSpySample = DnSpy.SampleLibrary;
using Xunit;

namespace DnSpy.Extensions.Tests;

public sealed class CSharpCompletionTests
{
	private readonly CSharpEditorService _service = new();

	private static string CreateTempDir()
	{
		var path = Path.Combine(Path.GetTempPath(), "dnspy-csharp-completion-tests", Guid.NewGuid().ToString("N"));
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

	private static MethodDef FindMethod(TypeDef type, string name)
	{
		return type.Methods.First(m => m.Name?.String == name);
	}

	private sealed record CaretDocument(CSharpSourceDocument Document, int Line, int Column, int Offset);

	private static CaretDocument WithCaret(CSharpSourceDocument template, string marker)
	{
		var idx = template.Text.IndexOf(marker, StringComparison.Ordinal);
		Assert.True(idx >= 0, $"Caret marker '{marker}' was not found.");
		var text = template.Text.Remove(idx, marker.Length);
		var line = 1;
		var lastNewline = -1;
		for (var i = 0; i < idx; i++)
		{
			if (text[i] == '\n')
			{
				line++;
				lastNewline = i;
			}
		}
		var column = idx - lastNewline;
		return new CaretDocument(template with { Text = text }, line, column, idx);
	}

	private async Task<IReadOnlyList<CSharpCompletionItem>> CompleteAsync(
		LoadedAssembly assembly,
		int typeToken,
		CSharpSourceDocument template,
		string marker = "/*caret*/",
		CancellationToken cancellationToken = default)
	{
		var caret = WithCaret(template, marker);
		return await _service.GetCompletionsAsync(
			assembly, typeToken, [caret.Document], caret.Line, caret.Column, cancellationToken);
	}

	private static CSharpSourceDocument CreateTaskBoardProbe(CSharpSourceDocument contextSource, string methodBody)
	{
		const string template = """
			using System;
			using System.Collections.Generic;
			using System.Linq;
			using System.Threading;
			using System.Threading.Tasks;

			namespace DnSpy.SampleLibrary;

			public sealed partial class TaskBoard
			{
				private void CompletionProbe(WorkItem item, int count)
				{
			__METHOD_BODY__
				}
			}
			""";
		var text = template.Replace("__METHOD_BODY__", methodBody, StringComparison.Ordinal);
		return contextSource with { FileName = "main.cs", Text = text };
	}

	[Fact]
	public async Task MemberAccessAfterThis_ReturnsTaskBoardMembersAndMethodSignatures()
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
			var addMembers = _service.CreateAddMembersSource(assembly, typeToken);
			Assert.False(string.IsNullOrWhiteSpace(addMembers.ContextText));

			var template = CreateTaskBoardProbe(addMembers, "\t\t\tthis./*caret*/");
			var caret = WithCaret(template, "/*caret*/");
			var items = await _service.GetCompletionsAsync(assembly, typeToken, [caret.Document], caret.Line, caret.Column);
			Assert.NotEmpty(items);

			var classify = Assert.Single(items, i => i.InsertionText == "Classify");
			Assert.Equal("Method", classify.Kind);
			Assert.StartsWith("Classify(", classify.DisplayText);
			Assert.Contains("value", classify.DisplayText);
			Assert.NotNull(classify.Description);
			Assert.Contains("TaskBoard", classify.Description);

			Assert.Contains(items, i => i.InsertionText == "BuildReportAsync" && i.Kind == "Method");
			Assert.Contains(items, i => i.InsertionText == "ImportAsync" && i.Kind == "Method");
			Assert.Contains(items, i => i.InsertionText == "_repository" && i.Kind == "Field");
			Assert.Contains(items, i => i.InsertionText == "_listeners" && i.Kind == "Field");
			Assert.DoesNotContain(items, i => i.Kind == "Keyword");
			Assert.All(items, i =>
			{
				Assert.Equal(caret.Offset, i.ReplaceStart);
				Assert.Equal(0, i.ReplaceLength);
				Assert.Equal(0, i.CaretOffset);
				Assert.False(string.IsNullOrWhiteSpace(i.DisplayText));
				Assert.False(string.IsNullOrWhiteSpace(i.InsertionText));
				Assert.False(string.IsNullOrWhiteSpace(i.Kind));
			});

			var prefixed = CreateTaskBoardProbe(addMembers, "\t\t\tthis.Cla/*caret*/");
			var prefixedCaret = WithCaret(prefixed, "/*caret*/");
			var prefixedItems = await _service.GetCompletionsAsync(
				assembly, typeToken, [prefixedCaret.Document], prefixedCaret.Line, prefixedCaret.Column);
			Assert.Contains(prefixedItems, i => i.InsertionText == "Classify" && i.Kind == "Method");
			Assert.All(prefixedItems, i => Assert.StartsWith("Cla", i.InsertionText, StringComparison.OrdinalIgnoreCase));
			Assert.All(prefixedItems, i =>
			{
				Assert.Equal(prefixedCaret.Offset - 3, i.ReplaceStart);
				Assert.Equal(3, i.ReplaceLength);
				Assert.Equal(0, i.CaretOffset);
			});
			Assert.DoesNotContain(prefixedItems, i => i.Kind == "Keyword");
		}
		finally
		{
			workspace.Dispose();
			TryDeleteDirectory(dir);
		}
	}

	[Fact]
	public async Task MemberAccessAfterPrivateFieldAndInterfaceReceiver_ResolvesMembers()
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
			var addMembers = _service.CreateAddMembersSource(assembly, typeToken);

			var template = CreateTaskBoardProbe(addMembers, "\t\t\tthis._repository./*caret*/");
			var caret = WithCaret(template, "/*caret*/");
			var items = await _service.GetCompletionsAsync(assembly, typeToken, [caret.Document], caret.Line, caret.Column);
			Assert.NotEmpty(items);

			var addAsync = Assert.Single(items, i => i.InsertionText == "AddAsync");
			Assert.Equal("Method", addAsync.Kind);
			Assert.StartsWith("AddAsync(", addAsync.DisplayText);
			Assert.Contains("WorkItem", addAsync.DisplayText);
			Assert.Contains("CancellationToken", addAsync.DisplayText);
			Assert.Equal(caret.Offset, addAsync.ReplaceStart);
			Assert.Equal(0, addAsync.ReplaceLength);
			Assert.Equal(0, addAsync.CaretOffset);
			Assert.Contains(items, i => i.InsertionText == "GetAllAsync" && i.Kind == "Method");
			Assert.Contains(items, i => i.InsertionText == "FindAsync" && i.Kind == "Method");
			Assert.Contains(items, i => i.InsertionText == "RemoveAsync" && i.Kind == "Method");

			// Case-insensitive prefix matching after '.', with correct replace range.
			var prefixed = CreateTaskBoardProbe(addMembers, "\t\t\t_repository.get/*caret*/");
			var prefixedCaret = WithCaret(prefixed, "/*caret*/");
			var prefixedItems = await _service.GetCompletionsAsync(
				assembly, typeToken, [prefixedCaret.Document], prefixedCaret.Line, prefixedCaret.Column);
			Assert.Contains(prefixedItems, i => i.InsertionText == "GetAllAsync" && i.Kind == "Method");
			Assert.All(prefixedItems, i =>
			{
				Assert.Equal(prefixedCaret.Offset - 3, i.ReplaceStart);
				Assert.Equal(3, i.ReplaceLength);
				Assert.Equal(0, i.CaretOffset);
			});

			// Null-conditional member access.
			var conditional = CreateTaskBoardProbe(addMembers, "\t\t\t_repository?.Add/*caret*/");
			var conditionalCaret = WithCaret(conditional, "/*caret*/");
			var conditionalItems = await _service.GetCompletionsAsync(
				assembly, typeToken, [conditionalCaret.Document], conditionalCaret.Line, conditionalCaret.Column);
			Assert.Contains(conditionalItems, i => i.InsertionText == "AddAsync" && i.Kind == "Method");
			Assert.All(conditionalItems, i =>
			{
				Assert.Equal(conditionalCaret.Offset - 3, i.ReplaceStart);
				Assert.Equal(3, i.ReplaceLength);
			});
		}
		finally
		{
			workspace.Dispose();
			TryDeleteDirectory(dir);
		}
	}

	[Fact]
	public async Task MemberAccess_WorksForLiteralsAndExtensionMethods()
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
			var addMembers = _service.CreateAddMembersSource(assembly, typeToken);

			var literal = CreateTaskBoardProbe(addMembers, "\t\t\t\"hello\".Len/*caret*/");
			var literalCaret = WithCaret(literal, "/*caret*/");
			var literalItems = await _service.GetCompletionsAsync(
				assembly, typeToken, [literalCaret.Document], literalCaret.Line, literalCaret.Column);
			var length = Assert.Single(literalItems, i => i.InsertionText == "Length");
			Assert.Equal("Property", length.Kind);
			Assert.Equal(literalCaret.Offset - 3, length.ReplaceStart);
			Assert.Equal(3, length.ReplaceLength);

			var extension = CreateTaskBoardProbe(addMembers,
				"\t\t\tvar items = new List<WorkItem>();\n\t\t\titems.Gro/*caret*/");
			var extensionCaret = WithCaret(extension, "/*caret*/");
			var extensionItems = await _service.GetCompletionsAsync(
				assembly, typeToken, [extensionCaret.Document], extensionCaret.Line, extensionCaret.Column);
			var groupByPriority = Assert.Single(extensionItems, i => i.InsertionText == "GroupByPriority");
			Assert.Equal("ExtensionMethod", groupByPriority.Kind);
			Assert.StartsWith("GroupByPriority(", groupByPriority.DisplayText);
			Assert.Equal(extensionCaret.Offset - 3, groupByPriority.ReplaceStart);
			Assert.Equal(3, groupByPriority.ReplaceLength);
		}
		finally
		{
			workspace.Dispose();
			TryDeleteDirectory(dir);
		}
	}

	[Fact]
	public async Task GeneralScope_ReturnsLocalsParametersMembersTypesKeywordsAndNamespaces()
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
			var addMembers = _service.CreateAddMembersSource(assembly, typeToken);

			var template = CreateTaskBoardProbe(addMembers,
				"\t\t\tvar total = count + 1;\n\t\t\t/*caret*/");
			var caret = WithCaret(template, "/*caret*/");
			var items = await _service.GetCompletionsAsync(assembly, typeToken, [caret.Document], caret.Line, caret.Column);
			Assert.NotEmpty(items);

			var total = Assert.Single(items, i => i.InsertionText == "total" && i.Kind == "Local");
			Assert.Equal("local variable", total.Description);
			Assert.Contains(items, i => i.InsertionText == "item" && i.Kind == "Parameter");
			Assert.Contains(items, i => i.InsertionText == "count" && i.Kind == "Parameter");
			Assert.Contains(items, i => i.InsertionText == "WorkItem" && i.Kind == "Class");
			Assert.Contains(items, i => i.InsertionText == "System" && i.Kind == "Namespace");
			Assert.Contains(items, i => i.InsertionText == "Priority" && i.Kind == "Enum");
			Assert.Contains(items, i => i.InsertionText == "ITaskRepository" && i.Kind == "Interface");
			Assert.Contains(items, i => i.InsertionText == "_repository" && i.Kind == "Field");
			Assert.Contains(items, i => i.InsertionText == "Classify" && i.Kind == "Method");
			Assert.Contains(items, i => i.InsertionText == "class" && i.Kind == "Keyword");
			Assert.Contains(items, i => i.InsertionText == "return" && i.Kind == "Keyword");
			Assert.All(items, i =>
			{
				Assert.Equal(caret.Offset, i.ReplaceStart);
				Assert.Equal(0, i.ReplaceLength);
				Assert.Equal(0, i.CaretOffset);
			});

			var localPrefixed = CreateTaskBoardProbe(addMembers,
				"\t\t\tvar total = count + 1;\n\t\t\ttot/*caret*/");
			var localCaret = WithCaret(localPrefixed, "/*caret*/");
			var localItems = await _service.GetCompletionsAsync(
				assembly, typeToken, [localCaret.Document], localCaret.Line, localCaret.Column);
			Assert.Contains(localItems, i => i.InsertionText == "total" && i.Kind == "Local");
			Assert.All(localItems, i =>
			{
				Assert.Equal(localCaret.Offset - 3, i.ReplaceStart);
				Assert.Equal(3, i.ReplaceLength);
			});

			var keywordPrefixed = CreateTaskBoardProbe(addMembers, "\t\t\tcla/*caret*/");
			var keywordCaret = WithCaret(keywordPrefixed, "/*caret*/");
			var keywordItems = await _service.GetCompletionsAsync(
				assembly, typeToken, [keywordCaret.Document], keywordCaret.Line, keywordCaret.Column);
			var classKeyword = Assert.Single(keywordItems, i => i.InsertionText == "class");
			Assert.Equal("Keyword", classKeyword.Kind);
			Assert.Equal(keywordCaret.Offset - 3, classKeyword.ReplaceStart);
			Assert.Equal(3, classKeyword.ReplaceLength);
			Assert.Equal(0, classKeyword.CaretOffset);

			// '@' prefix is part of the replaced range.
			var escapedPrefixed = CreateTaskBoardProbe(addMembers, "\t\t\t@cla/*caret*/");
			var escapedCaret = WithCaret(escapedPrefixed, "/*caret*/");
			var escapedItems = await _service.GetCompletionsAsync(
				assembly, typeToken, [escapedCaret.Document], escapedCaret.Line, escapedCaret.Column);
			Assert.Contains(escapedItems, i => i.InsertionText == "class" && i.Kind == "Keyword");
			Assert.All(escapedItems, i =>
			{
				Assert.Equal(escapedCaret.Offset - 4, i.ReplaceStart);
				Assert.Equal(4, i.ReplaceLength);
			});

			var typePrefixed = CreateTaskBoardProbe(addMembers, "\t\t\tWor/*caret*/");
			var typeCaret = WithCaret(typePrefixed, "/*caret*/");
			var typeItems = await _service.GetCompletionsAsync(
				assembly, typeToken, [typeCaret.Document], typeCaret.Line, typeCaret.Column);
			var workItemType = Assert.Single(typeItems, i => i.InsertionText == "WorkItem");
			Assert.Equal("Class", workItemType.Kind);
			Assert.Contains("DnSpy.SampleLibrary.WorkItem", workItemType.Description);
		}
		finally
		{
			workspace.Dispose();
			TryDeleteDirectory(dir);
		}
	}

	[Fact]
	public async Task MemberAccess_NamespaceAndEnumTypeReceiver()
	{
		var dir = CreateTempDir();
		var workspace = new AssemblyWorkspace();
		try
		{
			var dll = CopySampleToTemp(dir);
			workspace.Dispose();
			workspace = LoadWorkspace(dll, out var assembly);

			const string probe = """
				using System;

				namespace DnSpy.SampleLibrary;

				public class CompletionProbe
				{
					private void Probe()
					{
						System.Conso/*caret*/
					}
				}
				""";
			var doc = new CSharpSourceDocument("main.cs", probe);
			var caret = WithCaret(doc, "/*caret*/");
			var namespaceItems = await _service.GetCompletionsAsync(assembly, 0, [caret.Document], caret.Line, caret.Column);
			var console = Assert.Single(namespaceItems, i => i.InsertionText == "Console");
			Assert.Equal("Class", console.Kind);
			Assert.Equal("type System.Console", console.Description);
			Assert.Equal(caret.Offset - 5, console.ReplaceStart);
			Assert.Equal(5, console.ReplaceLength);

			const string enumProbe = """
				namespace DnSpy.SampleLibrary;

				public class CompletionProbe
				{
					private void Probe()
					{
						Priority.Cri/*caret*/
					}
				}
				""";
			var enumDoc = new CSharpSourceDocument("main.cs", enumProbe);
			var enumCaret = WithCaret(enumDoc, "/*caret*/");
			var enumItems = await _service.GetCompletionsAsync(assembly, 0, [enumCaret.Document], enumCaret.Line, enumCaret.Column);
			var critical = Assert.Single(enumItems, i => i.InsertionText == "Critical");
			Assert.Equal("Field", critical.Kind);
			Assert.Contains("Priority", critical.Description);
			Assert.Equal(enumCaret.Offset - 3, critical.ReplaceStart);
			Assert.Equal(3, critical.ReplaceLength);
		}
		finally
		{
			workspace.Dispose();
			TryDeleteDirectory(dir);
		}
	}

	[Fact]
	public async Task ContextDocuments_AddMembersAndEditMethod_ResolvePrivateContextMembers()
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

			// Add Class Members skeleton + hidden context (main.g.cs).
			var addMembers = _service.CreateAddMembersSource(assembly, typeToken);
			Assert.False(string.IsNullOrWhiteSpace(addMembers.ContextText));
			var addProbe = CreateTaskBoardProbe(addMembers, "\t\t\t_repository./*caret*/");
			var addCaret = WithCaret(addProbe, "/*caret*/");
			var addItems = await _service.GetCompletionsAsync(
				assembly, typeToken, [addCaret.Document], addCaret.Line, addCaret.Column);
			Assert.Contains(addItems, i => i.InsertionText == "AddAsync" && i.Kind == "Method");

			var addPrivateProbe = CreateTaskBoardProbe(addMembers, "\t\t\tthis.No/*caret*/");
			var addPrivateCaret = WithCaret(addPrivateProbe, "/*caret*/");
			var addPrivateItems = await _service.GetCompletionsAsync(
				assembly, typeToken, [addPrivateCaret.Document], addPrivateCaret.Line, addPrivateCaret.Column);
			var notify = Assert.Single(addPrivateItems, i => i.InsertionText == "Notify");
			Assert.Equal("Method", notify.Kind);
			Assert.StartsWith("Notify(", notify.DisplayText);

			// Edit Method partial skeleton + hidden context (rest of the type).
			var subscribe = FindMethod(taskBoard, "Subscribe");
			var methodSource = _service.CreateTypeSource(assembly, typeToken, unchecked((int)subscribe.MDToken.Raw));
			Assert.False(string.IsNullOrWhiteSpace(methodSource.ContextText));
			var methodProbe = CreateTaskBoardProbe(methodSource, "\t\t\t_listeners./*caret*/");
			var methodCaret = WithCaret(methodProbe, "/*caret*/");
			var methodItems = await _service.GetCompletionsAsync(
				assembly, typeToken, [methodCaret.Document], methodCaret.Line, methodCaret.Column);
			Assert.Contains(methodItems, i => i.InsertionText == "Add" && i.Kind == "Method");
		}
		finally
		{
			workspace.Dispose();
			TryDeleteDirectory(dir);
		}
	}

	[Fact]
	public async Task InvalidInput_OutOfRangePositions_EmptyDocuments_AndCancellation_AreSafe()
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
			const string validText = """
				namespace DnSpy.SampleLibrary;

				public class CompletionProbe
				{
					private void Probe()
					{
						var value = 1;
						val
					}
				}
				""";
			var doc = new CSharpSourceDocument("main.cs", validText);

			Assert.Empty(await _service.GetCompletionsAsync(assembly, typeToken, [], 1, 1));
			Assert.Empty(await _service.GetCompletionsAsync(assembly, typeToken, null!, 1, 1));
			Assert.Empty(await _service.GetCompletionsAsync(assembly, typeToken, [new CSharpSourceDocument("main.cs", "")], 1, 1));
			Assert.Empty(await _service.GetCompletionsAsync(assembly, typeToken, [new CSharpSourceDocument("main.cs", "   \n\t")], 1, 1));

			// Invalid / incomplete code does not throw.
			var broken = new CSharpSourceDocument("main.cs", "namespace X { public class Broken { void M() { ((( . } }");
			var brokenItems = await _service.GetCompletionsAsync(assembly, typeToken, [broken], 1, 35);
			Assert.NotNull(brokenItems);

			// Out-of-range line/column are clamped safely.
			foreach (var (line, column) in new[] { (0, 0), (-5, -10), (9999, 9999), (4, 9999), (1, int.MaxValue) })
			{
				var items = await _service.GetCompletionsAsync(assembly, typeToken, [doc], line, column);
				Assert.NotNull(items);
				Assert.All(items, i =>
				{
					Assert.False(string.IsNullOrWhiteSpace(i.DisplayText));
					Assert.False(string.IsNullOrWhiteSpace(i.InsertionText));
					Assert.False(string.IsNullOrWhiteSpace(i.Kind));
					Assert.True(i.ReplaceStart >= 0);
					Assert.True(i.ReplaceLength >= 0);
					Assert.InRange(i.ReplaceStart + i.ReplaceLength, 0, validText.Length);
					Assert.Equal(0, i.CaretOffset);
				});
			}

			// Invalid type token returns safely instead of throwing.
			var invalidTokenItems = await _service.GetCompletionsAsync(
				assembly, 0x0200FFFF, [new CSharpSourceDocument("main.cs", "namespace X; public class C { void M() { val } }")], 1, 45);
			Assert.NotNull(invalidTokenItems);

			using var cts = new CancellationTokenSource();
			cts.Cancel();
			await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
				_service.GetCompletionsAsync(assembly, typeToken, [doc], 1, 1, cts.Token));
		}
		finally
		{
			workspace.Dispose();
			TryDeleteDirectory(dir);
		}
	}
}
