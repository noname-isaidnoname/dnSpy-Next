using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using DnSpy.App.Controls;
using DnSpy.App.Services;
using DnSpy.Core;
using DnSpy.Core.Text;
using Xunit;

namespace DnSpy.App.Tests;

public sealed class ViewerReadOnlyParityTests
{
	private static string SampleAssemblyPath => typeof(DnSpy.SampleLibrary.TaskBoard).Assembly.Location;

	private static void ForceRender(Window window)
	{
		Dispatcher.UIThread.RunJobs();
		AvaloniaHeadlessPlatform.ForceRenderTimerTick(2);
		Dispatcher.UIThread.RunJobs();
	}

	private static async Task WaitUntilAsync(Func<bool> condition, string message, int timeoutMs = 4000)
	{
		var deadline = Environment.TickCount64 + timeoutMs;
		while (Environment.TickCount64 < deadline) {
			Dispatcher.UIThread.RunJobs();
			if (condition())
				return;
			await Task.Delay(5);
		}
		Dispatcher.UIThread.RunJobs();
		Assert.True(condition(), message);
	}

	private static byte[] CaptureBytes(Window window, string name)
	{
		ForceRender(window);
		var frame = window.CaptureRenderedFrame();
		Assert.NotNull(frame);
		var dir = Path.Combine(Path.GetTempPath(), "dnspy-next-headless-tests");
		Directory.CreateDirectory(dir);
		string path = Path.Combine(dir, name + "-" + Guid.NewGuid().ToString("N") + ".png");
		frame!.Save(path, PngBitmapEncoderOptions.Default);
		var bytes = File.ReadAllBytes(path);
		try { File.Delete(path); } catch { }
		return bytes;
	}

	[AvaloniaFact]
	public void CtrlC_NoSelection_CopiesCurrentLine_AndRespectsBlankLineOption()
	{
		var window = new Window { Width = 600, Height = 300 };
		var view = new CodeView
		{
			Document = HighlightedDocument.Create("alpha beta\nsecond line\n\nlast", CodeLanguage.CSharp),
			WordWrap = false,
		};
		window.Content = view;
		try
		{
			window.Show();
			ForceRender(window);
			string? copied = null;
			view.ClipboardWriter = text => { copied = text; return Task.CompletedTask; };
			view.Focus();
			view.SetCaret(0, 3);
			Dispatcher.UIThread.RunJobs();

			window.KeyPress(Key.C, RawInputModifiers.Control, PhysicalKey.None, null);
			ForceRender(window);
			Assert.Equal("alpha beta\n", copied);
			Assert.Equal("alpha beta\n", view.GetCopyText());

			// Last line has no trailing line break in the document.
			view.SetCaret(3, 1);
			window.KeyPress(Key.C, RawInputModifiers.Control, PhysicalKey.None, null);
			ForceRender(window);
			Assert.Equal("last", copied);

			// Blank/whitespace lines are skipped when the baseline option is disabled.
			view.CopyBlankLineIfNoSelection = false;
			copied = null;
			view.SetCaret(2, 0);
			window.KeyPress(Key.C, RawInputModifiers.Control, PhysicalKey.None, null);
			ForceRender(window);
			Assert.Null(copied);
			Assert.Equal(string.Empty, view.GetCopyText());

			view.CopyBlankLineIfNoSelection = true;
			window.KeyPress(Key.C, RawInputModifiers.Control, PhysicalKey.None, null);
			ForceRender(window);
			Assert.Equal("\n", copied);
			Assert.Equal("\n", view.GetCopyText());

			// Selection still wins over the current-line fallback.
			view.SelectRange(0, 0, 0, 5);
			window.KeyPress(Key.C, RawInputModifiers.Control, PhysicalKey.None, null);
			ForceRender(window);
			Assert.Equal("alpha", copied);
		}
		finally
		{
			try { window.Close(); } catch { }
			Dispatcher.UIThread.RunJobs();
		}
	}

