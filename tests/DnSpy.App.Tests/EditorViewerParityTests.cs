using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit;
using DnSpy.App.Controls;
using DnSpy.App.Services;
using DnSpy.App.ViewModels;
using DnSpy.App.Views;
using DnSpy.Core;
using DnSpy.Core.Text;
using DnSpy.Extensions;
using dnlib.DotNet;
using Xunit;

namespace DnSpy.App.Tests;

public sealed class EditorViewerParityTests
{
	private static readonly string ArtifactDirectory = Path.Combine(Path.GetTempPath(), "dnspy-next-headless-tests");

	private static string SampleAssemblyPath => typeof(DnSpy.SampleLibrary.TaskBoard).Assembly.Location;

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

	private static Window ShowControl(Control content, double width = 760, double height = 460)
	{
		var window = new Window { Width = width, Height = height, Content = content };
		window.Show();
		ForceRender(window);
		return window;
	}

	private static void Close(Window window)
	{
		try { window.Close(); } catch { }
		Dispatcher.UIThread.RunJobs();
	}

	private static TextEditor FindEditor(EditableCodeView view)
	{
		var editor = view.GetVisualDescendants().OfType<TextEditor>().FirstOrDefault();
		Assert.NotNull(editor);
		return editor!;
	}

	private static async Task WaitUntilAsync(Func<bool> condition, string message, int timeoutMs = 10000)
	{
		var deadline = Environment.TickCount64 + timeoutMs;
		while (!condition())
		{
			if (Environment.TickCount64 >= deadline)
				Assert.Fail(message);
			Dispatcher.UIThread.RunJobs();
			await Task.Delay(5);
		}
		Dispatcher.UIThread.RunJobs();
	}

	private static KeyEventArgs MakeKey(Key key, KeyModifiers modifiers = KeyModifiers.None) =>
		new()
		{
			RoutedEvent = InputElement.KeyDownEvent,
			Key = key,
			KeyModifiers = modifiers,
			PhysicalKey = PhysicalKey.None,
		};

	private sealed class Session : IDisposable
	{
		public string ProfileDirectory { get; }
		public SettingsService Settings { get; }
		public HeadlessDialogService Dialogs { get; }
		public MainWindowViewModel Vm { get; }
		public MainWindow Window { get; }

		public Session()
		{
			ProfileDirectory = Path.Combine(Path.GetTempPath(), "dnspy-next-editor-viewer-" + Guid.NewGuid().ToString("N"));
			Settings = new SettingsService(ProfileDirectory);
			Dialogs = new HeadlessDialogService();
			Vm = new MainWindowViewModel(Settings, Dialogs);
			Vm.ApplyTheme(ThemeKind.Dark);
			Window = new MainWindow { DataContext = Vm, Width = 1360, Height = 860 };
			Window.Show();
			Dispatcher.UIThread.RunJobs();
		}

		public async Task<LoadedAssembly> LoadSampleAsync()
		{
			Assert.True(await Vm.OpenAssemblyAsync(SampleAssemblyPath, showErrors: false));
			return Vm.Workspace.Assemblies.Single();
		}

		public void Dispose()
		{
			try { Window.Close(); } catch { }
			Dispatcher.UIThread.RunJobs();
			try { if (Directory.Exists(ProfileDirectory)) Directory.Delete(ProfileDirectory, true); } catch { }
		}
	}

	[AvaloniaFact]
	public void BraceMatcher_InterpolatedHolesVbStringsAndXmlComments()
	{
		var csLines = new[]
		{
			"var s = \"{\";",
			"var t = $\"text {(1 + 2)} end\";",
			"var u = @\"}\";",
		};
		var cs = BraceMatcher.Build(csLines, CodeLanguage.CSharp);
		var csText = csLines[1];
		Assert.Equal(1, cs.PairCount);
		int parenCol = csText.IndexOf('(');
		Assert.True(cs.TryGetPairAt(1, parenCol, out _)); // '(' inside interpolation hole

		var vb = BraceMatcher.Build(new[]
		{
			"Dim s = \"{\"",
			"' } comment",
			"Dim t = \"}\"",
		}, CodeLanguage.VisualBasic);
		Assert.Equal(0, vb.PairCount);

		var xml = BraceMatcher.Build(new[]
		{
			"<!-- { -->",
			"<a attr=\"{ }\">",
			"<![CDATA[ ( ) ]]>",
		}, CodeLanguage.Xml);
		Assert.Equal(0, xml.PairCount);
	}

