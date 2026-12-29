using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using dnlib.DotNet;
using dnlib.DotNet.MD;
using DnSpy.App.Controls;
using DnSpy.App.Services;
using DnSpy.App.ViewModels;
using DnSpy.App.Views;
using DnSpy.Core;
using DnSpy.Core.Text;
using Xunit;

namespace DnSpy.App.Tests;

public sealed class ViewerParityP0Tests
{
	private static string SampleAssemblyPath => typeof(DnSpy.SampleLibrary.TaskBoard).Assembly.Location;
	private static string ArtifactDirectory => Path.Combine(Path.GetTempPath(), "dnspy-next-headless-tests");

	private static void ForceRender(Window window)
	{
		Dispatcher.UIThread.RunJobs();
		AvaloniaHeadlessPlatform.ForceRenderTimerTick(2);
		Dispatcher.UIThread.RunJobs();
	}

	private static byte[] CapturePng(Window window, string name)
	{
		ForceRender(window);
		var frame = window.CaptureRenderedFrame();
		Assert.NotNull(frame);
		Directory.CreateDirectory(ArtifactDirectory);
		var path = Path.Combine(ArtifactDirectory, name + ".png");
		frame!.Save(path, PngBitmapEncoderOptions.Default);
		return File.ReadAllBytes(path);
	}

	private sealed class TestSession : IDisposable
	{
		public string ProfileDirectory { get; }
		public SettingsService Settings { get; }
		public HeadlessDialogService Dialogs { get; }
		public MainWindowViewModel Vm { get; }
		public MainWindow Window { get; }

		public TestSession(double width = 1360, double height = 860)
		{
			CodeDocumentViewModel.ResetSharedSearchState();
			ProfileDirectory = Path.Combine(Path.GetTempPath(), "dnspy-next-viewer-p0-" + Guid.NewGuid().ToString("N"));
			Settings = new SettingsService(ProfileDirectory);
			Dialogs = new HeadlessDialogService();
			Vm = new MainWindowViewModel(Settings, Dialogs);
			Vm.ApplyTheme(ThemeKind.Dark);
			Window = new MainWindow { DataContext = Vm, Width = width, Height = height };
			Window.Show();
			Dispatcher.UIThread.RunJobs();
		}

		public async Task<CodeDocumentViewModel> OpenTaskBoardAsync()
		{
			Assert.True(await Vm.OpenAssemblyAsync(SampleAssemblyPath, showErrors: false));
			var assembly = Vm.Workspace.Assemblies.Single();
			var type = assembly.FindTypeNode("DnSpy.SampleLibrary.TaskBoard")!;
			var doc = await Vm.OpenEntityAsync(assembly, type, DecompilerLanguage.CSharp);
			Assert.NotNull(doc);
			ForceRender(Window);
			return doc!;
		}

		public CodeView GetCodeView() => Window.GetVisualDescendants().OfType<CodeView>().First();
		public CodeDocumentView GetDocumentView() => Window.GetVisualDescendants().OfType<CodeDocumentView>().First();

		public void Dispose()
		{
			try { Window.Close(); } catch { }
			Dispatcher.UIThread.RunJobs();
			try { if (Directory.Exists(ProfileDirectory)) Directory.Delete(ProfileDirectory, recursive: true); } catch { }
		}
	}

	private static CodeDocumentViewModel CreateSyntheticDocument(string text, LoadedAssembly assembly, AssemblyTreeNode node, string title = "synthetic.cs")
	{
		CodeDocumentViewModel.ResetSharedSearchState();
		var highlighted = HighlightedDocument.Create(text, CodeLanguage.CSharp);
		return new CodeDocumentViewModel(
			assembly,
			node,
			node.Token,
			CodeDocumentKind.CSharp,
			title,
			"Class",
			highlighted,
			TimeSpan.Zero);
	}

	private static (int Line, int Column) FindPosition(string text, string needle, int offsetInNeedle = 0, int occurrence = 0)
	{
		var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
		int seen = 0;
		for (int line = 0; line < lines.Length; line++) {
			int search = 0;
			while (true) {
				int index = lines[line].IndexOf(needle, search, StringComparison.Ordinal);
				if (index < 0)
					break;
				if (seen == occurrence)
					return (line, index + offsetInNeedle);
				seen++;
				search = index + Math.Max(1, needle.Length);
			}
		}
		throw new InvalidOperationException($"Needle '{needle}' (occurrence {occurrence}) not found.");
	}

	// ---------------------------------------------------------------------
	// Word wrap
	// ---------------------------------------------------------------------

	[AvaloniaFact]
	public async Task WordWrap_DefaultOn_WrapsLongLines_RendersAndTogglesOff()
	{
		using var session = new TestSession(width: 960, height: 700);
		var doc = await session.OpenTaskBoardAsync();
		var view = session.GetCodeView();
		var documentView = session.GetDocumentView();

		Assert.True(view.WordWrap);
		Assert.True(doc.WordWrap);
		Assert.True(documentView.WordWrap);
		// Isolate wrap row counts from the baseline line-compression defaults.
		view.CompressBlankLines = false;
		view.CompressLinesWithoutAlphanumeric = false;
		ForceRender(session.Window);

		int longestLine = -1;
		int longestLength = 0;
		for (int i = 0; i < doc.Highlighted.Lines.Count; i++) {
			int len = doc.Highlighted.Lines[i].Length;
			if (len > longestLength) {
				longestLength = len;
				longestLine = i;
			}
		}
		Assert.True(longestLength > 100);
		Assert.True(view.GetVisualRowCountForLine(longestLine) > 1,
			"Expected the longest logical line to wrap into multiple visual rows.");
		Assert.True(view.VisualRowCount > doc.LineCount);

		var onFrame = CapturePng(session.Window, "viewer-p0-wordwrap-on");

		// Two-way binding: DocumentViewModel.WordWrap toggles CodeView and collapses rows back.
		doc.WordWrap = false;
		ForceRender(session.Window);
		Assert.False(view.WordWrap);
		Assert.Equal(doc.LineCount, view.VisualRowCount);
		Assert.Equal(1, view.GetVisualRowCountForLine(longestLine));
		var offFrame = CapturePng(session.Window, "viewer-p0-wordwrap-off");
		Assert.False(onFrame.AsSpan().SequenceEqual(offFrame));

		// Toggling from the view (View menu / shortcut path) propagates back to the document view model.
		documentView.ToggleWordWrap();
		ForceRender(session.Window);
		Assert.True(view.WordWrap);
		Assert.True(doc.WordWrap);
		Assert.True(view.GetVisualRowCountForLine(longestLine) > 1);
	}

