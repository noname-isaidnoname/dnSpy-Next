using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.LogicalTree;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DnSpy.App.Automation;
using DnSpy.App.Services;
using DnSpy.App.ViewModels;
using DnSpy.App.Views;
using DnSpy.Core;
using Xunit;

namespace DnSpy.App.Tests;

public sealed class WindowsParityTests
{
    [Fact]
    public void JitDebugInfoParserReadsWindowsStructure()
    {
        var buffer = new byte[80];
        BitConverter.GetBytes((uint)80).CopyTo(buffer, 0);
        BitConverter.GetBytes((uint)9).CopyTo(buffer, 4);
        BitConverter.GetBytes((uint)0x1234).CopyTo(buffer, 8);
        BitConverter.GetBytes((uint)0).CopyTo(buffer, 12);
        BitConverter.GetBytes(0x1111111122222222UL).CopyTo(buffer, 16);
        BitConverter.GetBytes(0x3333333344444444UL).CopyTo(buffer, 24);
        BitConverter.GetBytes(0x5555555566666666UL).CopyTo(buffer, 32);
        BitConverter.GetBytes(0x7777777788888888UL).CopyTo(buffer, 40);
        BitConverter.GetBytes(0x99999999AAAAAAAAUL).CopyTo(buffer, 48);
        BitConverter.GetBytes(0xBBBBBBBBCCCCCCCCUL).CopyTo(buffer, 56);
        BitConverter.GetBytes(0xDDDDDDDDEEEEEEEEUL).CopyTo(buffer, 64);
        BitConverter.GetBytes(0xFFFFFFFF00000001UL).CopyTo(buffer, 72);
        Assert.True(JitDebugService.TryParseJitDebugInfo(buffer, out var info, out var error));
        Assert.Null(error);
        Assert.Equal(80u, info.Size);
        Assert.Equal(9u, info.ProcessorArchitecture);
        Assert.Equal(0x1234u, info.ThreadId);
        Assert.Equal(0x1111111122222222UL, info.Reserved1);
        Assert.Equal(0x5555555566666666UL, info.Context);
        Assert.Equal(0x7777777788888888UL, info.ExceptionRecord);
        Assert.Equal(0x99999999AAAAAAAAUL, info.ModuleName);
        Assert.Equal(0xBBBBBBBBCCCCCCCCUL, info.Process);
        Assert.Equal(0xDDDDDDDDEEEEEEEEUL, info.Thread);
        Assert.Equal(0xFFFFFFFF00000001UL, info.BaseOfImage);
        Assert.False(JitDebugService.TryParseJitDebugInfo(new byte[16], out _, out var shortError));
        Assert.Contains("too small", shortError);
    }

    [Fact]
    public void JitDebugCommandLineFlagsAreParsedAndHandledCrossPlatform()
    {
        var options = AppOptions.Parse(new[] { "-p", "4242", "-e", "0x1a2b", "--jdinfo", "7ffc1234" });
        Assert.Equal(4242, options.DebugAttachPid);
        Assert.Equal(0x1a2bu, options.DebugEvent);
        Assert.Equal(0x7ffc1234UL, options.JitDebugInfo);
        Assert.True(options.HasWindowsJitArguments);

        // --jdinfo is a bare hexadecimal address (baseline prepends 0x).
        var hex = AppOptions.Parse(new[] { "--jdinfo", "1234" });
        Assert.Equal(0x1234UL, hex.JitDebugInfo);
        var prefixed = AppOptions.Parse(new[] { "--jdinfo", "0x10" });
        Assert.Equal(0x10UL, prefixed.JitDebugInfo);

        var result = JitDebugService.Process(options);
        Assert.True(result.IsJitInvocation);
        Assert.Equal(OperatingSystem.IsWindows(), result.IsWindows);
        if (!OperatingSystem.IsWindows())
        {
            Assert.Contains(result.Warnings, w => w.Contains("Windows", StringComparison.OrdinalIgnoreCase));
            Assert.Equal(4242, result.TargetPid);
        }
    }

