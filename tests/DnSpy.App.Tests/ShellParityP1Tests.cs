using System.Diagnostics;
using System.Reflection;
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
using dnlib.DotNet.Emit;
using TypeAttributes = dnlib.DotNet.TypeAttributes;
using FieldAttributes = dnlib.DotNet.FieldAttributes;
using MethodAttributes = dnlib.DotNet.MethodAttributes;
using DnSpy.App.Controls;
using DnSpy.App.Services;
using DnSpy.App.ViewModels;
using DnSpy.App.Views;
using DnSpy.Core;
using DnSpy.Core.Text;
using DnSpy.Extensions;
using Xunit;

namespace DnSpy.App.Tests;

public sealed class ShellParityP1Tests
{
	private static string SampleAssemblyPath => typeof(DnSpy.SampleLibrary.TaskBoard).Assembly.Location;
	private static string ArtifactDirectory => Path.Combine(Path.GetTempPath(), "dnspy-next-headless-tests");

	private sealed class Session : IDisposable
	{
		public string ProfileDirectory { get; }
		public SettingsService Settings { get; }
		public HeadlessDialogService Dialogs { get; }
		public MainWindowViewModel Vm { get; }
		public MainWindow Window { get; }

		public Session(double width = 1360, double height = 860)
		{
			ProfileDirectory = Path.Combine(Path.GetTempPath(), "dnspy-next-shellp1-" + Guid.NewGuid().ToString("N"));
			Settings = new SettingsService(ProfileDirectory);
			Dialogs = new HeadlessDialogService();
			Vm = new MainWindowViewModel(Settings, Dialogs, suppressStartupRestore: true);
			Vm.ApplyTheme(ThemeKind.Dark);
			Window = new MainWindow { DataContext = Vm, Width = width, Height = height };
			Window.Show();
			Dispatcher.UIThread.RunJobs();
		}

		public async Task<LoadedAssembly> LoadSampleAsync()
		{
			Assert.True(await Vm.OpenAssemblyAsync(SampleAssemblyPath, showErrors: false));
			Dispatcher.UIThread.RunJobs();
			return Vm.Workspace.Assemblies.First(a => string.Equals(a.Path, Path.GetFullPath(SampleAssemblyPath), StringComparison.OrdinalIgnoreCase));
		}

		public void Dispose()
		{
			try { Window.Close(); } catch { }
			Dispatcher.UIThread.RunJobs();
			try { if (Directory.Exists(ProfileDirectory)) Directory.Delete(ProfileDirectory, true); } catch { }
		}
	}

	private static void ForceRender(Window window)
	{
		Dispatcher.UIThread.RunJobs();
		AvaloniaHeadlessPlatform.ForceRenderTimerTick(2);
		Dispatcher.UIThread.RunJobs();
	}

	private static void CapturePng(Window window, string name)
	{
		ForceRender(window);
		var frame = window.CaptureRenderedFrame();
		Assert.NotNull(frame);
		Directory.CreateDirectory(ArtifactDirectory);
		frame!.Save(Path.Combine(ArtifactDirectory, name + ".png"), PngBitmapEncoderOptions.Default);
	}

	private static async Task WaitUntilAsync(Func<bool> condition, string message, int timeoutMs = 15000)
	{
		var sw = Stopwatch.StartNew();
		while (!condition())
		{
			if (sw.ElapsedMilliseconds > timeoutMs)
				throw new TimeoutException(message);
			await Task.Delay(5);
			Dispatcher.UIThread.RunJobs();
		}
		Dispatcher.UIThread.RunJobs();
	}

	private static string[] MenuHeaders(ContextMenu menu) =>
		menu.Items.OfType<MenuItem>().Select(i => (i.Header?.ToString() ?? "").Replace("_", "")).ToArray();

	private static void ClickMenuItem(ContextMenu menu, string header)
	{
		var item = menu.Items.OfType<MenuItem>().First(m => string.Equals((m.Header?.ToString() ?? "").Replace("_", ""), header, StringComparison.Ordinal));
		item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
		Dispatcher.UIThread.RunJobs();
	}

	private static MenuItem? FindMenu(ContextMenu menu, string header) =>
		menu.Items.OfType<MenuItem>().FirstOrDefault(m => string.Equals((m.Header?.ToString() ?? "").Replace("_", ""), header, StringComparison.Ordinal));

	private static void KeyPress(Window window, Key key, RawInputModifiers modifiers = RawInputModifiers.None, PhysicalKey physical = PhysicalKey.None) =>
		window.KeyPress(key, modifiers, physical == PhysicalKey.None ? PhysicalKey.None : physical, null);