	[AvaloniaFact]
	public void WordWrap_HitTestingSelectionAndCaretMovementAcrossWrappedRows()
	{
		CodeDocumentViewModel.ResetSharedSearchState();
		const string line = "var alpha = 1; var beta = 2; var gamma = 3; var delta = 4; var epsilon = 5; var zeta = 6; var eta = 7;";
		var window = new Window { Width = 360, Height = 320 };
		var view = new CodeView
		{
			Document = HighlightedDocument.Create(line, CodeLanguage.CSharp),
			FontSize = 13.5,
		};
		window.Content = view;
		try
		{
			window.Show();
			ForceRender(window);
			Assert.True(view.WordWrap);
			int rowCount = view.GetVisualRowCountForLine(0);
			Assert.True(rowCount >= 3, $"Expected at least 3 wrapped rows, got {rowCount}.");
			int zetaCol = line.IndexOf("zeta", StringComparison.Ordinal);
			Assert.True(view.GetVisualRowIndex(0, zetaCol) >= 1);

			var origin = view.TranslatePoint(new Point(0, 0), window) ?? throw new InvalidOperationException("CodeView not in window.");
			var zetaPoint = view.GetPointForPosition(0, zetaCol) + new Point(2, 0);
			window.MouseDown(origin + zetaPoint, MouseButton.Left, RawInputModifiers.None);
			window.MouseUp(origin + zetaPoint, MouseButton.Left, RawInputModifiers.None);
			ForceRender(window);
			Assert.Equal(1, view.CaretLine);
			Assert.Equal(zetaCol + 1, view.CaretColumn);

			// Drag selection starting on the first wrapped row and ending on a later wrapped row.
			int alphaCol = line.IndexOf("alpha", StringComparison.Ordinal);
			int deltaCol = line.IndexOf("delta", StringComparison.Ordinal);
			int epsilonCol = line.IndexOf("epsilon", StringComparison.Ordinal);
			Assert.True(view.GetVisualRowIndex(0, deltaCol) > view.GetVisualRowIndex(0, alphaCol));
			var start = origin + view.GetPointForPosition(0, alphaCol);
			var mid = origin + view.GetPointForPosition(0, deltaCol);
			var end = origin + view.GetPointForPosition(0, epsilonCol + 7);
			window.MouseDown(start, MouseButton.Left, RawInputModifiers.None);
			window.MouseMove(mid, RawInputModifiers.LeftMouseButton);
			window.MouseMove(end, RawInputModifiers.LeftMouseButton);
			window.MouseUp(end, MouseButton.Left, RawInputModifiers.None);
			ForceRender(window);
			Assert.True(view.HasSelection);
			var selected = view.SelectedText;
			Assert.Contains("alpha", selected);
			Assert.Contains("delta", selected);
			Assert.Contains("epsilon", selected);

			// End goes to the end of the current visual row, Down moves to the next visual row,
			// Home to its start, and Up back to the previous visual row.
			view.SetCaret(0, 0);
			view.Focus();
			ForceRender(window);
			window.KeyPress(Key.End, RawInputModifiers.None, PhysicalKey.None, null);
			ForceRender(window);
			Assert.Equal(view.GetVisualRowEnd(0).Column + 1, view.CaretColumn);
			Assert.Equal(view.GetVisualRowEnd(0).Line + 1, view.CaretLine);
			window.KeyPress(Key.Home, RawInputModifiers.None, PhysicalKey.None, null);
			ForceRender(window);
			Assert.Equal(view.GetVisualRowStart(0).Column + 1, view.CaretColumn);
			window.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.None, null);
			ForceRender(window);
			Assert.Equal(1, view.CaretLine);
			Assert.Equal(view.GetVisualRowStart(1).Column + 1, view.CaretColumn);
			Assert.Equal(1, view.GetVisualRowIndex(view.CaretLine - 1, view.CaretColumn - 1));
			window.KeyPress(Key.End, RawInputModifiers.None, PhysicalKey.None, null);
			ForceRender(window);
			Assert.Equal(view.GetVisualRowEnd(1).Column + 1, view.CaretColumn);
			window.KeyPress(Key.Home, RawInputModifiers.None, PhysicalKey.None, null);
			ForceRender(window);
			Assert.Equal(view.GetVisualRowStart(1).Column + 1, view.CaretColumn);
			window.KeyPress(Key.Up, RawInputModifiers.None, PhysicalKey.None, null);
			ForceRender(window);
			Assert.Equal(0, view.GetVisualRowIndex(view.CaretLine - 1, view.CaretColumn - 1));
		}
		finally
		{
			try { window.Close(); } catch { }
			Dispatcher.UIThread.RunJobs();
		}
	}

	[AvaloniaFact]
	public void WordWrap_ScrollingAndSearchMatchesOnContinuationRows()
	{
		var text = string.Join("\n", Enumerable.Range(0, 120).Select(i =>
			$"var line{i} = \"alpha beta gamma delta epsilon zeta eta theta iota kappa lambda mu nu xi omicron pi rho sigma tau upsilon phi chi psi omega {i}\";")) + "\n";
		var doc = HighlightedDocument.Create(text, CodeLanguage.CSharp);
		var window = new Window { Width = 440, Height = 280 };
		var view = new CodeView { Document = doc, FontSize = 13.5 };
		window.Content = view;
		try
		{
			window.Show();
			ForceRender(window);
			Assert.True(view.GetVisualRowCountForLine(119) >= 2);
			int matchColumn = doc.Lines[119].IndexOf("sigma", StringComparison.Ordinal);
			Assert.True(view.GetVisualRowIndex(119, matchColumn) >= 1,
				"The search match should be on a wrapped continuation row.");
			view.SearchMatches = new[] { new TextMatch(doc.HighlightedLines[119].Start + matchColumn, 5, 119, matchColumn) };
			view.ActiveMatchIndex = 0;
			ForceRender(window);
			view.ScrollToMatch(0);
			ForceRender(window);
			Assert.True(view.VerticalOffset > 0, "Scrolling to a match on a continuation row should scroll the view.");
			Assert.True(view.VisualRowCount > doc.Lines.Count);
			CapturePng(window, "viewer-p0-wordwrap-scrolled");
		}
		finally
		{
			try { window.Close(); } catch { }
			Dispatcher.UIThread.RunJobs();
		}
	}

	// ---------------------------------------------------------------------
	// Brace navigation / Go to dialogs
	// ---------------------------------------------------------------------

	private const string BraceSampleText =
		"class C\n" +
		"{\n" +
		"    void M()\n" +
		"    {\n" +
		"        var a = \"}\";\n" +
		"        // }\n" +
		"        /* { */\n" +
		"        char c = '}';\n" +
		"        if (true) { int x = 1; }\n" +
		"    }\n" +
		"}\n";

	[AvaloniaFact]
	public void BraceSelectToMatching_SelectsWholePair_FromOpenerAndCloser()
	{
		var window = new Window { Width = 800, Height = 400 };
		var view = new CodeView { Document = HighlightedDocument.Create(BraceSampleText, CodeLanguage.CSharp) };
		window.Content = view;
		try
		{
			window.Show();
			ForceRender(window);
			view.SetCaret(3, 4);
			view.Focus();
			ForceRender(window);
			window.KeyPress(Key.OemCloseBrackets, RawInputModifiers.Control | RawInputModifiers.Shift, PhysicalKey.None, null);
			ForceRender(window);
			Assert.True(view.HasSelection);
			var selected = view.SelectedText;
			Assert.StartsWith("{", selected);
			Assert.EndsWith("}", selected);
			Assert.Contains("if (true)", selected);

			view.SetCaret(9, 4);
			Assert.True(view.SelectToMatchingBrace());
			Assert.Equal(selected, view.SelectedText);
		}
		finally
		{
			try { window.Close(); } catch { }
			Dispatcher.UIThread.RunJobs();
		}
	}

	[AvaloniaFact]
	public async Task GoToLineDialog_LiveValidationDisablesOkAndTintsInput()
	{
		using var session = new TestSession();
		await session.OpenTaskBoardAsync();
		var documentView = session.GetDocumentView();
		var code = session.GetCodeView();

		documentView.OpenGoToLineDialog();
		ForceRender(session.Window);
		var dialog = documentView.ActiveGoToLineDialog;
		Assert.NotNull(dialog);
		Assert.False(dialog!.IsOkEnabled);
		Assert.NotNull(dialog.ValidationError);
		Assert.Equal(GoToLineParser.EmptyInputMessage, dialog.ValidationError);

		dialog.InputText = "abc";
		ForceRender(session.Window);
		Assert.False(dialog.IsOkEnabled);
		Assert.Contains("Invalid line", dialog.ValidationError);
		Assert.False(dialog.TryAccept());
		Assert.True(dialog.IsVisible);
		CapturePng(dialog, "viewer-p0-goto-line-invalid");

		dialog.InputText = "40";
		ForceRender(session.Window);
		Assert.True(dialog.IsOkEnabled);
		Assert.Null(dialog.ValidationError);
		Assert.True(dialog.TryAccept());
		ForceRender(session.Window);
		Assert.Null(documentView.ActiveGoToLineDialog);
		Assert.Equal(40, code.CaretLine);

		// Text changes update the button state live (not only on OK).
		documentView.OpenGoToLineDialog();
		ForceRender(session.Window);
		var dialog2 = documentView.ActiveGoToLineDialog!;
		dialog2.InputText = "";
		Assert.False(dialog2.IsOkEnabled);
		dialog2.InputText = "40,5";
		Assert.True(dialog2.IsOkEnabled);
		Assert.True(dialog2.TryAccept());
		ForceRender(session.Window);
		Assert.Equal(40, code.CaretLine);
		Assert.Equal(5, code.CaretColumn);
	}

	[Fact]
	public void MetadataTokenParser_ParsesTokensAndTableRows()
	{
		Assert.True(MetadataTokenParser.TryParseToken("0x06000021", out uint hex, out _));
		Assert.Equal(0x06000021u, hex);
		Assert.True(MetadataTokenParser.TryParseToken("100663329", out uint dec, out _));
		Assert.Equal(0x06000021u, dec);
		Assert.True(MetadataTokenParser.TryParseToken("06000021", out uint bareHex, out _));
		Assert.Equal(0x06000021u, bareHex);
		Assert.False(MetadataTokenParser.TryParseToken("", out _, out var emptyError));
		Assert.NotEmpty(emptyError);
		Assert.False(MetadataTokenParser.TryParseToken("0", out _, out _));
		Assert.False(MetadataTokenParser.TryParseToken("nope", out _, out _));
		Assert.False(MetadataTokenParser.TryParseToken("0xFF000001", out _, out _));

		Assert.True(MetadataTokenParser.TryParseTableRow("TypeDef 6", out var typeDef, out _));
		Assert.Equal(0x02000006u, typeDef.Token);
		Assert.Equal(Table.TypeDef, typeDef.Table);
		Assert.Equal(6u, typeDef.Rid);
		Assert.True(MetadataTokenParser.TryParseTableRow("MethodDef 33", out var methodDef, out _));
		Assert.Equal(0x06000021u, methodDef.Token);
		Assert.True(MetadataTokenParser.TryParseTableRow("0x02000006", out var tokenForm, out _));
		Assert.Equal(0x02000006u, tokenForm.Token);
		Assert.True(MetadataTokenParser.TryParseTableRow("02000006", out var bareTokenForm, out _));
		Assert.Equal(0x02000006u, bareTokenForm.Token);
		Assert.True(MetadataTokenParser.TryParseTableRow("0x02 6", out var idRow, out _));
		Assert.Equal(0x02000006u, idRow.Token);
		Assert.False(MetadataTokenParser.TryParseTableRow("Bogus 1", out _, out var bogusError));
		Assert.Contains("Unknown metadata table", bogusError);
		Assert.False(MetadataTokenParser.TryParseTableRow("TypeDef 0", out _, out _));
		Assert.False(MetadataTokenParser.TryParseTableRow("", out _, out _));
	}

	[AvaloniaFact]
	public async Task GoToTokenDialog_ValidatesResolvesAndOpensDefinitions()
	{
		using var session = new TestSession();
		var doc = await session.OpenTaskBoardAsync();
		var assembly = session.Vm.Workspace.Assemblies.Single();
		var documentView = session.GetDocumentView();
		var workItemNode = assembly.FindTypeNode("DnSpy.SampleLibrary.WorkItem")!;
		uint workItemToken = (uint)workItemNode.Token;

		documentView.OpenGoToTokenDialog();
		ForceRender(session.Window);
		var dialog = documentView.ActiveGoToTokenDialog;
		Assert.NotNull(dialog);
		Assert.False(dialog!.IsOkEnabled);
		Assert.NotNull(dialog.ValidationError);

		dialog.InputText = "0xZZ";
		ForceRender(session.Window);
		Assert.False(dialog.IsOkEnabled);
		Assert.Contains("Invalid token", dialog.ValidationError);

		dialog.InputText = "0x02FFFFFF";
		ForceRender(session.Window);
		Assert.False(dialog.IsOkEnabled);
		Assert.Contains("not found", dialog.ValidationError);

		dialog.InputText = MetadataTokenParser.FormatToken(workItemToken);
		ForceRender(session.Window);
		Assert.True(dialog.IsOkEnabled, dialog.ValidationError);
		Assert.NotNull(dialog.ResultInfo);
		Assert.Equal(workItemToken, dialog.ResultInfo!.Token);
		Assert.NotNull(dialog.ResultInfo.Node);
		Assert.Equal("WorkItem", dialog.ResultInfo.Node!.Name);
		CapturePng(dialog, "viewer-p0-goto-token");

		Assert.True(dialog.TryAccept());
		ForceRender(session.Window);
		Assert.Null(documentView.ActiveGoToTokenDialog);
		Assert.NotNull(documentView.LastGoToTokenTask);
		Assert.True(await documentView.LastGoToTokenTask!);
		ForceRender(session.Window);
		Assert.NotNull(session.Vm.ActiveDocument);
		Assert.Equal(workItemNode.Token, session.Vm.ActiveDocument!.EntityToken);
		Assert.Contains("WorkItem", session.Vm.ActiveDocument.Text);
		Assert.Contains("Opened", session.Vm.StatusMessage);

		// The active document changed, so use the newly hosted document view.
		documentView = session.GetDocumentView();

		// Decimal input also parses and validates.
		documentView.OpenGoToTokenDialog(workItemToken.ToString(CultureInfo.InvariantCulture));
		ForceRender(session.Window);
		var dialog2 = documentView.ActiveGoToTokenDialog!;
		Assert.True(dialog2.IsOkEnabled, dialog2.ValidationError);
		Assert.True(dialog2.TryAccept());
		await documentView.LastGoToTokenTask!;
		ForceRender(session.Window);
		documentView = session.GetDocumentView();

		// TypeRef rows are valid metadata tokens but have no definition node in this module; the
		// dialog accepts them and navigation reports the resolved description in the status bar.
		var typeRef = assembly.Module.GetTypeRefs().FirstOrDefault();
		Assert.NotNull(typeRef);
		uint typeRefToken = typeRef!.MDToken.Raw;
		documentView.OpenGoToTokenDialog($"0x{typeRefToken:X8}");
		ForceRender(session.Window);
		var dialog3 = documentView.ActiveGoToTokenDialog!;
		Assert.True(dialog3.IsOkEnabled, dialog3.ValidationError);
		Assert.NotNull(dialog3.ResultInfo);
		Assert.StartsWith("TypeRef", dialog3.ResultInfo!.Description);
		Assert.True(dialog3.TryAccept());
		var opened = await documentView.LastGoToTokenTask!;
		ForceRender(session.Window);
		Assert.False(opened);
		Assert.Contains("TypeRef", session.Vm.StatusMessage);

		// MemberRef tokens resolve to a description (and definition when one is loaded).
		var memberRef = assembly.Module.GetMemberRefs().FirstOrDefault();
		Assert.NotNull(memberRef);
		Assert.True(MetadataTokenResolver.TryResolve(assembly, memberRef!.MDToken.Raw, null, out var memberRefInfo, out _));
		Assert.NotNull(memberRefInfo);
		Assert.StartsWith("MemberRef", memberRefInfo!.Description);
		_ = doc;
	}

	[AvaloniaFact]
	public async Task GoToMetadataTableRowDialog_ParsesResolvesAndNavigates()
	{
		using var session = new TestSession();
		await session.OpenTaskBoardAsync();
		var assembly = session.Vm.Workspace.Assemblies.Single();
		var documentView = session.GetDocumentView();
		var workItemNode = assembly.FindTypeNode("DnSpy.SampleLibrary.WorkItem")!;
		uint workItemToken = (uint)workItemNode.Token;
		uint rid = workItemToken & 0x00FFFFFF;

		documentView.OpenGoToMetadataTableRowDialog();
		ForceRender(session.Window);
		var dialog = documentView.ActiveGoToMetadataTableRowDialog;
		Assert.NotNull(dialog);
		Assert.False(dialog!.IsOkEnabled);
		Assert.NotNull(dialog.ValidationError);

		dialog.InputText = "Bogus 1";
		ForceRender(session.Window);
		Assert.False(dialog.IsOkEnabled);
		Assert.Contains("Unknown metadata table", dialog.ValidationError);

		dialog.InputText = "TypeDef 999999";
		ForceRender(session.Window);
		Assert.False(dialog.IsOkEnabled);
		Assert.Contains("not found", dialog.ValidationError);

		dialog.InputText = $"TypeDef {rid}";
		ForceRender(session.Window);
		Assert.True(dialog.IsOkEnabled, dialog.ValidationError);
		Assert.Equal(workItemToken, dialog.ResultToken);
		Assert.Equal(Table.TypeDef, dialog.ParsedRow.Table);
		Assert.NotNull(dialog.ResultInfo?.Node);
		Assert.Equal("WorkItem", dialog.ResultInfo!.Node!.Name);
		CapturePng(dialog, "viewer-p0-goto-table-row");

		Assert.True(dialog.TryAccept());
		ForceRender(session.Window);
		Assert.Null(documentView.ActiveGoToMetadataTableRowDialog);
		Assert.NotNull(documentView.LastGoToTableRowTask);
		Assert.True(await documentView.LastGoToTableRowTask!);
		ForceRender(session.Window);
		Assert.Equal(workItemNode.Token, session.Vm.ActiveDocument!.EntityToken);

		documentView = session.GetDocumentView();
		Assert.True(await documentView.NavigateToMetadataTableRowAsync($"0x{workItemToken:X8}"));
		Assert.False(await documentView.NavigateToMetadataTableRowAsync("TypeDef 999999"));
		Assert.Contains("not found", session.Vm.StatusMessage);
	}

	// ---------------------------------------------------------------------
	// Find / Replace / Incremental search
	// ---------------------------------------------------------------------

	[Fact]
	public void FindReplace_ReplaceNextAllUndoRedoRevert_UpdatesDocumentText()
	{
		using var workspace = new AssemblyWorkspace();
		var assembly = workspace.LoadAssembly(SampleAssemblyPath);
		var typeNode = assembly.FindTypeNode("DnSpy.SampleLibrary.TaskBoard")!;
		var doc = CreateSyntheticDocument("foo foo foo\n", assembly, typeNode);
		Assert.True(doc.WordWrap);
		Assert.False(doc.IsModified);

		doc.FindQuery = "foo";
		doc.ReplaceText = "bar";
		Assert.Equal(3, doc.Matches.Count);

		Assert.True(doc.ReplaceNext());
		Assert.Equal("bar foo foo\n", doc.Text);
		Assert.Equal(2, doc.Matches.Count);
		Assert.Equal(0, doc.ActiveMatchIndex);
		Assert.True(doc.IsModified);
		Assert.EndsWith(" *", doc.TabTitle);

		Assert.True(doc.ReplaceNext());
		Assert.Equal("bar bar foo\n", doc.Text);
		Assert.Single(doc.Matches);

		Assert.Equal(1, doc.ReplaceAll());
		Assert.Equal("bar bar bar\n", doc.Text);
		Assert.Empty(doc.Matches);
		Assert.Equal("No results", doc.FindStatus);

		Assert.True(doc.UndoTextEdit());
		Assert.Equal("bar bar foo\n", doc.Text);
		Assert.True(doc.IsModified);
		Assert.True(doc.UndoTextEdit());
		Assert.Equal("bar foo foo\n", doc.Text);
		Assert.True(doc.UndoTextEdit());
		Assert.Equal("foo foo foo\n", doc.Text);
		Assert.False(doc.IsModified);
		Assert.False(doc.CanUndoTextEdit);

		Assert.True(doc.RedoTextEdit());
		Assert.Equal("bar foo foo\n", doc.Text);
		Assert.True(doc.IsModified);

		doc.RevertText();
		Assert.Equal("foo foo foo\n", doc.Text);
		Assert.False(doc.IsModified);
		Assert.Equal("synthetic.cs", doc.TabTitle);

		// Regex replace expands capture groups and unescapes \n, plus respects case options.
		doc.FindQuery = @"f(o+)";
		doc.FindUseRegex = true;
		doc.ReplaceText = "X$1\\n";
		Assert.Equal(3, doc.ReplaceAll());
		Assert.Equal("Xoo\n Xoo\n Xoo\n\n", doc.Text);
		doc.RevertText();
		Assert.False(doc.IsModified);

		// Whole-word replace all only touches identifier-boundary matches.
		var doc2 = CreateSyntheticDocument("foo foobar foo\n", assembly, typeNode);
		doc2.FindQuery = "foo";
		doc2.FindWholeWord = true;
		doc2.ReplaceText = "X";
		Assert.Equal(2, doc2.ReplaceAll());
		Assert.Equal("X foobar X\n", doc2.Text);

		// Non-overlapping replace-all semantics (aaa in aaaa -> two matches like baseline).
		var doc3 = CreateSyntheticDocument("aaaa\n", assembly, typeNode);
		doc3.FindQuery = "aa";
		doc3.ReplaceText = "X";
		Assert.Equal(2, doc3.ReplaceAll());
		Assert.Equal("XX\n", doc3.Text);
	}

	[Fact]
	public void IncrementalSearch_RepeatedBackwardAdvances_AndPreviousSelectedSkipsCurrentMatch()
	{
		using var workspace = new AssemblyWorkspace();
		var assembly = workspace.LoadAssembly(SampleAssemblyPath);
		var typeNode = assembly.FindTypeNode("DnSpy.SampleLibrary.TaskBoard")!;
		var doc = CreateSyntheticDocument("alpha beta alpha gamma\nalpha beta alpha\n", assembly, typeNode);

		doc.CaretLine = 1;
		doc.CaretColumn = 1;
		doc.OpenIncrementalSearchBackward("alpha");
		Assert.Equal(3, doc.ActiveMatchIndex);
		var active = doc.Matches[doc.ActiveMatchIndex];
		var (endLine, endColumn) = TextSearch.GetLineColumn(doc.Text, active.Start + active.Length);
		doc.CaretLine = endLine + 1;
		doc.CaretColumn = endColumn + 1;
		doc.OpenIncrementalSearchBackward();
		Assert.Equal(2, doc.ActiveMatchIndex);
		doc.CancelIncrementalSearch(restoreCaret: false);

		doc.CaretLine = 1;
		doc.CaretColumn = 6;
		Assert.True(doc.FindNextSelected("alpha", forward: false, 1, 1, 1, 6));
		Assert.Equal(3, doc.ActiveMatchIndex);
	}

	[AvaloniaFact]
	public async Task FindBar_ReplaceShortcutsAndIncrementalSearchUiAndBehavior()
	{
		using var session = new TestSession();
		var doc = await session.OpenTaskBoardAsync();
		var documentView = session.GetDocumentView();
		var code = session.GetCodeView();

		code.Focus();
		Dispatcher.UIThread.RunJobs();
		// Ctrl+H opens the find bar with the replace row visible.
		session.Window.KeyPress(Key.H, RawInputModifiers.Control, PhysicalKey.None, null);
		ForceRender(session.Window);
		Assert.True(doc.IsFindVisible);
		Assert.True(doc.IsReplaceMode);
		Assert.True(doc.IsFindBarVisible);
		Assert.True(doc.IsReplaceRowVisible);
		var findBox = session.Window.GetVisualDescendants().OfType<TextBox>().FirstOrDefault(t => t.Name == "FindBox");
		var replaceBox = session.Window.GetVisualDescendants().OfType<TextBox>().FirstOrDefault(t => t.Name == "ReplaceBox");
		Assert.NotNull(findBox);
		Assert.NotNull(replaceBox);
		Assert.True(replaceBox!.IsEffectivelyVisible);
		var replaceNextButton = session.Window.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => b.Name == "ReplaceNextButton");
		var replaceAllButton = session.Window.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => b.Name == "ReplaceAllButton");
		Assert.NotNull(replaceNextButton);
		Assert.NotNull(replaceAllButton);

		doc.FindQuery = "Classify";
		doc.ReplaceText = "Classify2";
		ForceRender(session.Window);
		CapturePng(session.Window, "viewer-p0-find-replace");

		// Alt+W/C/E toggle search options; Alt+N/P focus the boxes.
		findBox.Focus();
		Dispatcher.UIThread.RunJobs();
		bool wholeWord = doc.FindWholeWord;
		session.Window.KeyPress(Key.W, RawInputModifiers.Alt, PhysicalKey.None, null);
		ForceRender(session.Window);
		Assert.Equal(!wholeWord, doc.FindWholeWord);
		session.Window.KeyPress(Key.W, RawInputModifiers.Alt, PhysicalKey.None, null);
		ForceRender(session.Window);
		Assert.Equal(wholeWord, doc.FindWholeWord);

		bool matchCase = doc.FindMatchCase;
		session.Window.KeyPress(Key.C, RawInputModifiers.Alt, PhysicalKey.None, null);
		ForceRender(session.Window);
		Assert.Equal(!matchCase, doc.FindMatchCase);
		session.Window.KeyPress(Key.C, RawInputModifiers.Alt, PhysicalKey.None, null);

		bool useRegex = doc.FindUseRegex;
		session.Window.KeyPress(Key.E, RawInputModifiers.Alt, PhysicalKey.None, null);
		ForceRender(session.Window);
		Assert.Equal(!useRegex, doc.FindUseRegex);
		session.Window.KeyPress(Key.E, RawInputModifiers.Alt, PhysicalKey.None, null);

		findBox.Focus();
		Dispatcher.UIThread.RunJobs();
		session.Window.KeyPress(Key.P, RawInputModifiers.Alt, PhysicalKey.None, null);
		ForceRender(session.Window);
		Assert.True(replaceBox.IsFocused, "Alt+P should focus the replace box.");
		session.Window.KeyPress(Key.N, RawInputModifiers.Alt, PhysicalKey.None, null);
		ForceRender(session.Window);
		Assert.True(findBox.IsFocused, "Alt+N should focus the find box.");

		// Alt+R replaces the current match.
		int beforeMatches = doc.Matches.Count;
		Assert.True(beforeMatches >= 1);
		session.Window.KeyPress(Key.R, RawInputModifiers.Alt, PhysicalKey.None, null);
		ForceRender(session.Window);
		Assert.Contains("Classify2", doc.Text);
		Assert.True(doc.IsModified);
		// Undo/redo through the viewer shortcuts restores the replacement.
		session.Window.KeyPress(Key.Z, RawInputModifiers.Control, PhysicalKey.None, null);
		ForceRender(session.Window);
		Assert.DoesNotContain("Classify2", doc.Text);
		session.Window.KeyPress(Key.Y, RawInputModifiers.Control, PhysicalKey.None, null);
		ForceRender(session.Window);
		Assert.Contains("Classify2", doc.Text);
		session.Window.KeyPress(Key.Z, RawInputModifiers.Control, PhysicalKey.None, null);
		ForceRender(session.Window);
		Assert.DoesNotContain("Classify2", doc.Text);

		// Alt+A replaces all.
		doc.FindQuery = "TaskBoard";
		doc.ReplaceText = "TB";
		ForceRender(session.Window);
		session.Window.KeyPress(Key.A, RawInputModifiers.Alt, PhysicalKey.None, null);
		ForceRender(session.Window);
		Assert.DoesNotContain("TaskBoard", doc.Text);
		Assert.Contains("TB", doc.Text);
		session.Window.KeyPress(Key.Z, RawInputModifiers.Control, PhysicalKey.None, null);
		ForceRender(session.Window);
		Assert.Contains("TaskBoard", doc.Text);

		// Esc closes the find bar/replace row.
		findBox.Focus();
		Dispatcher.UIThread.RunJobs();
		session.Window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.None, null);
		ForceRender(session.Window);
		Assert.False(doc.IsFindVisible);
		Assert.False(doc.IsReplaceRowVisible);

		// Ctrl+F3 searches for the selected text and selects the next occurrence.
		var pos = FindPosition(doc.Text, "Classify", 0, 0);
		code.SelectRange(pos.Line, pos.Column, pos.Line, pos.Column + "Classify".Length);
		code.Focus();
		Dispatcher.UIThread.RunJobs();
		session.Window.KeyPress(Key.F3, RawInputModifiers.Control, PhysicalKey.None, null);
		ForceRender(session.Window);
		Assert.Equal("Classify", doc.FindQuery);
		Assert.True(doc.IsFindVisible);
		Assert.NotEmpty(doc.Matches);
		Assert.True(code.HasSelection);
		Assert.Equal("Classify", code.SelectedText);
		session.Window.KeyPress(Key.F3, RawInputModifiers.Control | RawInputModifiers.Shift, PhysicalKey.None, null);
		ForceRender(session.Window);
		Assert.Equal("Classify", code.SelectedText);

		// True incremental search: distinct overlay, selects as query changes, Esc restores caret.
		doc.CloseFind();
		ForceRender(session.Window);
		code.SetCaret(15, 4);
		ForceRender(session.Window);
		Assert.Equal(16, code.CaretLine);
		Assert.Equal(5, code.CaretColumn);
		documentView.OpenIncrementalSearch();
		ForceRender(session.Window);
		Assert.True(doc.IsIncrementalSearchActive);
		Assert.True(doc.IsFindVisible);
		Assert.False(doc.IsFindBarVisible);
		var incrementalBox = session.Window.GetVisualDescendants().OfType<TextBox>().FirstOrDefault(t => t.Name == "IncrementalSearchBox");
		Assert.NotNull(incrementalBox);
		Assert.True(incrementalBox!.IsEffectivelyVisible);
		incrementalBox.Focus();
		Dispatcher.UIThread.RunJobs();
		incrementalBox.Text = "Classify";
		ForceRender(session.Window);
		Assert.Equal("Classify", doc.FindQuery);
		Assert.NotEmpty(doc.Matches);
		Assert.True(doc.ActiveMatchIndex >= 0);
		Assert.True(code.HasSelection);
		Assert.Equal("Classify", code.SelectedText);
		CapturePng(session.Window, "viewer-p0-incremental-search");

		// Shrinking the query (Backspace) restarts from the incremental start position.
		incrementalBox.Text = "Classi";
		ForceRender(session.Window);
		Assert.Equal("Classi", doc.FindQuery);
		Assert.NotEmpty(doc.Matches);
		Assert.True(code.HasSelection);

		// Esc cancels and restores the original caret.
		session.Window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.None, null);
		ForceRender(session.Window);
		Assert.False(doc.IsIncrementalSearchActive);
		Assert.False(doc.IsFindVisible);
		Assert.Equal(16, code.CaretLine);
		Assert.Equal(5, code.CaretColumn);

		// Enter accepts incremental search and moves to the next match.
		documentView.OpenIncrementalSearch();
		ForceRender(session.Window);
		incrementalBox = session.Window.GetVisualDescendants().OfType<TextBox>().FirstOrDefault(t => t.Name == "IncrementalSearchBox");
		Assert.NotNull(incrementalBox);
		incrementalBox!.Focus();
		Dispatcher.UIThread.RunJobs();
		incrementalBox.Text = "WorkItem";
		ForceRender(session.Window);
		Assert.True(doc.IsIncrementalSearchActive);
		int activeBeforeAccept = doc.ActiveMatchIndex;
		int matchCount = doc.Matches.Count;
		Assert.True(matchCount >= 2);
		session.Window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.None, null);
		ForceRender(session.Window);
		Assert.False(doc.IsIncrementalSearchActive);
		Assert.Equal((activeBeforeAccept + 1) % matchCount, doc.ActiveMatchIndex);

		// Clicking in the code area cancels incremental search and restores the original caret.
		code.SetCaret(3, 2);
		ForceRender(session.Window);
		documentView.OpenIncrementalSearch();
		ForceRender(session.Window);
		incrementalBox = session.Window.GetVisualDescendants().OfType<TextBox>().FirstOrDefault(t => t.Name == "IncrementalSearchBox");
		Assert.NotNull(incrementalBox);
		incrementalBox!.Text = "Classify";
		ForceRender(session.Window);
		var origin = code.TranslatePoint(new Point(0, 0), session.Window) ?? throw new InvalidOperationException("CodeView not in window.");
		var click = origin + new Point(160, 120);
		session.Window.MouseDown(click, MouseButton.Left, RawInputModifiers.None);
		session.Window.MouseUp(click, MouseButton.Left, RawInputModifiers.None);
		ForceRender(session.Window);
		Assert.False(doc.IsIncrementalSearchActive);
		Assert.Equal(4, code.CaretLine);
		Assert.Equal(3, code.CaretColumn);

		// Case sensitivity of incremental search follows uppercase characters in the query.
		var synthetic = CreateSyntheticDocument("foo Foo foobar\nfoo\n", assemblyFrom(session), typeNodeFrom(session, "DnSpy.SampleLibrary.TaskBoard"));
		synthetic.FindQuery = "foo";
		synthetic.OpenIncrementalSearch("foo");
		Assert.Equal(4, synthetic.Matches.Count);
		synthetic.CancelIncrementalSearch(restoreCaret: false);
		synthetic.OpenIncrementalSearch("Foo");
		Assert.Single(synthetic.Matches);
		synthetic.CancelIncrementalSearch(restoreCaret: false);
	}

	private static LoadedAssembly assemblyFrom(TestSession session) => session.Vm.Workspace.Assemblies.Single();
	private static AssemblyTreeNode typeNodeFrom(TestSession session, string fullName) => assemblyFrom(session).FindTypeNode(fullName)!;

	// ---------------------------------------------------------------------
	// Zoom control
	// ---------------------------------------------------------------------

	[AvaloniaFact]
	public async Task ZoomDropdown_EditableCommitEscapePresetsAndCtrlWheel()
	{
		using var session = new TestSession();
		await session.OpenTaskBoardAsync();
		var code = session.GetCodeView();
		var documentView = session.GetDocumentView();
		var zoomBox = documentView.ZoomSelector;
		ForceRender(session.Window);

		Assert.Equal(100, code.ZoomLevel);
		Assert.Equal("100 %", zoomBox.Text);
		var items = (zoomBox.ItemsSource as IEnumerable<string>)?.ToList() ?? new List<string>();
		Assert.Contains("20 %", items);
		Assert.Contains("100 %", items);
		Assert.Contains("400 %", items);
		Assert.Equal(CodeView.ZoomPresets.Count, items.Count);

		// Ctrl+mouse wheel zooms in/out without scrolling text.
		var origin = code.TranslatePoint(new Point(0, 0), session.Window) ?? throw new InvalidOperationException("CodeView not in window.");
		var wheelPoint = origin + new Point(220, 120);
		session.Window.MouseWheel(wheelPoint, new Vector(0, 1), RawInputModifiers.Control);
		ForceRender(session.Window);
		Assert.Equal(110, code.ZoomLevel);
		Assert.Equal("110 %", zoomBox.Text);
		session.Window.MouseWheel(wheelPoint, new Vector(0, -1), RawInputModifiers.Control);
		ForceRender(session.Window);
		Assert.Equal(100, code.ZoomLevel);
		Assert.Equal("100 %", zoomBox.Text);

		// Typing a value and pressing Enter commits it.
		zoomBox.Focus();
		ForceRender(session.Window);
		zoomBox.Text = "150";
		session.Window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.None, null);
		ForceRender(session.Window);
		Assert.Equal(150, code.ZoomLevel);
		Assert.Equal("150 %", zoomBox.Text);
		CapturePng(session.Window, "viewer-p0-zoom-dropdown");

		// Selecting a preset commits immediately.
		zoomBox.SelectedItem = "125 %";
		ForceRender(session.Window);
		Assert.Equal(125, code.ZoomLevel);
		Assert.Equal("125 %", zoomBox.Text);

		// Esc reverts an uncommitted edit back to the zoom at focus time.
		zoomBox.Focus();
		ForceRender(session.Window);
		zoomBox.Text = "200";
		session.Window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.None, null);
		ForceRender(session.Window);
		Assert.Equal(125, code.ZoomLevel);
		Assert.Equal("125 %", zoomBox.Text);

		// Out-of-range/invalid values are rejected and text is restored.
		zoomBox.Focus();
		ForceRender(session.Window);
		zoomBox.Text = "999";
		session.Window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.None, null);
		ForceRender(session.Window);
		Assert.Equal(125, code.ZoomLevel);
		Assert.Equal("125 %", zoomBox.Text);

		code.ResetZoom();
		ForceRender(session.Window);
		Assert.Equal(100, code.ZoomLevel);
		Assert.Equal("100 %", zoomBox.Text);
	}

	// ---------------------------------------------------------------------
	// Context menu additions
	// ---------------------------------------------------------------------

	[AvaloniaFact]
	public async Task ContextMenu_NewItemsResolveTargetAndActionsWork()
	{
		using var session = new TestSession();
		var doc = await session.OpenTaskBoardAsync();
		var documentView = session.GetDocumentView();
		var code = session.GetCodeView();
		var main = session.Vm;

		var headers = code.ContextMenu!.Items.OfType<MenuItem>()
			.Select(m => m.Header as string)
			.Where(h => !string.IsNullOrEmpty(h))
			.ToList();
		Assert.Contains("Open in New Tab", headers);
		Assert.Contains("Copy MD Token", headers);
		Assert.Contains("Copy Full Name", headers);
		Assert.Contains("Analyze", headers);
		Assert.Contains("Search MSDN", headers);
		Assert.Contains("Edit Type…", headers);
		Assert.Contains("Go to MD Table Row…", headers);
		Assert.Contains("Go to MD Token…", headers);
		Assert.Contains("Replace…", headers);
		Assert.True(code.ContextMenu.Items.Count >= 25);

		// Number literal hover tooltip (hex/binary/decimal conversions).
		var tokenMatch = System.Text.RegularExpressions.Regex.Match(doc.Text, "0x06[0-9A-Fa-f]{6}");
		Assert.True(tokenMatch.Success, "Expected a MethodDef token comment in decompiled output.");
		var tokenLiteral = tokenMatch.Value;
		var tokenValue = Convert.ToInt32(tokenLiteral, 16);
		var numPos = FindPosition(doc.Text, tokenLiteral, 2, 0);
		var numTip = documentView.GetTooltipForPosition(numPos.Line, numPos.Column);
		Assert.NotNull(numTip);
		Assert.Contains("number literal", numTip);
		Assert.Contains($"decimal {tokenValue}", numTip);
		Assert.Contains($"hex 0x{tokenValue:X}", numTip);
		Assert.Contains("binary 0b", numTip);

		// Right-click on the Classify method name records the context position and resolves it.
		var pos = FindPosition(doc.Text, "Classify(", 0, 0);
		code.ScrollToLine(pos.Line, center: true);
		ForceRender(session.Window);
		var origin = code.TranslatePoint(new Point(0, 0), session.Window) ?? throw new InvalidOperationException("CodeView not in window.");
		var point = origin + code.GetPointForPosition(pos.Line, pos.Column + 2);
		session.Window.MouseDown(point, MouseButton.Right, RawInputModifiers.None);
		session.Window.MouseUp(point, MouseButton.Right, RawInputModifiers.None);
		ForceRender(session.Window);
		if (code.ContextMenu.IsOpen)
			code.ContextMenu.Close();
		ForceRender(session.Window);

		Assert.True(code.HasContextPosition);
		Assert.Equal(pos.Line, code.ContextPosition.Line);
		var target = documentView.ResolveContextTarget();
		Assert.NotNull(target);
		Assert.NotNull(target!.Node);
		Assert.Equal("Classify", target.Node!.Name);
		Assert.Equal(AssemblyNodeKind.Method, target.Node.Kind);

		Assert.True(documentView.TryGetContextToken(out int token, out var tokenNode));
		Assert.NotEqual(0, token);
		Assert.Equal(tokenNode!.Token, token);

		documentView.RefreshContextMenuState();
		var tableRowItem = code.ContextMenu.Items.OfType<MenuItem>()
			.FirstOrDefault(m => (m.Header as string)?.StartsWith("Go to MD Table Row (", StringComparison.Ordinal) == true);
		Assert.NotNull(tableRowItem);
		Assert.Equal($"Go to MD Table Row ({token:X8})", tableRowItem!.Header);
		Assert.True(tableRowItem.IsEnabled);

		var copiedToken = await documentView.CopyContextTokenAsync();
		Assert.Equal($"0x{token:X8}", copiedToken);
		var copiedName = await documentView.CopyContextFullNameAsync();
		Assert.NotNull(copiedName);
		Assert.Contains("Classify", copiedName);
		Assert.Contains("TaskBoard", copiedName);

		var containingType = documentView.GetContainingTypeNode();
		Assert.NotNull(containingType);
		Assert.Equal("TaskBoard", containingType!.Name);
		Assert.Equal(AssemblyNodeKind.Type, containingType.Kind);
		Assert.NotNull(documentView.GetContextAnalysisNode());

		// Search MSDN builds the learned.microsoft.com search URL (launcher injected).
		Uri? launchedUri = null;
		documentView.UriLauncher = uri =>
		{
			launchedUri = uri;
			return Task.CompletedTask;
		};
		var msdnUrl = documentView.SearchMsdnForContextSymbol();
		Assert.NotNull(msdnUrl);
		Assert.StartsWith("https://learn.microsoft.com/search/?q=", msdnUrl);
		Assert.Contains("Classify", msdnUrl);
		Assert.NotNull(launchedUri);
		Assert.Equal(new Uri(msdnUrl!), launchedUri);
		Assert.Contains("Search MSDN", main.StatusMessage);

		// Analyze uses the main VM command path.
		Assert.True(await documentView.AnalyzeContextAsync());
		ForceRender(session.Window);
		Assert.True(main.IsBottomDockVisible);
		Assert.Equal(BottomDockTab.Analyzer, main.SelectedBottomTab);

		// Edit Type… opens the metadata editor for the containing type.
		Assert.True(documentView.RequestEditContainingType(), $"selected={main.Explorer.SelectedNode?.DisplayName}; status={main.StatusMessage}");
		ForceRender(session.Window);
		Assert.NotNull(session.Window.ActiveMetadataDialog);
		session.Window.ActiveMetadataDialog!.Close();
		ForceRender(session.Window);
		Assert.Null(session.Window.ActiveMetadataDialog);

		// Open in New Tab opens the target symbol in an additional document tab.
		int docCount = main.Documents.Count;
		Assert.True(await documentView.OpenInNewTabAsync());
		ForceRender(session.Window);
		Assert.Equal(docCount + 1, main.Documents.Count);
		Assert.NotNull(main.ActiveDocument);
		Assert.Contains("TaskBoard", main.ActiveDocument!.Title);
		Assert.Contains("Classify", main.ActiveDocument!.Text);
	}

	private sealed class ViewerHostViewModel
	{
		public double EditorFontSize { get; set; } = 13.5;
		public string EditorFontFamily { get; set; } = "JetBrains Mono, monospace";
		public bool TextViewerShowLineNumbers { get; set; } = true;
		public bool TextViewerHighlightCurrentLine { get; set; } = true;
		public bool TextViewerBraceMatching { get; set; } = true;
		public int TextViewerTabSize { get; set; } = 4;
		public double TextViewerZoom { get; set; } = 100;
	}

	[AvaloniaFact]
	public void WordWrap_TwoWayBindingAndCtrlECtrlWChord_Work()
	{
		using var workspace = new AssemblyWorkspace();
		var assembly = workspace.LoadAssembly(SampleAssemblyPath);
		var typeNode = assembly.FindTypeNode("DnSpy.SampleLibrary.TaskBoard")!;
		var doc = CreateSyntheticDocument("class C { int x = 1; }", assembly, typeNode);
		var hostVm = new ViewerHostViewModel();
		var window = new Window { Width = 700, Height = 360, DataContext = hostVm };
		var view = new CodeDocumentView { DataContext = doc };
		window.Content = view;
		try
		{
			window.Show();
			ForceRender(window);
			Assert.True(view.WordWrap);
			Assert.True(view.Viewer.WordWrap);
			Assert.True(doc.WordWrap);

			view.Viewer.Focus();
			Dispatcher.UIThread.RunJobs();
			window.KeyPress(Key.E, RawInputModifiers.Control, PhysicalKey.None, null);
			ForceRender(window);
			window.KeyPress(Key.W, RawInputModifiers.Control, PhysicalKey.None, null);
			ForceRender(window);
			Assert.False(view.WordWrap);
			Assert.False(view.Viewer.WordWrap);
			Assert.False(doc.WordWrap);

			// And back on with the same chord.
			window.KeyPress(Key.E, RawInputModifiers.Control, PhysicalKey.None, null);
			window.KeyPress(Key.W, RawInputModifiers.Control, PhysicalKey.None, null);
			ForceRender(window);
			Assert.True(view.WordWrap);
			Assert.True(doc.WordWrap);

			// Property changes on the document view model flow to the CodeView (TwoWay binding).
			doc.WordWrap = false;
			ForceRender(window);
			Assert.False(view.Viewer.WordWrap);
			view.Viewer.WordWrap = true;
			ForceRender(window);
			Assert.True(doc.WordWrap);
		}
		finally
		{
			try { window.Close(); } catch { }
			Dispatcher.UIThread.RunJobs();
		}
	}
}
