using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using DnSpy.App.Services;
using DnSpy.App.ViewModels;
using DnSpy.Core;
using Xunit;

namespace DnSpy.App.Tests;

/// <summary>
/// Search panel refresh parity: old SearchService restarted on document/assembly edits,
/// explicit loads/removals and scoped-selection changes, and cleared on workspace clear.
/// Also covers the String Searcher panel refresh on unloading in all-assemblies scope.
/// </summary>
public sealed class SearchParityTests
{
    private static string SampleAssemblyPath => typeof(DnSpy.SampleLibrary.TaskBoard).Assembly.Location;
    private static string CoreAssemblyPath => typeof(AssemblySearchService).Assembly.Location;

    private sealed class Session : IDisposable
    {
        public string ProfileDirectory { get; }
        public HeadlessDialogService Dialogs { get; }
        public MainWindowViewModel Vm { get; }

        public Session()
        {
            ProfileDirectory = Path.Combine(Path.GetTempPath(), "dnspy-next-search-" + Guid.NewGuid().ToString("N"));
            Dialogs = new HeadlessDialogService();
            Vm = new MainWindowViewModel(new SettingsService(ProfileDirectory), Dialogs, suppressStartupRestore: true);
            Vm.Search.LiveSearchEnabled = false;
            Vm.ShowBottomDock(BottomDockTab.Search);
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
            try { Vm.Workspace.Dispose(); } catch { }
            Dispatcher.UIThread.RunJobs();
            try { if (Directory.Exists(ProfileDirectory)) Directory.Delete(ProfileDirectory, true); } catch { }
        }
    }

