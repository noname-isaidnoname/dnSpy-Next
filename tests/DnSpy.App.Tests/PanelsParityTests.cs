using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using dnlib.DotNet;
using dnlib.DotNet.Emit;
using DnSpy.App.Services;
using DnSpy.App.ViewModels;
using DnSpy.App.Views;
using DnSpy.Core;
using Xunit;

namespace DnSpy.App.Tests;

public sealed class PanelsParityTests
{
	private static string SampleAssemblyPath => typeof(DnSpy.SampleLibrary.TaskBoard).Assembly.Location;
	private static string CoreAssemblyPath => typeof(AssemblySearchService).Assembly.Location;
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
			ProfileDirectory = Path.Combine(Path.GetTempPath(), "dnspy-next-panels-" + Guid.NewGuid().ToString("N"));
			Settings = new SettingsService(ProfileDirectory);
			Dialogs = new HeadlessDialogService();
			Vm = new MainWindowViewModel(Settings, Dialogs);
			Vm.ApplyTheme(ThemeKind.Dark);
			Window = new MainWindow
			{
				DataContext = Vm,
				Width = width,
				Height = height,
			};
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
		var path = Path.Combine(ArtifactDirectory, name + ".png");
		frame!.Save(path, PngBitmapEncoderOptions.Default);
		var bytes = File.ReadAllBytes(path);
		Assert.True(bytes.Length > 5_000, $"Rendered frame '{name}' looks empty ({bytes.Length} bytes).");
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

	private static T FindNamed<T>(Visual root, string name) where T : Control =>
		root.GetVisualDescendants().OfType<T>().FirstOrDefault(c => string.Equals(c.Name, name, StringComparison.Ordinal))!;

	private static async Task ExecuteReplAsync(Session s, string code)
	{
		s.Vm.ScriptCode = code;
		await s.Vm.RunScriptAsync();
		Dispatcher.UIThread.RunJobs();
	}

	private static string[] MenuHeaders(ContextMenu menu) =>
		menu.Items.OfType<MenuItem>().Select(i => (i.Header?.ToString() ?? "").Replace("_", "")).ToArray();

	private static void ClickMenuItem(ContextMenu menu, string header)
	{
		var item = menu.Items.OfType<MenuItem>().First(m => string.Equals(m.Header?.ToString(), header, StringComparison.Ordinal));
		item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
		Dispatcher.UIThread.RunJobs();
	}

