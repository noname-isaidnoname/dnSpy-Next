using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using dnlib.DotNet;
using dnlib.DotNet.Writer;
using System.Text;
using DnSpy.App.Controls;
using DnSpy.App.Services;
using DnSpy.App.ViewModels;
using DnSpy.App.Views;
using DnSpy.Core;
using Xunit;

namespace DnSpy.App.Tests;

public sealed class ExplorerInteractionParityTests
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
            ProfileDirectory = Path.Combine(Path.GetTempPath(), "dnspy-next-explorer-test-" + Guid.NewGuid().ToString("N"));
            Dialogs = new HeadlessDialogService();
            Vm = new MainWindowViewModel(new SettingsService(ProfileDirectory), Dialogs);
            Window = new MainWindow { DataContext = Vm, Width = 1280, Height = 820 };
            Window.Show();
            Dispatcher.UIThread.RunJobs();
        }

        public async Task<LoadedAssembly> LoadSampleAsync()
        {
            Assert.True(await Vm.OpenAssemblyAsync(SampleAssemblyPath, showErrors: false));
            return Vm.Workspace.Assemblies.Single();
        }

        public void Dispose()
        {
            try { Window.Close(); } catch { }
            Dispatcher.UIThread.RunJobs();
            try { if (Directory.Exists(ProfileDirectory)) Directory.Delete(ProfileDirectory, recursive: true); } catch { }
        }
    }

    private static void ForceRender(Window window)
    {
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick(2);
        Dispatcher.UIThread.RunJobs();
    }

    private static async Task WaitUntilAsync(Func<bool> condition, int timeoutMs = 10000)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        while (!condition() && Environment.TickCount64 < deadline)
        {
            await Task.Delay(5);
            Dispatcher.UIThread.RunJobs();
        }
        Assert.True(condition(), "Condition was not met before timeout.");
    }

    [AvaloniaFact]
    public async Task OpenMember_DecompilesWholeType_AndRevealsMember()
    {
        using var session = new Session();
        var assembly = await session.LoadSampleAsync();
        var typeNode = assembly.FindTypeNode("DnSpy.SampleLibrary.TaskBoard")!;
        var methodNode = typeNode.GetChildren().First(n => n.Kind == AssemblyNodeKind.Method && n.Name == "BuildReportAsync");

        var doc = await session.Vm.OpenEntityAsync(assembly, methodNode, DecompilerLanguage.CSharp);
        Assert.NotNull(doc);
        Assert.Equal("TaskBoard.cs", doc!.Title);
        Assert.Contains("class TaskBoard", doc.Text);
        Assert.Single(session.Vm.Documents);
        Assert.Equal(methodNode.Token, doc.RevealToken);
        Assert.True(doc.CaretLine > 1);
        Assert.Contains("BuildReportAsync", doc.Highlighted.Lines[doc.CaretLine - 1]);
    }

    private static TreeViewItem? FindItem(Window window, TreeNodeViewModel vm) =>
        window.GetVisualDescendants().OfType<TreeView>()
            .First(t => t.Name == "ExplorerTree")
            .GetVisualDescendants().OfType<TreeViewItem>()
            .FirstOrDefault(t => ReferenceEquals(t.DataContext, vm));

    private static Point RowPoint(Window window, TreeViewItem item)
    {
        var origin = item.TranslatePoint(new Point(0, 0), window)!.Value;
        // Click the middle of the row (on the label), away from the expander toggle at the left.
        return origin + new Point(item.Bounds.Width / 2, item.Bounds.Height / 2);
    }

    [AvaloniaFact]
    public async Task ClickingRow_WithoutExpander_SelectsImmediatelyAndExpands()
    {
        using var session = new Session();
        var assembly = await session.LoadSampleAsync();
        var root = session.Vm.Explorer.Roots[0];
        root.ExpandAndLoad();
        var module = root.Children.First(c => !c.IsPlaceholder);
        module.ExpandAndLoad();
        var ns = module.Children.First(c => !c.IsPlaceholder && c.Node.Kind == AssemblyNodeKind.Namespace && c.Node.FullName == "DnSpy.SampleLibrary");
        ns.ExpandAndLoad();
        var typeVm = ns.Children.First(c => !c.IsPlaceholder && c.Node.Name == "TaskBoard");
        Assert.False(typeVm.IsExpanded);
        ForceRender(session.Window);
        var item = FindItem(session.Window, typeVm);
        Assert.NotNull(item);
        var point = RowPoint(session.Window, item!);

        session.Window.MouseDown(point, MouseButton.Left, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
        Assert.Same(typeVm, session.Vm.Explorer.SelectedNode);
        Assert.True(typeVm.IsExpanded);
        session.Window.MouseUp(point, MouseButton.Left, RawInputModifiers.None);
        await WaitUntilAsync(() => typeVm.Children.Any(c => !c.IsPlaceholder));
    }

    [AvaloniaFact]
    public async Task SingleClickAfterAnotherSelection_UpdatesTreeHighlightImmediately()
    {
        using var session = new Session();
        var assembly = await session.LoadSampleAsync();
        var typeNode = assembly.FindTypeNode("DnSpy.SampleLibrary.TaskBoard")!;
        var typeVm = session.Vm.Explorer.SelectNode(typeNode)!;
        typeVm.ExpandAndLoad();
        ForceRender(session.Window);
        await WaitUntilAsync(() => typeVm.Children.Any(c => !c.IsPlaceholder));
        var notify = typeVm.Children.First(c => c.Node.Kind == AssemblyNodeKind.Method && c.Node.Name == "Notify");
        var classify = typeVm.Children.First(c => c.Node.Kind == AssemblyNodeKind.Method && c.Node.Name == "Classify");
        var notifyItem = FindItem(session.Window, notify)!;
        var classifyItem = FindItem(session.Window, classify)!;
        Assert.NotNull(notifyItem);
        Assert.NotNull(classifyItem);

        void ClickRow(TreeViewItem item)
        {
            ForceRender(session.Window);
            var point = RowPoint(session.Window, item);
            session.Window.MouseDown(point, MouseButton.Left, RawInputModifiers.None);
            session.Window.MouseUp(point, MouseButton.Left, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();
        }

        ClickRow(notifyItem);
        await WaitUntilAsync(() => session.Vm.ActiveDocument is { } d &&
            ReferenceEquals(d.Node, typeNode) && d.RevealToken == notify.Node.Token);
        await WaitUntilAsync(() => ReferenceEquals(session.Vm.Explorer.SelectedNode, notify));
        ClickRow(notifyItem);
        Dispatcher.UIThread.RunJobs();
        Assert.True(notifyItem.IsSelected, "Notify row should be highlighted after clicking it");

        ClickRow(classifyItem);
        Assert.Same(classify, session.Vm.Explorer.SelectedNode);
        Assert.True(classifyItem.IsSelected, "Classify row should be highlighted on the first click");
        Assert.False(notifyItem.IsSelected, "Notify row should lose highlight when Classify is selected");
        await WaitUntilAsync(() => session.Vm.ActiveDocument is { } d &&
            ReferenceEquals(d.Node, typeNode) && d.RevealToken == classify.Node.Token);
        Assert.Same(classify, session.Vm.Explorer.SelectedNode);
        Assert.True(classifyItem.IsSelected, "Classify row should stay highlighted after the click's open completes");
    }

    [AvaloniaFact]
    public async Task RapidMemberClicks_SelectionEndsOnLastClickedMember()
    {
        using var session = new Session();
        var assembly = await session.LoadSampleAsync();
        var typeNode = assembly.FindTypeNode("DnSpy.SampleLibrary.TaskBoard")!;
        var first = typeNode.GetChildren().First(n => n.Kind == AssemblyNodeKind.Method && n.Name == ".ctor");
        var second = typeNode.GetChildren().First(n => n.Kind == AssemblyNodeKind.Method && n.Name == "BuildReportAsync");
        var typeVm = session.Vm.Explorer.SelectNode(typeNode)!;
        typeVm.ExpandAndLoad();
        ForceRender(session.Window);
        var vm1 = typeVm.Children.First(c => ReferenceEquals(c.Node, first));
        var vm2 = typeVm.Children.First(c => ReferenceEquals(c.Node, second));

        var item1 = FindItem(session.Window, vm1);
        var item2 = FindItem(session.Window, vm2);
        Assert.NotNull(item1);
        Assert.NotNull(item2);
        var p1 = RowPoint(session.Window, item1!);
        session.Window.MouseDown(p1, MouseButton.Left, RawInputModifiers.None);
        session.Window.MouseUp(p1, MouseButton.Left, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
        Assert.Same(vm1, session.Vm.Explorer.SelectedNode);

        // Second click happens while the first decompilation may still be running.
        // Recompute the row point from the current layout before each attempt: under heavy
        // parallel load a completion/scroll can move rows between measuring and clicking.
        bool secondSelected = false;
        for (int attempt = 0; attempt < 3 && !secondSelected; attempt++)
        {
            ForceRender(session.Window);
            item2 = FindItem(session.Window, vm2);
            Assert.NotNull(item2);
            item2!.BringIntoView(new Rect(item2.Bounds.Size));
            ForceRender(session.Window);
            item2 = FindItem(session.Window, vm2);
            Assert.NotNull(item2);
            var p2 = RowPoint(session.Window, item2!);
            session.Window.MouseDown(p2, MouseButton.Left, RawInputModifiers.None);
            session.Window.MouseUp(p2, MouseButton.Left, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();
            secondSelected = ReferenceEquals(vm2, session.Vm.Explorer.SelectedNode);
        }
        Assert.True(secondSelected, $"Explorer selection stayed on {session.Vm.Explorer.SelectedNode?.DisplayName}");

        await WaitUntilAsync(() => session.Vm.ActiveDocument is { } d && d.Title.Contains("TaskBoard", StringComparison.Ordinal));
        await WaitUntilAsync(() => session.Vm.Explorer.SelectedNode is { } s && s.Node.Token == second.Token);
        Assert.Equal(second.Token, session.Vm.ActiveDocument!.RevealToken);
    }

    [AvaloniaFact]
    public async Task EditMethod_FromCaretInsideMethod_TargetsClickedLine()
    {
        using var session = new Session();
        var assembly = await session.LoadSampleAsync();
        var typeNode = assembly.FindTypeNode("DnSpy.SampleLibrary.TaskBoard")!;
        var importNode = typeNode.GetChildren().First(n => n.Kind == AssemblyNodeKind.Method && n.Name == "ImportAsync");
        var doc = await session.Vm.OpenEntityAsync(assembly, typeNode, DecompilerLanguage.CSharp);
        Assert.NotNull(doc);
        ForceRender(session.Window);
        var lines = doc!.Text.Replace("\r\n", "\n").Split('\n');
        int clickedLine = Array.FindIndex(lines, l => l.Contains("CreatedAt = DateTime.UtcNow", StringComparison.Ordinal)) + 1;
        Assert.True(clickedLine > 1);
        int createdAtIndex = lines[clickedLine - 1].IndexOf("CreatedAt", StringComparison.Ordinal);
        doc.CaretLine = clickedLine;
        doc.CaretColumn = createdAtIndex + 1;
        ForceRender(session.Window);
        var codeView = session.Window.GetVisualDescendants().OfType<CodeDocumentView>()
            .First(v => ReferenceEquals(v.DataContext, doc));
        Assert.Equal(importNode.Token, codeView.ResolveContextMemberNode()?.Token);

        Assert.True(session.Vm.EditMethodCSharpCommand.CanExecute(null));
        session.Vm.EditMethodCSharpCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        var window = session.Window.ActiveEditCodeWindow;
        Assert.NotNull(window);
        try
        {
            var init = window!.InitializationTask;
            Assert.True(ReferenceEquals(await Task.WhenAny(init, Task.Delay(30000)), init));
            await init;
            ForceRender(window);
            Assert.Equal(importNode.Token, window.ViewModel.MemberToken);
            var editLines = window.CodeText.Replace("\r\n", "\n").Split('\n');
            Assert.True(window.ViewModel.TargetLine >= 1 && window.ViewModel.TargetLine <= editLines.Length);
            Assert.Contains("CreatedAt = DateTime.UtcNow", editLines[window.ViewModel.TargetLine - 1]);
            var editor = window.GetVisualDescendants().OfType<EditableCodeView>().First();
            Assert.Equal(window.ViewModel.TargetLine, editor.GetCaretPosition().Line);
        }
        finally
        {
            window?.CloseWindow();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaFact]
    public async Task CtrlShiftE_FromCodeView_OpensEditMethodForCaretMember()
    {
        using var session = new Session();
        var assembly = await session.LoadSampleAsync();
        var typeNode = assembly.FindTypeNode("DnSpy.SampleLibrary.TaskBoard")!;
        var doc = await session.Vm.OpenEntityAsync(assembly, typeNode, DecompilerLanguage.CSharp);
        Assert.NotNull(doc);
        ForceRender(session.Window);
        var view = session.Window.GetVisualDescendants().OfType<CodeDocumentView>()
            .First(v => ReferenceEquals(v.DataContext, doc));
        var lines = doc!.Text.Replace("\r\n", "\n").Split('\n');
        int classifyLine = Array.FindIndex(lines, l => l.Contains("Classify(object", StringComparison.Ordinal)) + 1;
        Assert.True(classifyLine > 1);
        doc.CaretLine = classifyLine;
        doc.CaretColumn = 2;
        ForceRender(session.Window);

        var member = view.ResolveContextMemberNode();
        Assert.NotNull(member);
        Assert.Equal("Classify", member!.Name);

        session.Window.KeyPress(Key.E, RawInputModifiers.Control | RawInputModifiers.Shift, PhysicalKey.E, null);
        Dispatcher.UIThread.RunJobs();
        var window = session.Window.ActiveEditCodeWindow;
        Assert.NotNull(window);
        var classify = typeNode.GetChildren().First(n => n.Kind == AssemblyNodeKind.Method && n.Name == "Classify");
        Assert.Equal(classify.Token, window!.ViewModel.MemberToken);

        // A second request for the same target reuses the open editor window.
        Assert.True(session.Vm.RequestCodeEdit(classify, methodContext: true));
        Dispatcher.UIThread.RunJobs();
        Assert.Same(window, session.Window.ActiveEditCodeWindow);
        window.CloseWindow();
    }

    [AvaloniaFact]
    public async Task OpenConstructor_DecompilesWholeType_AndRevealsConstructor()
    {
        using var session = new Session();
        var assembly = await session.LoadSampleAsync();
        var typeNode = assembly.FindTypeNode("DnSpy.SampleLibrary.TaskBoard")!;
        var ctorNode = typeNode.GetChildren().First(n => n.Kind == AssemblyNodeKind.Method && n.Name == ".ctor");

        var doc = await session.Vm.OpenEntityAsync(assembly, ctorNode, DecompilerLanguage.CSharp);
        Assert.NotNull(doc);
        Assert.Equal("TaskBoard.cs", doc!.Title);
        Assert.Equal(ctorNode.Token, doc.RevealToken);
        Assert.True(doc.CaretLine > 1, $"caret line was {doc.CaretLine}");
        Assert.Contains("TaskBoard(", doc.Highlighted.Lines[doc.CaretLine - 1]);
    }

    [AvaloniaFact]
    public async Task OpenEntity_ReplacesActiveTab_AndExplicitNewTabAddsTab()
    {
        using var session = new Session();
        var assembly = await session.LoadSampleAsync();
        var taskBoard = assembly.FindTypeNode("DnSpy.SampleLibrary.TaskBoard")!;
        var workItem = assembly.FindTypeNode("DnSpy.SampleLibrary.WorkItem")!;

        var first = await session.Vm.OpenEntityAsync(assembly, taskBoard, DecompilerLanguage.CSharp);
        var second = await session.Vm.OpenEntityAsync(assembly, workItem, DecompilerLanguage.CSharp);
        Assert.NotNull(first);
        Assert.NotNull(second);
        Assert.Single(session.Vm.Documents);
        Assert.Same(second, session.Vm.ActiveDocument);
        Assert.Contains("WorkItem.cs", second!.Title);

        var third = await session.Vm.OpenEntityAsync(assembly, taskBoard, DecompilerLanguage.CSharp, forceNewTab: true);
        Assert.Equal(2, session.Vm.Documents.Count);
        Assert.Same(third, session.Vm.ActiveDocument);
        Assert.Contains("TaskBoard.cs", third!.Title);
    }

    [AvaloniaFact]
    public async Task ExplorerTree_CtrlClickOpensNewTab_PlainClickReplacesActive()
    {
        using var session = new Session();
        var assembly = await session.LoadSampleAsync();
        var taskBoard = assembly.FindTypeNode("DnSpy.SampleLibrary.TaskBoard")!;
        var workItem = assembly.FindTypeNode("DnSpy.SampleLibrary.WorkItem")!;
        var taskVm = session.Vm.Explorer.SelectNode(taskBoard)!;
        var workVm = session.Vm.Explorer.SelectNode(workItem)!;
        ForceRender(session.Window);
        var tree = session.Window.FindControl<TreeView>("ExplorerTree")!;
        ForceRender(session.Window);

        TreeViewItem? FindItem(TreeNodeViewModel vm) =>
            tree.GetVisualDescendants().OfType<TreeViewItem>().FirstOrDefault(t => ReferenceEquals(t.DataContext, vm));

        var taskItem = FindItem(taskVm);
        Assert.NotNull(taskItem);
        var taskOrigin = taskItem!.TranslatePoint(new Point(0, 0), session.Window)!.Value;
        var taskPoint = taskOrigin + new Point(Math.Min(40, taskItem.Bounds.Width / 2), taskItem.Bounds.Height / 2);
        session.Window.MouseDown(taskPoint, MouseButton.Left, RawInputModifiers.None);
        session.Window.MouseUp(taskPoint, MouseButton.Left, RawInputModifiers.None);
        await WaitUntilAsync(() => session.Vm.ActiveDocument is { } d && d.Title.Contains("TaskBoard", StringComparison.Ordinal));

        var workItem2 = FindItem(workVm);
        Assert.NotNull(workItem2);
        var workOrigin = workItem2!.TranslatePoint(new Point(0, 0), session.Window)!.Value;
        var workPoint = workOrigin + new Point(Math.Min(40, workItem2.Bounds.Width / 2), workItem2.Bounds.Height / 2);
        session.Window.MouseDown(workPoint, MouseButton.Left, RawInputModifiers.Control);
        session.Window.MouseUp(workPoint, MouseButton.Left, RawInputModifiers.Control);
        await WaitUntilAsync(() => session.Vm.Documents.Count == 2);
        Assert.Contains("WorkItem.cs", session.Vm.ActiveDocument!.Title);
    }

    [AvaloniaFact]
    public async Task ContainerNodes_OpenSummaryDocuments_InsteadOfWholeModuleDecompile()
    {
        using var session = new Session();
        var assembly = await session.LoadSampleAsync();
        var root = assembly.Tree;
        await session.Vm.OpenNodeAsync(root);
        var assemblyDoc = session.Vm.ActiveDocument;
        Assert.NotNull(assemblyDoc);
        Assert.Contains("Assembly:", assemblyDoc!.Text);
        Assert.Contains("Types:", assemblyDoc.Text);

        var module = root.GetChildren().Single();
        await session.Vm.OpenNodeAsync(module);
        var moduleDoc = session.Vm.ActiveDocument;
        Assert.NotNull(moduleDoc);
        Assert.Equal(1, session.Vm.Documents.Count);
        Assert.Contains("Module:", moduleDoc!.Text);
        Assert.DoesNotContain(".assembly", moduleDoc.Text);

        var ns = module.GetChildren().First(c => c.Kind == AssemblyNodeKind.Namespace && c.FullName == "DnSpy.SampleLibrary");
        await session.Vm.OpenNodeAsync(ns);
        Assert.Contains("Namespace: DnSpy.SampleLibrary", session.Vm.ActiveDocument!.Text);
    }

    [AvaloniaFact]
    public async Task History_IsPerTab_AndBackRestoresPreviousEntity()
    {
        using var session = new Session();
        var assembly = await session.LoadSampleAsync();
        var taskBoard = assembly.FindTypeNode("DnSpy.SampleLibrary.TaskBoard")!;
        var workItem = assembly.FindTypeNode("DnSpy.SampleLibrary.WorkItem")!;
        var first = await session.Vm.OpenEntityAsync(assembly, taskBoard, DecompilerLanguage.CSharp);
        var second = await session.Vm.OpenEntityAsync(assembly, workItem, DecompilerLanguage.CSharp);
        Assert.Single(session.Vm.Documents);
        Assert.Same(second, session.Vm.ActiveDocument);

        session.Vm.GoBackCommand.Execute(null);
        await WaitUntilAsync(() => session.Vm.ActiveDocument is { } d && d.Title.Contains("TaskBoard", StringComparison.Ordinal));
        Assert.Contains("class TaskBoard", session.Vm.ActiveDocument!.Text);
        session.Vm.GoForwardCommand.Execute(null);
        await WaitUntilAsync(() => session.Vm.ActiveDocument is { } d && d.Title.Contains("WorkItem", StringComparison.Ordinal));
    }

    [AvaloniaFact]
    public async Task History_BackFromSummary_ReturnsToPreviousEntity()
    {
        using var session = new Session();
        var assembly = await session.LoadSampleAsync();
        var taskBoard = assembly.FindTypeNode("DnSpy.SampleLibrary.TaskBoard")!;
        await session.Vm.OpenEntityAsync(assembly, taskBoard, DecompilerLanguage.CSharp);
        await session.Vm.OpenNodeAsync(assembly.Tree);
        Assert.Contains("Assembly:", session.Vm.ActiveDocument!.Text);

        session.Vm.GoBackCommand.Execute(null);
        await WaitUntilAsync(() => session.Vm.ActiveDocument is { } d && d.Title.Contains("TaskBoard", StringComparison.Ordinal));
        Assert.Contains("class TaskBoard", session.Vm.ActiveDocument!.Text);
    }

    [AvaloniaFact]
    public async Task NewTab_ClonesActiveDocument()
    {
        using var session = new Session();
        var assembly = await session.LoadSampleAsync();
        var taskBoard = assembly.FindTypeNode("DnSpy.SampleLibrary.TaskBoard")!;
        var doc = await session.Vm.OpenEntityAsync(assembly, taskBoard, DecompilerLanguage.CSharp);
        Assert.NotNull(doc);
        doc!.CaretLine = 5;
        session.Vm.NewTab();
        Assert.Equal(2, session.Vm.Documents.Count);
        Assert.NotSame(doc, session.Vm.ActiveDocument);
        Assert.Equal(doc.Title, session.Vm.ActiveDocument!.Title);
        Assert.Equal(doc.Text, session.Vm.ActiveDocument.Text);
        Assert.Equal(5, session.Vm.ActiveDocument.CaretLine);
    }

    [AvaloniaFact]
    public async Task OpenHexEditor_ShowsHexDocumentInTab()
    {
        using var session = new Session();
        var assembly = await session.LoadSampleAsync();
        var doc = await session.Vm.OpenHexAsync(assembly);
        Assert.NotNull(doc);
        Assert.Equal(CodeDocumentKind.Hex, doc!.Kind);
        Assert.EndsWith(".hex", doc.Title, StringComparison.Ordinal);
        Assert.NotNull(doc.HexDocument);
        Assert.True(doc.HexDocument!.ByteCount > 0);
        ForceRender(session.Window);
        var hex = session.Window.GetVisualDescendants().OfType<DnSpy.App.Controls.HexView>()
            .FirstOrDefault(v => v.IsVisible && ReferenceEquals(v.Document, doc.HexDocument));
        Assert.NotNull(hex);
        hex!.GoToOffset(64);
        Assert.Equal(64, hex.CaretOffset);

        var second = await session.Vm.OpenHexAsync(assembly, forceNewTab: true);
        Assert.NotNull(second);
        Assert.Equal(2, session.Vm.Documents.Count);
    }

    [AvaloniaFact]
    public async Task HexStructureRanges_MethodAndResource_NavigateToTokenAndResourceNodes()
    {
        using var session = new Session();
        var tempDir = Path.Combine(Path.GetTempPath(), "dnspy-hex-nav-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            var path = Path.Combine(tempDir, "ResSample.dll");
            using (var module = ModuleDefMD.Load(SampleAssemblyPath, new ModuleCreationOptions { TryToLoadPdbFromDisk = false }))
            {
                module.Resources.Add(new EmbeddedResource("TestNote.txt", Encoding.UTF8.GetBytes("hello resource"), ManifestResourceAttributes.Public));
                using var stream = File.Create(path);
                var options = new ModuleWriterOptions(module) { Logger = DummyLogger.ThrowModuleWriterExceptionOnErrorInstance };
                options.MetadataOptions.Flags |= MetadataFlags.PreserveAll;
                module.Write(stream, options);
            }
            Assert.True(await session.Vm.OpenAssemblyAsync(path, showErrors: false));
            var assembly = session.Vm.Workspace.Assemblies.Single();
            var bytes = File.ReadAllBytes(path);
            var hexDoc = await session.Vm.OpenHexAsync(assembly);
            Assert.NotNull(hexDoc);
            ForceRender(session.Window);
            var hex = session.Window.GetVisualDescendants().OfType<HexView>()
                .FirstOrDefault(v => v.IsVisible && ReferenceEquals(v.Document, hexDoc!.HexDocument));
            Assert.NotNull(hex);
            Assert.NotNull(hex!.StructureNavigationHandler);
            var map = hexDoc!.StructureMap;
            Assert.NotNull(map);
            var method = assembly.Module.Types.First(t => t.FullName == "DnSpy.SampleLibrary.TaskBoard")
                .Methods.First(m => m.RVA != 0 && m.Name == "BuildReportAsync");
            long methodOffset = HexAddressing.RvaToFileOffset(bytes, (long)method.RVA);
            var methodRange = map!.Find(methodOffset);
            Assert.NotNull(methodRange);
            Assert.Equal(method.MDToken.Raw, methodRange!.Token);
            var methodTooltip = hex.GetStructureTooltip(methodOffset);
            Assert.NotNull(methodTooltip);
            Assert.Contains("Method", methodTooltip);
            Assert.Contains("Double-click or Ctrl+click", methodTooltip);

            Assert.True(hex.StructureNavigationHandler!(methodOffset));
            await WaitUntilAsync(() =>
                session.Vm.ActiveDocument?.Kind == CodeDocumentKind.CSharp &&
                session.Vm.Explorer.SelectedNode?.Node.Token == (int)method.MDToken.Raw, 10000);
            Assert.Equal(CodeDocumentKind.CSharp, session.Vm.ActiveDocument!.Kind);
            Assert.Equal(method.MDToken.Raw, (uint)session.Vm.Explorer.SelectedNode!.Node.Token);
            Assert.Contains(method.Name, session.Vm.ActiveDocument.Text);

            var resourceRange = map.Ranges.FirstOrDefault(r => string.Equals(r.ResourceName, "TestNote.txt", StringComparison.Ordinal));
            Assert.NotNull(resourceRange);
            var resourceTooltip = hex.GetStructureTooltip(resourceRange!.Start);
            Assert.NotNull(resourceTooltip);
            Assert.Contains("Double-click or Ctrl+click", resourceTooltip);

            // Reactivate the hex document (the navigation above replaced its active view) and invoke
            // the structure navigation handler again for the resource range.
            var hexAgain = await session.Vm.OpenHexAsync(assembly);
            Assert.NotNull(hexAgain);
            ForceRender(session.Window);
            var hex2 = session.Window.GetVisualDescendants().OfType<HexView>()
                .FirstOrDefault(v => v.IsVisible && ReferenceEquals(v.Document, hexAgain!.HexDocument));
            Assert.NotNull(hex2);
            Assert.True(hex2!.StructureNavigationHandler!(resourceRange.Start));
            await WaitUntilAsync(() =>
                session.Vm.ActiveDocument?.Kind == CodeDocumentKind.Resource &&
                session.Vm.Explorer.SelectedNode?.Node.Kind == AssemblyNodeKind.Resource, 10000);
            Assert.Equal(CodeDocumentKind.Resource, session.Vm.ActiveDocument!.Kind);
            Assert.Equal("TestNote.txt", session.Vm.ActiveDocument.Title);
            var selectedResource = session.Vm.Explorer.SelectedNode!.Node;
            Assert.Equal(AssemblyNodeKind.Resource, selectedResource.Kind);
            Assert.Equal("TestNote.txt", selectedResource.Name);
            Assert.Equal("TestNote.txt", (selectedResource.MetadataObject as Resource)?.Name?.String);
        }
        finally
        {
            try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true); } catch { }
        }
    }

    [AvaloniaFact]
    public async Task ExpandingNode_ShowsLoadingPlaceholder_ThenChildren()
    {
        using var session = new Session();
        var assembly = await session.LoadSampleAsync();
        var typeNode = assembly.FindTypeNode("DnSpy.SampleLibrary.TaskBoard")!;
        var typeVm = session.Vm.Explorer.SelectNode(typeNode)!;
        Assert.False(typeVm.IsExpanded);
        typeVm.IsExpanded = true;
        Assert.Contains(typeVm.Children, c => c.IsLoadingPlaceholder);
        await WaitUntilAsync(() => typeVm.Children.Any(c => !c.IsPlaceholder));
        Assert.DoesNotContain(typeVm.Children, c => c.IsLoadingPlaceholder);
    }
}
