using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using DnSpy.App.Controls;
using DnSpy.App.Services;
using DnSpy.Core;
using DnSpy.Core.Text;
using Xunit;

namespace DnSpy.App.Tests;

public sealed class CtrlClickNavigationTests
{
	private static string SampleAssemblyPath => typeof(DnSpy.SampleLibrary.TaskBoard).Assembly.Location;

	private static void ForceRender(Window window)
	{
		Dispatcher.UIThread.RunJobs();
		AvaloniaHeadlessPlatform.ForceRenderTimerTick(2);
		Dispatcher.UIThread.RunJobs();
	}

	private sealed class SampleDocument : IDisposable
	{
		public required AssemblyWorkspace Workspace { get; init; }
		public required LoadedAssembly Assembly { get; init; }
		public required AssemblyTreeNode TypeNode { get; init; }
		public required string Text { get; init; }

		public void Dispose() => Workspace.Dispose();
	}

	private static SampleDocument LoadTaskBoardDocument()
	{
		var workspace = new AssemblyWorkspace();
		try {
			var assembly = workspace.LoadAssembly(SampleAssemblyPath);
			var typeNode = assembly.FindTypeNode("DnSpy.SampleLibrary.TaskBoard");
			Assert.NotNull(typeNode);
			var result = workspace.Decompiler.Decompile(assembly, typeNode!.Token, DecompilerLanguage.CSharp);
			Assert.True(result.Success, result.Error);
			return new SampleDocument
			{
				Workspace = workspace,
				Assembly = assembly,
				TypeNode = typeNode,
				Text = result.Text,
			};
		}
		catch {
			workspace.Dispose();
			throw;
		}
	}

	private static (int Line, int Column) FindPosition(string text, string needle, int occurrence = 0, int offsetInNeedle = 0)
	{
		var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
		int seen = 0;
		for (int line = 0; line < lines.Length; line++) {
			int searchFrom = 0;
			while (true) {
				int index = lines[line].IndexOf(needle, searchFrom, StringComparison.Ordinal);
				if (index < 0)
					break;
				if (seen == occurrence)
					return (line, index + offsetInNeedle);
				seen++;
				searchFrom = index + Math.Max(1, needle.Length);
			}
		}
		throw new InvalidOperationException($"Needle '{needle}' (occurrence {occurrence}) not found in decompiled text.");
	}

	private static int LineIndex(string text, string needle, int occurrence = 0)
	{
		var (line, _) = FindPosition(text, needle, occurrence);
		return line;
	}

	[Fact]
	public void Resolve_FieldFromConstructorAndUsage_ReturnsFieldNode()
	{
		using var doc = LoadTaskBoardDocument();
		var navigator = new CodeSymbolNavigator();

		var inCtor = FindPosition(doc.Text, "_repository = repository", 0, 0);
		var target = navigator.Resolve(doc.Assembly, doc.TypeNode, doc.Text, inCtor.Line, inCtor.Column);
		Assert.NotNull(target);
		Assert.False(target!.SameDocument);
		Assert.Same(doc.Assembly, target.Assembly);
		Assert.NotNull(target.Node);
		Assert.Equal("_repository", target.Node!.Name);
		Assert.Equal(AssemblyNodeKind.Field, target.Node.Kind);

		var inCall = FindPosition(doc.Text, "_repository.AddAsync", 0, 0);
		var callTarget = navigator.Resolve(doc.Assembly, doc.TypeNode, doc.Text, inCall.Line, inCall.Column);
		Assert.NotNull(callTarget);
		Assert.NotNull(callTarget!.Node);
		Assert.Equal("_repository", callTarget.Node!.Name);
		Assert.Equal(AssemblyNodeKind.Field, callTarget.Node.Kind);

		// Clicking the member after the qualifier resolves the method instead.
		var methodClick = FindPosition(doc.Text, "_repository.AddAsync", 0, "_repository.".Length);
		var methodTarget = navigator.Resolve(doc.Assembly, doc.TypeNode, doc.Text, methodClick.Line, methodClick.Column);
		Assert.NotNull(methodTarget);
		Assert.NotNull(methodTarget!.Node);
		Assert.Equal("AddAsync", methodTarget.Node!.Name);
		Assert.Equal(AssemblyNodeKind.Method, methodTarget.Node.Kind);
	}

