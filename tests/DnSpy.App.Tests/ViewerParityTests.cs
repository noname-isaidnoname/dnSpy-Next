using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DnSpy.App.Controls;
using DnSpy.App.Services;
using DnSpy.App.ViewModels;
using DnSpy.App.Views;
using DnSpy.Core;
using DnSpy.Core.Text;
using Xunit;

namespace DnSpy.App.Tests;

public sealed class ViewerParityTests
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
			ProfileDirectory = Path.Combine(Path.GetTempPath(), "dnspy-next-viewer-parity-" + Guid.NewGuid().ToString("N"));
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

	private static CodeDocumentViewModel CreateSyntheticDocument(string text, LoadedAssembly assembly, AssemblyTreeNode node)
	{
		var highlighted = HighlightedDocument.Create(text, CodeLanguage.CSharp);
		return new CodeDocumentViewModel(
			assembly,
			node,
			node.Token,
			CodeDocumentKind.CSharp,
			"synthetic.cs",
			"Class",
			highlighted,
			TimeSpan.Zero);
	}

	// ---------------------------------------------------------------------
	// Brace matching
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
	public void BraceMatcher_MatchesNestedBraces_AndIgnoresStringsCharsAndComments()
	{
		var doc = HighlightedDocument.Create(BraceSampleText, CodeLanguage.CSharp);
		var view = new CodeView { Document = doc };
		try
		{
			// Class opener line 1 col 0 pairs with final closer line 10 col 0.
			Assert.True(view.TryGetMatchingBrace(1, 0, out var classPair));
			Assert.Equal(new BracePosition(1, 0), classPair.Open);
			Assert.Equal(new BracePosition(10, 0), classPair.Close);

			// Method opener line 3 col 4 pairs with line 9 col 4, not the nested if pair.
			var methodPair = view.GetMatchingBrace(3, 4);
			Assert.NotNull(methodPair);
			Assert.Equal(new BracePosition(3, 4), methodPair!.Value.Open);
			Assert.Equal(new BracePosition(9, 4), methodPair.Value.Close);

			// Nested if braces on the same line pair with each other.
			int ifLine = 8;
			string ifText = doc.Lines[ifLine];
			int openCol = ifText.IndexOf('{');
			int closeCol = ifText.IndexOf('}');
			var nested = view.GetMatchingBrace(ifLine, openCol);
			Assert.NotNull(nested);
			Assert.Equal(new BracePosition(ifLine, openCol), nested!.Value.Open);
			Assert.Equal(new BracePosition(ifLine, closeCol), nested.Value.Close);

			// Braces inside strings, char literals and comments are not matched.
			Assert.Null(view.GetMatchingBrace(4, doc.Lines[4].IndexOf('}')));
			Assert.Null(view.GetMatchingBrace(5, doc.Lines[5].IndexOf('}')));
			Assert.Null(view.GetMatchingBrace(6, doc.Lines[6].IndexOf('{')));
			Assert.Null(view.GetMatchingBrace(7, doc.Lines[7].IndexOf('}')));

			// Caret-position lookup also resolves the previous character.
			var caretLookup = view.GetMatchingBrace(1, 1);
			Assert.NotNull(caretLookup);
			Assert.Equal(new BracePosition(10, 0), caretLookup!.Value.Close);
		}
		finally
		{
			view.Document = null;
		}
	}

	[AvaloniaFact]
	public void BraceMatcher_HandlesBracketsAndParentheses_AndRawText()
	{
		var csharp = HighlightedDocument.Create("int[] a = new int[F(1, 2)]; // ]\n", CodeLanguage.CSharp);
		var view = new CodeView { Document = csharp };
		try
		{
			var bracket = view.GetMatchingBrace(0, 3);
			Assert.NotNull(bracket);
			Assert.Equal(new BracePosition(0, 3), bracket!.Value.Open);
			Assert.Equal(0, bracket.Value.Close.Line);
			Assert.Equal(']', csharp.Lines[0][bracket.Value.Close.Column]);
			Assert.Null(view.GetMatchingBrace(0, csharp.Lines[0].IndexOf("// ]", StringComparison.Ordinal) + 3));

			var paren = view.GetMatchingBrace(0, csharp.Lines[0].IndexOf('('));
			Assert.NotNull(paren);
			Assert.Equal('(', csharp.Lines[0][paren!.Value.Open.Column]);
			Assert.Equal(')', csharp.Lines[0][paren.Value.Close.Column]);
		}
		finally
		{
			view.Document = null;
		}

		var matcher = BraceMatcher.Build(new[] { "<!-- { -->", "<Tag Value=\"{}\" />", "{}" }, CodeLanguage.Xml);
		Assert.True(matcher.TryGetPairAt(2, 0, out var xmlPair));
		Assert.Equal(new BracePosition(2, 0), xmlPair.Open);
		Assert.Equal(new BracePosition(2, 1), xmlPair.Close);
		Assert.False(matcher.IsBraceAt(0, 5));
	}

	[AvaloniaFact]
	public void CodeView_CtrlCloseBracket_JumpsBetweenMatchingBraces()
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
			Dispatcher.UIThread.RunJobs();

			window.KeyPress(Key.OemCloseBrackets, RawInputModifiers.Control, PhysicalKey.None, null);
			ForceRender(window);
			// Opener jumps to just after its closer: 0-based line 9, column 5 -> 1-based line 10, column 6.
			Assert.Equal(10, view.CaretLine);
			Assert.Equal(6, view.CaretColumn);

			window.KeyPress(Key.OemCloseBrackets, RawInputModifiers.Control, PhysicalKey.None, null);
			ForceRender(window);
			Assert.Equal(4, view.CaretLine);
			Assert.Equal(5, view.CaretColumn);

			// No matching brace on whitespace leaves the caret alone.
			view.SetCaret(0, 5);
			Assert.False(view.JumpToMatchingBrace());
			Assert.Equal(1, view.CaretLine);
			Assert.Equal(6, view.CaretColumn);
		}
		finally
		{
			try { window.Close(); } catch { }
			Dispatcher.UIThread.RunJobs();
		}
	}

	[AvaloniaFact]
	public async Task CodeView_BraceHighlight_RendersToFrame()
	{
		using var session = new TestSession();
		var doc = await session.OpenTaskBoardAsync();
		var view = session.GetCodeView();
		view.CompressBlankLines = false;
		view.CompressLinesWithoutAlphanumeric = false;
		var openPos = FindPosition(doc.Text, "{", 0, 3);
		view.SetCaret(openPos.Line, openPos.Column);
		view.Focus();
		ForceRender(session.Window);
		Assert.NotNull(view.CurrentBracePair);

		var withHighlight = CapturePng(session.Window, "viewer-brace-highlight");
		view.BraceMatchingEnabled = false;
		ForceRender(session.Window);
		var withoutHighlight = CapturePng(session.Window, "viewer-brace-highlight-off");
		Assert.False(withHighlight.AsSpan().SequenceEqual(withoutHighlight));
		view.BraceMatchingEnabled = true;
		Assert.True(view.BraceMatchingEnabled);
	}

	// ---------------------------------------------------------------------
	// Go to line
	// ---------------------------------------------------------------------

	[Fact]
	public void GoToLineParser_ParsesLineColumnAndValidates()
	{
		var line = GoToLineParser.Parse("40", 5, 100);
		Assert.True(line.Success);
		Assert.Equal(40, line.Line);
		Assert.Null(line.Column);

		var lineCol = GoToLineParser.Parse("40,5", 5, 100);
		Assert.True(lineCol.Success);
		Assert.Equal(40, lineCol.Line);
		Assert.Equal(5, lineCol.Column);

		var whitespace = GoToLineParser.Parse("  40 , 12 ", 5, 100);
		Assert.True(whitespace.Success);
		Assert.Equal(40, whitespace.Line);
		Assert.Equal(12, whitespace.Column);

		var columnOnly = GoToLineParser.Parse(",7", 5, 100);
		Assert.True(columnOnly.Success);
		Assert.Equal(5, columnOnly.Line);
		Assert.Equal(7, columnOnly.Column);

		Assert.Equal(GoToLineParser.EmptyInputMessage, GoToLineParser.Parse("   ", 5, 100).Error);
		Assert.False(GoToLineParser.Parse("0", 5, 100).Success);
		Assert.False(GoToLineParser.Parse("101", 5, 100).Success);
		Assert.False(GoToLineParser.Parse("abc", 5, 100).Success);
		Assert.False(GoToLineParser.Parse("40,0", 5, 100).Success);
		Assert.False(GoToLineParser.Parse("40,5,2", 5, 100).Success);
		Assert.False(GoToLineParser.Parse("40,", 5, 100).Success);
		Assert.Contains("Invalid line", GoToLineParser.Parse("abc", 5, 100).Error);
	}

	[AvaloniaFact]
	public void CodeView_GoToLine_MovesCaretToLineAndColumn()
	{
		var text = string.Join("\n", Enumerable.Range(1, 100).Select(i => $"    line {i}")) + "\n";
		var window = new Window { Width = 800, Height = 400 };
		var view = new CodeView { Document = HighlightedDocument.Create(text, CodeLanguage.CSharp) };
		window.Content = view;
		window.Show();
		try
		{
			Assert.True(view.GoToLine(40));
			Assert.Equal(40, view.CaretLine);
			Assert.Equal(5, view.CaretColumn); // first non-whitespace char is 0-based column 4.

			Assert.True(view.GoToLine(40, 5));
			Assert.Equal(40, view.CaretLine);
			Assert.Equal(5, view.CaretColumn);

			Assert.False(view.GoToLine(0));
			Assert.False(view.GoToLine(102));
			Assert.False(view.GoToLine(40, 0));
			Assert.Equal(40, view.CaretLine);
		}
		finally
		{
			try { window.Close(); } catch { }
			Dispatcher.UIThread.RunJobs();
		}
	}

	[AvaloniaFact]
	public async Task CodeDocumentView_CtrlG_OpensGoToLineDialog_ValidatesAndMovesCaret()
	{
		using var session = new TestSession();
		var doc = await session.OpenTaskBoardAsync();
		Assert.True(doc.LineCount > 45);
		var view = session.GetDocumentView();
		var code = session.GetCodeView();
		code.Focus();
		Dispatcher.UIThread.RunJobs();

		session.Window.KeyPress(Key.G, RawInputModifiers.Control, PhysicalKey.None, null);
		ForceRender(session.Window);
		var dialog = view.ActiveGoToLineDialog;
		Assert.NotNull(dialog);

		// Invalid inputs are rejected and keep the dialog open.
		dialog!.InputText = "abc";
		Assert.False(dialog.TryAccept());
		Assert.False(dialog.Accepted);
		Assert.NotNull(dialog.ValidationError);
		Assert.Contains("Invalid line", dialog.ValidationError);

		dialog.InputText = "";
		Assert.False(dialog.TryAccept());
		Assert.Equal(GoToLineParser.EmptyInputMessage, dialog.ValidationError);

		dialog.InputText = "0";
		Assert.False(dialog.TryAccept());
		Assert.False(dialog.Accepted);

		dialog.InputText = "40";
		Assert.True(dialog.TryAccept());
		Assert.True(dialog.Accepted);
		ForceRender(session.Window);
		Assert.Null(view.ActiveGoToLineDialog);
		Assert.Equal(40, code.CaretLine);

		// Reopen and jump to line 40, column 5 explicitly.
		session.Window.KeyPress(Key.G, RawInputModifiers.Control, PhysicalKey.None, null);
		ForceRender(session.Window);
		var dialog2 = view.ActiveGoToLineDialog;
		Assert.NotNull(dialog2);
		dialog2!.InputText = "40,5";
		Assert.True(dialog2.TryAccept());
		ForceRender(session.Window);
		Assert.Equal(40, code.CaretLine);
		int lineLength = doc.Highlighted.Lines[39].Length;
		Assert.Equal(Math.Min(5, lineLength), code.CaretColumn);
	}

	// ---------------------------------------------------------------------
	// Hover tooltips
	// ---------------------------------------------------------------------

	[AvaloniaFact]
	public async Task CodeDocumentView_SymbolTooltip_ResolvesFieldsMethodsAndLocals()
	{
		using var session = new TestSession();
		var doc = await session.OpenTaskBoardAsync();
		var view = session.GetDocumentView();
		var code = session.GetCodeView();
		Assert.NotNull(code.SymbolTooltipProvider);

		var fieldPos = FindPosition(doc.Text, "_repository.AddAsync", 0, 0);
		var fieldInfo = view.BuildSymbolTooltip(fieldPos.Line, fieldPos.Column);
		Assert.NotNull(fieldInfo);
		Assert.Contains("_repository", fieldInfo!.Header);
		Assert.Equal("field", fieldInfo.Kind);
		Assert.Contains("TaskBoard", fieldInfo.ContainingType);
		Assert.Contains("_repository", fieldInfo.FullName);
		Assert.NotEqual(0, fieldInfo.Token);
		Assert.Contains("Ctrl+Click", fieldInfo.Hint);
		var fieldText = view.GetTooltipForPosition(fieldPos.Line, fieldPos.Column);
		Assert.NotNull(fieldText);
		Assert.Contains("field", fieldText);
		Assert.Contains("Token: 0x", fieldText);
		Assert.Contains("Ctrl+Click to go to definition", fieldText);

		var classifyPos = FindPosition(doc.Text, "Classify(", 0, 0);
		var methodInfo = view.BuildSymbolTooltip(classifyPos.Line, classifyPos.Column);
		Assert.NotNull(methodInfo);
		Assert.Equal("method", methodInfo!.Kind);
		Assert.Contains("Classify", methodInfo.Header);
		Assert.Contains("Classify", methodInfo.FullName);
		Assert.Contains("TaskBoard", methodInfo.ContainingType);
		Assert.NotEqual(0, methodInfo.Token);
		Assert.Contains("Ctrl+Click to go to definition", methodInfo.Text);

		var localPos = FindPosition(doc.Text, "items.CompletionRatio", 0, 0);
		var localInfo = view.BuildSymbolTooltip(localPos.Line, localPos.Column);
		Assert.NotNull(localInfo);
		Assert.Equal("items", localInfo!.Header);
		Assert.Contains("local", localInfo.Kind);
		Assert.True(localInfo.DeclarationLine > 0);
		Assert.Contains("items", localInfo.DeclarationText);
		Assert.Contains("Ctrl+Click to go to declaration", localInfo.Text);

		// CodeView uses the view's provider and can open/inspect the popup state.
		var viaView = code.GetTooltipForPosition(fieldPos.Line, fieldPos.Column);
		Assert.NotNull(viaView);
		Assert.Equal("field", viaView!.Kind);
		Assert.True(code.TryShowSymbolTooltip(fieldPos.Line, fieldPos.Column));
		ForceRender(session.Window);
		Assert.NotNull(code.ActiveTooltip);
		Assert.True(code.IsSymbolTooltipOpen);
		code.HideSymbolTooltip();
		ForceRender(session.Window);
		Assert.Null(code.ActiveTooltip);
		Assert.False(code.IsSymbolTooltipOpen);
	}

	[AvaloniaFact]
	public async Task CodeView_HoverTooltip_StaysOpenWithinSameWord_AndSwitchesSymbolsCleanly()
	{
		using var session = new TestSession();
		var doc = await session.OpenTaskBoardAsync();
		var code = session.GetCodeView();
		var window = session.Window;
		var fieldPos = FindPosition(doc.Text, "_repository.AddAsync", 2, 0);
		code.ScrollToLine(fieldPos.Line, center: true);
		ForceRender(window);
		var origin = code.TranslatePoint(new Point(0, 0), window) ?? throw new InvalidOperationException("CodeView not in visual tree.");
		Point PointFor(int line, int column) => origin + code.GetPointForPosition(line, column);

		Assert.True(code.TryShowSymbolTooltip(fieldPos.Line, fieldPos.Column));
		ForceRender(window);
		var fieldHeader = code.ActiveTooltip!.Header;
		Assert.Contains("_repository", fieldHeader);

		// Small pointer jitter within the same word must not dismiss the tooltip.
		window.MouseMove(PointFor(fieldPos.Line, fieldPos.Column + 3), RawInputModifiers.None);
		Dispatcher.UIThread.RunJobs();
		Assert.True(code.IsSymbolTooltipOpen, "Tooltip closed while the pointer stayed on the same symbol.");
		Assert.Equal(fieldHeader, code.ActiveTooltip?.Header);

		// Moving to another symbol dismisses the old tooltip immediately.
		var methodPos = FindPosition(doc.Text, "_repository.AddAsync", 13, 0);
		window.MouseMove(PointFor(methodPos.Line, methodPos.Column), RawInputModifiers.None);
		Dispatcher.UIThread.RunJobs();
		Assert.False(code.IsSymbolTooltipOpen, "Old tooltip stayed open after moving to a different symbol.");

		// The new symbol's tooltip can then be opened and has the new header.
		Assert.True(code.TryShowSymbolTooltip(methodPos.Line, methodPos.Column));
		ForceRender(window);
		Assert.Contains("AddAsync", code.ActiveTooltip!.Header);
		code.HideSymbolTooltip();
	}

	[AvaloniaFact]
	public void CodeView_GlyphTooltip_SurvivesPointerExitAndReturnToGlyph()
	{
		ThemeManager.Apply(ThemeKind.Dark);
		var view = new CodeView {
			Document = HighlightedDocument.Create("    alpha beta\n    gamma delta\n", CodeLanguage.CSharp),
			GlyphMarkers = new[] { new CodeGlyphMarker(1, CodeGlyphKind.BreakpointEnabled, "Breakpoint at line 1") },
			FontSize = 13,
		};
		var window = new Window {
			Content = new Border { Padding = new Thickness(24), Child = view },
			Width = 560,
			Height = 320,
		};
		window.Show();
		ForceRender(window);
		try {
			var origin = view.TranslatePoint(new Point(0, 0), window) ?? throw new InvalidOperationException("CodeView not in visual tree.");
			Assert.True(view.TryShowGlyphTooltip(1));
			ForceRender(window);
			Assert.True(view.IsGlyphTooltipOpen);

			// Moving the pointer outside the view (toward the popup) must not close the glyph
			// popup immediately; the hide timer owns the grace period.
			window.MouseMove(new Point(2, 2), RawInputModifiers.None);
			Dispatcher.UIThread.RunJobs();
			Assert.True(view.IsGlyphTooltipOpen, "Glyph tooltip closed immediately when the pointer left the glyph view.");

			// Returning to the same glyph while the popup is open keeps the popup instead of
			// closing and restarting the hover delay.
			var glyphPoint = origin + view.GetGlyphMarginPoint(1);
			window.MouseMove(glyphPoint, RawInputModifiers.None);
			Dispatcher.UIThread.RunJobs();
			Assert.True(view.IsGlyphTooltipOpen, "Glyph tooltip closed when returning to the same glyph.");

			view.HideGlyphTooltip();
			Assert.False(view.IsGlyphTooltipOpen);
		}
		finally {
			window.Close();
			Dispatcher.UIThread.RunJobs();
		}
	}

	// ---------------------------------------------------------------------
	// Find bar options
	// ---------------------------------------------------------------------

	[Fact]
	public void FindOptions_WholeWordRegexIncrementalAndNoMatchStatus()
	{
		using var workspace = new AssemblyWorkspace();
		var assembly = workspace.LoadAssembly(SampleAssemblyPath);
		var typeNode = assembly.FindTypeNode("DnSpy.SampleLibrary.TaskBoard")!;
		var doc = CreateSyntheticDocument("Notify NotifyAsync AddWidget AddValue\n", assembly, typeNode);

		doc.FindQuery = "Notify";
		Assert.Equal(2, doc.Matches.Count);
		Assert.Equal("1 of 2", doc.FindStatus);

		doc.FindWholeWord = true;
		Assert.Single(doc.Matches);
		Assert.Equal("1 of 1", doc.FindStatus);
		Assert.Equal(0, doc.Matches[0].Line);
		Assert.Equal(0, doc.Matches[0].Column);

		doc.FindWholeWord = false;
		doc.FindQuery = "notify";
		Assert.Equal(2, doc.Matches.Count);
		doc.FindMatchCase = true;
		Assert.Empty(doc.Matches);
		Assert.Equal("No results", doc.FindStatus);
		doc.FindMatchCase = false;

		doc.FindUseRegex = true;
		doc.FindQuery = @"Add[A-Z]\w+";
		Assert.Equal(2, doc.Matches.Count);
		Assert.Equal(19, doc.Matches[0].Start);
		Assert.Equal(9, doc.Matches[0].Length);

		doc.FindQuery = "Widget";
		Assert.Single(doc.Matches);

		doc.FindQuery = "definitely-not-present";
		Assert.Empty(doc.Matches);
		Assert.Equal("No results", doc.FindStatus);

		// Incremental updates and next/previous wrap.
		doc.FindUseRegex = false;
		doc.OpenIncrementalSearch("Notify");
		Assert.True(doc.IsFindVisible);
		Assert.False(doc.FindWholeWord);
		Assert.Equal("1 of 2", doc.FindStatus);
		doc.FindNext();
		Assert.StartsWith("2 of 2", doc.FindStatus);
		doc.FindNext();
		Assert.StartsWith("1 of 2", doc.FindStatus);
		doc.FindPrevious();
		Assert.StartsWith("2 of 2", doc.FindStatus);
	}

	[AvaloniaFact]
	public async Task CodeDocumentView_FindBar_HasWholeWordAndRegexOptions_AndCtrlIFocusesFind()
	{
		using var session = new TestSession();
		var doc = await session.OpenTaskBoardAsync();
		var view = session.GetDocumentView();
		var code = session.GetCodeView();

		doc.OpenFind("Notify");
		ForceRender(session.Window);
		var checkBoxes = session.Window.GetVisualDescendants().OfType<CheckBox>().ToList();
		var wholeWord = checkBoxes.FirstOrDefault(c => (c.Content as string) == "Whole word");
		var regex = checkBoxes.FirstOrDefault(c => (c.Content as string) == "Regex");
		Assert.NotNull(wholeWord);
		Assert.NotNull(regex);
		Assert.True(wholeWord!.IsVisible);
		Assert.True(regex!.IsVisible);

		wholeWord.IsChecked = true;
		ForceRender(session.Window);
		Assert.True(doc.FindWholeWord);
		regex.IsChecked = true;
		ForceRender(session.Window);
		Assert.True(doc.FindUseRegex);
		doc.FindQuery = "Classify|Notify";
		Assert.NotEmpty(doc.Matches);
		regex.IsChecked = false;
		wholeWord.IsChecked = false;
		ForceRender(session.Window);
		Assert.False(doc.FindWholeWord);
		Assert.False(doc.FindUseRegex);

		doc.CloseFind();
		ForceRender(session.Window);
		Assert.False(doc.IsFindVisible);

		// Ctrl+I opens the find bar (live/type-ahead) via MainWindow's shortcut.
		code.Focus();
		Dispatcher.UIThread.RunJobs();
		session.Window.KeyPress(Key.I, RawInputModifiers.Control, PhysicalKey.None, null);
		ForceRender(session.Window);
		Assert.True(doc.IsFindVisible);
		var findBox = session.Window.GetVisualDescendants().OfType<TextBox>().FirstOrDefault(t => t.Name == "FindBox");
		Assert.NotNull(findBox);
		Assert.True(findBox!.IsVisible);
		findBox.Text = "Classify";
		ForceRender(session.Window);
		Assert.Equal("Classify", doc.FindQuery);
		Assert.NotEmpty(doc.Matches);
		CapturePng(session.Window, "viewer-find-options");
		_ = view;
	}

	// ---------------------------------------------------------------------
	// Zoom and current-line highlight
	// ---------------------------------------------------------------------

	[AvaloniaFact]
	public void CodeView_Zoom_ChangesEffectiveFontSize_AndShortcutsWork()
	{
		var window = new Window { Width = 900, Height = 500 };
		var view = new CodeView
		{
			Document = HighlightedDocument.Create("line one\nline two\nline three", CodeLanguage.CSharp),
			FontSize = 14,
		};
		window.Content = view;
		try
		{
			window.Show();
			ForceRender(window);
			double initial = view.EffectiveFontSize;
			Assert.Equal(100, view.ZoomLevel);
			Assert.Equal(14, initial, 3);
			double initialLineHeight = view.LineHeight;

			view.ZoomIn();
			Assert.Equal(110, view.ZoomLevel);
			Assert.True(view.EffectiveFontSize > initial);
			Assert.True(view.LineHeight > initialLineHeight);

			view.ZoomOut();
			Assert.Equal(100, view.ZoomLevel);
			Assert.Equal(initial, view.EffectiveFontSize, 3);

			view.ZoomOut();
			Assert.Equal(91, view.ZoomLevel);
			Assert.True(view.EffectiveFontSize < initial);

			view.SetZoom(200);
			Assert.Equal(200, view.ZoomLevel);
			Assert.Equal(initial * 2, view.EffectiveFontSize, 3);

			view.ResetZoom();
			Assert.Equal(100, view.ZoomLevel);
			Assert.Equal(initial, view.EffectiveFontSize, 3);

			view.SetZoom(1);
			Assert.Equal(CodeView.MinZoomLevel, view.ZoomLevel);
			view.SetZoom(9999);
			Assert.Equal(CodeView.MaxZoomLevel, view.ZoomLevel);
			view.ResetZoom();

			var before = CapturePng(window, "viewer-zoom-100");
			view.Focus();
			Dispatcher.UIThread.RunJobs();
			window.KeyPress(Key.OemPlus, RawInputModifiers.Control, PhysicalKey.None, null);
			ForceRender(window);
			Assert.Equal(110, view.ZoomLevel);
			var zoomed = CapturePng(window, "viewer-zoom-110");
			Assert.False(before.AsSpan().SequenceEqual(zoomed));

			window.KeyPress(Key.OemMinus, RawInputModifiers.Control, PhysicalKey.None, null);
			ForceRender(window);
			Assert.Equal(100, view.ZoomLevel);
			window.KeyPress(Key.OemPlus, RawInputModifiers.Control, PhysicalKey.None, null);
			window.KeyPress(Key.D0, RawInputModifiers.Control, PhysicalKey.None, null);
			ForceRender(window);
			Assert.Equal(100, view.ZoomLevel);
			Assert.Equal(initial, view.EffectiveFontSize, 3);
		}
		finally
		{
			try { window.Close(); } catch { }
			Dispatcher.UIThread.RunJobs();
		}
	}

	[AvaloniaFact]
	public void CodeView_HighlightCurrentLine_DefaultOnAndToggleable()
	{
		var window = new Window { Width = 700, Height = 300 };
		var view = new CodeView
		{
			Document = HighlightedDocument.Create("first line\nsecond line\nthird line", CodeLanguage.CSharp),
		};
		window.Content = view;
		try
		{
			window.Show();
			ForceRender(window);
			Assert.True(view.HighlightCurrentLine);

			var on = CapturePng(window, "viewer-current-line-on");
			view.HighlightCurrentLine = false;
			ForceRender(window);
			var off = CapturePng(window, "viewer-current-line-off");
			Assert.False(on.AsSpan().SequenceEqual(off));
			view.HighlightCurrentLine = true;
			ForceRender(window);
			Assert.True(view.HighlightCurrentLine);
		}
		finally
		{
			try { window.Close(); } catch { }
			Dispatcher.UIThread.RunJobs();
		}
	}
}
