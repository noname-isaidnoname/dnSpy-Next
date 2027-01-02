using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DnSpy.App.Services;
using DnSpy.App.ViewModels;
using DnSpy.App.Views;
using Xunit;

namespace DnSpy.App.Tests;

/// <summary>
/// Real old classic .x.dll UI/settings page/command verification against the new host. Uses the
/// read-only old build output by copying it to a temp directory (never writes into the old tree).
/// </summary>
public sealed class LegacyRealOldUiTests
{
    private const string OldRepoRoot = "/home/fesuoy/Desktop/Stuff/CSharp-old/dnSpy";
    private static string OldBinDir => Path.Combine(OldRepoRoot, "dnSpy", "dnSpy", "dnSpy", "bin", "Release", "net11.0-windows", "win-x64");
    private static string OldExampleDll(string name) => Path.Combine(OldRepoRoot, "Extensions", "Examples", name, "obj", "Release", "net11.0-windows", "win-x64", name + ".x.dll");
    private static string OldMcpDll => Path.Combine(OldBinDir, "dnSpy.Extension.MCP.x.dll");

    private static bool HasOldExample1 => File.Exists(OldExampleDll("Example1.Extension"));
    private static bool HasOldMcp => File.Exists(OldMcpDll);
    private static bool HasOldBundled => Directory.Exists(OldBinDir) && Directory.EnumerateFiles(OldBinDir, "*.x.dll").Any();

