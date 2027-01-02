using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DnSpy.App.Services;
using DnSpy.App.ViewModels;
using DnSpy.App.Views;
using DnSpy.Core;
using DnSpy.Extensions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;

namespace DnSpy.App.Tests;

public sealed class LegacyWpfXamlCompatTests
{
    private static readonly string FixtureSource = @"
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Forms;
using System.ComponentModel.Composition;
using dnSpy.Contracts.Extension;
using dnSpy.Contracts.Images;
using dnSpy.Contracts.Settings.Dialog;

[assembly: AssemblyTitle(""WPF XAML Fixture"")]
[assembly: AssemblyProduct(""WPF XAML Fixture"")]

namespace WpfCompatFixture
{
    static class Log
    {
        public static void Write(string text)
        {
            var path = Environment.GetEnvironmentVariable(""WPF_XAML_FIXTURE_LOG"");
            if (!string.IsNullOrEmpty(path)) File.AppendAllText(path, text + Environment.NewLine);
        }
    }

    [ExportExtension]
    sealed class FixtureExtension : IExtension
    {
        public IEnumerable<string> MergedResourceDictionaries { get { yield return ""Themes/resourcedict.xaml""; } }
        public ExtensionInfo ExtensionInfo => new ExtensionInfo { ShortDescription = ""WPF XAML fixture"" };
        public void OnEvent(ExtensionEvent @event, object? obj) { }
    }

