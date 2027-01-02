using System.Diagnostics;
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

public sealed class BookmarksTests
{
	private static string SampleAssemblyPath => typeof(DnSpy.SampleLibrary.TaskBoard).Assembly.Location;
	private static string ArtifactDirectory => Path.Combine(Path.GetTempPath(), "dnspy-next-headless-tests");

	private sealed class Session : IDisposable
	{
		private readonly bool _deleteProfile;

		public string ProfileDirectory { get; }
		public SettingsService Settings { get; }
		public HeadlessDialogService Dialogs { get; }
		public MainWindowViewModel Vm { get; }
		public MainWindow Window { get; }

		public Session(string? profileDirectory = null, bool deleteProfile = true)
		{
			_deleteProfile = deleteProfile;
			ProfileDirectory = profileDirectory ?? Path.Combine(Path.GetTempPath(), "dnspy-next-bookmarks-" + Guid.NewGuid().ToString("N"));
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

		public async Task<LoadedAssembly> LoadSampleAsync()
		{
			Assert.True(await Vm.OpenAssemblyAsync(SampleAssemblyPath, showErrors: false));
			Dispatcher.UIThread.RunJobs();
			return Vm.Workspace.Assemblies.Single(a => string.Equals(a.Path, Path.GetFullPath(SampleAssemblyPath), StringComparison.OrdinalIgnoreCase));
		}

		public async Task<CodeDocumentViewModel> OpenTypeAsync(LoadedAssembly assembly, string fullName, bool forceNewTab = false)
		{
			var node = assembly.FindTypeNode(fullName);
			Assert.NotNull(node);
			var doc = await Vm.OpenEntityAsync(assembly, node!, DecompilerLanguage.CSharp, forceNewTab: forceNewTab);
			Assert.NotNull(doc);
			Dispatcher.UIThread.RunJobs();
			return doc!;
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
			try { Window.Close(); } catch { }
			Dispatcher.UIThread.RunJobs();
			if (_deleteProfile)
			{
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
		return File.ReadAllBytes(path);
	}

	private static async Task WaitUntilAsync(Func<bool> condition, string message, int timeoutMs = 6000)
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

	private static int FindDocumentLine(string text, string marker)
	{
		var lines = text.Replace("\r\n", "\n").Split('\n');
		for (int i = 0; i < lines.Length; i++)
		{
			if (lines[i].Contains(marker, StringComparison.Ordinal))
				return i + 1;
		}
		throw new InvalidOperationException($"Marker '{marker}' was not found in the document.");
	}

	[AvaloniaFact]
	public async Task ToggleBookmark_PersistsAcrossReloadAndRestart()
	{
		string profile = Path.Combine(Path.GetTempPath(), "dnspy-next-bookmarks-persist-" + Guid.NewGuid().ToString("N"));
		try
		{
			using (var s = new Session(profile, deleteProfile: false))
			{
				var vm = s.Vm;
				var assembly = await s.LoadSampleAsync();
				var doc = await s.OpenTypeAsync(assembly, "DnSpy.SampleLibrary.TaskBoard");
				int line = FindDocumentLine(doc.Text, "BuildReportAsync(");
				doc.CaretLine = line;
				doc.CaretColumn = 5;
				ForceRender(s.Window);

				s.Window.KeyPress(Key.F2, RawInputModifiers.Control, PhysicalKey.F2, null);
				ForceRender(s.Window);

				var bookmark = Assert.Single(vm.Bookmarks.Items);
				Assert.Same(doc, bookmark.Document);
				Assert.Equal(line, bookmark.Line);
				Assert.Equal(5, bookmark.Column);
				Assert.NotEqual(0, bookmark.Token);
				Assert.True(bookmark.Enabled);
				Assert.Equal(Path.GetFullPath(doc.Assembly.Path), Path.GetFullPath(bookmark.AssemblyPath));
				Assert.Contains("TaskBoard.cs", bookmark.DocumentTitle);
				Assert.Single(vm.SettingsService.Current.Bookmarks);

				bookmark.Name = "Report builder";
				bookmark.LabelsText = "todo, review";
				bookmark.Enabled = false;
				Assert.Equal(new[] { "todo", "review" }, bookmark.Labels);

				// Closing the tab keeps the persisted record and detaches runtime resolution.
				vm.CloseDocument(doc);
				Assert.Empty(vm.Documents);
				Assert.Null(bookmark.Document);
				Assert.Single(vm.Bookmarks.Items);

				// Reopening the same document restores the marker on the token-mapped line.
				doc = await s.OpenTypeAsync(assembly, "DnSpy.SampleLibrary.TaskBoard");
				bookmark = Assert.Single(vm.Bookmarks.Items);
				Assert.Same(doc, bookmark.Document);
				Assert.InRange(bookmark.Line, 1, doc.LineCount);
				var view = s.GetDocumentView(doc);
				Assert.Contains(view.BookmarkGlyphMarkers, m => m.Line == bookmark.Line && m.Kind == CodeGlyphKind.BookmarkDisabled);

				// Explicit save also flushes the record into settings.json.
				vm.SettingsService.Current.RestoreLastAssemblyOnStartup = false;
				vm.SettingsService.Current.RestoreTabsOnStartup = false;
				vm.SaveSettings();
			}

			// A fresh window/process pointing at the same profile restores the bookmark and maps it
			// again when the document opens.
			using (var s2 = new Session(profile, deleteProfile: false))
			{
				var vm = s2.Vm;
				var restored = Assert.Single(vm.Bookmarks.Items);
				Assert.Equal("Report builder", restored.Name);
				Assert.Equal(new[] { "todo", "review" }, restored.Labels);
				Assert.False(restored.Enabled);
				Assert.Null(restored.Document);

				var assembly = await s2.LoadSampleAsync();
				var doc = await s2.OpenTypeAsync(assembly, "DnSpy.SampleLibrary.TaskBoard");
				Assert.Same(doc, restored.Document);
				Assert.InRange(restored.Line, 1, doc.LineCount);
				var view = s2.GetDocumentView(doc);
				Assert.Contains(view.BookmarkGlyphMarkers, m => m.Line == restored.Line && m.Kind == CodeGlyphKind.BookmarkDisabled);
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
				// best effort
			}
		}
	}

	[AvaloniaFact]
	public async Task Bookmark_RelocatesThroughTokenLocatorWhenTokenCommentsAreDisabled()
	{
		using var s = new Session();
		var vm = s.Vm;
		var assembly = await s.LoadSampleAsync();
		var doc = await s.OpenTypeAsync(assembly, "DnSpy.SampleLibrary.TaskBoard");
		int line = FindDocumentLine(doc.Text, "BuildReportAsync(");
		Assert.True(vm.ToggleBookmarkAt(doc, line, 1));
		var bookmark = Assert.Single(vm.Bookmarks.Items);
		Assert.NotEqual(0, bookmark.Token);
		int originalLine = bookmark.Line;

		vm.CloseDocument(doc);
		var snapshot = vm.CreateSettingsSnapshot();
		snapshot.ShowTokenAndRvaComments = false;
		vm.ApplySettings(snapshot);

		var reopened = await s.OpenTypeAsync(assembly, "DnSpy.SampleLibrary.TaskBoard");
		// Without token comments the token->line map is gone; DecompiledMemberLocator resolves
		// the method declaration and the persisted offset maps the bookmark onto it.
		int expectedLine = DecompiledMemberLocator.FindDeclarationLine(
			reopened.Text, assembly, bookmark.Token, DecompilerLanguage.CSharp)!.Value;
		Assert.Same(reopened, bookmark.Document);
		Assert.Equal(expectedLine, bookmark.Line);
		Assert.NotEqual(originalLine, bookmark.Line);
	}

	[AvaloniaFact]
	public async Task Navigation_NextPrevious_AcrossDocuments_AndShortcuts()
	{
		using var s = new Session();
		var vm = s.Vm;
		var assembly = await s.LoadSampleAsync();
		var docA = await s.OpenTypeAsync(assembly, "DnSpy.SampleLibrary.TaskBoard");
		int lineA = FindDocumentLine(docA.Text, "BuildReportAsync(");
		Assert.True(vm.ToggleBookmarkAt(docA, lineA, 1));
		var bookmarkA = Assert.Single(vm.Bookmarks.Items);

		var docB = await s.OpenTypeAsync(assembly, "DnSpy.SampleLibrary.WorkItem", forceNewTab: true);
		int lineB = FindDocumentLine(docB.Text, "public string Title");
		Assert.True(vm.ToggleBookmarkAt(docB, lineB, 1));
		Assert.Equal(2, vm.Bookmarks.Items.Count);
		var bookmarkB = vm.Bookmarks.Items[1];

		// Start in doc A before its bookmark: next goes to bookmark A, then across to doc B.
		vm.ActivateDocument(docA);
		docA.CaretLine = 1;
		docA.CaretColumn = 1;
		ForceRender(s.Window);
		Assert.True(await vm.GoToNextBookmarkAsync());
		Assert.Same(docA, vm.ActiveDocument);
		Assert.Equal(bookmarkA.Line, docA.CaretLine);
		Assert.True(await vm.GoToNextBookmarkAsync());
		Assert.Same(docB, vm.ActiveDocument);
		Assert.Equal(bookmarkB.Line, docB.CaretLine);
		Assert.True(await vm.GoToPreviousBookmarkAsync());
		Assert.Same(docA, vm.ActiveDocument);
		Assert.Equal(bookmarkA.Line, docA.CaretLine);

		// F2 / Shift+F2 navigate; Ctrl+K, Ctrl+N / Ctrl+K, Ctrl+P chords navigate too.
		var viewA = s.GetDocumentView(docA);
		viewA.Viewer.Focus();
		docA.CaretLine = 1;
		docA.CaretColumn = 1;
		ForceRender(s.Window);
		s.Window.KeyPress(Key.F2, RawInputModifiers.None, PhysicalKey.F2, null);
		await WaitUntilAsync(() => ReferenceEquals(vm.ActiveDocument, docA) && docA.CaretLine == bookmarkA.Line, "F2 did not go to the next bookmark.");
		s.Window.KeyPress(Key.F2, RawInputModifiers.Shift, PhysicalKey.F2, null);
		await WaitUntilAsync(() => ReferenceEquals(vm.ActiveDocument, docB) && docB.CaretLine == bookmarkB.Line, "Shift+F2 did not go to the previous bookmark.");
		ForceRender(s.Window);
		s.Window.KeyPress(Key.K, RawInputModifiers.Control, PhysicalKey.K, null);
		s.Window.KeyPress(Key.P, RawInputModifiers.Control, PhysicalKey.P, null);
		await WaitUntilAsync(() => ReferenceEquals(vm.ActiveDocument, docA) && docA.CaretLine == bookmarkA.Line, "Ctrl+K, Ctrl+P did not go to the previous bookmark.");
		ForceRender(s.Window);
		docA.CaretLine = 1;
		ForceRender(s.Window);
		s.Window.KeyPress(Key.K, RawInputModifiers.Control, PhysicalKey.K, null);
		s.Window.KeyPress(Key.N, RawInputModifiers.Control, PhysicalKey.N, null);
		await WaitUntilAsync(() => ReferenceEquals(vm.ActiveDocument, docA) && docA.CaretLine == bookmarkA.Line, "Ctrl+K, Ctrl+N did not go to the next bookmark.");
	}

	[AvaloniaFact]
	public async Task PlainF2InEditableCodeViewNavigatesToNextBookmarkInsteadOfRename()
	{
		using var s = new Session();
		var vm = s.Vm;
		var assembly = await s.LoadSampleAsync();
		var docA = await s.OpenTypeAsync(assembly, "DnSpy.SampleLibrary.TaskBoard");
		int line = FindDocumentLine(docA.Text, "BuildReportAsync(");
		Assert.True(vm.ToggleBookmarkAt(docA, line, 1));
		var bookmark = Assert.Single(vm.Bookmarks.Items);

		// Open an editable IL document in the main window so the focused control is the
		// EditableCodeView text editor; plain F2 must still navigate to the next bookmark.
		var editable = await vm.OpenAssemblyIlEditorAsync(assembly);
		Assert.NotNull(editable);
		Assert.True(editable!.IsEditableIl);
		ForceRender(s.Window);
		var editableView = s.Window.GetVisualDescendants().OfType<EditableCodeView>()
			.FirstOrDefault(v => ReferenceEquals(v.DataContext, editable) || v.IsEffectivelyVisible);
		Assert.NotNull(editableView);
		editableView!.FocusEditor();
		ForceRender(s.Window);
		s.Window.KeyPress(Key.F2, RawInputModifiers.None, PhysicalKey.F2, null);
		await WaitUntilAsync(() => ReferenceEquals(vm.ActiveDocument, docA) && docA.CaretLine == bookmark.Line,
			"Plain F2 in the editable code view did not navigate to the next bookmark.");
	}

	[AvaloniaFact]
	public async Task GlyphMargin_RendersBookmarkMarker_AndClickDoubleClickBehave()
	{
		using var s = new Session();
		var vm = s.Vm;
		var assembly = await s.LoadSampleAsync();
		var doc = await s.OpenTypeAsync(assembly, "DnSpy.SampleLibrary.TaskBoard");
		int line = FindDocumentLine(doc.Text, "BuildReportAsync(");
		doc.CaretLine = line;
		doc.CaretColumn = 1;
		ForceRender(s.Window);
		var view = s.GetDocumentView(doc);
		var viewer = view.Viewer;
		byte[] before = CapturePng(s.Window, "bookmarks-glyph-before");

		Assert.True(vm.ToggleBookmarkAt(doc, line, 1));
		var bookmark = Assert.Single(vm.Bookmarks.Items);
		ForceRender(s.Window);

		Assert.Contains(view.BookmarkGlyphMarkers, m => m.Line == line && m.Kind == CodeGlyphKind.BookmarkEnabled);
		Assert.Equal(CodeGlyphKind.BookmarkEnabled, viewer.GetGlyphMarkerAtLine(line)?.Kind);
		Assert.True(viewer.TryShowGlyphTooltip(line));
		Assert.Contains("Bookmark", viewer.ActiveGlyphTooltipText ?? "", StringComparison.OrdinalIgnoreCase);
		viewer.HideGlyphTooltip();
		byte[] after = CapturePng(s.Window, "bookmarks-glyph-enabled");
		Assert.NotEqual(before, after);

		bookmark.Enabled = false;
		ForceRender(s.Window);
		Assert.Equal(CodeGlyphKind.BookmarkDisabled, viewer.GetGlyphMarkerAtLine(line)?.Kind);
		byte[] disabled = CapturePng(s.Window, "bookmarks-glyph-disabled");
		Assert.NotEqual(after, disabled);
		bookmark.Enabled = true;
		ForceRender(s.Window);

		// Single click on a bookmark-only glyph selects the bookmark without removing it.
		var origin = viewer.TranslatePoint(new Point(0, 0), s.Window) ?? throw new InvalidOperationException("CodeView not in visual tree.");
		var glyphPoint = origin + viewer.GetGlyphMarginPoint(line);
		vm.Bookmarks.SelectedItem = null;
		s.Window.MouseDown(glyphPoint, MouseButton.Left, RawInputModifiers.None);
		s.Window.MouseUp(glyphPoint, MouseButton.Left, RawInputModifiers.None);
		ForceRender(s.Window);
		Assert.Same(bookmark, vm.Bookmarks.SelectedItem);
		Assert.Single(vm.Bookmarks.Items);

		// Double-click goes to the bookmark line. Retry once or twice under heavy parallel
		// load, where the time between the two presses can exceed the double-click interval.
		bool navigated = false;
		for (int attempt = 0; attempt < 3 && !navigated; attempt++)
		{
			// Move the caret to a nearby visible line (not line 1, which would scroll
			// the bookmark glyph out of the viewport) and recompute its screen point.
			doc.CaretLine = bookmark.Line + 1;
			doc.CaretColumn = 1;
			ForceRender(s.Window);
			glyphPoint = origin + viewer.GetGlyphMarginPoint(line);
			s.Window.MouseDown(glyphPoint, MouseButton.Left, RawInputModifiers.None);
			s.Window.MouseUp(glyphPoint, MouseButton.Left, RawInputModifiers.None);
			s.Window.MouseDown(glyphPoint, MouseButton.Left, RawInputModifiers.None);
			s.Window.MouseUp(glyphPoint, MouseButton.Left, RawInputModifiers.None);
			try
			{
				await WaitUntilAsync(() => doc.CaretLine == bookmark.Line, "Double-click on the bookmark glyph did not navigate.", 2000);
				navigated = true;
			}
			catch (TimeoutException)
			{
				// retry with a fresh double-click
			}
		}
		Assert.True(navigated, "Double-click on the bookmark glyph did not navigate.");
		Assert.Contains(view.BookmarkGlyphMarkers, m => m.Line == bookmark.Line);
	}

	[AvaloniaFact]
	public async Task BookmarksPanel_ListsActivatesEditsDisablesAndRemoves()
	{
		using var s = new Session();
		var vm = s.Vm;
		var assembly = await s.LoadSampleAsync();
		var docA = await s.OpenTypeAsync(assembly, "DnSpy.SampleLibrary.TaskBoard");
		int lineA = FindDocumentLine(docA.Text, "BuildReportAsync(");
		vm.ToggleBookmarkAt(docA, lineA, 1);
		var bookmarkA = vm.Bookmarks.Items[0];

		var docB = await s.OpenTypeAsync(assembly, "DnSpy.SampleLibrary.WorkItem", forceNewTab: true);
		int lineB = FindDocumentLine(docB.Text, "public string Title");
		vm.ToggleBookmarkAt(docB, lineB, 1);
		var bookmarkB = vm.Bookmarks.Items[1];

		vm.ShowBottomDock(BottomDockTab.Bookmarks);
		ForceRender(s.Window);
		Assert.Equal(BottomDockTab.Bookmarks, vm.SelectedBottomTab);
		Assert.True(vm.IsBookmarksTabActive);
		var panel = s.Window.GetVisualDescendants().OfType<BookmarksPanelView>().First();
		Assert.True(panel.IsVisible);
		Assert.Equal(2, panel.ListControl.ItemCount);
		Assert.Equal(2, vm.Bookmarks.Count);
		Assert.Contains("TaskBoard.cs", bookmarkA.LocationText);
		Assert.Contains("WorkItem.cs", bookmarkB.LocationText);
		Assert.False(string.IsNullOrWhiteSpace(bookmarkA.ModuleText));
		CapturePng(s.Window, "bookmarks-panel");

		// Editable Name/Labels persist immediately to the profile.
		bookmarkB.Name = "Work item title";
		bookmarkB.LabelsText = "model, important";
		Assert.Equal("Work item title", vm.SettingsService.Current.Bookmarks[1].Name);
		Assert.Equal(new[] { "model", "important" }, vm.SettingsService.Current.Bookmarks[1].Labels);

		// Double-click/Enter/context Go To: Enter on the selected row activates it.
		vm.ActivateDocument(docA);
		vm.Bookmarks.SelectedItem = bookmarkB;
		panel.ListControl.Focus();
		ForceRender(s.Window);
		Assert.True(panel.ListControl.IsFocused, "Bookmarks list did not receive keyboard focus.");
		s.Window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
		await WaitUntilAsync(() => ReferenceEquals(vm.ActiveDocument, docB) && docB.CaretLine == bookmarkB.Line,
			"Enter on the bookmarks list did not activate the bookmark.");

		// Context menu exposes Go To / Enable/Disable / Remove commands and Go To works.
		panel.ListControl.ContextMenu = panel.BuildBookmarkContextMenu(bookmarkA);
		var contextMenu = panel.BuildBookmarkContextMenu(bookmarkA);
		var headers = contextMenu.Items.OfType<MenuItem>().Select(i => i.Header?.ToString() ?? "").ToList();
		Assert.Contains("Go To", headers);
		Assert.Contains("Disable", headers);
		Assert.Contains("Remove Bookmark", headers);
		vm.ActivateDocument(docB);
		vm.Bookmarks.SelectedItem = bookmarkA;
		var goTo = contextMenu.Items.OfType<MenuItem>().First(i => (i.Header?.ToString() ?? "") == "Go To");
		goTo.Command!.Execute(null);
		await WaitUntilAsync(() => ReferenceEquals(vm.ActiveDocument, docA) && docA.CaretLine == bookmarkA.Line,
			"Context menu Go To did not activate the bookmark.");

		// Disabling a bookmark changes its glyph and skips it during navigation.
		bookmarkA.Enabled = false;
		ForceRender(s.Window);
		var viewA = s.GetDocumentView(docA);
		Assert.Equal(CodeGlyphKind.BookmarkDisabled, viewA.Viewer.GetGlyphMarkerAtLine(bookmarkA.Line)?.Kind);
		docA.CaretLine = 1;
		docA.CaretColumn = 1;
		ForceRender(s.Window);
		Assert.True(await vm.GoToNextBookmarkAsync());
		Assert.Same(docB, vm.ActiveDocument);
		Assert.Equal(bookmarkB.Line, docB.CaretLine);

		// Remove selected via panel command; clear all via command.
		vm.Bookmarks.SelectedItem = bookmarkB;
		Assert.True(vm.RemoveSelectedBookmarkCommand.CanExecute(null));
		vm.RemoveSelectedBookmarkCommand.Execute(null);
		Assert.Single(vm.Bookmarks.Items);
		Assert.Same(bookmarkA, vm.Bookmarks.Items[0]);
		Assert.Null(bookmarkB.Document);
		Assert.Single(vm.SettingsService.Current.Bookmarks);

		vm.RemoveAllBookmarksCommand.Execute(null);
		Assert.Empty(vm.Bookmarks.Items);
		Assert.Empty(vm.SettingsService.Current.Bookmarks);
		ForceRender(s.Window);
		Assert.Empty(viewA.BookmarkGlyphMarkers);
		Assert.Null(viewA.Viewer.GetGlyphMarkerAtLine(bookmarkA.Line));
	}

	[AvaloniaFact]
	public async Task CodeContextMenu_ExposesBookmarkActions_AndCodeViewRendersCombinedGlyphs()
	{
		using var s = new Session();
		var vm = s.Vm;
		var assembly = await s.LoadSampleAsync();
		var doc = await s.OpenTypeAsync(assembly, "DnSpy.SampleLibrary.TaskBoard");
		int line = FindDocumentLine(doc.Text, "BuildReportAsync(");
		doc.CaretLine = line;
		doc.CaretColumn = 1;
		ForceRender(s.Window);
		var view = s.GetDocumentView(doc);
		view.RefreshContextMenuState();
		var menu = view.Viewer.ContextMenu!;
		var headers = menu.Items.OfType<MenuItem>().Select(i => i.Header?.ToString() ?? "").ToList();
		Assert.Contains("Add Bookmark", headers);
		Assert.Contains("Next Bookmark", headers);
		Assert.Contains("Previous Bookmark", headers);
		Assert.Contains("Remove All Bookmarks in Document", headers);
		Assert.Contains("Bookmarks", headers);

		Assert.True(view.ToggleBookmarkAtContextLine());
		ForceRender(s.Window);
		view.RefreshContextMenuState();
		var toggleItem = menu.Items.OfType<MenuItem>().First(m => m.Name == "BookmarkToggleItem");
		var removeItem = menu.Items.OfType<MenuItem>().First(m => m.Name == "BookmarkRemoveItem");
		Assert.Equal("Remove Bookmark", toggleItem.Header);
		Assert.True(removeItem.IsVisible);
		Assert.True(removeItem.IsEnabled);
		Assert.True(view.RemoveBookmarkAtContextLine());
		Assert.Empty(vm.Bookmarks.Items);

		// CodeView accepts breakpoint and bookmark glyphs on the same line and exposes both.
		var host = new Window { Width = 640, Height = 320 };
		var viewer = new CodeView
		{
			Document = DnSpy.Core.Text.HighlightedDocument.Create("line one\nline two\nline three", DnSpy.Core.Text.CodeLanguage.CSharp),
			WordWrap = false,
			GlyphMarkers = new[]
			{
				new CodeGlyphMarker(2, CodeGlyphKind.BreakpointEnabled, "breakpoint"),
				new CodeGlyphMarker(2, CodeGlyphKind.BookmarkEnabled, "bookmark"),
			},
		};
		host.Content = viewer;
		try
		{
			host.Show();
			ForceRender(host);
			var both = viewer.GetGlyphMarkersAtLine(2);
			Assert.Equal(2, both.Count);
			Assert.Contains(both, m => m.Kind == CodeGlyphKind.BreakpointEnabled);
			Assert.Contains(both, m => m.Kind == CodeGlyphKind.BookmarkEnabled);
			var frame = host.CaptureRenderedFrame();
			Assert.NotNull(frame);
		}
		finally
		{
			try { host.Close(); } catch { }
			Dispatcher.UIThread.RunJobs();
		}
	}

	[AvaloniaFact]
	public async Task BookmarksSettingsPage_TogglesSyntaxHighlight()
	{
		using var s = new Session();
		var vm = s.Vm;
		var assembly = await s.LoadSampleAsync();
		var doc = await s.OpenTypeAsync(assembly, "DnSpy.SampleLibrary.TaskBoard");
		var dialog = new SettingsDialog(vm);
		Assert.Contains("bookmarks.general", dialog.PageKeys);
		Assert.True(dialog.SelectCategoryByKey("bookmarks.general"));
		Assert.Equal("bookmarks.general", dialog.CurrentPageKey);
		Assert.True(dialog.WorkingSettings.BookmarksSyntaxHighlight);
		dialog.WorkingSettings.BookmarksSyntaxHighlight = false;
		Assert.True(dialog.SaveSettings());
		Assert.False(vm.Bookmarks.SyntaxHighlight);
		Assert.False(vm.SettingsService.Current.BookmarksSyntaxHighlight);
		Assert.NotNull(doc);
		ForceRender(s.Window);
	}

	[Fact]
	public void BookmarkPanel_AddAppliesDisplayOptions_QuotedFiltersAndRemoveForDocumentSelection()
	{
		string profile = Path.Combine(Path.GetTempPath(), "dnspy-next-bookmarks-unit-" + Guid.NewGuid().ToString("N"));
		try
		{
			var settings = new SettingsService(profile);
			settings.Load();
			var panel = new BookmarkPanelViewModel(settings);
			panel.Initialize(settings.Current);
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
				HighlightedDocument.Create("class C {}", CodeLanguage.CSharp),
				TimeSpan.Zero);

			BookmarkEntry Make(string name, string labels, int token) => new()
			{
				Id = Guid.NewGuid().ToString("N"),
				AssemblyPath = "/tmp/tear/Alpha.dll",
				ModuleName = "Alpha.dll",
				Token = token,
				DocumentKey = "alpha",
				DocumentTitle = "Alpha.cs",
				Line = 1,
				Column = 1,
				Name = name,
				LabelsText = labels,
			};

			panel.ShowTokens = false;
			var a = Make("Alpha report", "hot fix, review", 0x06000001);
			panel.Add(a, doc);
			Assert.False(a.ShowTokens);
			Assert.DoesNotContain("@0x", a.LocationText);
			var b = Make("Beta", "backend", 0x06000002);
			var c = Make("hot fix notes", "misc", 0x06000003);
			panel.Add(b, doc);
			panel.Add(c, doc);

			panel.FilterText = "-l \"hot fix\"";
			Assert.Equal(new[] { "Alpha report" }, panel.FilteredItems.Select(e => e.Name).ToArray());
			panel.FilterText = "-n! \"Beta\"";
			Assert.Equal(new[] { "Alpha report", "hot fix notes" }, panel.FilteredItems.Select(e => e.Name).ToArray());

			panel.FilterText = "";
			panel.SetFilteredSelection(new[] { a, c });
			Assert.Equal(2, panel.SelectedItems.Count);
			panel.RemoveForDocument(doc);
			Assert.Empty(panel.Items);
			Assert.Empty(panel.SelectedItems);
			Assert.Null(panel.SelectedItem);
		}
		finally
		{
			try { if (Directory.Exists(profile)) Directory.Delete(profile, recursive: true); } catch { }
		}
	}
}

