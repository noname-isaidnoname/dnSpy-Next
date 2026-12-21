using System.IO;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DnSpy.App.Services;
using DnSpy.App.ViewModels;
using DnSpy.App.Views;
using DnSpy.Core;
using Xunit;

namespace DnSpy.App.Tests;

public sealed class DecompilerOptionSettingsTests
{
    private sealed class TestSession : IDisposable
    {
        public string ProfileDirectory { get; }
        public SettingsService Settings { get; }
        public MainWindowViewModel Vm { get; }
        public MainWindow Window { get; }

        public TestSession()
        {
            ProfileDirectory = Path.Combine(Path.GetTempPath(), "dnspy-next-decompiler-options-" + System.Guid.NewGuid().ToString("N"));
            Settings = new SettingsService(ProfileDirectory);
            Vm = new MainWindowViewModel(Settings, new HeadlessDialogService());
            Vm.ApplyTheme(ThemeKind.Dark);
            Window = new MainWindow { DataContext = Vm, Width = 1360, Height = 860 };
            Window.Show();
            Dispatcher.UIThread.RunJobs();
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
            catch { }
        }
    }

    private static void ForceRender(Window window)
    {
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick(2);
        Dispatcher.UIThread.RunJobs();
    }

    private static CheckBox FindCheckBox(Visual root, string content) =>
        root.GetVisualDescendants().OfType<CheckBox>().First(c => string.Equals(c.Content as string, content, StringComparison.Ordinal));

    private static bool HasCheckBox(Visual root, string content) =>
        root.GetVisualDescendants().OfType<CheckBox>().Any(c => string.Equals(c.Content as string, content, StringComparison.Ordinal));