    [Fact]
    public void RestartAsAdministratorBuildsRunAsStartInfoAndHandlesPlatformsGracefully()
    {
        var psi = WindowsElevationService.BuildRestartStartInfo(new[] { "--select", "Foo" }, @"C:\Tools\dnSpy.exe", @"C:\Tools\dnSpy.dll");
        Assert.NotNull(psi);
        Assert.Equal(@"C:\Tools\dnSpy.exe", psi!.FileName);
        Assert.Equal("runas", psi.Verb);
        Assert.True(psi.UseShellExecute);
        Assert.Equal(new[] { "--select", "Foo" }, psi.ArgumentList.ToArray());

        var dotnetPsi = WindowsElevationService.BuildRestartStartInfo(Array.Empty<string>(), @"C:\Program Files\dotnet\dotnet.exe", @"C:\Tools\dnSpy.dll");
        Assert.NotNull(dotnetPsi);
        Assert.Equal(new[] { @"C:\Tools\dnSpy.dll" }, dotnetPsi!.ArgumentList.ToArray());

        if (!OperatingSystem.IsWindows())
        {
            Assert.False(WindowsElevationService.IsSupported);
            Assert.True(WindowsElevationService.IsCommandVisible);
            var result = WindowsElevationService.RestartElevated();
            Assert.False(result.Success);
            Assert.Contains("only supported on Windows", result.Message, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void ClassicGacAndFileListsAreScanned()
    {
        var dir = Path.Combine(Path.GetTempPath(), "dnspy-gac-fixture-" + Guid.NewGuid().ToString("N"));
        var gacRoot = Path.Combine(dir, "gac");
        var fileListDir = Path.Combine(dir, "filelists");
        Directory.CreateDirectory(fileListDir);
        var sample = typeof(DnSpy.SampleLibrary.TaskBoard).Assembly.Location;
        var sample2 = typeof(DnSpy.Core.AssemblyWorkspace).Assembly.Location;
        var v2Dir = Path.Combine(gacRoot, "GAC_MSIL", "DnSpy.SampleLibrary", "4.0.0.0__b77a5c561934e089");
        var v4Dir = Path.Combine(gacRoot, "GAC_MSIL", "DnSpy.Core", "v4.0_4.1.0.0__b77a5c561934e089");
        Directory.CreateDirectory(v2Dir);
        Directory.CreateDirectory(v4Dir);
        File.Copy(sample, Path.Combine(v2Dir, "DnSpy.SampleLibrary.dll"));
        File.Copy(sample2, Path.Combine(v4Dir, "DnSpy.Core.dll"));
        File.WriteAllText(Path.Combine(fileListDir, "Legacy.FileList.xml"), $"""
<FileList name="Legacy FileList">
  <File name="{System.Security.SecurityElement.Escape(sample)}" type="file" />
</FileList>
""");
        var previousGac = Environment.GetEnvironmentVariable("DNSPY_CLASSIC_GAC_DIR");
        var previousLists = Environment.GetEnvironmentVariable("DNSPY_FILELISTS_DIRECTORY");
        Environment.SetEnvironmentVariable("DNSPY_CLASSIC_GAC_DIR", gacRoot);
        Environment.SetEnvironmentVariable("DNSPY_FILELISTS_DIRECTORY", fileListDir);
        try
        {
            var classic = GacCatalog.GetAssemblies(includeRuntime: false, includeClassicGac: true, includeFileLists: false);
            var e1 = Assert.Single(classic, e => e.Name == "DnSpy.SampleLibrary");
            Assert.Equal(GacAssemblySource.ClassicGac, e1.Source);
            Assert.Equal("4.0.0.0", e1.Version);
            Assert.Equal("b77a5c561934e089", e1.PublicKeyToken);
            var e2 = Assert.Single(classic, e => e.Name == "DnSpy.Core");
            Assert.Equal("4.1.0.0", e2.Version);
            Assert.Equal(Path.GetFullPath(Path.Combine(v4Dir, "DnSpy.Core.dll")), e2.Path);
            Assert.Equal(Path.GetFullPath(Path.Combine(v2Dir, "DnSpy.SampleLibrary.dll")),
                GacCatalog.FindInClassicGac("DnSpy.SampleLibrary, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089"));

            var lists = GacCatalog.GetFileLists();
            var legacy = lists.First(l => l.Name == "Legacy FileList");
            Assert.Contains(Path.GetFullPath(sample), legacy.Files);
            Assert.Contains(lists, l => l.Name == "Default (Core / Runtime)" && l.Files.Count > 0);

            // Runtime/TPA scanning works on every platform.
            var all = GacCatalog.GetAssemblies();
            Assert.Contains(all, e => e.Source == GacAssemblySource.Runtime || e.Source == GacAssemblySource.SharedFramework);
            Assert.Contains(all, e => e.Source == GacAssemblySource.ClassicGac && e.Name == "DnSpy.SampleLibrary");
        }
        finally
        {
            Environment.SetEnvironmentVariable("DNSPY_CLASSIC_GAC_DIR", previousGac);
            Environment.SetEnvironmentVariable("DNSPY_FILELISTS_DIRECTORY", previousLists);
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [Fact]
    public void ClassicGacScansMonoLayoutAndSkipsNativeDlls()
    {
        var dir = Path.Combine(Path.GetTempPath(), "dnspy-mono-gac-fixture-" + Guid.NewGuid().ToString("N"));
        var monoRoot = Path.Combine(dir, "mono-gac");
        var monoDir = Path.Combine(monoRoot, "DnSpy.SampleLibrary", "4.0.0.0__b77a5c561934e089");
        Directory.CreateDirectory(monoDir);
        var sample = typeof(DnSpy.SampleLibrary.TaskBoard).Assembly.Location;
        var monoDll = Path.Combine(monoDir, "DnSpy.SampleLibrary.dll");
        File.Copy(sample, monoDll);
        var previousGac = Environment.GetEnvironmentVariable("DNSPY_CLASSIC_GAC_DIR");
        var previousLists = Environment.GetEnvironmentVariable("DNSPY_FILELISTS_DIRECTORY");
        Environment.SetEnvironmentVariable("DNSPY_CLASSIC_GAC_DIR", monoRoot);
        try
        {
            var entries = GacCatalog.GetAssemblies(includeRuntime: false, includeClassicGac: true, includeFileLists: false);
            var mono = Assert.Single(entries, e => string.Equals(e.Path, Path.GetFullPath(monoDll), StringComparison.OrdinalIgnoreCase));
            Assert.Equal("DnSpy.SampleLibrary", mono.Name);
            Assert.Equal("4.0.0.0", mono.Version);
            Assert.Equal("b77a5c561934e089", mono.PublicKeyToken);
            Assert.Equal(GacAssemblySource.ClassicGac, mono.Source);
            Assert.Equal(Path.GetFullPath(monoDll),
                GacCatalog.FindInClassicGac("DnSpy.SampleLibrary, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089"));

            // Native DLLs in user FileLists (no classic GAC fallback identity) must be skipped.
            var listDir = Path.Combine(dir, "filelists");
            Directory.CreateDirectory(listDir);
            var fakeNative = Path.Combine(dir, "coreclr.dll");
            File.WriteAllBytes(fakeNative, new byte[] { 0x4D, 0x5A, 0, 0, 1, 2, 3 });
            var escapedNative = System.Security.SecurityElement.Escape(fakeNative)!;
            File.WriteAllText(Path.Combine(listDir, "Native.FileList.xml"),
                "<FileList name=\"Native List\"><File name=\"" + escapedNative + "\" type=\"user-file\" /></FileList>");
            Environment.SetEnvironmentVariable("DNSPY_FILELISTS_DIRECTORY", listDir);
            var withLists = GacCatalog.GetAssemblies(includeRuntime: false, includeClassicGac: false, includeFileLists: true);
            Assert.DoesNotContain(withLists, e => string.Equals(Path.GetFileName(e.Path), "coreclr.dll", StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain(withLists, e => string.Equals(e.Path, Path.GetFullPath(fakeNative), StringComparison.OrdinalIgnoreCase));

            // A non-PE file inside a classic GAC layout still gets its fallback identity from directories.
            var classicNativeDir = Path.Combine(monoRoot, "Fake.Native", "1.0.0.0__1234567890abcdef");
            Directory.CreateDirectory(classicNativeDir);
            var classicNative = Path.Combine(classicNativeDir, "Fake.Native.dll");
            File.WriteAllBytes(classicNative, new byte[] { 1, 2, 3 });
            var classicEntries = GacCatalog.GetAssemblies(includeRuntime: false, includeClassicGac: true, includeFileLists: false);
            Assert.Contains(classicEntries, e => string.Equals(e.Path, Path.GetFullPath(classicNative), StringComparison.OrdinalIgnoreCase) && e.Name == "Fake.Native" && e.Version == "1.0.0.0" && e.PublicKeyToken == "1234567890abcdef");
        }
        finally
        {
            Environment.SetEnvironmentVariable("DNSPY_CLASSIC_GAC_DIR", previousGac);
            Environment.SetEnvironmentVariable("DNSPY_FILELISTS_DIRECTORY", previousLists);
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [AvaloniaFact]
    public async Task RestartAsAdministratorPromptsBeforeLaunchAndAbortsOnCancel()
    {
        var dir = Path.Combine(Path.GetTempPath(), "dnspy-restart-admin-" + Guid.NewGuid().ToString("N"));
        var profile = Path.Combine(dir, "profile");
        try
        {
            var dialogs = new HeadlessDialogService();
            var elevation = new FakeElevationService(dialogs);
            var vm = new MainWindowViewModel(new SettingsService(profile), dialogs, suppressStartupRestore: true, elevationService: elevation);
            Assert.True(await vm.OpenAssemblyAsync(typeof(DnSpy.SampleLibrary.TaskBoard).Assembly.Location, showErrors: false));
            var loaded = Assert.Single(vm.Workspace.Assemblies);
            Assert.True(new MetadataEditor().CreateType(loaded, new TypeDefOptions { Namespace = "Restart", Name = "Dirty" }).Success);
            Assert.True(vm.HasModifiedDocumentsOrAssemblies);

            dialogs.UnsavedChangesResponses.Enqueue(UnsavedChangesAction.Cancel);
            vm.RestartAsAdministratorCommand.Execute(null);
            Assert.Equal(0, elevation.LaunchCalls);
            Assert.Single(dialogs.SaveChangesCalls);
            Assert.Contains("canceled", vm.StatusMessage, StringComparison.OrdinalIgnoreCase);
            Assert.False(elevation.SawSavePromptBeforeLaunch);

            int launchedEvents = 0;
            vm.RestartAsAdministratorStarted += (_, _) => launchedEvents++;
            dialogs.UnsavedChangesResponses.Enqueue(UnsavedChangesAction.DontSave);
            vm.RestartAsAdministratorCommand.Execute(null);
            Assert.Equal(1, elevation.LaunchCalls);
            Assert.Equal(2, dialogs.SaveChangesCalls.Count);
            Assert.True(elevation.SawSavePromptBeforeLaunch);
            Assert.Equal(1, launchedEvents);
            Assert.Contains("Restarted as Administrator", vm.StatusMessage);
            vm.Workspace.Dispose();
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    private sealed class FakeElevationService : IWindowsElevationService
    {
        private readonly HeadlessDialogService _dialogs;
        public FakeElevationService(HeadlessDialogService dialogs) => _dialogs = dialogs;
        public int LaunchCalls { get; private set; }
        public bool SawSavePromptBeforeLaunch { get; private set; }
        public bool IsSupported => true;
        public bool IsRunningAsAdministrator() => false;
        public bool IsCommandVisible => true;
        public ElevationRestartResult RestartElevated(IReadOnlyList<string>? arguments = null, string? executablePath = null, string? entryAssemblyPath = null, Func<ProcessStartInfo, System.Diagnostics.Process?>? starter = null)
        {
            LaunchCalls++;
            SawSavePromptBeforeLaunch = _dialogs.SaveChangesCalls.Count > 0;
            return new ElevationRestartResult(true, false, true, "Restarted as Administrator.");
        }
    }

    [Fact]
    public void WindowsShellIntegrationRegistersAndCleansUpRegistryEntries()
    {
        var registry = new InMemoryRegistryStore();
        var service = new WindowsShellIntegrationService(registry, forceSupported: true, () => @"C:\Tools\dnSpy.exe");
        Assert.False(service.QueryEnabled());

        var result = service.SetEnabled(true);
        Assert.True(result.Success, result.Message);
        Assert.True(service.QueryEnabled());
        Assert.Equal("dllfile", registry.GetValue(@"Software\Classes\.dll", ""));
        Assert.Equal("\"C:\\Tools\\dnSpy.exe\" -- \"%1\"",
            registry.GetValue(@"Software\Classes\dllfile\shell\Open with dnSpy\command", ""));

        // Simulate an existing ProgId on .dll so cleanup preserves it.
        registry.SetValue(@"Software\Classes\.dll", "", "Existing.Dll");
        registry.SetValue(@"Software\Classes\Existing.Dll\shell\Existing\command", "", "old");

        var unregister = service.SetEnabled(false);
        Assert.True(unregister.Success, unregister.Message);
        Assert.False(service.QueryEnabled());
        Assert.Null(registry.GetValue(@"Software\Classes\dllfile", null));
        Assert.Null(registry.GetValue(@"Software\Classes\.exe", ""));
        Assert.Equal("Existing.Dll", registry.GetValue(@"Software\Classes\.dll", ""));
        Assert.Equal("old", registry.GetValue(@"Software\Classes\Existing.Dll\shell\Existing\command", ""));

        // Partial registration reports null.
        registry.SetValue(@"Software\Classes\.exe", "", "exefile");
        registry.SetValue(@"Software\Classes\exefile\shell\Open with dnSpy\command", "", "cmd");
        Assert.Null(service.QueryEnabled());
    }

    [Fact]
    public void WindowsShellIntegrationIsSafeOnOtherPlatforms()
    {
        if (OperatingSystem.IsWindows())
            return;
        Assert.False(WindowsShellIntegrationService.Default.IsSupported);
        Assert.False(WindowsShellIntegrationService.Default.QueryEnabled());
        var result = WindowsShellIntegrationService.Default.SetEnabled(true);
        Assert.False(result.Success);
        Assert.Contains("only supported on Windows", result.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ExplorerIntegrationSettingRoundTripsInProfile()
    {
        var dir = Path.Combine(Path.GetTempPath(), "dnspy-explorer-setting-" + Guid.NewGuid().ToString("N"));
        try
        {
            var profile = Path.Combine(dir, "profile");
            var service = new SettingsService(profile);
            var loaded = service.Load();
            Assert.False(loaded.WindowsExplorerIntegration);
            loaded.WindowsExplorerIntegration = true;
            service.Save();
            var reloaded = new SettingsService(profile).Load();
            Assert.True(reloaded.WindowsExplorerIntegration);
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }


    [AvaloniaFact]
    public void ChoiceMessageDialogRendersClassicButtonFlags()
    {
        ThemeManager.Apply(ThemeKind.Dark);
        var dialog = new ChoiceMessageDialog("Legacy Prompt", "Choose an option", dnSpy.Contracts.App.MsgBoxButton.OK | dnSpy.Contracts.App.MsgBoxButton.Cancel);
        dialog.Show();
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick(2);
        Dispatcher.UIThread.RunJobs();
        var labels = dialog.GetLogicalDescendants().OfType<Button>().Select(b => b.Content?.ToString()).ToList();
        Assert.Contains("OK", labels);
        Assert.Contains("Cancel", labels);
        var frame = dialog.CaptureRenderedFrame();
        Assert.NotNull(frame);
        var artifacts = Path.Combine(Path.GetTempPath(), "dnspy-next-headless-tests");
        Directory.CreateDirectory(artifacts);
        frame!.Save(Path.Combine(artifacts, "choice-message-dialog.png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
        dialog.Close();
        Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaFact]
    public void WindowsExplorerIntegrationOption_IsVisibleInSettingsAndPersists()
    {
        var dir = Path.Combine(Path.GetTempPath(), "dnspy-windows-shell-ui-" + Guid.NewGuid().ToString("N"));
        var profile = Path.Combine(dir, "profile");
        var previousLog = Environment.GetEnvironmentVariable("LEGACY_FIXTURE_LOG");
        try
        {
            var settings = new SettingsService(profile);
            var vm = new MainWindowViewModel(settings, new HeadlessDialogService(), suppressStartupRestore: true);
            vm.ApplyTheme(ThemeKind.Dark);
            var window = new MainWindow { DataContext = vm, Width = 1360, Height = 860 };
            window.Show();
            Dispatcher.UIThread.RunJobs();
            Assert.NotNull(window.GetVisualDescendants().OfType<Menu>().FirstOrDefault());
            var restartItem = window.GetLogicalDescendants().OfType<MenuItem>()
                .FirstOrDefault(i => string.Equals(i.Name, "FileRestartAsAdministratorMenuItem", StringComparison.Ordinal));
            Assert.NotNull(restartItem);
            if (!OperatingSystem.IsWindows())
            {
                vm.RestartAsAdministratorCommand.Execute(null);
                Assert.Contains("only supported on Windows", vm.StatusMessage, StringComparison.OrdinalIgnoreCase);
            }

            var dialog = new SettingsDialog(vm);
            dialog.Show();
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick(2);
            Dispatcher.UIThread.RunJobs();
            var checkbox = dialog.GetVisualDescendants().OfType<CheckBox>()
                .FirstOrDefault(c => string.Equals(c.Name, "WindowsExplorerIntegrationCheckBox", StringComparison.Ordinal));
            Assert.NotNull(checkbox);
            Assert.Equal(OperatingSystem.IsWindows(), checkbox!.IsEnabled);
            Assert.False(dialog.WorkingSettings.WindowsExplorerIntegration);
            dialog.WorkingSettings.WindowsExplorerIntegration = true;
            var generalPage = dialog.GetLogicalDescendants().OfType<ScrollViewer>()
                .FirstOrDefault(v => string.Equals(v.Name, "PageEnvironmentGeneral", StringComparison.Ordinal));
            generalPage?.ScrollToEnd();
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick(2);
            Dispatcher.UIThread.RunJobs();
            var frame = dialog.CaptureRenderedFrame();
            Assert.NotNull(frame);
            var artifacts = Path.Combine(Path.GetTempPath(), "dnspy-next-headless-tests");
            Directory.CreateDirectory(artifacts);
            var pngPath = Path.Combine(artifacts, "windows-parity-general-settings.png");
            frame!.Save(pngPath, Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
            Assert.True(File.Exists(pngPath));
            Assert.True(dialog.SaveSettings());
            Dispatcher.UIThread.RunJobs();
            var reloaded = new SettingsService(profile).Load();
            Assert.True(reloaded.WindowsExplorerIntegration);
            try { window.Close(); } catch { }
            Dispatcher.UIThread.RunJobs();
        }
        finally
        {
            Environment.SetEnvironmentVariable("LEGACY_FIXTURE_LOG", previousLog);
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    private sealed class InMemoryRegistryStore : IRegistryStore
    {
        private readonly Dictionary<string, InMemoryKey> _keys = new(StringComparer.OrdinalIgnoreCase);
        private static string Normalize(string path) => path.Trim('\\');
        private InMemoryKey? Find(string path) => _keys.TryGetValue(Normalize(path), out var key) ? key : null;
        private InMemoryKey GetOrCreate(string path)
        {
            var norm = Normalize(path);
            var parts = norm.Split('\\', StringSplitOptions.RemoveEmptyEntries);
            var current = "";
            InMemoryKey? last = null;
            foreach (var part in parts)
            {
                current = current.Length == 0 ? part : current + "\\" + part;
                if (!_keys.TryGetValue(current, out var existing))
                    _keys[current] = existing = new InMemoryKey(this, current);
                last = existing;
            }
            return last ?? new InMemoryKey(this, norm);
        }
        public IRegistryKey? OpenSubKey(string path) => Find(path);
        public IRegistryKey CreateSubKey(string path) => GetOrCreate(path);
        public void DeleteSubKeyTree(string path)
        {
            var norm = Normalize(path);
            if (!_keys.ContainsKey(norm))
                throw new ArgumentException("Missing registry key: " + path);
            _keys.Remove(norm);
            var prefix = norm + "\\";
            foreach (var child in _keys.Keys.Where(k => k.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).ToList())
                _keys.Remove(child);
        }
        public string? GetValue(string path, string? name) => Find(path)?.GetValue(name);
        public void SetValue(string path, string? name, string value) => GetOrCreate(path).SetValue(name, value);

        private sealed class InMemoryKey : IRegistryKey
        {
            private readonly InMemoryRegistryStore _store;
            private readonly string _path;
            private readonly Dictionary<string, string> _values = new(StringComparer.OrdinalIgnoreCase);
            public InMemoryKey(InMemoryRegistryStore store, string path) { _store = store; _path = path; }
            public string? GetValue(string? name) => _values.TryGetValue(name ?? "", out var value) ? value : null;
            public void SetValue(string? name, string value) => _values[name ?? ""] = value;
            public void DeleteValue(string? name, bool throwOnMissingValue)
            {
                if (!_values.Remove(name ?? "") && throwOnMissingValue)
                    throw new ArgumentException("Missing value: " + name);
            }
            public IRegistryKey? OpenSubKey(string name) => _store.OpenSubKey(_path + "\\" + name);
            public IRegistryKey CreateSubKey(string name) => _store.CreateSubKey(_path + "\\" + name);
            public void DeleteSubKeyTree(string name, bool throwOnMissingSubKey)
            {
                var full = _path + "\\" + name;
                if (!throwOnMissingSubKey && !_store._keys.ContainsKey(full))
                    return;
                _store.DeleteSubKeyTree(full);
            }
            public string[] GetSubKeyNames()
            {
                var prefix = _path + "\\";
                return _store._keys.Keys.Where(k => k.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    .Select(k => k[prefix.Length..].Split('\\')[0]).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            }
            public void Dispose() { }
        }
    }
}