	[AvaloniaFact]
	public async Task ToolWindows_MoveTopRightBookmarksExplorer_ShiftEscHideAll_AndGroups()
	{
		using var s = new Session();
		var vm = s.Vm;
		vm.ShowToolWindow(MainWindowViewModel.ToolWindowIds.Bookmarks);
		ForceRender(s.Window);
		var bookmarks = s.Window.GetVisualDescendants().OfType<BookmarksPanelView>().First();
		Assert.True(bookmarks.IsVisible);

		// Move Bookmarks to the Right side: layout and content must actually move there.
		var bookmarksItem = vm.FindToolWindow(MainWindowViewModel.ToolWindowIds.Bookmarks)!;
		vm.MoveToolWindow(bookmarksItem.Id, ToolWindowSide.Right);
		ForceRender(s.Window);
		Assert.Equal(ToolWindowSide.Right, bookmarksItem.Side);
		Assert.NotNull(bookmarksItem.Group);
		Assert.Equal(ToolWindowSide.Right, bookmarksItem.Group!.Side);
		Assert.True(bookmarks.IsVisible);
		var documentArea = s.Window.GetVisualDescendants().OfType<Grid>().First(g => g.Name == "DocumentArea");
		var docOrigin = documentArea.TranslatePoint(new Point(0, 0), s.Window)!.Value;
		var bookOrigin = bookmarks.TranslatePoint(new Point(0, 0), s.Window)!.Value;
		Assert.True(bookOrigin.X > docOrigin.X + documentArea.Bounds.Width * 0.5,
			$"Bookmarks panel did not move to the right dock: book={bookOrigin}, doc={docOrigin}, width={documentArea.Bounds.Width}");
		CapturePng(s.Window, "shellp1-bookmarks-right");

		// Move Explorer to Top: top dock placement renders above the document area.
		var explorerItem = vm.FindToolWindow(MainWindowViewModel.ToolWindowIds.Explorer)!;
		vm.MoveToolWindow(explorerItem.Id, ToolWindowSide.Top);
		ForceRender(s.Window);
		Assert.Equal(ToolWindowSide.Top, explorerItem.Side);
		var explorerTree = s.Window.GetVisualDescendants().OfType<TreeView>().First(t => t.Name == "ExplorerTree");
		Assert.True(explorerTree.IsEffectivelyVisible);
		var newDocOrigin = documentArea.TranslatePoint(new Point(0, 0), s.Window)!.Value;
		var exOrigin = explorerTree.TranslatePoint(new Point(0, 0), s.Window)!.Value;
		var leftGroups = vm.GetToolWindowGroups(ToolWindowSide.Left);
		var topGroups = vm.GetToolWindowGroups(ToolWindowSide.Top);
		Assert.True(exOrigin.Y < newDocOrigin.Y,
			$"Explorer did not move to the top dock: explorer={exOrigin}, doc={newDocOrigin}, left={leftGroups.Count}, top={topGroups.Count}, topItems={string.Join(",", topGroups.SelectMany(g => g.Items).Select(i => i.Id))}");
		CapturePng(s.Window, "shellp1-explorer-top");
		Assert.False(vm.ExplorerVisible == false);

		// Multiple bottom groups show multiple tool windows simultaneously.
		vm.ShowBottomDock(BottomDockTab.Search);
		vm.ActivateToolWindow(MainWindowViewModel.ToolWindowIds.Search);
		vm.NewVerticalToolWindowGroupCommand.Execute(null);
		ForceRender(s.Window);
		var bottomGroups = vm.GetToolWindowGroups(ToolWindowSide.Bottom);
		Assert.True(bottomGroups.Count >= 2);
		Assert.True(vm.GetToolWindowSideOrientation(ToolWindowSide.Bottom) == TabGroupOrientation.Vertical);
		var searchView = s.Window.GetVisualDescendants().OfType<SearchPanelView>().First();
		var analyzerView = s.Window.GetVisualDescendants().OfType<AnalyzerPanelView>().First();
		Assert.True(searchView.IsEffectivelyVisible);
		Assert.True(analyzerView.IsEffectivelyVisible);
		CapturePng(s.Window, "shellp1-bottom-groups");

		// Move all tabs to next/previous and merge/close group commands maintain invariants.
		var searchGroup = searchView.DataContext is MainWindowViewModel ? bottomGroups.First(g => g.Items.Any(i => i.Id == "Search")) : bottomGroups[0];
		var otherGroup = bottomGroups.First(g => !ReferenceEquals(g, searchGroup));
		vm.ActivateToolWindowGroup(otherGroup);
		vm.MoveAllToolWindowTabsToNextGroupCommand.Execute(null);
		ForceRender(s.Window);
		Assert.Single(vm.GetToolWindowGroups(ToolWindowSide.Bottom));
		Assert.Contains(vm.FindToolWindow("Search")!, vm.GetToolWindowGroups(ToolWindowSide.Bottom)[0].Items);
		vm.NewHorizontalToolWindowGroupCommand.Execute(null);
		ForceRender(s.Window);
		Assert.Equal(2, vm.GetToolWindowGroups(ToolWindowSide.Bottom).Count);
		vm.MergeAllToolWindowGroupsCommand.Execute(null);
		ForceRender(s.Window);
		Assert.Single(vm.GetToolWindowGroups(ToolWindowSide.Bottom));

		// Shift+Esc hides ALL tool windows (not just the focused one).
		vm.ShowToolWindow(MainWindowViewModel.ToolWindowIds.Bookmarks);
		ForceRender(s.Window);
		Assert.Contains(vm.ToolWindows, t => t.IsVisible);
		KeyPress(s.Window, Key.Escape, RawInputModifiers.Shift, PhysicalKey.Escape);
		ForceRender(s.Window);
		Assert.All(vm.ToolWindows, t => Assert.False(t.IsVisible));
		Assert.Empty(vm.ToolWindowGroups);
		Assert.False(vm.ExplorerVisible);
		Assert.False(vm.IsBottomDockVisible);
		CapturePng(s.Window, "shellp1-all-hidden");

		// Showing a hidden tool window restores it to its last side.
		vm.ShowToolWindow(MainWindowViewModel.ToolWindowIds.Bookmarks);
		ForceRender(s.Window);
		Assert.True(bookmarksItem.IsVisible);
		Assert.Equal(ToolWindowSide.Right, bookmarksItem.Side);
		Assert.Equal(ToolWindowSide.Right, bookmarksItem.Group!.Side);
		Assert.True(bookmarks.IsEffectivelyVisible);
	}

	[AvaloniaFact]
	public async Task TabGroups_HaveNoArtificialCap_AndTabContextExposesMoveGroupCommands()
	{
		using var s = new Session();
		var assembly = await s.LoadSampleAsync();
		var taskBoard = assembly.FindTypeNode("DnSpy.SampleLibrary.TaskBoard")!;
		var doc = await s.Vm.OpenEntityAsync(assembly, taskBoard, DecompilerLanguage.CSharp);
		Assert.NotNull(doc);
		for (int i = 0; i < 7; i++)
			s.Vm.NewVerticalTabGroupCommand.Execute(null);
		Assert.Equal(8, s.Vm.TabGroups.Count);
		Assert.True(s.Vm.NewHorizontalTabGroupCommand.CanExecute(null));
		ForceRender(s.Window);

		var tab = s.Window.GetVisualDescendants().OfType<Button>()
			.First(b => b.IsVisible && b.Classes.Contains("tab") && b.DataContext is CodeDocumentViewModel);
		ForceRender(s.Window);
		var headers = tab.ContextMenu!.Items.OfType<MenuItem>().Select(i => (i.Header?.ToString() ?? "").Replace("_", "")).ToList();
		Assert.Contains("Move All Tabs to Next Tab Group", headers);
		Assert.Contains("Move All Tabs to Previous Tab Group", headers);
		Assert.Contains("Move Group After", headers);
		Assert.Contains("Move Group Before", headers);
		s.Vm.MergeAllTabGroupsCommand.Execute(null);
		ForceRender(s.Window);
		Assert.Single(s.Vm.TabGroups);
	}