	[AvaloniaFact]
	public async Task SearchPanel_LiveOptionsKindsScopesCapContextMenuAndShortcuts()
	{
		using var s = new Session();
		var sample = await s.LoadSampleAsync();
		var vm = s.Vm;
		vm.ShowBottomDock(BottomDockTab.Search);
		ForceRender(s.Window);
		var view = s.Window.GetVisualDescendants().OfType<SearchPanelView>().First();

		// Expandable Options: collapsed by default, baseline options present.
		Assert.NotNull(view.OptionsExpanderControl);
		Assert.False(view.OptionsExpanderControl.IsExpanded);
		Assert.False(vm.Search.IsOptionsExpanded);
		Assert.True(vm.Search.DecompileResources);
		Assert.True(vm.Search.SearchFrameworkAssemblies);
		Assert.True(vm.Search.SearchCompilerGeneratedMembers);
		Assert.Equal(4, view.ScopeComboBox.ItemCount);
		Assert.True(view.KindComboBox.ItemCount >= 26);

		// Live search debounce (~500 ms default, shortened for the test).
		Assert.Equal(TimeSpan.FromMilliseconds(500), vm.Search.LiveSearchDelay);
		vm.Search.LiveSearchDelay = TimeSpan.FromMilliseconds(20);
		vm.Search.Query = "TaskBoard";
		await WaitUntilAsync(() => vm.Search.HasSearched && vm.Search.ResultCount > 0, "Live search did not run after the debounce delay.");
		Assert.True(vm.IsBottomDockVisible);
		Assert.Equal(BottomDockTab.Search, vm.SelectedBottomTab);
		Assert.True(vm.Search.ResultCount >= 5);
		Assert.Contains("match", vm.Search.Status, StringComparison.OrdinalIgnoreCase);
		vm.Search.LiveSearchEnabled = false;

		// Expandable options visibility and rendering.
		vm.Search.IsOptionsExpanded = true;
		ForceRender(s.Window);
		Assert.True(view.OptionsExpanderControl.IsExpanded);
		CapturePng(s.Window, "panels-search");
		vm.Search.IsOptionsExpanded = false;

		// All terms vs Match any term.
		vm.Search.KindIndex = 0;
		vm.Search.Query = "TaskBoard NoSuchMemberName";
		vm.Search.MatchAnyTerm = false;
		await vm.RunSearchAsync();
		Assert.Equal(0, vm.Search.ResultCount);
		vm.Search.MatchAnyTerm = true;
		await vm.RunSearchAsync();
		Assert.True(vm.Search.ResultCount > 0);
		vm.Search.MatchAnyTerm = false;

		// Implicit /regex/ syntax.
		vm.Search.KindIndex = 1;
		vm.Search.UseRegex = false;
		vm.Search.Query = @"/^DnSpy\.SampleLibrary\.TaskBoard$/";
		await vm.RunSearchAsync();
		var typeGroup = Assert.Single(vm.Search.Groups);
		Assert.Equal("Types", typeGroup.Title);
		var typeItem = Assert.Single(typeGroup.Items);
		Assert.Equal("DnSpy.SampleLibrary.TaskBoard", typeItem.Title);
		Assert.Equal("type", typeItem.KindLabel);

		// Baseline target kinds map to real metadata scans.
		vm.Search.Query = "StreamAsync";
		vm.Search.KindIndex = 15; // Method
		await vm.RunSearchAsync();
		Assert.True(vm.Search.ResultCount > 0);
		Assert.All(vm.Search.Groups.SelectMany(g => g.Items), i => Assert.Equal("method", i.KindLabel));

		vm.Search.Query = "ct";
		vm.Search.KindIndex = 18; // Parameter
		await vm.RunSearchAsync();
		Assert.True(vm.Search.ResultCount > 0);
		Assert.All(vm.Search.Groups.SelectMany(g => g.Items), i => Assert.Equal("parameter", i.KindLabel));

		vm.Search.Query = "100";
		vm.Search.KindIndex = 21; // Literal
		await vm.RunSearchAsync();
		Assert.True(vm.Search.ResultCount > 0);
		Assert.All(vm.Search.Groups.SelectMany(g => g.Items), i => Assert.Equal("literal", i.KindLabel));

		vm.Search.Query = "critical:";
		vm.Search.KindIndex = 3; // Strings
		await vm.RunSearchAsync();
		var stringsGroup = Assert.Single(vm.Search.Groups);
		Assert.Equal("String literals", stringsGroup.Title);
		Assert.NotNull(stringsGroup.Items.First().Hit.FindText);

		// Location scopes: Selected type + Selected files + Same folder.
		var taskBoardNode = sample.FindTypeNode("DnSpy.SampleLibrary.TaskBoard")!;
		vm.Explorer.SelectNode(taskBoardNode);
		vm.Search.KindIndex = 1; // Types
		vm.Search.ScopeIndex = 3; // Selected type
		vm.Search.Query = "WorkItem";
		await vm.RunSearchAsync();
		Assert.Equal(0, vm.Search.ResultCount);
		vm.Search.Query = "TaskBoard";
		await vm.RunSearchAsync();
		Assert.True(vm.Search.ResultCount > 0);
		Assert.Equal(SearchScope.SelectedType, vm.Search.SelectedScope);

		// Load a second assembly from a different folder to distinguish All/Selected/Same folder.
		var secondDir = Path.Combine(Path.GetTempPath(), "dnspy-panels-search-" + Guid.NewGuid().ToString("N"));
		Directory.CreateDirectory(secondDir);
		var secondAssembly = Path.Combine(secondDir, "DnSpy.Core.dll");
		File.Copy(CoreAssemblyPath, secondAssembly, overwrite: true);
		try
		{
			Assert.True(await vm.OpenAssemblyAsync(secondAssembly, showErrors: false));
			sample = vm.Workspace.Assemblies.First(a => string.Equals(a.Path, Path.GetFullPath(SampleAssemblyPath), StringComparison.OrdinalIgnoreCase));
			taskBoardNode = sample.FindTypeNode("DnSpy.SampleLibrary.TaskBoard")!;
			vm.Explorer.SelectNode(taskBoardNode);
			vm.Search.ScopeIndex = 1; // Selected files
			vm.Search.Query = "AssemblySearchService";
			await vm.RunSearchAsync();
			Assert.Equal(0, vm.Search.ResultCount);
			vm.Search.ScopeIndex = 2; // Files in same folder (only the sample assembly lives here)
			await vm.RunSearchAsync();
			Assert.Equal(0, vm.Search.ResultCount);
			vm.Search.ScopeIndex = 0; // All files
			await vm.RunSearchAsync();
			Assert.True(vm.Search.ResultCount > 0);
			Assert.Equal(SearchScope.AllAssemblies, vm.Search.SelectedScope);
		}
		finally
		{
			try { Directory.Delete(secondDir, true); } catch { }
		}

		// Result cap/limit status.
		vm.Search.KindIndex = 0;
		vm.Search.MaxResults = 5;
		vm.Search.Query = "a";
		await vm.RunSearchAsync();
		Assert.True(vm.Search.Truncated);
		Assert.True(vm.Search.ResultCount <= 5);
		Assert.Contains("limit", vm.Search.Status, StringComparison.OrdinalIgnoreCase);
		Assert.Contains("5", vm.Search.Status);
		vm.Search.MaxResults = SearchPanelViewModel.DefaultMaxResults;
		Assert.Equal(10000, vm.Search.MaxResults);

		// Context menu and result actions (Copy token/name, Analyze, MSDN, Open in new tab).
		vm.Search.KindIndex = 1;
		vm.Search.Query = "TaskBoard";
		await vm.RunSearchAsync();
		var resultItem = vm.Search.Groups.SelectMany(g => g.Items).First(i => i.Hit.Token != 0);
		var menu = view.BuildResultContextMenu(resultItem);
		var headers = MenuHeaders(menu);
		foreach (var expected in new[] { "Open", "Open in New Tab", "Copy MD Token", "Copy Full Name", "Analyze", "Search MSDN" })
			Assert.Contains(expected, headers);

		string? copied = null;
		vm.ClipboardWriter = text => { copied = text; return Task.CompletedTask; };
		Assert.True(resultItem.CopyMDTokenCommand.CanExecute(null));
		resultItem.CopyMDTokenCommand.Execute(null);
		await WaitUntilAsync(() => copied == $"0x{resultItem.Hit.Token:X8}", "Copy MD Token did not copy the token text.");
		resultItem.CopyFullNameCommand.Execute(null);
		await WaitUntilAsync(() => !string.IsNullOrEmpty(copied) && !copied!.StartsWith("0x", StringComparison.Ordinal), "Copy Full Name did not copy a name.");

		string? openedUrl = null;
		vm.OpenUrlRequested += (_, url) => openedUrl = url;
		resultItem.SearchMsdnCommand.Execute(null);
		Assert.NotNull(openedUrl);
		Assert.Contains("learn.microsoft.com", openedUrl!);

		int docsBefore = vm.Documents.Count;
		resultItem.OpenInNewTabCommand.Execute(null);
		await WaitUntilAsync(() => vm.Documents.Count > docsBefore, "Open in New Tab did not open a new document.");

		int rootsBefore = vm.Analyzer.Roots.Count;
		resultItem.AnalyzeCommand.Execute(null);
		await WaitUntilAsync(() => vm.Analyzer.Roots.Count > rootsBefore, "Analyze result command did not add an analyzer root.");

		// Ctrl+Shift+K opens/focuses Search and runs it.
		vm.IsBottomDockVisible = false;
		vm.Search.Query = "TaskBoard";
		vm.Search.Clear();
		Assert.Equal("", vm.Search.Query);
		Assert.False(vm.Search.HasResults);
		vm.Search.Query = "TaskBoard";
		s.Window.KeyPress(Key.K, RawInputModifiers.Control | RawInputModifiers.Shift, PhysicalKey.K, null);
		await WaitUntilAsync(() => vm.IsBottomDockVisible && vm.SelectedBottomTab == BottomDockTab.Search && vm.Search.HasSearched,
			"Ctrl+Shift+K did not open and run the Search panel.");
	}