    [Fact]
    public void SettingsService_PersistsDecompilerOptionDefaultsAndValues()
    {
        var dir = Path.Combine(Path.GetTempPath(), "dnspy-next-decompiler-options-service-" + System.Guid.NewGuid().ToString("N"));
        try
        {
            var service = new SettingsService(dir);
            var defaults = service.Load();
            Assert.True(defaults.CSharpFullyQualifyAmbiguousTypeNames);
            Assert.False(defaults.CSharpFullyQualifyAllTypes);
            Assert.False(defaults.CSharpForceShowAllMembers);
            Assert.True(defaults.CSharpUseSourceCodeOrder);
            Assert.True(defaults.CSharpOneCustomAttributePerLine);
            Assert.False(defaults.CSharpHexadecimalNumbers);
            Assert.True(defaults.CSharpInsertParenthesesForReadability);
            Assert.Equal([4, 3, 2, 1, 0], defaults.GetCSharpDecompilationOrder());

            defaults.CSharpFullyQualifyAmbiguousTypeNames = false;
            defaults.CSharpFullyQualifyAllTypes = true;
            defaults.CSharpForceShowAllMembers = true;
            defaults.CSharpUseSourceCodeOrder = false;
            defaults.CSharpOneCustomAttributePerLine = false;
            defaults.CSharpHexadecimalNumbers = true;
            defaults.CSharpInsertParenthesesForReadability = false;
            defaults.SetCSharpDecompilationOrderValues([1, 4, 3, 2, 0]);
            service.Save();

            var reloaded = new SettingsService(dir).Load();
            Assert.False(reloaded.CSharpFullyQualifyAmbiguousTypeNames);
            Assert.True(reloaded.CSharpFullyQualifyAllTypes);
            Assert.True(reloaded.CSharpForceShowAllMembers);
            Assert.False(reloaded.CSharpUseSourceCodeOrder);
            Assert.False(reloaded.CSharpOneCustomAttributePerLine);
            Assert.True(reloaded.CSharpHexadecimalNumbers);
            Assert.False(reloaded.CSharpInsertParenthesesForReadability);
            Assert.Equal([1, 4, 3, 2, 0], reloaded.GetCSharpDecompilationOrder());
        }
        finally
        {
            try { if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    [AvaloniaFact]
    public void SettingsDialog_DecompilerOptionControls_ApplyToLivePreferences()
    {
        using var session = new TestSession();
        var dialog = new SettingsDialog(session.Vm);
        dialog.Show();
        Dispatcher.UIThread.RunJobs();
        try
        {
            Assert.True(dialog.SelectCategoryByKey("decompiler.csharp"));
            ForceRender(dialog);
            var page = dialog.FindControl<ScrollViewer>("PageDecompilerCSharp")!;

            Assert.True(HasCheckBox(page, "Add namespaces to all types"));
            Assert.True(HasCheckBox(page, "Add a namespace to types with the same name"));
            Assert.True(HasCheckBox(page, "Show hidden compiler generated types and methods"));
            Assert.True(HasCheckBox(page, "Show one custom attribute per line"));
            Assert.True(HasCheckBox(page, "Hexadecimal numbers"));
            Assert.True(HasCheckBox(page, "Insert parentheses for readability"));
            Assert.True(HasCheckBox(page, "Order members in source code order"));

            Assert.False(dialog.WorkingSettings.CSharpFullyQualifyAllTypes);
            Assert.True(dialog.WorkingSettings.CSharpFullyQualifyAmbiguousTypeNames);
            Assert.False(dialog.WorkingSettings.CSharpForceShowAllMembers);
            Assert.True(dialog.WorkingSettings.CSharpOneCustomAttributePerLine);
            Assert.False(dialog.WorkingSettings.CSharpHexadecimalNumbers);
            Assert.True(dialog.WorkingSettings.CSharpInsertParenthesesForReadability);
            Assert.True(dialog.WorkingSettings.CSharpUseSourceCodeOrder);

            FindCheckBox(page, "Add namespaces to all types").IsChecked = true;
            FindCheckBox(page, "Add a namespace to types with the same name").IsChecked = false;
            FindCheckBox(page, "Show hidden compiler generated types and methods").IsChecked = true;
            FindCheckBox(page, "Show one custom attribute per line").IsChecked = false;
            FindCheckBox(page, "Hexadecimal numbers").IsChecked = true;
            FindCheckBox(page, "Insert parentheses for readability").IsChecked = false;
            FindCheckBox(page, "Order members in source code order").IsChecked = false;

            var order0 = dialog.FindControl<ComboBox>("CSharpDecompilationOrderCombo0")!;
            var order1 = dialog.FindControl<ComboBox>("CSharpDecompilationOrderCombo1")!;
            var order2 = dialog.FindControl<ComboBox>("CSharpDecompilationOrderCombo2")!;
            Assert.Equal(4, order0.SelectedIndex);
            Assert.Equal(3, order1.SelectedIndex);
            Assert.Equal(2, order2.SelectedIndex);
            order0.SelectedIndex = 1; // [1, 3, 2, 4, 0]
            order1.SelectedIndex = 4; // [1, 4, 2, 3, 0]
            order2.SelectedIndex = 3; // [1, 4, 3, 2, 0]
            Dispatcher.UIThread.RunJobs();

            Assert.True(dialog.WorkingSettings.CSharpFullyQualifyAllTypes);
            Assert.False(dialog.WorkingSettings.CSharpFullyQualifyAmbiguousTypeNames);
            Assert.True(dialog.WorkingSettings.CSharpForceShowAllMembers);
            Assert.False(dialog.WorkingSettings.CSharpOneCustomAttributePerLine);
            Assert.True(dialog.WorkingSettings.CSharpHexadecimalNumbers);
            Assert.False(dialog.WorkingSettings.CSharpInsertParenthesesForReadability);
            Assert.False(dialog.WorkingSettings.CSharpUseSourceCodeOrder);
            Assert.Equal([1, 4, 3, 2, 0], dialog.WorkingSettings.GetCSharpDecompilationOrder());

            Assert.True(dialog.SaveSettings());
            var saved = session.Vm.Settings;
            var prefs = session.Vm.Workspace.Decompiler.Preferences;
            Assert.True(saved.CSharpFullyQualifyAllTypes);
            Assert.False(saved.CSharpFullyQualifyAmbiguousTypeNames);
            Assert.True(saved.CSharpForceShowAllMembers);
            Assert.False(saved.CSharpOneCustomAttributePerLine);
            Assert.True(saved.CSharpHexadecimalNumbers);
            Assert.False(saved.CSharpInsertParenthesesForReadability);
            Assert.False(saved.CSharpUseSourceCodeOrder);
            Assert.Equal([1, 4, 3, 2, 0], saved.GetCSharpDecompilationOrder());
            Assert.True(prefs.FullyQualifyAllTypes);
            Assert.False(prefs.FullyQualifyAmbiguousTypeNames);
            Assert.True(prefs.ForceShowAllMembers);
            Assert.False(prefs.OneCustomAttributePerLine);
            Assert.True(prefs.HexadecimalNumbers);
            Assert.False(prefs.InsertParenthesesForReadability);
            Assert.False(prefs.UseSourceCodeOrder);
            Assert.Equal([1, 4, 3, 2, 0], prefs.DecompilationOrder);
        }
        finally
        {
            if (dialog.IsVisible)
                dialog.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }
}