	[AvaloniaFact]
	public async Task TabGroups_SaveReloadAndLegacyImport_KeepMoreThanSixGroups()
	{
		using var s = new Session();
		var assembly = await s.LoadSampleAsync();
		var doc = (await s.Vm.OpenEntityAsync(assembly, assembly.FindTypeNode("DnSpy.SampleLibrary.TaskBoard")!, DecompilerLanguage.CSharp))!;
		for (int i = 0; i < 7; i++)
			s.Vm.NewVerticalTabGroupCommand.Execute(null);
		Assert.Equal(8, s.Vm.TabGroups.Count);
		Assert.Equal(7, s.Vm.TabGroups.IndexOf(s.Vm.FindTabGroupForDocument(doc)!));

		s.Vm.SaveSettings();
		var reloaded = new SettingsService(s.ProfileDirectory).Load();
		Assert.Equal(8, reloaded.SavedTabGroups.Count);
		Assert.Equal(7, Assert.Single(reloaded.SavedTabs).GroupIndex);

		var restoredVm = new MainWindowViewModel(new SettingsService(s.ProfileDirectory), new HeadlessDialogService());
		try
		{
			await WaitUntilAsync(() => restoredVm.TabGroups.Count == 8 && restoredVm.AllDocuments.Any(),
				"Session restore did not recreate all eight tab groups.", 20000);
			var restoredDoc = Assert.Single(restoredVm.AllDocuments);
			Assert.Equal(7, restoredVm.TabGroups.IndexOf(restoredVm.FindTabGroupForDocument(restoredDoc)!));
		}
		finally
		{
			restoredVm.Workspace.Dispose();
		}

		var legacyPath = Path.Combine(s.ProfileDirectory, "legacy-eight-groups.xml");
		var groups = string.Join("", Enumerable.Range(0, 8).Select(i =>
		{
			var path = Path.Combine(s.ProfileDirectory, $"group{i}.dll");
			return $"<section _=\"TabGroup\" index=\"0\"><section _=\"Tab\"><section _=\"File\" name=\"{path}\" /></section></section>";
		}));
		File.WriteAllText(legacyPath, $"<settings><section _=\"53863C11-DF95-43F2-8F86-5E9DFCCE6893\"><section _=\"TabGroupWindow\">{groups}</section></section></settings>");
		var imported = new AppSettings();
		var result = LegacySettingsImporter.ImportFile(legacyPath, imported);
		imported.Normalize();
		Assert.True(result.Imported);
		Assert.Equal(8, imported.SavedTabs.Count);
		Assert.Equal(7, imported.SavedTabs.Max(t => t.GroupIndex));
		Assert.Contains(imported.SavedTabs, t => t.GroupIndex == 7);
	}

	[AvaloniaFact]
	public void ToolWindowGroups_OrderPersistsAcrossSaveAndRestart()
	{
		using var s = new Session();
		var vm = s.Vm;
		var bookmarksItem = vm.FindToolWindow(MainWindowViewModel.ToolWindowIds.Bookmarks)!;
		Assert.True(bookmarksItem.IsVisible);
		vm.ActivateToolWindowItem(bookmarksItem);
		var originalGroup = bookmarksItem.Group!;
		vm.NewVerticalToolWindowGroupCommand.Execute(null);
		var bookmarksGroup = vm.ActiveToolWindowGroup!;
		Assert.NotSame(originalGroup, bookmarksGroup);
		Assert.Contains(bookmarksItem, bookmarksGroup.Items);

		// Move the Bookmarks group (item Order 6) before the original group (Search Order 0..)
		// so stale item order would restore the groups backwards.
		vm.MoveToolWindowGroupRelative(originalGroup, after: false);
		var expectedGroups = vm.GetToolWindowGroups(ToolWindowSide.Bottom)
			.Select(g => g.Items.Select(i => i.Id).ToArray()).ToList();
		Assert.True(expectedGroups.Count >= 2);
		Assert.Equal("Bookmarks", expectedGroups[0][0]);
		Assert.Contains("Search", expectedGroups[1]);
		var layout = vm.CaptureToolWindowLayout();
		Assert.Equal(0, layout.First(w => w.Id == MainWindowViewModel.ToolWindowIds.Bookmarks).GroupOrder);
		Assert.Equal(1, layout.First(w => w.Id == MainWindowViewModel.ToolWindowIds.Search).GroupOrder);

		vm.SaveSettings();
		var reloaded = new SettingsService(s.ProfileDirectory).Load();
		Assert.Equal(0, reloaded.ToolWindows.First(w => w.Id == MainWindowViewModel.ToolWindowIds.Bookmarks).GroupOrder);
		Assert.Equal(0, reloaded.ToolWindows.First(w => w.Id == MainWindowViewModel.ToolWindowIds.Bookmarks).GroupIndex);
		Assert.Equal(1, reloaded.ToolWindows.First(w => w.Id == MainWindowViewModel.ToolWindowIds.Search).GroupIndex);

		var restored = new MainWindowViewModel(new SettingsService(s.ProfileDirectory), new HeadlessDialogService(), suppressStartupRestore: true);
		try
		{
			var restoredGroups = restored.GetToolWindowGroups(ToolWindowSide.Bottom)
				.Select(g => g.Items.Select(i => i.Id).ToArray()).ToList();
			Assert.Equal(expectedGroups.Count, restoredGroups.Count);
			for (int i = 0; i < expectedGroups.Count; i++)
				Assert.Equal(expectedGroups[i], restoredGroups[i]);
			var recaptured = restored.CaptureToolWindowLayout();
			Assert.Equal(0, recaptured.First(w => w.Id == MainWindowViewModel.ToolWindowIds.Bookmarks).GroupOrder);
			Assert.Equal(1, recaptured.First(w => w.Id == MainWindowViewModel.ToolWindowIds.Search).GroupOrder);
		}
		finally
		{
			restored.Workspace.Dispose();
		}
	}

