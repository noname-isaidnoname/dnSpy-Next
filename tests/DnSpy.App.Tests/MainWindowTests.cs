using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using DnSpy.App.Automation;
using DnSpy.App.Services;
using DnSpy.App.ViewModels;
using DnSpy.App.Views;
using DnSpy.Core;
using Xunit;

namespace DnSpy.App.Tests;

public sealed class MainWindowTests
{
    private static string SampleAssemblyPath => typeof(DnSpy.SampleLibrary.TaskBoard).Assembly.Location;
    private static string ArtifactDirectory => Path.Combine(Path.GetTempPath(), "dnspy-next-headless-tests");

    private sealed class TestSession : IDisposable
    {
        public string ProfileDirectory { get; }
        public SettingsService Settings { get; }
        public HeadlessDialogService Dialogs { get; }
        public MainWindowViewModel Vm { get; }
        public MainWindow Window { get; }

        public TestSession(double width = 1360, double height = 860)
        {
            ProfileDirectory = Path.Combine(Path.GetTempPath(), "dnspy-next-test-profile-" + Guid.NewGuid().ToString("N"));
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

        public void Dispose()
        {
            try
            {
                Window.Close();
            }
            catch
            {
                // The headless test host may already have torn the window down.
            }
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

    private static async Task<LoadedAssembly> LoadSampleAsync(MainWindowViewModel vm)
    {
        var ok = await vm.OpenAssemblyAsync(SampleAssemblyPath, showErrors: false);
        Assert.True(ok);
        var assembly = vm.Workspace.Assemblies.Single();
        return assembly;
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
        Assert.True(bytes.Length > 5_000, $"Rendered frame '{name}' looks empty ({bytes.Length} bytes).");
        return bytes;
    }

    [AvaloniaFact]
    public void WelcomePage_Renders_RealPixels()
    {
        using var session = new TestSession();
        Assert.True(session.Vm.IsWelcomeVisible);
        Assert.Null(session.Vm.ActiveDocument);
        Assert.Equal("dnSpy Next", session.Vm.WindowTitle);
        var bytes = CapturePng(session.Window, "welcome");
        Assert.Equal(0x89, bytes[0]);
        Assert.Equal((byte)'P', bytes[1]);
    }

    [AvaloniaFact]
    public void Welcome_VersionBadge_UsesProductInfoVersion()
    {
        using var session = new TestSession();
        Assert.Equal($"v{DnSpy.Core.ProductInfo.Version}", session.Vm.VersionText);
    }

    [AvaloniaFact]
    public async Task OpenAssembly_DecompilesType_AndRendersCode()
    {
        using var session = new TestSession();
        var vm = session.Vm;
        var assembly = await LoadSampleAsync(vm);

        Assert.Single(vm.Explorer.Roots);
        Assert.Single(vm.Workspace.Assemblies);
        Assert.Equal("DnSpy.SampleLibrary", assembly.Name);
        Assert.Single(vm.Explorer.Roots[0].Children);
        var moduleNode = vm.Explorer.Roots[0].Children[0];
        moduleNode.ExpandAndLoad();
        var moduleChildren = moduleNode.Children;
        Assert.Contains(moduleChildren, c => c.Node.Kind == AssemblyNodeKind.Namespace && c.Node.FullName == "DnSpy.SampleLibrary");
        Assert.Contains(moduleChildren, c => c.Node.Kind == AssemblyNodeKind.Folder && c.Node.Name == "References");

        var type = assembly.FindTypeNode("DnSpy.SampleLibrary.TaskBoard");
        Assert.NotNull(type);
        var doc = await vm.OpenEntityAsync(assembly, type!, DecompilerLanguage.CSharp);
        Assert.NotNull(doc);
        Assert.Same(doc, vm.ActiveDocument);
        Assert.False(vm.IsWelcomeVisible);
        Assert.Equal("TaskBoard.cs", doc!.Title);
        Assert.Contains("public sealed class TaskBoard", doc.Text);
        Assert.Contains("BuildReportAsync", doc.Text);
        Assert.False(doc.IsError);
        Assert.True(doc.LineCount > 100);
        Assert.Contains("DnSpy.SampleLibrary", vm.ActiveDocumentInfo);
        Assert.DoesNotMatch(@"DnSpy\.SampleLibrary \(\d+\.\d+\.\d+\.\d+\)", vm.ActiveDocumentInfo);
        Assert.Contains("TaskBoard.cs", vm.WindowTitle);

        var bytes = CapturePng(session.Window, "code-csharp");
        Assert.True(bytes.Length > 20_000);
    }

    [AvaloniaFact]
    public async Task OpenMethod_ThenSwitchToIL_UpdatesSameTab()
    {
        using var session = new TestSession();
        var vm = session.Vm;
        var assembly = await LoadSampleAsync(vm);
        var methodNode = assembly.FindTypeNode("DnSpy.SampleLibrary.TaskBoard")!.GetChildren()
            .First(n => n.Kind == AssemblyNodeKind.Method && n.Name == "BuildReportAsync");

        var doc = await vm.OpenEntityAsync(assembly, methodNode, DecompilerLanguage.CSharp);
        Assert.NotNull(doc);
        Assert.Contains("TaskBoard", doc!.Title);
        Assert.Contains("BuildReportAsync", doc.Text);
        Assert.DoesNotContain("(,", doc.Title);
        Assert.Contains("await foreach", doc.Text);

        await vm.SwitchLanguageAsync(DecompilerLanguage.IL);
        Assert.Single(vm.Documents);
        var ilDoc = vm.Documents[0];
        Assert.Equal(CodeDocumentKind.IL, ilDoc.Kind);
        Assert.Equal(DecompilerLanguage.IL, ilDoc.Language);
        Assert.Contains(".method", ilDoc.Text);
        Assert.Contains("BuildReportAsync", ilDoc.Text);
        Assert.Equal(1, vm.SelectedLanguageIndex);
        Assert.Contains(".il", vm.WindowTitle);

        CapturePng(session.Window, "code-il");
    }

    [AvaloniaFact]
    public async Task Search_ReturnsGroupedResults_AndOpensStringHitInIL()
    {
        using var session = new TestSession();
        var vm = session.Vm;
        await LoadSampleAsync(vm);

        vm.Search.Query = "TaskBoard";
        await vm.RunSearchAsync();
        Assert.True(vm.IsBottomDockVisible);
        Assert.Equal(BottomDockTab.Search, vm.SelectedBottomTab);
        Assert.NotEmpty(vm.Search.Groups);
        Assert.True(vm.Search.Groups.Sum(g => g.Count) >= 5);
        Assert.Contains("match", vm.Search.Status);
        CapturePng(session.Window, "search-dock");

        // String literal search: every occurrence is navigable and opens the containing method in IL.
        vm.Search.Clear();
        vm.Search.Query = "critical:";
        vm.Search.KindIndex = 3; // Strings
        await vm.RunSearchAsync();
        var stringGroup = vm.Search.Groups.Single();
        Assert.Equal("String literals", stringGroup.Title);
        var firstString = stringGroup.Items.First();
        await vm.OpenSearchResultAsync(firstString);
        var doc = vm.ActiveDocument;
        Assert.NotNull(doc);
        Assert.Equal(CodeDocumentKind.IL, doc!.Kind);
        Assert.Contains("TaskBoard", doc.Title);
        Assert.Contains("Classify", doc.Text);
        Assert.True(doc.IsFindVisible);
        Assert.Contains("critical", doc.FindQuery.ToLowerInvariant());
        Assert.NotEmpty(doc.Matches);
        CapturePng(session.Window, "search-string-opened");
    }

    [AvaloniaFact]
    public async Task Search_OptionsAndErrors_BehaveDeterministically()
    {
        using var session = new TestSession();
        var vm = session.Vm;
        await LoadSampleAsync(vm);

        vm.Search.Query = "streamasync";
        vm.Search.MatchCase = true;
        await vm.RunSearchAsync();
        Assert.Equal(0, vm.Search.Groups.Sum(g => g.Count));
        vm.Search.MatchCase = false;
        await vm.RunSearchAsync();
        Assert.True(vm.Search.Groups.Sum(g => g.Count) >= 1);

        vm.Search.Query = "(unclosed";
        vm.Search.UseRegex = true;
        await vm.RunSearchAsync();
        Assert.Empty(vm.Search.Groups);
        Assert.Contains("error", vm.Search.Status, StringComparison.OrdinalIgnoreCase);
        vm.Search.UseRegex = false;
    }

    [AvaloniaFact]
    public async Task Analyzer_ProducesClickableGroups_ForMethod()
    {
        using var session = new TestSession();
        var vm = session.Vm;
        var assembly = await LoadSampleAsync(vm);
        var methodNode = assembly.FindTypeNode("DnSpy.SampleLibrary.TaskBoard")!.GetChildren()
            .First(n => n.Kind == AssemblyNodeKind.Method && n.Name == "BuildReportAsync");

        await vm.AnalyzeNodeAsync(methodNode);
        Assert.True(vm.IsBottomDockVisible);
        Assert.Equal(BottomDockTab.Analyzer, vm.SelectedBottomTab);
        Assert.True(vm.Analyzer.HasResult);
        Assert.True(vm.Analyzer.Groups.Count >= 4);
        Assert.Contains("callees", vm.Analyzer.Summary);
        Assert.DoesNotContain("Callees (4) (4)", string.Join("|", vm.Analyzer.Groups.Select(g => g.Header)));
        Assert.Contains(vm.Analyzer.Groups, g => g.Title == "Callees (4)");
        CapturePng(session.Window, "analyzer-dock");

        // A local callee item navigates to its declaring type/method document.
        var callee = vm.Analyzer.Groups.First(g => g.Title.StartsWith("Callees", StringComparison.Ordinal)).Items.First(i => i.CanNavigate);
        await vm.OpenAnalysisItemAsync(callee.Item);
        Assert.NotNull(vm.ActiveDocument);
    }

    [AvaloniaFact]
    public async Task MetadataDocument_ShowsRealMvidAndReferences()
    {
        using var session = new TestSession();
        var vm = session.Vm;
        var assembly = await LoadSampleAsync(vm);
        var doc = await vm.OpenMetadataAsync(assembly);
        Assert.Equal(CodeDocumentKind.Metadata, doc.Kind);
        Assert.Contains("MVID:", doc.Text);
        Assert.DoesNotContain("GuidHandle", doc.Text);
        Assert.Contains("System.Runtime", doc.Text);
        Assert.Contains(".NETCoreApp,Version=v11.0", doc.Text);
        Assert.Contains("PE / metadata overview", doc.StatusDetail);
        CapturePng(session.Window, "metadata-doc");
    }

    [AvaloniaFact]
    public async Task Find_MovesBetweenMatches_AndUpdatesStatus()
    {
        using var session = new TestSession();
        var vm = session.Vm;
        var assembly = await LoadSampleAsync(vm);
        var doc = await vm.OpenEntityAsync(assembly, assembly.FindTypeNode("DnSpy.SampleLibrary.TaskBoard")!, DecompilerLanguage.CSharp);
        Assert.NotNull(doc);

        doc!.OpenFind("StreamAsync");
        Assert.True(doc.IsFindVisible);
        Assert.True(doc.Matches.Count >= 2);
        Assert.Equal(0, doc.ActiveMatchIndex);
        Assert.StartsWith("1 of ", doc.FindStatus);

        doc.FindNext();
        Assert.Equal(1, doc.ActiveMatchIndex);
        Assert.StartsWith("2 of ", doc.FindStatus);
        doc.FindPrevious();
        Assert.Equal(0, doc.ActiveMatchIndex);

        doc.FindQuery = "definitely-not-in-this-type";
        Assert.Empty(doc.Matches);
        Assert.Equal("No results", doc.FindStatus);
        doc.CloseFind();
        Assert.False(doc.IsFindVisible);
        CapturePng(session.Window, "find-bar");
    }

    [AvaloniaFact]
    public async Task Tabs_OpenMultipleDocuments_CloseAndReturnToWelcome()
    {
        using var session = new TestSession();
        var vm = session.Vm;
        var assembly = await LoadSampleAsync(vm);
        var type = assembly.FindTypeNode("DnSpy.SampleLibrary.TaskBoard")!;
        var method = type.GetChildren().First(n => n.Kind == AssemblyNodeKind.Method && n.Name == "Classify");

        var d1 = await vm.OpenEntityAsync(assembly, type, DecompilerLanguage.CSharp);
        var d2 = await vm.OpenEntityAsync(assembly, method, DecompilerLanguage.CSharp, forceNewTab: true);
        var d3 = await vm.OpenMetadataAsync(assembly);
        Assert.Equal(3, vm.Documents.Count);
        Assert.Same(d3, vm.ActiveDocument);
        Assert.True(d3.IsActive);
        Assert.False(d1!.IsActive);

        vm.ActivateDocument(d2);
        Assert.Same(d2, vm.ActiveDocument);
        Assert.True(d2!.IsActive);
        Assert.Equal(0, vm.SelectedLanguageIndex);

        var bytes = CapturePng(session.Window, "multiple-tabs");
        Assert.True(bytes.Length > 20_000);

        vm.CloseDocument(d3);
        Assert.Equal(2, vm.Documents.Count);
        Assert.NotNull(vm.ActiveDocument);
        vm.CloseAllDocuments();
        Assert.Empty(vm.Documents);
        Assert.True(vm.IsWelcomeVisible);
        Assert.Null(vm.ActiveDocument);
        CapturePng(session.Window, "welcome-after-close");
    }

    [AvaloniaFact]
    public async Task ThemeSwitching_UpdatesPaletteAndResources()
    {
        using var session = new TestSession();
        await LoadSampleAsync(session.Vm);
        var app = Application.Current!;

        session.Vm.ApplyTheme(ThemeKind.Light);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(ThemeKind.Light, ThemeManager.CurrentKind);
        Assert.Equal(ThemeVariant.Light, app.RequestedThemeVariant);
        var bg = Assert.IsType<SolidColorBrush>(app.Resources["CodeBackgroundBrush"]);
        Assert.Equal(Color.Parse("#FFFFFF"), bg.Color);
        CapturePng(session.Window, "welcome-light");

        session.Vm.ApplyTheme(ThemeKind.Blue);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(ThemeKind.Blue, ThemeManager.CurrentKind);
        Assert.Equal(ThemeVariant.Light, app.RequestedThemeVariant);
        var windowBg = Assert.IsType<SolidColorBrush>(app.Resources["WindowBackgroundBrush"]);
        Assert.Equal(Color.Parse("#D6DBE9"), windowBg.Color);

        session.Vm.ApplyTheme(ThemeKind.Dark);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(ThemeVariant.Dark, app.RequestedThemeVariant);
        var codeBg = Assert.IsType<SolidColorBrush>(app.Resources["CodeBackgroundBrush"]);
        Assert.Equal(Color.Parse("#1E1E1E"), codeBg.Color);
    }

    [AvaloniaFact]
    public async Task ExportToDirectory_WritesProjectFromViewModel()
    {
        using var session = new TestSession();
        var vm = session.Vm;
        await LoadSampleAsync(vm);
        var target = Path.Combine(Path.GetTempPath(), "dnspy-next-vm-export-" + Guid.NewGuid().ToString("N"));
        try
        {
            var ok = await vm.ExportToDirectoryAsync(target);
            Assert.True(ok);
            Assert.True(Directory.Exists(target));
            Assert.NotEmpty(Directory.GetFiles(target, "*.csproj", SearchOption.TopDirectoryOnly));
            Assert.NotEmpty(Directory.GetFiles(target, "*.cs", SearchOption.AllDirectories));
            Assert.Equal(BottomDockTab.Output, vm.SelectedBottomTab);
            Assert.Contains(vm.Output.Entries, e => e.Message.Contains("Exported DnSpy.SampleLibrary", StringComparison.Ordinal));
        }
        finally
        {
            if (Directory.Exists(target))
                Directory.Delete(target, recursive: true);
        }
    }

    [AvaloniaFact]
    public async Task DragDropStyle_OpenRecentAndNavigation_WorkThroughViewModel()
    {
        using var session = new TestSession();
        var vm = session.Vm;
        Assert.True(await vm.OpenAssemblyAsync(SampleAssemblyPath, showErrors: false));
        Assert.Contains(vm.RecentFiles, f => f == Path.GetFullPath(SampleAssemblyPath));

        // Opening again reactivates the existing assembly instead of duplicating it.
        Assert.True(await vm.OpenAssemblyAsync(SampleAssemblyPath, showErrors: false));
        Assert.Single(vm.Workspace.Assemblies);
        Assert.Single(vm.Explorer.Roots);

        // Non-assembly input returns false and logs an error instead of throwing.
        var bad = Path.Combine(Path.GetTempPath(), "not-an-assembly-" + Guid.NewGuid().ToString("N") + ".dll");
        await File.WriteAllTextAsync(bad, "not a PE file");
        try
        {
            Assert.False(await vm.OpenAssemblyAsync(bad, showErrors: false));
            Assert.Contains(vm.Output.Entries, e => e.Level == OutputLevel.Error);
            Assert.Single(vm.Workspace.Assemblies);
        }
        finally
        {
            File.Delete(bad);
        }
    }

    [AvaloniaFact]
    public async Task Resize_And_Screenshot_DoNotThrow()
    {
        using var session = new TestSession(1100, 700);
        await LoadSampleAsync(session.Vm);
        var type = session.Vm.Workspace.Assemblies[0].FindTypeNode("DnSpy.SampleLibrary.WorkItem")!;
        await session.Vm.OpenEntityAsync(type.Assembly, type, DecompilerLanguage.CSharp);
        session.Window.Width = 1000;
        session.Window.Height = 680;
        ForceRender(session.Window);
        Assert.True(session.Window.Bounds.Width > 0);
        CapturePng(session.Window, "small-window");
    }
}