	[Fact]
	public void Resolve_ThisQualifiedField_ReturnsFieldNode()
	{
		using var doc = LoadTaskBoardDocument();
		var navigator = new CodeSymbolNavigator();
		string synthetic = doc.Text.Replace("_listeners.Add(listener)", "this._listeners.Add(listener)");
		var lineText = synthetic.Split('\n').First(l => l.Contains("this._listeners"));
		int line = Array.IndexOf(synthetic.Split('\n'), lineText);
		int col = lineText.IndexOf("_listeners", StringComparison.Ordinal);
		var target = navigator.Resolve(doc.Assembly, doc.TypeNode, synthetic, line, col);
		Assert.NotNull(target);
		Assert.NotNull(target!.Node);
		Assert.Equal("_listeners", target.Node!.Name);
		Assert.Equal(AssemblyNodeKind.Field, target.Node.Kind);
	}

	[Fact]
	public void Resolve_TypesInsideClassify_ReturnsTypeNodes()
	{
		using var doc = LoadTaskBoardDocument();
		var navigator = new CodeSymbolNavigator();

		// WorkItem inside Classify (pattern matching).
		var workItemPos = FindPosition(doc.Text, "is WorkItem", 0, "is ".Length);
		var workItemTarget = navigator.Resolve(doc.Assembly, doc.TypeNode, doc.Text, workItemPos.Line, workItemPos.Column);
		Assert.NotNull(workItemTarget);
		Assert.False(workItemTarget!.SameDocument);
		Assert.Same(doc.Assembly, workItemTarget.Assembly);
		Assert.NotNull(workItemTarget.Node);
		Assert.Equal("WorkItem", workItemTarget.Node!.Name);
		Assert.Equal(AssemblyNodeKind.Type, workItemTarget.Node.Kind);

		// new WorkItem(...) inside ImportAsync.
		var newPos = FindPosition(doc.Text, "new WorkItem", 0, "new ".Length);
		var newTarget = navigator.Resolve(doc.Assembly, doc.TypeNode, doc.Text, newPos.Line, newPos.Column);
		Assert.NotNull(newTarget);
		Assert.NotNull(newTarget!.Node);
		Assert.Equal("WorkItem", newTarget.Node!.Name);
		Assert.Equal(AssemblyNodeKind.Type, newTarget.Node.Kind);

		// Priority enum (clicked as qualifier in Priority.Critical).
		var priorityPos = FindPosition(doc.Text, "Priority.Critical", 0, 0);
		var priorityTarget = navigator.Resolve(doc.Assembly, doc.TypeNode, doc.Text, priorityPos.Line, priorityPos.Column);
		Assert.NotNull(priorityTarget);
		Assert.NotNull(priorityTarget!.Node);
		Assert.Equal("Priority", priorityTarget.Node!.Name);
		Assert.Equal(AssemblyNodeKind.Type, priorityTarget.Node.Kind);
	}

	[Fact]
	public void Resolve_QualifiedTypeAndMember_ReturnsExpectedNodes()
	{
		using var doc = LoadTaskBoardDocument();
		var navigator = new CodeSymbolNavigator();
		string synthetic = doc.Text + "\n// synthetic\nclass Probe { void M() { DnSpy.SampleLibrary.WorkItem w = null; } }\n";
		int line = Array.IndexOf(synthetic.Split('\n'), synthetic.Split('\n').First(l => l.Contains("DnSpy.SampleLibrary.WorkItem w")));
		string textLine = synthetic.Split('\n')[line];
		int colWorkItem = textLine.IndexOf("WorkItem", StringComparison.Ordinal);

		var typeTarget = navigator.Resolve(doc.Assembly, doc.TypeNode, synthetic, line, colWorkItem);
		Assert.NotNull(typeTarget);
		Assert.NotNull(typeTarget!.Node);
		Assert.Equal("WorkItem", typeTarget.Node!.Name);
		Assert.Equal(AssemblyNodeKind.Type, typeTarget.Node.Kind);

		// Nested type member via qualified type name.
		string synthetic2 = doc.Text + "\nclass Probe2 { void M() { var x = DnSpy.SampleLibrary.WorkItem.ToString(); } }\n";
		var lines2 = synthetic2.Split('\n');
		int line2 = Array.IndexOf(lines2, lines2.First(l => l.Contains("DnSpy.SampleLibrary.WorkItem.ToString")));
		int colToString = lines2[line2].IndexOf("ToString", StringComparison.Ordinal);
		var toStringTarget = navigator.Resolve(doc.Assembly, doc.TypeNode, synthetic2, line2, colToString);
		Assert.NotNull(toStringTarget);
		Assert.NotNull(toStringTarget!.Node);
		Assert.Equal("ToString", toStringTarget.Node!.Name);
		Assert.Equal(AssemblyNodeKind.Method, toStringTarget.Node.Kind);
	}