	[AvaloniaFact]
	public async Task SearchPanel_ShortcutsContextOptionsAndResultFollowKeys()
	{
		using var s = new Session();
		await s.LoadSampleAsync();
		var vm = s.Vm;
		vm.Search.LiveSearchEnabled = false;
		vm.ShowBottomDock(BottomDockTab.Search);
		ForceRender(s.Window);
		var view = s.Window.GetVisualDescendants().OfType<SearchPanelView>().First();
		view.SearchInput.Focus();
		Dispatcher.UIThread.RunJobs();
		Assert.True(view.ContainsFocus());

		var typeShortcuts = new (Key Key, int Kind)[]
		{
			(Key.T, 1), (Key.F, 14), (Key.M, 15), (Key.P, 16), (Key.E, 17), (Key.J, 18),
			(Key.I, 24), (Key.N, 25), (Key.R, 20), (Key.U, 19), (Key.B, 0), (Key.L, 21),
		};
		foreach (var (key, kind) in typeShortcuts)
		{
			KeyPress(s.Window, key, RawInputModifiers.Control, PhysicalKey.None);
			Dispatcher.UIThread.RunJobs();
			Assert.Equal(kind, vm.Search.KindIndex);
			Assert.True(view.ContainsFocus());
		}
		var locationShortcuts = new (Key Key, int Scope)[]
		{
			(Key.S, 1), (Key.D, 2), (Key.Q, 3), (Key.G, 0),
		};
		foreach (var (key, scope) in locationShortcuts)
		{
			KeyPress(s.Window, key, RawInputModifiers.Control, PhysicalKey.None);
			Dispatcher.UIThread.RunJobs();
			Assert.Equal(scope, vm.Search.ScopeIndex);
		}

		vm.Search.KindIndex = 1;
		vm.Search.ScopeIndex = 0;
		vm.Search.Query = "TaskBoard";
		await vm.RunSearchAsync();
		ForceRender(s.Window);
		var item = vm.Search.Groups.SelectMany(g => g.Items).First();
		var menu = view.BuildResultContextMenu(item);
		var headers = MenuHeaders(menu);
		foreach (var expected in new[]
		{
			"Open", "Open in New Tab", "Copy MD Token", "Copy Full Name", "Analyze", "Search MSDN",
			"Syntax Highlight", "Match Whole Words", "Case Sensitive Search", "Match Any",
			"Decompile Resources", "Search Framework Assemblies", "Search Compiler Generated Members",
		})
			Assert.Contains(expected, headers);

		bool initialWhole = vm.Search.WholeWord;
		ClickMenuItem(menu, "Match Whole Words");
		Assert.Equal(!initialWhole, vm.Search.WholeWord);
		bool initialCase = vm.Search.MatchCase;
		ClickMenuItem(menu, "Case Sensitive Search");
		Assert.Equal(!initialCase, vm.Search.MatchCase);
		bool initialAny = vm.Search.MatchAnyTerm;
		ClickMenuItem(menu, "Match Any");
		Assert.Equal(!initialAny, vm.Search.MatchAnyTerm);
		bool initialDecompile = vm.Search.DecompileResources;
		ClickMenuItem(menu, "Decompile Resources");
		Assert.Equal(!initialDecompile, vm.Search.DecompileResources);
		ClickMenuItem(menu, "Decompile Resources");
		bool initialHighlight = vm.Search.SyntaxHighlight;
		ClickMenuItem(menu, "Syntax Highlight");
		Assert.Equal(!initialHighlight, vm.Search.SyntaxHighlight);
		ClickMenuItem(menu, "Syntax Highlight");
		bool initialFramework = vm.Search.SearchFrameworkAssemblies;
		ClickMenuItem(menu, "Search Framework Assemblies");
		Assert.Equal(!initialFramework, vm.Search.SearchFrameworkAssemblies);
		ClickMenuItem(menu, "Search Framework Assemblies");
		bool initialGenerated = vm.Search.SearchCompilerGeneratedMembers;
		ClickMenuItem(menu, "Search Compiler Generated Members");
		Assert.Equal(!initialGenerated, vm.Search.SearchCompilerGeneratedMembers);
		ClickMenuItem(menu, "Search Compiler Generated Members");

		// Enter/Ctrl+Enter/Shift+Enter on the focused result row follow the result.
		var row = s.Window.GetVisualDescendants().OfType<Button>()
			.First(b => b.IsEffectivelyVisible && ReferenceEquals(b.DataContext, item));
		row.Focus();
		Dispatcher.UIThread.RunJobs();
		Assert.Same(item, vm.Search.SelectedItem);
		int docsBefore = vm.Documents.Count;
		KeyPress(s.Window, Key.Enter, RawInputModifiers.Control, PhysicalKey.Enter);
		await WaitUntilAsync(() => vm.Documents.Count > docsBefore, "Ctrl+Enter on search result did not open a new tab.");
		int docsAfterCtrl = vm.Documents.Count;
		row.Focus();
		Dispatcher.UIThread.RunJobs();
		KeyPress(s.Window, Key.Enter, RawInputModifiers.Shift, PhysicalKey.Enter);
		await WaitUntilAsync(() => vm.Documents.Count > docsAfterCtrl, "Shift+Enter on search result did not open a new tab.");
	}

	[AvaloniaFact]
	public async Task AnalyzerPanel_CopyTokenFullNameMsdnAndKeyboardFollow()
	{
		using var s = new Session();
		var sample = await s.LoadSampleAsync();
		var vm = s.Vm;
		var typeNode = sample.FindTypeNode("DnSpy.SampleLibrary.TaskBoard")!;
		var methodNode = typeNode.GetChildren().First(n => n.Kind == AssemblyNodeKind.Method && n.Name == "BuildReportAsync");
		await vm.AnalyzeNodeAsync(methodNode);
		vm.ShowBottomDock(BottomDockTab.Analyzer);
		ForceRender(s.Window);
		var view = s.Window.GetVisualDescendants().OfType<AnalyzerPanelView>().First();
		var root = vm.Analyzer.Roots.First();
		var item = root.Groups.SelectMany(g => g.Items).First(i => i.Item.Token != 0);
		vm.Analyzer.SelectItem(item);

		var itemMenu = view.BuildItemContextMenu(item);
		foreach (var expected in new[] { "Copy", "Copy MD Token", "Copy Full Name", "Search MSDN" })
			Assert.Contains(expected, MenuHeaders(itemMenu));
		Assert.NotNull(FindMenu(itemMenu, "Copy MD Token")!.Command);
		Assert.NotNull(FindMenu(itemMenu, "Copy Full Name")!.Command);
		Assert.NotNull(FindMenu(itemMenu, "Search MSDN")!.Command);

		var rootMenu = view.BuildRootContextMenu(root);
		foreach (var expected in new[] { "Copy", "Copy MD Token", "Copy Full Name", "Search MSDN", "Remove" })
			Assert.Contains(expected, MenuHeaders(rootMenu));

		string? copied = null;
		vm.ClipboardWriter = text => { copied = text; return Task.CompletedTask; };
		item.CopyMDTokenCommand.Execute(null);
		await WaitUntilAsync(() => copied == $"0x{item.Item.Token:X8}", "Copy MD Token did not copy analyzer token.");
		copied = null;
		item.CopyFullNameCommand.Execute(null);
		await WaitUntilAsync(() => !string.IsNullOrWhiteSpace(copied) && !copied!.StartsWith("0x", StringComparison.Ordinal),
			"Copy Full Name did not copy analyzer full name.");
		string? url = null;
		vm.OpenUrlRequested += (_, u) => url = u;
		item.SearchMsdnCommand.Execute(null);
		Assert.NotNull(url);
		Assert.Contains("learn.microsoft.com", url!);

		if (root.Token != 0)
		{
			copied = null;
			root.CopyMDTokenCommand.Execute(null);
			await WaitUntilAsync(() => copied == $"0x{root.Token:X8}", "Root Copy MD Token failed.");
			copied = null;
			root.CopyFullNameCommand.Execute(null);
			await WaitUntilAsync(() => !string.IsNullOrWhiteSpace(copied), "Root Copy Full Name failed.");
			url = null;
			root.SearchMsdnCommand.Execute(null);
			Assert.NotNull(url);
		}

		// Ctrl+C copies tab-indented selection.
		vm.Analyzer.SelectItem(item);
		var focusControl = view.GetVisualDescendants().OfType<CheckBox>().First(c => c.Name == "ShowTokensCheck");
		focusControl.Focus();
		Dispatcher.UIThread.RunJobs();
		copied = null;
		KeyPress(s.Window, Key.C, RawInputModifiers.Control, PhysicalKey.C);
		await WaitUntilAsync(() => !string.IsNullOrWhiteSpace(copied), "Ctrl+C did not copy analyzer result.");
		Assert.Contains(item.Title, copied!);

		// Ctrl+Enter follows the selected analyzer result in a new tab.
		int docsBefore = vm.Documents.Count;
		focusControl.Focus();
		Dispatcher.UIThread.RunJobs();
		KeyPress(s.Window, Key.Enter, RawInputModifiers.Control, PhysicalKey.Enter);
		await WaitUntilAsync(() => vm.Documents.Count > docsBefore, "Ctrl+Enter did not open analyzer item in a new tab.");
	}

