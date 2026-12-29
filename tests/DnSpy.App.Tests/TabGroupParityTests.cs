using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DnSpy.App.Services;
using DnSpy.App.ViewModels;
using DnSpy.App.Views;
using DnSpy.Core;
using Xunit;

namespace DnSpy.App.Tests;

public sealed class TabGroupParityTests
{
    private static string SampleAssemblyPath => typeof(DnSpy.SampleLibrary.TaskBoard).Assembly.Location;

    private sealed class Session : IDisposable
    {
        public string ProfileDirectory { get; }
        public HeadlessDialogService Dialogs { get; }
        public MainWindowViewModel Vm { get; }
        public MainWindow Window { get; }

        public Session()
        {
            ProfileDirectory = Path.Combine(Path.GetTempPath(), "dnspy-next-tabgroups-" + Guid.NewGuid().ToString("N"));
            Dialogs = new HeadlessDialogService();
            Vm = new MainWindowViewModel(new SettingsService(ProfileDirectory), Dialogs);
            Window = new MainWindow { DataContext = Vm, Width = 1360, Height = 860 };
            Window.Show();
            Dispatcher.UIThread.RunJobs();
        }

        public async Task<LoadedAssembly> LoadSampleAsync()
        {
            Assert.True(await Vm.OpenAssemblyAsync(SampleAssemblyPath, showErrors: false));
            Dispatcher.UIThread.RunJobs();
            return Vm.Workspace.Assemblies.Single();
        }

        public void Dispose()
        {
            try { Window.Close(); } catch { }
            Dispatcher.UIThread.RunJobs();
            try { if (Directory.Exists(ProfileDirectory)) Directory.Delete(ProfileDirectory, true); } catch { }
        }
    }

