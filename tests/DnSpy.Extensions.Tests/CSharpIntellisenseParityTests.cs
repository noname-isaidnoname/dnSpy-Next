using DnSpy.Core;
using DnSpy.Extension.AsmEditor;
using DnSpy.Extensions;
using dnlib.DotNet;
using Xunit;

namespace DnSpy.Extensions.Tests;

public sealed class CSharpIntellisenseParityTests
{
	private readonly CSharpEditorService _service = new();

	private static string CreateTempDir()
	{
		var path = Path.Combine(Path.GetTempPath(), "dnspy-csharp-parity-tests", Guid.NewGuid().ToString("N"));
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
			// best effort
		}
	}

	private static (AssemblyWorkspace Workspace, LoadedAssembly Assembly) LoadSample()
	{
		var workspace = new AssemblyWorkspace();
		var assembly = workspace.LoadAssembly(typeof(DnSpy.SampleLibrary.TaskBoard).Assembly.Location, new AssemblyLoadOptions { LoadSymbols = false });
		return (workspace, assembly);
	}

	private static TypeDef FindType(LoadedAssembly assembly, string name) =>
		assembly.Module.GetTypes().First(t => t.Name?.String == name && t.Namespace?.String == "DnSpy.SampleLibrary");

	private sealed record CaretDocument(CSharpSourceDocument Document, int Line, int Column, int Offset);

	private static CaretDocument WithCaret(CSharpSourceDocument template, string marker = "/*caret*/")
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
	public async Task InstanceMemberCompletion_FiltersStatics_AndExposesBaselineSignaturesAndTags()
	{
		var (workspace, assembly) = LoadSample();
		try
		{
			var taskBoard = FindType(assembly, "TaskBoard");
			var typeToken = unchecked((int)taskBoard.MDToken.Raw);
			var addMembers = _service.CreateAddMembersSource(assembly, typeToken);
			var template = CreateTaskBoardProbe(addMembers, "\t\t\t_repository./*caret*/");
			var caret = WithCaret(template);
			var items = await _service.GetCompletionsAsync(assembly, typeToken, [caret.Document], caret.Line, caret.Column);
			Assert.NotEmpty(items);

			// Baseline returns the 8 instance members of ITaskRepository/object; static Equals and
			// ReferenceEquals must be filtered out.
			Assert.Equal(8, items.Count);
			Assert.DoesNotContain(items, i => i.InsertionText == "ReferenceEquals");
			Assert.Single(items, i => i.InsertionText == "Equals");
			Assert.Contains(items, i => i.InsertionText == "AddAsync" && i.Kind == "Method");
			Assert.Contains(items, i => i.InsertionText == "FindAsync" && i.Kind == "Method");
			Assert.Contains(items, i => i.InsertionText == "GetAllAsync" && i.Kind == "Method");
			Assert.Contains(items, i => i.InsertionText == "RemoveAsync" && i.Kind == "Method");

			var addAsync = items.Single(i => i.InsertionText == "AddAsync");
			Assert.Equal("Method", addAsync.Kind);
			Assert.NotNull(addAsync.Tags);
			Assert.Contains("Method", addAsync.Tags!);
			Assert.Equal("Task", addAsync.ReturnType);
			Assert.NotNull(addAsync.Signature);
			Assert.Contains("(awaitable)", addAsync.Signature);
			Assert.Contains("Task ITaskRepository.AddAsync(", addAsync.Signature);
			Assert.Contains("WorkItem item", addAsync.Signature);
			Assert.Contains("[CancellationToken cancellationToken = default]", addAsync.Signature);
			Assert.NotNull(addAsync.Description);
			Assert.Contains("DnSpy.SampleLibrary.ITaskRepository", addAsync.Description);

			// XML documentation from the target assembly's adjacent .xml file is surfaced.
			var typeProbe = CreateTaskBoardProbe(addMembers, "\t\t\tWor/*caret*/");
			var typeCaret = WithCaret(typeProbe);
			var typeItems = await _service.GetCompletionsAsync(assembly, typeToken, [typeCaret.Document], typeCaret.Line, typeCaret.Column);
			var workItem = Assert.Single(typeItems, i => i.InsertionText == "WorkItem");
			Assert.NotNull(workItem.XmlDocumentation);
			Assert.Contains("Describes a unit of work", workItem.XmlDocumentation);
		}
		finally
		{
			workspace.Dispose();
		}
	}

	[Fact]
	public async Task SignatureHelp_TracksInvocationAndActiveParameter_AndReturnsNullOutsideArguments()
	{
		var (workspace, assembly) = LoadSample();
		try
		{
			var taskBoard = FindType(assembly, "TaskBoard");
			var typeToken = unchecked((int)taskBoard.MDToken.Raw);
			var addMembers = _service.CreateAddMembersSource(assembly, typeToken);

			var firstArg = CreateTaskBoardProbe(addMembers,
				"\t\t\tvar task = _repository.AddAsync(/*caret*/");
			var caret0 = WithCaret(firstArg);
			var help0 = await _service.GetSignatureHelpAsync(assembly, typeToken, [caret0.Document], caret0.Line, caret0.Column);
			Assert.NotNull(help0);
			Assert.NotEmpty(help0!.Signatures);
			Assert.Equal(0, help0.ActiveParameter);
			var addSignature = help0.Signatures.First(s => (s.Name ?? "").Contains("AddAsync") || s.Signature.Contains("AddAsync(", StringComparison.Ordinal));
			Assert.NotNull(addSignature.Parameters);
			Assert.True(addSignature.Parameters!.Count >= 2);
			Assert.Equal("WorkItem", addSignature.Parameters![0].Type);
			Assert.Equal("item", addSignature.Parameters[0].Name);
			Assert.Equal("CancellationToken", addSignature.Parameters[1].Type);
			Assert.Contains("AddAsync(", addSignature.Signature);
			Assert.Equal("Task", addSignature.ReturnType);
			Assert.Contains("ITaskRepository", addSignature.ContainingType);

			var secondArg = CreateTaskBoardProbe(addMembers,
				"\t\t\tvar task = _repository.AddAsync(new WorkItem(0, \"a\", Priority.Low), /*caret*/");
			var caret1 = WithCaret(secondArg);
			var help1 = await _service.GetSignatureHelpAsync(assembly, typeToken, [caret1.Document], caret1.Line, caret1.Column);
			Assert.NotNull(help1);
			Assert.Equal(1, help1!.ActiveParameter);
			Assert.Contains(help1.Signatures, s => s.Signature.Contains("AddAsync(", StringComparison.Ordinal));

			var outside = CreateTaskBoardProbe(addMembers, "\t\t\tvar x = /*caret*/");
			var outsideCaret = WithCaret(outside);
			var noHelp = await _service.GetSignatureHelpAsync(assembly, typeToken, [outsideCaret.Document], outsideCaret.Line, outsideCaret.Column);
			Assert.Null(noHelp);
		}
		finally
		{
			workspace.Dispose();
		}
	}

	[Fact]
	public async Task QuickInfo_ResolvesFieldMethodTypeAndLiteral()
	{
		var (workspace, assembly) = LoadSample();
		try
		{
			var taskBoard = FindType(assembly, "TaskBoard");
			var typeToken = unchecked((int)taskBoard.MDToken.Raw);
			var addMembers = _service.CreateAddMembersSource(assembly, typeToken);

			var field = CreateTaskBoardProbe(addMembers,
				"\t\t\tvar repo = _repository;/*caret*/");
			// Place caret inside _repository (before the marker position).
			var fieldDoc = WithCaret(field);
			var fieldText = fieldDoc.Document.Text;
			int repoIndex = fieldText.IndexOf("_repository", StringComparison.Ordinal);
			var fieldPos = PositionOf(fieldText, repoIndex + 3);
			var fieldInfo = await _service.GetQuickInfoAsync(assembly, typeToken, [fieldDoc.Document], fieldPos.Line, fieldPos.Column);
			Assert.NotNull(fieldInfo);
			Assert.Contains("_repository", fieldInfo!.Text);
			Assert.Contains("ITaskRepository", fieldInfo.Text);
			Assert.Contains("TaskBoard", fieldInfo.Text);
			Assert.Equal("Field", fieldInfo.Kind);

			var method = CreateTaskBoardProbe(addMembers,
				"\t\t\tvar text = Classify(count);/*caret*/");
			var methodDoc = WithCaret(method);
			int classifyIndex = methodDoc.Document.Text.IndexOf("Classify(count)", StringComparison.Ordinal);
			var methodPos = PositionOf(methodDoc.Document.Text, classifyIndex + 2);
			var methodInfo = await _service.GetQuickInfoAsync(assembly, typeToken, [methodDoc.Document], methodPos.Line, methodPos.Column);
			Assert.NotNull(methodInfo);
			Assert.Contains("Classify(", methodInfo!.Text);
			Assert.Contains("string", methodInfo.Text);
			Assert.Equal("Method", methodInfo.Kind);

			var typeProbe = CreateTaskBoardProbe(addMembers,
				"\t\t\tWorkItem item = /*caret*/");
			var typeDoc = WithCaret(typeProbe);
			int typeIndex = typeDoc.Document.Text.IndexOf("WorkItem", StringComparison.Ordinal);
			var typePos = PositionOf(typeDoc.Document.Text, typeIndex + 2);
			var typeInfo = await _service.GetQuickInfoAsync(assembly, typeToken, [typeDoc.Document], typePos.Line, typePos.Column);
			Assert.NotNull(typeInfo);
			Assert.Contains("class DnSpy.SampleLibrary.WorkItem", typeInfo!.Text);
			Assert.Contains("Describes a unit of work", typeInfo.Documentation);

			var literal = CreateTaskBoardProbe(addMembers,
				"\t\t\tint value = 12345;/*caret*/");
			var literalDoc = WithCaret(literal);
			int literalIndex = literalDoc.Document.Text.IndexOf("12345", StringComparison.Ordinal);
			var literalPos = PositionOf(literalDoc.Document.Text, literalIndex + 2);
			var literalInfo = await _service.GetQuickInfoAsync(assembly, typeToken, [literalDoc.Document], literalPos.Line, literalPos.Column);
			Assert.NotNull(literalInfo);
			Assert.Contains("int", literalInfo!.Text);
			Assert.Contains("12345", literalInfo.Text);
		}
		finally
		{
			workspace.Dispose();
		}
	}

	private static (int Line, int Column) PositionOf(string text, int offset)
	{
		offset = Math.Clamp(offset, 0, text.Length);
		int line = 1;
		int lastNewline = -1;
		for (int i = 0; i < offset; i++)
		{
			if (text[i] == '\n')
			{
				line++;
				lastNewline = i;
			}
		}
		return (line, offset - lastNewline);
	}

	[Fact]
	public async Task Completion_SeesExtraDocumentsAndExtraAssemblyReferences()
	{
		var (workspace, assembly) = LoadSample();
		try
		{
			var taskBoard = FindType(assembly, "TaskBoard");
			var typeToken = unchecked((int)taskBoard.MDToken.Raw);
			var addMembers = _service.CreateAddMembersSource(assembly, typeToken);

			var extraDoc = new CSharpSourceDocument(
				"extra.cs",
				"namespace DnSpy.SampleLibrary;\npublic static class ExtraDocType\n{\n\tpublic static void ExtraDocMethod() { }\n}\n");

			var typeProbe = CreateTaskBoardProbe(addMembers, "\t\t\tExtraDoc/*caret*/");
			var typeCaret = WithCaret(typeProbe);
			var typeItems = await _service.GetCompletionsAsync(
				assembly, typeToken, [typeCaret.Document, extraDoc], typeCaret.Line, typeCaret.Column);
			Assert.Contains(typeItems, i => i.InsertionText == "ExtraDocType" && i.Kind == "Class");

			var memberProbe = CreateTaskBoardProbe(addMembers, "\t\t\tExtraDocType.ExtraDoc/*caret*/");
			var memberCaret = WithCaret(memberProbe);
			var memberItems = await _service.GetCompletionsAsync(
				assembly, typeToken, [memberCaret.Document, extraDoc], memberCaret.Line, memberCaret.Column);
			Assert.Contains(memberItems, i => i.InsertionText == "ExtraDocMethod" && i.Kind == "Method");

			// Extra metadata reference: System.Text.Json is not in the sample's reference closure.
			var jsonPath = FindTpaAssembly("System.Text.Json.dll");
			Assert.True(File.Exists(jsonPath), "System.Text.Json.dll should be available in the runtime TPA list.");
			var jsonProbe = CreateTaskBoardProbe(addMembers, "\t\t\tvar json = System.Text.Json.JsonSerializer.Serial/*caret*/");
			var jsonCaret = WithCaret(jsonProbe);
			var withoutRef = await _service.GetCompletionsAsync(
				assembly, typeToken, [jsonCaret.Document], jsonCaret.Line, jsonCaret.Column);
			Assert.DoesNotContain(withoutRef, i => i.InsertionText == "Serialize");

			var options = new CSharpCompileOptions { AdditionalReferencePaths = [jsonPath] };
			var withRef = await _service.GetCompletionsAsync(
				assembly, typeToken, [jsonCaret.Document], jsonCaret.Line, jsonCaret.Column, default, options);
			Assert.Contains(withRef, i => i.InsertionText == "Serialize" && i.Kind == "Method");
		}
		finally
		{
			workspace.Dispose();
		}
	}

	private static string FindTpaAssembly(string fileName)
	{
		if (AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") is string tpa)
		{
			foreach (var path in tpa.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
			{
				if (string.Equals(Path.GetFileName(path), fileName, StringComparison.OrdinalIgnoreCase))
					return path;
			}
		}
		return fileName;
	}

	[Fact]
	public void TokenComments_Setting_ControlsEditCodeSource()
	{
		var (workspace, assembly) = LoadSample();
		try
		{
			var taskBoard = FindType(assembly, "TaskBoard");
			var typeToken = unchecked((int)taskBoard.MDToken.Raw);
			Assert.True(_service.DecompilerPreferences.ShowTokenAndRvaComments);
			var withTokens = _service.CreateTypeSource(assembly, typeToken);
			Assert.Contains($"// Token: 0x{taskBoard.MDToken.Raw:X8} RID: {taskBoard.MDToken.Rid}", withTokens.Text);
			Assert.Contains("RVA: 0x", withTokens.Text);
			Assert.Contains("File Offset: 0x", withTokens.Text);
			var classify = taskBoard.Methods.First(m => m.Name?.String == "Classify");
			Assert.Contains($"// Token: 0x{classify.MDToken.Raw:X8} RID: {classify.MDToken.Rid} RVA: 0x", withTokens.Text);

			var withTokensAdd = _service.CreateAddMembersSource(assembly, typeToken);
			Assert.Contains("// Token: 0x", withTokensAdd.Text);
			Assert.Contains("// Token: 0x", withTokensAdd.ContextText);

			_service.DecompilerPreferences.ShowTokenAndRvaComments = false;
			try
			{
				var withoutTokens = _service.CreateTypeSource(assembly, typeToken);
				Assert.DoesNotContain("// Token: 0x", withoutTokens.Text);
				Assert.DoesNotContain("File Offset: 0x", withoutTokens.Text);
				var focused = _service.CreateTypeSource(assembly, typeToken, unchecked((int)classify.MDToken.Raw));
				Assert.DoesNotContain("// Token: 0x", focused.Text);
				var withoutTokensAdd = _service.CreateAddMembersSource(assembly, typeToken);
				Assert.DoesNotContain("// Token: 0x", withoutTokensAdd.Text);
			}
			finally
			{
				_service.DecompilerPreferences.ShowTokenAndRvaComments = true;
			}
		}
		finally
		{
			workspace.Dispose();
		}
	}
}
