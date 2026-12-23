using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DnSpy.App.Controls;
using DnSpy.App.Services;
using DnSpy.App.ViewModels;
using DnSpy.App.Views;
using DnSpy.Core;
using DnSpy.Extensions;
using Xunit;

namespace DnSpy.App.Tests;

public sealed class DebuggerCodeIntegrationTests
{
	private static string ArtifactDirectory => Path.Combine(Path.GetTempPath(), "dnspy-next-headless-tests");

	static DebuggerCodeIntegrationTests()
	{
		try
		{
			var candidate = Path.Combine(FindRepoRoot(), "tools", OperatingSystem.IsWindows() ? "netcoredbg-win64" : "netcoredbg", OperatingSystem.IsWindows() ? "netcoredbg.exe" : "netcoredbg");
			if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("NETCOREDBG_PATH")) && File.Exists(candidate))
				Environment.SetEnvironmentVariable("NETCOREDBG_PATH", candidate);
		}
		catch
		{
			// Path discovery failures surface in the individual tests.
		}
	}

	private sealed class TestSession : IDisposable
	{
		public string ProfileDirectory { get; }
		public SettingsService Settings { get; }
		public HeadlessDialogService Dialogs { get; }
		public MainWindowViewModel Vm { get; }
		public MainWindow Window { get; }

		public TestSession()
		{
			ProfileDirectory = Path.Combine(Path.GetTempPath(), "dnspy-next-debugcode-" + Guid.NewGuid().ToString("N"));
			Settings = new SettingsService(ProfileDirectory);
			Dialogs = new HeadlessDialogService();
			Vm = new MainWindowViewModel(Settings, Dialogs);
			Vm.ApplyTheme(ThemeKind.Dark);
			Window = new MainWindow
			{
				DataContext = Vm,
				Width = 1360,
				Height = 860,
			};
			Window.Show();
			Dispatcher.UIThread.RunJobs();
		}

		public async Task<LoadedAssembly> OpenSampleConsoleAsync()
		{
			string dll = EnsureSampleConsole();
			Assert.True(await Vm.OpenAssemblyAsync(dll, showErrors: false));
			Dispatcher.UIThread.RunJobs();
			return Vm.Workspace.Assemblies.Single();
		}

		public CodeDocumentView GetDocumentView(CodeDocumentViewModel doc)
		{
			var view = Window.GetVisualDescendants().OfType<CodeDocumentView>()
				.FirstOrDefault(v => ReferenceEquals(v.DataContext, doc));
			Assert.NotNull(view);
			return view!;
		}

		public void Dispose()
		{
			try { Window.ActiveDebuggerWindow?.CloseWindow(); } catch { }
			try { Window.Close(); } catch { }
			Dispatcher.UIThread.RunJobs();
			try
			{
				if (Directory.Exists(ProfileDirectory))
					Directory.Delete(ProfileDirectory, recursive: true);
			}
			catch
			{
				// best effort
			}
		}
	}

	private static string FindRepoRoot()
	{
		var current = new DirectoryInfo(AppContext.BaseDirectory);
		while (current is not null)
		{
			if (File.Exists(Path.Combine(current.FullName, "samples", "DnSpy.SampleConsole", "Program.cs")) &&
				Directory.Exists(Path.Combine(current.FullName, "tools", "netcoredbg")))
				return current.FullName;
			current = current.Parent;
		}
		throw new InvalidOperationException($"Could not locate the dnSpy repository root from '{AppContext.BaseDirectory}'.");
	}

	private static string SampleProjectDirectory => Path.Combine(FindRepoRoot(), "samples", "DnSpy.SampleConsole");
	private static string SampleSourcePath => Path.Combine(SampleProjectDirectory, "Program.cs");

	private static string EnsureSampleConsole()
	{
		string dll = Path.Combine(SampleProjectDirectory, "bin", "Debug", "net11.0", "DnSpy.SampleConsole.dll");
		if (File.Exists(dll))
			return dll;
		string csproj = Path.Combine(SampleProjectDirectory, "DnSpy.SampleConsole.csproj");
		var psi = new ProcessStartInfo("dotnet", $"build \"{csproj}\" -c Debug --nologo -v q")
		{
			RedirectStandardOutput = true,
			RedirectStandardError = true,
			UseShellExecute = false,
			WorkingDirectory = FindRepoRoot(),
		};
		using var process = Process.Start(psi) ?? throw new InvalidOperationException("Could not start 'dotnet build' for DnSpy.SampleConsole.");
		string stdout = process.StandardOutput.ReadToEnd();
		string stderr = process.StandardError.ReadToEnd();
		if (!process.WaitForExit(120_000))
		{
			try { process.Kill(entireProcessTree: true); } catch { }
			throw new InvalidOperationException("Timed out building DnSpy.SampleConsole.");
		}
		if (!File.Exists(dll))
			throw new InvalidOperationException($"DnSpy.SampleConsole did not build to '{dll}'.{Environment.NewLine}{stdout}{Environment.NewLine}{stderr}");
		return dll;
	}

	private static int FindSourceLine(string marker)
	{
		string[] lines = File.ReadAllLines(SampleSourcePath);
		for (int i = 0; i < lines.Length; i++)
		{
			if (lines[i].TrimStart().StartsWith(marker, StringComparison.Ordinal))
				return i + 1;
		}
		for (int i = 0; i < lines.Length; i++)
		{
			if (lines[i].Contains(marker, StringComparison.Ordinal))
				return i + 1;
		}
		throw new InvalidOperationException($"Marker '{marker}' was not found in '{SampleSourcePath}'.");
	}

	private static int FindDocumentLine(string text, string marker)
	{
		string[] lines = text.Replace("\r\n", "\n").Split('\n');
		for (int i = 0; i < lines.Length; i++)
		{
			if (lines[i].Contains(marker, StringComparison.Ordinal))
				return i + 1;
		}
		throw new InvalidOperationException($"Marker '{marker}' was not found in the document.");
	}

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
		Assert.True(bytes.Length > 10_000, $"Rendered frame '{name}' looks empty ({bytes.Length} bytes).");
		return bytes;
	}

	private static async Task<bool> WaitUntilAsync(Func<bool> condition, int timeoutMs = 8000)
	{
		var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
		while (DateTime.UtcNow < deadline)
		{
			if (condition())
				return true;
			await Task.Delay(5);
		}
		return condition();
	}

	private static async Task<CodeDocumentViewModel> OpenProgramMethodAsync(TestSession session, LoadedAssembly assembly, string methodName, DecompilerLanguage language = DecompilerLanguage.CSharp)
	{
		var typeNode = assembly.FindTypeNode("DnSpy.SampleConsole.Program");
		Assert.NotNull(typeNode);
		var methodNode = typeNode!.GetChildren().FirstOrDefault(n => n.Kind == AssemblyNodeKind.Method && n.Name == methodName);
		Assert.NotNull(methodNode);
		var doc = await session.Vm.OpenEntityAsync(assembly, methodNode!, language);
		Assert.NotNull(doc);
		ForceRender(session.Window);
		return doc!;
	}

	// ---------------------------------------------------------------------
	// Mapping
	// ---------------------------------------------------------------------

	[AvaloniaFact]
	public async Task DecompiledCSharpAndIL_Documents_MapToRealPdbSourceLines()
	{
		using var session = new TestSession();
		var assembly = await session.OpenSampleConsoleAsync();
		var integration = session.Window.DebugIntegration;
		Assert.NotNull(integration);

		// Decompiled C# method: Add() text "return a + b;" maps to the PDB statement at Program.cs:12.
		var addDoc = await OpenProgramMethodAsync(session, assembly, "Add");
		var addMap = await integration!.GetDocumentMapAsync(addDoc);
		Assert.True(addMap.IsSupported);
		Assert.True(addMap.HasMappings, addMap.Status);
		int addLine = FindDocumentLine(addDoc.Text, "return a + b;");
		var addEntry = addMap.FindByDocumentLine(addLine);
		Assert.NotNull(addEntry);
		Assert.EndsWith("Program.cs", addEntry!.SourcePath, StringComparison.Ordinal);
		Assert.Equal(FindSourceLine("int sum = a + b;"), addEntry.SourceLine);
		Assert.Equal(0x06000001, addEntry.MethodToken);
		Assert.Equal(addLine, addMap.FindDisplayLineForSource(addEntry.SourcePath, addEntry.SourceLine));
		// The folded continuation PDB line 13 ("return sum;") also maps to the displayed return statement.
		Assert.Equal(addLine, addMap.FindDisplayLineForSource(addEntry.SourcePath, FindSourceLine("return sum;")));

		// Decompiled C# method: Main() "Add(2, 3)" maps to Program.cs:18.
		var mainDoc = await OpenProgramMethodAsync(session, assembly, "Main");
		var mainMap = await integration.GetDocumentMapAsync(mainDoc);
		int mainLine = FindDocumentLine(mainDoc.Text, "Add(2, 3)");
		var mainEntry = mainMap.FindByDocumentLine(mainLine);
		Assert.NotNull(mainEntry);
		Assert.EndsWith("Program.cs", mainEntry!.SourcePath, StringComparison.Ordinal);
		Assert.Equal(FindSourceLine("int result = Add(2, 3);"), mainEntry.SourceLine);
		Assert.Equal(mainLine, mainMap.FindDisplayLineForSource(mainEntry.SourcePath, mainEntry.SourceLine));
		int returnLine = FindDocumentLine(mainDoc.Text, "return 0;");
		var returnEntry = mainMap.FindByDocumentLine(returnLine);
		Assert.NotNull(returnEntry);
		Assert.Equal(FindSourceLine("return 0;"), returnEntry!.SourceLine);

		// Type document (Program) maps both methods in one syntax tree.
		var typeNode = assembly.FindTypeNode("DnSpy.SampleConsole.Program")!;
		var typeDoc = await session.Vm.OpenEntityAsync(assembly, typeNode, DecompilerLanguage.CSharp);
		Assert.NotNull(typeDoc);
		var typeMap = await integration.GetDocumentMapAsync(typeDoc!);
		int typeMainLine = FindDocumentLine(typeDoc!.Text, "Add(2, 3)");
		var typeMainEntry = typeMap.FindByDocumentLine(typeMainLine);
		Assert.NotNull(typeMainEntry);
		Assert.Equal(FindSourceLine("int result = Add(2, 3);"), typeMainEntry!.SourceLine);

		// Whole-module C# document maps the same statements.
		var moduleDoc = await session.Vm.OpenModuleAsync(assembly, DecompilerLanguage.CSharp);
		var moduleMap = await integration.GetDocumentMapAsync(moduleDoc);
		Assert.True(moduleMap.HasMappings, moduleMap.Status);
		int moduleMainLine = FindDocumentLine(moduleDoc.Text, "Add(2, 3)");
		var moduleMainEntry = moduleMap.FindByDocumentLine(moduleMainLine);
		Assert.NotNull(moduleMainEntry);
		Assert.Equal(FindSourceLine("int result = Add(2, 3);"), moduleMainEntry!.SourceLine);

		// IL document: IL_0005 maps to the PDB statement at Program.cs:13 ("return sum;").
		var ilDoc = await OpenProgramMethodAsync(session, assembly, "Add", DecompilerLanguage.IL);
		var ilMap = await integration.GetDocumentMapAsync(ilDoc);
		Assert.True(ilMap.HasMappings, ilMap.Status);
		int ilStartLine = FindDocumentLine(ilDoc.Text, "IL_0005:");
		var ilEntry = ilMap.FindByDocumentLine(ilStartLine);
		Assert.NotNull(ilEntry);
		Assert.EndsWith("Program.cs", ilEntry!.SourcePath, StringComparison.Ordinal);
		Assert.Equal(FindSourceLine("return sum;"), ilEntry.SourceLine);
		Assert.Equal(0x06000001, ilEntry.MethodToken);
		Assert.Equal(5, ilEntry.ILOffset);

		// Whole-module IL document maps instructions through the per-method token headers.
		var moduleIlDoc = await session.Vm.OpenModuleAsync(assembly, DecompilerLanguage.IL);
		var moduleIlMap = await integration.GetDocumentMapAsync(moduleIlDoc);
		Assert.True(moduleIlMap.HasMappings, moduleIlMap.Status);
		int moduleIlLine = FindDocumentLine(moduleIlDoc.Text, "IL_0005:");
		var moduleIlEntry = moduleIlMap.FindByDocumentLine(moduleIlLine);
		Assert.NotNull(moduleIlEntry);
		Assert.Equal(FindSourceLine("return sum;"), moduleIlEntry!.SourceLine);
		Assert.Equal(0x06000001, moduleIlEntry.MethodToken);
		Assert.Equal(5, moduleIlEntry.ILOffset);
	}

	// ---------------------------------------------------------------------
	// Glyph margin / keyboard / context menu
	// ---------------------------------------------------------------------

	[AvaloniaFact]
	public async Task GlyphMargin_Keyboard_ContextMenu_Settings_And_Markers_UseRealMapping()
	{
		using var session = new TestSession();
		var assembly = await session.OpenSampleConsoleAsync();
		var integration = session.Window.DebugIntegration!;
		var doc = await OpenProgramMethodAsync(session, assembly, "Add");
		var view = session.GetDocumentView(doc);
		var viewer = view.Viewer;
		int displayLine = FindDocumentLine(doc.Text, "return a + b;");
		int expectedSourceLine = FindSourceLine("int sum = a + b;");

		// F9 at the caret adds a real breakpoint at the mapped source line (no DebuggerWindow required yet).
		doc.CaretLine = displayLine;
		doc.CaretColumn = 1;
		ForceRender(session.Window);
		session.Window.KeyPress(Key.F9, RawInputModifiers.None, PhysicalKey.F9, null);
		Assert.True(await WaitUntilAsync(() => integration.Breakpoints.Count == 1));
		var bp = Assert.Single(integration.Breakpoints);
		Assert.EndsWith("Program.cs", bp.FilePath, StringComparison.Ordinal);
		Assert.Equal(expectedSourceLine, bp.Line);
		Assert.True(bp.Enabled);

		// Glyph marker and tooltip are updated from the shared store + real mapping.
		Assert.True(await WaitUntilAsync(() => viewer.GetGlyphMarkerAtLine(displayLine) is not null));
		var marker = viewer.GetGlyphMarkerAtLine(displayLine)!;
		Assert.Equal(CodeGlyphKind.BreakpointEnabled, marker.Kind);
		Assert.Contains("Program.cs:" + expectedSourceLine, marker.ToolTip);
		Assert.True(viewer.TryShowGlyphTooltip(displayLine));
		Assert.Contains("Program.cs:" + expectedSourceLine, viewer.ActiveGlyphTooltipText);
		viewer.HideGlyphTooltip();
		CapturePng(session.Window, "debugger-code-breakpoint");

		// Clicking the glyph margin toggles the breakpoint (delete then add).
		var origin = viewer.TranslatePoint(new Point(0, 0), session.Window) ?? throw new InvalidOperationException("CodeView not in visual tree.");
		var glyphPoint = origin + viewer.GetGlyphMarginPoint(displayLine);
		session.Window.MouseDown(glyphPoint, MouseButton.Left, RawInputModifiers.None);
		session.Window.MouseUp(glyphPoint, MouseButton.Left, RawInputModifiers.None);
		Assert.True(await WaitUntilAsync(() => integration.Breakpoints.Count == 0));
		Assert.True(await WaitUntilAsync(() => viewer.GetGlyphMarkerAtLine(displayLine) is null));
		// Click elsewhere first so this glyph click is a fresh single click (not a double-click),
		// without waiting out the double-click interval.
		var elsewherePoint = origin + viewer.GetPointForPosition(Math.Max(0, displayLine - 1), 10);
		session.Window.MouseDown(elsewherePoint, MouseButton.Left, RawInputModifiers.None);
		session.Window.MouseUp(elsewherePoint, MouseButton.Left, RawInputModifiers.None);
		Dispatcher.UIThread.RunJobs();
		session.Window.MouseDown(glyphPoint, MouseButton.Left, RawInputModifiers.None);
		session.Window.MouseUp(glyphPoint, MouseButton.Left, RawInputModifiers.None);
		Assert.True(await WaitUntilAsync(() => integration.Breakpoints.Count == 1));
		Assert.True(await WaitUntilAsync(() => viewer.GetGlyphMarkerAtLine(displayLine) is not null));

		// Ctrl+F9 toggles enabled/disabled and the glyph changes to the disabled marker.
		doc.CaretLine = displayLine;
		ForceRender(session.Window);
		session.Window.KeyPress(Key.F9, RawInputModifiers.Control, PhysicalKey.F9, null);
		Assert.True(await WaitUntilAsync(() => integration.Breakpoints.Count == 1 && !integration.Breakpoints[0].Enabled));
		Assert.True(await WaitUntilAsync(() => viewer.GetGlyphMarkerAtLine(displayLine)?.Kind == CodeGlyphKind.BreakpointDisabled));
		session.Window.KeyPress(Key.F9, RawInputModifiers.Control, PhysicalKey.F9, null);
		Assert.True(await WaitUntilAsync(() => integration.Breakpoints.Count == 1 && integration.Breakpoints[0].Enabled));
		Assert.True(await WaitUntilAsync(() => viewer.GetGlyphMarkerAtLine(displayLine)?.Kind == CodeGlyphKind.BreakpointEnabled));

		// Context menu exposes the baseline debug group and dynamic headers.
		ForceRender(session.Window);
		view.RefreshContextMenuState();
		var menu = viewer.ContextMenu!;
		var headers = menu.Items.OfType<MenuItem>().Select(m => m.Header as string ?? "").ToList();
		Assert.Contains("Start Debugging", headers);
		Assert.Contains("Delete Breakpoint", headers);
		Assert.Contains("Add Tracepoint…", headers);
		Assert.Contains("Disable Breakpoint", headers);
		Assert.Contains("Breakpoint Settings…", headers);
		Assert.Contains("Add Class Breakpoint", headers);
		Assert.Contains("Add Class Tracepoint…", headers);
		Assert.Contains("Break When Exception Thrown", headers);
		Assert.Contains("Show Next Statement", headers);
		Assert.Contains("Go To Disassembly", headers);
		Assert.Contains("Copy MD Token", headers); // existing viewer items preserved
		var settingsItem = menu.Items.OfType<MenuItem>().First(m => m.Name == "DebugBreakpointSettingsItem");
		Assert.True(settingsItem.IsEnabled);

		// Breakpoint Settings dialog edits the existing mapped breakpoint and updates options/glyph.
		var settingsTask = view.OpenBreakpointSettingsForContextLineAsync();
		Assert.True(await WaitUntilAsync(() => view.ActiveBreakpointSettingsDialog is not null));
		var dialog = view.ActiveBreakpointSettingsDialog!;
		Assert.Equal("Breakpoint Settings", dialog.Title);
		Assert.True(dialog.ViewModel.IsEdit);
		Assert.Equal(expectedSourceLine.ToString(), dialog.ViewModel.LineText);
		dialog.ViewModel.ConditionEnabled = true;
		dialog.ViewModel.ConditionText = "a == 2";
		Assert.True(dialog.TryAccept());
		Assert.True(await settingsTask);
		Assert.True(await WaitUntilAsync(() => integration.Breakpoints.Count == 1 && integration.Breakpoints[0].Spec.Condition == "a == 2"));
		Assert.True(await WaitUntilAsync(() => viewer.GetGlyphMarkerAtLine(displayLine)?.Kind == CodeGlyphKind.AdvancedBreakpointEnabled));
		Assert.Contains("Condition: a == 2", viewer.GetGlyphMarkerAtLine(displayLine)!.ToolTip);

		// Add Tracepoint opens the tracepoint-mode settings dialog and adds a tracepoint.
		var traceTask = view.AddTracepointAtContextLineAsync();
		Assert.True(await WaitUntilAsync(() => view.ActiveBreakpointSettingsDialog is not null));
		var traceDialog = view.ActiveBreakpointSettingsDialog!;
		Assert.True(traceDialog.ViewModel.TraceEnabled);
		Assert.False(traceDialog.ViewModel.CanAccept); // empty log message cannot be accepted
		traceDialog.ViewModel.TraceText = "a={a}, b={b}";
		Assert.True(traceDialog.TryAccept());
		Assert.True(await traceTask);
		Assert.True(await WaitUntilAsync(() => integration.Breakpoints.Count == 1 && integration.Breakpoints[0].IsTracepoint));
		Assert.True(await WaitUntilAsync(() => viewer.GetGlyphMarkerAtLine(displayLine)?.Kind == CodeGlyphKind.AdvancedTracepointEnabled));

		// Right-click inside the glyph margin records the glyph context line.
		var rightPoint = origin + viewer.GetGlyphMarginPoint(displayLine);
		session.Window.MouseDown(rightPoint, MouseButton.Right, RawInputModifiers.None);
		session.Window.MouseUp(rightPoint, MouseButton.Right, RawInputModifiers.None);
		ForceRender(session.Window);
		Assert.True(viewer.ContextInGlyphMargin);
		Assert.Equal(displayLine - 1, viewer.ContextPosition.Line);
		if (viewer.ContextMenu!.IsOpen)
			viewer.ContextMenu.Close();
		ForceRender(session.Window);
	}

	// ---------------------------------------------------------------------
	// End-to-end DAP from decompiled code view
	// ---------------------------------------------------------------------

	[AvaloniaFact]
	public async Task EndToEnd_BreakpointSetFromDecompiledCSharpView_HitsAndShowsCurrentStatementMarker()
	{
		if (!OperatingSystem.IsLinux())
			return;
		using var session = new TestSession();
		var debugging = session.Vm.Extensions.Get<IFullDebuggerExtension>()?.Debugging;
		Assert.NotNull(debugging);
		Assert.NotNull(debugging!.FindNetCoreDbgPath());
		Assert.True(File.Exists(debugging.FindNetCoreDbgPath()!));

		var assembly = await session.OpenSampleConsoleAsync();
		var integration = session.Window.DebugIntegration!;
		var addDoc = await OpenProgramMethodAsync(session, assembly, "Add");
		var view = session.GetDocumentView(addDoc);
		var viewer = view.Viewer;
		int displayLine = FindDocumentLine(addDoc.Text, "return a + b;");
		int expectedSourceLine = FindSourceLine("int sum = a + b;");

		// Open the type document after Add so Show Next Statement has an open non-active mapping target too.
		var typeNode = assembly.FindTypeNode("DnSpy.SampleConsole.Program")!;
		var typeDoc = await session.Vm.OpenEntityAsync(assembly, typeNode, DecompilerLanguage.CSharp, forceNewTab: true);
		Assert.NotNull(typeDoc);
		session.Vm.ActivateDocument(addDoc);
		ForceRender(session.Window);
		view = session.GetDocumentView(addDoc);
		viewer = view.Viewer;

		// Toggle the breakpoint from the code view (F9); it maps to Program.cs:12.
		addDoc.CaretLine = displayLine;
		ForceRender(session.Window);
		session.Window.KeyPress(Key.F9, RawInputModifiers.None, PhysicalKey.F9, null);
		Assert.True(await WaitUntilAsync(() => integration.Breakpoints.Count == 1));
		var stored = Assert.Single(integration.Breakpoints);
		Assert.Equal(expectedSourceLine, stored.Line);

		// Open the Debugger window from the main window integration; stored breakpoints sync into its VM.
		var window = integration.EnsureDebuggerWindow();
		Assert.NotNull(window);
		Assert.True(await WaitUntilAsync(() => window!.ViewModel.Breakpoints.Count == 1));
		Assert.False(window!.ViewModel.StopAtEntry);

		// Launch the sample console and wait for the real DAP stop at the mapped source line.
		string sample = EnsureSampleConsole();
		Assert.True(await window.LaunchAsync(sample, null, stopAtEntry: false));
		Assert.True(await window.WaitForStoppedAsync(20_000),
			$"Debugger did not stop at the mapped breakpoint. State={window.ViewModel.StateText}, Status={window.ViewModel.CurrentStatus}{Environment.NewLine}{window.ViewModel.OutputText}");
		ForceRender(session.Window);
		var topFrame = window.ViewModel.StackFrames[0];
		Assert.Contains("Add", topFrame.FunctionName);
		Assert.Equal(expectedSourceLine, topFrame.Line);
		Assert.EndsWith("Program.cs", topFrame.SourcePath ?? "", StringComparison.Ordinal);
		Assert.NotNull(integration.CurrentSourceLocation);
		Assert.Equal(expectedSourceLine, integration.CurrentSourceLocation!.Line);

		// Current statement marker is drawn on the mapped decompiled line.
		Assert.True(await WaitUntilAsync(() => viewer.CurrentStatementLine == displayLine),
			$"Expected current statement at display line {displayLine}, got {viewer.CurrentStatementLine}. Map={view.CurrentDebugMap?.Status}; viewDoc={(view.DataContext as CodeDocumentViewModel)?.Title}; active={session.Vm.ActiveDocument?.Title}; views={session.Window.GetVisualDescendants().OfType<CodeDocumentView>().Count(v => v.IsVisible)}; glyphs={view.DebugGlyphMarkers.Count}");
		Assert.True(viewer.GetGlyphMarkerAtLine(displayLine) is not null);
		Assert.True(integration.CanShowNextStatement);
		CapturePng(session.Window, "debugger-code-current-statement");

		// F10 routed from the main window steps over to the next source line; the folded hidden
		// continuation still maps Program.cs:13 to the same displayed statement.
		int nextSourceLine = FindSourceLine("return sum;");
		session.Window.KeyPress(Key.F10, RawInputModifiers.None, PhysicalKey.F10, null);
		Assert.True(await WaitUntilAsync(() => window.ViewModel.IsPaused &&
			window.ViewModel.SelectedFrame is { } stepFrame && stepFrame.Line == nextSourceLine, 10_000),
			$"F10 step over did not reach line {nextSourceLine}. State={window.ViewModel.StateText}, Status={window.ViewModel.CurrentStatus}, line={window.ViewModel.SelectedFrame?.Line}");
		Assert.True(await WaitUntilAsync(() => viewer.CurrentStatementLine == displayLine));

		// Ctrl+Shift+F5 routed from the main window restarts and stops at the mapped breakpoint again.
		session.Window.KeyPress(Key.F5, RawInputModifiers.Control | RawInputModifiers.Shift, PhysicalKey.F5, null);
		Assert.True(await WaitUntilAsync(() => window.ViewModel.IsPaused &&
			window.ViewModel.SelectedFrame is { } restartFrame && restartFrame.Line == expectedSourceLine, 20_000),
			$"Restart did not stop at the mapped breakpoint. State={window.ViewModel.StateText}, Status={window.ViewModel.CurrentStatus}, line={window.ViewModel.SelectedFrame?.Line}");
		ForceRender(session.Window);
		Assert.True(await WaitUntilAsync(() => viewer.CurrentStatementLine == displayLine));

		// Show Next Statement (Alt+Multiply) activates the open document that maps the current source line.
		session.Vm.ActivateDocument(typeDoc!);
		ForceRender(session.Window);
		session.Window.KeyPress(Key.Multiply, RawInputModifiers.Alt, PhysicalKey.None, null);
		Assert.True(await WaitUntilAsync(() => ReferenceEquals(session.Vm.ActiveDocument, addDoc)),
			$"Alt+Multiply did not navigate to the mapped statement (active={session.Vm.ActiveDocument?.Title}).");
		ForceRender(session.Window);
		view = session.GetDocumentView(addDoc);
		viewer = view.Viewer;
		Assert.Equal(displayLine, viewer.CaretLine);

		// Go To Disassembly shows real native Iced disassembly (or managed IL clearly labelled
		// "IL (managed)") in the debugger pane for the stopped frame, without replacing the code tab.
		Assert.True(await view.GoToDisassemblyAsync());
		ForceRender(session.Window);
		Assert.True(window.ViewModel.ShowDisassemblyPane);
		Assert.True(window.ViewModel.HasDisassemblyLines || window.ViewModel.DisassemblyIsError);
		Assert.True(window.ViewModel.DisassemblyIsManagedIL || window.ViewModel.DisassemblySourceText.Length > 0);
		Assert.Contains(window.ViewModel.DisassemblyLines, line => !string.IsNullOrWhiteSpace(line.DisplayText));
		Assert.Equal(CodeDocumentKind.CSharp, session.Vm.ActiveDocument!.Kind);
		session.Vm.ActivateDocument(addDoc);
		ForceRender(session.Window);
		view = session.GetDocumentView(addDoc);
		viewer = view.Viewer;

		// F5 routed from the main window continues: the current statement marker clears when running.
		session.Window.KeyPress(Key.F5, RawInputModifiers.None, PhysicalKey.F5, null);
		Assert.True(await WaitUntilAsync(() => integration.CurrentSourceLocation is null || !window.ViewModel.IsPaused, 10_000));
		Assert.True(await WaitUntilAsync(() => viewer.CurrentStatementLine is null));
		Assert.True(await WaitUntilAsync(() => window.ViewModel.IsExited || window.ViewModel.IsNotDebugging, 10_000));
		window.CloseWindow();
		ForceRender(session.Window);
		Assert.Single(integration.Breakpoints);
		Assert.True(await WaitUntilAsync(() => viewer.GetGlyphMarkerAtLine(displayLine) is not null));

		// Reopen: the shared store pushes the persisted breakpoint into the new DebuggerWindow VM.
		var reopened = integration.EnsureDebuggerWindow();
		Assert.NotNull(reopened);
		Assert.True(await WaitUntilAsync(() => reopened!.ViewModel.Breakpoints.Count == 1));
		Assert.Equal(expectedSourceLine, reopened!.ViewModel.Breakpoints[0].Line);
	}

	// ---------------------------------------------------------------------
	// Class breakpoints / Debug menu
	// ---------------------------------------------------------------------

	[AvaloniaFact]
	public async Task ClassBreakpoints_MapToMethodEntrySourceLines_AndDebugMenuHasDebugCommands()
	{
		using var session = new TestSession();
		var assembly = await session.OpenSampleConsoleAsync();
		var integration = session.Window.DebugIntegration!;
		var typeNode = assembly.FindTypeNode("DnSpy.SampleConsole.Program")!;
		var typeDoc = await session.Vm.OpenEntityAsync(assembly, typeNode, DecompilerLanguage.CSharp);
		Assert.NotNull(typeDoc);
		ForceRender(session.Window);
		var view = session.GetDocumentView(typeDoc!);

		int added = await view.AddClassBreakpointAsync(tracepoint: false);
		Assert.True(added >= 2, $"Expected breakpoints for Add and Main, got {added}.");
		var lines = integration.Breakpoints.Where(b => b.FilePath.EndsWith("Program.cs", StringComparison.Ordinal))
			.Select(b => b.Line).Distinct().OrderBy(l => l).ToList();
		Assert.Contains(FindSourceLine("public static int Add") + 1, lines);
		Assert.Contains(FindSourceLine("public static int Main") + 1, lines);
		Assert.True(lines.Count >= 2);
		foreach (var bp in integration.Breakpoints)
			Assert.True(File.Exists(bp.FilePath), $"Breakpoint path should be a real source file: {bp.FilePath}");

		// The method-entry source breakpoints are real DAP breakpoints: launching the sample console stops on one.
		if (OperatingSystem.IsLinux())
		{
			var debugging = session.Vm.Extensions.Get<IFullDebuggerExtension>()?.Debugging;
			Assert.NotNull(debugging);
			Assert.NotNull(debugging!.FindNetCoreDbgPath());
			var window = integration.EnsureDebuggerWindow();
			Assert.NotNull(window);
			Assert.True(await WaitUntilAsync(() => window!.ViewModel.Breakpoints.Count == lines.Count));
			Assert.True(await window!.LaunchAsync(EnsureSampleConsole(), null, stopAtEntry: false));
			Assert.True(await window.WaitForStoppedAsync(20_000),
				$"Class breakpoints did not hit. State={window.ViewModel.StateText}, Status={window.ViewModel.CurrentStatus}{Environment.NewLine}{window.ViewModel.OutputText}");
			var frame = window.ViewModel.StackFrames[0];
			Assert.Contains("Main", frame.FunctionName);
			Assert.Equal(FindSourceLine("public static int Main") + 1, frame.Line);
			Assert.Contains(frame.Line, lines);
			window.CloseWindow();
			ForceRender(session.Window);
		}

		// Debug menu has the baseline breakpoint run commands and Show Next Statement / Go To Disassembly items.
		var menu = session.Window.GetVisualDescendants().OfType<Menu>().First();
		var debug = menu.Items.OfType<MenuItem>().First(i => (i.Header as string)?.Replace("_", "") == "Debug");
		var headers = debug.Items.OfType<MenuItem>().Select(i => (i.Header as string ?? "").Replace("_", "")).ToList();
		Assert.Contains("Delete All Breakpoints", headers);
		Assert.Contains("Enable All Breakpoints", headers);
		Assert.Contains("Disable All Breakpoints", headers);
		Assert.Contains("Show Next Statement", headers);
		Assert.Contains("Go To Disassembly", headers);

		// Ctrl+F9 routing and Ctrl+Shift+F9 delete-all work from the main window.
		int caretLine = FindDocumentLine(typeDoc!.Text, "Add(2, 3)");
		typeDoc.CaretLine = caretLine;
		ForceRender(session.Window);
		view.RefreshContextMenuState();
		// Class breakpoints map to method entry lines; disable all / enable all from the Debug menu.
		Assert.True(await integration.SetAllBreakpointsEnabledAsync(false) >= 2);
		Assert.All(integration.Breakpoints, bp => Assert.False(bp.Enabled));
		Assert.True(await WaitUntilAsync(() => view.DebugGlyphMarkers.Count > 0 && view.DebugGlyphMarkers.All(m => m.Kind is CodeGlyphKind.BreakpointDisabled or CodeGlyphKind.AdvancedBreakpointDisabled)));
		session.Window.KeyPress(Key.F9, RawInputModifiers.Control | RawInputModifiers.Shift, PhysicalKey.F9, null);
		Assert.True(await WaitUntilAsync(() => integration.Breakpoints.Count == 0));

		// Add Class Tracepoint opens the tracepoint settings dialog and adds method-entry tracepoints.
		var classTraceTask = view.AddClassBreakpointAsync(tracepoint: true);
		Assert.True(await WaitUntilAsync(() => view.ActiveBreakpointSettingsDialog is not null));
		var classTraceDialog = view.ActiveBreakpointSettingsDialog!;
		Assert.True(classTraceDialog.ViewModel.TraceEnabled);
		classTraceDialog.ViewModel.TraceText = "class hit {a}";
		Assert.True(classTraceDialog.TryAccept());
		Assert.True(await classTraceTask >= 2);
		Assert.All(integration.Breakpoints, bp => Assert.True(bp.IsTracepoint));
	}

	[AvaloniaFact]
	public async Task GlyphMargin_DoubleClick_OpensBreakpointSettingsAndPreservesExistingBreakpoint()
	{
		using var session = new TestSession();
		var assembly = await session.OpenSampleConsoleAsync();
		var integration = session.Window.DebugIntegration!;
		var doc = await OpenProgramMethodAsync(session, assembly, "Add");
		var view = session.GetDocumentView(doc);
		var viewer = view.Viewer;
		int displayLine = FindDocumentLine(doc.Text, "return a + b;");
		doc.CaretLine = displayLine;
		ForceRender(session.Window);
		session.Window.KeyPress(Key.F9, RawInputModifiers.None, PhysicalKey.F9, null);
		Assert.True(await WaitUntilAsync(() => integration.Breakpoints.Count == 1));
		Assert.True(await WaitUntilAsync(() => viewer.GetGlyphMarkerAtLine(displayLine) is not null));

		var origin = viewer.TranslatePoint(new Point(0, 0), session.Window) ?? throw new InvalidOperationException("CodeView not in visual tree.");
		var glyphPoint = origin + viewer.GetGlyphMarginPoint(displayLine);
		session.Window.MouseDown(glyphPoint, MouseButton.Left, RawInputModifiers.None);
		session.Window.MouseUp(glyphPoint, MouseButton.Left, RawInputModifiers.None);
		Assert.True(await WaitUntilAsync(() => integration.Breakpoints.Count == 0));
		session.Window.MouseDown(glyphPoint, MouseButton.Left, RawInputModifiers.None);
		session.Window.MouseUp(glyphPoint, MouseButton.Left, RawInputModifiers.None);

		Assert.True(await WaitUntilAsync(() => view.ActiveBreakpointSettingsDialog is not null),
			$"Double-click did not open Breakpoint Settings (breakpoints={integration.Breakpoints.Count}).");
		var dialog = view.ActiveBreakpointSettingsDialog!;
		Assert.True(dialog.ViewModel.IsEdit, "Double-click should edit the existing breakpoint.");
		Assert.Equal(FindSourceLine("int sum = a + b;").ToString(), dialog.ViewModel.LineText);
		Assert.Single(integration.Breakpoints);
		dialog.Close();
		Assert.True(await WaitUntilAsync(() => view.ActiveBreakpointSettingsDialog is null));
		Assert.Single(integration.Breakpoints);
	}

	[AvaloniaFact]
	public async Task StartDebugging_FromContextAndShortcuts_OpenDebugProgram_AndWireFullOptions()
	{
		using var session = new TestSession();
		var assembly = await session.OpenSampleConsoleAsync();
		var doc = await OpenProgramMethodAsync(session, assembly, "Add");
		var view = session.GetDocumentView(doc);

		var settings = session.Vm.Settings;
		settings.DebuggerUseHexadecimal = false;
		settings.DebuggerSortLocals = true;
		session.Vm.ApplySettings(settings);

		// Context menu Start Debugging ensures the Debugger window, wires settings and opens Debug Program prefilled.
		var startTask = view.StartDebuggingAsync();
		Assert.True(await WaitUntilAsync(() => session.Window.ActiveDebuggerWindow?.ActiveStartDebuggingDialog is not null));
		var window = session.Window.ActiveDebuggerWindow!;
		Assert.True(window.ViewModel.IsSettingsBehaviorActive);
		Assert.False(window.ViewModel.Settings.UseHexadecimal);
		Assert.True(window.ViewModel.Settings.SortLocals);
		var dialog = window.ActiveStartDebuggingDialog!;
		Assert.Contains("DnSpy.SampleConsole.dll", dialog.ViewModel.ProgramPath);
		Assert.True(dialog.ViewModel.CanStart);
		dialog.Close();
		Assert.True(await WaitUntilAsync(() => window.ActiveStartDebuggingDialog is null));
		Assert.True(await startTask);

		// F5 from the main window opens the Debug Program dialog when not paused.
		session.Window.KeyPress(Key.F5, RawInputModifiers.None, PhysicalKey.F5, null);
		Assert.True(await WaitUntilAsync(() => window.ActiveStartDebuggingDialog is not null));
		window.ActiveStartDebuggingDialog!.Close();
		Assert.True(await WaitUntilAsync(() => window.ActiveStartDebuggingDialog is null));

		// Ctrl+F5 opens the Start Without Debugging Debug Program dialog.
		session.Window.KeyPress(Key.F5, RawInputModifiers.Control, PhysicalKey.F5, null);
		Assert.True(await WaitUntilAsync(() => session.Window.ActiveDebugProgramDialog is not null));
		var noDebugDialog = session.Window.ActiveDebugProgramDialog!;
		Assert.Contains("DnSpy.SampleConsole.dll", noDebugDialog.ViewModel.ProgramPath);
		noDebugDialog.Close();
		Assert.True(await WaitUntilAsync(() => session.Window.ActiveDebugProgramDialog is null));
	}

	[AvaloniaFact]
	public async Task BreakWhenExceptionThrown_OpensExceptionSettingsWithoutFakingSupport()
	{
		using var session = new TestSession();
		var assembly = await session.OpenSampleConsoleAsync();
		var integration = session.Window.DebugIntegration!;
		var doc = await OpenProgramMethodAsync(session, assembly, "Add");
		var view = session.GetDocumentView(doc);

		Assert.True(integration.ShowExceptionSettings(doc));
		var window = session.Window.ActiveDebuggerWindow;
		Assert.NotNull(window);
		Assert.True(await WaitUntilAsync(() => window!.ActiveExceptionSettingsDialog is not null));
		var dialog = window!.ActiveExceptionSettingsDialog!;
		Assert.True(dialog.IsVisible);
		dialog.Close();
		Assert.True(await WaitUntilAsync(() => window.ActiveExceptionSettingsDialog is null));
	}
}
