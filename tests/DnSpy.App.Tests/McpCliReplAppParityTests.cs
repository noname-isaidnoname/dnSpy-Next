using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using DnSpy.App.Services;
using DnSpy.App.ViewModels;
using DnSpy.Core;
using DnSpy.Extensions;
using Xunit;

namespace DnSpy.App.Tests;

public sealed class McpCliReplAppParityTests
{
    private static string SampleAssemblyPath => typeof(DnSpy.SampleLibrary.TaskBoard).Assembly.Location;

    private sealed class Session : IDisposable
    {
        public string ProfileDirectory { get; }
        public SettingsService Settings { get; }
        public HeadlessDialogService Dialogs { get; } = new();
        public MainWindowViewModel Vm { get; }

        public Session()
        {
            ProfileDirectory = Path.Combine(Path.GetTempPath(), "dnspy-next-mcp-tests-" + Guid.NewGuid().ToString("N"));
            Settings = new SettingsService(ProfileDirectory);
            Vm = new MainWindowViewModel(Settings, Dialogs);
        }

        public void Dispose()
        {
            try { Vm.ShutdownExtensions(); } catch { }
            try { Directory.Delete(ProfileDirectory, true); } catch { }
        }
    }

    [AvaloniaFact]
    public async Task InAppMcpHost_HealthInitializeStreamableAndResources()
    {
        using var s = new Session();
        var host = new InAppMcpHost(s.Vm);
        await host.StartAsync("127.0.0.1", 0);
        try
        {
            Assert.True(host.IsRunning);
            Assert.NotNull(host.Endpoint);
            using var http = new HttpClient { BaseAddress = new Uri(host.Endpoint!) };
            var health = await http.GetStringAsync("/health");
            using (var doc = JsonDocument.Parse(health))
                Assert.Equal("ok", doc.RootElement.GetProperty("status").GetString());

            var initBody = """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-03-26"}}""";
            using var initContent = new StringContent(initBody, Encoding.UTF8, "application/json");
            var initResponse = await http.PostAsync("/", initContent);
            Assert.Equal(HttpStatusCode.OK, initResponse.StatusCode);
            Assert.True(initResponse.Headers.Contains("Mcp-Session-Id"));
            var initText = await initResponse.Content.ReadAsStringAsync();
            using (var doc = JsonDocument.Parse(initText))
            {
                Assert.Equal("2025-03-26", doc.RootElement.GetProperty("result").GetProperty("protocolVersion").GetString());
                Assert.True(doc.RootElement.GetProperty("result").GetProperty("capabilities").TryGetProperty("resources", out _));
            }

            using var notifContent = new StringContent("""{"jsonrpc":"2.0","method":"notifications/initialized"}""", Encoding.UTF8, "application/json");
            var notifResponse = await http.PostAsync("/", notifContent);
            Assert.Equal(HttpStatusCode.Accepted, notifResponse.StatusCode);

            using var resContent = new StringContent("""{"jsonrpc":"2.0","id":2,"method":"resources/list"}""", Encoding.UTF8, "application/json");
            var resResponse = await http.PostAsync("/", resContent);
            var resText = await resResponse.Content.ReadAsStringAsync();
            using (var doc = JsonDocument.Parse(resText))
                Assert.Equal(6, doc.RootElement.GetProperty("result").GetProperty("resources").GetArrayLength());

            using var statusContent = new StringContent("""{"jsonrpc":"2.0","id":3,"method":"nope"}""", Encoding.UTF8, "application/json");
            var errResponse = await http.PostAsync("/", statusContent);
            using (var doc = JsonDocument.Parse(await errResponse.Content.ReadAsStringAsync()))
                Assert.Equal(-32601, doc.RootElement.GetProperty("error").GetProperty("code").GetInt32());
        }
        finally
        {
            await host.StopAsync();
        }
    }