	[AvaloniaFact]
	public async Task AnalyzerPanel_MultiRootExtendedCategoriesTokensCopyContextMenuAndShortcuts()
	{
		using var s = new Session();
		var sample = await s.LoadSampleAsync();
		var vm = s.Vm;
		var typeNode = sample.FindTypeNode("DnSpy.SampleLibrary.TaskBoard")!;
		var methodNode = typeNode.GetChildren().First(n => n.Kind == AssemblyNodeKind.Method && n.Name == "BuildReportAsync");
		await vm.AnalyzeNodeAsync(methodNode);
		vm.ShowBottomDock(BottomDockTab.Analyzer);
		ForceRender(s.Window);
		Assert.True(vm.Analyzer.HasResult);
		Assert.Single(vm.Analyzer.Roots);
		Assert.True(vm.Analyzer.Groups.Count >= 4);
		Assert.Contains("callees", vm.Analyzer.Summary, StringComparison.OrdinalIgnoreCase);
		Assert.Contains(vm.Analyzer.Groups, g => g.Title == "Callees (4)");
		Assert.All(vm.Analyzer.Groups, g => Assert.NotNull(g.Category));
		Assert.All(vm.Analyzer.Groups, g => Assert.False(string.IsNullOrWhiteSpace(g.KindLabel)));

		// Multi-root: analyzing another target adds a root and keeps the first; re-analyzing dedupes.
		var workItemNode = sample.FindTypeNode("DnSpy.SampleLibrary.WorkItem")!;
		await vm.AnalyzeNodeAsync(workItemNode);
		Assert.Equal(2, vm.Analyzer.Roots.Count);
		Assert.Contains("WorkItem", vm.Analyzer.ActiveRoot!.TargetTitle);
		Assert.Contains(vm.Analyzer.Roots, r => r.TargetTitle.Contains("BuildReportAsync", StringComparison.Ordinal));
		await vm.AnalyzeNodeAsync(workItemNode);
		Assert.Equal(2, vm.Analyzer.Roots.Count);

		var view = s.Window.GetVisualDescendants().OfType<AnalyzerPanelView>().First();
		var methodRoot = vm.Analyzer.Roots.First(r => r.TargetTitle.Contains("BuildReportAsync", StringComparison.Ordinal));
		vm.Analyzer.SelectRoot(methodRoot);
		Assert.Same(methodRoot, vm.Analyzer.ActiveRoot);
		var methodGroup = methodRoot.Groups.First(g => g.Title.StartsWith("Callees", StringComparison.Ordinal));
		var item = methodGroup.Items.First(i => i.Item.Token != 0);
		vm.Analyzer.SelectItem(item);
		Assert.Same(item, vm.Analyzer.SelectedItem);
		Assert.True(item.CanNavigate);

		// Show tokens default + toggle.
		Assert.True(vm.Analyzer.ShowTokens);
		Assert.Contains("@" + item.Item.Token.ToString("X8"), item.DisplaySubtitle);
		vm.Analyzer.ShowTokens = false;
		Assert.Equal(item.Subtitle, item.DisplaySubtitle);
		Assert.DoesNotContain("@", item.DisplaySubtitle);
		vm.Analyzer.ShowTokens = true;
		Assert.Contains("@" + item.Item.Token.ToString("X8"), item.DisplaySubtitle);

		// Syntax highlight toggle affects result label brush.
		vm.Analyzer.SyntaxHighlight = true;
		var expectedHighlighted = item.Item.Kind switch
		{
			AnalysisItemKind.Caller or AnalysisItemKind.Callee or AnalysisItemKind.Accessor => ThemeManager.Current.SyntaxMethodName,
			AnalysisItemKind.FieldAccess => ThemeManager.Current.SyntaxLocal,
			AnalysisItemKind.TypeReference or AnalysisItemKind.BaseType or AnalysisItemKind.Interface or
				AnalysisItemKind.DerivedType or AnalysisItemKind.InstantiatedType or AnalysisItemKind.Instantiation => ThemeManager.Current.SyntaxTypeName,
			AnalysisItemKind.Member => ThemeManager.Current.SyntaxKeyword,
			_ => ThemeManager.Current.TextPrimary,
		};
		Assert.Equal(expectedHighlighted, Assert.IsAssignableFrom<ISolidColorBrush>(item.TitleBrush).Color);
		vm.Analyzer.SyntaxHighlight = false;
		Assert.Equal(ThemeManager.Current.TextPrimary, Assert.IsAssignableFrom<ISolidColorBrush>(item.TitleBrush).Color);
		vm.Analyzer.SyntaxHighlight = true;

		// Copy selected result as tab-indented text.
		string? copied = null;
		vm.ClipboardWriter = text => { copied = text; return Task.CompletedTask; };
		await vm.CopyAnalysisItemAsTextAsync(item);
		Assert.NotNull(copied);
		Assert.StartsWith("\t\t", copied);
		Assert.Contains(item.Title, copied);
		Assert.Contains(item.DisplaySubtitle, copied);
		vm.Analyzer.SelectRoot(methodRoot);
		var rootCopy = vm.Analyzer.BuildCopyText();
		Assert.Contains(methodRoot.TargetTitle, rootCopy);
		Assert.Contains("\n\t", rootCopy);
		Assert.Contains("\n\t\t", rootCopy);

		// Context menus.
		var itemMenu = view.BuildItemContextMenu(item);
		var itemHeaders = MenuHeaders(itemMenu);
		foreach (var expected in new[] { "Go to Reference", "Open in New Tab", "Analyze", "Copy", "Show Metadata Tokens", "Syntax Highlight", "Single-click Expand" })
			Assert.Contains(expected, itemHeaders);
		var rootMenu = view.BuildRootContextMenu(methodRoot);
		var rootHeaders = MenuHeaders(rootMenu);
		Assert.Contains("Copy", rootHeaders);
		Assert.Contains("Remove", rootHeaders);
		Assert.Contains("Show Metadata Tokens", rootHeaders);

		// Render with multiple roots/groups.
		vm.Analyzer.SelectItem(item);
		ForceRender(s.Window);
		CapturePng(s.Window, "panels-analyzer");

		// Ctrl+Shift+R analyzes the selected analyzer result and adds a root.
		int rootsBeforeShortcut = vm.Analyzer.Roots.Count;
		var focusTarget = view.GetVisualDescendants().OfType<CheckBox>().First(c => c.Name == "ShowTokensCheck");
		focusTarget.Focus();
		Dispatcher.UIThread.RunJobs();
		Assert.True(view.ContainsFocus(), "Analyzer panel did not receive focus.");
		s.Window.KeyPress(Key.R, RawInputModifiers.Control | RawInputModifiers.Shift, PhysicalKey.R, null);
		await WaitUntilAsync(() => vm.Analyzer.Roots.Count > rootsBeforeShortcut || vm.Analyzer.IsAnalyzing,
			"Ctrl+Shift+R did not analyze the selected analyzer item.");
		await WaitUntilAsync(() => !vm.Analyzer.IsAnalyzing, "Analyzer shortcut analysis did not finish.");
		Assert.True(vm.Analyzer.Roots.Count > rootsBeforeShortcut);

		// Delete removes the selected top-level analyzer root, not metadata/explorer nodes.
		int proposalRoots = vm.Analyzer.Roots.Count;
		vm.Analyzer.SelectRoot(vm.Analyzer.Roots.First());
		focusTarget.Focus();
		Dispatcher.UIThread.RunJobs();
		s.Window.KeyPress(Key.Delete, RawInputModifiers.None, PhysicalKey.Delete, null);
		Dispatcher.UIThread.RunJobs();
		Assert.Equal(proposalRoots - 1, vm.Analyzer.Roots.Count);

		// Clear All removes everything.
		vm.Analyzer.ClearCommand.Execute(null);
		Assert.False(vm.Analyzer.HasResult);
		Assert.Empty(vm.Analyzer.Roots);
	}