	[AvaloniaFact]
	public void CtrlArrow_MovesAndSelectsWordWise_AcrossLines()
	{
		var window = new Window { Width = 700, Height = 300 };
		var view = new CodeView
		{
			Document = HighlightedDocument.Create("alpha beta_gamma\n\tdelta_1  end", CodeLanguage.CSharp),
			WordWrap = false,
		};
		window.Content = view;
		try
		{
			window.Show();
			ForceRender(window);
			view.Focus();
			view.SetCaret(0, 0);
			Dispatcher.UIThread.RunJobs();

			window.KeyPress(Key.Right, RawInputModifiers.Control, PhysicalKey.None, null);
			ForceRender(window);
			Assert.Equal(1, view.CaretLine);
			Assert.Equal(6, view.CaretColumn); // after "alpha"

			window.KeyPress(Key.Right, RawInputModifiers.Control, PhysicalKey.None, null);
			ForceRender(window);
			Assert.Equal(17, view.CaretColumn); // after "beta_gamma"

			window.KeyPress(Key.Left, RawInputModifiers.Control, PhysicalKey.None, null);
			ForceRender(window);
			Assert.Equal(7, view.CaretColumn); // start of "beta_gamma"

			window.KeyPress(Key.Left, RawInputModifiers.Control, PhysicalKey.None, null);
			ForceRender(window);
			Assert.Equal(1, view.CaretColumn); // start of "alpha"

			view.SetCaret(0, 0);
			window.KeyPress(Key.Right, RawInputModifiers.Control | RawInputModifiers.Shift, PhysicalKey.None, null);
			ForceRender(window);
			Assert.True(view.HasSelection);
			Assert.Equal("alpha", view.SelectedText);
			Assert.Equal(6, view.CaretColumn);

			window.KeyPress(Key.Right, RawInputModifiers.Control | RawInputModifiers.Shift, PhysicalKey.None, null);
			ForceRender(window);
			Assert.Equal("alpha beta_gamma", view.SelectedText);
			Assert.Equal(17, view.CaretColumn);

			// Without Shift the selection collapses to its start for a leftward word move.
			window.KeyPress(Key.Left, RawInputModifiers.Control, PhysicalKey.None, null);
			ForceRender(window);
			Assert.False(view.HasSelection);
			Assert.Equal(1, view.CaretColumn);

			// Crossing the line break skips the newline and leading tab to the next token end.
			view.SetCaret(0, 16);
			window.KeyPress(Key.Right, RawInputModifiers.Control, PhysicalKey.None, null);
			ForceRender(window);
			Assert.Equal(2, view.CaretLine);
			Assert.Equal(9, view.CaretColumn); // after "\tdelta_1"
		}
		finally
		{
			try { window.Close(); } catch { }
			Dispatcher.UIThread.RunJobs();
		}
	}

	[AvaloniaFact]
	public async Task DragSelection_AutoScrollsWhilePointerOutsideViewport()
	{
		var text = string.Join("\n", Enumerable.Range(0, 240).Select(i => $"line {i:D3} alpha beta gamma delta"));
		var window = new Window { Width = 520, Height = 420 };
		var view = new CodeView
		{
			Document = HighlightedDocument.Create(text, CodeLanguage.CSharp),
			WordWrap = false,
			Height = 220,
			VerticalAlignment = Avalonia.Layout.VerticalAlignment.Top,
		};
		window.Content = view;
		try
		{
			window.Show();
			ForceRender(window);
			Assert.Equal(0, view.VerticalOffset);
			var origin = view.TranslatePoint(new Point(0, 0), window) ?? throw new InvalidOperationException("CodeView not in window.");
			var start = origin + view.GetPointForPosition(1, 2);
			var outside = origin + new Point(130, view.Bounds.Height + 80);
			window.MouseDown(start, MouseButton.Left, RawInputModifiers.None);
			window.MouseMove(outside, RawInputModifiers.LeftMouseButton);
			ForceRender(window);
			Assert.True(view.VerticalOffset > 0, "Leaving the viewport while selecting should auto-scroll.");
			double afterMove = view.VerticalOffset;
			await WaitUntilAsync(() => view.VerticalOffset > afterMove + 1, "Auto-scroll should continue while the pointer stays outside the viewport.");
			Assert.True(view.HasSelection);
			Assert.True(view.CaretLine > 2, "Selection end should follow the auto-scrolled content.");
			window.MouseUp(outside, MouseButton.Left, RawInputModifiers.None);
			ForceRender(window);
		}
		finally
		{
			try { window.Close(); } catch { }
			Dispatcher.UIThread.RunJobs();
		}
	}