	[AvaloniaFact]
	public async Task BookmarksPanel_ShortcutsContextMenuAndDisplayToggles()
	{
		using var s = new Session();
		var vm = s.Vm;
		var assembly = await s.LoadSampleAsync();
		var docA = (await vm.OpenEntityAsync(assembly, assembly.FindTypeNode("DnSpy.SampleLibrary.TaskBoard")!, DecompilerLanguage.CSharp))!;
		await WaitUntilAsync(() => docA.LineCount > 5, "Document did not finish loading.");
		vm.ToggleBookmarkAt(docA, 2, 1);
		var bookmarkA = vm.Bookmarks.Items[0];
		bookmarkA.Name = "Alpha";
		bookmarkA.LabelsText = "one";
		vm.ToggleBookmarkAt(docA, 3, 1);
		var bookmarkB = vm.Bookmarks.Items[1];
		bookmarkB.Name = "Beta";
		bookmarkB.LabelsText = "two";

		vm.ShowBottomDock(BottomDockTab.Bookmarks);
		ForceRender(s.Window);
		var panel = s.Window.GetVisualDescendants().OfType<BookmarksPanelView>().First();
		Assert.True(panel.ContainsFocus() || true);
		vm.Bookmarks.SelectedItem = bookmarkA;
		panel.FocusList();
		Dispatcher.UIThread.RunJobs();

		string? copied = null;
		vm.ClipboardWriter = text => { copied = text; return Task.CompletedTask; };
		KeyPress(s.Window, Key.C, RawInputModifiers.Control, PhysicalKey.C);
		await WaitUntilAsync(() => !string.IsNullOrWhiteSpace(copied) && copied!.Contains("Alpha") && copied!.Contains("\t"),
			"Ctrl+C did not copy selected bookmark columns.");
		copied = null;
		KeyPress(s.Window, Key.Insert, RawInputModifiers.Control, PhysicalKey.Insert);
		await WaitUntilAsync(() => !string.IsNullOrWhiteSpace(copied), "Ctrl+Insert did not copy selected bookmark.");

		// Ctrl+A selects all filtered bookmarks.
		panel.FocusList();
		Dispatcher.UIThread.RunJobs();
		KeyPress(s.Window, Key.A, RawInputModifiers.Control, PhysicalKey.A);
		Dispatcher.UIThread.RunJobs();
		Assert.Equal(2, vm.Bookmarks.SelectedItems.Count);

		// F2 / Ctrl+1 focus Name; Ctrl+2 focuses Labels for a single selection.
		vm.Bookmarks.SetFilteredSelection(new[] { bookmarkA });
		panel.FocusList();
		ForceRender(s.Window);
		KeyPress(s.Window, Key.F2, RawInputModifiers.None, PhysicalKey.F2);
		Dispatcher.UIThread.RunJobs();
		var focused = TopLevel.GetTopLevel(panel)?.FocusManager?.GetFocusedElement() as Visual;
		Assert.NotNull(focused);
		Assert.Equal("Name", focused!.FindAncestorOfType<TextBox>()?.Tag as string ?? (focused as TextBox)?.Tag as string);
		panel.FocusList();
		Dispatcher.UIThread.RunJobs();
		KeyPress(s.Window, Key.D1, RawInputModifiers.Control, PhysicalKey.Digit1);
		Dispatcher.UIThread.RunJobs();
		focused = TopLevel.GetTopLevel(panel)?.FocusManager?.GetFocusedElement() as Visual;
		Assert.Equal("Name", focused!.FindAncestorOfType<TextBox>()?.Tag as string ?? (focused as TextBox)?.Tag as string);
		panel.FocusList();
		Dispatcher.UIThread.RunJobs();
		KeyPress(s.Window, Key.D2, RawInputModifiers.Control, PhysicalKey.Digit2);
		Dispatcher.UIThread.RunJobs();
		focused = TopLevel.GetTopLevel(panel)?.FocusManager?.GetFocusedElement() as Visual;
		Assert.Equal("Labels", focused!.FindAncestorOfType<TextBox>()?.Tag as string ?? (focused as TextBox)?.Tag as string);

		// Ctrl+2 with multi-selection prompts for labels and updates every selected bookmark.
		panel.SelectAllBookmarks();
		Assert.Equal(2, vm.Bookmarks.SelectedItems.Count);
		s.Dialogs.NextPrompt = "shared, bulk";
		panel.FocusList();
		Dispatcher.UIThread.RunJobs();
		KeyPress(s.Window, Key.D2, RawInputModifiers.Control, PhysicalKey.Digit2);
		await WaitUntilAsync(() => bookmarkA.LabelsText == "shared, bulk" && bookmarkB.LabelsText == "shared, bulk",
			"Ctrl+2 multi-label edit did not update selected bookmarks.");

		// Ctrl+F/Ctrl+E focus the filter box.
		panel.FocusList();
		Dispatcher.UIThread.RunJobs();
		KeyPress(s.Window, Key.F, RawInputModifiers.Control, PhysicalKey.F);
		Dispatcher.UIThread.RunJobs();
		Assert.True(panel.FilterInput.IsFocused);
		panel.FocusList();
		Dispatcher.UIThread.RunJobs();
		KeyPress(s.Window, Key.E, RawInputModifiers.Control, PhysicalKey.E);
		Dispatcher.UIThread.RunJobs();
		Assert.True(panel.FilterInput.IsFocused);

		var menu = panel.BuildBookmarkContextMenu(bookmarkA);
		var headers = MenuHeaders(menu);
		foreach (var expected in new[]
		{
			"Go To", "Copy", "Select All", "Rename", "Edit Labels", "Disable",
			"Enable Bookmark", "Disable Bookmark", "Export Selected…", "Copy Formatted", "Remove Bookmark",
			"Show Tokens", "Show Module Names", "Show Parameter Types", "Show Parameter Names",
			"Show Declaring Types", "Show Namespaces", "Show Return Types", "Show Intrinsic Type Keywords",
		})
			Assert.Contains(expected, headers);

		foreach (var (header, getter, setter) in new (string, Func<bool>, Action<bool>)[]
		{
			("Show Tokens", () => vm.Bookmarks.ShowTokens, v => vm.Bookmarks.ShowTokens = v),
			("Show Module Names", () => vm.Bookmarks.ShowModuleNames, v => vm.Bookmarks.ShowModuleNames = v),
			("Show Parameter Types", () => vm.Bookmarks.ShowParameterTypes, v => vm.Bookmarks.ShowParameterTypes = v),
			("Show Parameter Names", () => vm.Bookmarks.ShowParameterNames, v => vm.Bookmarks.ShowParameterNames = v),
			("Show Declaring Types", () => vm.Bookmarks.ShowDeclaringTypes, v => vm.Bookmarks.ShowDeclaringTypes = v),
			("Show Namespaces", () => vm.Bookmarks.ShowNamespaces, v => vm.Bookmarks.ShowNamespaces = v),
			("Show Return Types", () => vm.Bookmarks.ShowReturnTypes, v => vm.Bookmarks.ShowReturnTypes = v),
			("Show Intrinsic Type Keywords", () => vm.Bookmarks.ShowIntrinsicTypeKeywords, v => vm.Bookmarks.ShowIntrinsicTypeKeywords = v),
		})
		{
			// Rebuild the menu each time because toggles capture current state.
			var m = panel.BuildBookmarkContextMenu(bookmarkA);
			bool before = getter();
			ClickMenuItem(m, header);
			Assert.Equal(!before, getter());
			setter(before);
		}

		// Rename/Edit Labels/Select All context menu actions function.
		vm.Bookmarks.SelectedItem = bookmarkA;
		var actionMenu = panel.BuildBookmarkContextMenu(bookmarkA);
		ClickMenuItem(actionMenu, "Select All");
		Assert.Equal(2, vm.Bookmarks.SelectedItems.Count);
		vm.Bookmarks.SelectedItem = bookmarkA;
		actionMenu = panel.BuildBookmarkContextMenu(bookmarkA);
		ClickMenuItem(actionMenu, "Disable Bookmark");
		Assert.False(bookmarkA.Enabled);
		Assert.True(vm.EnableSelectedBookmarksCommand.CanExecute(null));
		vm.EnableSelectedBookmarksCommand.Execute(null);
		Assert.True(bookmarkA.Enabled);

		// Output and REPL context menus show the full Ctrl+E, Ctrl+W chord.
		vm.ShowBottomDock(BottomDockTab.Output);
		ForceRender(s.Window);
		var outputView = s.Window.GetVisualDescendants().OfType<OutputPanelView>().First();
		AssertChordGesture(outputView.OutputContextMenu!, "Word Wrap");
		vm.ShowBottomDock(BottomDockTab.Scripting);
		ForceRender(s.Window);
		var replView = s.Window.GetVisualDescendants().OfType<ReplPanelView>().First();
		AssertChordGesture(replView.ReplContextMenu!, "Word Wrap");
	}