	[AvaloniaFact]
	public async Task OutputPanel_SourcesOptionsToolbarSaveCopyContextMenuAndShortcuts()
	{
		using var s = new Session();
		await s.LoadSampleAsync();
		var vm = s.Vm;
		vm.ShowBottomDock(BottomDockTab.Output);
		ForceRender(s.Window);
		var view = s.Window.GetVisualDescendants().OfType<OutputPanelView>().First();

		// Real sources list + filtering.
		vm.Output.Add("first-app-line", OutputLevel.Info);
		vm.Output.Add("extension-line", OutputLevel.Success, "Extensions");
		Assert.Contains("Application", vm.Output.Sources);
		Assert.Contains("Extensions", vm.Output.Sources);
		Assert.Equal("Application", vm.Output.SelectedSource);
		Assert.Contains(vm.Output.FilteredEntries, e => e.Message == "first-app-line");
		Assert.DoesNotContain(vm.Output.FilteredEntries, e => e.Message == "extension-line");
		vm.Output.SelectedSource = "Extensions";
		Dispatcher.UIThread.RunJobs();
		Assert.Contains(vm.Output.FilteredEntries, e => e.Message == "extension-line");
		Assert.DoesNotContain(vm.Output.FilteredEntries, e => e.Message == "first-app-line");
		Assert.True(view.SourceSelector.ItemCount >= 2);
		vm.Output.SelectedSource = "Application";

		// Line numbers/timestamps defaults + toggles.
		var appEntry = vm.Output.Entries.First(e => e.Message == "first-app-line");
		Assert.True(vm.Output.ShowLineNumbers);
		Assert.True(vm.Output.ShowTimestamps);
		Assert.True(appEntry.LineNumber > 0);
		Assert.Equal(12, vm.Output.TimestampFormat.Length); // HH:mm:ss.fff
		Assert.Matches(new Regex(@"^\d{2}:\d{2}:\d{2}\.\d{3}$"), appEntry.TimeText);
		vm.Output.ShowTimestamps = false;
		Assert.False(appEntry.ShowTimestamp);
		vm.Output.ShowTimestamps = true;
		Assert.True(appEntry.ShowTimestamp);
		vm.Output.ShowLineNumbers = false;
		Assert.False(vm.Output.ShowLineNumbers);
		vm.Output.ShowLineNumbers = true;

		// Context menu toggles/actions.
		var menu = view.OutputContextMenu!;
		var headers = MenuHeaders(menu);
		foreach (var expected in new[] { "Copy", "Copy All", "Clear All", "Show Line Numbers", "Show Timestamps", "Word Wrap" })
			Assert.Contains(expected, headers);
		ClickMenuItem(menu, "Show Line Numbers");
		Assert.False(vm.Output.ShowLineNumbers);
		ClickMenuItem(menu, "Show Line Numbers");
		Assert.True(vm.Output.ShowLineNumbers);
		ClickMenuItem(menu, "Show Timestamps");
		Assert.False(vm.Output.ShowTimestamps);
		ClickMenuItem(menu, "Show Timestamps");
		Assert.True(vm.Output.ShowTimestamps);

		// Ctrl+E, Ctrl+W chord toggles word wrap while the Output panel is focused.
		Assert.True(vm.Output.WordWrap);
		view.SourceSelector.Focus();
		Dispatcher.UIThread.RunJobs();
		Assert.True(view.ContainsFocus(), "Output panel did not receive focus.");
		s.Window.KeyPress(Key.E, RawInputModifiers.Control, PhysicalKey.E, null);
		s.Window.KeyPress(Key.W, RawInputModifiers.Control, PhysicalKey.W, null);
		Dispatcher.UIThread.RunJobs();
		Assert.False(vm.Output.WordWrap);
		ClickMenuItem(menu, "Word Wrap");
		Assert.True(vm.Output.WordWrap);

		// Copy selected / current source text.
		string? copied = null;
		vm.ClipboardWriter = text => { copied = text; return Task.CompletedTask; };
		await vm.CopyOutputAsync(new[] { appEntry });
		Assert.NotNull(copied);
		Assert.Contains("first-app-line", copied);
		Assert.DoesNotContain("extension-line", copied);
		await vm.CopyOutputAsync(null);
		Assert.Contains("first-app-line", copied);

		// Save selected source vs another source.
		var dir = Path.Combine(Path.GetTempPath(), "dnspy-panels-output-" + Guid.NewGuid().ToString("N"));
		Directory.CreateDirectory(dir);
		try
		{
			var appSave = Path.Combine(dir, "app.txt");
			s.Dialogs.NextSaveFile = appSave;
			await vm.SaveOutputAsync();
			var appText = await File.ReadAllTextAsync(appSave);
			Assert.Contains("first-app-line", appText);
			Assert.DoesNotContain("extension-line", appText);

			vm.Output.SelectedSource = "Extensions";
			var extSave = Path.Combine(dir, "ext.txt");
			s.Dialogs.NextSaveFile = extSave;
			await vm.SaveOutputAsync();
			var extText = await File.ReadAllTextAsync(extSave);
			Assert.Contains("extension-line", extText);
			Assert.DoesNotContain("first-app-line", extText);
			vm.Output.SelectedSource = "Application";
		}
		finally
		{
			try { Directory.Delete(dir, true); } catch { }
		}

		// Persisted OutputShowLineNumbers setting round-trips and drives the panel.
		Assert.True(vm.Settings.OutputShowLineNumbers);
		var snapshot = vm.CreateSettingsSnapshot();
		snapshot.OutputShowLineNumbers = false;
		vm.ApplySettings(snapshot);
		Assert.False(vm.Output.ShowLineNumbers);
		Assert.False(vm.Settings.OutputShowLineNumbers);
		vm.SaveSettings();
		var reloaded = new SettingsService(s.ProfileDirectory).Load();
		Assert.False(reloaded.OutputShowLineNumbers);
		vm.Output.ShowLineNumbers = true;
		vm.Settings.OutputShowLineNumbers = true;

		// Render with entries visible.
		ForceRender(s.Window);
		CapturePng(s.Window, "panels-output");

		// Ctrl+L / Clear All clears all buffers and resets to Application.
		vm.Output.SelectedSource = "Application";
		view.SourceSelector.Focus();
		Dispatcher.UIThread.RunJobs();
		Assert.True(vm.Output.HasEntries);
		s.Window.KeyPress(Key.L, RawInputModifiers.Control, PhysicalKey.L, null);
		Dispatcher.UIThread.RunJobs();
		Assert.Empty(vm.Output.Entries);
		Assert.Equal("Application", vm.Output.SelectedSource);
		Assert.Single(vm.Output.Sources);
	}