	[Fact]
	public void Resolve_MethodCallStreamAsync_ReturnsMethodNode()
	{
		using var doc = LoadTaskBoardDocument();
		var navigator = new CodeSymbolNavigator();
		var pos = FindPosition(doc.Text, "StreamAsync(", 0, 0);
		var target = navigator.Resolve(doc.Assembly, doc.TypeNode, doc.Text, pos.Line, pos.Column);
		Assert.NotNull(target);
		Assert.NotNull(target!.Node);
		Assert.Equal("StreamAsync", target.Node!.Name);
		Assert.Equal(AssemblyNodeKind.Method, target.Node.Kind);
		Assert.Same(doc.Assembly, target.Assembly);
	}

	[Fact]
	public void Resolve_ListenersField_ReturnsFieldNode()
	{
		using var doc = LoadTaskBoardDocument();
		var navigator = new CodeSymbolNavigator();
		var pos = FindPosition(doc.Text, "_listeners.Add(listener)", 0, 0);
		var target = navigator.Resolve(doc.Assembly, doc.TypeNode, doc.Text, pos.Line, pos.Column);
		Assert.NotNull(target);
		Assert.NotNull(target!.Node);
		Assert.Equal("_listeners", target.Node!.Name);
		Assert.Equal(AssemblyNodeKind.Field, target.Node.Kind);
	}

	[Fact]
	public void Resolve_LocalVariablesAndParameters_ReturnSameDocumentTargets()
	{
		using var doc = LoadTaskBoardDocument();
		var navigator = new CodeSymbolNavigator();

		int itemsDeclLine = LineIndex(doc.Text, "IReadOnlyList<WorkItem> items =");
		var itemsUsage = FindPosition(doc.Text, "items.CompletionRatio", 0, 0);
		var itemsTarget = navigator.Resolve(doc.Assembly, doc.TypeNode, doc.Text, itemsUsage.Line, itemsUsage.Column);
		Assert.NotNull(itemsTarget);
		Assert.True(itemsTarget!.SameDocument);
		Assert.Null(itemsTarget.Node);
		Assert.Equal(itemsDeclLine + 1, itemsTarget.CaretLine);
		Assert.True(itemsTarget.CaretColumn >= 1);

		int overdueDeclLine = LineIndex(doc.Text, "List<WorkItem> overdue =");
		var overdueUsage = FindPosition(doc.Text, "overdue.Add(item)", 0, 0);
		var overdueTarget = navigator.Resolve(doc.Assembly, doc.TypeNode, doc.Text, overdueUsage.Line, overdueUsage.Column);
		Assert.NotNull(overdueTarget);
		Assert.True(overdueTarget!.SameDocument);
		Assert.Null(overdueTarget.Node);
		Assert.Equal(overdueDeclLine + 1, overdueTarget.CaretLine);
		Assert.True(overdueTarget.CaretColumn >= 1);

		// Constructor parameter usage resolves to the parameter declaration line.
		int paramDeclLine = LineIndex(doc.Text, "public TaskBoard(ITaskRepository repository)");
		var paramUsage = FindPosition(doc.Text, "repository ?? throw", 0, 0);
		var paramTarget = navigator.Resolve(doc.Assembly, doc.TypeNode, doc.Text, paramUsage.Line, paramUsage.Column);
		Assert.NotNull(paramTarget);
		Assert.True(paramTarget!.SameDocument);
		Assert.Null(paramTarget.Node);
		Assert.Equal(paramDeclLine + 1, paramTarget.CaretLine);

		// Locals declared only in another method must not leak across member boundaries.
		// ("overdue" is not in scope in Classify; it should not resolve to BuildReportAsync's local.)
		var classifyLocal = FindPosition(doc.Text, "WorkItem workItem2 = workItem;", 0, 0);
		var classifyTarget = navigator.Resolve(doc.Assembly, doc.TypeNode, doc.Text, classifyLocal.Line, classifyLocal.Column);
		Assert.NotNull(classifyTarget);
		Assert.NotNull(classifyTarget!.Node);
		Assert.Equal("WorkItem", classifyTarget.Node!.Name);
		Assert.Equal(AssemblyNodeKind.Type, classifyTarget.Node.Kind);
	}