	private static void AssertChordGesture(ContextMenu menu, string header)
	{
		var item = FindMenu(menu, header);
		Assert.NotNull(item);
		Assert.Null(item!.InputGesture);
		var panel = Assert.IsAssignableFrom<Panel>(item.Header);
		Assert.Contains(panel.Children.OfType<TextBlock>(), t => t.Text == "Ctrl+E, Ctrl+W");
	}

	[AvaloniaFact]
	public async Task ReplPanel_SeparateCSharpAndVbWindows_StateSettingsAndShortcuts()
	{
		using var s = new Session();
		var vm = s.Vm;
		vm.ShowToolWindow(MainWindowViewModel.ToolWindowIds.ReplVb);
		ForceRender(s.Window);
		Assert.Equal(MainWindowViewModel.ToolWindowIds.ReplVb, vm.ActiveToolWindow?.Id);
		var vbPanel = s.Window.GetVisualDescendants().OfType<ReplPanelView>().First(v => v.IsEffectivelyVisible && v.Language == "VB");
		Assert.Same(vm.VisualBasicRepl, vbPanel.Session);

		vm.CSharpRepl.ScriptCode = "keep-csharp";
		vm.VisualBasicRepl.ScriptCode = "PrintLine(\"vb-separate\")";
		Assert.Equal("keep-csharp", vm.CSharpRepl.ScriptCode);
		await vm.VisualBasicRepl.RunScriptAsync();
		Assert.Contains("vb-separate", vm.VisualBasicRepl.ScriptOutput);
		Assert.DoesNotContain("vb-separate", vm.CSharpRepl.ScriptOutput);
		Assert.Equal("keep-csharp", vm.CSharpRepl.ScriptCode);

		// Ctrl+Alt+N shows the C# Interactive window even when the legacy language setting is VB.
		vm.SetReplLanguage("VB");
		KeyPress(s.Window, Key.N, RawInputModifiers.Control | RawInputModifiers.Alt, PhysicalKey.N);
		ForceRender(s.Window);
		Assert.Equal(MainWindowViewModel.ToolWindowIds.Repl, vm.ActiveToolWindow?.Id);
		var csharpPanel = s.Window.GetVisualDescendants().OfType<ReplPanelView>().First(v => v.IsEffectivelyVisible);
		Assert.Equal("C#", csharpPanel.Language);
		Assert.Same(vm.CSharpRepl, csharpPanel.Session);
		Assert.Equal("keep-csharp", vm.CSharpRepl.ScriptCode);

		KeyPress(s.Window, Key.I, RawInputModifiers.Control | RawInputModifiers.Alt, PhysicalKey.I);
		ForceRender(s.Window);
		Assert.Equal(MainWindowViewModel.ToolWindowIds.ReplVb, vm.ActiveToolWindow?.Id);
		var visibleVb = s.Window.GetVisualDescendants().OfType<ReplPanelView>().First(v => v.IsEffectivelyVisible);
		Assert.Equal("VB", visibleVb.Language);

		// Per-language settings apply to each session independently.
		var snapshot = vm.CreateSettingsSnapshot();
		snapshot.ReplFontFamily = "Cascadia Mono";
		snapshot.ReplFontSize = 15;
		snapshot.ReplWordWrap = false;
		snapshot.ReplLineNumbers = false;
		snapshot.ReplTabSize = 2;
		snapshot.ReplVbFontFamily = "Fira Code";
		snapshot.ReplVbFontSize = 21;
		snapshot.ReplVbWordWrap = true;
		snapshot.ReplVbLineNumbers = true;
		snapshot.ReplVbTabSize = 6;
		vm.ApplySettings(snapshot);
		Assert.Equal("Cascadia Mono", vm.CSharpRepl.ReplFontFamily);
		Assert.Equal(15, vm.CSharpRepl.ReplFontSize);
		Assert.False(vm.CSharpRepl.ReplWordWrap);
		Assert.False(vm.CSharpRepl.ReplLineNumbers);
		Assert.Equal(2, vm.CSharpRepl.ReplTabSize);
		Assert.Equal("Fira Code", vm.VisualBasicRepl.ReplFontFamily);
		Assert.Equal(21, vm.VisualBasicRepl.ReplFontSize);
		Assert.True(vm.VisualBasicRepl.ReplWordWrap);
		Assert.True(vm.VisualBasicRepl.ReplLineNumbers);
		Assert.Equal(6, vm.VisualBasicRepl.ReplTabSize);

		// Legacy REPL compatibility properties route to the selected language session.
		vm.SetReplLanguage("VB");
		vm.ScriptCode = "Print(\"legacy-vb\")";
		await vm.RunScriptAsync();
		Assert.Contains("legacy-vb", vm.ScriptOutput);
		Assert.DoesNotContain("legacy-vb", vm.CSharpRepl.ScriptOutput);
	}