    public sealed class TestViewModel : INotifyPropertyChanged
    {
        bool boolOption1 = true;
        string stringOption1 = ""alpha"";
        public bool BoolOption1
        {
            get => boolOption1;
            set { if (boolOption1 == value) return; boolOption1 = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(BoolOption1))); }
        }
        public string StringOption1
        {
            get => stringOption1;
            set { if (stringOption1 == value) return; stringOption1 = value ?? """"; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(StringOption1))); }
        }
        public event PropertyChangedEventHandler? PropertyChanged;
    }

    public class TestControl : UserControl
    {
        public TestControl() { InitializeComponent(); }
        void InitializeComponent()
        {
            Application.LoadComponent(this, new Uri(""/WpfCompatFixture;component/TestControl.xaml"", UriKind.Relative));
        }
        public void ApplyButton_Click(object sender, RoutedEventArgs e)
        {
            var check = (CheckBox)FindName(""Option1Check"");
            var text = (TextBox)FindName(""Option1Text"");
            var vm = (TestViewModel)DataContext;
            Log.Write(""Apply:"" + check.IsChecked + "":"" + check.Content + "":"" + text.Text + "":"" + vm.BoolOption1 + "":"" + vm.StringOption1);
        }
    }

    public class BrokenControl : UserControl
    {
        public BrokenControl()
        {
            Application.LoadComponent(this, new Uri(""/WpfCompatFixture;component/Missing.xaml"", UriKind.Relative));
        }
    }

    sealed class WpfTestPage : AppSettingsPage
    {
        public override Guid Guid => new Guid(""ABABABAB-ABAB-ABAB-ABAB-ABABABABABAB"");
        public override double Order => 2;
        public override string Title => ""WPF XAML Page"";
        public override object? UIObject
        {
            get
            {
                var control = new TestControl { DataContext = new TestViewModel() };
                return control;
            }
        }
        public override void OnApply()
        {
            var result = MessageBox.Show(""Hello classic"", ""Classic Caption"", MessageBoxButton.YesNo);
            Log.Write(""MsgBox:"" + result);
            var open = new OpenFileDialog { Title = ""Pick classic"" };
            Log.Write(""DlgOpen:"" + open.ShowDialog() + "":"" + open.FileName);
            var save = new SaveFileDialog { Title = ""Save classic"", DefaultExt = ""txt"", FileName = ""out.txt"" };
            Log.Write(""DlgSave:"" + save.ShowDialog() + "":"" + save.FileName);
            var folder = new FolderBrowserDialog { Description = ""Pick classic folder"" };
            Log.Write(""DlgFolder:"" + folder.ShowDialog() + "":"" + folder.SelectedPath);
            Log.Write(""Page:Applied"");
        }
    }

    sealed class BrokenPage : AppSettingsPage
    {
        public override Guid Guid => new Guid(""ABABABAB-ABAB-ABAB-ABAB-ABABABABABAC"");
        public override double Order => 3;
        public override string Title => ""WPF Broken Page"";
        public override object? UIObject => new BrokenControl();
        public override void OnApply() { }
    }

    public sealed class TemplateViewModel : INotifyPropertyChanged
    {
        string someMessage = ""From template"";
        public string SomeMessage
        {
            get => someMessage;
            set { if (someMessage == value) return; someMessage = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SomeMessage))); }
        }
        public event PropertyChangedEventHandler? PropertyChanged;
    }

    sealed class TemplatedPage : AppSettingsPage
    {
        public override Guid Guid => new Guid(""ABABABAB-ABAB-ABAB-ABAB-ABABABABABAD"");
        public override double Order => 4;
        public override string Title => ""WPF Template Page"";
        public override object? UIObject => new TemplateViewModel();
        public override void OnApply() { }
    }

    [Export(typeof(IAppSettingsPageProvider))]
    sealed class WpfTestProvider : IAppSettingsPageProvider
    {
        public IEnumerable<AppSettingsPage> Create()
        {
            yield return new WpfTestPage();
            yield return new BrokenPage();
            yield return new TemplatedPage();
        }
    }
}
";

    private const string TestControlXaml = """
<UserControl x:Class="WpfCompatFixture.TestControl"
             xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
             xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
    <StackPanel>
        <CheckBox x:Name="Option1Check" Content="Option #1" IsChecked="{Binding BoolOption1}" />
        <TextBox x:Name="Option1Text" Text="{Binding StringOption1, Mode=TwoWay}" />
        <TextBlock x:Name="EchoText" Text="{Binding StringOption1}" />
        <Button x:Name="ApplyButton" Content="Apply" Click="ApplyButton_Click" />
    </StackPanel>
</UserControl>
""";

    private const string ResourceDictionaryXaml = """
<ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                    xmlns:local="clr-namespace:WpfCompatFixture">
    <DataTemplate DataType="{x:Type local:TemplateViewModel}">
        <Border>
            <TextBlock Text="{Binding SomeMessage}" />
        </Border>
    </DataTemplate>
</ResourceDictionary>
""";

    private static string CompileFixture(string directory)
    {
        var output = Path.Combine(directory, "WpfCompatFixture.x.dll");
        var references = new List<MetadataReference>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void AddReference(string path)
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path) || !seen.Add(path)) return;
            try { AssemblyName.GetAssemblyName(path); references.Add(MetadataReference.CreateFromFile(path)); } catch { }
        }
        var needed = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "System.Private.CoreLib", "System.Runtime", "netstandard", "System.Collections",
            "System.Linq", "System.ComponentModel.Composition", "System.ComponentModel.Primitives",
            "System.ObjectModel", "System.Runtime.Extensions", "System.Threading", "System.Threading.Tasks",
            "System.Xml.ReaderWriter", "System.Xml.XDocument", "System.Memory", "System.Text.Encoding.Extensions",
            "System.Linq.Expressions", "System.Private.Uri",
        };
        if (AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") is string tpa)
            foreach (var path in tpa.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
                if (needed.Contains(Path.GetFileNameWithoutExtension(path)))
                    AddReference(path);
        AddReference(typeof(dnSpy.Contracts.Extension.IExtension).Assembly.Location);
        AddReference(typeof(dnSpy.Contracts.Decompiler.IDecompiler).Assembly.Location);
        AddReference(typeof(System.ComponentModel.Composition.ExportAttribute).Assembly.Location);
        AddReference(typeof(dnlib.DotNet.TypeDef).Assembly.Location);
        AddReference(typeof(System.Windows.Controls.StackPanel).Assembly.Location);
        AddReference(typeof(System.Windows.Forms.OpenFileDialog).Assembly.Location);
        var tree = CSharpSyntaxTree.ParseText(FixtureSource);
        var resources = new[]
        {
            new ResourceDescription("TestControl.xaml", () => new MemoryStream(Encoding.UTF8.GetBytes(TestControlXaml)), isPublic: true),
            new ResourceDescription("Themes.resourcedict.xaml", () => new MemoryStream(Encoding.UTF8.GetBytes(ResourceDictionaryXaml)), isPublic: true),
        };
        var compilation = CSharpCompilation.Create("WpfCompatFixture.x", new[] { tree }, references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var result = compilation.Emit(output, manifestResources: resources);
        if (!result.Success)
            throw new InvalidOperationException("WPF fixture compile failed: " + string.Join("; ", result.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)));
        return output;
    }

    [AvaloniaFact]
    public void ClassicXamlControl_LoadsBindsHandlesEventsAndSurfacesBrokenResources()
    {
        var dir = Path.Combine(Path.GetTempPath(), "dnspy-wpf-xaml-" + Guid.NewGuid().ToString("N"));
        var profile = Path.Combine(dir, "profile");
        var logPath = Path.Combine(dir, "events.log");
        Directory.CreateDirectory(dir);
        var previousLog = Environment.GetEnvironmentVariable("WPF_XAML_FIXTURE_LOG");
        Environment.SetEnvironmentVariable("WPF_XAML_FIXTURE_LOG", logPath);
        try
        {
            CompileFixture(dir);
            var output = new List<string>();
            var host = new ExtensionHost((m, _) => output.Add(m), profile);
            var dialogs = new HeadlessDialogService
            {
                NextFiles = new[] { "/tmp/picked-classic.txt" },
                NextSaveFile = "/tmp/saved-classic.txt",
                NextFolder = "/tmp/picked-folder",
            };
            dialogs.MessageBoxResponses.Enqueue(dnSpy.Contracts.App.MsgBoxButton.Yes);
            host.Configure(new AssemblyWorkspace(), dialogs);
            host.SetProfileDirectory(profile);
            host.AddExtraDirectory(dir);
            host.Discover();
            try
            {
                var page = host.SettingsPages.Single(p => p.Title == "WPF XAML Page");
                page.Load();
                var view = Assert.IsAssignableFrom<Control>(page.CreateView());
                var window = new Window { Content = view, Width = 640, Height = 420 };
                window.Show();
                Dispatcher.UIThread.RunJobs();
                try
                {
                    var check = view.GetVisualDescendants().OfType<CheckBox>().First(c => string.Equals(c.Content as string, "Option #1", StringComparison.Ordinal));
                    var textBox = view.GetVisualDescendants().OfType<TextBox>().First(t => t.Text == "alpha");
                    var button = view.GetVisualDescendants().OfType<Button>().First(b => string.Equals(b.Content as string, "Apply", StringComparison.Ordinal));
                    var echo = view.GetVisualDescendants().OfType<TextBlock>().First(t => t.Text == "alpha");
                    Assert.True(check.IsChecked == true);

                    check.IsChecked = false;
                    textBox.Text = "beta";
                    Dispatcher.UIThread.RunJobs();
                    Assert.Equal("beta", echo.Text);
                    button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Dispatcher.UIThread.RunJobs();
                    var lines = File.ReadAllLines(logPath);
                    Assert.Contains("Apply:False:Option #1:beta:False:beta", lines);
                }
                finally
                {
                    try { window.Close(); } catch { }
                    Dispatcher.UIThread.RunJobs();
                }

                var templated = host.SettingsPages.Single(p => p.Title == "WPF Template Page");
                templated.Load();
                var templatedView = Assert.IsAssignableFrom<Control>(templated.CreateView());
                var templatedWindow = new Window { Content = templatedView, Width = 480, Height = 240 };
                templatedWindow.Show();
                Dispatcher.UIThread.RunJobs();
                try
                {
                    var rendered = templatedView.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text ?? "").ToList();
                    Assert.Contains(rendered, t => t == "From template");
                }
                finally
                {
                    try { templatedWindow.Close(); } catch { }
                    Dispatcher.UIThread.RunJobs();
                }

                var broken = host.SettingsPages.Single(p => p.Title == "WPF Broken Page");
                broken.Load();
                var brokenView = Assert.IsAssignableFrom<Control>(broken.CreateView());
                var brokenTexts = brokenView.GetLogicalDescendants().OfType<TextBlock>().Select(t => t.Text ?? "").ToList();
                if (brokenView is TextBlock single)
                    brokenTexts.Add(single.Text ?? "");
                Assert.Contains(brokenTexts, t => t.Contains("Missing.xaml", StringComparison.OrdinalIgnoreCase) || t.Contains("not found", StringComparison.OrdinalIgnoreCase));
                Assert.Contains(output, m => m.Contains("Missing.xaml", StringComparison.OrdinalIgnoreCase) || m.Contains("not found", StringComparison.OrdinalIgnoreCase));

                page.Save();
                var allLines = File.ReadAllLines(logPath);
                Assert.Contains("MsgBox:Yes", allLines);
                Assert.Contains("Page:Applied", allLines);
                Assert.Contains("DlgOpen:OK:/tmp/picked-classic.txt", allLines);
                Assert.Contains("DlgSave:OK:/tmp/saved-classic.txt", allLines);
                Assert.Contains("DlgFolder:OK:/tmp/picked-folder", allLines);
            }
            finally
            {
                host.Shutdown();
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable("WPF_XAML_FIXTURE_LOG", previousLog);
            try { Directory.Delete(dir, true); } catch { }
        }
    }
}