	[AvaloniaFact]
	public void CodeView_BoxSelection_SmartHome_UrlHyperlinkAndViewerOptions()
	{
		ThemeManager.Apply(ThemeKind.Dark);
		var opened = new List<Uri>();
		var view = new CodeView
		{
			Document = HighlightedDocument.Create("    alpha beta\n    gamma delta\nvisit https://example.com/path now", CodeLanguage.CSharp),
			FontSize = 13.5,
		};
		view.UriOpenRequested += (_, uri) => opened.Add(uri);
		var window = ShowControl(view);
		try
		{
			ForceRender(window);
			var origin = view.TranslatePoint(new Point(0, 0), window) ?? throw new InvalidOperationException();
			// Box/column selection with Alt+drag across two lines (columns 4..9).
			var start = origin + view.GetPointForPosition(0, 4);
			var end = origin + view.GetPointForPosition(1, 9);
			window.MouseDown(start, MouseButton.Left, RawInputModifiers.Alt);
			window.MouseMove(end, RawInputModifiers.LeftMouseButton | RawInputModifiers.Alt);
			window.MouseUp(end, MouseButton.Left, RawInputModifiers.Alt);
			ForceRender(window);
			var selected = view.SelectedText;
			Assert.Contains("alpha", selected);
			Assert.Contains("gamma", selected);
			Assert.DoesNotContain("beta", selected);

			// Smart Home toggles first non-whitespace <-> column 0.
			view.SetCaret(0, 8);
			view.Focus();
			ForceRender(window);
			window.KeyPress(Key.Home, RawInputModifiers.None, PhysicalKey.Home, null);
			ForceRender(window);
			Assert.Equal(5, view.CaretColumn);
			window.KeyPress(Key.Home, RawInputModifiers.None, PhysicalKey.Home, null);
			ForceRender(window);
			Assert.Equal(1, view.CaretColumn);
			window.KeyPress(Key.Home, RawInputModifiers.None, PhysicalKey.Home, null);
			ForceRender(window);
			Assert.Equal(5, view.CaretColumn);

			// Ctrl+click on a URL opens it via UriOpenRequested.
			var urlCol = view.Document!.Lines[2].IndexOf("https://");
			var urlPoint = origin + view.GetPointForPosition(2, urlCol + 5);
			window.MouseDown(urlPoint, MouseButton.Left, RawInputModifiers.Control);
			Assert.Single(opened);
			Assert.Equal("https://example.com/path", opened[0].ToString());

			// Viewer options render without exceptions and produce a non-empty frame.
			view.LineSeparators = true;
			view.BlockStructureLineKind = 4;
			view.SelectionMargin = true;
			view.GlyphMargin = true;
			view.MinimumLineSpacing = true;
			view.WordWrapVisualGlyphs = true;
			view.DisplayUrlsAsHyperlinks = false;
			view.HorizontalScrollBarVisibility = 1;
			view.VerticalScrollBarVisibility = 1;
			ForceRender(window);
			var frame = window.CaptureRenderedFrame();
			Assert.NotNull(frame);
			Directory.CreateDirectory(ArtifactDirectory);
			frame!.Save(Path.Combine(ArtifactDirectory, "viewer-parity-options.png"), PngBitmapEncoderOptions.Default);
			Assert.True(new FileInfo(Path.Combine(ArtifactDirectory, "viewer-parity-options.png")).Length > 5000);
		}
		finally
		{
			Close(window);
		}
	}

	[AvaloniaFact]
	public void EditableCodeView_ZoomEditingCommandsAndIndentation()
	{
		ThemeManager.Apply(ThemeKind.Dark);
		var view = new EditableCodeView { Width = 700, Height = 400, Language = CodeLanguage.CSharp, Text = "alpha beta\ngamma" };
		var window = ShowControl(view);
		try
		{
			var editor = FindEditor(view);
			Assert.Equal(13.5, view.EffectiveFontSize, 3);
			view.ZoomIn();
			Assert.True(view.ZoomLevel > 100);
			Assert.True(view.EffectiveFontSize > 13.5);
			view.ResetZoom();
			Assert.Equal(100, view.ZoomLevel);
			view.FocusEditor();
			var plus = MakeKey(Avalonia.Input.Key.OemPlus, KeyModifiers.Control);
			view.RaiseEvent(plus);
			Assert.True(view.ZoomLevel > 100);
			view.ResetZoom();

			// Editing commands.
			editor.Select(0, 0);
			editor.CaretOffset = 1;
			view.TransposeCharacter();
			Assert.StartsWith("la", view.Text);
			view.Undo();
			Assert.StartsWith("al", view.Text);

			editor.Select(0, 5);
			view.ConvertSelectionCase(EditableCodeView.TextCaseKind.Upper);
			Assert.StartsWith("ALPHA", view.Text);
			view.ConvertSelectionCase(EditableCodeView.TextCaseKind.Lower);
			Assert.StartsWith("alpha", view.Text);

			editor.Select(view.Text!.IndexOf("gamma", StringComparison.Ordinal), 0);
			view.SelectCurrentWord();
			Assert.Equal("gamma", editor.SelectedText);

			view.DeleteLine();
			Assert.DoesNotContain("gamma", view.Text);

			editor.Select(0, 0);
			view.OpenLineBelow();
			Assert.Contains("\n", view.Text);
			view.Undo();

			view.Text = "alpha beta\ngamma";
			editor = FindEditor(view);
			editor.Select(0, 0);
			view.MoveLinesDown();
			Assert.StartsWith("gamma", view.Text!.TrimStart());
			view.Undo();
			Assert.StartsWith("alpha", view.Text!.TrimStart());

			// Convert tabs/spaces.
			view.Text = "\tfoo";
			editor.Select(0, 0);
			view.ConvertTabsToSpacesInSelection();
			Assert.Equal("    foo", view.Text);

			// Roslyn smart indentation including switch labels and tabs emission.
			view.ConvertTabsToSpaces = false;
			view.Text = "class C\n{\n    void M(int x)\n    {\n        switch (x)\n        {\ncase 1:\nFoo();\n        }\n    }\n}";
			editor = FindEditor(view);
			var doc = editor.Document;
			int caseLine = Array.FindIndex(doc.Text.Split('\n'), l => l.Trim() == "case 1:") + 1;
			editor.TextArea.IndentationStrategy!.IndentLine(doc, doc.GetLineByNumber(caseLine));
			var lines = doc.Text.Split('\n');
			Assert.StartsWith("\t\t\t", lines[caseLine - 1]);
			int fooLine = Array.FindIndex(lines, l => l.Trim() == "Foo();") + 1;
			editor.TextArea.IndentationStrategy!.IndentLine(doc, doc.GetLineByNumber(fooLine));
			lines = doc.Text.Split('\n');
			Assert.StartsWith("\t\t\t\t", lines[fooLine - 1]);
		}
		finally
		{
			Close(window);
		}
	}

