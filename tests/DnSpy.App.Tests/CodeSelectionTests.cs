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
using Xunit;

namespace DnSpy.App.Tests;

public sealed class CodeSelectionTests
{
	private static string SampleAssemblyPath => typeof(DnSpy.SampleLibrary.TaskBoard).Assembly.Location;

	private static void ForceRender(Window window)
	{
		Dispatcher.UIThread.RunJobs();
		AvaloniaHeadlessPlatform.ForceRenderTimerTick(2);
		Dispatcher.UIThread.RunJobs();
	}

	[AvaloniaFact]
	public async Task CodeView_LeftClickDrag_SelectsText_AndContextMenuExists()
	{
		var profile = Path.Combine(Path.GetTempPath(), "dnspy-next-selection-" + Guid.NewGuid().ToString("N"));
		var settings = new SettingsService(profile);
		var dialogs = new HeadlessDialogService();
		var vm = new MainWindowViewModel(settings, dialogs);
		vm.ApplyTheme(ThemeKind.Dark);
		var window = new MainWindow { DataContext = vm, Width = 1360, Height = 860 };
		try
		{
			window.Show();
			ForceRender(window);
			Assert.True(await vm.OpenAssemblyAsync(SampleAssemblyPath, showErrors: false));
			var assembly = vm.Workspace.Assemblies.Single();
			var type = assembly.FindTypeNode("DnSpy.SampleLibrary.TaskBoard")!;
			var doc = await vm.OpenEntityAsync(assembly, type, DecompilerLanguage.CSharp);
			Assert.NotNull(doc);
			ForceRender(window);

			var codeView = window.GetVisualDescendants().OfType<CodeView>().FirstOrDefault();
			Assert.NotNull(codeView);
			Assert.NotNull(codeView!.ContextMenu);
			Assert.True(codeView.ContextMenu!.Items.Count >= 10, "The code context menu should expose editing, navigation and text actions.");
			Assert.True(codeView.Bounds.Width > 300);
			Assert.True(codeView.Bounds.Height > 200);

			// Drag from inside the code text across several lines. The gutter is ~50 px wide, so
			// start well inside the text area.
			var origin = codeView.TranslatePoint(new Point(0, 0), window) ?? throw new InvalidOperationException("CodeView is not in the visual tree.");
			var start = origin + new Point(160, 95);
			var mid = origin + new Point(260, 125);
			var end = origin + new Point(360, 150);
			window.MouseDown(start, MouseButton.Left, RawInputModifiers.None);
			window.MouseMove(mid, RawInputModifiers.LeftMouseButton);
			window.MouseMove(end, RawInputModifiers.LeftMouseButton);
			window.MouseUp(end, MouseButton.Left, RawInputModifiers.None);
			ForceRender(window);
			Dispatcher.UIThread.RunJobs();

			Assert.True(codeView.HasSelection, "Dragging with the left mouse button should select code.");
			var selected = codeView.SelectedText;
			Assert.False(string.IsNullOrWhiteSpace(selected));
			Assert.DoesNotContain('\0', selected);

			// Capture the selection highlight for visual verification.
			ForceRender(window);
			var frame = window.CaptureRenderedFrame();
			Assert.NotNull(frame);
			var dir = Path.Combine(Path.GetTempPath(), "dnspy-next-headless-tests");
			Directory.CreateDirectory(dir);
			frame!.Save(Path.Combine(dir, "code-drag-selection.png"), PngBitmapEncoderOptions.Default);

			// Clicking without dragging clears the old selection and places the caret.
			var click = origin + new Point(180, 70);
			window.MouseDown(click, MouseButton.Left, RawInputModifiers.None);
			window.MouseUp(click, MouseButton.Left, RawInputModifiers.None);
			ForceRender(window);
			Assert.False(codeView.HasSelection);
			Assert.True(codeView.CaretLine >= 1);
			Assert.True(codeView.CaretColumn >= 1);
		}
		finally
		{
			try { window.Close(); } catch { }
			Dispatcher.UIThread.RunJobs();
			try { if (Directory.Exists(profile)) Directory.Delete(profile, true); } catch { }
		}
	}
}
