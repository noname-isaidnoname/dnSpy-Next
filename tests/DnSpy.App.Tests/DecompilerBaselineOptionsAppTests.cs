using System;
using System.IO;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DnSpy.App.Services;
using DnSpy.App.ViewModels;
using DnSpy.App.Views;
using DnSpy.Core;
using Xunit;

namespace DnSpy.App.Tests;

public sealed class DecompilerBaselineOptionsAppTests
{
    private sealed class Session : IDisposable
    {
        public string ProfileDirectory { get; }
        public SettingsService Settings { get; }
        public MainWindowViewModel Vm { get; }
        public MainWindow Window { get; }

        public Session()
        {
            ProfileDirectory = Path.Combine(Path.GetTempPath(), "dnspy-next-decompiler-baseline-" + Guid.NewGuid().ToString("N"));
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
            try { if (Directory.Exists(ProfileDirectory)) Directory.Delete(ProfileDirectory, true); } catch { }
        }
    }

    private static CheckBox FindCheckBox(Visual root, string content) =>
        root.GetVisualDescendants().OfType<CheckBox>().First(c => string.Equals(c.Content as string, content, StringComparison.Ordinal));

    [Fact]
    public void LegacyXmlImportsAllBaselineDecompilerOptions()
    {
        var xml = """
<settings>
  <section _="6745457F-254B-4B7B-90F1-F948F0721C3B" ObjectOrCollectionInitializers="false" IntroduceIncrementAndDecrement="false" MakeAssignmentExpressions="false" AlwaysGenerateExceptionVariableForCatchBlocksUnlessTypeIsObject="true" RemoveNewDelegateClass="false" MaxArrayElements="17" MaxStringLength="23" />
  <section _="DD6752B1-5336-4601-A9B2-0879E18AE9F3" MaxStringLength="31" />
</settings>
""";
        var dir = Path.Combine(Path.GetTempPath(), "dnspy-legacy-baseline-options-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var path = Path.Combine(dir, "dnSpy.xml");
            File.WriteAllText(path, xml);
            var settings = new AppSettings();
            var result = LegacySettingsImporter.ImportFile(path, settings);
            Assert.True(result.Imported);
            Assert.False(settings.CSharpObjectOrCollectionInitializers);
            Assert.False(settings.CSharpIntroduceIncrementAndDecrement);
            Assert.False(settings.CSharpMakeAssignmentExpressions);
            Assert.True(settings.CSharpAlwaysGenerateExceptionVariableForCatchBlocksUnlessTypeIsObject);
            Assert.False(settings.CSharpRemoveNewDelegateClass);
            Assert.Equal(17, settings.CSharpMaxArrayElements);
            Assert.Equal(23, settings.CSharpMaxStringLength);
            Assert.Equal(31, settings.ILMaxStringLength);

            var prefs = new DecompilerPreferences();
            DecompilerLayoutSettingsSync.Apply(settings, prefs);
            Assert.False(prefs.ObjectOrCollectionInitializers);
            Assert.False(prefs.IntroduceIncrementAndDecrement);
            Assert.False(prefs.MakeAssignmentExpressions);
            Assert.True(prefs.AlwaysGenerateExceptionVariableForCatchBlocksUnlessTypeIsObject);
            Assert.False(prefs.RemoveNewDelegateClass);
            Assert.Equal(17, prefs.MaxArrayElements);
            Assert.Equal(23, prefs.MaxStringLength);
            Assert.Equal(31, prefs.ILMaxStringLength);

            var clone = settings.Clone();
            Assert.False(clone.CSharpObjectOrCollectionInitializers);
            Assert.Equal(17, clone.CSharpMaxArrayElements);
            Assert.Equal(23, clone.CSharpMaxStringLength);
            Assert.Equal(31, clone.ILMaxStringLength);
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [Fact]
    public void SettingsServiceRoundsTripsAndNormalizesNewDecompilerOptions()
    {
        var dir = Path.Combine(Path.GetTempPath(), "dnspy-baseline-options-save-" + Guid.NewGuid().ToString("N"));
        try
        {
            var service = new SettingsService(dir);
            var settings = service.Load();
            settings.CSharpObjectOrCollectionInitializers = false;
            settings.CSharpIntroduceIncrementAndDecrement = false;
            settings.CSharpMakeAssignmentExpressions = false;
            settings.CSharpAlwaysGenerateExceptionVariableForCatchBlocksUnlessTypeIsObject = true;
            settings.CSharpRemoveNewDelegateClass = false;
            settings.CSharpMaxArrayElements = 999;
            settings.CSharpMaxStringLength = 555;
            settings.ILMaxStringLength = 444;
            service.Save();
            var reloaded = new SettingsService(dir).Load();
            Assert.False(reloaded.CSharpObjectOrCollectionInitializers);
            Assert.False(reloaded.CSharpIntroduceIncrementAndDecrement);
            Assert.False(reloaded.CSharpMakeAssignmentExpressions);
            Assert.True(reloaded.CSharpAlwaysGenerateExceptionVariableForCatchBlocksUnlessTypeIsObject);
            Assert.False(reloaded.CSharpRemoveNewDelegateClass);
            Assert.Equal(999, reloaded.CSharpMaxArrayElements);
            Assert.Equal(555, reloaded.CSharpMaxStringLength);
            Assert.Equal(444, reloaded.ILMaxStringLength);

            reloaded.CSharpMaxArrayElements = 0;
            reloaded.CSharpMaxStringLength = -1;
            reloaded.ILMaxStringLength = 0;
            reloaded.Normalize();
            Assert.Equal(1, reloaded.CSharpMaxArrayElements);
            Assert.Equal(1, reloaded.CSharpMaxStringLength);
            Assert.Equal(1, reloaded.ILMaxStringLength);
        }
        finally
        {
            try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { }
        }
    }

    [AvaloniaFact]
    public void SettingsDialogExposesAndAppliesBaselineDecompilerOptions()
    {
        using var session = new Session();
        var dialog = new SettingsDialog(session.Vm);
        dialog.Show();
        Dispatcher.UIThread.RunJobs();
        try
        {
            Assert.True(dialog.SelectCategoryByKey("decompiler.csharp"));
            Dispatcher.UIThread.RunJobs();
            var page = dialog.FindControl<ScrollViewer>("PageDecompilerCSharp")!;
            var objInit = FindCheckBox(page, "Object and collection initializers");
            var incDec = FindCheckBox(page, "Introduce increment and decrement operators");
            var assignExpr = FindCheckBox(page, "Make assignment expressions");
            var catchVar = FindCheckBox(page, "Always create exception variable for typed catch clauses");
            var removeDelegate = FindCheckBox(page, "Remove new delegate class");
            Assert.True(dialog.WorkingSettings.CSharpObjectOrCollectionInitializers);
            Assert.True(dialog.WorkingSettings.CSharpIntroduceIncrementAndDecrement);
            Assert.True(dialog.WorkingSettings.CSharpMakeAssignmentExpressions);
            Assert.False(dialog.WorkingSettings.CSharpAlwaysGenerateExceptionVariableForCatchBlocksUnlessTypeIsObject);
            Assert.True(dialog.WorkingSettings.CSharpRemoveNewDelegateClass);
            objInit.IsChecked = false;
            incDec.IsChecked = false;
            assignExpr.IsChecked = false;
            catchVar.IsChecked = true;
            removeDelegate.IsChecked = false;
            Dispatcher.UIThread.RunJobs();
            Assert.False(dialog.WorkingSettings.CSharpObjectOrCollectionInitializers);
            Assert.True(dialog.WorkingSettings.CSharpAlwaysGenerateExceptionVariableForCatchBlocksUnlessTypeIsObject);

            var numbers = page.GetVisualDescendants().OfType<NumericUpDown>().ToList();
            Assert.True(numbers.Count >= 2);
            numbers[0].Value = 12;
            numbers[1].Value = 34;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(12, dialog.WorkingSettings.CSharpMaxArrayElements);
            Assert.Equal(34, dialog.WorkingSettings.CSharpMaxStringLength);

            Assert.True(dialog.SaveSettings());
            var prefs = session.Vm.Workspace.Decompiler.Preferences;
            Assert.False(session.Vm.Settings.CSharpObjectOrCollectionInitializers);
            Assert.False(session.Vm.Settings.CSharpIntroduceIncrementAndDecrement);
            Assert.False(session.Vm.Settings.CSharpMakeAssignmentExpressions);
            Assert.True(session.Vm.Settings.CSharpAlwaysGenerateExceptionVariableForCatchBlocksUnlessTypeIsObject);
            Assert.False(session.Vm.Settings.CSharpRemoveNewDelegateClass);
            Assert.Equal(12, session.Vm.Settings.CSharpMaxArrayElements);
            Assert.Equal(34, session.Vm.Settings.CSharpMaxStringLength);
            Assert.False(prefs.ObjectOrCollectionInitializers);
            Assert.False(prefs.IntroduceIncrementAndDecrement);
            Assert.False(prefs.MakeAssignmentExpressions);
            Assert.True(prefs.AlwaysGenerateExceptionVariableForCatchBlocksUnlessTypeIsObject);
            Assert.False(prefs.RemoveNewDelegateClass);
            Assert.Equal(12, prefs.MaxArrayElements);
            Assert.Equal(34, prefs.MaxStringLength);
        }
        finally
        {
            if (dialog.IsVisible) dialog.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }
}