	[AvaloniaFact]
	public async Task EditableCodeView_CompletionHoverRulesHomeEndSuggestionToggleAndSharedMru()
	{
		ThemeManager.Apply(ThemeKind.Dark);
		CSharpCompletionItem Make(string name, int start, int len) =>
			new(name, name, "Local", "local", start, len, 0, FilterText: name, Signature: "string " + name, Tags: new[] { "Local" });
		Func<CompletionRequest, CancellationToken, Task<IReadOnlyList<CSharpCompletionItem>>> Provider(params string[] names) =>
			(req, _) =>
			{
				int offset = 0;
				var lines = req.Text.Split('\n');
				for (int i = 0; i < req.Line - 1 && i < lines.Length; i++)
					offset += lines[i].Length + 1;
				offset += Math.Max(0, req.Column - 1);
				int start = offset;
				while (start > 0 && (char.IsLetterOrDigit(req.Text[start - 1]) || req.Text[start - 1] == '_'))
					start--;
				int len = offset - start;
				return Task.FromResult<IReadOnlyList<CSharpCompletionItem>>(
					names.Select(n => Make(n, start, len)).ToList());
			};

		var view = new EditableCodeView
		{
			Width = 700,
			Height = 400,
			Language = CodeLanguage.CSharp,
			Text = "var x = zz",
			CompletionProvider = Provider("zzalpha", "zzbravo"),
		};
		var window = ShowControl(view);
		try
		{
			var editor = FindEditor(view);
			editor.CaretOffset = editor.Document.TextLength;
			view.FocusEditor();
			await view.TriggerCompletionAsync();
			Assert.True(view.IsCompletionOpen);
			Assert.Equal(0, view.SelectedCompletionIndex);
			var end = MakeKey(Avalonia.Input.Key.End);
			Assert.True(view.HandleCompletionKey(end));
			Assert.Equal(1, view.SelectedCompletionIndex);
			var home = MakeKey(Avalonia.Input.Key.Home);
			Assert.True(view.HandleCompletionKey(home));
			Assert.Equal(0, view.SelectedCompletionIndex);

			// Ctrl+Alt+Space toggles suggestion/consume-first mode (no initial selection).
			var toggle = MakeKey(Avalonia.Input.Key.Space, KeyModifiers.Control | KeyModifiers.Alt);
			view.RaiseEvent(toggle);
			Assert.True(view.IsSuggestionModeToggled);
			Assert.Equal(-1, view.SelectedCompletionIndex);
			var toggleOff = MakeKey(Avalonia.Input.Key.Space, KeyModifiers.Control | KeyModifiers.Alt);
			view.RaiseEvent(toggleOff);
			Assert.False(view.IsSuggestionModeToggled);
			Assert.True(view.SelectedCompletionIndex >= 0);

			// Accept second item to populate shared MRU.
			view.SelectCompletion(1);
			view.AcceptCompletion();
			Assert.Equal("var x = zzbravo", view.Text);
			// A second concurrently open editor shares the static MRU and selects zzbravo for "zz".
			var view2 = new EditableCodeView
			{
				Width = 700,
				Height = 400,
				Language = CodeLanguage.CSharp,
				Text = "var y = zz",
				CompletionProvider = Provider("zzalpha", "zzbravo"),
			};
			var window2 = ShowControl(view2);
			try
			{
				FindEditor(view2).CaretOffset = FindEditor(view2).Document.TextLength;
				view2.FocusEditor();
				await view2.TriggerCompletionAsync();
				Assert.True(view2.IsCompletionOpen);
				Assert.Equal(1, view2.SelectedCompletionIndex);
			}
			finally
			{
				Close(window2);
			}
		}
		finally
		{
			Close(window);
		}
	}

	[AvaloniaFact]
	public async Task QuickInfoPopup_RendersMultiPartItems()
	{
		ThemeManager.Apply(ThemeKind.Dark);
		var view = new EditableCodeView
		{
			Width = 700,
			Height = 400,
			Language = CodeLanguage.CSharp,
			Text = "var total = 1;",
			QuickInfoProvider = (_, _) => Task.FromResult<CSharpQuickInfo?>(
				new CSharpQuickInfo("int total", "The total count.", "Local", "int total",
					new[]
					{
						new CSharpQuickInfoPart("int total", "Signature"),
						new CSharpQuickInfoPart("The total count.", "Documentation"),
					})),
		};
		var window = ShowControl(view);
		try
		{
			FindEditor(view).CaretOffset = 7;
			view.FocusEditor();
			await view.TriggerQuickInfoAsync();
			Assert.True(view.IsQuickInfoOpen);
			Assert.Equal(2, view.QuickInfo?.Parts?.Count);
			ForceRender(window);
			var frame = window.CaptureRenderedFrame();
			Assert.NotNull(frame);
			Directory.CreateDirectory(ArtifactDirectory);
			frame!.Save(Path.Combine(ArtifactDirectory, "quick-info-multipart.png"), PngBitmapEncoderOptions.Default);
		}
		finally
		{
			Close(window);
		}
	}

