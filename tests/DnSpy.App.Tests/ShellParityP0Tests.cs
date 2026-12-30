using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Media.Immutable;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DnSpy.App.Services;
using DnSpy.App.ViewModels;
using DnSpy.App.Views;
using DnSpy.Core;
using Xunit;

namespace DnSpy.App.Tests;

public sealed class ShellParityP0Tests
{
	private static string SampleAssemblyPath => typeof(DnSpy.SampleLibrary.TaskBoard).Assembly.Location;

	private sealed class Session : IDisposable
	{
		public string ProfileDirectory { get; }
		public SettingsService Settings { get; }
		public HeadlessDialogService Dialogs { get; }
		public MainWindowViewModel Vm { get; }
		public MainWindow Window { get; }

		public Session(double width = 1360, double height = 860)
		{
			ProfileDirectory = Path.Combine(Path.GetTempPath(), "dnspy-next-shell-p0-" + Guid.NewGuid().ToString("N"));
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
			return Vm.Workspace.Assemblies.Single();
		}

		public async Task<CodeDocumentViewModel> OpenTaskBoardAsync()
		{
			var assembly = await LoadSampleAsync();
			var type = assembly.FindTypeNode("DnSpy.SampleLibrary.TaskBoard")!;
			var doc = await Vm.OpenEntityAsync(assembly, type, DecompilerLanguage.CSharp);
			Assert.NotNull(doc);
			Dispatcher.UIThread.RunJobs();
			return doc!;
		}

		public void CloseActiveDialogs()
		{
			foreach (var dialog in new Window?[]
			{
				Window.ActiveWindowsDialog,
				Window.ActiveAboutDialog,
				Window.ActiveRuntimePickerDialog,
				Window.ActiveOpenListDialog,
				Window.ActiveStringReferencesDialog,
			})
			{
				try
				{
					if (dialog is { IsVisible: true })
						dialog.Close();
				}
				catch
				{
					// best effort
				}
			}
		}

