using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DnSpy.App.Services;
using DnSpy.App.ViewModels;
using DnSpy.App.Views;
using DnSpy.Core;
using Xunit;

namespace DnSpy.App.Tests;

public sealed class VisualBasicAppTests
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
            ProfileDirectory = Path.Combine(Path.GetTempPath(), "dnspy-next-vb-" + Guid.NewGuid().ToString("N"));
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

    private static async Task WaitUntilAsync(Func<bool> condition, int timeoutMs = 30000)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        while (!condition() && Environment.TickCount64 < deadline)
        {
            await Task.Delay(10);
            Dispatcher.UIThread.RunJobs();
        }
        Assert.True(condition(), "Condition was not met before timeout.");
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

    private static string HeaderText(object? header) => header?.ToString() ?? "";

    [AvaloniaFact]
    public async Task LanguageIndex_ToolbarAndSettings_SupportVisualBasicAtTwo()
    {
        using var session = new Session();
        var vm = session.Vm;

        Assert.Equal(0, vm.SelectedLanguageIndex);
        Assert.Equal(DecompilerLanguage.CSharp, vm.SelectedLanguage);

        // Toolbar language combo exposes C#, IL and VB items.
        var toolbarLanguageCombo = session.Window.GetVisualDescendants().OfType<ComboBox>()
            .FirstOrDefault(c => c.Items.OfType<ComboBoxItem>().Any(i => Equals(i.Content, "C#")) &&
                                 c.Items.OfType<ComboBoxItem>().Any(i => Equals(i.Content, "IL")));
        Assert.NotNull(toolbarLanguageCombo);
        Assert.Contains(toolbarLanguageCombo!.Items.OfType<ComboBoxItem>(), i => Equals(i.Content, "VB"));

        vm.SelectedLanguageIndex = 2;
        Assert.Equal(2, vm.SelectedLanguageIndex);
        Assert.Equal(DecompilerLanguage.VisualBasic, vm.SelectedLanguage);
        vm.SelectedLanguageIndex = 1;
        Assert.Equal(DecompilerLanguage.IL, vm.SelectedLanguage);
        vm.SelectedLanguageIndex = 0;
        Assert.Equal(DecompilerLanguage.CSharp, vm.SelectedLanguage);

        // Settings dialog default-language combo maps its third entry to VisualBasic.
        var dialog = new SettingsDialog(vm);
        dialog.Show();
        ForceRender(dialog);
        try
        {
            dialog.SelectCategoryByKey("environment.general");
            ForceRender(dialog);
            var combo = dialog.GetVisualDescendants().OfType<ComboBox>()
                .First(c => c.Name == "LanguageCombo");
            Assert.Equal(4, combo.ItemCount);
            Assert.Contains(combo.Items.OfType<ComboBoxItem>(), i => Equals(i.Content, "IL with C#"));
            combo.SelectedIndex = 2;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("VisualBasic", dialog.WorkingSettings.Language);
        }
        finally
        {
            dialog.Close();
            Dispatcher.UIThread.RunJobs();
        }

        // Applying the persisted default language selects index 2 and opens new nodes as VB.
        var assembly = await session.LoadSampleAsync();
        var settings = vm.CreateSettingsSnapshot();
        settings.Language = "VB";
        vm.ApplySettings(settings);
        Assert.Equal("VisualBasic", vm.Settings.Language);
        Assert.Equal(2, vm.SelectedLanguageIndex);
        Assert.Equal(DecompilerLanguage.VisualBasic, vm.SelectedLanguage);

        var typeNode = assembly.FindTypeNode("DnSpy.SampleLibrary.TaskBoard")!;
        await vm.OpenNodeAsync(typeNode, recordHistory: false);
        Assert.NotNull(vm.ActiveDocument);
        Assert.Equal(CodeDocumentKind.VisualBasic, vm.ActiveDocument!.Kind);
        Assert.EndsWith(".vb", vm.ActiveDocument!.Title, StringComparison.Ordinal);

        // Opening a VB entity should keep compiler-generated members hidden like C# (only IL shows them).
        Assert.False(AssemblyTreeSettings.Current.IsIL);
    }

    [AvaloniaFact]
    public async Task OpenVisualBasicType_DecompilesHighlightsAndRenders()
    {
        using var session = new Session();
        var vm = session.Vm;
        var assembly = await session.LoadSampleAsync();
        var typeNode = assembly.FindTypeNode("DnSpy.SampleLibrary.TaskBoard")!;
        var methodNode = typeNode.GetChildren().First(n => n.Kind == AssemblyNodeKind.Method && n.Name == "BuildReportAsync");

        var doc = await vm.OpenEntityAsync(assembly, typeNode, DecompilerLanguage.VisualBasic);
        Assert.NotNull(doc);
        Assert.Same(doc, vm.ActiveDocument);
        Assert.Equal(CodeDocumentKind.VisualBasic, doc!.Kind);
        Assert.Equal(DecompilerLanguage.VisualBasic, doc.Language);
        Assert.Equal("VB", doc.DisplayLanguage);
        Assert.Equal(DnSpy.Core.Text.CodeLanguage.VisualBasic, doc.CodeLanguage);
        Assert.Equal("VBFileNode", doc.IconHint);
        Assert.Equal("TaskBoard.vb", doc.Title);
        Assert.False(doc.IsError);
        Assert.Contains("Public NotInheritable Class TaskBoard", doc.Text);
        Assert.Contains("Public Async Function BuildReportAsync", doc.Text);
        Assert.Contains("' Token: 0x", doc.Text);
        Assert.DoesNotContain("// Token:", doc.Text);
        Assert.Equal(DnSpy.Core.Text.CodeLanguage.VisualBasic, doc.Highlighted.Language);
        Assert.NotNull(doc.TokenLines);
        Assert.True(doc.TokenLines!.Count > 0);

        // Token comments are highlighted as VB comments, keywords as keywords.
        var tokenLine = doc.Highlighted.HighlightedLines.First(l => l.Text.Contains("' Token: 0x", StringComparison.Ordinal));
        Assert.Contains(tokenLine.Spans, s => s.Kind == DnSpy.Core.Text.CodeTokenKind.Comment);
        var classLine = doc.Highlighted.HighlightedLines.First(l => l.Text.Contains("Public NotInheritable Class", StringComparison.Ordinal));
        Assert.Contains(classLine.Spans, s => s.Kind == DnSpy.Core.Text.CodeTokenKind.Keyword);

        // Member token map points at the converted VB declaration line.
        int? methodLine = doc.GetTokenLine(methodNode.Token);
        Assert.NotNull(methodLine);
        Assert.InRange(methodLine!.Value, 1, doc.LineCount);
        Assert.Contains("BuildReportAsync", doc.Highlighted.Lines[methodLine.Value - 1]);

        // Revealing a member moves the caret to the declaration line.
        vm.ApplyMemberReveal(doc, assembly, DecompilerLanguage.VisualBasic, methodNode.Token);
        Assert.Equal(methodLine.Value, doc.CaretLine);
        Assert.Equal(methodNode.Token, doc.RevealToken);

        ForceRender(session.Window);
        Assert.Contains(".vb", vm.WindowTitle);
        var bytes = CapturePng(session.Window, "code-visualbasic");
        Assert.Equal(0x89, bytes[0]);
        Assert.Equal((byte)'P', bytes[1]);
        Assert.True(bytes.Length > 20_000);
    }

    [AvaloniaFact]
    public async Task ToolbarLanguageSelection_SwitchesActiveDocument_ToVbThenIlThenCSharp()
    {
        using var session = new Session();
        var vm = session.Vm;
        var assembly = await session.LoadSampleAsync();
        var typeNode = assembly.FindTypeNode("DnSpy.SampleLibrary.TaskBoard")!;

        var csharpDoc = await vm.OpenEntityAsync(assembly, typeNode, DecompilerLanguage.CSharp);
        Assert.NotNull(csharpDoc);
        Assert.Equal("TaskBoard.cs", csharpDoc!.Title);
        Assert.Equal(0, vm.SelectedLanguageIndex);

        // Selecting VB in the toolbar combo (index 2) switches the active document.
        vm.SelectedLanguageIndex = 2;
        await WaitUntilAsync(() => vm.ActiveDocument is { Kind: CodeDocumentKind.VisualBasic });
        Assert.Equal(DecompilerLanguage.VisualBasic, vm.SelectedLanguage);
        Assert.Equal(2, vm.SelectedLanguageIndex);
        Assert.Single(vm.Documents);
        var vbDoc = vm.ActiveDocument!;
        Assert.Equal(CodeDocumentKind.VisualBasic, vbDoc.Kind);
        Assert.Equal(DecompilerLanguage.VisualBasic, vbDoc.Language);
        Assert.Equal("TaskBoard.vb", vbDoc.Title);
        Assert.Contains("Public NotInheritable Class TaskBoard", vbDoc.Text);
        Assert.DoesNotContain("public sealed class TaskBoard", vbDoc.Text);
        Assert.Contains(".vb", vm.WindowTitle);

        vm.SelectedLanguageIndex = 1;
        await WaitUntilAsync(() => vm.ActiveDocument is { Kind: CodeDocumentKind.IL });
        Assert.Equal(1, vm.SelectedLanguageIndex);
        Assert.Equal(DecompilerLanguage.IL, vm.ActiveDocument!.Language);
        Assert.Contains(".method", vm.ActiveDocument.Text);
        Assert.EndsWith(".il", vm.ActiveDocument.Title, StringComparison.Ordinal);

        vm.SelectedLanguageIndex = 0;
        await WaitUntilAsync(() => vm.ActiveDocument is { Kind: CodeDocumentKind.CSharp });
        Assert.Equal(0, vm.SelectedLanguageIndex);
        Assert.Equal("TaskBoard.cs", vm.ActiveDocument!.Title);
        Assert.Contains("public sealed class TaskBoard", vm.ActiveDocument.Text);
    }

    [AvaloniaFact]
    public async Task OpenModule_VisualBasic_ProducesVbFileAndContent()
    {
        using var session = new Session();
        var vm = session.Vm;
        var assembly = await session.LoadSampleAsync();

        var doc = await vm.OpenModuleAsync(assembly, DecompilerLanguage.VisualBasic);
        Assert.Equal(CodeDocumentKind.VisualBasic, doc.Kind);
        Assert.Equal(DecompilerLanguage.VisualBasic, doc.Language);
        Assert.EndsWith(".vb", doc.Title, StringComparison.Ordinal);
        Assert.Contains("Namespace DnSpy.SampleLibrary", doc.Text);
        Assert.Contains("Public NotInheritable Class TaskBoard", doc.Text);
        Assert.Contains("' Token: 0x", doc.Text);
        Assert.Equal(DnSpy.Core.Text.CodeLanguage.VisualBasic, doc.Highlighted.Language);
        Assert.False(doc.IsError);
        CapturePng(session.Window, "module-visualbasic");
    }

    [AvaloniaFact]
    public async Task ExplorerContextMenu_OpenInVb_OpensVisualBasicDocument()
    {
        using var session = new Session();
        var vm = session.Vm;
        var assembly = await session.LoadSampleAsync();
        var typeNode = assembly.FindTypeNode("DnSpy.SampleLibrary.WorkItem")!;

        var build = typeof(MainWindow).GetMethod("BuildExplorerContextMenu", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(build);
        var nodeVm = new TreeNodeViewModel(typeNode);
        var menu = (ContextMenu)build!.Invoke(session.Window, [nodeVm])!;
        var headers = menu.Items.OfType<MenuItem>().Select(i => HeaderText(i.Header)).ToList();
        Assert.Contains("Open in C#", headers);
        Assert.Contains("Open in IL", headers);
        Assert.Contains("Open in VB", headers);

        var openVb = menu.Items.OfType<MenuItem>().First(i => HeaderText(i.Header) == "Open in VB");
        openVb.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        await WaitUntilAsync(() => vm.ActiveDocument is { Kind: CodeDocumentKind.VisualBasic, Title: "WorkItem.vb" });

        var doc = vm.ActiveDocument!;
        Assert.Equal(DecompilerLanguage.VisualBasic, doc.Language);
        Assert.Contains("Public NotInheritable Class WorkItem", doc.Text);
        Assert.Contains("Public Property Id As Integer", doc.Text);
    }

    [AvaloniaFact]
    public async Task SettingsRefresh_UpdatesOpenVisualBasicDocument()
    {
        using var session = new Session();
        var vm = session.Vm;
        var assembly = await session.LoadSampleAsync();
        var typeNode = assembly.FindTypeNode("DnSpy.SampleLibrary.TaskBoard")!;
        var doc = await vm.OpenEntityAsync(assembly, typeNode, DecompilerLanguage.VisualBasic);
        Assert.NotNull(doc);
        Assert.Contains("' Token: 0x", doc!.Text);
        Assert.Contains("Await _repository.GetAllAsync", doc.Text);

        var settings = vm.CreateSettingsSnapshot();
        settings.CSharpDecompileMemberBodies = false;
        vm.ApplySettings(settings);

        await WaitUntilAsync(() =>
        {
            var d = vm.AllDocuments.FirstOrDefault(x => x.Kind == CodeDocumentKind.VisualBasic);
            return d is not null && !d.Text.Contains("Await _repository.GetAllAsync", StringComparison.Ordinal);
        });
        Assert.Contains("Public NotInheritable Class TaskBoard", doc.Text);
        Assert.Contains("Public Async Function BuildReportAsync", doc.Text);
    }
}