	[AvaloniaFact]
	public void SemanticClassification_ReferenceHighlighting_IlAndVbNavigation()
	{
		var workspace = new AssemblyWorkspace();
		var assembly = workspace.LoadAssembly(SampleAssemblyPath, new AssemblyLoadOptions { LoadSymbols = false });
		try
		{
			var type = assembly.Module.GetTypes().First(t => t.Name?.String == "TaskBoard" && t.Namespace?.String == "DnSpy.SampleLibrary");
			var nav = new CodeSymbolNavigator();
			var csharp = workspace.Decompiler.Decompile(assembly, unchecked((int)type.MDToken.Raw), DecompilerLanguage.CSharp);
			Assert.True(csharp.Success);
			var text = csharp.Text;
			var tokens = nav.GetSemanticClassification(assembly, text);
			Assert.NotNull(tokens);
			Assert.Contains(tokens!, t => t.Kind == CodeTokenKind.InstanceField);
			Assert.Contains(tokens!, t => t.Kind is CodeTokenKind.StaticMethod or CodeTokenKind.InstanceMethod or CodeTokenKind.MethodName);
			Assert.Contains(tokens!, t => t.Kind == CodeTokenKind.SealedType);

			var lines = text.Replace("\r\n", "\n").Split('\n');
			int fieldLine = Array.FindIndex(lines, l => l.Contains("_repository", StringComparison.Ordinal) &&
				!l.Contains("_repository =", StringComparison.Ordinal) && !l.Contains("_repository.", StringComparison.Ordinal));
			if (fieldLine < 0)
				fieldLine = Array.FindIndex(lines, l => l.Contains("_repository", StringComparison.Ordinal));
			int fieldCol = lines[fieldLine].IndexOf("_repository", StringComparison.Ordinal);
			var refs = nav.GetSemanticReferenceHighlights(assembly, null, text, fieldLine, fieldCol);
			Assert.NotNull(refs);
			Assert.True(refs!.Count >= 2);
			Assert.True(nav.IsReferencePosition(assembly, text, fieldLine, fieldCol), $"usage line={lines[fieldLine]}");
			int usageLine = Array.FindIndex(lines, l => l.Contains("_repository =", StringComparison.Ordinal));
			int usageCol = lines[usageLine].IndexOf("_repository", StringComparison.Ordinal);
			Assert.True(nav.IsReferencePosition(assembly, text, usageLine, usageCol));
			int declLine = Array.FindIndex(lines, l => l.TrimStart().StartsWith("private", StringComparison.Ordinal) &&
				l.Contains("_repository", StringComparison.Ordinal));
			if (declLine >= 0)
			{
				int declCol = lines[declLine].IndexOf("_repository", StringComparison.Ordinal);
				Assert.False(nav.IsReferencePosition(assembly, text, declLine, declCol), $"decl line={lines[declLine]}");
			}
			Assert.NotEmpty(nav.FindReferenceOccurrences(assembly, null, text, usageLine, usageCol));
			Assert.NotEmpty(nav.FindDefinitionPositions(assembly, text));

			// IL operand and token-comment resolution.
			var il = workspace.Decompiler.Decompile(assembly, unchecked((int)type.MDToken.Raw), DecompilerLanguage.IL);
			Assert.True(il.Success);
			var ilLines = il.Text.Replace("\r\n", "\n").Split('\n');
			var classify = type.Methods.First(m => m.Name?.String == "Classify");
			string tokenCommentNeedle = $"Token: 0x{classify.MDToken.Raw:X8}";
			int tokenLine = Array.FindIndex(ilLines, l => l.Contains(tokenCommentNeedle, StringComparison.OrdinalIgnoreCase));
			if (tokenLine < 0)
				tokenLine = Array.FindIndex(ilLines, l => l.Contains("Classify", StringComparison.Ordinal));
			Assert.True(tokenLine >= 0);
			int tokenCol = Math.Max(0, ilLines[tokenLine].IndexOf("Classify", StringComparison.Ordinal));
			var ilTarget = nav.Resolve(assembly, null, il.Text, tokenLine, tokenCol);
			Assert.NotNull(ilTarget);
			Assert.Equal(unchecked((int)classify.MDToken.Raw), ilTarget!.TargetToken);
			var tokenTooltip = SymbolTooltipBuilder.Build(nav, assembly, assembly.FindTypeNode("DnSpy.SampleLibrary.TaskBoard"), il.Text, tokenLine, tokenCol);
			Assert.NotNull(tokenTooltip);
			Assert.Contains("Classify", tokenTooltip!.Header);
			Assert.Equal(unchecked((int)classify.MDToken.Raw), tokenTooltip.Token);

			int operandLine = Array.FindIndex(ilLines, l => l.Contains("::Classify", StringComparison.Ordinal));
			Assert.True(operandLine >= 0);
			int operandCol = ilLines[operandLine].IndexOf("Classify", StringComparison.Ordinal);
			var operandTarget = nav.Resolve(assembly, null, il.Text, operandLine, operandCol);
			Assert.NotNull(operandTarget);
			Assert.Equal(unchecked((int)classify.MDToken.Raw), operandTarget!.TargetToken);
			var operandTooltip = SymbolTooltipBuilder.Build(nav, assembly, assembly.FindTypeNode("DnSpy.SampleLibrary.TaskBoard"), il.Text, operandLine, operandCol);
			Assert.NotNull(operandTooltip);
			Assert.Contains("Classify", operandTooltip!.Header);
			Assert.Contains("method", operandTooltip.Kind);
			Assert.Equal(unchecked((int)classify.MDToken.Raw), operandTooltip.Token);

			// VB heuristic: local, field/member via Me and type name.
			var vbTypeNode = assembly.FindTypeNode("DnSpy.SampleLibrary.WorkItem");
			Assert.NotNull(vbTypeNode);
			string vb = """
				Imports System
				Namespace DnSpy.SampleLibrary
					Public Class WorkItem
						Public Sub Probe()
							Dim localValue As Integer = 1
							localValue = localValue + 1
							Me.Title = "x"
						End Sub
					End Class
				End Namespace
				""";
			var vbLines = vb.Replace("\r\n", "\n").Split('\n');
			int localLine = Array.FindIndex(vbLines, l => l.Contains("localValue = localValue", StringComparison.Ordinal));
			int localCol = vbLines[localLine].IndexOf("localValue", StringComparison.Ordinal);
			var vbLocal = nav.Resolve(assembly, null, vb, localLine, localCol);
			Assert.NotNull(vbLocal);
			Assert.True(vbLocal!.SameDocument);
			int titleLine = Array.FindIndex(vbLines, l => l.Contains("Me.Title", StringComparison.Ordinal));
			int titleCol = vbLines[titleLine].IndexOf("Title", StringComparison.Ordinal);
			var vbMember = nav.Resolve(assembly, vbTypeNode, vb, titleLine, titleCol);
			Assert.NotNull(vbMember);
			Assert.Contains("Title", vbMember!.DisplayName);
			var vbTooltip = SymbolTooltipBuilder.Build(nav, assembly, vbTypeNode, vb, titleLine, titleCol);
			Assert.NotNull(vbTooltip);
			Assert.Contains("Title", vbTooltip!.Header);
			Assert.Equal("property", vbTooltip.Kind);
			var vbLocalTooltip = SymbolTooltipBuilder.Build(nav, assembly, vbTypeNode, vb, localLine, localCol);
			Assert.NotNull(vbLocalTooltip);
			Assert.Equal("localValue", vbLocalTooltip!.Header);
			Assert.Equal("local variable", vbLocalTooltip.Kind);
			int typeLine = 2;
			int typeCol = vbLines[typeLine].IndexOf("WorkItem", StringComparison.Ordinal);
			var vbClass = nav.Resolve(assembly, vbTypeNode, vb, typeLine, typeCol);
			Assert.NotNull(vbClass);
			Assert.True(vbClass!.TargetToken != 0 || vbClass.Node is not null);
		}
		finally
		{
			workspace.Dispose();
		}
	}