		public void Dispose()
		{
			CloseActiveDialogs();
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

	private static string HeaderText(object? header) =>
		(header?.ToString() ?? "").Replace("_", "");

	private static MenuItem? FindMenuItem(ItemsControl parent, string header)
	{
		foreach (var item in parent.Items.OfType<MenuItem>())
		{
			if (string.Equals(HeaderText(item.Header), header, StringComparison.Ordinal))
				return item;
			var nested = FindMenuItem(item, header);
			if (nested is not null)
				return nested;
		}
		return null;
	}

	private static List<MenuItem> TopMenuItems(MainWindow window)
	{
		var menu = window.GetVisualDescendants().OfType<Menu>().First();
		return menu.Items.OfType<MenuItem>().ToList();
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
		var dir = Path.Combine(Path.GetTempPath(), "dnspy-next-headless-tests");
		Directory.CreateDirectory(dir);
		frame!.Save(Path.Combine(dir, name + ".png"), PngBitmapEncoderOptions.Default);
	}

	[AvaloniaFact]
	public async Task MainWindow_HasBaselineMenusAndNoBlueClassicLabel()
	{
		using var s = new Session();
		await s.OpenTaskBoardAsync();
		ForceRender(s.Window);

		var top = TopMenuItems(s.Window);
		var topHeaders = top.Select(i => HeaderText(i.Header)).ToList();
		Assert.Contains("File", topHeaders);
		Assert.Contains("Edit", topHeaders);
		Assert.Contains("View", topHeaders);
		Assert.Contains("Debug", topHeaders);
		Assert.Contains("Window", topHeaders);
		Assert.Contains("Help", topHeaders);

		var file = top.First(i => HeaderText(i.Header) == "File");
		foreach (var header in new[]
		{
			"Open Assembly…", "Open from GAC…", "Open List…", "Recent Files", "Export to Project…",
			"Save Code…", "Save All", "Save Assembly As…", "Reload Assembly", "Reload All Assemblies",
			"Close Tab", "Close All Documents", "Close All Assemblies", "Close Old In-Memory Modules",
			"Close All Framework Assemblies", "Close All Missing Files", "Sort Assemblies", "Settings…", "Exit",
		})
			Assert.NotNull(FindMenuItem(file, header));

		var edit = top.First(i => HeaderText(i.Header) == "Edit");
		foreach (var header in new[]
		{
			"Find…", "Replace…", "Incremental Search", "Search Assemblies…", "Find String References in Module",
			"Go To", "Edit Method (C#)…", "Edit Class (C#)…", "Add Class Members (C#)…", "Add Class (C#)…",
			"Load Dependencies", "Load Dependencies Recursively", "Rename Namespace…", "Create Type…",
			"Edit Assembly…", "Edit Module…", "Edit IL Instructions…", "Replace Method Body with Stub", "Copy IL Bytes",
		})
			Assert.NotNull(FindMenuItem(edit, header));
		var goTo = FindMenuItem(edit, "Go To")!;
		Assert.NotNull(FindMenuItem(goTo, "Go to MD Token…"));
		Assert.NotNull(FindMenuItem(goTo, "Go to MD Table Row…"));
		Assert.NotNull(FindMenuItem(goTo, "Go to Line…"));

		var view = top.First(i => HeaderText(i.Header) == "View");
		foreach (var header in new[]
		{
			"Theme", "Word Wrap", "Highlight Current Line", "Brace Matching", "Full Screen",
			"Collapse TreeView Nodes", "Zoom In", "Zoom Out", "Reset Zoom", "Language", "Code",
			"Assembly Explorer", "Output", "C# Interactive", "Search Results", "Analyzer",
			"Debug & Diagnostics", "View IL", "View C#", "View VB", "Metadata", "Process Explorer", "Options…",
		})
			Assert.NotNull(FindMenuItem(view, header));
		var theme = FindMenuItem(view, "Theme")!;
		Assert.NotNull(FindMenuItem(theme, "Dark"));
		Assert.NotNull(FindMenuItem(theme, "Light"));
		Assert.NotNull(FindMenuItem(theme, "Blue"));
		var allHeaders = theme.Items.OfType<MenuItem>().Select(i => HeaderText(i.Header)).ToList();
		Assert.DoesNotContain(allHeaders, h => h.Contains("Classic", StringComparison.Ordinal));
		var lang = FindMenuItem(view, "Language")!;
		Assert.NotNull(FindMenuItem(lang, "C#"));
		Assert.NotNull(FindMenuItem(lang, "IL"));
		Assert.NotNull(FindMenuItem(lang, "VB"));

		var debug = top.First(i => HeaderText(i.Header) == "Debug");
		foreach (var header in new[]
		{
			"Windows", "Breakpoints", "Exception Settings", "Modules", "Output",
			"Start Debugging…", "Start Without Debugging", "Attach to Process…", "Toggle Breakpoint",
			"Continue", "Break All", "Stop", "Restart", "Step Into", "Step Over", "Step Out", "Options…",
		})
			Assert.NotNull(FindMenuItem(debug, header));

		var win = top.First(i => HeaderText(i.Header) == "Window");
		foreach (var header in new[] { "New Window", "Close", "New Tab", "Open Tabs", "Windows…" })
			Assert.NotNull(FindMenuItem(win, header));

		var help = top.First(i => HeaderText(i.Header) == "Help");
		foreach (var header in new[] { "Latest Release", "Issues", "Wiki", "Source Code", "Extensions…", "About dnSpy Next" })
			Assert.NotNull(FindMenuItem(help, header));
		Assert.Null(FindMenuItem(file, "Merge with Assembly…"));
		Assert.Null(FindMenuItem(edit, "Open Hex Editor"));
	}

	[AvaloniaFact]
	public async Task Toolbar_HasBaselineControlsAndTooltips()
	{
		using var s = new Session();
		await s.OpenTaskBoardAsync();
		ForceRender(s.Window);

		var buttons = s.Window.GetVisualDescendants().OfType<Button>().ToList();
		var tips = buttons.Select(b => ToolTip.GetTip(b)?.ToString() ?? "").ToList();
		Assert.Contains(tips, t => t.Contains("Open Assembly (Ctrl+O)", StringComparison.Ordinal));
		Assert.Contains(tips, t => t.Contains("Save All (Ctrl+Shift+S)", StringComparison.Ordinal));
		Assert.Contains(tips, t => t.Contains("Navigate Backward (Backspace)", StringComparison.Ordinal));
		Assert.Contains(tips, t => t.Contains("Navigate Forward (Alt+Right Arrow)", StringComparison.Ordinal));
		Assert.Contains(tips, t => t.Contains("Debug a Program (F5)", StringComparison.Ordinal));
		Assert.Contains(tips, t => t.Contains("Search Assemblies (Ctrl+Shift+K)", StringComparison.Ordinal));
		Assert.Contains(tips, t => t.Contains("Undo metadata edit (Ctrl+Z)", StringComparison.Ordinal));
		Assert.Contains(tips, t => t.Contains("Redo metadata edit (Ctrl+Y)", StringComparison.Ordinal));

		var start = buttons.First(b => b.Name == "ToolbarStartButton");
		Assert.Contains(start.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "Start");
		var searchBox = s.Window.FindControl<TextBox>("ToolbarSearchBox");
		Assert.NotNull(searchBox);
		Assert.Contains("Ctrl+Shift+K", searchBox!.PlaceholderText ?? "", StringComparison.Ordinal);

		var fullScreen = s.Window.FindControl<Button>("FullScreenButton");
		Assert.NotNull(fullScreen);
		Assert.False(fullScreen!.IsVisible);
	}

	[AvaloniaFact]
	public async Task ExplorerTree_ShowsModuleHierarchy_LabelsAndSyntaxColors()
	{
		using var s = new Session();
		var assembly = await s.LoadSampleAsync();
		ForceRender(s.Window);

		Assert.Single(s.Vm.Explorer.Roots);
		var root = s.Vm.Explorer.Roots[0];
		Assert.True(root.IsExpanded);
		var module = Assert.Single(root.Children);
		Assert.Equal(AssemblyNodeCategory.Module, module.Node.Category);
		Assert.Equal(assembly.ModuleName, module.DisplayName);

		module.ExpandAndLoad();
		var nsVm = module.Children.First(c => c.Node.Kind == AssemblyNodeKind.Namespace && c.Node.FullName == "DnSpy.SampleLibrary");
		nsVm.ExpandAndLoad();
		var typeVm = nsVm.Children.First(c => c.Node.Kind == AssemblyNodeKind.Type && c.Node.Name == "TaskBoard");
		Assert.Contains("@", typeVm.DisplayName, StringComparison.Ordinal);
		Assert.Equal(ThemeManager.Current.SyntaxTypeName, ((ISolidColorBrush)typeVm.LabelBrush!).Color);
		Assert.Equal(ThemeManager.Current.SyntaxNamespace, ((ISolidColorBrush)nsVm.LabelBrush!).Color);
		Assert.Equal(ThemeManager.Current.SyntaxModule, ((ISolidColorBrush)module.LabelBrush!).Color);

		typeVm.ExpandAndLoad();
		var methodVm = typeVm.Children.First(c => c.Node.Kind == AssemblyNodeKind.Method && c.Node.Name == "BuildReportAsync");
		Assert.StartsWith("BuildReportAsync(DateTime, CancellationToken) : Task<string>", methodVm.DisplayName, StringComparison.Ordinal);
		Assert.Equal(ThemeManager.Current.SyntaxMethodName, ((ISolidColorBrush)methodVm.LabelBrush!).Color);

		// Constructors use their declaring type's color (baseline MetadataTextColorProvider).
		var ctorVm = typeVm.Children.First(c => c.Node.Kind == AssemblyNodeKind.Method && c.Node.Name == ".ctor");
		Assert.Equal(ThemeManager.Current.SyntaxSealedType, ((ISolidColorBrush)ctorVm.LabelBrush!).Color);
		Assert.NotEqual(ThemeManager.Current.SyntaxMethodName, ((ISolidColorBrush)ctorVm.LabelBrush!).Color);

		// Static methods, instance fields and enum members each have distinct baseline colors.
		var staticVm = typeVm.Children.First(c => c.Node.Kind == AssemblyNodeKind.Method && c.Node.Name == "CountByPriority");
		Assert.Equal(ThemeManager.Current.SyntaxStaticMethod, ((ISolidColorBrush)staticVm.LabelBrush!).Color);
		var fieldVm = typeVm.Children.First(c => c.Node.Kind == AssemblyNodeKind.Field && c.Node.Name == "_repository");
		Assert.Equal(ThemeManager.Current.SyntaxInstanceField, ((ISolidColorBrush)fieldVm.LabelBrush!).Color);
		var ifaceVm = nsVm.Children.First(c => c.Node.Kind == AssemblyNodeKind.Type && c.Node.Name == "ITaskRepository");
		Assert.Equal(ThemeManager.Current.SyntaxInterface, ((ISolidColorBrush)ifaceVm.LabelBrush!).Color);

		var repoVm = nsVm.Children.First(c => c.Node.Kind == AssemblyNodeKind.Type && c.Node.Name == "InMemoryTaskRepository");
		repoVm.ExpandAndLoad();
		var eventVm = repoVm.Children.First(c => c.Node.Kind == AssemblyNodeKind.Event && c.Node.Name == "ItemAdded");
		eventVm.ExpandAndLoad();
		Assert.Contains(eventVm.Children, c => c.Node.Kind == AssemblyNodeKind.Method && c.Node.Name == "add_ItemAdded" && c.Node.Category == AssemblyNodeCategory.Accessor);
		Assert.DoesNotContain(repoVm.Children, c => c.Node.Kind == AssemblyNodeKind.Method && c.Node.Name == "add_ItemAdded");
		var propertyVm = repoVm.Children.First(c => c.Node.Kind == AssemblyNodeKind.Property && c.Node.Name == "Count");
		Assert.Equal(ThemeManager.Current.SyntaxInstanceProperty, ((ISolidColorBrush)propertyVm.LabelBrush!).Color);
		Assert.Equal(ThemeManager.Current.SyntaxInstanceEvent, ((ISolidColorBrush)eventVm.LabelBrush!).Color);

		// Syntax highlight toggle changes label brushes to plain text.
		var settings = s.Vm.CreateSettingsSnapshot();
		settings.ExplorerSyntaxHighlight = false;
		s.Vm.ApplySettings(settings);
		Dispatcher.UIThread.RunJobs();
		var plainTypeVm = s.Vm.Explorer.Roots[0].Children[0].Children
			.First(c => c.Node.Kind == AssemblyNodeKind.Namespace && c.Node.FullName == "DnSpy.SampleLibrary")
			.Children.First(c => c.Node.Kind == AssemblyNodeKind.Type && c.Node.Name == "TaskBoard");
		Assert.Equal(ThemeManager.Current.TextPrimary, ((ISolidColorBrush)plainTypeVm.LabelBrush!).Color);
	}

	[AvaloniaFact]
	public async Task ExplorerSettings_RefreshTree_LanguageVisibility_AndPreserveState()
	{
		using var s = new Session();
		var assembly = await s.LoadSampleAsync();
		var module = s.Vm.Explorer.Roots[0].Children[0];
		module.ExpandAndLoad();
		var nsVm = module.Children.First(c => c.Node.Kind == AssemblyNodeKind.Namespace && c.Node.FullName == "DnSpy.SampleLibrary");
		nsVm.ExpandAndLoad();
		var taskBoard = nsVm.Children.First(c => c.Node.Kind == AssemblyNodeKind.Type && c.Node.Name == "TaskBoard");
		taskBoard.IsSelected = true;
		s.Vm.Explorer.SelectedNode = taskBoard;

		// Default C# view hides compiler-generated types.
		Assert.DoesNotContain(taskBoard.Node.GetChildren(), c => c.Kind == AssemblyNodeKind.Type);

		// Switching to IL shows them and preserves expanded/selected state.
		s.Vm.SelectedLanguageIndex = 1;
		ForceRender(s.Window);
		Assert.Equal(DecompilerLanguage.IL, s.Vm.SelectedLanguage);
		Assert.Equal(AssemblyNodeCategory.None, s.Vm.Explorer.SelectedNode?.Node.Category ?? AssemblyNodeCategory.None);
		Assert.Equal("TaskBoard", s.Vm.Explorer.SelectedNode?.Node.Name);
		var ilTaskBoard = s.Vm.Explorer.SelectedNode!;
		ilTaskBoard.ExpandAndLoad();
		Assert.Contains(ilTaskBoard.Children, c => c.Node.Kind == AssemblyNodeKind.Type && c.Node.Name == "<>c");

		// Back to C# + ShowCompilerGeneratedMembers shows nested types via settings.
		var settings = s.Vm.CreateSettingsSnapshot();
		settings.Language = "CSharp";
		settings.ExplorerShowCompilerGeneratedMembers = true;
		settings.ExplorerShowMetadataTokens = false;
		s.Vm.ApplySettings(settings);
		ForceRender(s.Window);
		var refreshedTaskBoard = s.Vm.Explorer.SelectedNode;
		Assert.NotNull(refreshedTaskBoard);
		Assert.Equal("TaskBoard", refreshedTaskBoard!.Node.Name);
		refreshedTaskBoard.ExpandAndLoad();
		Assert.Contains(refreshedTaskBoard.Children, c => c.Node.Kind == AssemblyNodeKind.Type && c.Node.Name == "<>c");
		ForceRender(s.Window);
		static bool HasVisibleLabel(MainWindow window, string prefix, string needle) =>
			window.GetVisualDescendants().OfType<TextBlock>()
				.Any(t => (t.Text ?? "").StartsWith(prefix, StringComparison.Ordinal) && (t.Text ?? "").Contains(needle, StringComparison.Ordinal));
		Assert.True(HasVisibleLabel(s.Window, "TaskBoard", ")"));
		Assert.False(HasVisibleLabel(s.Window, "TaskBoard", "@"));

		// Metadata token toggle hides token suffix on existing expanded nodes.
		settings = s.Vm.CreateSettingsSnapshot();
		settings.ExplorerShowMetadataTokens = true;
		s.Vm.ApplySettings(settings);
		ForceRender(s.Window);
		Assert.True(HasVisibleLabel(s.Window, "TaskBoard", "@"));
	}

	[AvaloniaFact]
	public void Themes_DarkPaletteMatchesBaseline_AndBlueHasExactName()
	{
		Assert.Contains(ThemeManager.All, t => t.Kind == ThemeKind.Blue && t.DisplayName == "Blue");
		Assert.DoesNotContain(ThemeManager.All, t => t.DisplayName.Contains("Classic", StringComparison.Ordinal));
		Assert.Equal(new[] { "Dark", "Light", "Blue", "High Contrast" }, ThemeManager.All.Select(t => t.DisplayName).ToArray());

		var dark = ThemeManager.Get(ThemeKind.Dark);
		Assert.Equal(Color.Parse("#2D2D30"), dark.WindowBackground);
		Assert.Equal(Color.Parse("#1E1E1E"), dark.CodeBackground);
		Assert.Equal(Color.Parse("#464646"), dark.CurrentLineBackground);
		Assert.Equal(Color.Parse("#3399FF"), dark.SelectionBackground);
		Assert.Equal(Color.Parse("#773800"), dark.SearchMatchBackground);
		Assert.Equal(Color.Parse("#9E6A03"), dark.ActiveSearchMatchBackground);
		Assert.Equal(Color.Parse("#FF8000"), dark.SyntaxMethodName);
		Assert.Equal(Color.Parse("#E67300"), dark.SyntaxStaticMethod);
		Assert.Equal(Color.Parse("#248F8F"), dark.SyntaxInstanceProperty);
		Assert.Equal(Color.Parse("#9B9B82"), dark.SyntaxInterface);
		Assert.Equal(Color.Parse("#AA70FF"), dark.SyntaxInstanceField);
		Assert.Equal(Color.Parse("#FFD700"), dark.SyntaxNamespace);
		Assert.Equal(Color.Parse("#57A64A"), dark.SyntaxComment);
		Assert.Equal(Color.Parse("#4EC9B0"), dark.SyntaxTypeName);
		Assert.Equal(Color.Parse("#D69D85"), dark.SyntaxString);
	}

	[AvaloniaFact]
	public async Task ThemeCommand_UpdatesApplicationResourcesAndSettings()
	{
		using var s = new Session();
		s.Vm.SetThemeCommand.Execute("Blue");
		Assert.Equal(ThemeKind.Blue, ThemeManager.CurrentKind);
		var brush = Assert.IsAssignableFrom<ISolidColorBrush>(Application.Current!.Resources["WindowBackgroundBrush"]);
		Assert.Equal(ThemeManager.Get(ThemeKind.Blue).WindowBackground, brush.Color);
		s.Vm.SetThemeCommand.Execute("Dark");
		Assert.Equal(ThemeKind.Dark, ThemeManager.CurrentKind);
		brush = Assert.IsAssignableFrom<ISolidColorBrush>(Application.Current!.Resources["WindowBackgroundBrush"]);
		Assert.Equal(Color.Parse("#2D2D30"), brush.Color);
		ForceRender(s.Window);
	}

	[AvaloniaFact]
	public async Task FullScreen_CommandAndShortcut_TogglesWindowStateAndToolbarButton()
	{
		using var s = new Session();
		await s.OpenTaskBoardAsync();
		ForceRender(s.Window);
		var button = s.Window.FindControl<Button>("FullScreenButton")!;
		Assert.False(button.IsVisible);
		Assert.False(s.Vm.IsFullScreen);

		s.Window.KeyPress(Key.Enter, RawInputModifiers.Shift | RawInputModifiers.Alt, PhysicalKey.Enter, null);
		Dispatcher.UIThread.RunJobs();
		Assert.True(s.Vm.IsFullScreen);
		Assert.Equal(WindowState.FullScreen, s.Window.WindowState);
		Assert.True(button.IsVisible);

		s.Window.KeyPress(Key.Enter, RawInputModifiers.Shift | RawInputModifiers.Alt, PhysicalKey.Enter, null);
		Dispatcher.UIThread.RunJobs();
		Assert.False(s.Vm.IsFullScreen);
		Assert.NotEqual(WindowState.FullScreen, s.Window.WindowState);
		Assert.False(button.IsVisible);
	}

	[AvaloniaFact]
	public async Task WindowsDialog_ListsTabs_ActivatesAndClosesDocuments()
	{
		using var s = new Session();
		var assembly = await s.LoadSampleAsync();
		var taskBoard = assembly.FindTypeNode("DnSpy.SampleLibrary.TaskBoard")!;
		var workItem = assembly.FindTypeNode("DnSpy.SampleLibrary.WorkItem")!;
		var doc1 = (await s.Vm.OpenEntityAsync(assembly, taskBoard, DecompilerLanguage.CSharp))!;
		var doc2 = (await s.Vm.OpenEntityAsync(assembly, workItem, DecompilerLanguage.CSharp, forceNewTab: true))!;
		Assert.Equal(2, s.Vm.Documents.Count);

		s.Vm.WindowsDialogCommand.Execute(null);
		ForceRender(s.Window);
		var dialog = s.Window.ActiveWindowsDialog;
		Assert.NotNull(dialog);
		try
		{
			Assert.Equal(2, dialog!.Entries.Count);
			Assert.Contains(dialog.Entries, e => e.Document == doc1 && e.Name == doc1.TabTitle && e.Path == assembly.Path);
			var saveButton = dialog.FindControl<Button>("SaveButton")!;
			var closeButton = dialog.FindControl<Button>("CloseWindowButton")!;
			Assert.True(saveButton.IsEnabled);
			Assert.True(closeButton.IsEnabled);

			dialog.SelectedEntry = dialog.Entries.First(e => e.Document == doc1);
			Assert.True(dialog.TryActivateSelected());
			Assert.Same(doc1, s.Vm.ActiveDocument);
			Dispatcher.UIThread.RunJobs();
			Assert.Null(s.Window.ActiveWindowsDialog);

			s.Vm.WindowsDialogCommand.Execute(null);
			ForceRender(s.Window);
			var dialog2 = s.Window.ActiveWindowsDialog!;
			dialog2.RefreshEntries();
			dialog2.SelectedEntry = dialog2.Entries.First(e => e.Document == doc2);
			Assert.True(dialog2.TryCloseSelected());
			Assert.DoesNotContain(doc2, s.Vm.Documents);
			Assert.Single(s.Vm.Documents);
			dialog2.Close();
		}
		finally
		{
			if (s.Window.ActiveWindowsDialog is { IsVisible: true } open)
				open.Close();
		}
	}

	[AvaloniaFact]
	public async Task AboutDialog_ShowsRuntimeExtensionsAndCredits()
	{
		using var s = new Session();
		s.Vm.AboutCommand.Execute(null);
		ForceRender(s.Window);
		var dialog = s.Window.ActiveAboutDialog;
		Assert.NotNull(dialog);
		try
		{
			Assert.Contains("dnSpy", dialog!.Title, StringComparison.Ordinal);
			Assert.Contains("GPLv3", dialog.CreditsText, StringComparison.Ordinal);
			Assert.Contains("dnSpy Next", dialog.CreditsText, StringComparison.Ordinal);
			var runtime = dialog.FindControl<TextBlock>("RuntimeText")!;
			Assert.Contains(".NET", runtime.Text ?? "", StringComparison.Ordinal);
			var files = dialog.FindControl<StackPanel>("LoadedFilesPanel")!;
			Assert.True(files.Children.Count >= 2, "About dialog should list the app and loaded extensions.");
			Assert.Contains(s.Vm.Extensions.Extensions, e => files.Children.OfType<StackPanel>().Any(p => p.Children.OfType<TextBlock>().Any(t => (t.Text ?? "").StartsWith(e.Name, StringComparison.Ordinal))));
			CapturePng(dialog, "about-dialog");
		}
		finally
		{
			dialog?.Close();
			Dispatcher.UIThread.RunJobs();
		}
	}

	[AvaloniaFact]
	public void RuntimePickerDialog_FiltersAndConfirmsSelection()
	{
		using var s = new Session();
		s.Vm.OpenRuntimeAssemblyCommand.Execute(null);
		ForceRender(s.Window);
		var dialog = s.Window.ActiveRuntimePickerDialog;
		Assert.NotNull(dialog);
		try
		{
			Assert.NotEmpty(dialog!.VisibleEntries);
			dialog.SearchText = "System.Runtime";
			Assert.NotEmpty(dialog.VisibleEntries);
			Assert.All(dialog.VisibleEntries, e =>
				Assert.True(e.Name.Contains("System.Runtime", StringComparison.OrdinalIgnoreCase) ||
							e.Path.Contains("System.Runtime", StringComparison.OrdinalIgnoreCase) ||
							e.DisplayName.Contains("System.Runtime", StringComparison.OrdinalIgnoreCase)));
			var target = dialog.VisibleEntries.First(e => e.Name == "System.Runtime");
			dialog.SelectPaths([target.Path]);
			Assert.Contains(target.Path, dialog.SelectedPaths);

			List<string>? accepted = null;
			dialog.Accepted += paths => accepted = paths.ToList();
			Assert.True(dialog.ConfirmSelection());
			Assert.NotNull(accepted);
			Assert.Contains(target.Path, accepted!);
		}
		finally
		{
			if (dialog is { IsVisible: true })
				dialog.Close();
			Dispatcher.UIThread.RunJobs();
		}
	}

	[AvaloniaFact]
	public async Task OpenListDialog_ManagesSavedListsAndPersistsSettings()
	{
		using var s = new Session();
		s.Vm.OpenListCommand.Execute(null);
		ForceRender(s.Window);
		var dialog = s.Window.ActiveOpenListDialog;
		Assert.NotNull(dialog);
		try
		{
			Assert.Single(dialog!.SavedLists);
			Assert.Empty(dialog.Files);
			dialog.CurrentListName = "My List";
			dialog.AddFiles([SampleAssemblyPath]);
			Assert.Single(dialog.Files);
			Assert.Equal(SampleAssemblyPath, dialog.Files[0]);

			Assert.Contains(s.Settings.Current.SavedAssemblyLists, l => l.Name == "My List" && l.Files.Contains(SampleAssemblyPath));

			dialog.CreateNewList();
			Assert.Equal(2, dialog.SavedLists.Count);
			dialog.RemoveSelectedList();
			Assert.Single(dialog.SavedLists);
			Assert.Equal("My List", dialog.SavedLists[0].Name);

			// A fresh dialog restores persisted lists.
			dialog.Close();
			Dispatcher.UIThread.RunJobs();
			s.Vm.OpenListCommand.Execute(null);
			ForceRender(s.Window);
			var reopened = s.Window.ActiveOpenListDialog!;
			Assert.Single(reopened.SavedLists);
			Assert.Equal("My List", reopened.SavedLists[0].Name);
			Assert.Contains(SampleAssemblyPath, reopened.Files);

			var opened = await reopened.OpenSelectedAsync();
			Assert.Equal(1, opened);
			Assert.Single(s.Vm.Workspace.Assemblies);
		}
		finally
		{
			if (s.Window.ActiveOpenListDialog is { IsVisible: true } open)
				open.Close();
			Dispatcher.UIThread.RunJobs();
		}
	}

	[AvaloniaFact]
	public async Task StringReferencesDialog_SearchesModuleAndOpensReference()
	{
		using var s = new Session();
		var assembly = await s.LoadSampleAsync();
		s.Vm.FindStringReferencesCommand.Execute(null);
		Dispatcher.UIThread.RunJobs();
		var dialog = s.Window.ActiveStringReferencesDialog;
		Assert.NotNull(dialog);
		try
		{
			Assert.Contains(assembly.Name, dialog!.Title, StringComparison.Ordinal);
			var query = dialog.FindControl<TextBox>("QueryBox")!;
			query.Text = "imported";
			var count = await dialog.RunSearchAsync();
			Assert.True(count > 0, "Expected at least one string reference for 'imported'.");
			Assert.NotNull(dialog.SelectedResult);
			Assert.Contains("imported", dialog.SelectedResult!.LiteralDisplay, StringComparison.OrdinalIgnoreCase);
			Assert.True(await dialog.OpenSelectedAsync());
			Assert.NotNull(s.Vm.ActiveDocument);
			Assert.True(s.Vm.ActiveDocument!.IsFindVisible);
			Assert.Equal("imported", s.Vm.ActiveDocument.FindQuery);
		}
		finally
		{
			if (dialog is { IsVisible: true })
				dialog.Close();
			Dispatcher.UIThread.RunJobs();
		}
	}

	[AvaloniaFact]
	public async Task NewTab_TabContextMenu_CloseOthers_AndShortcutClose()
	{
		using var s = new Session();
		await s.OpenTaskBoardAsync();
		Assert.Single(s.Vm.Documents);

		s.Vm.NewTabCommand.Execute(null);
		ForceRender(s.Window);
		Assert.Equal(2, s.Vm.Documents.Count);
		Assert.NotNull(s.Vm.ActiveDocument);
		Assert.Contains("TaskBoard.cs", s.Vm.ActiveDocument!.Title, StringComparison.Ordinal);

		var tabButtons = s.Window.GetVisualDescendants().OfType<Button>()
			.Where(b => b.Classes.Contains("tab"))
			.ToList();
		Assert.True(tabButtons.Count >= 2, "Expected one visual tab button per open document.");
		foreach (var tab in tabButtons)
		{
			var menu = tab.ContextMenu;
			Assert.NotNull(menu);
			var headers = menu!.Items.OfType<MenuItem>().Select(i => HeaderText(i.Header)).ToList();
			Assert.Contains("Save Code…", headers);
			Assert.Contains("Close", headers);
			Assert.Contains("Close All Tabs", headers);
			Assert.Contains("Close All But This", headers);
			Assert.Contains("New Tab", headers);
		}

		s.Vm.CloseOtherDocuments(s.Vm.ActiveDocument);
		ForceRender(s.Window);
		Assert.Single(s.Vm.Documents);
		Assert.False(s.Vm.IsWelcomeVisible);

		s.Window.KeyPress(Key.T, RawInputModifiers.Control, PhysicalKey.T, null);
		Dispatcher.UIThread.RunJobs();
		Assert.Equal(2, s.Vm.Documents.Count);

		s.Window.KeyPress(Key.F4, RawInputModifiers.Control, PhysicalKey.F4, null);
		Dispatcher.UIThread.RunJobs();
		Assert.Single(s.Vm.Documents);

		s.Vm.CloseAllDocuments();
		Dispatcher.UIThread.RunJobs();
		Assert.True(s.Vm.IsWelcomeVisible);
	}

	[AvaloniaFact]
	public async Task SaveCodeAndSaveAll_WriteTextAndTrackModifiedState()
	{
		using var s = new Session();
		var doc = await s.OpenTaskBoardAsync();
		var dir = Path.Combine(Path.GetTempPath(), "dnspy-shell-save-" + Guid.NewGuid().ToString("N"));
		Directory.CreateDirectory(dir);
		try
		{
			var path = Path.Combine(dir, "TaskBoard.cs");
			s.Dialogs.NextSaveFile = path;
			await s.Vm.SaveActiveCodeAsync();
			Assert.True(File.Exists(path));
			Assert.Contains("class TaskBoard", await File.ReadAllTextAsync(path));
			Assert.False(doc.IsModified);

			// Modify through viewer replace (marks document modified) and Save All.
			doc.FindQuery = "class TaskBoard";
			doc.ReplaceText = "class TaskBoardEdited";
			Assert.True(doc.ReplaceAll() > 0);
			Assert.True(doc.IsModified);
			Assert.True(s.Vm.SaveAllCommand.CanExecute(null));
			var path2 = Path.Combine(dir, "TaskBoard-all.cs");
			s.Dialogs.NextSaveFile = path2;
			await s.Vm.SaveAllAsync();
			Assert.True(File.Exists(path2));
			Assert.Contains("class TaskBoardEdited", await File.ReadAllTextAsync(path2));
			Assert.False(doc.IsModified);
			Assert.False(s.Vm.SaveAllCommand.CanExecute(null));
		}
		finally
		{
			try { Directory.Delete(dir, recursive: true); } catch { }
		}
	}

	[AvaloniaFact]
	public async Task ExplorerContextMenu_IsNodeSpecific()
	{
		using var s = new Session();
		var assembly = await s.LoadSampleAsync();
		var module = assembly.Tree.GetChildren().Single();
		var ns = module.GetChildren().First(c => c.Kind == AssemblyNodeKind.Namespace && c.FullName == "DnSpy.SampleLibrary");
		var taskBoard = ns.GetChildren().First(c => c.Kind == AssemblyNodeKind.Type && c.Name == "TaskBoard");
		var method = taskBoard.GetChildren().First(c => c.Kind == AssemblyNodeKind.Method && c.Name == "Classify");
		var property = taskBoard.GetChildren().FirstOrDefault(c => c.Kind == AssemblyNodeKind.Property);
		var build = typeof(MainWindow).GetMethod("BuildExplorerContextMenu", BindingFlags.Instance | BindingFlags.NonPublic);
		Assert.NotNull(build);

		ContextMenu MenuFor(AssemblyTreeNode node)
		{
			var vm = new TreeNodeViewModel(node);
			var menu = (ContextMenu)build!.Invoke(s.Window, [vm])!;
			return menu;
		}
		List<string> Headers(ContextMenu menu) => menu.Items.OfType<MenuItem>().Select(i => HeaderText(i.Header)).ToList();

		var typeMenu = Headers(MenuFor(taskBoard));
		Assert.Contains("Open", typeMenu);
		Assert.Contains("Open in New Tab", typeMenu);
		Assert.Contains("Open in C#", typeMenu);
		Assert.Contains("Open in IL", typeMenu);
		Assert.Contains("Open in VB", typeMenu);
		Assert.Contains("Create Nested Type…", typeMenu);
		Assert.Contains("Edit Type…", typeMenu);
		Assert.Contains("Delete Type", typeMenu);
		Assert.Contains("Edit Class (C#)…", typeMenu);
		Assert.Contains("Add Class Members (C#)…", typeMenu);
		Assert.Contains("Copy MD Token", typeMenu);
		Assert.Contains("Copy Full Name", typeMenu);
		Assert.Contains("Copy Display Name", typeMenu);
		Assert.Contains("Open Containing Folder", typeMenu);
		Assert.Contains("Analyze", typeMenu);
		Assert.Contains("Find String References in Module", typeMenu);
		Assert.Contains("Search MSDN", typeMenu);
		Assert.Contains("Sort Assemblies", typeMenu);
		Assert.DoesNotContain("Edit IL Instructions…", typeMenu);

		var methodMenu = Headers(MenuFor(method));
		Assert.Contains("Edit Method… (Metadata)", methodMenu);
		Assert.Contains("Duplicate Method…", methodMenu);
		Assert.Contains("Edit IL Instructions…", methodMenu);
		Assert.Contains("Replace Method Body with Stub", methodMenu);
		Assert.Contains("Copy IL Bytes", methodMenu);
		Assert.Contains("Edit Method (C#)…", methodMenu);
		Assert.Contains("Search MSDN", methodMenu);
		Assert.DoesNotContain("Create Nested Type…", methodMenu);

		var assemblyMenu = MenuFor(assembly.Tree);
		var assemblyHeaders = Headers(assemblyMenu);
		Assert.Contains("Create Type…", assemblyHeaders);
		Assert.Contains("Create Resource", assemblyHeaders);
		Assert.Contains("Edit Assembly…", assemblyHeaders);
		Assert.Contains("Edit Module…", assemblyHeaders);
		Assert.Contains("Load Dependencies", assemblyHeaders);
		Assert.Contains("Remove Assembly", assemblyHeaders);
		Assert.DoesNotContain("Open in New Tab", assemblyHeaders);

		var moduleMenu = Headers(MenuFor(module));
		Assert.Contains("Edit Module…", moduleMenu);

		var nsMenu = Headers(MenuFor(ns));
		Assert.Contains("Open", nsMenu);
		Assert.Contains("Rename Namespace…", nsMenu);
		Assert.Contains("Move Types to Empty Namespace", nsMenu);
		Assert.Contains("Delete Namespace", nsMenu);
		Assert.DoesNotContain("Delete Type", nsMenu);

		if (property is not null)
		{
			var propMenu = Headers(MenuFor(property));
			Assert.Contains("Edit Property… (Metadata)", propMenu);
			Assert.Contains("Duplicate Property…", propMenu);
			Assert.Contains("Edit Class (C#)…", propMenu);
			Assert.DoesNotContain("Edit IL Instructions…", propMenu);
		}

		// Right-clicking the tree attaches a fresh context menu based on the clicked node.
		ForceRender(s.Window);
		var tree = s.Window.FindControl<TreeView>("ExplorerTree")!;
		Assert.NotNull(tree);
	}

	[AvaloniaFact]
	public async Task OpenNode_ModuleOpensModuleDocument_AndBaseTypeLinkOpensTargetType()
	{
		using var s = new Session();
		var assembly = await s.LoadSampleAsync();
		var module = assembly.Tree.GetChildren().Single();
		await s.Vm.OpenNodeAsync(module, DecompilerLanguage.IL);
		Assert.NotNull(s.Vm.ActiveDocument);
		Assert.Contains("DnSpy.SampleLibrary.dll", s.Vm.ActiveDocument!.Title, StringComparison.Ordinal);

		var repo = assembly.FindTypeNode("DnSpy.SampleLibrary.InMemoryTaskRepository")!;
		var baseFolder = repo.GetChildren().First(c => c.Category == AssemblyNodeCategory.BaseTypesFolder);
		var iface = baseFolder.GetChildren().First(c => c.Category == AssemblyNodeCategory.BaseType && c.DisplayName == "DnSpy.SampleLibrary.ITaskRepository");
		await s.Vm.OpenNodeAsync(iface, DecompilerLanguage.IL);
		Assert.NotNull(s.Vm.ActiveDocument);
		Assert.Contains("ITaskRepository", s.Vm.ActiveDocument!.Title, StringComparison.Ordinal);
	}

	[AvaloniaFact]
	public async Task Settings_ExplorerDefaultsMemberOrderAndCodeEditorDefaults()
	{
		using var s = new Session();
		var settings = new AppSettings();
		settings.Normalize();
		Assert.True(settings.ExplorerShowMetadataTokens);
		Assert.True(settings.ExplorerShowAssemblyVersion);
		Assert.False(settings.ExplorerShowAssemblyPublicKeyToken);
		Assert.True(settings.ExplorerSingleClickExpand);
		Assert.True(settings.ExplorerSyntaxHighlight);
		Assert.False(settings.ExplorerShowCompilerGeneratedMembers);
		Assert.Equal(1, settings.ExplorerFilterDraggedItems);
		Assert.Equal(new[] { 4, 3, 2, 1, 0 }, settings.GetExplorerMemberOrder());
		Assert.True(settings.CodeEditorWordWrap);
		Assert.False(settings.CodeEditorConvertTabsToSpaces);
		Assert.True(settings.CodeEditorEnableHyperlinks);
		Assert.True(settings.TextViewerWordWrap);
		Assert.True(settings.ShowTokenAndRvaComments);
		Assert.True(settings.ILShowTokenAndRvaComments);

		// Member order setters swap values and keep a valid permutation.
		var changed = new List<string>();
		settings.PropertyChanged += (_, e) => { if (e.PropertyName is not null) changed.Add(e.PropertyName); };
		settings.ExplorerMemberOrder0 = 0;
		Assert.Equal(new[] { 0, 3, 2, 1, 4 }, settings.GetExplorerMemberOrder());
		Assert.Contains("ExplorerMemberOrder0", changed);
		Assert.Contains("ExplorerMemberOrder4", changed);
		settings.ExplorerMemberOrder3 = 3;
		Assert.Equal(new[] { 0, 1, 2, 3, 4 }, settings.GetExplorerMemberOrder());

		var clone = settings.Clone();
		Assert.Equal(settings.GetExplorerMemberOrder(), clone.GetExplorerMemberOrder());
		var copied = new AppSettings();
		copied.CopyFrom(settings);
		Assert.Equal(settings.GetExplorerMemberOrder(), copied.GetExplorerMemberOrder());

		var dialog = new SettingsDialog(s.Vm);
		try
		{
			Assert.True(dialog.SelectCategoryByKey("assemblerexplorer.general"));
			Assert.Equal("assemblerexplorer.general", dialog.CurrentPageKey);
			Assert.True(dialog.SelectCategoryByKey("environment.general"));
		}
		finally
		{
			try { dialog.Close(); } catch { }
		}
		await Task.CompletedTask;
	}
}
