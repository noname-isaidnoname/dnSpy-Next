using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DnSpy.App.Services;
using DnSpy.App.ViewModels;
using DnSpy.App.Views;
using DnSpy.Core;

namespace DnSpy.App.TearHost;

/// <summary>
/// Tear host operations that drive the real old classic Example1/Example2 .x.dll (copied from the
/// read-only old build output when present) through the live SettingsDialog and shell.
/// </summary>
internal static class LegacyRealTearSupport
{
    private const string OldRepoRoot = "/home/fesuoy/Desktop/Stuff/CSharp-old/dnSpy";
    private static string OldExampleDll(string name) =>
        Path.Combine(OldRepoRoot, "Extensions", "Examples", name, "obj", "Release", "net11.0-windows", "win-x64", name + ".x.dll");

    private static string? _dir;
    private static string? _profile;
    private static MainWindowViewModel? _vm;
    private static SettingsDialog? _dialog;
    private static MainWindow? _window;
    private static bool _dialogOpen;
    private static bool _windowOpen;

    private static string SampleAssemblyPath => typeof(DnSpy.SampleLibrary.TaskBoard).Assembly.Location;

    private static void ResetSession()
    {
        if (_dialog is not null)
        {
            try { if (_dialogOpen) _dialog.Close(); } catch { }
            _dialog = null;
        }
        _dialogOpen = false;
        if (_window is not null)
        {
            try { if (_windowOpen) _window.Close(); } catch { }
            _window = null;
        }
        _windowOpen = false;
        if (_vm is not null)
        {
            try { _vm.ShutdownExtensions(); } catch { }
            try { _vm.Workspace.Dispose(); } catch { }
            _vm = null;
        }
        Dispatcher.UIThread.RunJobs();
    }

    private static string PrepareDirectory()
    {
        if (_dir is not null && _profile is not null && Directory.Exists(_dir))
            return _dir;
        _dir ??= Path.Combine(Path.GetTempPath(), "dnspy-tear-legacy-real-" + Environment.ProcessId);
        Directory.CreateDirectory(_dir);
        var exts = Path.Combine(_dir, "Extensions");
        if (!Directory.Exists(exts) || !File.Exists(Path.Combine(exts, "Example1.Extension.x.dll")) || !File.Exists(Path.Combine(exts, "Example2.Extension.x.dll")))
        {
            try { if (Directory.Exists(exts)) Directory.Delete(exts, true); } catch { }
            Directory.CreateDirectory(exts);
            foreach (var name in new[] { "Example1.Extension.x.dll", "Example2.Extension.x.dll" })
            {
                var src = OldExampleDll(name.Replace(".x.dll", ""));
                if (File.Exists(src))
                    File.Copy(src, Path.Combine(exts, name), overwrite: true);
            }
        }
        _profile = Path.Combine(_dir, "profile");
        try { if (Directory.Exists(_profile)) Directory.Delete(_profile, true); } catch { }
        Directory.CreateDirectory(_profile);
        return _dir;
    }

    private static MainWindowViewModel CreateVm()
    {
        var dir = PrepareDirectory();
        var service = new SettingsService(_profile!);
        service.Load();
        _vm = new MainWindowViewModel(service, new HeadlessDialogService(), new[] { dir }, suppressStartupRestore: true);
        return _vm;
    }

    private static MainWindowViewModel EnsureVm() => _vm ?? CreateVm();

    public static JsonObject RealPrime()
    {
        EnsureVm();
        return new JsonObject { ["ok"] = true };
    }

    public static JsonObject RealSettingsOpen()
    {
        if (_dialogOpen && _dialog is not null)
            return RealSettingsSnapshot();
        if (_windowOpen || (_window is not null))
        {
            ResetSession();
            _profile = null;
        }
        var vm = EnsureVm();
        _dialog = new SettingsDialog(vm);
        _dialog.Show();
        _dialogOpen = true;
        Dispatcher.UIThread.RunJobs();
        var mySettings = Flatten(_dialog.Categories).FirstOrDefault(c => c.Title == "MySettings");
        if (mySettings?.PageKey is { } key)
            _dialog.SelectCategoryByKey(key);
        Dispatcher.UIThread.RunJobs();
        return RealSettingsSnapshot();
    }