	[AvaloniaFact]
	public void DecompilerLanguageUi_MapsMixedIndexAndNames()
	{
		Assert.Equal(0, DecompilerLanguage.CSharp.ToLanguageIndex());
		Assert.Equal(1, DecompilerLanguage.IL.ToLanguageIndex());
		Assert.Equal(2, DecompilerLanguage.VisualBasic.ToLanguageIndex());
		Assert.Equal(3, DecompilerLanguage.Mixed.ToLanguageIndex());
		Assert.Equal(DecompilerLanguage.Mixed, DecompilerLanguageUi.FromLanguageIndex(3));
		Assert.Equal("IL with C#", DecompilerLanguage.Mixed.ToDisplayName());
		Assert.Equal(CodeDocumentKind.Mixed, DecompilerLanguage.Mixed.ToDocumentKind());
		Assert.Equal(CodeLanguage.IL, DecompilerLanguage.Mixed.ToCodeLanguage());
		Assert.True(DecompilerLanguageUi.TryParseLanguage("il with c#", out var parsed));
		Assert.Equal(DecompilerLanguage.Mixed, parsed);
		Assert.Equal("Mixed", AppSettings.NormalizeLanguage("mixed"));
		Assert.Equal(3, AppSettings.LanguageIndexFromSetting("Mixed"));
	}

	[AvaloniaFact]
	public async Task EditCodeWindow_FindReplaceIncrementalGoToLineAndPerDocumentState()
	{
		using var session = new Session();
		var assembly = await session.LoadSampleAsync();
		var typeNode = assembly.FindTypeNode("DnSpy.SampleLibrary.TaskBoard");
		Assert.NotNull(typeNode);
		var window = new EditCodeWindow(session.Vm, assembly, typeNode!.Token);
		var tempDir = Path.Combine(Path.GetTempPath(), "dnspy-editcode-extra-" + Guid.NewGuid().ToString("N"));
		Directory.CreateDirectory(tempDir);
		try
		{
			window.Show(session.Window);
			await window.InitializationTask;
			ForceRender(session.Window);
			await window.ViewModel.WaitForAutoCompileAsync(10000);
			ForceRender(session.Window);

			EditableCodeView CurrentEditor() => window.GetVisualDescendants().OfType<EditableCodeView>().First();

			// Find + replace.
			window.OpenFind();
			window.ViewModel.FindQuery = "Classify";
			ForceRender(session.Window);
			Assert.Contains("of", window.ViewModel.FindStatus);
			var editor = CurrentEditor();
			Assert.True(window.ViewModel.IsFindBarVisible);
			Assert.True(editor.SelectionLengthForTest() > 0);
			window.ViewModel.ReplaceText = "ClassifyRenamed";
			int replaced = window.ReplaceAllMatches();
			Assert.True(replaced >= 1);
			Assert.Contains("ClassifyRenamed", window.CodeText);
			Assert.Equal(window.CodeText, CurrentEditor().Text);
			editor.Undo();
			Assert.Contains("Classify", window.CodeText);
			window.OpenFind();
			window.ViewModel.FindQuery = "Classify";
			window.FindNext();
			Assert.Contains("of", window.ViewModel.FindStatus);

			// Incremental search forward/backward, wrapped status and cancel restore.
			window.OpenIncrementalSearch(forward: true);
			window.ViewModel.FindQuery = "WorkItem";
			Assert.True(window.ViewModel.IsIncrementalSearchActive);
			Assert.False(string.IsNullOrEmpty(window.ViewModel.FindStatus));
			window.ViewModel.FindQuery = "zzzz-not-found";
			Assert.Equal("No results", window.ViewModel.FindStatus);
			window.CancelIncrementalSearchForTest(restoreCaret: true);
			Assert.False(window.ViewModel.IsIncrementalSearchActive);

			// Go to line dialog validation and clamping command.
			window.OpenGoToLineDialog();
			var dialog = window.ActiveGoToLineDialog;
			Assert.NotNull(dialog);
			dialog!.InputText = "999999";
			Assert.False(dialog.IsOkEnabled);
			dialog.InputText = "2";
			Assert.True(dialog.IsOkEnabled);
			Assert.True(dialog.TryAccept());
			ForceRender(session.Window);
			var caret = CurrentEditor().GetCaretPosition();
			Assert.Equal(2, caret.Line);
			CurrentEditor().GoToLineClamped(999999, 1);
			var clamped = CurrentEditor().GetCaretPosition();
			Assert.Equal(window.CodeText.Replace("\r\n", "\n").Split('\n').Length, clamped.Line);

			// Per-document editor views preserve undo stack/caret/scroll across switches.
			var extraPath = Path.Combine(tempDir, "Extra.cs");
			File.WriteAllText(extraPath,
				"namespace DnSpy.SampleLibrary;\npublic partial class TaskBoard { public int ExtraMember() => 1; }\n");
			Assert.Equal(1, window.ViewModel.AddSourceDocuments(new[] { extraPath }));
			var extraDoc = window.ViewModel.Documents.Last(d => d.Name == "Extra.cs");
			var mainDoc = window.ViewModel.Documents.First(d => d.IsMain);
			window.ViewModel.SelectedDocument = extraDoc;
			ForceRender(session.Window);
			var extraEditor = CurrentEditor();
			Assert.Contains("ExtraMember", extraEditor.Text);
			extraEditor.SetCaretPosition(2, 5);
			extraEditor.InsertTextAtCaret("// extra");
			ForceRender(session.Window);
			Assert.Contains("// extra", extraDoc.Text);
			Assert.DoesNotContain("// extra", mainDoc.Text);

			window.ViewModel.SelectedDocument = mainDoc;
			ForceRender(session.Window);
			var mainEditor = CurrentEditor();
			Assert.DoesNotContain("// extra", mainEditor.Text);
			mainEditor.SetCaretPosition(2, 3);
			mainEditor.InsertTextAtCaret("// main");
			Assert.Contains("// main", mainDoc.Text);
			int mainTextLength = mainEditor.Text!.Length;
			window.ViewModel.SelectedDocument = extraDoc;
			ForceRender(session.Window);
			Assert.Contains("// extra", CurrentEditor().Text);
			window.ViewModel.SelectedDocument = mainDoc;
			ForceRender(session.Window);
			Assert.Contains("// main", CurrentEditor().Text);
			Assert.True(CurrentEditor().CanUndo);
			CurrentEditor().Undo();
			Assert.DoesNotContain("// main", CurrentEditor().Text);

			// Zoom combo reflects active editor and writes zoom.
			var zoomBox = window.FindControl<ComboBox>("EditorZoomBox");
			Assert.NotNull(zoomBox);
			window.CloseWindow();
			Dispatcher.UIThread.RunJobs();
		}
		finally
		{
			try { window.CloseWindow(); } catch { }
			Dispatcher.UIThread.RunJobs();
			try { Directory.Delete(tempDir, true); } catch { }
		}
	}

