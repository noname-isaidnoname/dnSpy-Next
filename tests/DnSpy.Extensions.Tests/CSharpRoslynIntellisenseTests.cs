using DnSpy.Core;
using DnSpy.Extension.AsmEditor;
using DnSpy.Extensions;
using dnlib.DotNet;
using Xunit;
using SampleTaskBoard = DnSpy.SampleLibrary.TaskBoard;

namespace DnSpy.Extensions.Tests;

public sealed class CSharpRoslynIntellisenseTests
{
	private readonly CSharpEditorService _service = new();

	private static (AssemblyWorkspace Workspace, LoadedAssembly Assembly, TypeDef Type) LoadSample()
	{
		var workspace = new AssemblyWorkspace();
		var assembly = workspace.LoadAssembly(typeof(SampleTaskBoard).Assembly.Location, new AssemblyLoadOptions { LoadSymbols = false });
		var type = assembly.Module.GetTypes().First(t => t.Name?.String == "TaskBoard" && t.Namespace?.String == "DnSpy.SampleLibrary");
		return (workspace, assembly, type);
	}

	private static (CSharpSourceDocument Document, int Line, int Column) WithCaret(string text, string marker = "/*caret*/")
	{
		int idx = text.IndexOf(marker, StringComparison.Ordinal);
		Assert.True(idx >= 0);
		text = text.Remove(idx, marker.Length);
		int line = 1, col = 1;
		for (int i = 0; i < idx; i++)
		{
			if (text[i] == '\n') { line++; col = 1; }
			else col++;
		}
		return (new CSharpSourceDocument("main.cs", text), line, col);
	}