	[AvaloniaFact]
	public async Task ReplPanel_KeysHistoryCommandsSaveCopyContextMenuAndSettings()
	{
		using var s = new Session();
		await s.LoadSampleAsync();
		var vm = s.Vm;
		vm.ShowBottomDock(BottomDockTab.Scripting);
		ForceRender(s.Window);
		var view = s.Window.GetVisualDescendants().OfType<ReplPanelView>().First();

		// Baseline defaults and editor properties.
		Assert.True(vm.ReplWordWrap);
		Assert.True(vm.ReplLineNumbers);
		Assert.True(vm.ReplHighlightCurrentLine);
		Assert.Equal(4, vm.ReplTabSize);
		ForceRender(s.Window);
		Assert.True(view.Editor.WordWrap);
		Assert.True(view.Editor.ShowLineNumbers);
		Assert.True(view.Editor.HighlightCurrentLine);
		Assert.Equal(4, view.Editor.TabSize);

		// Context menu labels match baseline REPL commands.
		var menu = view.ReplContextMenu!;
		var headers = MenuHeaders(menu);
		foreach (var expected in new[] { "Reset", "Cut", "Copy", "Copy Code", "Paste", "Save", "Save Code", "Clear Screen", "Show Line Numbers", "Word Wrap" })
			Assert.Contains(expected, headers);

		// Enter executes input; prompt/output are echoed and input clears.
		view.Editor.FocusEditor();
		view.Editor.Text = "1 + 2";
		Dispatcher.UIThread.RunJobs();
		Assert.Equal("1 + 2", vm.ScriptCode);
		s.Window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
		await WaitUntilAsync(() => !vm.IsScriptRunning && vm.ScriptOutput.Contains("return: 3", StringComparison.Ordinal),
			"Enter did not execute REPL input.");
		Assert.Equal("", vm.ScriptCode);
		Assert.Contains(vm.ScriptOutputLines, l => l.IsInput && l.Text == "> 1 + 2");
		Assert.Contains(vm.ScriptOutputLines, l => l.Text == "return: 3");
		Assert.True(vm.ScriptOutputLines.Select(l => l.LineNumber).SequenceEqual(Enumerable.Range(1, vm.ScriptOutputLines.Count)));

		// Shift+Enter inserts newline; Esc clears input.
		view.Editor.FocusEditor();
		view.Editor.Text = "var x = 1;";
		view.Editor.SetCaretToEnd();
		Dispatcher.UIThread.RunJobs();
		s.Window.KeyPress(Key.Enter, RawInputModifiers.Shift, PhysicalKey.Enter, null);
		Dispatcher.UIThread.RunJobs();
		Assert.Contains("\n", view.Editor.Text ?? "");
		s.Window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
		Dispatcher.UIThread.RunJobs();
		Assert.Equal("", vm.ScriptCode);
		Assert.Equal("", view.Editor.Text ?? "");

		// Stateful execution + history ring (100 max) + Alt+Up/Down.
		await ExecuteReplAsync(s, "var acc = 10;");
		await ExecuteReplAsync(s, "acc * 5");
		Assert.Contains("return: 50", vm.ScriptOutput);
		Assert.Equal(3, vm.ReplHistory.Count);
		view.Editor.FocusEditor();
		Dispatcher.UIThread.RunJobs();
		s.Window.KeyPress(Key.Up, RawInputModifiers.Alt, PhysicalKey.ArrowUp, null);
		Dispatcher.UIThread.RunJobs();
		Assert.Equal("acc * 5", vm.ScriptCode);
		s.Window.KeyPress(Key.Up, RawInputModifiers.Alt, PhysicalKey.ArrowUp, null);
		Dispatcher.UIThread.RunJobs();
		Assert.Equal("var acc = 10;", vm.ScriptCode);
		s.Window.KeyPress(Key.Down, RawInputModifiers.Alt, PhysicalKey.ArrowDown, null);
		Dispatcher.UIThread.RunJobs();
		Assert.Equal("acc * 5", vm.ScriptCode);

		// Same-text history search Ctrl+Alt+Up/Down.
		vm.ReplHistory.Clear();
		await ExecuteReplAsync(s, "var alpha = 1;");
		await ExecuteReplAsync(s, "var beta = 2;");
		await ExecuteReplAsync(s, "alpha + 1");
		view.Editor.FocusEditor();
		view.Editor.Text = "alpha";
		view.Editor.SetCaretToEnd();
		Dispatcher.UIThread.RunJobs();
		s.Window.KeyPress(Key.Up, RawInputModifiers.Control | RawInputModifiers.Alt, PhysicalKey.ArrowUp, null);
		Dispatcher.UIThread.RunJobs();
		Assert.Equal("alpha + 1", vm.ScriptCode);
		s.Window.KeyPress(Key.Up, RawInputModifiers.Control | RawInputModifiers.Alt, PhysicalKey.ArrowUp, null);
		Dispatcher.UIThread.RunJobs();
		Assert.Equal("var alpha = 1;", vm.ScriptCode);
		s.Window.KeyPress(Key.Down, RawInputModifiers.Control | RawInputModifiers.Alt, PhysicalKey.ArrowDown, null);
		Dispatcher.UIThread.RunJobs();
		Assert.Equal("alpha + 1", vm.ScriptCode);

		// History ring capacity 100.
		vm.ReplHistory.Clear();
		for (int i = 0; i < 105; i++)
			vm.ReplHistory.Add("cmd-" + i);
		Assert.Equal(100, vm.ReplHistory.Count);
		Assert.Equal(ReplHistory.MaxCommands, vm.ReplHistory.Capacity);
		Assert.Equal("cmd-5", vm.ReplHistory.Items.First());
		Assert.Equal("cmd-104", vm.ReplHistory.Items.Last());
		Assert.True(vm.ReplHistory.SelectPrevious());
		Assert.Equal("cmd-104", vm.ReplHistory.SelectedCommand);
		vm.ReplHistory.Clear();

		// #help / #clear / #reset.
		await ExecuteReplAsync(s, "#help");
		Assert.Contains("#reset", vm.ScriptOutput);
		Assert.Contains("#r", vm.ScriptOutput);
		Assert.Contains("#load", vm.ScriptOutput);
		await ExecuteReplAsync(s, "#clear");
		Assert.Equal("", vm.ScriptOutput);
		Assert.Empty(vm.ScriptOutputLines);
		await ExecuteReplAsync(s, "var resetProbe = 7;");
		await ExecuteReplAsync(s, "#reset");
		Assert.Contains("reset", vm.ScriptStatus, StringComparison.OrdinalIgnoreCase);
		Assert.Equal("", vm.ScriptOutput);
		await ExecuteReplAsync(s, "resetProbe");
		Assert.Contains("error:", vm.ScriptOutput, StringComparison.OrdinalIgnoreCase);
		Assert.Contains(vm.ScriptOutputLines, l => l.IsError);

		// #r and #load directives.
		await ExecuteReplAsync(s, $"#r \"{SampleAssemblyPath}\"");
		Assert.Contains("Added reference", vm.ScriptOutput);
		await ExecuteReplAsync(s, "#r \"Z:\\no-such-reference.dll\"");
		Assert.Contains("reference not found", vm.ScriptOutput, StringComparison.OrdinalIgnoreCase);
		var tempDir = Path.Combine(Path.GetTempPath(), "dnspy-panels-repl-" + Guid.NewGuid().ToString("N"));
		Directory.CreateDirectory(tempDir);
		try
		{
			var scriptFile = Path.Combine(tempDir, "loaded.csx");
			await File.WriteAllTextAsync(scriptFile, "41 + 1");
			await ExecuteReplAsync(s, $"#load \"{scriptFile}\"");
			Assert.Contains("return: 42", vm.ScriptOutput);
			await ExecuteReplAsync(s, $"#load \"{Path.Combine(tempDir, "missing.csx")}\"");
			Assert.Contains("script file not found", vm.ScriptOutput, StringComparison.OrdinalIgnoreCase);
		}
		finally
		{
			try { Directory.Delete(tempDir, true); } catch { }
		}

		// Save transcript, Save Code and Copy Code.
		await ExecuteReplAsync(s, "6 * 7");
		var saveDir = Path.Combine(Path.GetTempPath(), "dnspy-panels-repl-save-" + Guid.NewGuid().ToString("N"));
		Directory.CreateDirectory(saveDir);
		try
		{
			vm.ScriptCode = "var pending = 1;";
			var transcript = Path.Combine(saveDir, "transcript.txt");
			s.Dialogs.NextSaveFile = transcript;
			await vm.SaveReplTextAsync();
			var savedText = await File.ReadAllTextAsync(transcript);
			Assert.Contains("return: 42", savedText);
			Assert.Contains("> var pending = 1;", savedText);

			vm.ScriptCode = "var savedCode = 123;";
			var codeFile = Path.Combine(saveDir, "code.csx");
			s.Dialogs.NextSaveFile = codeFile;
			await vm.SaveReplCodeAsync();
			Assert.Equal("var savedCode = 123;", await File.ReadAllTextAsync(codeFile));

			string? copied = null;
			vm.ClipboardWriter = text => { copied = text; return Task.CompletedTask; };
			await vm.CopyReplCodeAsync();
			Assert.Equal("var savedCode = 123;", copied);
		}
		finally
		{
			try { Directory.Delete(saveDir, true); } catch { }
		}

		// Word Wrap / Line Numbers toggles expose settings + toolbar bindings.
		ClickMenuItem(menu, "Show Line Numbers");
		Assert.False(vm.ReplLineNumbers);
		Assert.False(view.Editor.ShowLineNumbers);
		Assert.False(vm.Settings.ReplLineNumbers);
		ClickMenuItem(menu, "Show Line Numbers");
		Assert.True(vm.ReplLineNumbers);
		ClickMenuItem(menu, "Word Wrap");
		Assert.False(vm.ReplWordWrap);
		Assert.False(view.Editor.WordWrap);
		ClickMenuItem(menu, "Word Wrap");
		Assert.True(vm.ReplWordWrap);
		Assert.True(view.Editor.WordWrap);

		// Ctrl+E, Ctrl+W chord in the REPL toggles wrapping; Ctrl+L clears screen.
		view.Editor.FocusEditor();
		Dispatcher.UIThread.RunJobs();
		Assert.True(view.ContainsFocus(), "REPL panel did not receive focus.");
		s.Window.KeyPress(Key.E, RawInputModifiers.Control, PhysicalKey.E, null);
		s.Window.KeyPress(Key.W, RawInputModifiers.Control, PhysicalKey.W, null);
		Dispatcher.UIThread.RunJobs();
		Assert.False(vm.ReplWordWrap);
		vm.ToggleReplWordWrap();
		Assert.True(vm.ReplWordWrap);
		s.Window.KeyPress(Key.L, RawInputModifiers.Control, PhysicalKey.L, null);
		Dispatcher.UIThread.RunJobs();
		Assert.Equal("", vm.ScriptOutput);

		// Settings integration: persisted REPL options drive editor.
		var settings = vm.CreateSettingsSnapshot();
		settings.ReplLineNumbers = false;
		settings.ReplHighlightCurrentLine = false;
		settings.ReplTabSize = 8;
		settings.ReplWordWrap = false;
		settings.ReplFontSize = 15;
		settings.ReplFontFamily = "Liberation Mono, monospace";
		vm.ApplySettings(settings);
		ForceRender(s.Window);
		Assert.False(vm.ReplLineNumbers);
		Assert.False(vm.ReplHighlightCurrentLine);
		Assert.Equal(8, vm.ReplTabSize);
		Assert.False(vm.ReplWordWrap);
		Assert.Equal(15, vm.ReplFontSize);
		Assert.False(view.Editor.ShowLineNumbers);
		Assert.False(view.Editor.HighlightCurrentLine);
		Assert.Equal(8, view.Editor.TabSize);
		Assert.False(view.Editor.WordWrap);
		Assert.Equal(15, view.Editor.FontSize);
		// Restore defaults for the rendered frame and show typed input + output.
		settings.ReplLineNumbers = true;
		settings.ReplHighlightCurrentLine = true;
		settings.ReplTabSize = 4;
		settings.ReplWordWrap = true;
		settings.ReplFontSize = 12.5;
		settings.ReplFontFamily = AppSettings.DefaultReplFontFamily;
		vm.ApplySettings(settings);
		await ExecuteReplAsync(s, "var sum = 0; for (int i = 1; i <= 4; i++) sum += i; Console.WriteLine(\"sum = \" + sum); sum");
		vm.ScriptCode = "sum * 2";
		ForceRender(s.Window);
		CapturePng(s.Window, "panels-repl");
	}