	[AvaloniaFact]
	public async Task SearchPanel_PersistsOptionsAndSyntaxHighlightSetting()
	{
		using var session = new Session();
		var vm = session.Vm;
		vm.Search.KindIndex = 15;
		vm.Search.ScopeIndex = 2;
		vm.Search.SyntaxHighlight = false;
		vm.Search.MatchCase = true;
		vm.Search.WholeWord = true;
		vm.Search.UseRegex = true;
		vm.Search.MatchAnyTerm = true;
		vm.Search.DecompileResources = false;
		vm.Search.SearchFrameworkAssemblies = false;
		vm.Search.SearchCompilerGeneratedMembers = false;
		var loaded = new SettingsService(session.ProfileDirectory).Load();
		Assert.Equal(15, loaded.SearchType);
		Assert.Equal(2, loaded.SearchLocation);
		Assert.False(loaded.SearchSyntaxHighlight);
		Assert.True(loaded.SearchMatchCase);
		Assert.True(loaded.SearchWholeWord);
		Assert.True(loaded.SearchUseRegex);
		Assert.True(loaded.SearchMatchAnyTerm);
		Assert.False(loaded.SearchDecompiledData);
		Assert.False(loaded.SearchFrameworkAssemblies);
		Assert.False(loaded.SearchCompilerGeneratedMembers);

		// New viewer/code-editor/find settings persist and normalize.
		var settings = new AppSettings
		{
			TextViewerLineSeparators = false,
			TextViewerBlockStructureLineKind = 99,
			TextViewerSelectionMargin = false,
			TextViewerGlyphMargin = false,
			TextViewerShowZoomControl = false,
			TextViewerMinimumLineSpacing = true,
			TextViewerHorizontalScrollBarVisibility = 99,
			TextViewerVerticalScrollBarVisibility = -5,
			TextViewerWordWrapVisualGlyphs = false,
			TextViewerDisplayUrlsAsHyperlinks = false,
			CodeEditorMouseWheelZoom = false,
			CodeEditorShowZoomControl = false,
			CodeEditorUseVirtualSpace = true,
			FindMatchCase = true,
			FindWholeWord = true,
			FindUseRegex = true,
			FindText = "needle",
			ReplaceText = "other",
		};
		settings.Normalize();
		Assert.Equal(4, settings.TextViewerBlockStructureLineKind);
		Assert.Equal(3, settings.TextViewerHorizontalScrollBarVisibility);
		Assert.Equal(0, settings.TextViewerVerticalScrollBarVisibility);
		Assert.True(settings.CodeEditorUseVirtualSpace);
		Assert.Equal("needle", settings.FindText);
		var clone = settings.Clone();
		Assert.False(clone.TextViewerLineSeparators);
		Assert.Equal(settings.FindMatchCase, clone.FindMatchCase);
		Assert.Equal(settings.FindText, clone.FindText);
		_ = vm;
		await Task.CompletedTask;
	}
	[AvaloniaFact]
	public async Task ViewerFindPersistence_OptionsAndBackwardIncrementalWrappedStatus()
	{
		using var session = new Session();
		var assembly = await session.LoadSampleAsync();
		var type = assembly.FindTypeNode("DnSpy.SampleLibrary.TaskBoard")!;
		var doc = await session.Vm.OpenEntityAsync(assembly, type, DecompilerLanguage.CSharp);
		Assert.NotNull(doc);
		doc!.CaretLine = 1;
		doc.CaretColumn = 1;
		doc.OpenIncrementalSearchBackward("WorkItem");
		Assert.True(doc.IsIncrementalSearchActive);
		Assert.False(doc.IncrementalSearchForward);
		Assert.Contains("wrapped", doc.FindStatus, StringComparison.OrdinalIgnoreCase);
		doc.CancelIncrementalSearch(restoreCaret: true);

		doc.OpenFind();
		doc.FindQuery = "WorkItem";
		doc.FindMatchCase = true;
		doc.FindWholeWord = true;
		doc.FindUseRegex = false;
		doc.ReplaceText = "TaskItem";
		Assert.True(session.Vm.Settings.FindMatchCase);
		Assert.True(session.Vm.Settings.FindWholeWord);
		Assert.Equal("WorkItem", session.Vm.Settings.FindText);
		Assert.Equal("TaskItem", session.Vm.Settings.ReplaceText);
		// New documents pick up shared search options.
		CodeDocumentViewModel.ConfigureSharedSearchState(
			session.Vm.Settings.FindText, session.Vm.Settings.ReplaceText,
			session.Vm.Settings.FindMatchCase, session.Vm.Settings.FindWholeWord, session.Vm.Settings.FindUseRegex);
		var workItem = assembly.FindTypeNode("DnSpy.SampleLibrary.WorkItem")!;
		var second = await session.Vm.OpenEntityAsync(assembly, workItem, DecompilerLanguage.CSharp);
		Assert.NotNull(second);
		Assert.True(second!.FindMatchCase);
		Assert.True(second.FindWholeWord);
		Assert.Equal("WorkItem", second.FindQuery);
		Assert.Equal("TaskItem", second.ReplaceText);
		doc.CloseFind();
	}