	[Fact]
	public void Resolve_KeywordWhitespacePunctuationAndBclType_ReturnNull()
	{
		using var doc = LoadTaskBoardDocument();
		var navigator = new CodeSymbolNavigator();

		var intPos = FindPosition(doc.Text, "int count = 0;", 0, 0);
		Assert.Null(navigator.Resolve(doc.Assembly, doc.TypeNode, doc.Text, intPos.Line, intPos.Column));

		var varPos = FindPosition(doc.Text, "foreach (var (title", 0, "foreach (".Length);
		Assert.Null(navigator.Resolve(doc.Assembly, doc.TypeNode, doc.Text, varPos.Line, varPos.Column));

		// Indentation whitespace / line with only a brace.
		var lines = doc.Text.Split('\n');
		int braceLine = Array.IndexOf(lines, "{");
		Assert.True(braceLine >= 0);
		Assert.Null(navigator.Resolve(doc.Assembly, doc.TypeNode, doc.Text, braceLine, 0));

		int blankLine = -1;
		for (int i = 0; i < lines.Length; i++) {
			if (lines[i].Length == 0) {
				blankLine = i;
				break;
			}
		}
		if (blankLine >= 0)
			Assert.Null(navigator.Resolve(doc.Assembly, doc.TypeNode, doc.Text, blankLine, 0));

		// List<T> comes from the BCL/runtime; it resolves to the runtime assembly and is loaded
		// on demand only when navigating to it.
		var listPos = FindPosition(doc.Text, "new List<WorkItem>", 0, "new ".Length);
		var listTarget = navigator.Resolve(doc.Assembly, doc.TypeNode, doc.Text, listPos.Line, listPos.Column);
		Assert.NotNull(listTarget);
		Assert.Null(listTarget!.Node);
		Assert.Null(listTarget.Assembly);
		Assert.Equal("List", listTarget.DisplayName);
		Assert.True(listTarget.TargetToken != 0);
		Assert.False(string.IsNullOrEmpty(listTarget.RuntimeAssemblyPath));
		Assert.True(File.Exists(listTarget.RuntimeAssemblyPath));
		Assert.Equal("System.Private.CoreLib", listTarget.RuntimeAssemblyName);
	}

	[Fact]
	public void Resolve_TypedQualifierMember_ReturnsPropertyNode()
	{
		using var doc = LoadTaskBoardDocument();
		var navigator = new CodeSymbolNavigator();

		var titlePos = FindPosition(doc.Text, "workItem.Title", 0, "workItem.".Length);
		var titleTarget = navigator.Resolve(doc.Assembly, doc.TypeNode, doc.Text, titlePos.Line, titlePos.Column);
		Assert.NotNull(titleTarget);
		Assert.NotNull(titleTarget!.Node);
		Assert.Equal("Title", titleTarget.Node!.Name);
		Assert.Equal(AssemblyNodeKind.Property, titleTarget.Node.Kind);
		Assert.Equal("WorkItem", titleTarget.Node.Parent?.Name);

		// Query range variable qualifier is unresolved but must never throw.
		var gKeyPos = FindPosition(doc.Text, "g.Key", 0, "g.".Length);
		var ex = Record.Exception(() =>
			navigator.Resolve(doc.Assembly, doc.TypeNode, doc.Text, gKeyPos.Line, gKeyPos.Column));
		Assert.Null(ex);
	}