	private sealed class SyntheticReferencesWorkspace : IDisposable
	{
		public string Directory { get; }
		public string AssemblyPath { get; }

		public SyntheticReferencesWorkspace()
		{
			Directory = Path.Combine(Path.GetTempPath(), "dnspy-panels-stringrefs-" + Guid.NewGuid().ToString("N"));
			System.IO.Directory.CreateDirectory(Directory);
			AssemblyPath = Path.Combine(Directory, "StringRefsSynthetic.dll");
			var module = new ModuleDefUser("StringRefsSynthetic") { Mvid = Guid.NewGuid(), Kind = ModuleKind.Dll };
			var corlib = module.CorLibTypes.AssemblyRef;
			var objectBase = new TypeRefUser(module, "System", "Object", corlib);
			var stringSig = module.CorLibTypes.String;
			var voidSig = module.CorLibTypes.Void;
			var type = new TypeDefUser("Refs", "Strings", objectBase)
			{
				Attributes = TypeAttributes.Public | TypeAttributes.Class | TypeAttributes.BeforeFieldInit,
			};
			module.Types.Add(type);
			var constField = new FieldDefUser("Const", new FieldSig(stringSig), FieldAttributes.Public | FieldAttributes.Static | FieldAttributes.Literal)
			{
				Constant = new ConstantUser("needle-const"),
			};
			type.Fields.Add(constField);
			var pathField = new FieldDefUser("Path", new FieldSig(stringSig), FieldAttributes.Public | FieldAttributes.Static | FieldAttributes.Literal)
			{
				Constant = new ConstantUser("C:\\Temp\\Needle"),
			};
			type.Fields.Add(pathField);
			var multilineField = new FieldDefUser("Multiline", new FieldSig(stringSig), FieldAttributes.Public | FieldAttributes.Static | FieldAttributes.Literal)
			{
				Constant = new ConstantUser("line1\nline2"),
			};
			type.Fields.Add(multilineField);
			var method = new MethodDefUser("Text", MethodSig.CreateStatic(voidSig), MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.HideBySig)
			{
				Body = new CilBody(),
			};
			method.Body.Instructions.Add(Instruction.Create(OpCodes.Ldstr, "needle-il"));
			method.Body.Instructions.Add(Instruction.Create(OpCodes.Pop));
			method.Body.Instructions.Add(Instruction.Create(OpCodes.Ret));
			type.Methods.Add(method);
			var obsoleteCtor = new MemberRefUser(module, ".ctor",
				MethodSig.CreateInstance(module.CorLibTypes.Void, stringSig),
				new TypeRefUser(module, "System", "ObsoleteAttribute", corlib));
			var attribute = new CustomAttribute(obsoleteCtor);
			attribute.ConstructorArguments.Add(new CAArgument(stringSig, new UTF8String("needle-attr")));
			type.CustomAttributes.Add(attribute);
			module.Write(AssemblyPath);
		}