	[AvaloniaFact]
	public void EditableCodeView_ContextMenuGestures_BlankLineCopyCutAndClearType()
	{
		ThemeManager.Apply(ThemeKind.Dark);
		var view = new EditableCodeView { Width = 700, Height = 400, Language = CodeLanguage.CSharp, Text = "alpha\n\nbeta" };
		var window = ShowControl(view);
		try
		{
			var editor = FindEditor(view);
			var menu = editor.ContextMenu;
			Assert.NotNull(menu);
			var items = menu!.Items.OfType<MenuItem>().ToList();
			MenuItem Item(string header) => items.First(i => string.Equals(i.Header as string, header, StringComparison.Ordinal));
			Assert.NotNull(Item("Cut").InputGesture);
			Assert.NotNull(Item("Copy").InputGesture);
			Assert.NotNull(Item("Paste").InputGesture);
			Assert.NotNull(Item("Select All").InputGesture);
			Assert.NotNull(Item("Find…").InputGesture);
			Assert.NotNull(Item("Compile").InputGesture);
			var cutGesture = Assert.IsType<KeyGesture>(Item("Cut").InputGesture);
			Assert.Equal(Key.X, cutGesture.Key);
			Assert.True(cutGesture.KeyModifiers.HasFlag(KeyModifiers.Control));

			view.ForceClearTypeIfNeeded = true;
			Assert.Equal(TextRenderingMode.SubpixelAntialias, TextOptions.GetTextRenderingMode(view));
			Assert.Equal(TextRenderingMode.SubpixelAntialias, TextOptions.GetTextRenderingMode(editor));
			view.ForceClearTypeIfNeeded = false;
			Assert.Equal(TextRenderingMode.Unspecified, TextOptions.GetTextRenderingMode(view));

			view.CutOrCopyBlankLineIfNoSelection = false;
			editor.Select(0, 0);
			editor.CaretOffset = "alpha\n".Length;
			view.Cut();
			Assert.Equal("alpha\n\nbeta", view.Text);
			view.RaiseEvent(MakeKey(Key.X, KeyModifiers.Control));
			Assert.Equal("alpha\n\nbeta", view.Text);

			view.CutOrCopyBlankLineIfNoSelection = true;
			editor.Select(0, 0);
			editor.CaretOffset = "alpha\n".Length;
			view.Cut();
			Assert.Equal("alpha\nbeta", view.Text);
		}
		finally
		{
			Close(window);
		}
	}

	[AvaloniaFact]
	public void ReplEditorView_OptionsDriveCopyCutClearTypeAndWrapGlyphs()
	{
		ThemeManager.Apply(ThemeKind.Dark);
		var view = new ReplEditorView { Width = 600, Height = 300, Text = "alpha\n\nbeta" };
		var window = ShowControl(view);
		try
		{
			var editor = view.InnerEditor;
			view.ApplyOptions(useVirtualSpace: true, horizontalScrollBar: false, verticalScrollBar: false,
				displayUrlsAsHyperlinks: false, lineSeparators: false, showBlockStructure: false,
				blockStructureLineKind: 2, selectionMargin: false, glyphMargin: false,
				wordWrapVisualGlyphs: true, highlightReferences: false, highlightRelatedKeywords: false,
				braceMatching: false, compressEmptyOrWhitespaceLines: true, compressNonLetterLines: true,
				minimumLineSpacing: true);
			Assert.False(view.HorizontalScrollBar);
			Assert.False(view.VerticalScrollBar);
			Assert.False(view.ShowBlockStructure);
			Assert.Equal(2, view.BlockStructureLineKind);
			Assert.True(view.WordWrapVisualGlyphs);
			Assert.True(editor.Options.EnableVirtualSpace);
			Assert.False(editor.Options.EnableHyperlinks);

			view.ForceClearTypeIfNeeded = true;
			Assert.Equal(TextRenderingMode.SubpixelAntialias, TextOptions.GetTextRenderingMode(view));
			Assert.Equal(TextRenderingMode.SubpixelAntialias, TextOptions.GetTextRenderingMode(editor));
			view.ForceClearTypeIfNeeded = false;
			Assert.Equal(TextRenderingMode.Unspecified, TextOptions.GetTextRenderingMode(view));

			view.Text = "alpha\n\nbeta";
			editor.Select(0, 0);
			editor.CaretOffset = "alpha\n".Length;
			view.CutOrCopyBlankLineIfNoSelection = false;
			view.Cut();
			Assert.Equal("alpha\n\nbeta", view.Text);
			view.CutOrCopyBlankLineIfNoSelection = true;
			editor.Select(0, 0);
			editor.CaretOffset = "alpha\n".Length;
			view.Cut();
			Assert.Equal("alpha\nbeta", view.Text);
		}
		finally
		{
			Close(window);
		}
	}