    [AvaloniaFact]
    public async Task InAppMcpHost_ToolsOpenFilesAndDecompileThroughAppWorkspace()
    {
        using var s = new Session();
        var host = new InAppMcpHost(s.Vm);
        await host.StartAsync("127.0.0.1", 0);
        try
        {
            using var http = new HttpClient { BaseAddress = new Uri(host.Endpoint!) };
            var openArgs = JsonSerializer.Serialize(new
            {
                jsonrpc = "2.0",
                id = 1,
                method = "tools/call",
                @params = new { name = "open_files", arguments = new { paths = new[] { SampleAssemblyPath } } },
            });
            using var openContent = new StringContent(openArgs, Encoding.UTF8, "application/json");
            var openText = await (await http.PostAsync("/", openContent)).Content.ReadAsStringAsync();
            using (var doc = JsonDocument.Parse(openText))
                Assert.False(doc.RootElement.GetProperty("result").GetProperty("isError").GetBoolean());
            Assert.Contains(s.Vm.Workspace.Assemblies, a => a.Name == "DnSpy.SampleLibrary");

            var decompileArgs = JsonSerializer.Serialize(new
            {
                jsonrpc = "2.0",
                id = 2,
                method = "tools/call",
                @params = new { name = "decompile_method", arguments = new { assembly = SampleAssemblyPath, type = "TaskBoard", method = "Classify", include_state_machine = true } },
            });
            using var decContent = new StringContent(decompileArgs, Encoding.UTF8, "application/json");
            var decText = await (await http.PostAsync("/", decContent)).Content.ReadAsStringAsync();
            using (var doc = JsonDocument.Parse(decText))
            {
                var result = doc.RootElement.GetProperty("result");
                Assert.False(result.GetProperty("isError").GetBoolean(), result.ToString());
                Assert.Contains("Classify", result.GetProperty("content")[0].GetProperty("text").GetString());
            }
        }
        finally
        {
            await host.StopAsync();
        }
    }

    [AvaloniaFact]
    public async Task StringSearcherPanel_ClientFilterSortOptionsAndScope()
    {
        using var s = new Session();
        Assert.True(await s.Vm.OpenAssemblyAsync(SampleAssemblyPath, showErrors: false));
        var assembly = s.Vm.Workspace.FindByPath(SampleAssemblyPath)!;
        s.Vm.StringSearcher.SetScope(assembly);
        s.Vm.StringSearcher.Query = "critical:";
        await s.Vm.StringSearcher.RunSearchAsync();
        Assert.NotEmpty(s.Vm.StringSearcher.Results);
        Assert.All(s.Vm.StringSearcher.Results, r => Assert.Contains("critical:", r.Info.Literal, StringComparison.OrdinalIgnoreCase));
        s.Vm.StringSearcher.Query = "definitely-no-such-string";
        var none = await s.Vm.StringSearcher.RunSearchAsync();
        Assert.Equal(0, none);
        s.Vm.StringSearcher.Query = "";
        await s.Vm.StringSearcher.RunSearchAsync();
        Assert.NotEmpty(s.Vm.StringSearcher.Results);
        s.Vm.StringSearcher.UseRegex = true;
        s.Vm.StringSearcher.Query = "[";
        await s.Vm.StringSearcher.RunSearchAsync();
        Assert.False(s.Vm.StringSearcher.IsRegexValid);
        Assert.NotEmpty(s.Vm.StringSearcher.RegexError);
        s.Vm.StringSearcher.UseRegex = false;
        s.Vm.StringSearcher.Query = "critical";
        s.Vm.StringSearcher.SortBy("Referrer");
        Assert.NotEmpty(s.Vm.StringSearcher.Results);
        s.Vm.StringSearcher.ShowCompilerGenerated = false;
        s.Vm.StringSearcher.RefreshIfStarted();
    }