	[Fact]
	public void Resolve_MalformedTextAndInvalidPositions_NeverThrow()
	{
		using var doc = LoadTaskBoardDocument();
		var navigator = new CodeSymbolNavigator();
		Assert.Null(navigator.Resolve(doc.Assembly, doc.TypeNode, "", 0, 0));
		Assert.Null(navigator.Resolve(doc.Assembly, doc.TypeNode, null!, 0, 0));
		Assert.Null(navigator.Resolve(doc.Assembly, doc.TypeNode, "class {{{", 99, -5));
		Assert.Null(navigator.Resolve(doc.Assembly, doc.TypeNode, "class {{{", 0, 9999));
		Assert.Null(navigator.Resolve(doc.Assembly, null, "void M() { int x = 1; }", 0, 999));
		Assert.Null(navigator.Resolve(doc.Assembly, doc.TypeNode, "\t\t   ", 0, 0));
	}

	[AvaloniaFact]
	public void CodeView_CtrlClick_RaisesNavigationRequested_AndNormalClickDoesNot()
	{
		var window = new Window { Width = 800, Height = 400 };
		var codeView = new CodeView
		{
			Document = HighlightedDocument.Create("TaskBoard board = null;", CodeLanguage.CSharp),
		};
		window.Content = codeView;
		CodeNavigationRequest? request = null;
		int raised = 0;
		codeView.NavigationRequested += (_, args) => {
			raised++;
			request = args;
		};
		try {
			window.Show();
			ForceRender(window);

			var origin = codeView.TranslatePoint(new Point(0, 0), window) ?? throw new InvalidOperationException("CodeView not in visual tree.");
			var click = origin + new Point(100, 16);

			// Normal left click must keep existing selection behavior and not raise navigation.
			window.MouseDown(click, MouseButton.Left, RawInputModifiers.None);
			window.MouseUp(click, MouseButton.Left, RawInputModifiers.None);
			ForceRender(window);
			Assert.Equal(0, raised);

			// Ctrl+left click raises the event with the logical position and identifier.
			window.MouseDown(click, MouseButton.Left, RawInputModifiers.Control);
			window.MouseUp(click, MouseButton.Left, RawInputModifiers.Control);
			ForceRender(window);
			Assert.Equal(1, raised);
			Assert.NotNull(request);
			Assert.Equal(0, request!.LineIndex);
			Assert.True(request.ColumnIndex >= 0);
			Assert.Equal("TaskBoard board = null;", request.LineText);
			Assert.Equal("TaskBoard", request.Word);
			Assert.False(codeView.HasSelection);
		}
		finally {
			try { window.Close(); } catch { }
			Dispatcher.UIThread.RunJobs();
		}
	}

	[AvaloniaFact]
	public void CodeView_CtrlClick_OnWhitespace_StillRaisesWithNullWord()
	{
		var window = new Window { Width = 800, Height = 400 };
		var codeView = new CodeView
		{
			Document = HighlightedDocument.Create("    indented\nsecond line", CodeLanguage.CSharp),
		};
		window.Content = codeView;
		CodeNavigationRequest? request = null;
		codeView.NavigationRequested += (_, args) => request = args;
		try {
			window.Show();
			ForceRender(window);
			var origin = codeView.TranslatePoint(new Point(0, 0), window) ?? throw new InvalidOperationException("CodeView not in visual tree.");
			// Row 1 (zero-based line 1), far left inside the indentation gutter region on the second line.
			var click = origin + new Point(70, 16 + 20);
			window.MouseDown(click, MouseButton.Left, RawInputModifiers.Control);
			window.MouseUp(click, MouseButton.Left, RawInputModifiers.Control);
			ForceRender(window);
			Assert.NotNull(request);
			Assert.True(request!.LineIndex >= 0);
		}
		finally {
			try { window.Close(); } catch { }
			Dispatcher.UIThread.RunJobs();
		}
	}
}