    private static async Task WaitUntilAsync(Func<bool> condition, int timeoutMs = 5000)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        while (!condition() && Environment.TickCount64 < deadline)
        {
            await Task.Delay(5);
            Dispatcher.UIThread.RunJobs();
        }
        Assert.True(condition(), "Condition was not met before timeout.");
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
        var dir = Path.Combine(Path.GetTempPath(), "dnspy-next-headless-tests");
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, name + ".png");
        frame!.Save(path, Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
        var bytes = File.ReadAllBytes(path);
        Assert.True(bytes.Length > 5_000, $"Rendered frame '{name}' looks empty ({bytes.Length} bytes).");
        return bytes;
    }

    private static string HeaderText(object? header) => (header?.ToString() ?? "").Replace("_", "");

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

    private static async Task<(LoadedAssembly Assembly, CodeDocumentViewModel Doc1, CodeDocumentViewModel Doc2)> OpenTwoTabsAsync(Session session)
    {
        var assembly = await session.LoadSampleAsync();
        if (session.Vm.Explorer.Roots.FirstOrDefault() is { } root)
        {
            root.ExpandAndLoad();
            var module = root.Children.FirstOrDefault(c => !c.IsPlaceholder && c.Node.Kind == AssemblyNodeKind.Folder && c.Node.Name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase));
            module?.ExpandAndLoad();
            var ns = module?.Children.FirstOrDefault(c => !c.IsPlaceholder && c.Node.Kind == AssemblyNodeKind.Namespace && c.Node.FullName == "DnSpy.SampleLibrary");
            ns?.ExpandAndLoad();
        }
        var taskBoard = assembly.FindTypeNode("DnSpy.SampleLibrary.TaskBoard")!;
        var workItem = assembly.FindTypeNode("DnSpy.SampleLibrary.WorkItem")!;
        var doc1 = (await session.Vm.OpenEntityAsync(assembly, taskBoard, DecompilerLanguage.CSharp))!;
        var doc2 = (await session.Vm.OpenEntityAsync(assembly, workItem, DecompilerLanguage.CSharp, forceNewTab: true))!;
        ForceRender(session.Window);
        return (assembly, doc1, doc2);
    }

    [AvaloniaFact]
    public async Task ThreeTabGroups_RenderMoveAndMerge()
    {
        using var s = new Session();
        var (_, doc1, doc2) = await OpenTwoTabsAsync(s);
        s.Vm.NewHorizontalTabGroupCommand.Execute(null);
        ForceRender(s.Window);
        s.Vm.NewVerticalTabGroupCommand.Execute(null);
        ForceRender(s.Window);
        Assert.Equal(3, s.Vm.TabGroups.Count);
        var grid = s.Window.GetVisualDescendants().OfType<Grid>().First(g => g.Name == "TabGroupGrid");
        Assert.Equal(5, grid.ColumnDefinitions.Count);
        Assert.True(s.Vm.NewHorizontalTabGroupCommand.CanExecute(null));

        var activeDoc = s.Vm.ActiveDocument!;
        s.Vm.MoveToPreviousTabGroupCommand.Execute(null);
        ForceRender(s.Window);
        Assert.Contains(activeDoc, s.Vm.ActiveTabGroup.Documents);

        s.Vm.MergeAllTabGroupsCommand.Execute(null);
        ForceRender(s.Window);
        Assert.Single(s.Vm.TabGroups);
        Assert.Contains(doc1, s.Vm.AllDocuments);
        Assert.Contains(doc2, s.Vm.AllDocuments);
        Assert.Contains(activeDoc, s.Vm.AllDocuments);
    }

    [AvaloniaFact]
    public async Task PointerDrag_CrossesTabGroups()
    {
        using var s = new Session();
        var (_, doc1, doc2) = await OpenTwoTabsAsync(s);
        s.Vm.NewVerticalTabGroupCommand.Execute(null);
        ForceRender(s.Window);
        var group1 = s.Vm.TabGroups[0];
        var group2 = s.Vm.TabGroups[1];
        Assert.Contains(doc1, group1.Documents);
        Assert.Contains(doc2, group2.Documents);

        var buttons = s.Window.GetVisualDescendants().OfType<Button>()
            .Where(b => b.IsVisible && b.Classes.Contains("tab") && b.DataContext is CodeDocumentViewModel)
            .ToList();
        var first = buttons.First(b => ReferenceEquals(b.DataContext, doc1));
        var second = buttons.First(b => ReferenceEquals(b.DataContext, doc2));
        var firstOrigin = first.TranslatePoint(new Point(0, 0), s.Window)!.Value;
        var secondOrigin = second.TranslatePoint(new Point(0, 0), s.Window)!.Value;
        var start = firstOrigin + new Point(first.Bounds.Width / 2, first.Bounds.Height / 2);
        var end = secondOrigin + new Point(second.Bounds.Width / 2, second.Bounds.Height / 2);
        s.Window.MouseDown(start, MouseButton.Left, RawInputModifiers.None);
        s.Window.MouseMove(new Point((start.X + end.X) / 2, (start.Y + end.Y) / 2), RawInputModifiers.LeftMouseButton);
        s.Window.MouseMove(end, RawInputModifiers.LeftMouseButton);
        s.Window.MouseUp(end, MouseButton.Left, RawInputModifiers.None);
        ForceRender(s.Window);
        Assert.True(s.Vm.StatusMessage.Contains("Moved tab", StringComparison.Ordinal), s.Vm.StatusMessage);
        Assert.Same(s.Vm.FindTabGroupForDocument(doc1), s.Vm.FindTabGroupForDocument(doc2));
        Assert.Single(s.Vm.TabGroups);
        Assert.Contains(doc1, s.Vm.TabGroups[0].Documents);
        Assert.Contains(doc2, s.Vm.TabGroups[0].Documents);
        Assert.Same(doc1, s.Vm.ActiveDocument);
    }

    [AvaloniaFact]
    public async Task WindowMenuAndTabContext_ExposeBaselineTabGroupCommands()
    {
        using var s = new Session();
        await OpenTwoTabsAsync(s);
        ForceRender(s.Window);

        var menu = s.Window.GetVisualDescendants().OfType<Menu>().First();
        var windowMenu = menu.Items.OfType<MenuItem>().First(i => HeaderText(i.Header) == "Window");
        foreach (var header in new[]
        {
            "New Horizontal Tab Group", "New Vertical Tab Group", "Move to Next Tab Group",
            "Move to Previous Tab Group", "Close Tab Group", "Merge All Tab Groups", "Close All Tabs",
        })
        {
            Assert.NotNull(FindMenuItem(windowMenu, header));
        }

        var tab = s.Window.GetVisualDescendants().OfType<Button>()
            .First(b => b.Classes.Contains("tab") && b.DataContext is CodeDocumentViewModel);
        Assert.NotNull(tab.ContextMenu);
        var headers = tab.ContextMenu!.Items.OfType<MenuItem>().Select(i => HeaderText(i.Header)).ToList();
        foreach (var header in new[]
        {
            "New Horizontal Tab Group", "New Vertical Tab Group", "Move to Next Tab Group",
            "Close Tab Group", "Merge All Tab Groups", "Close All Tabs",
        })
        {
            Assert.Contains(header, headers);
        }
    }

    [AvaloniaFact]
    public async Task NewHorizontalTabGroup_CreatesRealTwoGroupSplit_WithIndependentStripsAndPanes()
    {
        using var s = new Session();
        var (_, doc1, doc2) = await OpenTwoTabsAsync(s);

        s.Vm.NewHorizontalTabGroupCommand.Execute(null);
        ForceRender(s.Window);

        Assert.Equal(2, s.Vm.TabGroups.Count);
        Assert.True(s.Vm.HasSecondaryTabGroup);
        Assert.Equal(TabGroupOrientation.Horizontal, s.Vm.TabGroupOrientation);
        Assert.True(s.Vm.IsHorizontalTabGroups);
        var primary = s.Vm.PrimaryTabGroup!;
        var secondary = s.Vm.SecondaryTabGroup!;
        Assert.Same(doc1, primary.ActiveDocument);
        Assert.Same(doc2, secondary.ActiveDocument);
        Assert.Same(secondary, s.Vm.ActiveTabGroup);
        Assert.Same(doc2, s.Vm.ActiveDocument);
        Assert.Single(primary.Documents);
        Assert.Single(secondary.Documents);

        var grid = s.Window.GetVisualDescendants().OfType<Grid>().First(g => g.Name == "TabGroupGrid");
        Assert.Equal(3, grid.RowDefinitions.Count);
        Assert.Single(grid.ColumnDefinitions);
        Assert.Contains(s.Window.GetVisualDescendants().OfType<GridSplitter>(), sp => sp.Name == "TabGroupSplitter" && sp.IsVisible);

        var visibleTabButtons = s.Window.GetVisualDescendants().OfType<Button>()
            .Where(b => b.IsVisible && b.Classes.Contains("tab") && b.DataContext is CodeDocumentViewModel)
            .ToList();
        Assert.Equal(2, visibleTabButtons.Count);
        var visibleViews = s.Window.GetVisualDescendants().OfType<CodeDocumentView>()
            .Where(v => v.IsVisible)
            .ToList();
        Assert.Equal(2, visibleViews.Count);
        Assert.Contains(visibleViews, v => ReferenceEquals(v.DataContext, doc1));
        Assert.Contains(visibleViews, v => ReferenceEquals(v.DataContext, doc2));
        CapturePng(s.Window, "tab-groups-horizontal");
    }

    [AvaloniaFact]
    public async Task NewVerticalTabGroup_SplitsSideBySide_AndCanSwitchOrientation()
    {
        using var s = new Session();
        await OpenTwoTabsAsync(s);

        s.Vm.NewVerticalTabGroupCommand.Execute(null);
        ForceRender(s.Window);
        Assert.Equal(2, s.Vm.TabGroups.Count);
        Assert.Equal(TabGroupOrientation.Vertical, s.Vm.TabGroupOrientation);
        var grid = s.Window.GetVisualDescendants().OfType<Grid>().First(g => g.Name == "TabGroupGrid");
        Assert.Single(grid.RowDefinitions);
        Assert.Equal(3, grid.ColumnDefinitions.Count);
        CapturePng(s.Window, "tab-groups-vertical");

        s.Vm.UseHorizontalTabGroupsCommand.Execute(null);
        ForceRender(s.Window);
        Assert.Equal(TabGroupOrientation.Horizontal, s.Vm.TabGroupOrientation);
        grid = s.Window.GetVisualDescendants().OfType<Grid>().First(g => g.Name == "TabGroupGrid");
        Assert.Equal(3, grid.RowDefinitions.Count);
        Assert.Single(grid.ColumnDefinitions);
        CapturePng(s.Window, "tab-groups-vertical-switched-horizontal");
    }

    [AvaloniaFact]
    public async Task SplitGroups_HaveIndependentActiveDocuments_AndExplorerSync()
    {
        using var s = new Session();
        var (_, doc1, doc2) = await OpenTwoTabsAsync(s);
        s.Vm.NewVerticalTabGroupCommand.Execute(null);
        ForceRender(s.Window);

        var primary = s.Vm.PrimaryTabGroup!;
        var secondary = s.Vm.SecondaryTabGroup!;
        Assert.True(doc1.IsActive);
        Assert.True(doc2.IsActive);

        s.Vm.ActivateDocument(doc1);
        ForceRender(s.Window);
        Assert.Same(primary, s.Vm.ActiveTabGroup);
        Assert.Same(doc1, s.Vm.ActiveDocument);
        Assert.Same(doc1, primary.ActiveDocument);
        Assert.Same(doc2, secondary.ActiveDocument);
        Assert.True(doc1.IsActive);
        Assert.True(doc2.IsActive);
        Assert.Equal(doc1.Node!.Token, s.Vm.Explorer.SelectedNode!.Node.Token);

        s.Vm.ActivateDocument(doc2);
        ForceRender(s.Window);
        Assert.Same(secondary, s.Vm.ActiveTabGroup);
        Assert.Same(doc2, s.Vm.ActiveDocument);
        Assert.Same(doc2, secondary.ActiveDocument);
        Assert.Same(doc1, primary.ActiveDocument);
        Assert.Equal(doc2.Node!.Token, s.Vm.Explorer.SelectedNode!.Node.Token);
    }

    [AvaloniaFact]
    public async Task MoveToNextAndPreviousGroup_MovesActiveTab_AndPreservesDocumentState()
    {
        using var s = new Session();
        var (_, doc1, doc2) = await OpenTwoTabsAsync(s);
        var originalText = doc2.Text;
        doc2.CaretLine = 7;
        doc2.CaretColumn = 3;
        doc2.ScrollOffset = 42;

        s.Vm.NewHorizontalTabGroupCommand.Execute(null);
        ForceRender(s.Window);
        var primary = s.Vm.PrimaryTabGroup!;
        var secondary = s.Vm.SecondaryTabGroup!;
        Assert.Same(secondary, s.Vm.ActiveTabGroup);
        Assert.Same(doc2, secondary.ActiveDocument);

        // Move active tab from secondary back to previous group; empty secondary collapses.
        s.Vm.MoveToPreviousTabGroupCommand.Execute(null);
        ForceRender(s.Window);
        Assert.Single(s.Vm.TabGroups);
        Assert.Same(primary, s.Vm.PrimaryTabGroup);
        Assert.False(s.Vm.HasSecondaryTabGroup);
        Assert.Contains(doc1, primary.Documents);
        Assert.Contains(doc2, primary.Documents);
        Assert.Same(doc2, primary.ActiveDocument);
        Assert.Same(doc2, s.Vm.ActiveDocument);
        Assert.Equal(originalText, doc2.Text);
        Assert.Equal(7, doc2.CaretLine);
        Assert.Equal(3, doc2.CaretColumn);
        Assert.Equal(42, doc2.ScrollOffset);

        // Split again and move active tab forward into the new group.
        s.Vm.NewVerticalTabGroupCommand.Execute(null);
        ForceRender(s.Window);
        Assert.Equal(2, s.Vm.TabGroups.Count);
        var newSecondary = s.Vm.SecondaryTabGroup!;
        Assert.Same(doc2, newSecondary.ActiveDocument);
        Assert.Same(newSecondary, s.Vm.ActiveTabGroup);

        s.Vm.ActivateDocument(doc1);
        ForceRender(s.Window);
        s.Vm.MoveToNextTabGroupCommand.Execute(null);
        ForceRender(s.Window);
        // Moving the only tab out of the primary group collapses that now-empty group.
        Assert.Single(s.Vm.TabGroups);
        Assert.Same(newSecondary, s.Vm.PrimaryTabGroup);
        Assert.Contains(doc1, newSecondary.Documents);
        Assert.Same(doc1, newSecondary.ActiveDocument);
        Assert.Same(doc1, s.Vm.ActiveDocument);
    }

    [AvaloniaFact]
    public async Task MovingTab_PreservesNavigationHistory()
    {
        using var s = new Session();
        var assembly = await s.LoadSampleAsync();
        var taskBoard = assembly.FindTypeNode("DnSpy.SampleLibrary.TaskBoard")!;
        var workItem = assembly.FindTypeNode("DnSpy.SampleLibrary.WorkItem")!;

        // Open TaskBoard, then open WorkItem in the same tab so WorkItem's back stack points to TaskBoard.
        await s.Vm.OpenEntityAsync(assembly, taskBoard, DecompilerLanguage.CSharp);
        var workItemDoc = (await s.Vm.OpenEntityAsync(assembly, workItem, DecompilerLanguage.CSharp))!;
        // Add a second tab via New Tab (clone) so TaskBoard isn't already open under its canonical key.
        s.Vm.NewTabCommand.Execute(null);
        Assert.Equal(2, s.Vm.Documents.Count);
        s.Vm.ActivateDocument(workItemDoc);
        ForceRender(s.Window);
        Assert.True(s.Vm.GoBackCommand.CanExecute(null));

        s.Vm.NewVerticalTabGroupCommand.Execute(null);
        ForceRender(s.Window);
        var secondary = s.Vm.SecondaryTabGroup!;
        Assert.Same(workItemDoc, secondary.ActiveDocument);
        Assert.Same(workItemDoc, s.Vm.ActiveDocument);
        Assert.True(s.Vm.GoBackCommand.CanExecute(null), "Navigation history must survive moving a tab to a new group.");

        s.Vm.GoBackCommand.Execute(null);
        await WaitUntilAsync(() => s.Vm.ActiveDocument is { } d && d.Text.Contains("class TaskBoard", StringComparison.Ordinal));
        Assert.Same(secondary, s.Vm.ActiveTabGroup);
        Assert.Single(secondary.Documents);
        Assert.Contains("class TaskBoard", s.Vm.ActiveDocument!.Text);
    }

    [AvaloniaFact]
    public async Task CloseTabGroup_AndClosingLastTabOfGroup_RemovesEmptyGroup()
    {
        using var s = new Session();
        var (_, doc1, doc2) = await OpenTwoTabsAsync(s);
        s.Vm.NewHorizontalTabGroupCommand.Execute(null);
        ForceRender(s.Window);
        var primary = s.Vm.PrimaryTabGroup!;
        var secondary = s.Vm.SecondaryTabGroup!;

        // Active group is secondary; closing the tab group closes its tabs and collapses to primary.
        s.Vm.CloseTabGroupCommand.Execute(null);
        ForceRender(s.Window);
        Assert.Single(s.Vm.TabGroups);
        Assert.Same(primary, s.Vm.PrimaryTabGroup);
        Assert.Single(primary.Documents);
        Assert.Same(doc1, primary.ActiveDocument);
        Assert.Same(primary, s.Vm.ActiveTabGroup);

        // Reopen a split with two tabs in primary, then close the only tab of the secondary group directly.
        var assembly = s.Vm.Workspace.Assemblies.Single();
        var taskBoard = assembly.FindTypeNode("DnSpy.SampleLibrary.TaskBoard")!;
        await s.Vm.OpenEntityAsync(assembly, taskBoard, DecompilerLanguage.CSharp, forceNewTab: true);
        ForceRender(s.Window);
        s.Vm.NewVerticalTabGroupCommand.Execute(null);
        ForceRender(s.Window);
        Assert.Equal(2, s.Vm.TabGroups.Count);
        var newSecondary = s.Vm.SecondaryTabGroup!;
        var moved = newSecondary.ActiveDocument!;
        s.Vm.CloseDocument(moved);
        ForceRender(s.Window);
        Assert.Single(s.Vm.TabGroups);
        Assert.DoesNotContain(moved, s.Vm.AllDocuments);
        Assert.Contains(doc1, s.Vm.AllDocuments);
    }

    [AvaloniaFact]
    public async Task MergeAllTabGroups_MergesIntoSingleGroup_PreservingTabsAndActiveGroup()
    {
        using var s = new Session();
        var (_, doc1, doc2) = await OpenTwoTabsAsync(s);
        s.Vm.NewHorizontalTabGroupCommand.Execute(null);
        ForceRender(s.Window);
        var primary = s.Vm.PrimaryTabGroup!;
        var secondary = s.Vm.SecondaryTabGroup!;
        Assert.Equal(2, s.Vm.TabGroups.Count);
        Assert.Same(doc2, secondary.ActiveDocument);

        // Make primary the active group so merge targets it.
        s.Vm.ActivateDocument(doc1);
        ForceRender(s.Window);
        s.Vm.MergeAllTabGroupsCommand.Execute(null);
        ForceRender(s.Window);
        Assert.Single(s.Vm.TabGroups);
        Assert.Same(primary, s.Vm.PrimaryTabGroup);
        Assert.Equal(2, primary.Documents.Count);
        Assert.Contains(doc1, primary.Documents);
        Assert.Contains(doc2, primary.Documents);
        Assert.Same(doc1, primary.ActiveDocument);
        Assert.Same(doc1, s.Vm.ActiveDocument);
    }

    [AvaloniaFact]
    public async Task CloseAllTabs_ClosesEveryGroup_AndReturnsToSingleWelcomeGroup()
    {
        using var s = new Session();
        await OpenTwoTabsAsync(s);
        s.Vm.NewHorizontalTabGroupCommand.Execute(null);
        ForceRender(s.Window);
        Assert.Equal(2, s.Vm.TabGroups.Count);

        s.Vm.CloseAllTabsCommand.Execute(null);
        ForceRender(s.Window);
        Assert.Single(s.Vm.TabGroups);
        Assert.Empty(s.Vm.AllDocuments);
        Assert.Empty(s.Vm.Documents);
        Assert.Null(s.Vm.ActiveDocument);
        Assert.True(s.Vm.IsWelcomeVisible);
        Assert.False(s.Vm.HasSecondaryTabGroup);
    }

    [AvaloniaFact]
    public async Task ReorderDocument_AndPointerDrag_MoveTabsWithoutChangingActiveDocument()
    {
        using var s = new Session();
        var assembly = await s.LoadSampleAsync();
        var taskBoard = assembly.FindTypeNode("DnSpy.SampleLibrary.TaskBoard")!;
        var workItem = assembly.FindTypeNode("DnSpy.SampleLibrary.WorkItem")!;
        var repository = assembly.FindTypeNode("DnSpy.SampleLibrary.ITaskRepository")!;
        var doc1 = (await s.Vm.OpenEntityAsync(assembly, taskBoard, DecompilerLanguage.CSharp))!;
        var doc2 = (await s.Vm.OpenEntityAsync(assembly, workItem, DecompilerLanguage.CSharp, forceNewTab: true))!;
        var doc3 = (await s.Vm.OpenEntityAsync(assembly, repository, DecompilerLanguage.CSharp, forceNewTab: true))!;
        ForceRender(s.Window);
        Assert.Equal(new[] { doc1, doc2, doc3 }, s.Vm.Documents.ToArray());
        Assert.Same(doc3, s.Vm.ActiveDocument);

        // Equivalent API used by the drag/drop route.
        Assert.True(s.Vm.ReorderDocument(doc1, 2));
        ForceRender(s.Window);
        Assert.Equal(new[] { doc2, doc3, doc1 }, s.Vm.Documents.ToArray());
        Assert.Same(doc3, s.Vm.ActiveDocument);
        Assert.True(doc3.IsActive);
        Assert.False(doc1.IsActive);

        // Restore order and perform a real pointer drag from the first tab to the second tab.
        Assert.True(s.Vm.ReorderDocument(doc1, 0));
        ForceRender(s.Window);
        Assert.Equal(new[] { doc1, doc2, doc3 }, s.Vm.Documents.ToArray());

        var buttons = s.Window.GetVisualDescendants().OfType<Button>()
            .Where(b => b.IsVisible && b.Classes.Contains("tab") && b.DataContext is CodeDocumentViewModel)
            .ToList();
        var first = buttons.First(b => ReferenceEquals(b.DataContext, doc1));
        var second = buttons.First(b => ReferenceEquals(b.DataContext, doc2));
        var firstOrigin = first.TranslatePoint(new Point(0, 0), s.Window)!.Value;
        var secondOrigin = second.TranslatePoint(new Point(0, 0), s.Window)!.Value;
        var start = firstOrigin + new Point(first.Bounds.Width / 2, first.Bounds.Height / 2);
        var end = secondOrigin + new Point(second.Bounds.Width / 2, second.Bounds.Height / 2);
        var mid = new Point((start.X + end.X) / 2, (start.Y + end.Y) / 2);

        s.Window.MouseDown(start, MouseButton.Left, RawInputModifiers.None);
        s.Window.MouseMove(mid, RawInputModifiers.LeftMouseButton);
        s.Window.MouseMove(end, RawInputModifiers.LeftMouseButton);
        s.Window.MouseUp(end, MouseButton.Left, RawInputModifiers.None);
        ForceRender(s.Window);

        Assert.Equal(new[] { doc2, doc1, doc3 }, s.Vm.Documents.ToArray());
        Assert.Same(doc3, s.Vm.ActiveDocument);
        Assert.True(doc3.IsActive);
    }
}