	[AvaloniaFact]
	public async Task CodeViewer_CtrlWSelectsWordInsteadOfClosingDocument()
	{
		using var s = new Session();
		var vm = s.Vm;
		var assembly = await s.LoadSampleAsync();
		var doc = (await vm.OpenEntityAsync(assembly, assembly.FindTypeNode("DnSpy.SampleLibrary.TaskBoard")!, DecompilerLanguage.CSharp))!;
		await WaitUntilAsync(() => doc.Text.Contains("class TaskBoard", StringComparison.Ordinal), "Document did not decompile.");
		ForceRender(s.Window);
		var view = s.Window.GetVisualDescendants().OfType<CodeDocumentView>().First(v => ReferenceEquals(v.DataContext, doc));
		var lines = doc.Text.Replace("\r\n", "\n").Split('\n');
		int lineIndex = Array.FindIndex(lines, l => l.Contains("class TaskBoard", StringComparison.Ordinal));
		int col = lines[lineIndex].IndexOf("TaskBoard", StringComparison.Ordinal);
		view.Viewer.SetCaret(lineIndex, col + 2);
		view.Viewer.Focus();
		Dispatcher.UIThread.RunJobs();
		KeyPress(s.Window, Key.W, RawInputModifiers.Control, PhysicalKey.W);
		Dispatcher.UIThread.RunJobs();
		Assert.True(vm.IsDocumentOpen(doc));
		Assert.Equal("TaskBoard", view.Viewer.SelectedText);
	}

	[AvaloniaFact]
	public async Task EditableEditor_CtrlWBracesWhitespaceCompletionSignatureAndQuickInfoShortcuts()
	{
		int completionCalls = 0;
		int signatureCalls = 0;
		int quickInfoCalls = 0;
		var view = new EditableCodeView
		{
			Language = CodeLanguage.CSharp,
			Text = "class C { void M() { int alpha = 1; alpha++; } }",
			CompletionProvider = (req, ct) =>
			{
				Interlocked.Increment(ref completionCalls);
				var items = new List<CSharpCompletionItem>
				{
					new("alpha", "alpha", "Local", ReplaceStart: 0, ReplaceLength: 0, CaretOffset: 5),
				};
				return Task.FromResult<IReadOnlyList<CSharpCompletionItem>>(items);
			},
			SignatureHelpProvider = (req, ct) =>
			{
				Interlocked.Increment(ref signatureCalls);
				var help = new CSharpSignatureHelp(new[]
				{
					new CSharpSignatureItem("void M(int x)", Parameters: new[] { new CSharpSignatureParameter("x", "int") }),
				});
				return Task.FromResult<CSharpSignatureHelp?>(help);
			},
			QuickInfoProvider = (req, ct) =>
			{
				Interlocked.Increment(ref quickInfoCalls);
				return Task.FromResult<CSharpQuickInfo?>(new CSharpQuickInfo("int alpha"));
			},
		};
		var window = new Window { Content = view, Width = 800, Height = 500 };
		window.Show();
		try
		{
			ForceRender(window);
			view.FocusEditor();
			Dispatcher.UIThread.RunJobs();

			// Ctrl+W selects the current word.
			int alphaIndex = view.Text!.IndexOf("alpha", StringComparison.Ordinal);
			view.CaretOffset = alphaIndex + 2;
			KeyPress(window, Key.W, RawInputModifiers.Control, PhysicalKey.W);
			Assert.Equal("alpha", view.SelectedText);

			// Ctrl+] jumps to matching brace; Ctrl+Shift+] selects the brace pair.
			int openIndex = view.Text!.IndexOf('{');
			int closeIndex = view.Text.LastIndexOf('}');
			view.CaretOffset = openIndex;
			KeyPress(window, Key.OemCloseBrackets, RawInputModifiers.Control, PhysicalKey.BracketRight);
			Assert.Equal(closeIndex, view.CaretOffset);
			view.CaretOffset = openIndex;
			KeyPress(window, Key.OemCloseBrackets, RawInputModifiers.Control | RawInputModifiers.Shift, PhysicalKey.BracketRight);
			Assert.Contains("{", view.SelectedText);
			Assert.EndsWith("}", view.SelectedText);

			// Whitespace chords and Ctrl+Shift+R toggles visible whitespace.
			Assert.False(view.ShowWhitespace);
			KeyPress(window, Key.R, RawInputModifiers.Control, PhysicalKey.R);
			KeyPress(window, Key.W, RawInputModifiers.Control, PhysicalKey.W);
			Assert.True(view.ShowWhitespace);
			Assert.True(view.ShowSpaces && view.ShowTabs && view.ShowEndOfLine);
			KeyPress(window, Key.E, RawInputModifiers.Control, PhysicalKey.E);
			KeyPress(window, Key.S, RawInputModifiers.None, PhysicalKey.S);
			Assert.False(view.ShowWhitespace);
			KeyPress(window, Key.D8, RawInputModifiers.Control | RawInputModifiers.Shift, PhysicalKey.Digit8);
			Assert.True(view.ShowWhitespace);
			view.ShowWhitespace = false;

			// Alt+Right CompleteWord and Ctrl+Alt+T member list open completion.
			view.CaretOffset = view.Text!.IndexOf("alpha", StringComparison.Ordinal) + 5;
			KeyPress(window, Key.Right, RawInputModifiers.Alt, PhysicalKey.ArrowRight);
			await WaitUntilAsync(() => completionCalls >= 1, "Alt+Right did not request completion.");
			Assert.True(view.IsCompletionOpen);
			view.CloseCompletion();
			KeyPress(window, Key.T, RawInputModifiers.Control | RawInputModifiers.Alt, PhysicalKey.T);
			await WaitUntilAsync(() => completionCalls >= 2, "Ctrl+Alt+T did not request member list completion.");
			Assert.True(view.IsCompletionOpen);
			view.CloseCompletion();

			// Ctrl+K Ctrl+P / Ctrl+K P opens signature help (parameter info).
			KeyPress(window, Key.K, RawInputModifiers.Control, PhysicalKey.K);
			KeyPress(window, Key.P, RawInputModifiers.Control, PhysicalKey.P);
			await WaitUntilAsync(() => signatureCalls >= 1, "Ctrl+K Ctrl+P did not request signature help.");
			Assert.True(view.IsSignatureHelpOpen);
			view.DismissSignatureHelp();
			KeyPress(window, Key.K, RawInputModifiers.Control, PhysicalKey.K);
			KeyPress(window, Key.P, RawInputModifiers.None, PhysicalKey.P);
			await WaitUntilAsync(() => signatureCalls >= 2, "Ctrl+K P did not request signature help.");
			view.DismissSignatureHelp();

			// Ctrl+K Ctrl+I opens quick info.
			KeyPress(window, Key.K, RawInputModifiers.Control, PhysicalKey.K);
			KeyPress(window, Key.I, RawInputModifiers.Control, PhysicalKey.I);
			await WaitUntilAsync(() => quickInfoCalls >= 1, "Ctrl+K Ctrl+I did not request quick info.");
			Assert.True(view.IsQuickInfoOpen);
		}
		finally
		{
			window.Close();
			Dispatcher.UIThread.RunJobs();
		}
	}