		public void Dispose()
		{
			try
			{
				if (System.IO.Directory.Exists(Directory))
					System.IO.Directory.Delete(Directory, true);
			}
			catch
			{
				// best effort
			}
		}
	}

	[AvaloniaFact]
	public async Task StringReferencesDialog_RichKindsOptionsCopyContextMenuAndNewTab()
	{
		using var s = new Session();
		using var synthetic = new SyntheticReferencesWorkspace();
		Assert.True(await s.Vm.OpenAssemblyAsync(synthetic.AssemblyPath, showErrors: false));
		var assembly = s.Vm.Workspace.Assemblies.First(a => string.Equals(a.Path, Path.GetFullPath(synthetic.AssemblyPath), StringComparison.OrdinalIgnoreCase));
		s.Vm.Explorer.SelectNode(assembly.Tree);
		Dispatcher.UIThread.RunJobs();
		s.Vm.FindStringReferencesCommand.Execute(null);
		Dispatcher.UIThread.RunJobs();
		var dialog = s.Window.ActiveStringReferencesDialog;
		Assert.NotNull(dialog);
		try
		{
			await dialog!.RunSearchAsync();
			Dispatcher.UIThread.RunJobs();
			Assert.True(dialog.Results.Count >= 4, $"Expected IL, constant and attribute references, got {dialog.Results.Count}.");
			Assert.Contains(dialog.Results, r => r.KindLabel == "IL" && r.Info.Literal == "needle-il");
			Assert.Contains(dialog.Results, r => r.KindLabel == "Constant" && r.Info.Literal == "needle-const");
			Assert.Contains(dialog.Results, r => r.KindLabel == "Attribute" && r.Info.Literal == "needle-attr");
			Assert.Contains(dialog.Results, r => r.Info.Literal == "C:\\Temp\\Needle");
			Assert.All(dialog.Results, r => Assert.False(string.IsNullOrEmpty(r.ModuleName)));

			// Options.
			dialog.Query = "needle";
			dialog.MatchCase = true;
			dialog.WholeWord = false;
			dialog.UseRegex = false;
			dialog.MatchFormattedString = false;
			var caseCount = await dialog.RunSearchAsync();
			Assert.True(caseCount >= 3);
			dialog.Query = "NEEDLE";
			Assert.Equal(0, await dialog.RunSearchAsync());
			dialog.MatchCase = false;
			Assert.True(await dialog.RunSearchAsync() >= 3);
			dialog.UseRegex = true;
			dialog.Query = "needle-(il|attr)";
			var regexCount = await dialog.RunSearchAsync();
			Assert.Equal(2, regexCount);
			dialog.UseRegex = false;
			dialog.MatchFormattedString = false;
			dialog.Query = "line1\\nline2";
			Assert.Equal(0, await dialog.RunSearchAsync());
			dialog.MatchFormattedString = true;
			dialog.Query = "line1\\nline2";
			Assert.Equal(1, await dialog.RunSearchAsync());
			dialog.MatchFormattedString = false;
			dialog.Query = "";
			var allCount = await dialog.RefreshAsync();
			Assert.True(allCount >= 4);
			Assert.False(string.IsNullOrEmpty(dialog.Summary));

			// Context menu rows and copy helpers.
			var menu = dialog.ResultsContextMenu!;
			var headers = MenuHeaders(menu);
			foreach (var expected in new[] { "Copy Formatted", "Copy Raw", "Go To Reference in Code (Dbl Click)", "Go To Reference in Code (New Tab)" })
				Assert.Contains(expected, headers);
			var needleEntry = dialog.Results.First(r => r.Info.Literal == "needle-il");
			dialog.SelectedResult = needleEntry;
			Assert.True(await dialog.CopyFormattedAsync());
			Assert.True(await dialog.CopyRawAsync());
			Assert.Contains("Copied", s.Vm.StatusMessage, StringComparison.OrdinalIgnoreCase);
			await dialog.CopyRawAsync();
			Assert.Equal("needle-il", dialog.SelectedResult!.Info.Literal);

			// Double-click/Enter (default) and new-tab follow reference.
			dialog.Query = "needle-il";
			await dialog.RunSearchAsync();
			dialog.SelectedResult = dialog.Results.First(r => r.Info.Literal == "needle-il");
			int docsBefore = s.Vm.Documents.Count;
			Assert.True(await dialog.OpenSelectedAsync(newTab: true));
			Assert.True(s.Vm.Documents.Count > docsBefore);
			Assert.NotNull(s.Vm.ActiveDocument);
			Assert.Equal(CodeDocumentKind.IL, s.Vm.ActiveDocument!.Kind);
			Assert.True(s.Vm.ActiveDocument.IsFindVisible);
			Assert.Equal("needle-il", s.Vm.ActiveDocument.FindQuery);

			ForceRender(dialog);
			CapturePng(dialog, "panels-string-references");
		}
		finally
		{
			try { if (dialog is { IsVisible: true }) dialog.Close(); } catch { }
			Dispatcher.UIThread.RunJobs();
		}
	}

