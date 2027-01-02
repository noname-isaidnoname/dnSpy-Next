using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using DnSpy.App.Controls;
using DnSpy.App.Services;
using DnSpy.Core.Text;
using Xunit;

namespace DnSpy.App.Tests;

public sealed class CodeLineSeparatorTests
{
	private static readonly string ArtifactDirectory = Path.Combine(Path.GetTempPath(), "dnspy-next-headless-tests");

	private static void ForceRender(Window window)
	{
		Dispatcher.UIThread.RunJobs();
		AvaloniaHeadlessPlatform.ForceRenderTimerTick(2);
		Dispatcher.UIThread.RunJobs();
	}

	[Fact]
	public void Compute_ReturnsMemberBoundariesOnly_NotEveryLine()
	{
		var lines = new[]
		{
			"using System;",
			"using System.Text;",
			"",
			"namespace SampleLib",
			"{",
			"    // Token: 0x02000007 RID: 7",
			"    public sealed class TaskBoard",
			"    {",
			"        // Token: 0x06000023 RID: 35",
			"        public TaskBoard()",
			"        {",
			"            DoWork();",
			"        }",
			"        // Token: 0x04000001 RID: 1",
			"        private int a;",
			"        // Token: 0x04000002 RID: 2",
			"        private int b;",
			"        // Token: 0x06000024 RID: 36",
			"        public void Foo()",
			"        {",
			"            DoWork();",
			"        }",
			"    }",
			"}",
		};

		var separators = CodeLineSeparators.Compute(lines).OrderBy(x => x).ToArray();

		// After the using block, after the constructor before the field group, and after the field
		// group before the next method; never between consecutive fields or inside a method body.
		Assert.Equal(new[] { 2, 12, 16 }, separators);
	}

	[AvaloniaFact]
	public void CodeView_RendersMemberSeparators_AndHighlightsOnlyClickedLine()
	{
		ThemeManager.Apply(ThemeKind.Dark);
		var text = string.Join("\n", new[]
		{
			"using System;",
			"",
			"namespace SampleLib",
			"{",
			"    // Token: 0x02000007 RID: 7",
			"    public sealed class TaskBoard",
			"    {",
			"        // Token: 0x06000023 RID: 35",
			"        public void First()",
			"        {",
			"            var a = 1;",
			"            var b = 2;",
			"            var c = a + b;",
			"        }",
			"        // Token: 0x06000024 RID: 36",
			"        public void Second()",
			"        {",
			"            var x = 1;",
			"            var y = 2;",
			"        }",
			"    }",
			"}",
			"",
		});
		var view = new CodeView
		{
			Width = 680,
			Height = 420,
			Document = HighlightedDocument.Create(text, CodeLanguage.CSharp),
			LineSeparators = true,
			HighlightCurrentLine = true,
		};
		var window = new Window { Width = 720, Height = 460, Content = view };
		window.Show();
		try
		{
			ForceRender(window);
			var origin = view.TranslatePoint(new Point(0, 0), window) ?? default;
			var click = origin + view.GetPointForPosition(11, 8);
			window.MouseDown(click, MouseButton.Left, RawInputModifiers.None);
			window.MouseUp(click, MouseButton.Left, RawInputModifiers.None);
			ForceRender(window);

			Assert.Equal(12, view.CaretLine);
			var frame = window.CaptureRenderedFrame();
			Assert.NotNull(frame);
			Directory.CreateDirectory(ArtifactDirectory);
			frame!.Save(Path.Combine(ArtifactDirectory, "codeview-line-separators-selected.png"), PngBitmapEncoderOptions.Default);
		}
		finally
		{
			try { window.Close(); } catch { }
			Dispatcher.UIThread.RunJobs();
		}
	}
}