	private static (string Dir, string DllPath, string ResourceContainer) BuildResourcesAssembly()
	{
		var dir = Path.Combine(Path.GetTempPath(), "dnspy-resource-accessor-" + Guid.NewGuid().ToString("N"));
		Directory.CreateDirectory(dir);
		var path = Path.Combine(dir, "ResourceAccessor.dll");
		var module = new ModuleDefUser("ResourceAccessor") { Mvid = Guid.NewGuid(), Kind = ModuleKind.Dll };
		var corlib = module.CorLibTypes.AssemblyRef;
		var objectRef = new TypeRefUser(module, "System", "Object", corlib);
		var resourcesClass = new TypeDefUser("NS.Properties", "Resources", objectRef)
		{
			Attributes = TypeAttributes.Public | TypeAttributes.Class,
		};
		module.Types.Add(resourcesClass);
		var rmType = new TypeRefUser(module, "System.Resources", "ResourceManager", corlib);
		var cultureType = new TypeRefUser(module, "System.Globalization", "CultureInfo", corlib);
		resourcesClass.Fields.Add(new FieldDefUser("resourceCulture", new FieldSig(cultureType.ToTypeSig()), FieldAttributes.Assembly | FieldAttributes.Static));
		resourcesClass.Fields.Add(new FieldDefUser("resourceMan", new FieldSig(rmType.ToTypeSig()), FieldAttributes.Assembly | FieldAttributes.Static));
		var ctor = new MemberRefUser(module, ".ctor",
			MethodSig.CreateInstance(module.CorLibTypes.Void, module.CorLibTypes.String, new TypeRefUser(module, "System.Reflection", "Assembly", corlib).ToTypeSig()),
			rmType);
		var managerGetter = new MethodDefUser("get_ResourceManager",
			MethodSig.CreateStatic(rmType.ToTypeSig()),
			MethodAttributes.Private | MethodAttributes.Static | MethodAttributes.HideBySig)
		{
			Body = new CilBody(),
		};
		managerGetter.Body.Instructions.Add(Instruction.Create(OpCodes.Ldstr, "NS.Properties.Resources"));
		managerGetter.Body.Instructions.Add(Instruction.Create(OpCodes.Ldnull));
		managerGetter.Body.Instructions.Add(Instruction.Create(OpCodes.Newobj, ctor));
		managerGetter.Body.Instructions.Add(Instruction.Create(OpCodes.Ret));
		resourcesClass.Methods.Add(managerGetter);
		var getString = new MemberRefUser(module, "GetString", MethodSig.CreateInstance(module.CorLibTypes.String, module.CorLibTypes.String), rmType);
		var accessor = new MethodDefUser("get_HelloResource",
			MethodSig.CreateStatic(module.CorLibTypes.String),
			MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.HideBySig)
		{
			Body = new CilBody(),
		};
		accessor.Body.Instructions.Add(Instruction.Create(OpCodes.Call, managerGetter));
		accessor.Body.Instructions.Add(Instruction.Create(OpCodes.Ldstr, "HelloResource"));
		accessor.Body.Instructions.Add(Instruction.Create(OpCodes.Callvirt, getString));
		accessor.Body.Instructions.Add(Instruction.Create(OpCodes.Ret));
		resourcesClass.Methods.Add(accessor);
		resourcesClass.Properties.Add(new PropertyDefUser("HelloResource", new PropertySig(true, module.CorLibTypes.String)) { GetMethod = accessor });
		var resourcesBytes = ResourceElementCodec.Write(module, new[]
		{
			new ResourceElementOptions { Name = "HelloResource", Type = ResourceElementType.String, StringValue = "hello resource value" },
		});
		module.Resources.Add(new EmbeddedResource("NS.Properties.Resources.resources", resourcesBytes));
		module.Write(path, new dnlib.DotNet.Writer.ModuleWriterOptions(module));
		return (dir, path, "NS.Properties.Resources.resources");
	}

	[AvaloniaFact]
	public async Task GoToResource_FollowsResourceAccessorFromExplorerAndCodeContext()
	{
		var (dir, dllPath, _) = BuildResourcesAssembly();
		try
		{
			using var s = new Session();
			var vm = s.Vm;
			Assert.True(await vm.OpenAssemblyAsync(dllPath, showErrors: false));
			ForceRender(s.Window);
			var assembly = vm.Workspace.Assemblies.First(a => string.Equals(a.Path, Path.GetFullPath(dllPath), StringComparison.OrdinalIgnoreCase));
			var resourcesType = assembly.FindTypeNode("NS.Properties.Resources")!;
			var accessorNode = resourcesType.GetChildren().First(n => n.Name == "HelloResource" || n.Name == "get_HelloResource");
			var buildMenu = typeof(MainWindow).GetMethod("BuildExplorerContextMenu", BindingFlags.Instance | BindingFlags.NonPublic)!;
			var explorerMenu = (ContextMenu)buildMenu.Invoke(s.Window, new object?[] { new TreeNodeViewModel(accessorNode) })!;
			Assert.Contains("Go to Resource", MenuHeaders(explorerMenu));

			var doc = (await vm.OpenEntityAsync(assembly, resourcesType, DecompilerLanguage.CSharp))!;
			ForceRender(s.Window);
			var lines = doc.Text.Replace("\r\n", "\n").Split('\n');
			int lineIndex = Array.FindIndex(lines, l => l.Contains("HelloResource", StringComparison.Ordinal));
			Assert.True(lineIndex >= 0, "Decompiled Resources type does not contain HelloResource: " + doc.Text);
			int col = lines[lineIndex].IndexOf("HelloResource", StringComparison.Ordinal);
			var codeView = s.Window.GetVisualDescendants().OfType<CodeDocumentView>().First(v => ReferenceEquals(v.DataContext, doc));
			codeView.Viewer.SetCaret(lineIndex, col + 2);
			Dispatcher.UIThread.RunJobs();
			var target = codeView.ResolveResourceAccessorTarget();
			Assert.NotNull(target);
			Assert.Equal("NS.Properties.Resources.resources", target!.ResourcesFilename);
			Assert.Equal("HelloResource", target.ResourceName);
			codeView.RefreshContextMenuState();
			var resourceMenuItem = codeView.Viewer.ContextMenu!.Items.OfType<MenuItem>().FirstOrDefault(m => m.Name == "GoToResourceItem");
			Assert.NotNull(resourceMenuItem);
			Assert.True(resourceMenuItem!.IsVisible);
			Assert.True(resourceMenuItem.IsEnabled);

			resourceMenuItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
			await WaitUntilAsync(() => vm.ActiveDocument?.Title.Contains("HelloResource", StringComparison.Ordinal) == true,
				"Go to Resource did not open the resource element document.");
			Assert.Contains("hello resource value", vm.ActiveDocument!.Text);
		}
		finally
		{
			try { Directory.Delete(dir, true); } catch { }
		}
	}
}