    [AvaloniaFact]
    public async Task StringSearcher_PersistsQuery_AndDoesNotRestoreStaleResultFilter()
    {
        string profile = Path.Combine(Path.GetTempPath(), "dnspy-next-ss-persist-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(profile);
        MainWindowViewModel? vm = null;
        MainWindowViewModel? reloaded = null;
        try
        {
            vm = new MainWindowViewModel(new SettingsService(profile), new HeadlessDialogService(), suppressStartupRestore: true);
            Assert.True(await vm.OpenAssemblyAsync(SampleAssemblyPath, showErrors: false));
            var assembly = vm.Workspace.FindByPath(SampleAssemblyPath)!;
            vm.StringSearcher.SetScope(assembly);
            vm.StringSearcher.Query = "critical:";
            await vm.StringSearcher.RunSearchAsync();
            Assert.Equal("critical:", vm.Settings.StringSearcherFilterText);
            Assert.Equal("critical:", new SettingsService(profile).Load().StringSearcherFilterText);

            reloaded = new MainWindowViewModel(new SettingsService(profile), new HeadlessDialogService(), suppressStartupRestore: true);
            Assert.Equal("critical:", reloaded.StringSearcher.Query);
            Assert.Equal("", reloaded.StringSearcher.FilterText);
            Assert.True(await reloaded.OpenAssemblyAsync(SampleAssemblyPath, showErrors: false));
            reloaded.StringSearcher.SetScope(reloaded.Workspace.FindByPath(SampleAssemblyPath)!);
            reloaded.StringSearcher.Query = "definitely-no-such-string";
            await reloaded.StringSearcher.RunSearchAsync();
            Assert.Equal("definitely-no-such-string", reloaded.Settings.StringSearcherFilterText);
            Assert.Empty(reloaded.StringSearcher.Results);
        }
        finally
        {
            try { vm?.ShutdownExtensions(); } catch { }
            try { reloaded?.ShutdownExtensions(); } catch { }
            try { if (Directory.Exists(profile)) Directory.Delete(profile, true); } catch { }
        }
    }

    [AvaloniaFact]
    public async Task Analyzer_LazyChildrenAndOptionsPersist()
    {
        using var s = new Session();
        Assert.True(await s.Vm.OpenAssemblyAsync(SampleAssemblyPath, showErrors: false));
        var assembly = s.Vm.Workspace.FindByPath(SampleAssemblyPath)!;
        var typeNode = assembly.FindTypeNode("DnSpy.SampleLibrary.TaskBoard")!;
        var methodNode = typeNode.GetChildren().First(n => n.Kind == AssemblyNodeKind.Method && n.Name == "BuildReportAsync");
        await s.Vm.AnalyzeNodeAsync(methodNode);
        var root = s.Vm.Analyzer.ActiveRoot!;
        var group = root.Groups.First(g => g.Title.StartsWith("Callees", StringComparison.Ordinal));
        var item = group.Items.First(i => i.CanNavigate);
        Assert.True(item.IsExpandable);
        Assert.False(string.IsNullOrEmpty(item.ExpandGlyph));
        await item.ToggleExpandAsync();
        Assert.True(item.IsExpanded);
        s.Vm.Analyzer.ShowTokens = false;
        s.Vm.Analyzer.SyntaxHighlight = false;
        s.Vm.Analyzer.SingleClickExpands = false;
        Assert.False(s.Vm.Settings.AnalyzerShowTokens);
        Assert.False(s.Vm.Settings.AnalyzerSyntaxHighlight);
        Assert.False(s.Vm.Settings.AnalyzerSingleClickExpands);
    }


    [AvaloniaFact]
    public async Task OutputHighlightCurrentLineAndVirtualSpaceRenderAndPersist()
    {
        using var s = new Session();
        s.Vm.ShowBottomDock(BottomDockTab.Output);
        s.Vm.Output.Add("out-one", OutputLevel.Info);
        s.Vm.Output.Add("out-two", OutputLevel.Warning);
        var window = new DnSpy.App.Views.MainWindow { DataContext = s.Vm, Width = 1200, Height = 800 };
        window.Show();
        try
        {
            DnSpy.App.Tests.McpCliReplAppParityTestsHelper.Render(window);
            var view = window.GetVisualDescendants().OfType<DnSpy.App.Views.OutputPanelView>().First();
            var current = s.Vm.Output.FilteredEntries.Last();
            s.Vm.Output.CurrentEntry = current;
            s.Vm.Output.HighlightCurrentLine = true;
            Assert.True(current.IsCurrent);
            var brush = Assert.IsAssignableFrom<Avalonia.Media.ISolidColorBrush>(current.RowBackground);
            Assert.NotEqual(Avalonia.Media.Colors.Transparent, brush.Color);
            s.Vm.Output.HighlightCurrentLine = false;
            Assert.Equal(Avalonia.Media.Colors.Transparent,
                Assert.IsAssignableFrom<Avalonia.Media.ISolidColorBrush>(current.RowBackground).Color);
            Assert.False(s.Vm.Settings.OutputHighlightCurrentLine);

            s.Vm.Output.ShowVirtualSpace = true;
            DnSpy.App.Tests.McpCliReplAppParityTestsHelper.Render(window);
            Assert.True(s.Vm.Settings.OutputShowVirtualSpace);
            Assert.True(view.VirtualSpaceBottomPadding > 0, "virtual-space bottom padding was not applied");
            Assert.NotNull(view.EntriesScrollViewer);
            Assert.True(view.EntriesScrollViewer!.Padding.Bottom > 0);
            s.Vm.Output.ShowVirtualSpace = false;
            DnSpy.App.Tests.McpCliReplAppParityTestsHelper.Render(window);
            Assert.Equal(0, view.VirtualSpaceBottomPadding);
        }
        finally
        {
            try { window.Close(); } catch { }
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaFact]
    public async Task Example1_ContextMenuAppearsAndRuns_AndToolWindowUsesSingleDockApi()
    {
        using var s = new Session();
        Assert.True(await s.Vm.OpenAssemblyAsync(SampleAssemblyPath, showErrors: false));
        var window = new DnSpy.App.Views.MainWindow { DataContext = s.Vm, Width = 1200, Height = 800 };
        window.Show();
        try
        {
            DnSpy.App.Tests.McpCliReplAppParityTestsHelper.Render(window);
            var explorer = s.Vm.Explorer;
            Assert.NotNull(explorer.Roots.FirstOrDefault());
            var nodeVm = explorer.Roots[0];
            var method = typeof(DnSpy.App.Views.MainWindow).GetMethod("BuildExplorerContextMenu",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
            var menu = Assert.IsType<Avalonia.Controls.ContextMenu>(method.Invoke(window, new object?[] { nodeVm }));
            var exampleMenu = menu.Items.OfType<Avalonia.Controls.MenuItem>()
                .FirstOrDefault(m => (m.Header?.ToString() ?? "") == "Example 1");
            Assert.NotNull(exampleMenu);
            var leaf = exampleMenu!.Items.OfType<Avalonia.Controls.MenuItem>()
                .FirstOrDefault(m => (m.Header?.ToString() ?? "") == "Context Command");
            Assert.NotNull(leaf);
            leaf!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.MenuItem.ClickEvent));
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.Contains(s.Dialogs.Messages, m => m.Message.Contains("Context Command from Example 1", StringComparison.Ordinal));

            Assert.Contains(s.Vm.Extensions.Panels, p => p.Id == "DnSpy.Examples.Example2.ToolWindow");
            string? openedId = null;
            s.Vm.Extensions.ToolWindowOpenRequested += (_, id) => openedId = id;
            Assert.True(s.Vm.Extensions.OpenToolWindow("DnSpy.Examples.Example2.ToolWindow"));
            Assert.Equal("DnSpy.Examples.Example2.ToolWindow", openedId);
            Assert.Equal("DnSpy.Examples.Example2.ToolWindow", s.Vm.Extensions.ActiveToolWindowId);
            Assert.False(s.Vm.Extensions.OpenToolWindow("no.such.tool.window"));
        }
        finally
        {
            try { window.Close(); } catch { }
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaFact]
    public async Task VbRepl_SharpRAndPrintWorkLive()
    {
        using var s = new Session();
        s.Vm.SetReplLanguage("VB");
        s.Vm.ScriptCode = "#r \"" + SampleAssemblyPath + "\"";
        await s.Vm.RunScriptAsync();
        s.Vm.ScriptCode = "PrintLine(new DnSpy.SampleLibrary.WorkItem(7, \"vb-live\").ToString())";
        await s.Vm.RunScriptAsync();
        Assert.Contains("#7", s.Vm.ScriptOutput);
        Assert.Contains("vb-live", s.Vm.ScriptOutput);
        s.Vm.ScriptCode = "Print(\"vb-print-live\")";
        await s.Vm.RunScriptAsync();
        Assert.Contains("vb-print-live", s.Vm.ScriptOutput);
    }
}


internal static class McpCliReplAppParityTestsHelper
{
    public static void Render(Avalonia.Controls.Window window)
    {
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Avalonia.Headless.AvaloniaHeadlessPlatform.ForceRenderTimerTick(2);
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
    }
}