	[AvaloniaFact]
	public void SettingsDialog_ExposesOutputLineNumbersAndReplOptions()
	{
		using var s = new Session();
		var dialog = new SettingsDialog(s.Vm);
		dialog.Show();
		ForceRender(dialog);
		try
		{
			Assert.True(dialog.SelectCategoryByKey("output.general"));
			ForceRender(dialog);
			var outputPage = dialog.GetVisualDescendants().OfType<CheckBox>().Any(c => string.Equals(c.Content as string, "Show line numbers", StringComparison.Ordinal));
			Assert.True(outputPage, "Output settings page should expose Show line numbers.");
			Assert.True(dialog.SelectCategoryByKey("repl.general"));
			ForceRender(dialog);
			var replChecks = dialog.GetVisualDescendants().OfType<CheckBox>().Select(c => c.Content as string).ToList();
			Assert.Contains("Show line numbers", replChecks);
			Assert.Contains("Highlight current line", replChecks);
			Assert.Contains("Word wrap", replChecks);
			Assert.True(dialog.WorkingSettings.OutputShowLineNumbers);
			Assert.True(dialog.WorkingSettings.ReplWordWrap);

			// Visual Basic REPL settings page binds the per-language ReplVb fields.
			Assert.True(dialog.SelectCategoryByKey("repl.visualbasic"));
			ForceRender(dialog);
			var vbWrap = dialog.GetVisualDescendants().OfType<CheckBox>()
				.First(c => c.IsEffectivelyVisible && string.Equals(c.Content as string, "Word wrap", StringComparison.Ordinal));
			vbWrap.IsChecked = false;
			Dispatcher.UIThread.RunJobs();
			Assert.False(dialog.WorkingSettings.ReplVbWordWrap);
			Assert.True(dialog.WorkingSettings.ReplWordWrap);

			// About page shows the profile folder.
			Assert.True(dialog.SelectCategoryByKey("about"));
			ForceRender(dialog);
			var profile = dialog.GetVisualDescendants().OfType<TextBlock>()
				.First(t => string.Equals(t.Name, "ProfileText", StringComparison.Ordinal));
			Assert.Equal(s.ProfileDirectory, profile.Text);
		}
		finally
		{
			try { dialog.Close(); } catch { }
			Dispatcher.UIThread.RunJobs();
		}
	}
}
