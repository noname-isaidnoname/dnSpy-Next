using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Headless.XUnit;
using DnSpy.App.Automation;
using DnSpy.App.Services;
using DnSpy.App.ViewModels;
using DnSpy.Core;
using Xunit;

namespace DnSpy.App.Tests;

public sealed class SearchCommandLineParityTests
{
    private static string SampleAssemblyPath => typeof(DnSpy.SampleLibrary.TaskBoard).Assembly.Location;

    private sealed class Session : IDisposable
    {
        public string ProfileDirectory { get; }
        public MainWindowViewModel Vm { get; }

        public Session()
        {
            ProfileDirectory = Path.Combine(Path.GetTempPath(), "dnspy-next-cli-search-" + Guid.NewGuid().ToString("N"));
            Vm = new MainWindowViewModel(new SettingsService(ProfileDirectory), new HeadlessDialogService(), suppressStartupRestore: true);
        }

        public void Dispose()
        {
            try { Vm.ShutdownExtensions(); } catch { }
            try { if (Directory.Exists(ProfileDirectory)) Directory.Delete(ProfileDirectory, true); } catch { }
        }
    }

    [AvaloniaFact]
    public async Task ApplyCommandLineOptions_AppliesBaselineSearchForTypeAndSearchInLocation()
    {
        using var s = new Session();
        Assert.True(await s.Vm.OpenAssemblyAsync(SampleAssemblyPath, showErrors: false));
        var options = AppOptions.Parse(["--search-for", "m", "--search-in", "selected-files"]);
        await s.Vm.ApplyCommandLineOptionsAsync(options);
        Assert.Equal(15, s.Vm.Search.KindIndex);
        Assert.Equal(SearchTargetKind.Method, s.Vm.Search.SelectedTarget);
        Assert.Equal(1, s.Vm.Search.ScopeIndex);
        Assert.Equal(SearchScope.CurrentAssembly, s.Vm.Search.SelectedScope);
        Assert.True(s.Vm.IsBottomDockVisible);
        Assert.Equal(BottomDockTab.Search, s.Vm.SelectedBottomTab);
        Assert.Equal("", s.Vm.Search.Query);

        // Baseline --search is the query text, while --search-for only selects the kind and
        // --search-in only selects the location.
        var textOptions = AppOptions.Parse(["--search", "Classify"]);
        await s.Vm.ApplyCommandLineOptionsAsync(textOptions);
        Assert.Equal("Classify", s.Vm.Search.Query);
        Assert.Equal(15, s.Vm.Search.KindIndex);

        await s.Vm.RunSearchAsync(activatePanel: false);
        Assert.NotEmpty(s.Vm.Search.Groups);
        Assert.All(s.Vm.Search.Groups.SelectMany(g => g.Items), item => Assert.Contains("Method", item.KindLabel, StringComparison.OrdinalIgnoreCase));
    }

    [AvaloniaFact]
    public async Task ApplyCommandLineOptions_IgnoresUnknownSearchForAndSearchInAliases()
    {
        using var s = new Session();
        s.Vm.Search.KindIndex = 2;
        s.Vm.Search.ScopeIndex = 2;
        s.Vm.IsBottomDockVisible = false;
        var options = AppOptions.Parse(["--search-for", "bogus-kind", "--search-in", "bogus-location"]);
        await s.Vm.ApplyCommandLineOptionsAsync(options);
        Assert.Equal(2, s.Vm.Search.KindIndex);
        Assert.Equal(2, s.Vm.Search.ScopeIndex);
        Assert.False(s.Vm.IsBottomDockVisible);
    }

    [AvaloniaFact]
    public async Task ApplyCommandLineOptions_SearchInMapsAllBaselineLocations()
    {
        using var s = new Session();
        foreach (var (alias, expected) in new[] { ("a", 0), ("sel", 1), ("dir", 2), ("t", 3) })
        {
            var options = AppOptions.Parse(["--search-in", alias]);
            await s.Vm.ApplyCommandLineOptionsAsync(options);
            Assert.Equal(expected, s.Vm.Search.ScopeIndex);
        }
    }
}
