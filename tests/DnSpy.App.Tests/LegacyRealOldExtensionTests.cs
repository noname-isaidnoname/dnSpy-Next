using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using DnSpy.App.Services;
using DnSpy.App.ViewModels;
using DnSpy.App.Views;
using DnSpy.Core;
using Xunit;

namespace DnSpy.App.Tests;

/// <summary>
/// Loads the real classic .x.dll extensions built in the read-only old dnSpy tree against the
/// new contract shims and host services. Never writes to the old tree: extensions are copied into
/// a temporary directory first. Skips when the old build output is absent.
/// </summary>
public sealed class LegacyRealOldExtensionTests
{
    private const string OldRepoRoot = "/home/fesuoy/Desktop/Stuff/CSharp-old/dnSpy";
    private static string OldBinDir => Path.Combine(OldRepoRoot, "dnSpy", "dnSpy", "dnSpy", "bin", "Release", "net11.0-windows", "win-x64");
    private static string OldExampleDir(string name) => Path.Combine(OldRepoRoot, "Extensions", "Examples", name, "obj", "Release", "net11.0-windows", "win-x64");
    private static string OldExampleDll(string name) => Path.Combine(OldExampleDir(name), name + ".x.dll");

    private static bool HasOldExamples => File.Exists(OldExampleDll("Example1.Extension")) && File.Exists(OldExampleDll("Example2.Extension"));
    private static bool HasOldBundled => Directory.Exists(OldBinDir) && Directory.EnumerateFiles(OldBinDir, "*.x.dll").Any();