    private static async Task WaitUntilAsync(Func<bool> condition, string? message = null, int timeoutMs = 8000)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        while (!condition() && Environment.TickCount64 < deadline)
        {
            await Task.Delay(5);
            Dispatcher.UIThread.RunJobs();
        }
        Assert.True(condition(), message ?? "Condition was not met before timeout.");
        Dispatcher.UIThread.RunJobs();
    }

    private static void PumpSearch()
    {
        Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaFact]
    public async Task SearchRefresh_RestartsOnDocumentModificationAndClearsOnWorkspaceClear()
    {
        using var s = new Session();
        var vm = s.Vm;
        var sample = await s.LoadSampleAsync();
        vm.Search.KindIndex = 1; // Types
        vm.Search.Query = "TaskBoard";
        await vm.RunSearchAsync();
        Assert.True(vm.Search.ResultCount > 0);
        Assert.True(vm.Search.HasSearched);

        // Simulate a metadata edit/document modification: rename TaskBoard* types and refresh the tree.
        foreach (var type in sample.Module.GetTypes().Where(t => t.Name.String.Contains("TaskBoard", StringComparison.Ordinal)).ToList())
            type.Name = type.Name.String.Replace("TaskBoard", "RenamedBoard", StringComparison.Ordinal);
        sample.RefreshTree();
        await WaitUntilAsync(() => vm.Search.HasSearched && !vm.Search.IsSearching && vm.Search.ResultCount == 0,
            "Search did not automatically restart after a document/assembly modification.");
        Assert.Equal("TaskBoard", vm.Search.Query);

        // Clear All Assemblies clears search results and the query (old collection Clear behavior).
        vm.Search.Query = "TaskBoard";
        await vm.RunSearchAsync();
        Assert.True(await vm.CloseAllAssembliesAsync());
        PumpSearch();
        Assert.Equal("", vm.Search.Query);
        Assert.False(vm.Search.HasSearched);
        Assert.False(vm.Search.HasResults);
        Assert.Equal(0, vm.Search.ResultCount);
        Assert.False(vm.Search.IsSearching);
    }

    [AvaloniaFact]
    public async Task SearchRefresh_RestartsOnExplicitAssemblyAddAndRemove()
    {
        using var s = new Session();
        var vm = s.Vm;
        await s.LoadSampleAsync();
        vm.Search.KindIndex = 1; // Types
        vm.Search.Query = "AssemblySearchService";
        await vm.RunSearchAsync();
        Assert.Equal(0, vm.Search.ResultCount);

        var secondDir = Path.Combine(Path.GetTempPath(), "dnspy-search-second-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(secondDir);
        var secondAssemblyPath = Path.Combine(secondDir, "DnSpy.Core.dll");
        File.Copy(CoreAssemblyPath, secondAssemblyPath, overwrite: true);
        try
        {
            Assert.True(await vm.OpenAssemblyAsync(secondAssemblyPath, showErrors: false));
            await WaitUntilAsync(() => vm.Search.HasSearched && !vm.Search.IsSearching && vm.Search.ResultCount > 0,
                "Search did not automatically restart after explicitly loading an assembly.");
            var coreAssembly = vm.Workspace.Assemblies.First(a =>
                string.Equals(a.Path, Path.GetFullPath(secondAssemblyPath), StringComparison.OrdinalIgnoreCase));

            // Unloading an assembly restarts the search too.
            vm.Workspace.UnloadAssembly(coreAssembly);
            await WaitUntilAsync(() => vm.Search.HasSearched && !vm.Search.IsSearching && vm.Search.ResultCount == 0,
                "Search did not automatically restart after removing an assembly.");
        }
        finally
        {
            try { Directory.Delete(secondDir, true); } catch { }
        }
    }

    [AvaloniaFact]
    public async Task SearchRefresh_AutoLoadedAssemblyDoesNotRestartSearch()
    {
        using var s = new Session();
        var vm = s.Vm;
        await s.LoadSampleAsync();
        vm.Search.KindIndex = 1;
        vm.Search.Query = "AssemblySearchService";
        await vm.RunSearchAsync();
        var completedBefore = vm.Search.HasSearched;
        Assert.Equal(0, vm.Search.ResultCount);

        var secondDir = Path.Combine(Path.GetTempPath(), "dnspy-search-auto-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(secondDir);
        var depPath = Path.Combine(secondDir, "DnSpy.Core.dll");
        File.Copy(CoreAssemblyPath, depPath, overwrite: true);
        try
        {
            Assert.True(await vm.OpenAssemblyAsync(depPath, showErrors: false, autoLoaded: true));
            for (int i = 0; i < 20; i++)
            {
                await Task.Delay(5);
                Dispatcher.UIThread.RunJobs();
            }
            Assert.True(completedBefore);
            Assert.Equal(0, vm.Search.ResultCount);
            Assert.False(vm.Search.IsSearching);

            // The next explicit restart sees the auto-loaded assembly.
            await vm.RunSearchAsync();
            Assert.True(vm.Search.ResultCount > 0);
        }
        finally
        {
            try { Directory.Delete(secondDir, true); } catch { }
        }
    }

    [AvaloniaFact]
    public async Task SearchRefresh_SelectionChangeRestartsScopedSearches()
    {
        using var s = new Session();
        var vm = s.Vm;
        var sample = await s.LoadSampleAsync();
        var secondDir = Path.Combine(Path.GetTempPath(), "dnspy-search-scope-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(secondDir);
        var secondPath = Path.Combine(secondDir, "DnSpy.Core.dll");
        File.Copy(CoreAssemblyPath, secondPath, overwrite: true);
        try
        {
            Assert.True(await vm.OpenAssemblyAsync(secondPath, showErrors: false));
            Dispatcher.UIThread.RunJobs();
            var coreAssembly = vm.Workspace.Assemblies.First(a =>
                string.Equals(a.Path, Path.GetFullPath(secondPath), StringComparison.OrdinalIgnoreCase));
            var taskBoard = sample.FindTypeNode("DnSpy.SampleLibrary.TaskBoard")!;
            var workItem = sample.FindTypeNode("DnSpy.SampleLibrary.WorkItem")!;
            var coreType = coreAssembly.EnumerateAllNodes().First(n => n.Kind == AssemblyNodeKind.Type && n.Name == "AssemblySearchService");
            vm.Search.KindIndex = 1; // Types

            // Selected files/current assembly scope.
            vm.Explorer.SelectNode(taskBoard);
            vm.Search.ScopeIndex = 1;
            vm.Search.Query = "TaskBoard";
            await vm.RunSearchAsync();
            await WaitUntilAsync(() => !vm.Search.IsSearching && vm.Search.HasSearched && vm.Search.ResultCount > 0,
                "Current-assembly search did not return TaskBoard results.");
            Assert.True(vm.Search.ResultCount > 0);
            vm.Explorer.SelectNode(coreType);
            await WaitUntilAsync(() => !vm.Search.IsSearching && vm.Search.HasSearched && vm.Search.ResultCount == 0,
                "Current-assembly search did not restart when selection changed to another assembly.");
            vm.Explorer.SelectNode(taskBoard);
            await WaitUntilAsync(() => !vm.Search.IsSearching && vm.Search.ResultCount > 0,
                "Current-assembly search did not restart when selection changed back.");

            // Same-folder scope.
            vm.Search.ScopeIndex = 2;
            await WaitUntilAsync(() => !vm.Search.IsSearching && vm.Search.ResultCount > 0,
                "Same-folder search did not refresh after switching scope.");
            vm.Explorer.SelectNode(coreType);
            await WaitUntilAsync(() => !vm.Search.IsSearching && vm.Search.ResultCount == 0,
                "Same-folder search did not restart when selection changed to another folder.");
            vm.Explorer.SelectNode(taskBoard);
            await WaitUntilAsync(() => !vm.Search.IsSearching && vm.Search.ResultCount > 0,
                "Same-folder search did not restart when selection changed back.");

            // Selected type scope.
            vm.Search.ScopeIndex = 3;
            await WaitUntilAsync(() => !vm.Search.IsSearching && vm.Search.ResultCount > 0,
                "Selected-type search did not refresh after switching scope.");
            vm.Explorer.SelectNode(workItem);
            await WaitUntilAsync(() => !vm.Search.IsSearching && vm.Search.ResultCount == 0,
                "Selected-type search did not restart when selected type changed.");
            vm.Explorer.SelectNode(taskBoard);
            await WaitUntilAsync(() => !vm.Search.IsSearching && vm.Search.ResultCount > 0,
                "Selected-type search did not restart when selection changed back.");

            // Clearing the query clears stale results.
            vm.Search.Query = "";
            Assert.False(vm.Search.HasResults);
            Assert.False(vm.Search.HasSearched);
            Assert.Equal(0, vm.Search.ResultCount);
        }
        finally
        {
            try { Directory.Delete(secondDir, true); } catch { }
        }
    }

    [AvaloniaFact]
    public async Task SearchPanel_ClearCommandClearsQueryAndResults()
    {
        using var s = new Session();
        var vm = s.Vm;
        await s.LoadSampleAsync();
        vm.Search.KindIndex = 1;
        vm.Search.Query = "TaskBoard";
        await vm.RunSearchAsync();
        Assert.True(vm.Search.ResultCount > 0);
        Assert.True(vm.Search.ClearCommand.CanExecute(null));

        vm.Search.ClearCommand.Execute(null);
        Assert.Equal("", vm.Search.Query);
        Assert.False(vm.Search.HasSearched);
        Assert.False(vm.Search.HasResults);
        Assert.Equal(0, vm.Search.ResultCount);
    }

    [AvaloniaFact]
    public async Task SearchPanel_HidingToolWindowClearsQueryAndResults()
    {
        using var s = new Session();
        var vm = s.Vm;
        await s.LoadSampleAsync();
        vm.Search.KindIndex = 1;
        vm.Search.Query = "TaskBoard";
        await vm.RunSearchAsync();
        Assert.True(vm.Search.ResultCount > 0);

        vm.HideToolWindow(MainWindowViewModel.ToolWindowIds.Search);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("", vm.Search.Query);
        Assert.False(vm.Search.HasSearched);
        Assert.False(vm.Search.HasResults);
        Assert.Equal(0, vm.Search.ResultCount);
    }

    [AvaloniaFact]
    public async Task StringSearcher_UnloadingAssemblyRefreshesAllScopeResults()
    {
        using var s = new Session();
        var vm = s.Vm;
        var sample = await s.LoadSampleAsync();
        vm.StringSearcher.Query = "critical:";
        await vm.StringSearcher.RunSearchAsync();
        Assert.True(vm.StringSearcher.HasSearched);
        Assert.True(vm.StringSearcher.Results.Count > 0);

        // All-assemblies scope (empty _scope): unloading an assembly must restart the scan.
        vm.Workspace.UnloadAssembly(sample);
        await WaitUntilAsync(() => !vm.StringSearcher.IsScanning && vm.StringSearcher.Results.Count == 0,
            "String Searcher did not refresh after unloading an assembly in all-assemblies scope.");
    }
}
