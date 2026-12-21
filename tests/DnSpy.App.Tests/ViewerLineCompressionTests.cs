using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using DnSpy.App.Controls;
using DnSpy.App.Services;
using DnSpy.App.ViewModels;
using DnSpy.App.Views;
using DnSpy.Core;
using DnSpy.Core.Text;
using Xunit;

namespace DnSpy.App.Tests;

public sealed class ViewerLineCompressionTests
{
	private static string SampleAssemblyPath => typeof(DnSpy.SampleLibrary.TaskBoard).Assembly.Location;
	private static string ArtifactDirectory => Path.Combine(Path.GetTempPath(), "dnspy-next-headless-tests");

	private const string SampleText =
		"class C {\n" +
		"    int field;\n" +
		"\n" +
		"    \n" +
		"    void M()\n" +
		"    //////\n" +
		"    int x = 1;\n" +
		"} // end";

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
		var bytes = File.ReadAllBytes(path);
		Assert.True(bytes.Length > 5_000, $"Rendered frame '{name}' looks empty ({bytes.Length} bytes).");
		return bytes;
	}

	private static Window ShowWindow(Control content, double width = 620, double height = 380)
	{
		var window = new Window
		{
			Width = width,
			Height = height,
			Content = content,
		};
		window.Show();
		ForceRender(window);
		return window;
	}

	private static void CloseWindow(Window window)
	{
		try
		{
			window.Close();
		}
		catch
		{
			// The headless test host may already have torn the window down.
		}
		Dispatcher.UIThread.RunJobs();
	}

	[AvaloniaFact]
	public void Defaults_Enable_Both_Compression_Options()
	{
		var view = new CodeView();
		try
		{
			Assert.True(view.CompressBlankLines);
			Assert.True(view.CompressLinesWithoutAlphanumeric);
		}
		finally
		{
			view.Document = null;
		}

		var settings = new AppSettings();
		Assert.True(settings.TextViewerCompressBlankLines);
		Assert.True(settings.TextViewerCompressLinesWithoutAlphanumeric);
	}

	[AvaloniaFact]
	public void Compression_DoesNotHideBraceLines()
	{
		const string text = "class C\n{\n    int x;\n}\n";
		var doc = HighlightedDocument.Create(text, CodeLanguage.CSharp);
		var view = new CodeView { Document = doc, WordWrap = false };
		try
		{
			Assert.True(view.CompressBlankLines);
			Assert.True(view.CompressLinesWithoutAlphanumeric);
			Assert.Equal(doc.Lines.Count, view.VisualRowCount);
			Assert.Equal(1, view.GetVisualRowCountForLine(1)); // "{"
			Assert.Equal(1, view.GetVisualRowCountForLine(3)); // "}"
			var openBrace = view.GetPointForPosition(1, 0);
			var field = view.GetPointForPosition(2, 0);
			// Compressed brace row is scaled to 0.75 height but remains a real row.
			Assert.Equal(view.LineHeight * 0.875, field.Y - openBrace.Y, 3);
		}
		finally
		{
			view.Document = null;
		}
	}

	[AvaloniaFact]
	public void Compressed_Lines_KeepRows_WithScaledHeights_AndOptions_Toggle_Independently()
	{
		var doc = HighlightedDocument.Create(SampleText, CodeLanguage.CSharp);
		Assert.Equal(8, doc.Lines.Count);

		foreach (bool wrap in new[] { false, true })
		{
			var view = new CodeView
			{
				Document = doc,
				WordWrap = wrap,
			};
			try
			{
				// Defaults: empty (2), whitespace-only (3) and punctuation-only (5) lines stay
				// present as scaled (0.75x height) rows, matching baseline LineCompressor.
				Assert.Equal(8, view.VisualRowCount);
				Assert.Equal(1, view.GetVisualRowCountForLine(2));
				Assert.Equal(1, view.GetVisualRowCountForLine(3));
				Assert.Equal(1, view.GetVisualRowCountForLine(5));
				Assert.Equal(1, view.GetVisualRowCountForLine(0));
				Assert.Equal(1, view.GetVisualRowCountForLine(4));
				Assert.Equal(1, view.GetVisualRowCountForLine(6));

				Assert.Equal((0, 0), view.GetVisualRowStart(0));
				Assert.Equal((1, 0), view.GetVisualRowStart(1));
				Assert.Equal((2, 0), view.GetVisualRowStart(2));
				Assert.Equal((3, 0), view.GetVisualRowStart(3));
				Assert.Equal((4, 0), view.GetVisualRowStart(4));
				Assert.Equal((1, doc.Lines[1].Length), view.GetVisualRowEnd(1));
				Assert.Equal((4, doc.Lines[4].Length), view.GetVisualRowEnd(4));

				Assert.Equal(4, view.GetVisualRowIndex(4, 0));
				Assert.Equal(6, view.GetVisualRowIndex(6, 0));
				Assert.Equal(2, view.GetVisualRowIndex(2, 0));
				Assert.Equal(3, view.GetVisualRowIndex(3, 0));
				Assert.Equal(5, view.GetVisualRowIndex(5, 0));

				// Turning off "without alphanumeric" un-compresses the punctuation-only line;
				// blank/whitespace-only lines stay compressed while CompressBlankLines is on.
				view.CompressLinesWithoutAlphanumeric = false;
				Assert.Equal(8, view.VisualRowCount);
				Assert.Equal(1, view.GetVisualRowCountForLine(5));
				Assert.Equal(1, view.GetVisualRowCountForLine(2));
				Assert.Equal(1, view.GetVisualRowCountForLine(3));
				Assert.Equal((5, 0), view.GetVisualRowStart(5));

				// Turning off blank compression as well reveals every logical line.
				view.CompressBlankLines = false;
				Assert.Equal(8, view.VisualRowCount);
				Assert.Equal(1, view.GetVisualRowCountForLine(2));
				Assert.Equal(1, view.GetVisualRowCountForLine(3));
				Assert.Equal(5, view.GetVisualRowIndex(5, 0));

				// "Without alphanumeric" compresses all lines lacking letters/digits, including
				// blank lines, even when blank-line compression itself is off. Rows stay present.
				view.CompressLinesWithoutAlphanumeric = true;
				Assert.Equal(8, view.VisualRowCount);
				Assert.Equal(1, view.GetVisualRowCountForLine(2));
				Assert.Equal(1, view.GetVisualRowCountForLine(3));
				Assert.Equal(1, view.GetVisualRowCountForLine(5));
			}
			finally
			{
				view.Document = null;
			}
		}
	}

	[AvaloniaFact]
	public void HitTesting_Clicking_And_Points_Map_Through_Compressed_Rows()
	{
		var doc = HighlightedDocument.Create(SampleText, CodeLanguage.CSharp);
		var view = new CodeView
		{
			Document = doc,
			WordWrap = false,
		};
		var window = ShowWindow(view);
		try
		{
			var origin = view.TranslatePoint(new Point(0, 0), window) ?? throw new InvalidOperationException("CodeView not in window.");

			// Logical lines 1..4 span one normal row plus two compressed (0.75x) rows:
			// center distance = 1 + 0.75 + 0.75 = 2.5 line heights.
			var p1 = view.GetPointForPosition(1, 0);
			var p4 = view.GetPointForPosition(4, 0);
			Assert.Equal(view.LineHeight * 2.5, p4.Y - p1.Y, 3);

			// Clicking the compressed row for logical line 4 focuses that logical line/column.
			int col4 = doc.Lines[4].IndexOf("M()", StringComparison.Ordinal);
			var click4 = origin + view.GetPointForPosition(4, col4) + new Point(2, 0);
			window.MouseDown(click4, MouseButton.Left, RawInputModifiers.None);
			window.MouseUp(click4, MouseButton.Left, RawInputModifiers.None);
			ForceRender(window);
			Assert.Equal(5, view.CaretLine);
			Assert.Equal(col4 + 1, view.CaretColumn);

			// Clicking the row for logical line 6 must map past both hidden lines 2/3 and 5.
			int col6 = doc.Lines[6].IndexOf("x", StringComparison.Ordinal);
			var click6 = origin + view.GetPointForPosition(6, col6) + new Point(2, 0);
			window.MouseDown(click6, MouseButton.Left, RawInputModifiers.None);
			window.MouseUp(click6, MouseButton.Left, RawInputModifiers.None);
			ForceRender(window);
			Assert.Equal(7, view.CaretLine);
			Assert.Equal(col6 + 1, view.CaretColumn);

			// Glyph margin points share the compressed visual row of the logical line.
			Assert.Equal(p4.Y, view.GetGlyphMarginPoint(4 + 1).Y, 3);
			Assert.Equal(p1.Y, view.GetGlyphMarginPoint(1 + 1).Y, 3);

			// Keyboard Up/Down moves through compressed rows as ordinary logical lines.
			view.SetCaret(1, 0);
			view.Focus();
			ForceRender(window);
			window.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.None, null);
			ForceRender(window);
			Assert.Equal(3, view.CaretLine); // blank logical line index 2
			window.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.None, null);
			ForceRender(window);
			Assert.Equal(4, view.CaretLine);
			window.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.None, null);
			ForceRender(window);
			Assert.Equal(5, view.CaretLine);
			window.KeyPress(Key.Up, RawInputModifiers.None, PhysicalKey.None, null);
			ForceRender(window);
			Assert.Equal(4, view.CaretLine);
		}
		finally
		{
			CloseWindow(window);
		}
	}

	[AvaloniaFact]
	public void Wrapped_Rows_Combine_With_Compression_And_Toggle_Invalidates_And_Rerenders()
	{
		const string longLine = "var alpha = 1; var beta = 2; var gamma = 3; var delta = 4; var epsilon = 5; var zeta = 6; var eta = 7;";
		string text = longLine + "\n\nvar second = 1;\n////\nvar third = 2;";
		var doc = HighlightedDocument.Create(text, CodeLanguage.CSharp);
		var view = new CodeView
		{
			Document = doc,
			WordWrap = true,
			FontSize = 13.5,
		};
		var window = ShowWindow(view, width: 360, height: 300);
		try
		{
			int longRows = view.GetVisualRowCountForLine(0);
			Assert.True(longRows >= 3, $"Expected at least 3 wrapped rows, got {longRows}.");
			Assert.Equal(1, view.GetVisualRowCountForLine(1));
			Assert.Equal(1, view.GetVisualRowCountForLine(2));
			Assert.Equal(1, view.GetVisualRowCountForLine(3));
			Assert.Equal(1, view.GetVisualRowCountForLine(4));
			Assert.Equal(longRows + 4, view.VisualRowCount);
			Assert.Equal((4, 0), view.GetVisualRowStart(view.VisualRowCount - 1));

			// Clicking the row for logical line 2 lands on that line after the wrapped rows.
			var origin = view.TranslatePoint(new Point(0, 0), window) ?? throw new InvalidOperationException("CodeView not in window.");
			var clickSecond = origin + view.GetPointForPosition(2, 4) + new Point(2, 0);
			window.MouseDown(clickSecond, MouseButton.Left, RawInputModifiers.None);
			window.MouseUp(clickSecond, MouseButton.Left, RawInputModifiers.None);
			ForceRender(window);
			Assert.Equal(3, view.CaretLine);
			Assert.Equal(5, view.CaretColumn);

			var compressedFrame = CapturePng(window, "viewer-compress-lines-default");

			// Toggling both options invalidates the cached layout and un-compresses the rows.
			view.CompressBlankLines = false;
			view.CompressLinesWithoutAlphanumeric = false;
			ForceRender(window);
			int expandedRows = view.VisualRowCount;
			Assert.Equal(longRows + 4, expandedRows);
			Assert.Equal(1, view.GetVisualRowCountForLine(1));
			Assert.Equal(1, view.GetVisualRowCountForLine(3));
			Assert.Equal((2, 0), view.GetVisualRowStart(longRows + 1));
			var expandedFrame = CapturePng(window, "viewer-compress-lines-off");
			Assert.False(compressedFrame.AsSpan().SequenceEqual(expandedFrame));
		}
		finally
		{
			CloseWindow(window);
		}
	}

	[AvaloniaFact]
	public void Search_Match_And_Caret_Scroll_Use_Compressed_Row_Offsets()
	{
		var builder = new System.Text.StringBuilder();
		int lastLineIndex = -1;
		for (int i = 0; i < 80; i++)
		{
			if (i > 0)
				builder.Append("\n\n    \n");
			lastLineIndex = i * 3;
			builder.Append("line ").Append(i).Append(" token");
		}
		builder.Append("\n");
		string text = builder.ToString();
		var doc = HighlightedDocument.Create(text, CodeLanguage.CSharp);
		var view = new CodeView
		{
			Document = doc,
			WordWrap = false,
		};
		Assert.Equal(doc.Lines.Count, view.VisualRowCount);
		Assert.Equal(1, view.GetVisualRowCountForLine(1));
		Assert.Equal(1, view.GetVisualRowCountForLine(2));
		Assert.Equal(1, view.GetVisualRowCountForLine(3));
		Assert.Equal(1, view.GetVisualRowCountForLine(lastLineIndex));

		var window = ShowWindow(view, width: 520, height: 240);
		try
		{
			Assert.Equal(0, view.VerticalOffset);
			int matchColumn = doc.Lines[lastLineIndex].IndexOf("token", StringComparison.Ordinal);
			view.SearchMatches = new[]
			{
				new TextMatch(doc.HighlightedLines[lastLineIndex].Start + matchColumn, 5, lastLineIndex, matchColumn),
			};
			view.ActiveMatchIndex = 0;
			ForceRender(window);
			view.ScrollToMatch(0);
			ForceRender(window);
			Assert.True(view.VerticalOffset > view.LineHeight * 50,
				$"Expected ScrollToMatch to account for compressed rows, offset was {view.VerticalOffset}.");

			view.SetCaret(0, 0);
			ForceRender(window);
			double afterTop = view.VerticalOffset;
			view.SetCaret(lastLineIndex, 2);
			ForceRender(window);
			Assert.True(view.VerticalOffset > afterTop, "Moving the caret to a later visible line should scroll down.");
			Assert.Equal(doc.Lines.Count, view.VisualRowCount);
		}
		finally
		{
			CloseWindow(window);
		}
	}

	[AvaloniaFact]
	public void Settings_Persist_And_CodeDocumentView_Applies_Compression_Flags_Live()
	{
		string profile = Path.Combine(Path.GetTempPath(), "dnspy-next-viewer-compress-" + Guid.NewGuid().ToString("N"));
		try
		{
			var settings = new SettingsService(profile);
			settings.Load();
			Assert.True(settings.Current.TextViewerCompressBlankLines);
			Assert.True(settings.Current.TextViewerCompressLinesWithoutAlphanumeric);
			settings.Current.TextViewerCompressBlankLines = false;
			settings.Current.TextViewerCompressLinesWithoutAlphanumeric = false;
			settings.Save();

			var reloaded = new SettingsService(profile);
			reloaded.Load();
			Assert.False(reloaded.Current.TextViewerCompressBlankLines);
			Assert.False(reloaded.Current.TextViewerCompressLinesWithoutAlphanumeric);

			var defaults = new SettingsService(Path.Combine(profile, "fresh"));
			defaults.Load();
			var vm = new MainWindowViewModel(defaults, new HeadlessDialogService());
			using var workspace = new AssemblyWorkspace();
			var assembly = workspace.LoadAssembly(SampleAssemblyPath);
			var node = assembly.FindTypeNode("DnSpy.SampleLibrary.TaskBoard")!;
			var doc = new CodeDocumentViewModel(
				assembly,
				node,
				node.Token,
				CodeDocumentKind.CSharp,
				"synthetic.cs",
				"Class",
				HighlightedDocument.Create(SampleText, CodeLanguage.CSharp),
				TimeSpan.Zero);
			var view = new CodeDocumentView { DataContext = doc };
			var window = new Window
			{
				Width = 680,
				Height = 420,
				DataContext = vm,
				Content = view,
			};
			window.Show();
			try
			{
				ForceRender(window);
				Assert.True(view.Viewer.CompressBlankLines);
				Assert.True(view.Viewer.CompressLinesWithoutAlphanumeric);
				Assert.Equal(8, view.Viewer.VisualRowCount);

				var updated = defaults.Current.Clone();
				updated.TextViewerCompressBlankLines = false;
				updated.TextViewerCompressLinesWithoutAlphanumeric = false;
				defaults.Current.CopyFrom(updated);
				ForceRender(window);
				Assert.False(view.Viewer.CompressBlankLines);
				Assert.False(view.Viewer.CompressLinesWithoutAlphanumeric);
				Assert.Equal(8, view.Viewer.VisualRowCount);

				var second = defaults.Current.Clone();
				second.TextViewerCompressBlankLines = true;
				second.TextViewerCompressLinesWithoutAlphanumeric = false;
				defaults.Current.CopyFrom(second);
				ForceRender(window);
				Assert.True(view.Viewer.CompressBlankLines);
				Assert.False(view.Viewer.CompressLinesWithoutAlphanumeric);
				Assert.Equal(8, view.Viewer.VisualRowCount);
			}
			finally
			{
				CloseWindow(window);
			}
		}
		finally
		{
			try
			{
				if (Directory.Exists(profile))
					Directory.Delete(profile, recursive: true);
			}
			catch
			{
				// Best-effort temp cleanup.
			}
		}
	}
}