    private static string CreateTemp()
    {
        var dir = Path.Combine(Path.GetTempPath(), "dnspy-old-ui-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void CopyIfExists(string source, string destDir)
    {
        if (!File.Exists(source)) return;
        Directory.CreateDirectory(destDir);
        File.Copy(source, Path.Combine(destDir, Path.GetFileName(source)), overwrite: true);
    }

    private static IEnumerable<SettingsCategoryNode> FlattenCategories(IEnumerable<SettingsCategoryNode> nodes)
    {
        foreach (var node in nodes)
        {
            yield return node;
            foreach (var child in FlattenCategories(node.Children))
                yield return child;
        }
    }

    private static List<CheckBox> CheckBoxes(Control root)
    {
        var list = root.GetLogicalDescendants().OfType<CheckBox>().ToList();
        if (root is CheckBox self)
            list.Insert(0, self);
        return list;
    }

    private static List<TextBox> TextBoxes(Control root)
    {
        var list = root.GetLogicalDescendants().OfType<TextBox>().ToList();
        if (root is TextBox self)
            list.Insert(0, self);
        return list;
    }

    [AvaloniaFact]
    public void OldExample1XamlSettingsPagePersistsAcrossProfileRestart()
    {
        if (!HasOldExample1)
            return;
        var dir = CreateTemp();
        try
        {
            var exts = Path.Combine(dir, "Extensions");
            CopyIfExists(OldExampleDll("Example1.Extension"), exts);
            var profile = Path.Combine(dir, "profile");

            // First run: old Example1's MySettingsControl.xaml (compiled BAML UserControl) binds to
            // the copied MySettings instance; toggling the second checkbox and pressing OK must
            // call MySettings.Clone()->newSettings copy through OnApply and write via
            // ISettingsService.RecreateSection for GUID A308405D-...
            var vm1 = new MainWindowViewModel(new SettingsService(profile), new HeadlessDialogService(), new[] { dir }, suppressStartupRestore: true);
            var dialog1 = new SettingsDialog(vm1);
            dialog1.Show();
            Dispatcher.UIThread.RunJobs();
            Assert.Contains(FlattenCategories(dialog1.Categories), c => c.Title == "MySettings");
            var provider1 = vm1.Extensions.SettingsPages.Single(p => p.Title == "MySettings");
            var view1 = Assert.IsAssignableFrom<Control>(provider1.CreateView());
            var boxes1 = CheckBoxes(view1);
            Assert.Equal(2, boxes1.Count);
            Assert.True(boxes1[0].IsChecked);
            Assert.False(boxes1[1].IsChecked);
            boxes1[1].IsChecked = true;
            Dispatcher.UIThread.RunJobs();
            Assert.True(dialog1.SaveSettings());
            dialog1.Close();
            Dispatcher.UIThread.RunJobs();
            vm1.Extensions.SaveLegacySettings();
            vm1.ShutdownExtensions();

            var legacyJson = Path.Combine(profile, "legacy-extensions", "settings.json");
            Assert.True(File.Exists(legacyJson));
            var json = File.ReadAllText(legacyJson);
            Assert.Contains("A308405D-0DF5-4C56-8B1E-8CE7BA6365E1", json, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("\"BoolOption2\": \"True\"", json, StringComparison.OrdinalIgnoreCase);

            // Second run: MySettingsImpl reads the previously saved attributes from
            // legacy-extensions/settings.json via ISettingsService.GetOrCreateSection.
            var vm2 = new MainWindowViewModel(new SettingsService(profile), new HeadlessDialogService(), new[] { dir }, suppressStartupRestore: true);
            var dialog2 = new SettingsDialog(vm2);
            dialog2.Show();
            Dispatcher.UIThread.RunJobs();
            var provider2 = vm2.Extensions.SettingsPages.Single(p => p.Title == "MySettings");
            var view2 = Assert.IsAssignableFrom<Control>(provider2.CreateView());
            var boxes2 = CheckBoxes(view2);
            Assert.Equal(2, boxes2.Count);
            Assert.True(boxes2[0].IsChecked);
            Assert.True(boxes2[1].IsChecked);
            dialog2.Close();
            Dispatcher.UIThread.RunJobs();
            vm2.ShutdownExtensions();
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [AvaloniaFact]
    public void OldExample1SettingsControlRendersInsideSettingsDialog()
    {
        if (!HasOldExample1)
            return;
        var dir = CreateTemp();
        try
        {
            var exts = Path.Combine(dir, "Extensions");
            CopyIfExists(OldExampleDll("Example1.Extension"), exts);
            var profile = Path.Combine(dir, "profile");
            var vm = new MainWindowViewModel(new SettingsService(profile), new HeadlessDialogService(), new[] { dir }, suppressStartupRestore: true);
            var window = new MainWindow { DataContext = vm, Width = 1280, Height = 800 };
            window.Show();
            Dispatcher.UIThread.RunJobs();
            var dialog = new SettingsDialog(vm);
            dialog.Show();
            Dispatcher.UIThread.RunJobs();
            var pageNode = FlattenCategories(dialog.Categories).Single(c => c.Title == "MySettings");
            Assert.NotNull(pageNode.PageKey);
            Assert.True(dialog.SelectCategoryByKey(pageNode.PageKey!));
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick(2);
            Dispatcher.UIThread.RunJobs();
            var frame = window.CaptureRenderedFrame();
            Assert.NotNull(frame);
            var artifacts = Path.Combine(Path.GetTempPath(), "dnspy-next-headless-tests");
            Directory.CreateDirectory(artifacts);
            var pngPath = Path.Combine(artifacts, "legacy-real-example1-settings.png");
            frame!.Save(pngPath, Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
            Assert.True(File.Exists(pngPath));
            var dialogFrame = dialog.CaptureRenderedFrame();
            Assert.NotNull(dialogFrame);
            var dialogPngPath = Path.Combine(artifacts, "legacy-real-example1-settings-dialog.png");
            dialogFrame!.Save(dialogPngPath, Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
            Assert.True(new FileInfo(dialogPngPath).Length > 5_000);
            var checkBoxLabels = dialog.GetVisualDescendants().OfType<CheckBox>()
                .Select(c => c.Content as string).Where(s => !string.IsNullOrWhiteSpace(s)).ToList();
            Assert.Contains("Option #1", checkBoxLabels);
            Assert.Contains("Option #2", checkBoxLabels);
            dialog.Close();
            Dispatcher.UIThread.RunJobs();
            try { window.Close(); } catch { }
            Dispatcher.UIThread.RunJobs();
            vm.ShutdownExtensions();
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [AvaloniaFact]
    public void OldMcpExtensionSettingsPageBindsXamlAndSavesToLegacySettings()
    {
        if (!HasOldMcp)
            return;
        var dir = CreateTemp();
        try
        {
            var exts = Path.Combine(dir, "Extensions");
            CopyIfExists(OldMcpDll, exts);
            var profile = Path.Combine(dir, "profile");
            var vm = new MainWindowViewModel(new SettingsService(profile), new HeadlessDialogService(), new[] { dir }, suppressStartupRestore: true);
            Assert.DoesNotContain(vm.Extensions.LoadErrors, e => e.Contains("dnSpy.Extension.MCP", StringComparison.OrdinalIgnoreCase));
            var dialog = new SettingsDialog(vm);
            dialog.Show();
            Dispatcher.UIThread.RunJobs();
            Assert.Contains(FlattenCategories(dialog.Categories), c => c.Title == "MCP Server");
            var provider = vm.Extensions.SettingsPages.Single(p => p.Title == "MCP Server");
            var view = Assert.IsAssignableFrom<Control>(provider.CreateView());
            var check = CheckBoxes(view).Single(cb => string.Equals(cb.Content as string, "Enable MCP Server", StringComparison.Ordinal));
            Assert.False(check.IsChecked);
            var boxes = TextBoxes(view);
            Assert.Equal(2, boxes.Count);
            Assert.Equal("localhost", boxes[0].Text);
            Assert.Equal("3000", boxes[1].Text);
            check.IsChecked = true;
            boxes[0].Text = "127.0.0.1";
            boxes[1].Text = "3999";
            Dispatcher.UIThread.RunJobs();
            Assert.True(dialog.SaveSettings());
            dialog.Close();
            Dispatcher.UIThread.RunJobs();
            vm.Extensions.SaveLegacySettings();
            vm.ShutdownExtensions();

            var legacyJson = Path.Combine(profile, "legacy-extensions", "settings.json");
            Assert.True(File.Exists(legacyJson));
            var json = File.ReadAllText(legacyJson);
            Assert.Contains("352907A0-9DF5-4B2B-B47B-95E504CAC301", json, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("\"EnableServer\": \"True\"", json, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("\"Host\": \"127.0.0.1\"", json, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("\"Port\": \"3999\"", json, StringComparison.OrdinalIgnoreCase);

            // Reopen with same profile: McpSettingsImpl loads saved values into the XAML controls.
            var vm2 = new MainWindowViewModel(new SettingsService(profile), new HeadlessDialogService(), new[] { dir }, suppressStartupRestore: true);
            var provider2 = vm2.Extensions.SettingsPages.Single(p => p.Title == "MCP Server");
            var view2 = Assert.IsAssignableFrom<Control>(provider2.CreateView());
            Assert.True(CheckBoxes(view2).Single(cb => string.Equals(cb.Content as string, "Enable MCP Server", StringComparison.Ordinal)).IsChecked);
            var boxes2 = TextBoxes(view2);
            Assert.Equal("127.0.0.1", boxes2[0].Text);
            Assert.Equal("3999", boxes2[1].Text);
            vm2.ShutdownExtensions();
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [AvaloniaFact]
    public void OldMcpSettingsCopyLogsButtonUsesHostDialogAndShowsLogText()
    {
        if (!HasOldMcp)
            return;
        var dir = CreateTemp();
        try
        {
            var exts = Path.Combine(dir, "Extensions");
            CopyIfExists(OldMcpDll, exts);
            var profile = Path.Combine(dir, "profile");
            var clipboard = new List<string>();
            var host = new ExtensionHost((_, _) => { }, profile);
            host.SetProfileDirectory(profile);
            host.Configure(new DnSpy.Core.AssemblyWorkspace(), new HeadlessDialogService(), outputSink: (_, _, _) => { }, setClipboard: text => { clipboard.Add(text); return Task.CompletedTask; });
            host.AddExtraDirectory(dir);
            host.Discover();
            host.NotifyAppLoaded();
            var provider = host.SettingsPages.Single(p => p.Title == "MCP Server");
            provider.Load();
            var view = Assert.IsAssignableFrom<Control>(provider.CreateView());
            var buttons = view.GetLogicalDescendants().OfType<Button>().ToList();
            var copy = buttons.Single(b => string.Equals(b.Content as string, "Copy All Logs to Clipboard", StringComparison.Ordinal));
            var dialogs = (HeadlessDialogService)host.DialogService!;
            dialogs.MessageBoxCalls.Clear();
            copy.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            // Empty log list -> classic button calls WPF MessageBox.Show("No logs to copy.", ...) -> host dialog.
            Assert.Contains(dialogs.MessageBoxCalls, c => c.Message == "No logs to copy." && c.Title == "No Logs");
            // The logs listbox is bound to the live SettingsViewModel.LogMessages collection.
            var listBox = view.GetLogicalDescendants().OfType<ListBox>().Single();
            Assert.NotNull(listBox.ItemsSource);
            provider.OnClosed();
            host.Shutdown();
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [AvaloniaFact]
    public void OldExample2ToolWindowOpensThroughMainWindowShell()
    {
        if (!File.Exists(OldExampleDll("Example2.Extension"))) return;
        var dir = CreateTemp();
        try
        {
            var exts = Path.Combine(dir, "Extensions");
            CopyIfExists(OldExampleDll("Example2.Extension"), exts);
            var vm = new MainWindowViewModel(new SettingsService(Path.Combine(dir, "profile")), new HeadlessDialogService(), new[] { dir }, suppressStartupRestore: true);
            var window = new MainWindow { DataContext = vm, Width = 1280, Height = 800 };
            window.Show();
            Dispatcher.UIThread.RunJobs();
            var tw = vm.Extensions.ToolWindows.Single(t => t.Title == "Extension Example");
            var opened = vm.Extensions.OpenToolWindow(tw.Id);
            Dispatcher.UIThread.RunJobs();
            var item = vm.FindToolWindow(tw.Id);
            Assert.True(opened && vm.Extensions.IsToolWindowShown(tw.Id) && item?.IsVisible == true, $"opened={opened} shown={vm.Extensions.IsToolWindowShown(tw.Id)} item={(item is null ? "null" : item.IsVisible.ToString())} panels={vm.Extensions.Panels.Count} windows={vm.Extensions.ToolWindows.Count} output={string.Join("|", vm.Output.Entries.TakeLast(5).Select(e => e.Message))}");
            try { window.Close(); } catch { }
            Dispatcher.UIThread.RunJobs();
            vm.ShutdownExtensions();
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [AvaloniaFact]
    public void OldBundledExtensionsWhoseSettingsPagesLoadShowParentPlacementAndUnsupportedDiagnostics()
    {
        if (!HasOldBundled)
            return;
        var dir = CreateTemp();
        try
        {
            var bundledDir = Path.Combine(dir, "Extensions", "Bundled");
            Directory.CreateDirectory(bundledDir);
            foreach (var file in Directory.EnumerateFiles(OldBinDir, "*.x.dll"))
                CopyIfExists(file, bundledDir);
            var profile = Path.Combine(dir, "profile");
            var logs = new List<string>();
            var host = new ExtensionHost((message, _) => logs.Add(message), profile);
            host.SetProfileDirectory(profile);
            host.AddExtraDirectory(dir);
            host.Discover();

            // Real ILSpy extension settings page declares ParentGuid = GUID_DECOMPILER; the dialog
            // must place it under the Decompiler category at its baseline order.
            if (host.SettingsPages.Any(p => p.Title == "IL (ILSpy)"))
            {
                var vm = new MainWindowViewModel(new SettingsService(Path.Combine(dir, "vmprofile")), new HeadlessDialogService(), new[] { dir }, suppressStartupRestore: true);
                var dialog = new SettingsDialog(vm);
                dialog.Show();
                Dispatcher.UIThread.RunJobs();
                var dec = dialog.Categories.Single(c => c.Title == "Decompiler");
                Assert.Contains(dec.Children, n => n.Title == "IL (ILSpy)");
                Assert.DoesNotContain(dialog.Categories, c => c.Title == "IL (ILSpy)");
                dialog.Close();
                Dispatcher.UIThread.RunJobs();
                vm.ShutdownExtensions();
            }

            // Unsupported classic export contracts must be reported through Output instead of being
            // silently dropped.
            Assert.Contains(logs.Concat(host.LoadErrors), m => m.Contains("exports unsupported contract", StringComparison.OrdinalIgnoreCase));
            host.Shutdown();
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }
}