    private static string CreateTemp()
    {
        var dir = Path.Combine(Path.GetTempPath(), "dnspy-old-ext-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void CopyIfExists(string source, string destDir)
    {
        if (!File.Exists(source))
            return;
        Directory.CreateDirectory(destDir);
        File.Copy(source, Path.Combine(destDir, Path.GetFileName(source)), overwrite: true);
    }

    private static string CopyOldExamples(string dir)
    {
        var exts = Path.Combine(dir, "Extensions");
        CopyIfExists(OldExampleDll("Example1.Extension"), exts);
        CopyIfExists(OldExampleDll("Example2.Extension"), exts);
        return exts;
    }

    private static void CopyOldBundled(string dir)
    {
        Directory.CreateDirectory(dir);
        foreach (var file in Directory.EnumerateFiles(OldBinDir, "*.x.dll"))
            CopyIfExists(file, dir);
        // Old companion libraries referenced by the bundled classic extensions. Contract shims and
        // WPF/VS shims are deliberately NOT copied: the legacy ALC maps those names to the new shims.
        var companions = new[]
        {
            "dnSpy.Decompiler.dll",
            "dnSpy.Decompiler.ILSpy.Core.dll",
            "dnSpy.Debugger.DotNet.Metadata.dll",
            "dnSpy.Debugger.DotNet.Interpreter.dll",
            "dnSpy.Contracts.Debugger.dll",
            "dnSpy.Contracts.Debugger.DotNet.dll",
            "dnSpy.Contracts.Debugger.DotNet.CorDebug.dll",
            "dnSpy.Contracts.Debugger.DotNet.Mono.dll",
            "dnSpy.Roslyn.dll",
            "dnSpy.Roslyn.Internal.dll",
            "dnSpy.Roslyn.CSharp.Internal.dll",
            "dnSpy.Roslyn.CSharp.EditorFeatures.dll",
            "dnSpy.Roslyn.EditorFeatures.dll",
            "Microsoft.CodeAnalysis.dll",
            "Microsoft.CodeAnalysis.CSharp.dll",
            "Microsoft.CodeAnalysis.Scripting.dll",
            "Microsoft.CodeAnalysis.CSharp.Scripting.dll",
            "Microsoft.CodeAnalysis.Workspaces.dll",
            "Microsoft.CodeAnalysis.CSharp.Workspaces.dll",
            "Microsoft.CodeAnalysis.Features.dll",
            "Microsoft.CodeAnalysis.CSharp.Features.dll",
            "Microsoft.CodeAnalysis.ExpressionEvaluator.dll",
            "Microsoft.CodeAnalysis.CSharp.ExpressionEvaluator.dll",
            "Iced.dll",
            "Microsoft.Diagnostics.Runtime.dll",
            "Mono.Debugger.Soft.dll",
        };
        foreach (var name in companions)
            CopyIfExists(Path.Combine(OldBinDir, name), dir);
    }

    private static string SampleAssemblyPath => typeof(DnSpy.SampleLibrary.TaskBoard).Assembly.Location;

    [AvaloniaFact]
    public async Task OldExample1AndExample2LoadAndContributeRealFeatures()
    {
        if (!HasOldExamples)
            return;
        var dir = CreateTemp();
        try
        {
            var extDir = CopyOldExamples(dir);
            var profile = Path.Combine(dir, "profile");
            var dialogs = new HeadlessDialogService();
            var vm = new MainWindowViewModel(new SettingsService(profile), dialogs, new[] { dir }, suppressStartupRestore: true);
            vm.NotifyAppLoadedExtensions();

            Assert.DoesNotContain(vm.Extensions.FailedExtensions, f =>
                (f.AssemblyPath ?? "").Contains("Example1.Extension", StringComparison.OrdinalIgnoreCase) ||
                (f.AssemblyPath ?? "").Contains("Example2.Extension", StringComparison.OrdinalIgnoreCase));

            var ext1 = vm.Extensions.Extensions.Single(e => (e.AssemblyPath ?? "").EndsWith("Example1.Extension.x.dll", StringComparison.OrdinalIgnoreCase));
            var ext2 = vm.Extensions.Extensions.Single(e => (e.AssemblyPath ?? "").EndsWith("Example2.Extension.x.dll", StringComparison.OrdinalIgnoreCase));
            Assert.True(ext1.Enabled);
            Assert.True(ext2.Enabled);
            Assert.Equal("Example1 extension", ext1.Description);
            Assert.Equal("Example2 extension", ext2.Description);
            Assert.NotEmpty(ext1.Features);
            Assert.NotEmpty(ext2.Features);
            // Field-level MEF exports register classic VS classification/content types and formats.
            Assert.Contains(ext2.Features, f => f.Title == "Example2.Extension.Color1");
            Assert.Contains(ext2.Features, f => f.Title == "Example2.Extension.Color2");
            Assert.Contains(ext2.Features, f => f.Title == "Example2.Extension.UnderlineClassificationType");
            Assert.Contains(ext2.Features, f => f.Title == "Example2.Extension.LightgreenBackgroundClassificationType");
            Assert.Contains(ext2.Features, f => f.Title == "Color1ClassificationFormatDefinition");
            // Unsupported classic export contracts are surfaced as warnings/features, not dropped silently.
            Assert.Contains(vm.Output.Entries, e => e.Message.Contains("exports unsupported contract", StringComparison.Ordinal) &&
                e.Message.Contains("Example2.Extension.x", StringComparison.Ordinal));

            // Example1: custom top-level _Extension menu, View menu item, context menu entries, toolbar button/object.
            Assert.StartsWith("legacy:", ext1.Id);
            Assert.StartsWith("legacy:", ext2.Id);
            Assert.Contains(vm.Extensions.MenuItems, m => m.ExtensionId == ext1.Id && m.Path == "Extension/Command #1");
            Assert.Contains(vm.Extensions.MenuItems, m => m.ExtensionId == ext1.Id && m.Path == "View/Command #1");
            Assert.Contains(vm.Extensions.ToolBarItems, t => t.ExtensionId == ext1.Id && t.ToolTip == "Click Me");
            Assert.Contains(vm.Extensions.ToolBarItems, t => t.ExtensionId == ext1.Id && t.CreateView is not null);
            Assert.Contains(vm.Extensions.Commands, c => c.ExtensionId == ext1.Id && c.Title == "Command #1");
            Assert.Contains(vm.Extensions.Commands, c => c.ExtensionId == ext1.Id && c.Title == "Copy token");
            Assert.Contains(vm.Extensions.ContextMenuItems, c => c.ExtensionId == ext1.Id && c.Path == "Option 1");

            // Menu command routes MsgBox.Show through the host dialog service.
            dialogs.MessageBoxCalls.Clear();
            var cmd1 = vm.Extensions.Commands.First(c => c.ExtensionId == ext1.Id && c.Title == "Command #1");
            cmd1.Execute();
            Assert.Contains(dialogs.MessageBoxCalls, c => c.Message == "Command #1");

            // Example1 toolbar object is a real WPF ComboBox adapted to Avalonia (4 items, selected index 1).
            var toolbarObj = vm.Extensions.ToolBarItems.Single(t => t.ExtensionId == ext1.Id && t.CreateView is not null);
            var comboView = toolbarObj.CreateView!() as Control;
            Assert.NotNull(comboView);
            var combo = comboView!.GetLogicalDescendants().OfType<ComboBox>().FirstOrDefault()
                ?? comboView as ComboBox;
            Assert.NotNull(combo);
            Assert.Equal(new[] { "Item #1", "Item #2", "Item #3", "Item #4" }, combo!.Items.OfType<object>().Select(i => i.ToString()).ToArray());
            Assert.Equal(1, combo.SelectedIndex);

            // Example1 settings page: real XAML/BAML UserControl with CheckBox bindings, OnApply and OnClosed.
            var settingsDialog = new SettingsDialog(vm);
            settingsDialog.Show();
            Dispatcher.UIThread.RunJobs();
            var page = FlattenCategories(settingsDialog.Categories).Single(c => c.Title == "MySettings");
            Assert.NotNull(page.PageKey);
            var provider = vm.Extensions.SettingsPages.Single(p => p.Title == "MySettings");
            var pageView = Assert.IsAssignableFrom<Control>(provider.CreateView());
            var boxes = pageView.GetLogicalDescendants().OfType<CheckBox>().ToList();
            if (boxes.Count == 0 && pageView is CheckBox onlyBox)
                boxes.Add(onlyBox);
            Assert.Equal(2, boxes.Count);
            Assert.True(boxes[0].IsChecked);
            Assert.False(boxes[1].IsChecked);
            boxes[1].IsChecked = true;
            Dispatcher.UIThread.RunJobs();
            Assert.True(settingsDialog.SaveSettings());
            settingsDialog.Close();
            Dispatcher.UIThread.RunJobs();
            vm.Extensions.SaveLegacySettings();
            var legacySettingsPath = Path.Combine(profile, "legacy-extensions", "settings.json");
            Assert.True(File.Exists(legacySettingsPath));
            var settingsJson = File.ReadAllText(legacySettingsPath);
            Assert.Contains("A308405D-0DF5-4C56-8B1E-8CE7BA6365E1", settingsJson, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("BoolOption2", settingsJson);

            // Example2: merged resource dictionary + tree node providers + custom document tab factory.
            Assert.True(await vm.OpenAssemblyAsync(SampleAssemblyPath, showErrors: false));
            var loaded = vm.Workspace.Assemblies.First(a => string.Equals(a.Path, Path.GetFullPath(SampleAssemblyPath), StringComparison.OrdinalIgnoreCase));
            var assemblyNode = loaded.Tree;
            var childNode = await WaitForNodeAsync(assemblyNode, "Assembly Child");
            Assert.NotNull(childNode);
            var moduleNode = await WaitForNodeAsync(assemblyNode, "Module Child");
            Assert.NotNull(moduleNode);
            var moduleChildren = moduleNode!.GetChildren().Select(c => c.DisplayName).ToList();
            Assert.Equal(new[] { "AAAAaaaaaAAAAAAA", "SAY", "ZZZZZZZZZZZZZ" }, moduleChildren);

            // ModuleChildNode implements IDecompileSelf and writes real decompiler output.
            await vm.OpenNodeAsync(moduleNode);
            Assert.NotNull(vm.ActiveDocument);
            Assert.Contains("int secret = 1234;", vm.ActiveDocument!.Text);

            // SomeMessageNode is decompiled by the classic IDecompileNode export.
            var messageNode = moduleNode.GetChildren().First(c => c.DisplayName == "SAY");
            await vm.OpenNodeAsync(messageNode);
            Assert.NotNull(vm.ActiveDocument);
            Assert.Contains("The secret message has been decrypted.", vm.ActiveDocument!.Text);
            Assert.Contains("The message is: SAY", vm.ActiveDocument.Text);

            // AssemblyChildNode custom IDocumentTabContentFactory produces real tab content with merged DataTemplate UI.
            await vm.OpenNodeAsync(childNode!);
            Assert.NotNull(vm.ActiveDocument);
            Assert.Contains("Hello World", vm.ActiveDocument!.Text);
            Assert.Contains("That's it, there's nothing more to see here", vm.ActiveDocument.Text);

            // Example2 tool window provider: title/content/lifecycle through IDsToolWindowService.
            var toolWindow = vm.Extensions.ToolWindows.Single(t => t.Title == "Extension Example" && t.ExtensionId == ext2.Id);
            Assert.Contains(vm.Extensions.Commands, c => c.ExtensionId == ext2.Id && c.Title == "Extension Tool Window");
            var toolContent = toolWindow.CreateContent();
            var toolControl = Assert.IsAssignableFrom<Control>(toolContent);
            var toolTexts = toolControl.GetLogicalDescendants().OfType<TextBox>().ToList();
            Assert.Equal(4, toolTexts.Count);

            // Example2 output logger pane / palette exports must not create failures.
            Assert.DoesNotContain(vm.Extensions.LoadErrors, e => e.Contains("Example2.Extension", StringComparison.OrdinalIgnoreCase));
            vm.ShutdownExtensions();
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [AvaloniaFact]
    public void OldBundledExtensionsDiscoverAndRegisterFeatures()
    {
        if (!HasOldBundled)
            return;
        var dir = CreateTemp();
        try
        {
            var bundledDir = Path.Combine(dir, "Extensions", "Bundled");
            CopyOldBundled(bundledDir);
            var profile = Path.Combine(dir, "profile");
            var logs = new List<string>();
            var host = new ExtensionHost((message, _) => logs.Add(message), profile);
            host.SetProfileDirectory(profile);
            host.AddExtraDirectory(dir);
            host.Discover();

            // Every bundled x.dll is attempted; no assembly-level load failure for the non-debugger
            // extensions whose dependencies are present in the app.
            var bundledFiles = Directory.GetFiles(bundledDir, "dnSpy.*.x.dll").Select(Path.GetFileName).OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();
            Assert.Equal(11, bundledFiles.Count);
            var loaded = host.Extensions.Where(e => (e.AssemblyPath ?? "").StartsWith(bundledDir, StringComparison.OrdinalIgnoreCase)).ToList();
            var loadedFiles = loaded.Select(e => Path.GetFileName(e.AssemblyPath ?? "")).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var missing = bundledFiles.Where(f => !loadedFiles.Contains(f!, StringComparer.OrdinalIgnoreCase)).ToList();
            Assert.True(missing.Count == 0, "missing bundled extensions: " + string.Join(",", missing) + " loaded: " + string.Join(",", loadedFiles) +
                " failures: " + string.Join(" | ", host.FailedExtensions.Select(f => f.DisplayText)));
            Assert.Contains(loaded, e => e.AssemblyPath!.Contains("Analyzer.x.dll", StringComparison.OrdinalIgnoreCase));
            Assert.Contains(loaded, e => e.AssemblyPath!.Contains("StringSearcher.x.dll", StringComparison.OrdinalIgnoreCase));
            Assert.Contains(loaded, e => e.AssemblyPath!.Contains("AsmEditor.x.dll", StringComparison.OrdinalIgnoreCase));
            Assert.Contains(loaded, e => e.AssemblyPath!.Contains("Decompiler.ILSpy.x.dll", StringComparison.OrdinalIgnoreCase));
            Assert.Contains(loaded, e => e.AssemblyPath!.Contains("BamlDecompiler.x.dll", StringComparison.OrdinalIgnoreCase));
            Assert.Contains(loaded, e => e.AssemblyPath!.Contains("Extension.MCP.x.dll", StringComparison.OrdinalIgnoreCase));
            Assert.Contains(loaded, e => e.AssemblyPath!.Contains("Scripting.Roslyn.x.dll", StringComparison.OrdinalIgnoreCase));
            Assert.Contains(loaded, e => e.AssemblyPath!.Contains("Debugger.x.dll", StringComparison.OrdinalIgnoreCase));

            // Real exports from bundled extensions are discovered.
            Assert.NotEmpty(host.MenuItems);
            Assert.NotEmpty(host.SettingsPages);
            Assert.NotEmpty(host.Commands);
            // Analyzer/StringSearcher/AsmEditor tool window providers and settings pages.
            Assert.True(host.ToolWindows.Count > 0, "Expected bundled classic tool windows; logs: " + string.Join(" | ", logs.TakeLast(8)));
            Assert.True(host.SettingsPages.Count > 0, "Expected bundled classic settings pages; logs: " + string.Join(" | ", logs.TakeLast(8)));
            host.Shutdown();
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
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

    private static async Task<AssemblyTreeNode?> WaitForNodeAsync(AssemblyTreeNode root, string displayName)
    {
        AssemblyTreeNode? found = null;
        for (int i = 0; i < 100 && found is null; i++)
        {
            found = FindNode(root, displayName);
            if (found is not null)
                break;
            await Task.Delay(10);
        }
        return found;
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