	[AvaloniaFact]
	public void QuickInfo_IncludesXmlDocumentation_FromSidecarXmlFile()
	{
		using var workspace = new AssemblyWorkspace();
		var assembly = workspace.LoadAssembly(SampleAssemblyPath);
		var taskBoardNode = assembly.FindTypeNode("DnSpy.SampleLibrary.TaskBoard")!;
		const string documentText = "var item = new WorkItem(0, \"\", Priority.Low);";
		int column = documentText.IndexOf("WorkItem", StringComparison.Ordinal);
		Assert.True(column >= 0);
		var navigator = new CodeSymbolNavigator();

		var info = SymbolTooltipBuilder.Build(navigator, assembly, taskBoardNode, documentText, 0, column);
		Assert.NotNull(info);
		Assert.NotNull(info!.Documentation);
		Assert.Contains("Describes a unit of work", info.Documentation);
		Assert.Contains("Describes a unit of work", info.Text);

		var withoutDocs = SymbolTooltipBuilder.Build(navigator, assembly, taskBoardNode, documentText, 0, column, includeDocumentation: false);
		Assert.NotNull(withoutDocs);
		Assert.Null(withoutDocs!.Documentation);
	}

	[AvaloniaFact]
	public void ViewerAids_HighlightingIndentGuidesAndBlockStructureChangeRenderedFrame()
	{
		const string text =
			"class C\n" +
			"{\n" +
			"    void M()\n" +
			"    {\n" +
			"        try\n" +
			"        {\n" +
			"            var value = value + 1;\n" +
			"        }\n" +
			"        catch\n" +
			"        {\n" +
			"        }\n" +
			"    }\n" +
			"}\n";
		var window = new Window { Width = 540, Height = 380 };
		var view = new CodeView
		{
			Document = HighlightedDocument.Create(text, CodeLanguage.CSharp),
			WordWrap = false,
		};
		window.Content = view;
		try
		{
			window.Show();
			ForceRender(window);
			view.Focus();

			// Related keyword highlighting (try -> catch/finally).
			view.SetCaret(4, 9);
			ForceRender(window);
			var relatedOn = CaptureBytes(window, "viewer-aids-related-on");
			view.HighlightRelatedKeywords = false;
			var relatedOff = CaptureBytes(window, "viewer-aids-related-off");
			Assert.False(relatedOn.AsSpan().SequenceEqual(relatedOff));
			view.HighlightRelatedKeywords = true;

			// Reference highlighting (both "value" occurrences).
			view.SetCaret(6, 17);
			ForceRender(window);
			var referenceOn = CaptureBytes(window, "viewer-aids-reference-on");
			view.HighlightReferences = false;
			var referenceOff = CaptureBytes(window, "viewer-aids-reference-off");
			Assert.False(referenceOn.AsSpan().SequenceEqual(referenceOff));
			view.HighlightReferences = true;

			// Indent guides.
			ForceRender(window);
			var indentOn = CaptureBytes(window, "viewer-aids-indent-on");
			view.ShowIndentGuides = false;
			var indentOff = CaptureBytes(window, "viewer-aids-indent-off");
			Assert.False(indentOn.AsSpan().SequenceEqual(indentOff));
			view.ShowIndentGuides = true;

			// Block structure lines between matching braces.
			ForceRender(window);
			var structureOn = CaptureBytes(window, "viewer-aids-structure-on");
			view.ShowBlockStructureLines = false;
			var structureOff = CaptureBytes(window, "viewer-aids-structure-off");
			Assert.False(structureOn.AsSpan().SequenceEqual(structureOff));
		}
		finally
		{
			try { window.Close(); } catch { }
			Dispatcher.UIThread.RunJobs();
		}
	}
}