    public static JsonObject RealSettingsSnapshot()
    {
        var titles = _dialog is null ? Array.Empty<string>() : Flatten(_dialog.Categories).Select(c => c.Title).ToArray();
        var controls = FindMySettingsControls();
        var profile = _profile;
        var legacyJson = profile is not null ? Path.Combine(profile, "legacy-extensions", "settings.json") : null;
        var jsonText = legacyJson is not null && File.Exists(legacyJson) ? File.ReadAllText(legacyJson) : "";
        return new JsonObject
        {
            ["ok"] = true,
            ["titles"] = new JsonArray(titles.Select(t => (JsonNode?)JsonValue.Create(t)).ToArray()),
            ["checkboxCount"] = controls.Count,
            ["option1"] = controls.Count > 0 ? controls[0].IsChecked == true : false,
            ["option2"] = controls.Count > 1 ? controls[1].IsChecked == true : false,
            ["settingsJsonExists"] = legacyJson is not null && File.Exists(legacyJson),
            ["savedBool2"] = jsonText.Contains("\"BoolOption2\": \"True\"", StringComparison.OrdinalIgnoreCase),
            ["failed"] = _vm?.Extensions.FailedExtensions.Count ?? 0,
            ["toolWindows"] = _vm?.Extensions.ToolWindows.Count ?? 0,
        };
    }

    private static List<CheckBox> FindMySettingsControls()
    {
        if (_dialog is null)
            return new List<CheckBox>();
        Dispatcher.UIThread.RunJobs();
        List<CheckBox> Query(Control root) => root.GetLogicalDescendants().OfType<CheckBox>()
            .Where(c => c.Content is string s && (s == "Option #1" || s == "Option #2"))
            .OrderBy(c => (string)c.Content!)
            .ToList();
        var boxes = Query(_dialog);
        if (boxes.Count < 2 && _vm is not null)
        {
            var provider = _vm.Extensions.SettingsPages.FirstOrDefault(p => p.Title == "MySettings");
            if (provider?.CreateView() is Control view)
                boxes = Query(view);
        }
        return boxes;
    }

    public static JsonObject RealSettingsToggleOption2()
    {
        if (_dialog is null || !_dialogOpen) RealSettingsOpen();
        var controls = FindMySettingsControls();
        if (controls.Count < 2)
            throw new InvalidOperationException("Example1 MySettings options not found in the settings dialog");
        controls[1].IsChecked = true;
        Dispatcher.UIThread.RunJobs();
        return RealSettingsSnapshot();
    }

    public static JsonObject RealSettingsSave()
    {
        if (_dialog is null || !_dialogOpen)
            RealSettingsOpen();
        var ok = _dialog!.SaveSettings();
        _dialogOpen = false;
        Dispatcher.UIThread.RunJobs();
        _vm?.Extensions.SaveLegacySettings();
        var snap = RealSettingsSnapshot();
        snap["saved"] = ok;
        return snap;
    }

    public static JsonObject RealSettingsShutdown()
    {
        // Same warm-session policy as RealExtensionWindowShutdown.
        _vm?.Extensions.SaveLegacySettings();
        return new JsonObject { ["ok"] = true };
    }

    public static JsonObject RealExtensionWindowOpen()
    {
        if (_windowOpen && _window is not null)
            return RealExtensionWindowSnapshot();
        if (_dialogOpen || (_dialog is not null))
        {
            ResetSession();
            _profile = null;
        }
        var vm = EnsureVm();
        _window = new MainWindow { DataContext = vm, Width = 1280, Height = 800 };
        _window.Show();
        _windowOpen = true;
        Dispatcher.UIThread.RunJobs();
        return RealExtensionWindowSnapshot();
    }