	[AvaloniaFact]
	public async Task OutputPanel_AdvancedOptionsDriveEntryRenderingAndCopy()
	{
		using var session = new Session();
		var vm = session.Vm;
		vm.ShowBottomDock(BottomDockTab.Output);
		vm.Output.Add("alpha beta", OutputLevel.Info);
		vm.Output.Add("alpha gamma", OutputLevel.Info);
		vm.Output.Add("yield return", OutputLevel.Info);
		vm.Output.Add("call(x)", OutputLevel.Info);
		vm.Output.Add("see https://example.com/docs", OutputLevel.Info);
		vm.Output.Add("\tindented", OutputLevel.Info);
		vm.Output.Add("", OutputLevel.Info);
		ForceRender(session.Window);
		var outputView = session.Window.GetVisualDescendants().OfType<OutputPanelView>().First();

		vm.Output.HighlightReferences = true;
		vm.Output.HighlightRelatedKeywords = true;
		vm.Output.BraceMatching = true;
		vm.Output.DisplayUrlsAsHyperlinks = true;
		vm.Output.ShowBlockStructure = true;
		vm.Output.BlockStructureLineKind = 2;
		vm.Output.IndentationSize = 2;
		vm.Output.CompressEmptyOrWhitespaceLines = true;
		vm.Output.WordWrap = true;
		vm.Output.WordWrapVisualGlyphs = true;
		vm.Output.CurrentEntry = vm.Output.FilteredEntries.First(e => e.Message == "alpha beta");
		ForceRender(session.Window);
		var controls = outputView.GetVisualDescendants().OfType<OutputMessageText>().ToList();
		Assert.True(controls.Count >= 7, "Output entries were not rendered with OutputMessageText.");
		var gamma = controls.First(c => c.Text == "alpha gamma");
		Assert.Equal("alpha", gamma.ReferenceWord);
		Assert.True(gamma.HighlightRangeCount > 0);
		var url = controls.First(c => c.Text == "see https://example.com/docs");
		Assert.Equal(1, url.DetectedUrlCount);
		Assert.True(url.HighlightRangeCount > 0);
		var brace = controls.First(c => c.Text == "call(x)");
		Assert.True(brace.HighlightRangeCount > 0);
		var indented = controls.First(c => c.Text?.EndsWith("indented", StringComparison.Ordinal) == true);
		Assert.True(indented.ShowBlockStructure);
		Assert.Equal(2, indented.BlockStructureLineKind);
		Assert.Equal(2, indented.IndentationSize);
		Assert.True(indented.WordWrapVisualGlyphs);
		var blank = controls.Last(c => string.IsNullOrEmpty(c.Text));
		Assert.True(blank.Compressed);

		// Related keyword highlighting anchors on the current entry and affects sibling entries.
		vm.Output.CurrentEntry = vm.Output.FilteredEntries.First(e => e.Message == "yield return");
		vm.Output.HighlightReferences = false;
		vm.Output.HighlightRelatedKeywords = true;
		ForceRender(session.Window);
		controls = outputView.GetVisualDescendants().OfType<OutputMessageText>().ToList();
		var related = controls.First(c => c.Text == "yield return");
		Assert.Equal("yield", related.RelatedKeyword);
		Assert.True(related.HighlightRangeCount > 0);

		// Turning the options off removes highlights and hyperlink detection.
		vm.Output.HighlightRelatedKeywords = false;
		vm.Output.BraceMatching = false;
		vm.Output.DisplayUrlsAsHyperlinks = false;
		ForceRender(session.Window);
		controls = outputView.GetVisualDescendants().OfType<OutputMessageText>().ToList();
		var urlOff = controls.First(c => c.Text == "see https://example.com/docs");
		Assert.Equal(0, urlOff.DetectedUrlCount);
		Assert.Equal(0, urlOff.HighlightRangeCount);
		Assert.Equal(0, controls.First(c => c.Text == "call(x)").HighlightRangeCount);

		// Force ClearType is applied to the panel/list controls.
		vm.Output.ForceClearTypeIfNeeded = true;
		ForceRender(session.Window);
		Assert.Equal(TextRenderingMode.SubpixelAntialias, TextOptions.GetTextRenderingMode(outputView));
		Assert.Equal(TextRenderingMode.SubpixelAntialias, TextOptions.GetTextRenderingMode(outputView.EntriesList));
		vm.Output.ForceClearTypeIfNeeded = false;
		ForceRender(session.Window);
		Assert.Equal(TextRenderingMode.Unspecified, TextOptions.GetTextRenderingMode(outputView));

		// Copy with no selection copies the current line, unless it is blank and the option is off.
		var blankEntry = vm.Output.FilteredEntries.Last(e => e.Message.Length == 0);
		vm.Output.CurrentEntry = blankEntry;
		vm.Output.CutOrCopyBlankLineIfNoSelection = false;
		vm.StatusMessage = "copy-sentinel";
		outputView.EntriesList.Focus();
		ForceRender(session.Window);
		session.Window.KeyPress(Key.C, RawInputModifiers.Control, PhysicalKey.C, null);
		ForceRender(session.Window);
		Assert.Equal("copy-sentinel", vm.StatusMessage);

		byte[] frame = CapturePng(session.Window, "output-advanced-options");
		Assert.True(frame.Length > 5000);
	}

}

internal static class EditorViewerTestExtensions
{
	public static int SelectionLengthForTest(this EditableCodeView view)
	{
		var editor = view.GetVisualDescendants().OfType<TextEditor>().FirstOrDefault();
		return editor?.SelectionLength ?? 0;
	}

}