	private static string Prefix(CSharpSourceDocument context, string body)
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
				private void Probe(WorkItem item, int count)
				{
			__BODY__
				}
			}
			""";
		return context.Text.Length > 0 && context.Text.Contains("namespace", StringComparison.Ordinal)
			? context.Text.Replace("private void Notify(", "private void Probe(WorkItem item, int count)\n\t{\n__BODY__\n\t}\n\n\tprivate void Notify(")
			: template.Replace("__BODY__", body);
	}

	private async Task<IReadOnlyList<CSharpCompletionItem>> CompleteAsync(
		LoadedAssembly assembly, int typeToken, CSharpSourceDocument context, string methodBody)
	{
		var text = """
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
			__BODY__
				}
			}
			""".Replace("__BODY__", methodBody);
		var caret = WithCaret(text);
		var doc = context with { FileName = "main.cs", Text = caret.Document.Text };
		return await _service.GetCompletionsAsync(assembly, typeToken, [doc], caret.Line, caret.Column);
	}

	[Fact]
	public async Task OverrideCompletion_ProvidesOverrideTemplateWithBody()
	{
		var (ws, assembly, _) = LoadSample();
		try
		{
			const string text = """
				using System;
				public class OverrideProbe : object
				{
					override /*caret*/
				}
				""";
			var caret = WithCaret(text);
			var items = await _service.GetCompletionsAsync(assembly, 0, [caret.Document], caret.Line, caret.Column);
			Assert.True(items.Any(i => i.InsertionText.Contains("override", StringComparison.Ordinal) &&
				i.InsertionText.Contains("ToString", StringComparison.Ordinal) &&
				(i.InsertionText.Contains('{') || i.InsertionText.Contains('\n'))),
				"ITEMS:\n" + string.Join("\n", items.Take(60).Select(i => $"{i.Kind}|{i.DisplayText}|{i.InsertionText.Replace("\n", "\\n")}")));
		}
		finally { ws.Dispose(); }
	}

	[Fact]
	public async Task ObjectInitializerAndNamedArgumentCompletion_ExposeContextItems()
	{
		var (ws, assembly, type) = LoadSample();
		try
		{
			int token = unchecked((int)type.MDToken.Raw);
			var context = _service.CreateAddMembersSource(assembly, token);

			var initializer = await CompleteAsync(assembly, token, context, "\t\t\tvar wi = new WorkItem { /*caret*/ };");
			Assert.True(initializer.Any(i => (i.InsertionText == "Title" || i.DisplayText.StartsWith("Title", StringComparison.Ordinal)) &&
				i.Kind is "Property" or "Field"),
				"INIT ITEMS:\n" + string.Join("\n", initializer.Take(80).Select(i => $"{i.Kind}|{i.DisplayText}|{i.InsertionText}")));
			Assert.Contains(initializer, i => (i.InsertionText == "Priority" || i.DisplayText.StartsWith("Priority", StringComparison.Ordinal)));

			var named = await CompleteAsync(assembly, token, context, "\t\t\t_repository.AddAsync(cancellationToken: /*caret*/);");
			Assert.Contains(named, i => i.DisplayText.Contains("ct", StringComparison.Ordinal) ||
				i.InsertionText.Contains("ct", StringComparison.Ordinal) ||
				i.Description != null && i.Description.Contains("ct", StringComparison.Ordinal));
		}
		finally { ws.Dispose(); }
	}

	[Fact]
	public async Task PreprocessorAndDirectiveCompletion_DoNotCrashAndExposeContextItems()
	{
		var (ws, assembly, type) = LoadSample();
		try
		{
			int token = unchecked((int)type.MDToken.Raw);
			var context = _service.CreateAddMembersSource(assembly, token);
			var directive = await CompleteAsync(assembly, token, context, "#if /*caret*/");
			Assert.NotNull(directive);
			var usingProbe = await CompleteAsync(assembly, token, context, "\t\t\tusing System.Collec/*caret*/");
			Assert.Contains(usingProbe, i => i.InsertionText.Contains("Collections", StringComparison.Ordinal));
			var snippetProbe = await CompleteAsync(assembly, token, context, "\t\t\tfor/*caret*/");
			Assert.Contains(snippetProbe, i => i.Kind == "Snippet" && i.InsertionText.Contains("for (int", StringComparison.Ordinal));
		}
		finally { ws.Dispose(); }
	}

	[Fact]
	public async Task SignatureHelp_IndexerImplicitCreationGenericArgsAttributesAndNamedArguments()
	{
		var (ws, assembly, type) = LoadSample();
		try
		{
			int token = unchecked((int)type.MDToken.Raw);
			var context = _service.CreateAddMembersSource(assembly, token);

			// Bracketed indexer argument list.
			var indexer = await CompleteSignatureAsync(assembly, token, context,
				"\t\t\tvar list = new List<WorkItem>();\n\t\t\tvar first = list[/*caret*/];");
			Assert.NotNull(indexer);
			Assert.Contains(indexer!.Signatures, s => s.Signature.Contains("this[", StringComparison.Ordinal) || s.Signature.Contains("List", StringComparison.Ordinal));
			Assert.Equal(0, indexer.ActiveParameter);

			// Implicit object creation new(...).
			var implicitNew = await CompleteSignatureAsync(assembly, token, context,
				"\t\t\tList<WorkItem> implicitList = new(/*caret*/);");
			Assert.NotNull(implicitNew);
			Assert.NotEmpty(implicitNew!.Signatures);

			// Generic type argument list new Dictionary<string, ...>.
			var generic = await CompleteSignatureAsync(assembly, token, context,
				"\t\t\tvar map = new Dictionary<string, /*caret*/");
			Assert.NotNull(generic);
			Assert.NotEmpty(generic!.Signatures);
			Assert.Contains(generic.Signatures, s => s.Parameters is { Count: >= 2 });
			Assert.Equal(1, generic.ActiveParameter);

			// Attribute argument list.
			var attribute = await CompleteSignatureAsync(assembly, token, context,
				"\t\t\t[Obsolete(/*caret*/]");
			Assert.NotNull(attribute);
			Assert.NotEmpty(attribute!.Signatures);

			// Named argument selects the matching parameter for the active overload.
			var named = await CompleteSignatureAsync(assembly, token, context,
				"\t\t\t_repository.AddAsync(cancellationToken: /*caret*/);");
			Assert.NotNull(named);
			var best = named!.Signatures[named.ActiveSignature];
			Assert.Contains("AddAsync(", best.Signature);
			Assert.Equal(1, named.ActiveParameter);
			Assert.Equal("cancellationToken", best.Parameters![named.ActiveParameter].Name);
		}
		finally { ws.Dispose(); }
	}

	private async Task<CSharpSignatureHelp?> CompleteSignatureAsync(
		LoadedAssembly assembly, int typeToken, CSharpSourceDocument context, string methodBody)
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
			__BODY__
				}
			}
			""";
		var text = template.Replace("__BODY__", methodBody);
		var caret = WithCaret(text);
		var doc = context with { FileName = "main.cs", Text = caret.Document.Text };
		return await _service.GetSignatureHelpAsync(assembly, typeToken, [doc], caret.Line, caret.Column);
	}

	[Fact]
	public async Task QuickInfo_KeywordBraceVarAndConstVariants()
	{
		var (ws, assembly, type) = LoadSample();
		try
		{
			int token = unchecked((int)type.MDToken.Raw);
			var context = _service.CreateAddMembersSource(assembly, token);

			async Task<CSharpQuickInfo?> AtAsync(string body, string needle, int offset)
			{
				const string template = """
					using System;
					using System.Collections.Generic;

					namespace DnSpy.SampleLibrary;

					public sealed partial class TaskBoard
					{
						private void Probe()
						{
					__BODY__
						}
					}
					""";
				var text = template.Replace("__BODY__", body);
				int idx = text.IndexOf(needle, StringComparison.Ordinal);
				Assert.True(idx >= 0);
				idx += offset;
				int line = 1, col = 1;
				for (int i = 0; i < idx; i++)
				{
					if (text[i] == '\n') { line++; col = 1; }
					else col++;
				}
				var doc = context with { FileName = "main.cs", Text = text };
				return await _service.GetQuickInfoAsync(assembly, token, [doc], line, col);
			}

			var keyword = await AtAsync("\t\t\tint value = 1;", "int value", 1);
			Assert.True(keyword is not null, "keyword is null");
			Assert.True(keyword!.Kind == "Keyword", $"keyword kind={keyword.Kind} text={keyword.Text} doc={keyword.Documentation}");
			Assert.True((keyword.Documentation ?? keyword.Text).Contains("32-bit", StringComparison.Ordinal), $"keyword doc={keyword.Documentation} text={keyword.Text} kind={keyword.Kind}");

			var constLocal = await AtAsync("\t\t\tconst int limit = 5;", "limit", 2);
			Assert.NotNull(constLocal);
			Assert.Contains("limit", constLocal!.Text);

			var varInfo = await AtAsync("\t\t\tvar inferred = 42;", "var inferred", 1);
			Assert.NotNull(varInfo);
			Assert.True((varInfo!.Parts?.Count ?? 0) >= 2 || varInfo.Text.Contains("inferred", StringComparison.Ordinal));

			var brace = await AtAsync("\t\t\tif (true)\n\t\t\t{\n\t\t\t}", "{\n\t\t\t}", 0);
			Assert.NotNull(brace);
			Assert.Equal("Brace", brace!.Kind);
			Assert.Contains("if", brace.Text);

			var localFunction = await AtAsync("\t\t\tint Local(int x) => x + 1;\n\t\t\tvar y = Local(2);", "Local(int", 1);
			Assert.NotNull(localFunction);
			Assert.Contains("Local", localFunction!.Text);
		}
		finally { ws.Dispose(); }
	}
}