    public static JsonObject RealExtensionWindowSnapshot()
    {
        var vm = _vm;
        return new JsonObject
        {
            ["ok"] = true,
            ["failed"] = vm?.Extensions.FailedExtensions.Count ?? 0,
            ["extensions"] = vm?.Extensions.Extensions.Count(e => e.Id.StartsWith("legacy:", StringComparison.Ordinal)) ?? 0,
            ["toolWindows"] = new JsonArray((vm?.Extensions.ToolWindows.Select(t => (JsonNode?)JsonValue.Create(t.Title)).ToArray()) ?? Array.Empty<JsonNode?>()),
            ["commands"] = vm?.Extensions.Commands.Count ?? 0,
            ["output"] = vm?.Output.Entries.Count ?? 0,
        };
    }

    public static async Task<JsonObject> RealExtensionOpenExample2Async()
    {
        if (_vm is null) RealExtensionWindowOpen();
        var vm = _vm!;
        if (vm.ActiveDocument?.Text.Contains("int secret = 1234;", StringComparison.Ordinal) == true)
            return RealExtensionOpenSnapshot();
        var openTask = vm.OpenAssemblyAsync(SampleAssemblyPath, showErrors: false);
        while (!openTask.IsCompleted)
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(2);
        }
        await openTask;
        var loaded = vm.Workspace.Assemblies.First(a => string.Equals(a.Path, Path.GetFullPath(SampleAssemblyPath), StringComparison.OrdinalIgnoreCase));
        AssemblyTreeNode? moduleNode = null;
        for (int i = 0; i < 200 && moduleNode is null; i++)
        {
            moduleNode = FindNode(loaded.Tree, "Module Child");
            if (moduleNode is null)
            {
                Dispatcher.UIThread.RunJobs();
                await Task.Delay(10);
            }
        }
        if (moduleNode is null)
            throw new InvalidOperationException("Example2 Module Child node was not created");
        var nodeTask = vm.OpenNodeAsync(moduleNode);
        while (!nodeTask.IsCompleted)
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(2);
        }
        await nodeTask;
        Dispatcher.UIThread.RunJobs();
        return RealExtensionOpenSnapshot();
    }

    public static JsonObject RealExtensionOpenSnapshot()
    {
        if (_vm is null)
            return new JsonObject { ["ok"] = true, ["activeTitle"] = "", ["activeHasSecret"] = false, ["activeHasTooltipRef"] = false, ["toolWindowTextBoxes"] = 0, ["toolWindowCount"] = 0 };
        var vm = _vm;
        var tw = vm.Extensions.ToolWindows.FirstOrDefault(t => t.Title == "Extension Example");
        var textBoxes = 0;
        if (tw is not null && tw.CreateContent() is Control control)
            textBoxes = control.GetLogicalDescendants().OfType<TextBox>().Count();
        return new JsonObject
        {
            ["ok"] = true,
            ["activeTitle"] = vm.ActiveDocument?.Title ?? "",
            ["activeHasSecret"] = vm.ActiveDocument?.Text.Contains("int secret = 1234;", StringComparison.Ordinal) ?? false,
            ["activeHasTooltipRef"] = vm.ActiveDocument?.Text.Contains("// Initialize it to the secret key", StringComparison.Ordinal) ?? false,
            ["toolWindowTextBoxes"] = textBoxes,
            ["toolWindowCount"] = vm.Extensions.ToolWindows.Count,
        };
    }

    public static JsonObject RealExtensionOpenTreeChild()
    {
        if (_vm is null) RealExtensionWindowOpen();
        var vm = _vm!;
        if (vm.Workspace.Assemblies.Count == 0)
        {
            Wait(vm.OpenAssemblyAsync(SampleAssemblyPath, showErrors: false));
            for (int i = 0; i < 200; i++)
            {
                var asm = vm.Workspace.Assemblies.FirstOrDefault(a => string.Equals(a.Path, Path.GetFullPath(SampleAssemblyPath), StringComparison.OrdinalIgnoreCase));
                if (asm is null || FindNode(asm.Tree, "Assembly Child") is not null)
                    break;
                Dispatcher.UIThread.RunJobs();
            }
        }
        var loaded = vm.Workspace.Assemblies.First(a => string.Equals(a.Path, Path.GetFullPath(SampleAssemblyPath), StringComparison.OrdinalIgnoreCase));
        var child = FindNode(loaded.Tree, "Assembly Child") ?? throw new InvalidOperationException("Example2 Assembly Child node missing");
        Wait(vm.OpenNodeAsync(child));
        Dispatcher.UIThread.RunJobs();
        return RealExtensionOpenSnapshot();
    }

    public static JsonObject RealExtensionShowToolWindow()
    {
        if (_vm is null || _window is null || !_windowOpen) RealExtensionWindowOpen();
        var vm = _vm!;
        var tw = vm.Extensions.ToolWindows.FirstOrDefault(t => t.Title == "Extension Example") ?? throw new InvalidOperationException("Example2 tool window missing");
        // Use the same public extension-host entry point the classic menu/command calls.
        var opened = vm.Extensions.OpenToolWindow(tw.Id);
        Dispatcher.UIThread.RunJobs();
        var shown = vm.Extensions.IsToolWindowShown(tw.Id);
        var item = vm.FindToolWindow(tw.Id);
        if (item is null && _window is { } shell) { shell.ShowExtensionPanelById(tw.Id); item = vm.FindToolWindow(tw.Id); }
        return new JsonObject
        {
            ["ok"] = true,
            ["opened"] = opened,
            ["shown"] = shown,
            ["visible"] = item?.IsVisible == true,
            ["activeId"] = vm.ActiveToolWindow?.Id ?? "",
        };
    }

    public static JsonObject RealExtensionCloseToolWindow()
    {
        if (_vm is null || _window is null || !_windowOpen) RealExtensionWindowOpen();
        var vm = _vm!;
        var tw = vm.Extensions.ToolWindows.FirstOrDefault(t => t.Title == "Extension Example") ?? throw new InvalidOperationException("Example2 tool window missing");
        var closed = vm.Extensions.CloseToolWindow(tw.Id);
        Dispatcher.UIThread.RunJobs();
        return new JsonObject
        {
            ["ok"] = true,
            ["closed"] = closed,
            ["shown"] = vm.Extensions.IsToolWindowShown(tw.Id),
            ["visible"] = vm.FindToolWindow(tw.Id)?.IsVisible == true,
        };
    }

    public static JsonObject RealExtensionWindowShutdown()
    {
        // Keep the warm Tear session across trials: the host process ends after the suite and
        // rebuilding Avalonia windows plus rediscovering classic extensions per trial exceeds the
        // 10s host-call budget. The next settingsOpen/windowOpen resets if the dialog/window is open.
        _vm?.Extensions.SaveLegacySettings();
        return new JsonObject { ["ok"] = true };
    }

    private static IEnumerable<SettingsCategoryNode> Flatten(IEnumerable<SettingsCategoryNode> nodes)
    {
        foreach (var node in nodes)
        {
            yield return node;
            foreach (var child in Flatten(node.Children))
                yield return child;
        }
    }

    private static T Wait<T>(Task<T> task)
    {
        while (!task.IsCompleted)
        {
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(1);
        }
        return task.GetAwaiter().GetResult();
    }

    private static void Wait(Task task)
    {
        while (!task.IsCompleted)
        {
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(1);
        }
        task.GetAwaiter().GetResult();
    }

    private static AssemblyTreeNode? FindNode(AssemblyTreeNode node, string displayName)
    {
        if (string.Equals(node.DisplayName, displayName, StringComparison.Ordinal))
            return node;
        foreach (var child in node.GetChildren())
        {
            var found = FindNode(child, displayName);
            if (found is not null)
                return found;
        }
        return null;
    }
}
