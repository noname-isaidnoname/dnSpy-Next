using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit;
using DnSpy.App.Controls;
using DnSpy.App.Services;
using DnSpy.App.ViewModels;
using DnSpy.App.Views;
using DnSpy.Core;
using DnSpy.Extensions;
using Xunit;

namespace DnSpy.App.Tests;

public sealed class SettingsWorkstreamParityTests
{
    private static string SampleAssemblyPath => typeof(DnSpy.SampleLibrary.TaskBoard).Assembly.Location;
    private static string ArtifactDirectory => Path.Combine(Path.GetTempPath(), "dnspy-next-headless-tests");

    private sealed class Session : IDisposable
    {
        public string ProfileDirectory { get; }
        public SettingsService Settings { get; }
        public HeadlessDialogService Dialogs { get; }
        public MainWindowViewModel Vm { get; }
        public MainWindow Window { get; }
        public Session()
        {
            ProfileDirectory = Path.Combine(Path.GetTempPath(), "dnspy-next-settings-workstream-" + Guid.NewGuid().ToString("N"));
            Settings = new SettingsService(ProfileDirectory);
            Dialogs = new HeadlessDialogService();
            Vm = new MainWindowViewModel(Settings, Dialogs);
            Vm.ApplyTheme(ThemeKind.Dark);
            Window = new MainWindow { DataContext = Vm, Width = 1360, Height = 860 };
            Window.Show();
            Dispatcher.UIThread.RunJobs();
        }
        public async Task<LoadedAssembly> LoadSampleAsync()
        {
            Assert.True(await Vm.OpenAssemblyAsync(SampleAssemblyPath, showErrors: false));
            return Vm.Workspace.Assemblies.Single();
        }
        public void Dispose()
        {
            try { Window.Close(); } catch { }
            try { BackgroundImageService.Reset(); } catch { }
            Dispatcher.UIThread.RunJobs();
            try { if (Directory.Exists(ProfileDirectory)) Directory.Delete(ProfileDirectory, true); } catch { }
        }
    }

    private static void ForceRender(Window window)
    {
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick(2);
        Dispatcher.UIThread.RunJobs();
    }

    private static byte[] CapturePng(Window window, string name)
    {
        ForceRender(window);
        var frame = window.CaptureRenderedFrame();
        Assert.NotNull(frame);
        Directory.CreateDirectory(ArtifactDirectory);
        var path = Path.Combine(ArtifactDirectory, name + ".png");
        frame!.Save(path, PngBitmapEncoderOptions.Default);
        var bytes = File.ReadAllBytes(path);
        Assert.True(bytes.Length > 5_000, $"Rendered frame '{name}' looks empty ({bytes.Length} bytes).");
        return bytes;
    }

    private static T? FindNamed<T>(Visual root, string name) where T : Control =>
        root.GetVisualDescendants().OfType<T>().FirstOrDefault(c => string.Equals(c.Name, name, StringComparison.Ordinal));

    private static CheckBox? FindCheckBox(Visual root, string content)
    {
        var all = root.GetVisualDescendants().OfType<CheckBox>()
            .Where(c => string.Equals(c.Content as string, content, StringComparison.Ordinal)).ToList();
        return all.FirstOrDefault(c => c.IsEffectivelyVisible) ?? all.FirstOrDefault();
    }

    private static T? FindRowControl<T>(Visual root, string label) where T : Control
    {
        foreach (var textBlock in root.GetVisualDescendants().OfType<TextBlock>())
        {
            if (!textBlock.IsEffectivelyVisible || !string.Equals(textBlock.Text, label, StringComparison.Ordinal))
                continue;
            if (textBlock.Parent is Panel panel)
            {
                var control = panel.Children.OfType<T>().FirstOrDefault();
                if (control is not null)
                    return control;
            }
        }
        return null;
    }

    private static void Click(Control control)
    {
        if (control is Button button)
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
    }

    private static async Task<string> CreateSolidPngAsync(IBrush brush, int size = 24)
    {
        const string redPng = "iVBORw0KGgoAAAANSUhEUgAAABAAAAAQCAIAAACQkWg2AAAAIUlEQVR4nGP8z0AaYCJRPcOoBmIAE1GqkMCoBmIAyaEEAEAuAR9UPEsJAAAAAElFTkSuQmCC";
        const string bluePng = "iVBORw0KGgoAAAANSUhEUgAAABAAAAAQCAIAAACQkWg2AAAAI0lEQVR4nGNkYPjPQApgIkk1w6gG4gATkergYFQDMYDkUAIAPjABH26QQDYAAAAASUVORK5CYII=";
        var path = Path.Combine(Path.GetTempPath(), "dnspy-bg-test-" + Guid.NewGuid().ToString("N") + ".png");
        bool blue = brush is ISolidColorBrush solid && solid.Color.B == 255 && solid.Color.R == 0;
        await File.WriteAllBytesAsync(path, Convert.FromBase64String(blue ? bluePng : redPng));
        return path;
    }

    private sealed class BackgroundProbe : Control
    {
        public BackgroundImageTarget Target { get; set; }
        public override void Render(DrawingContext context)
        {
            BackgroundImageService.Draw(context, new Rect(0, 0, Bounds.Width, Bounds.Height), Target);
        }
    }

    [AvaloniaFact]
    public async Task BackgroundProbe_RendersForAllTargets()
    {
        var red = await CreateSolidPngAsync(Brushes.Red);
        Directory.CreateDirectory(ArtifactDirectory);
        try
        {
            var settings = new AppSettings();
            foreach (var profile in settings.BackgroundImageProfiles)
            {
                profile.IsEnabled = true;
                profile.Opacity = 1;
                profile.Stretch = "Fill";
                profile.Images.Add(red);
            }
            BackgroundImageService.Configure(settings);
            var probe = new BackgroundProbe { Target = BackgroundImageTarget.DocumentViewer, Width = 80, Height = 80 };
            var window = new Window { Width = 80, Height = 80, Content = probe };
            window.Show();
            ForceRender(window);
            var frame1 = window.CaptureRenderedFrame();
            frame1!.Save(Path.Combine(ArtifactDirectory, "settings-workstream-bg-probe.png"), PngBitmapEncoderOptions.Default);
            window.Close();
            Dispatcher.UIThread.RunJobs();

            var codeView = new CodeView { Document = DnSpy.Core.Text.HighlightedDocument.Create("class X\n{\n  int a;\n}", DnSpy.Core.Text.CodeLanguage.CSharp), Width = 300, Height = 200 };
            var cvWindow = new Window { Width = 300, Height = 200, Content = codeView };
            cvWindow.Show();
            ForceRender(cvWindow);
            var frame2 = cvWindow.CaptureRenderedFrame();
            frame2!.Save(Path.Combine(ArtifactDirectory, "settings-workstream-bg-probe-codeview.png"), PngBitmapEncoderOptions.Default);
            cvWindow.Close();
            Dispatcher.UIThread.RunJobs();

            var hexView = new HexView { Document = HexDocument.FromBytes(new byte[64], "probe.bin"), Width = 300, Height = 200 };
            var hvWindow = new Window { Width = 300, Height = 200, Content = hexView };
            hvWindow.Show();
            ForceRender(hvWindow);
            var frame3 = hvWindow.CaptureRenderedFrame();
            frame3!.Save(Path.Combine(ArtifactDirectory, "settings-workstream-bg-probe-hex.png"), PngBitmapEncoderOptions.Default);
            hvWindow.Close();
            Dispatcher.UIThread.RunJobs();
        }
        finally
        {
            BackgroundImageService.Reset();
            try { File.Delete(red); } catch { }
        }
        await Task.CompletedTask;
    }

    [Fact]
    public void SettingsModel_PersistsNormalizesAndClonesAllWorkstreamOptions()
    {
        var dir = Path.Combine(Path.GetTempPath(), "dnspy-next-settings-ws-model-" + Guid.NewGuid().ToString("N"));
        try
        {
            var service = new SettingsService(dir);
            var defaults = service.Load();
            Assert.False(defaults.UseMemoryMappedIO);
            Assert.Equal(12.5, defaults.UiFontSize);
            Assert.Contains("Inter", defaults.UiFontFamily);
            Assert.Equal(6, defaults.BackgroundImageProfiles.Count);
            Assert.All(BackgroundImageProfileSettings.AllIds, id => Assert.Contains(defaults.BackgroundImageProfiles, p => p.Id == id));
            Assert.Contains("TRACE", defaults.VisualBasicCompilerPreprocessorSymbols);
            Assert.True(defaults.VisualBasicCompilerOptimize);
            Assert.True(defaults.VisualBasicCompilerOptionExplicit);
            Assert.True(defaults.VisualBasicCompilerOptionInfer);
            Assert.False(defaults.VisualBasicCompilerOptionStrict);
            Assert.True(defaults.VisualBasicCompilerOptionCompareBinary);
            Assert.False(defaults.VisualBasicCompilerEmbedVbRuntime);
            Assert.True(defaults.DisassemblerOpenNewTab);
            Assert.True(defaults.DisassemblerShowCode);
            Assert.Equal("h", defaults.DisassemblerMasmSettings.HexSuffix);
            Assert.Equal("0x", defaults.DisassemblerGasSettings.HexPrefix);

            var rich = new AppSettings
            {
                UseMemoryMappedIO = true,
                UiFontFamily = "Liberation Sans",
                UiFontSize = 14.5,
                CodeEditorHighlightReferences = false,
                CodeEditorSelectionMargin = false,
                CodeEditorBlockStructureLineKind = 4,
                CodeEditorDisplayUrlsAsHyperlinks = false,
                CodeEditorWordWrapVisualGlyphs = false,
                CodeEditorHighlightRelatedKeywords = false,
                CodeEditorBraceMatching = false,
                CodeEditorShowBlockStructure = false,
                CodeEditorCompressEmptyOrWhitespaceLines = true,
                CodeEditorCompressNonLetterLines = true,
                CodeEditorMinimumLineSpacing = true,
                CodeEditorGlyphMargin = false,
                CodeEditorCutOrCopyBlankLineIfNoSelection = false,
                CodeEditorForceClearTypeIfNeeded = true,
                CodeEditorVbShowLineNumbers = false,
                CodeEditorVbTabSize = 6,
                CodeEditorVbIndentationSize = 3,
                CodeEditorVbConvertTabsToSpaces = true,
                CodeEditorVbHighlightReferences = false,
                CodeEditorVbBraceMatching = false,
                CodeEditorVbCompressNonLetterLines = true,
                OutputTabSize = 6,
                OutputIndentationSize = 3,
                OutputConvertTabsToSpaces = true,
                OutputHorizontalScrollBar = false,
                OutputVerticalScrollBar = false,
                OutputHighlightReferences = false,
                OutputBraceMatching = false,
                OutputLineSeparators = false,
                OutputShowBlockStructure = false,
                OutputBlockStructureLineKind = 2,
                OutputCompressEmptyOrWhitespaceLines = true,
                OutputCompressNonLetterLines = true,
                OutputMinimumLineSpacing = true,
                OutputSelectionMargin = false,
                OutputGlyphMargin = false,
                OutputMouseWheelZoom = false,
                OutputShowZoomControl = false,
                OutputWordWrapVisualGlyphs = false,
                OutputDisplayUrlsAsHyperlinks = false,
                OutputCutOrCopyBlankLineIfNoSelection = false,
                OutputForceClearTypeIfNeeded = true,
                OutputZoom = 140,
                ReplUseVirtualSpace = true,
                ReplHorizontalScrollBar = false,
                ReplVerticalScrollBar = false,
                ReplHighlightReferences = false,
                ReplBraceMatching = false,
                ReplShowBlockStructure = false,
                ReplBlockStructureLineKind = 1,
                ReplCompressNonLetterLines = true,
                ReplShowZoomControl = false,
                ReplVbIndentationSize = 2,
                ReplVbConvertTabsToSpaces = true,
                ReplVbMouseWheelZoom = false,
                ReplVbZoom = 150,
                ReplVbHighlightReferences = false,
                ReplVbBraceMatching = false,
                ReplVbShowBlockStructure = false,
                VisualBasicCompilerPreprocessorSymbols = "TRACE,DEBUG_X",
                VisualBasicCompilerOptimize = false,
                VisualBasicCompilerOptionExplicit = false,
                VisualBasicCompilerOptionInfer = false,
                VisualBasicCompilerOptionStrict = true,
                VisualBasicCompilerOptionCompareBinary = false,
                VisualBasicCompilerEmbedVbRuntime = true,
                DisassemblerOpenNewTab = false,
                DisassemblerShowCode = false,
                DisassemblerSyntax = "Gas",
            };
            rich.DisassemblerMasmSettings.UppercaseMnemonics = true;
            rich.DisassemblerMasmSettings.SpaceAfterOperandSeparator = false;
            rich.DisassemblerNasmSettings.HexPrefix = "0x";
            rich.DisassemblerNasmSettings.NumberBase = DisassemblyNumberBase.Decimal;
            rich.DisassemblerGasSettings.GasNakedRegisters = true;
            rich.DisassemblerGasSettings.MemorySizeOptions = DisassemblyMemorySizeOptions.Always;
            var viewer = rich.BackgroundImageProfiles.First(p => p.Id == BackgroundImageProfileSettings.DocumentViewerId);
            viewer.Images.AddRange(new[] { "d|/tmp/dark.png", "/tmp/second.png" });
            viewer.IsRandom = true;
            viewer.Stretch = "UniformToFill";
            viewer.StretchDirection = "DownOnly";
            viewer.ImagePlacement = "TopLeft";
            viewer.Opacity = 1.4;
            viewer.Zoom = 250;
            viewer.Interval = TimeSpan.FromSeconds(42);
            viewer.LeftMarginWidthPercent = 150;
            viewer.MaxWidth = -10;
            var codeEditor = rich.BackgroundImageProfiles.First(p => p.Id == BackgroundImageProfileSettings.CodeEditorId);
            codeEditor.Images.Add("/tmp/editor.png");
            codeEditor.ImagePlacement = "Center";
            service.Current.CopyFrom(rich);
            service.Save();
            var reloaded = new SettingsService(dir).Load();
            Assert.True(reloaded.UseMemoryMappedIO);
            Assert.Equal("Liberation Sans", reloaded.UiFontFamily);
            Assert.Equal(14.5, reloaded.UiFontSize);
            Assert.False(reloaded.CodeEditorHighlightReferences);
            Assert.False(reloaded.CodeEditorSelectionMargin);
            Assert.Equal(4, reloaded.CodeEditorBlockStructureLineKind);
            Assert.False(reloaded.CodeEditorDisplayUrlsAsHyperlinks);
            Assert.True(reloaded.CodeEditorCompressNonLetterLines);
            Assert.False(reloaded.CodeEditorVbShowLineNumbers);
            Assert.Equal(6, reloaded.CodeEditorVbTabSize);
            Assert.True(reloaded.CodeEditorVbConvertTabsToSpaces);
            Assert.False(reloaded.CodeEditorVbHighlightReferences);
            Assert.Equal(6, reloaded.OutputTabSize);
            Assert.False(reloaded.OutputHorizontalScrollBar);
            Assert.False(reloaded.OutputLineSeparators);
            Assert.Equal(2, reloaded.OutputBlockStructureLineKind);
            Assert.Equal(140, reloaded.OutputZoom);
            Assert.True(reloaded.ReplUseVirtualSpace);
            Assert.False(reloaded.ReplHorizontalScrollBar);
            Assert.False(reloaded.ReplHighlightReferences);
            Assert.Equal(1, reloaded.ReplBlockStructureLineKind);
            Assert.Equal(2, reloaded.ReplVbIndentationSize);
            Assert.True(reloaded.ReplVbConvertTabsToSpaces);
            Assert.Equal(150, reloaded.ReplVbZoom);
            Assert.False(reloaded.ReplVbBraceMatching);
            Assert.False(reloaded.DisassemblerOpenNewTab);
            Assert.False(reloaded.DisassemblerShowCode);
            Assert.True(reloaded.DisassemblerMasmSettings.UppercaseMnemonics);
            Assert.False(reloaded.DisassemblerMasmSettings.SpaceAfterOperandSeparator);
            Assert.Equal("0x", reloaded.DisassemblerNasmSettings.HexPrefix);
            Assert.Equal(DisassemblyNumberBase.Decimal, reloaded.DisassemblerNasmSettings.NumberBase);
            Assert.True(reloaded.DisassemblerGasSettings.GasNakedRegisters);
            Assert.Equal(DisassemblyMemorySizeOptions.Always, reloaded.DisassemblerGasSettings.MemorySizeOptions);
            Assert.Equal("TRACE,DEBUG_X", reloaded.VisualBasicCompilerPreprocessorSymbols);
            Assert.False(reloaded.VisualBasicCompilerOptimize);
            Assert.True(reloaded.VisualBasicCompilerOptionStrict);
            Assert.True(reloaded.VisualBasicCompilerEmbedVbRuntime);
            var reloadedViewer = reloaded.BackgroundImageProfiles.First(p => p.Id == BackgroundImageProfileSettings.DocumentViewerId);
            Assert.Equal(new[] { "d|/tmp/dark.png", "/tmp/second.png" }, reloadedViewer.Images);
            Assert.True(reloadedViewer.IsRandom);
            Assert.Equal("UniformToFill", reloadedViewer.Stretch);
            Assert.Equal("DownOnly", reloadedViewer.StretchDirection);
            Assert.Equal("TopLeft", reloadedViewer.ImagePlacement);
            Assert.Equal(1, reloadedViewer.Opacity);
            Assert.Equal(250, reloadedViewer.Zoom);
            Assert.Equal(42, reloadedViewer.IntervalSeconds);
            Assert.Equal(100, reloadedViewer.LeftMarginWidthPercent);
            Assert.Equal(0, reloadedViewer.MaxWidth);
            var reloadedEditor = reloaded.BackgroundImageProfiles.First(p => p.Id == BackgroundImageProfileSettings.CodeEditorId);
            Assert.Contains("/tmp/editor.png", reloadedEditor.Images);
            Assert.Equal("Center", reloadedEditor.ImagePlacement);

            // CopyFrom deep copies profiles and disassembler styles.
            var copy = new AppSettings();
            copy.CopyFrom(reloaded);
            reloadedViewer.Images.Add("/tmp/mutated.png");
            reloaded.DisassemblerMasmSettings.UppercaseMnemonics = false;
            var copiedViewer = copy.BackgroundImageProfiles.First(p => p.Id == BackgroundImageProfileSettings.DocumentViewerId);
            Assert.DoesNotContain("/tmp/mutated.png", copiedViewer.Images);
            Assert.True(copy.DisassemblerMasmSettings.UppercaseMnemonics);
        }
        finally
        {
            try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { }
        }
    }

    [AvaloniaFact]
    public async Task HighContrastTheme_IsReal_ShowAllThemesRevealsAndSelectsIt()
    {
        using var session = new Session();
        var hc = ThemeManager.All.FirstOrDefault(t => t.Kind == ThemeKind.HighContrast);
        Assert.NotNull(hc);
        Assert.True(hc!.IsHighContrast);
        Assert.Equal("High Contrast", hc.DisplayName);
        Assert.True(ThemeManager.FindTheme("HighContrast") is not null);
        Assert.True(ThemeManager.FindTheme("hc") is not null);
        Assert.True(ThemeManager.FindTheme(hc.ThemeGuid) is not null);
        Assert.NotEqual(hc.WindowBackground, hc.TextPrimary);
        Assert.True(hc.CodeBackground != hc.SyntaxKeyword && hc.CodeBackground != hc.SyntaxString);

        ThemeManager.ShowAllThemes = false;
        ThemeManager.Apply(ThemeKind.Dark);
        Dispatcher.UIThread.RunJobs();
        Assert.DoesNotContain(ThemeManager.VisibleThemes, t => t.Kind == ThemeKind.HighContrast);

        var dialog = new SettingsDialog(session.Vm);
        dialog.Show();
        ForceRender(dialog);
        try
        {
            Assert.True(dialog.SelectCategoryByKey("environment.general"));
            ForceRender(dialog);
            var mmap = FindCheckBox(dialog, "Use memory-mapped IO when opening files");
            Assert.NotNull(mmap);
            mmap!.IsChecked = true;
            Dispatcher.UIThread.RunJobs();
            Assert.True(dialog.WorkingSettings.UseMemoryMappedIO);
            mmap.IsChecked = false;
            Dispatcher.UIThread.RunJobs();
            Assert.False(dialog.WorkingSettings.UseMemoryMappedIO);
            var themeCombo = FindNamed<ComboBox>(dialog, "ThemeCombo")!;
            Assert.Equal(3, themeCombo.ItemCount);
            var showAll = FindCheckBox(dialog, "Show all themes (including high contrast)");
            Assert.NotNull(showAll);
            showAll!.IsChecked = true;
            Dispatcher.UIThread.RunJobs();
            ForceRender(dialog);
            Assert.Equal(4, themeCombo.ItemCount);
            Assert.True(dialog.WorkingSettings.ShowAllThemes);
            themeCombo.SelectedIndex = 3;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(ThemeKind.HighContrast, ThemeManager.CurrentKind);
            Assert.True(ThemeManager.Current.IsHighContrast);
            Assert.True(dialog.WorkingSettings.Theme is "HighContrast" or "hc" ||
                        ThemeManager.MatchesTheme(ThemeManager.Current, dialog.WorkingSettings.Theme));
            Assert.Equal(Colors.Black, ((ISolidColorBrush)Application.Current!.Resources["WindowBackgroundBrush"]!).Color);
            Assert.Equal(Colors.White, ((ISolidColorBrush)Application.Current!.Resources["TextPrimaryBrush"]!).Color);
            CapturePng(dialog, "settings-workstream-high-contrast");
            Assert.True(dialog.SaveSettings());
            Assert.Equal(ThemeKind.HighContrast, ThemeManager.CurrentKind);
            var persisted = new SettingsService(session.ProfileDirectory).Load();
            Assert.True(ThemeManager.MatchesTheme(ThemeManager.Current, persisted.Theme));
            ForceRender(session.Window);
            CapturePng(session.Window, "settings-workstream-main-high-contrast");
        }
        finally
        {
            if (dialog.IsVisible) dialog.Close();
            Dispatcher.UIThread.RunJobs();
            ThemeManager.ShowAllThemes = false;
            ThemeManager.Apply(ThemeKind.Dark);
            Dispatcher.UIThread.RunJobs();
        }
        await Task.CompletedTask;
    }

    [AvaloniaFact]
    public void HighContrastPrecedence_OSOverridesSavedTheme_AndRuntimeChangesRestorePreference()
    {
        var previousOverride = ThemeManager.SystemHighContrastOverride;
        try
        {
            ThemeManager.SetSystemHighContrast(false);
            ThemeManager.SetSystemHighContrast(null);
            ThemeManager.LoadThemes(null, forceReload: true);
            ThemeManager.ShowAllThemes = false;
            Assert.True(ThemeManager.ApplyConfiguredTheme("Dark", false));
            Assert.False(ThemeManager.IsHighContrast);
            Assert.True(ThemeManager.HasPlatformSettingsSubscription);
            Assert.Equal(ThemeKind.Dark, ThemeManager.CurrentKind);

            // Runtime OS high-contrast changes switch to High Contrast and take precedence over
            // explicit saved/selected non-high-contrast themes.
            ThemeManager.SetSystemHighContrast(true);
            Assert.True(ThemeManager.IsHighContrast);
            Assert.Equal(ThemeKind.HighContrast, ThemeManager.CurrentKind);
            Assert.Equal("Dark", ThemeManager.ConfiguredThemeId);
            Assert.True(ThemeManager.ApplyConfiguredTheme("Light", true));
            Assert.Equal(ThemeKind.HighContrast, ThemeManager.CurrentKind);
            Assert.Equal("Light", ThemeManager.ConfiguredThemeId);
            ThemeManager.Apply(ThemeKind.Light);
            Assert.Equal(ThemeKind.HighContrast, ThemeManager.CurrentKind);

            // Turning OS high contrast off restores the remembered explicit preference.
            ThemeManager.SetSystemHighContrast(false);
            Assert.False(ThemeManager.IsHighContrast);
            Assert.Equal(ThemeKind.Light, ThemeManager.CurrentKind);
            Assert.Equal("Light", ThemeManager.ConfiguredThemeId);

            // Startup path with OS high contrast active and saved Dark stays on High Contrast.
            ThemeManager.SetSystemHighContrast(true);
            Assert.True(ThemeManager.ApplyConfiguredTheme("Dark", false));
            Assert.Equal(ThemeKind.HighContrast, ThemeManager.CurrentKind);
            Assert.Equal("Dark", ThemeManager.ConfiguredThemeId);
            ThemeManager.SetSystemHighContrast(false);
            Assert.Equal(ThemeKind.Dark, ThemeManager.CurrentKind);

            // Explicit High Contrast selection remains honored when OS high contrast is off and
            // ShowAllThemes exposes it.
            ThemeManager.ShowAllThemes = true;
            Assert.True(ThemeManager.ApplyConfiguredTheme("HighContrast", true));
            Assert.Equal(ThemeKind.HighContrast, ThemeManager.CurrentKind);
            Assert.Equal("HighContrast", ThemeManager.ConfiguredThemeId);
        }
        finally
        {
            ThemeManager.ShowAllThemes = false;
            if (previousOverride is { } previous)
                ThemeManager.SetSystemHighContrast(previous);
            else
            {
                ThemeManager.SetSystemHighContrast(false);
                ThemeManager.SetSystemHighContrast(null);
            }
            ThemeManager.ApplyConfiguredTheme("Dark", false);
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaFact]
    public void MainWindowViewModel_OsHighContrast_PreservesSavedThemeAcrossSaveSettings()
    {
        var previousOverride = ThemeManager.SystemHighContrastOverride;
        var previousCulture = CultureService.CurrentCode;
        var dir = Path.Combine(Path.GetTempPath(), "dnspy-next-hc-vm-" + Guid.NewGuid().ToString("N"));
        MainWindowViewModel? vm = null;
        try
        {
            ThemeManager.SetSystemHighContrast(false);
            ThemeManager.SetSystemHighContrast(null);
            var service = new SettingsService(dir);
            service.Current.Theme = "Light";
            service.Save();
            var reloaded = new SettingsService(dir);
            ThemeManager.SetSystemHighContrast(true);
            vm = new MainWindowViewModel(reloaded, new HeadlessDialogService(), suppressStartupRestore: true);
            Assert.Equal(ThemeKind.HighContrast, ThemeManager.CurrentKind);
            Assert.True(ThemeManager.IsHighContrast);
            vm.SaveSettings();
            Assert.Equal("Light", reloaded.Current.Theme);

            // ApplySettings with OS high contrast still on keeps HC but remembers the applied theme.
            var lightSnapshot = vm.CreateSettingsSnapshot();
            var darkSnapshot = lightSnapshot.Clone();
            darkSnapshot.Theme = "Dark";
            vm.ApplySettings(darkSnapshot);
            Assert.Equal(ThemeKind.HighContrast, ThemeManager.CurrentKind);
            Assert.Equal("Dark", ThemeManager.ConfiguredThemeId);

            ThemeManager.SetSystemHighContrast(false);
            Assert.Equal(ThemeKind.Dark, ThemeManager.CurrentKind);
            vm.ApplySettings(lightSnapshot);
            Assert.Equal(ThemeKind.Light, ThemeManager.CurrentKind);
        }
        finally
        {
            try { vm?.Workspace.Dispose(); } catch { }
            ThemeManager.ShowAllThemes = false;
            if (previousOverride is { } previous)
                ThemeManager.SetSystemHighContrast(previous);
            else
            {
                ThemeManager.SetSystemHighContrast(false);
                ThemeManager.SetSystemHighContrast(null);
            }
            ThemeManager.ApplyConfiguredTheme("Dark", false);
            try { CultureService.Apply(previousCulture); } catch { }
            try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { }
            Dispatcher.UIThread.RunJobs();
        }
    }

    [Fact]
    public void ScrollBarVisibility_RoundTripsThroughCloneCopyFromAndPersistence()
    {
        var dir = Path.Combine(Path.GetTempPath(), "dnspy-next-scrollbar-" + Guid.NewGuid().ToString("N"));
        try
        {
            var service = new SettingsService(dir);
            var current = service.Current;
            current.CodeEditorHorizontalScrollBarVisibility = 1; // Visible
            current.CodeEditorVerticalScrollBarVisibility = 2;   // Hidden
            current.CodeEditorVbHorizontalScrollBarVisibility = 1;
            current.CodeEditorVbVerticalScrollBarVisibility = 2;
            current.TextViewerHorizontalScrollBarVisibility = 1;
            current.TextViewerVerticalScrollBarVisibility = 2;
            current.OutputHorizontalScrollBar = false;
            current.OutputVerticalScrollBar = false;
            current.ReplHorizontalScrollBar = false;
            current.ReplVerticalScrollBar = false;
            current.ReplVbHorizontalScrollBar = false;
            current.ReplVbVerticalScrollBar = false;
            service.Save();

            var reloaded = new SettingsService(dir).Load();
            Assert.Equal(1, reloaded.CodeEditorHorizontalScrollBarVisibility);
            Assert.Equal(2, reloaded.CodeEditorVerticalScrollBarVisibility);
            Assert.Equal(1, reloaded.CodeEditorVbHorizontalScrollBarVisibility);
            Assert.Equal(2, reloaded.CodeEditorVbVerticalScrollBarVisibility);
            Assert.Equal(1, reloaded.TextViewerHorizontalScrollBarVisibility);
            Assert.Equal(2, reloaded.TextViewerVerticalScrollBarVisibility);
            Assert.True(reloaded.CodeEditorHorizontalScrollBar);
            Assert.False(reloaded.CodeEditorVerticalScrollBar);
            Assert.True(reloaded.CodeEditorVbHorizontalScrollBar);
            Assert.False(reloaded.CodeEditorVbVerticalScrollBar);
            Assert.True(reloaded.TextViewerHorizontalScrollBar);
            Assert.False(reloaded.TextViewerVerticalScrollBar);
            Assert.False(reloaded.OutputHorizontalScrollBar);
            Assert.False(reloaded.OutputVerticalScrollBar);
            Assert.False(reloaded.ReplHorizontalScrollBar);
            Assert.False(reloaded.ReplVerticalScrollBar);
            Assert.False(reloaded.ReplVbHorizontalScrollBar);
            Assert.False(reloaded.ReplVbVerticalScrollBar);

            // Clone/CopyFrom (used by SettingsDialog and ApplySettings) must not let the bool
            // alias setters overwrite the canonical Visibility ints.
            var clone = reloaded.Clone();
            Assert.Equal(1, clone.CodeEditorHorizontalScrollBarVisibility);
            Assert.Equal(2, clone.CodeEditorVerticalScrollBarVisibility);
            Assert.Equal(1, clone.CodeEditorVbHorizontalScrollBarVisibility);
            Assert.Equal(2, clone.CodeEditorVbVerticalScrollBarVisibility);
            Assert.Equal(1, clone.TextViewerHorizontalScrollBarVisibility);
            Assert.Equal(2, clone.TextViewerVerticalScrollBarVisibility);
            Assert.False(clone.OutputHorizontalScrollBar);
            Assert.False(clone.ReplVerticalScrollBar);

            var target = new AppSettings();
            target.CopyFrom(clone);
            Assert.Equal(1, target.CodeEditorHorizontalScrollBarVisibility);
            Assert.Equal(2, target.CodeEditorVerticalScrollBarVisibility);
            Assert.Equal(1, target.CodeEditorVbHorizontalScrollBarVisibility);
            Assert.Equal(2, target.CodeEditorVbVerticalScrollBarVisibility);
            Assert.Equal(1, target.TextViewerHorizontalScrollBarVisibility);
            Assert.Equal(2, target.TextViewerVerticalScrollBarVisibility);
            Assert.False(target.OutputHorizontalScrollBar);
            Assert.False(target.ReplHorizontalScrollBar);
        }
        finally
        {
            try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { }
        }
    }

    [AvaloniaFact]
    public void CustomDntheme_ParsesLegacyKeysSystemColorsInheritanceAndSkipsInvalidFiles()
    {
        var dir = Path.Combine(Path.GetTempPath(), "dnspy-next-theme-" + Guid.NewGuid().ToString("N"));
        var themesDir = Path.Combine(dir, "Themes");
        var guid = Guid.NewGuid();
        var badGuid = Guid.NewGuid();
        try
        {
            Directory.CreateDirectory(themesDir);
            File.WriteAllText(Path.Combine(themesDir, "custom.dntheme"), $$"""
<theme guid="{{guid:D}}" name="custom-old" menu-name="_Custom__Old" order="777" is-dark="true">
  <colors>
    <color name="defaulttext" fg="SystemColors.WindowText" bg="#FF101010" />
    <color name="text" fg="#FF0A0B0C" />
    <color name="keyword" fg="SystemColors.HotTrack" />
    <color name="comment" fg="DarkGreen" />
    <color name="assemblymodule" fg="#112233" />
    <color name="selectedtext" bg="SystemColors.Highlight" />
    <color name="inactiveselectedtext" bg="SystemColors.InactiveCaption" />
    <color name="currentline" fg="#FF202020" />
    <color name="linenumber" fg="DarkGray" />
    <color name="treeview" fg="SystemColors.ControlText" bg="SystemColors.Control" />
    <color name="environmentbackgroundbrush" bg="SystemColors.Window" />
    <color name="environmentforeground" fg="SystemColors.WindowText" />
    <color name="treeviewborder" bg="SystemColors.ControlDark" />
    <color name="hyperlinknormal" bg="SystemColors.HotTrack" />
    <color name="hyperlinkmouseover" bg="SystemColors.Highlight" />
    <color name="environmentscrollbarthumbbackground" bg="SystemColors.ScrollBar" />
  </colors>
</theme>
""");
            File.WriteAllText(Path.Combine(themesDir, "broken.dntheme"), $$"""
<theme guid="{{badGuid:D}}" name="broken" menu-name="_Broken" is-dark="true">
  <colors>
    <color name="defaulttext" fg="#NOTACOLOR" bg="#FF101010" />
  </colors>
</theme>
""");
            ThemeManager.SetSystemHighContrast(false);
            ThemeManager.SetSystemHighContrast(null);
            ThemeManager.LoadThemes(dir, forceReload: true);
            var theme = ThemeManager.FindTheme(guid.ToString("D"));
            Assert.NotNull(theme);
            Assert.True(theme!.IsCustom);
            Assert.Equal(guid.ToString("D"), theme.ThemeGuid, ignoreCase: true);
            Assert.Equal("Custom_Old", theme.DisplayName);
            Assert.Equal(Colors.White, theme.WindowBackground); // SystemColors.Window
            Assert.Equal(Color.Parse("#FFF0F0F0"), theme.PanelBackground); // SystemColors.Control
            Assert.Equal(Color.Parse("#FF101010"), theme.CodeBackground);
            Assert.Equal(Colors.Black, theme.TextPrimary); // SystemColors.WindowText
            Assert.Equal(Color.Parse("#FF0A0B0C"), theme.SyntaxPlain); // text override
            Assert.Equal(Color.Parse("#FF0066CC"), theme.SyntaxKeyword); // SystemColors.HotTrack
            Assert.Equal(Color.Parse("DarkGreen"), theme.SyntaxComment);
            Assert.Equal(Color.Parse("#FF0A0B0C"), theme.SyntaxTypeName); // omitted -> inherits text
            Assert.Equal(Color.Parse("#FF112233"), theme.SyntaxModule);
            Assert.Equal(Color.Parse("#FF3399FF"), theme.SelectedBackground); // SystemColors.Highlight
            Assert.Equal(Color.Parse("#FFBFCDDB"), theme.SelectedInactiveBackground); // SystemColors.InactiveCaption
            Assert.Equal(Color.Parse("#FF202020"), theme.CurrentLineBackground);
            Assert.Equal(Color.Parse("DarkGray"), theme.GutterForeground);
            Assert.Equal(Color.Parse("#FFA0A0A0"), theme.Border); // SystemColors.ControlDark
            Assert.Equal(Color.Parse("#FF0066CC"), theme.Accent);
            Assert.Equal(Color.Parse("#FF3399FF"), theme.AccentHover);
            Assert.Equal(Color.Parse("#FFCDCDCD"), theme.ScrollbarThumb); // SystemColors.ScrollBar
            Assert.Null(ThemeManager.FindTheme(badGuid.ToString("D")));

            Assert.True(ThemeManager.ApplyConfiguredTheme(guid.ToString("D"), false));
            Assert.Equal(guid.ToString("D"), ThemeManager.Current.ThemeGuid, ignoreCase: true);
        }
        finally
        {
            ThemeManager.SetSystemHighContrast(false);
            ThemeManager.SetSystemHighContrast(null);
            ThemeManager.LoadThemes(null, forceReload: true);
            ThemeManager.ApplyConfiguredTheme("Dark", false);
            Dispatcher.UIThread.RunJobs();
            try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { }
        }
    }

    [AvaloniaFact]
    public void LegacyCustomThemeGuid_ImportsAndResolvesFromProfileThemes()
    {
        var dir = Path.Combine(Path.GetTempPath(), "dnspy-next-theme-migrate-" + Guid.NewGuid().ToString("N"));
        var themesDir = Path.Combine(dir, "Themes");
        var guid = Guid.NewGuid();
        try
        {
            Directory.CreateDirectory(themesDir);
            File.WriteAllText(Path.Combine(themesDir, "mytheme.dntheme"), $$"""
<theme guid="{{guid:D}}" name="mytheme" menu-name="_My Theme" order="500" is-dark="true">
  <colors>
    <color name="defaulttext" fg="#FFDCDCDC" bg="#FF1E1E1E" />
    <color name="environmentbackgroundbrush" bg="#FF2D2D30" />
    <color name="keyword" fg="#FF569CD6" />
  </colors>
</theme>
""");
            var xmlPath = Path.Combine(dir, "dnSpy.xml");
            File.WriteAllText(xmlPath, $$"""
<settings>
  <section _="34CF0AF5-D265-4393-BC68-9B8C9B8EA622" ThemeGuid="{{guid:D}}" ShowAllThemes="true" />
  <section _="B744AE6D-24E0-47A3-ACF6-388ECCB1C65A">
    <section _="ThemeFontSettings" name="text">
      <section _="FontSettings" theme-guid="{{guid:D}}" font-family="Custom Mono" font-size="14" />
    </section>
  </section>
</settings>
""");
            var service = new SettingsService(dir);
            var result = service.ImportLegacySettings(xmlPath);
            Assert.True(result.Imported);
            var loaded = service.Load();
            Assert.Equal(guid.ToString("D"), loaded.Theme, ignoreCase: true);
            Assert.True(loaded.ShowAllThemes);
            Assert.Equal("Custom Mono", loaded.EditorFontFamily);
            Assert.Equal(14, loaded.FontSize);

            ThemeManager.SetSystemHighContrast(false);
            ThemeManager.SetSystemHighContrast(null);
            ThemeManager.LoadThemes(dir, forceReload: true);
            Assert.True(ThemeManager.ApplyConfiguredTheme(loaded.Theme, loaded.ShowAllThemes));
            Assert.Equal(guid.ToString("D"), ThemeManager.Current.ThemeGuid, ignoreCase: true);
            Assert.Equal(Color.Parse("#FF2D2D30"), ThemeManager.Current.WindowBackground);
            Assert.Equal(Color.Parse("#FF569CD6"), ThemeManager.Current.SyntaxKeyword);
        }
        finally
        {
            ThemeManager.SetSystemHighContrast(false);
            ThemeManager.SetSystemHighContrast(null);
            ThemeManager.LoadThemes(null, forceReload: true);
            ThemeManager.ApplyConfiguredTheme("Dark", false);
            Dispatcher.UIThread.RunJobs();
            try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { }
        }
    }

    [AvaloniaFact]
    public void FontsPage_HasAllCategories_AndAppliesUiAndHexFonts()
    {
        using var session = new Session();
        var dialog = new SettingsDialog(session.Vm);
        dialog.Show();
        ForceRender(dialog);
        try
        {
            Assert.True(dialog.SelectCategoryByKey("environment.fonts"));
            ForceRender(dialog);
            var category = FindNamed<ComboBox>(dialog, "FontCategoryCombo")!;
            Assert.Equal(4, category.ItemCount);
            var textPanel = FindNamed<StackPanel>(dialog, "TextEditorFontPanel")!;
            var outputPanel = FindNamed<StackPanel>(dialog, "OutputFontPanel")!;
            var hexPanel = FindNamed<StackPanel>(dialog, "HexFontPanel")!;
            var uiPanel = FindNamed<StackPanel>(dialog, "UiFontPanel")!;
            Assert.True(textPanel.IsVisible);
            Assert.False(outputPanel.IsVisible);
            Assert.False(hexPanel.IsVisible);
            Assert.False(uiPanel.IsVisible);
            category.SelectedIndex = 2;
            ForceRender(dialog);
            Assert.True(hexPanel.IsVisible);
            Assert.False(textPanel.IsVisible);
            var hexBox = FindNamed<TextBox>(dialog, "HexFontFamilyBox")!;
            var hexSize = FindNamed<NumericUpDown>(dialog, "HexFontSizeBox")!;
            hexBox.Text = "Liberation Mono, monospace";
            hexSize.Value = 15.5m;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("Liberation Mono, monospace", dialog.WorkingSettings.HexFontFamily);
            Assert.Equal(15.5, dialog.WorkingSettings.HexFontSize);
            CapturePng(dialog, "settings-workstream-fonts-hex");

            category.SelectedIndex = 3;
            ForceRender(dialog);
            Assert.True(uiPanel.IsVisible);
            Assert.False(hexPanel.IsVisible);
            var uiBox = FindNamed<TextBox>(dialog, "UiFontFamilyBox")!;
            var uiSize = FindNamed<NumericUpDown>(dialog, "UiFontSizeBox")!;
            uiBox.Text = "DejaVu Sans";
            uiSize.Value = 15;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("DejaVu Sans", dialog.WorkingSettings.UiFontFamily);
            Assert.Equal(15, dialog.WorkingSettings.UiFontSize);
            CapturePng(dialog, "settings-workstream-fonts-ui");

            category.SelectedIndex = 1;
            ForceRender(dialog);
            Assert.True(outputPanel.IsVisible);
            var outputBox = FindNamed<TextBox>(dialog, "OutputFontFamilyBox")!;
            outputBox.Text = "Liberation Mono, monospace";
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("Liberation Mono, monospace", dialog.WorkingSettings.OutputFontFamily);
            category.SelectedIndex = 0;
            ForceRender(dialog);
            Assert.True(textPanel.IsVisible);

            Assert.True(dialog.SaveSettings());
            Assert.Equal("DejaVu Sans", session.Vm.Settings.UiFontFamily);
            Assert.Equal(15, session.Vm.Settings.UiFontSize);
            Assert.Equal("Liberation Mono, monospace", session.Vm.Settings.HexFontFamily);
            Assert.Equal("Liberation Mono, monospace", session.Vm.Settings.OutputFontFamily);
            Assert.Equal("DejaVu Sans", ThemeManager.UiFontFamily);
            Assert.Equal(15, ThemeManager.UiFontSize);
            Assert.Contains("DejaVu Sans", session.Window.FontFamily.ToString(), StringComparison.OrdinalIgnoreCase);
            Assert.Equal(15, session.Window.FontSize);
            var persisted = new SettingsService(session.ProfileDirectory).Load();
            Assert.Equal("DejaVu Sans", persisted.UiFontFamily);
            Assert.Equal(15, persisted.UiFontSize);
            Assert.Equal("Liberation Mono, monospace", persisted.HexFontFamily);
        }
        finally
        {
            if (dialog.IsVisible) dialog.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaFact]
    public async Task CodeEditorAdvancedOptions_AreExposedInPagesAndWiredToEditableView()
    {
        using var session = new Session();
        var assembly = await session.LoadSampleAsync();
        var typeNode = assembly.FindTypeNode("DnSpy.SampleLibrary.TaskBoard")!;

        var dialog = new SettingsDialog(session.Vm);
        dialog.Show();
        ForceRender(dialog);
        try
        {
            Assert.Contains("codeeditor.scrollbars", dialog.PageKeys);
            Assert.True(dialog.SelectCategoryByKey("codeeditor.advanced"));
            ForceRender(dialog);
            var page = dialog.FindControl<ScrollViewer>("PageCodeEditorAdvanced")!;
            Assert.NotNull(FindCheckBox(page, "Highlight references"));
            Assert.NotNull(FindCheckBox(page, "Highlight related keywords"));
            Assert.NotNull(FindCheckBox(page, "Highlight matching brace"));
            Assert.NotNull(FindCheckBox(page, "Show block structure"));
            Assert.NotNull(FindCheckBox(page, "Compress empty or whitespace lines"));
            Assert.NotNull(FindCheckBox(page, "Compress lines without alphanumeric characters"));
            Assert.NotNull(FindCheckBox(page, "Minimum line spacing"));
            Assert.NotNull(FindCheckBox(page, "Show selection margin"));
            Assert.NotNull(FindCheckBox(page, "Show glyph margin"));
            FindCheckBox(page, "Highlight references")!.IsChecked = false;
            Dispatcher.UIThread.RunJobs();
            Assert.False(dialog.WorkingSettings.CodeEditorHighlightReferences);
            CapturePng(dialog, "settings-workstream-codeeditor-advanced");

            Assert.True(dialog.SelectCategoryByKey("codeeditor.csharp.advanced"));
            ForceRender(dialog);
            Assert.NotNull(FindCheckBox(dialog, "Highlight matching brace"));
            var csharpBrace = FindCheckBox(dialog, "Highlight matching brace");
            Assert.NotNull(csharpBrace);
            csharpBrace!.IsChecked = false;
            Dispatcher.UIThread.RunJobs();
            Assert.False(dialog.WorkingSettings.CodeEditorBraceMatching);

            Assert.True(dialog.SelectCategoryByKey("codeeditor.visualbasic.advanced"));
            ForceRender(dialog);
            var vbBrace = FindCheckBox(dialog, "Highlight matching brace");
            Assert.NotNull(vbBrace);
            vbBrace!.IsChecked = false;
            Dispatcher.UIThread.RunJobs();
            Assert.False(dialog.WorkingSettings.CodeEditorVbBraceMatching);
            Assert.False(FindCheckBox(dialog, "Highlight matching brace") is null);
            Assert.True(dialog.SelectCategoryByKey("codeeditor.visualbasic.tabs"));
            ForceRender(dialog);
            var vbTabSize = dialog.GetVisualDescendants().OfType<NumericUpDown>().First(n => n.IsEffectivelyVisible);
            vbTabSize.Value = 7;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(7, dialog.WorkingSettings.CodeEditorVbTabSize);

            Assert.True(dialog.SelectCategoryByKey("codeeditor.scrollbars"));
            ForceRender(dialog);
            var horizontal = FindCheckBox(dialog, "Horizontal scroll bar");
            Assert.NotNull(horizontal);
            horizontal!.IsChecked = false;
            Dispatcher.UIThread.RunJobs();
            Assert.False(dialog.WorkingSettings.CodeEditorHorizontalScrollBarVisibility <= 1);

            var settings = session.Vm.CreateSettingsSnapshot();
            settings.CodeEditorHighlightReferences = false;
            settings.CodeEditorSelectionMargin = false;
            settings.CodeEditorGlyphMargin = false;
            settings.CodeEditorBlockStructureLineKind = 1;
            settings.CodeEditorDisplayUrlsAsHyperlinks = false;
            settings.CodeEditorEnableHyperlinks = true;
            settings.CodeEditorCompressNonLetterLines = true;
            settings.CodeEditorCompressEmptyOrWhitespaceLines = true;
            settings.CodeEditorLineSeparators = true;
        }
        finally
        {
            if (dialog.IsVisible) dialog.Close();
            Dispatcher.UIThread.RunJobs();
        }
        {
            var settings = session.Vm.CreateSettingsSnapshot();
            settings.CodeEditorHighlightReferences = false;
            settings.CodeEditorSelectionMargin = false;
            settings.CodeEditorGlyphMargin = false;
            settings.CodeEditorBlockStructureLineKind = 1;
            settings.CodeEditorDisplayUrlsAsHyperlinks = false;
            settings.CodeEditorEnableHyperlinks = true;
            settings.CodeEditorCompressNonLetterLines = true;
            settings.CodeEditorCompressEmptyOrWhitespaceLines = true;
            settings.CodeEditorLineSeparators = true;
            session.Vm.ApplySettings(settings);
        }

        var window = new EditCodeWindow(session.Vm, assembly, typeNode.Token);
        window.Show(session.Window);
        var deadline = Environment.TickCount64 + 10000;
        while (window.ViewModel.IsLoading && Environment.TickCount64 < deadline)
        {
            await Task.Delay(10);
            Dispatcher.UIThread.RunJobs();
        }
        try
        {
            var editable = window.GetVisualDescendants().OfType<EditableCodeView>().First();
            var textEditor = editable.GetVisualDescendants().OfType<TextEditor>().First();
            Assert.False(editable.HighlightReferences);
            Assert.False(editable.SelectionMargin);
            Assert.False(editable.GlyphMargin);
            Assert.Equal(1, editable.BlockStructureLineKind);
            Assert.False(editable.DisplayUrlsAsHyperlinks);
            Assert.False(textEditor.Options.EnableHyperlinks);
            Assert.True(editable.CompressNonLetterLines);
            Assert.True(editable.CompressEmptyOrWhitespaceLines);
            var margins = textEditor.TextArea.LeftMargins;
            Assert.DoesNotContain(margins, m => m is EditableGlyphMargin);
            ForceRender(window);
            CapturePng(window, "settings-workstream-codeeditor-applied");
        }
        finally
        {
            window.CloseWindow();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaFact]
    public async Task OutputReplFullOptions_PagesPersistAndApplyLive()
    {
        using var session = new Session();
        var dialog = new SettingsDialog(session.Vm);
        dialog.Show();
        ForceRender(dialog);
        try
        {
            foreach (var key in new[]
            {
                "output.scrollbars", "output.tabs", "output.advanced",
                "repl.scrollbars", "repl.tabs", "repl.advanced",
                "repl.visualbasic.scrollbars", "repl.visualbasic.tabs", "repl.visualbasic.advanced",
            })
                Assert.Contains(key, dialog.PageKeys);

            Assert.True(dialog.SelectCategoryByKey("output.tabs"));
            ForceRender(dialog);
            var outputTab = FindRowControl<NumericUpDown>(dialog, "Tab size (1–60)");
            Assert.NotNull(outputTab);
            outputTab!.Value = 8;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(8, dialog.WorkingSettings.OutputTabSize);
            FindCheckBox(dialog, "Convert tabs to spaces")!.IsChecked = true;
            Dispatcher.UIThread.RunJobs();
            Assert.True(dialog.WorkingSettings.OutputConvertTabsToSpaces);

            Assert.True(dialog.SelectCategoryByKey("output.scrollbars"));
            ForceRender(dialog);
            FindCheckBox(dialog, "Horizontal scroll bar")!.IsChecked = false;
            Dispatcher.UIThread.RunJobs();
            Assert.False(dialog.WorkingSettings.OutputHorizontalScrollBar);
            Assert.True(dialog.SelectCategoryByKey("output.advanced"));
            ForceRender(dialog);
            Assert.NotNull(FindCheckBox(dialog, "Show block structure"));
            FindCheckBox(dialog, "Show block structure")!.IsChecked = false;
            FindCheckBox(dialog, "Line separators")!.IsChecked = false;
            FindCheckBox(dialog, "Compress empty or whitespace lines")!.IsChecked = true;
            Dispatcher.UIThread.RunJobs();
            Assert.False(dialog.WorkingSettings.OutputShowBlockStructure);
            Assert.False(dialog.WorkingSettings.OutputLineSeparators);
            Assert.True(dialog.WorkingSettings.OutputCompressEmptyOrWhitespaceLines);

            Assert.True(dialog.SelectCategoryByKey("repl.visualbasic"));
            ForceRender(dialog);
            var vbWrap = FindCheckBox(dialog, "Word wrap");
            Assert.NotNull(vbWrap);
            vbWrap!.IsChecked = false;
            Dispatcher.UIThread.RunJobs();
            Assert.False(dialog.WorkingSettings.ReplVbWordWrap);
            FindCheckBox(dialog, "Use virtual space")!.IsChecked = true;
            Dispatcher.UIThread.RunJobs();
            Assert.True(dialog.WorkingSettings.ReplVbUseVirtualSpace);
            Assert.True(dialog.SelectCategoryByKey("repl.visualbasic.tabs"));
            ForceRender(dialog);
            FindRowControl<NumericUpDown>(dialog, "Indentation size (1–16)")!.Value = 2;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(2, dialog.WorkingSettings.ReplVbIndentationSize);
            FindCheckBox(dialog, "Convert tabs to spaces")!.IsChecked = true;
            Dispatcher.UIThread.RunJobs();
            Assert.True(dialog.WorkingSettings.ReplVbConvertTabsToSpaces);
            Assert.True(dialog.SelectCategoryByKey("repl.visualbasic.advanced"));
            ForceRender(dialog);
            FindCheckBox(dialog, "Show block structure")!.IsChecked = false;
            FindCheckBox(dialog, "Ctrl+mouse wheel zoom")!.IsChecked = false;
            FindCheckBox(dialog, "Show zoom control")!.IsChecked = false;
            Dispatcher.UIThread.RunJobs();
            Assert.False(dialog.WorkingSettings.ReplVbShowBlockStructure);
            Assert.False(dialog.WorkingSettings.ReplVbMouseWheelZoom);
            Assert.False(dialog.WorkingSettings.ReplVbShowZoomControl);
            Assert.True(dialog.SelectCategoryByKey("repl.advanced"));
            ForceRender(dialog);
            FindCheckBox(dialog, "Highlight references")!.IsChecked = false;
            Dispatcher.UIThread.RunJobs();
            Assert.False(dialog.WorkingSettings.ReplHighlightReferences);
            CapturePng(dialog, "settings-workstream-repl-advanced");
            Assert.True(dialog.SaveSettings());
        }
        finally
        {
            if (dialog.IsVisible) dialog.Close();
            Dispatcher.UIThread.RunJobs();
        }

        var settings = session.Vm.CreateSettingsSnapshot();
        settings.OutputTabSize = 8;
        settings.OutputConvertTabsToSpaces = true;
        settings.OutputHorizontalScrollBar = false;
        settings.OutputVerticalScrollBar = false;
        settings.OutputShowBlockStructure = false;
        settings.OutputLineSeparators = false;
        settings.OutputCompressEmptyOrWhitespaceLines = true;
        settings.OutputZoom = 120;
        settings.OutputMouseWheelZoom = true;
        settings.ReplUseVirtualSpace = true;
        settings.ReplHorizontalScrollBar = false;
        settings.ReplVerticalScrollBar = false;
        settings.ReplHighlightReferences = false;
        settings.ReplShowBlockStructure = false;
        settings.ReplBraceMatching = false;
        settings.ReplCompressNonLetterLines = true;
        settings.ReplLineSeparators = false;
        settings.ReplVbWordWrap = false;
        settings.ReplVbUseVirtualSpace = true;
        settings.ReplVbHorizontalScrollBar = false;
        settings.ReplVbVerticalScrollBar = false;
        settings.ReplVbIndentationSize = 2;
        settings.ReplVbConvertTabsToSpaces = true;
        settings.ReplVbHighlightReferences = false;
        settings.ReplVbBraceMatching = false;
        settings.ReplVbShowBlockStructure = false;
        settings.ReplVbMouseWheelZoom = false;
        settings.ReplVbShowZoomControl = false;
        settings.ReplVbZoom = 150;
        session.Vm.ApplySettings(settings);
        ForceRender(session.Window);

        session.Vm.Output.Add("\tindented", OutputLevel.Info);
        var entry = session.Vm.Output.Entries.Last();
        Assert.Equal("        indented", entry.DisplayMessage);
        Assert.False(entry.LineSeparators);
        Assert.False(entry.Compressed);
        Assert.Equal(8, session.Vm.Output.TabSize);
        Assert.Equal(Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled, session.Vm.Output.HorizontalScrollBarVisibility);
        Assert.Equal(Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled, session.Vm.Output.VerticalScrollBarVisibility);
        Assert.Equal(120, session.Vm.Output.Zoom);
        Assert.Equal(Math.Round(session.Vm.OutputFontSize * 1.2, 2), session.Vm.OutputEffectiveFontSize);
        session.Vm.Output.Add("", OutputLevel.Info);
        Assert.True(session.Vm.Output.Entries.Last().Compressed);

        var replPanel = session.Window.GetVisualDescendants().OfType<ReplPanelView>().First(p => p.Language == "C#");
        Assert.True(replPanel.Editor.UseVirtualSpace);
        Assert.False(replPanel.Editor.HorizontalScrollBar);
        Assert.False(replPanel.Editor.VerticalScrollBar);
        Assert.False(replPanel.Editor.HighlightReferences);
        Assert.False(replPanel.Editor.ShowBlockStructure);
        Assert.False(replPanel.Editor.BraceMatching);
        Assert.True(replPanel.Editor.CompressNonLetterLines);
        Assert.False(replPanel.Editor.LineSeparators);

        session.Vm.SetReplLanguage("VB");
        ForceRender(session.Window);
        replPanel = session.Window.GetVisualDescendants().OfType<ReplPanelView>().First(p => p.Language == "VB");
        Assert.False(replPanel.Editor.WordWrap);
        Assert.True(replPanel.Editor.UseVirtualSpace);
        Assert.False(replPanel.Editor.HorizontalScrollBar);
        Assert.False(replPanel.Editor.VerticalScrollBar);
        Assert.Equal(2, replPanel.Editor.IndentationSize);
        Assert.True(replPanel.Editor.ConvertTabsToSpaces);
        Assert.False(replPanel.Editor.HighlightReferences);
        Assert.False(replPanel.Editor.BraceMatching);
        Assert.False(replPanel.Editor.ShowBlockStructure);
        Assert.Equal(150, session.Vm.ReplZoom);
        Assert.Equal(Math.Round(session.Vm.ReplFontSize * 1.5, 2), session.Vm.ReplEffectiveFontSize);
        CapturePng(session.Window, "settings-workstream-output-repl-applied");
        await Task.CompletedTask;
    }

    [AvaloniaFact]
    public async Task VisualBasicCompilerPage_SettingsPersistAndExposeOptionsApi()
    {
        using var session = new Session();
        var defaults = session.Vm.CreateVisualBasicCompileOptions();
        Assert.Equal("TRACE", defaults.PreprocessorSymbols);
        Assert.True(defaults.Optimize);
        Assert.True(defaults.OptionExplicit);
        Assert.True(defaults.OptionInfer);
        Assert.False(defaults.OptionStrict);
        Assert.True(defaults.OptionCompareBinary);
        Assert.False(defaults.EmbedVBRuntime);

        var dialog = new SettingsDialog(session.Vm);
        dialog.Show();
        ForceRender(dialog);
        try
        {
            Assert.Contains("compiler.visualbasic", dialog.PageKeys);
            Assert.True(dialog.SelectCategoryByKey("compiler.visualbasic"));
            ForceRender(dialog);
            var page = FindNamed<ScrollViewer>(dialog, "PageCompilerVisualbasic") ?? dialog.GetVisualDescendants().OfType<ScrollViewer>().First(s => s.IsEffectivelyVisible && s.GetVisualDescendants().OfType<CheckBox>().Any(c => c.Content as string == "Option Explicit"));
            Assert.NotNull(FindCheckBox(dialog, "Option Explicit"));
            Assert.NotNull(FindCheckBox(dialog, "Option Infer"));
            Assert.NotNull(FindCheckBox(dialog, "Option Strict"));
            Assert.NotNull(FindCheckBox(dialog, "Option Compare Binary"));
            Assert.NotNull(FindCheckBox(dialog, "Embed Visual Basic runtime"));
            var symbols = page.GetVisualDescendants().OfType<TextBox>().First(t => t.Text == "TRACE");
            symbols.Text = "TRACE;VB_SYMBOL";
            FindCheckBox(dialog, "Option Strict")!.IsChecked = true;
            FindCheckBox(dialog, "Option Explicit")!.IsChecked = false;
            FindCheckBox(dialog, "Optimize (release builds)")!.IsChecked = false;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("TRACE;VB_SYMBOL", dialog.WorkingSettings.VisualBasicCompilerPreprocessorSymbols);
            Assert.True(dialog.WorkingSettings.VisualBasicCompilerOptionStrict);
            Assert.False(dialog.WorkingSettings.VisualBasicCompilerOptionExplicit);
            Assert.False(dialog.WorkingSettings.VisualBasicCompilerOptimize);
            CapturePng(dialog, "settings-workstream-vb-compiler");
            Assert.True(dialog.SaveSettings());
        }
        finally
        {
            if (dialog.IsVisible) dialog.Close();
            Dispatcher.UIThread.RunJobs();
        }

        var api = session.Vm.CreateVisualBasicCompileOptions();
        Assert.Equal("TRACE;VB_SYMBOL", api.PreprocessorSymbols);
        Assert.False(api.Optimize);
        Assert.False(api.OptionExplicit);
        Assert.True(api.OptionInfer);
        Assert.True(api.OptionStrict);
        Assert.True(api.OptionCompareBinary);
        Assert.False(api.EmbedVBRuntime);
        var persisted = new SettingsService(session.ProfileDirectory).Load();
        Assert.Equal("TRACE;VB_SYMBOL", persisted.VisualBasicCompilerPreprocessorSymbols);
        Assert.True(persisted.VisualBasicCompilerOptionStrict);
        Assert.False(persisted.VisualBasicCompilerOptionExplicit);
        Assert.False(persisted.VisualBasicCompilerOptimize);
        await Task.CompletedTask;
    }

    [AvaloniaFact]
    public void McpPage_CopyAllLogsButtonCopiesHostLogToClipboard()
    {
        using var session = new Session();
        session.Vm.AppendMcpLog("[00:00:00.000] first mcp line");
        session.Vm.AppendMcpLog("[00:00:00.001] second mcp line");
        string? copied = null;
        session.Vm.ClipboardWriter = text =>
        {
            copied = text;
            return Task.CompletedTask;
        };
        var dialog = new SettingsDialog(session.Vm);
        dialog.Show();
        ForceRender(dialog);
        try
        {
            Assert.True(dialog.SelectCategoryByKey("mcp.general"));
            ForceRender(dialog);
            var button = FindNamed<Button>(dialog, "McpCopyLogsButton");
            Assert.NotNull(button);
            Assert.Equal("Copy All Logs to Clipboard", button!.Content as string);
            Click(button);
            Dispatcher.UIThread.RunJobs();
            Assert.NotNull(copied);
            Assert.Contains("first mcp line", copied);
            Assert.Contains("second mcp line", copied);
            Assert.Equal(session.Vm.McpLogText, copied);
            CapturePng(dialog, "settings-workstream-mcp-copy-logs");
        }
        finally
        {
            if (dialog.IsVisible) dialog.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaFact]
    public void DisassemblerFullPages_UpdateSettingsPreviewAndPersistence()
    {
        using var session = new Session();
        var dialog = new SettingsDialog(session.Vm);
        dialog.Show();
        ForceRender(dialog);
        try
        {
            Assert.Contains("disassembler.masm", dialog.PageKeys);
            Assert.Contains("disassembler.nasm", dialog.PageKeys);
            Assert.Contains("disassembler.gas", dialog.PageKeys);
            Assert.True(dialog.SelectCategoryByKey("disassembler.general"));
            ForceRender(dialog);
            Assert.NotNull(FindCheckBox(dialog, "Open a new tab"));
            Assert.NotNull(FindCheckBox(dialog, "Show code"));
            FindCheckBox(dialog, "Show code")!.IsChecked = false;
            FindCheckBox(dialog, "Open a new tab")!.IsChecked = false;
            Dispatcher.UIThread.RunJobs();
            Assert.False(dialog.WorkingSettings.DisassemblerShowCode);
            Assert.False(dialog.WorkingSettings.DisassemblerOpenNewTab);
            CapturePng(dialog, "settings-workstream-disassembler-general");

            Assert.True(dialog.SelectCategoryByKey("disassembler.masm"));
            ForceRender(dialog);
            var masmPage = FindNamed<ScrollViewer>(dialog, "PageDisassemblerMasm")!;
            var upperMnemonic = FindCheckBox(dialog, "Upper-case mnemonics");
            Assert.NotNull(upperMnemonic);
            upperMnemonic!.IsChecked = true;
            var hexSuffix = FindRowControl<TextBox>(dialog, "Hex suffix");
            Assert.NotNull(hexSuffix);
            hexSuffix!.Text = "Xh";
            Dispatcher.UIThread.RunJobs();
            Assert.True(dialog.WorkingSettings.DisassemblerMasmSettings.UppercaseMnemonics);
            Assert.Equal("Xh", dialog.WorkingSettings.DisassemblerMasmSettings.HexSuffix);
            var preview = masmPage.GetVisualDescendants().OfType<SelectableTextBlock>().FirstOrDefault(t => (t.Text ?? "").Contains("MOV", StringComparison.Ordinal));
            Assert.NotNull(preview);
            CapturePng(dialog, "settings-workstream-disassembler-masm");

            Assert.True(dialog.SelectCategoryByKey("disassembler.gas"));
            ForceRender(dialog);
            var gasPage = FindNamed<ScrollViewer>(dialog, "PageDisassemblerGas")!;
            var naked = FindCheckBox(dialog, "GAS: naked registers");
            Assert.NotNull(naked);
            naked!.IsChecked = true;
            Dispatcher.UIThread.RunJobs();
            Assert.True(dialog.WorkingSettings.DisassemblerGasSettings.GasNakedRegisters);
            Assert.True(dialog.SelectCategoryByKey("disassembler.nasm"));
            ForceRender(dialog);
            var nasmPage = FindNamed<ScrollViewer>(dialog, "PageDisassemblerNasm")!;
            var numberBase = FindRowControl<ComboBox>(dialog, "Number base");
            Assert.NotNull(numberBase);
            numberBase!.SelectedIndex = 1;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(DisassemblyNumberBase.Decimal, dialog.WorkingSettings.DisassemblerNasmSettings.NumberBase);
            Assert.True(dialog.SaveSettings());
        }
        finally
        {
            if (dialog.IsVisible) dialog.Close();
            Dispatcher.UIThread.RunJobs();
        }
        var disassembler = session.Vm.BuildDisassemblerSettings();
        Assert.False(disassembler.ShowCode);
        Assert.False(disassembler.OpenNewTab);
        Assert.True(disassembler.Masm.UppercaseMnemonics);
        Assert.Equal("Xh", disassembler.Masm.HexSuffix);
        Assert.True(disassembler.Gas.GasNakedRegisters);
        Assert.Equal(DisassemblyNumberBase.Decimal, disassembler.Nasm.NumberBase);
        var persisted = new SettingsService(session.ProfileDirectory).Load();
        Assert.False(persisted.DisassemblerShowCode);
        Assert.False(persisted.DisassemblerOpenNewTab);
        Assert.True(persisted.DisassemblerMasmSettings.UppercaseMnemonics);
        Assert.Equal("Xh", persisted.DisassemblerMasmSettings.HexSuffix);
        Assert.True(persisted.DisassemblerGasSettings.GasNakedRegisters);
        Assert.Equal(DisassemblyNumberBase.Decimal, persisted.DisassemblerNasmSettings.NumberBase);
    }


    [AvaloniaFact]
    public async Task BackgroundImageService_SupportsProfilesFoldersThemeRandomIntervalAndTargetRendering()
    {
        using var session = new Session();
        var red = await CreateSolidPngAsync(Brushes.Red);
        var blue = await CreateSolidPngAsync(Brushes.Blue);
        var folder = Path.Combine(Path.GetTempPath(), "dnspy-bg-folder-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var folderRed = Path.Combine(folder, "a.png");
            var folderBlue = Path.Combine(folder, "b.png");
            File.Copy(red, folderRed);
            File.Copy(blue, folderBlue);

            var profile = new BackgroundImageProfileSettings
            {
                Id = BackgroundImageProfileSettings.DocumentViewerId,
                IsEnabled = true,
                IsRandom = false,
                Stretch = "None",
                ImagePlacement = "TopLeft",
                Opacity = 1.0,
                Interval = TimeSpan.FromMilliseconds(80),
            };
            profile.Images.AddRange(new[] { red, folder, "d|" + blue });
            var files = BackgroundImageService.ResolveProfileFiles(profile);
            Assert.Contains(red, files);
            Assert.Contains(folderRed, files);
            Assert.Contains(folderBlue, files);
            Assert.Contains(blue, files);

            ThemeManager.Apply(ThemeKind.Dark);
            Assert.Contains(blue, BackgroundImageService.ResolveProfileFiles(profile));
            ThemeManager.Apply(ThemeKind.Light);
            profile.Images.Clear();
            profile.Images.AddRange(new[] { "d|" + red, "l|" + blue });
            Assert.Equal(new[] { blue }, BackgroundImageService.ResolveProfileFiles(profile));
            ThemeManager.Apply(ThemeKind.Dark);
            Assert.Equal(new[] { red }, BackgroundImageService.ResolveProfileFiles(profile));

            var settings = new AppSettings();
            foreach (var p in settings.BackgroundImageProfiles)
                p.IsEnabled = false;
            var viewerProfile = settings.BackgroundImageProfiles.First(p => p.Id == BackgroundImageProfileSettings.DocumentViewerId);
            viewerProfile.IsEnabled = true;
            viewerProfile.Opacity = 1.0;
            viewerProfile.Stretch = "Fill";
            viewerProfile.ImagePlacement = "TopLeft";
            viewerProfile.Images.AddRange(new[] { red, blue });
            viewerProfile.Interval = TimeSpan.FromMilliseconds(80);
            var editorProfile = settings.BackgroundImageProfiles.First(p => p.Id == BackgroundImageProfileSettings.CodeEditorId);
            editorProfile.IsEnabled = true;
            editorProfile.Opacity = 1.0;
            editorProfile.Stretch = "Fill";
            editorProfile.ImagePlacement = "TopLeft";
            editorProfile.Images.Add(blue);
            var loggerProfile = settings.BackgroundImageProfiles.First(p => p.Id == BackgroundImageProfileSettings.LoggerId);
            loggerProfile.IsEnabled = true;
            loggerProfile.Opacity = 1.0;
            loggerProfile.Stretch = "Fill";
            loggerProfile.ImagePlacement = "TopLeft";
            loggerProfile.Images.Add(red);
            var replProfile = settings.BackgroundImageProfiles.First(p => p.Id == BackgroundImageProfileSettings.ReplId);
            replProfile.IsEnabled = true;
            replProfile.Opacity = 1.0;
            replProfile.Stretch = "Fill";
            replProfile.ImagePlacement = "TopLeft";
            replProfile.Images.Add(blue);
            var hexProfile = settings.BackgroundImageProfiles.First(p => p.Id == BackgroundImageProfileSettings.HexEditorId);
            hexProfile.IsEnabled = true;
            hexProfile.Opacity = 1.0;
            hexProfile.Stretch = "Fill";
            hexProfile.ImagePlacement = "TopLeft";
            hexProfile.Images.Add(red);

            int changed = 0;
            EventHandler onChanged = (_, _) => changed++;
            BackgroundImageService.Changed += onChanged;
            try
            {
                // Keep the interval long for the deterministic initial-path assertions; the
                // rotation section below shortens it explicitly.
                viewerProfile.Interval = TimeSpan.FromHours(1);
                BackgroundImageService.Configure(settings);
                Assert.True(changed > 0);
                Assert.True(BackgroundImageService.HasLoadedImage(BackgroundImageTarget.DocumentViewer));
                Assert.Equal(red, BackgroundImageService.CurrentImagePath(BackgroundImageTarget.DocumentViewer));
                Assert.Equal(blue, BackgroundImageService.CurrentImagePath(BackgroundImageTarget.CodeEditor));
                Assert.Equal(red, BackgroundImageService.CurrentImagePath(BackgroundImageTarget.Logger));
                Assert.Equal(blue, BackgroundImageService.CurrentImagePath(BackgroundImageTarget.Repl));
                Assert.Equal(red, BackgroundImageService.CurrentImagePath(BackgroundImageTarget.HexEditor));
                var preview = BackgroundImageService.TryLoadPreviewImage(viewerProfile, out var resolvedPath, out var error);
                Assert.NotNull(preview);
                Assert.Null(error);
                Assert.Equal(red, resolvedPath);

                // Sequential interval rotation swaps the current image. Reconfigure to reset the
                // index to red and start the short timer.
                viewerProfile.Interval = TimeSpan.FromMilliseconds(80);
                BackgroundImageService.Configure(settings);
                var deadline = Environment.TickCount64 + 3000;
                while (Environment.TickCount64 < deadline &&
                       string.Equals(BackgroundImageService.CurrentImagePath(BackgroundImageTarget.DocumentViewer), red, StringComparison.Ordinal))
                {
                    await Task.Delay(20);
                    Dispatcher.UIThread.RunJobs();
                }
                Assert.Equal(blue, BackgroundImageService.CurrentImagePath(BackgroundImageTarget.DocumentViewer));
                // Stop rotating before the rendering assertions below expect the first image.
                viewerProfile.Interval = TimeSpan.FromHours(1);
            }
            finally
            {
                BackgroundImageService.Changed -= onChanged;
            }

            // Render real controls with each target profile and compare against a no-background baseline.
            var assembly = await session.LoadSampleAsync();
            var typeNode = assembly.FindTypeNode("DnSpy.SampleLibrary.TaskBoard")!;
            session.Vm.ApplySettings(new AppSettings { BackgroundImageProfiles = BackgroundImageProfileSettings.CreateDefaultProfiles() });
            var doc = await session.Vm.OpenEntityAsync(assembly, typeNode, DecompilerLanguage.CSharp);
            Assert.NotNull(doc);
            ForceRender(session.Window);
            var baseline = CapturePng(session.Window, "settings-workstream-bg-baseline");
            session.Vm.ApplySettings(settings);
            ForceRender(session.Window);
            Assert.True(BackgroundImageService.HasLoadedImage(BackgroundImageTarget.DocumentViewer));
            Assert.Equal(red, BackgroundImageService.CurrentImagePath(BackgroundImageTarget.DocumentViewer));
            Assert.Contains(red, session.Vm.Settings.BackgroundImageProfiles.First(p => p.Id == BackgroundImageProfileSettings.DocumentViewerId).Images);
            var withViewerBg = CapturePng(session.Window, "settings-workstream-bg-viewer");
            Assert.False(baseline.SequenceEqual(withViewerBg));

            var editWindow = new EditCodeWindow(session.Vm, assembly, typeNode.Token);
            editWindow.Show(session.Window);
            var editDeadline = Environment.TickCount64 + 10000;
            while (editWindow.ViewModel.IsLoading && Environment.TickCount64 < editDeadline)
            {
                await Task.Delay(10);
                Dispatcher.UIThread.RunJobs();
            }
            ForceRender(editWindow);
            var editorBg = CapturePng(editWindow, "settings-workstream-bg-editor");
            Assert.True(editorBg.Length > 5000);
            editWindow.CloseWindow();
            Dispatcher.UIThread.RunJobs();

            // Output + REPL are hosted in the main window bottom dock.
            session.Vm.ShowOutputDockCommand.Execute(null);
            ForceRender(session.Window);
            var outputBg = CapturePng(session.Window, "settings-workstream-bg-output");
            Assert.True(outputBg.Length > 5000);
            session.Vm.ShowBottomDock(BottomDockTab.Scripting);
            ForceRender(session.Window);
            var replBg = CapturePng(session.Window, "settings-workstream-bg-repl");
            Assert.True(replBg.Length > 5000);

            BackgroundImageService.Configure(new AppSettings { BackgroundImageProfiles = BackgroundImageProfileSettings.CreateDefaultProfiles() });
            var hex = new HexView { Width = 640, Height = 420 };
            hex.Document = HexDocument.FromBytes(Enumerable.Range(0, 256).Select(i => (byte)i).ToArray(), "bg.bin");
            var hexWindow = new Window { Width = 640, Height = 420, Content = hex };
            hexWindow.Show();
            ForceRender(hexWindow);
            var hexBaseline = CapturePng(hexWindow, "settings-workstream-bg-hex-baseline");
            settings.BackgroundImageApplyToHexEditor = true;
            BackgroundImageService.Configure(settings);
            ForceRender(hexWindow);
            var hexBg = CapturePng(hexWindow, "settings-workstream-bg-hex");
            Assert.False(hexBaseline.SequenceEqual(hexBg));
            hexWindow.Close();
            Dispatcher.UIThread.RunJobs();
        }
        finally
        {
            try { if (Directory.Exists(folder)) Directory.Delete(folder, true); } catch { }
            foreach (var p in new[] { red, blue })
            {
                try { if (File.Exists(p)) File.Delete(p); } catch { }
            }
        }
    }

    [AvaloniaFact]
    public void BackgroundImagePage_EditsProfilesResetAndPreview()
    {
        using var session = new Session();
        var dialog = new SettingsDialog(session.Vm);
        dialog.Show();
        ForceRender(dialog);
        try
        {
            Assert.True(dialog.SelectCategoryByKey("backgroundimage.general"));
            ForceRender(dialog);
            var combo = FindNamed<ComboBox>(dialog, "BackgroundProfileCombo");
            if (combo is null)
            {
                // The profile combo is the visible ComboBox with six profile labels.
                combo = dialog.GetVisualDescendants().OfType<ComboBox>().First(c => c.ItemCount == 6);
            }
            Assert.Equal(6, combo.ItemCount);
            var names = combo.Items.OfType<string>().ToList();
            Assert.Contains("Text Viewer (Document Viewer)", names);
            Assert.Contains("REPL", names);
            Assert.Contains("Code Editor", names);
            Assert.Contains("Output Window (Logger)", names);
            Assert.Contains("Hex Editor", names);
            Assert.Contains("Default", names);
            combo.SelectedIndex = 2; // Code Editor
            ForceRender(dialog);
            Assert.Equal("CodeEditor", dialog.WorkingSettings.BackgroundImageProfiles[2].Id);
            Assert.NotNull(FindCheckBox(dialog, "Enable this background"));
            FindCheckBox(dialog, "Random image order")!.IsChecked = true;
            Dispatcher.UIThread.RunJobs();
            var codeEditor = dialog.WorkingSettings.BackgroundImageProfiles.First(p => p.Id == BackgroundImageProfileSettings.CodeEditorId);
            Assert.True(codeEditor.IsRandom);
            var imageBox = dialog.GetVisualDescendants().OfType<TextBox>()
                .First(t => (t.PlaceholderText ?? "").Contains("One image file or folder per line", StringComparison.Ordinal));
            imageBox.Text = "/tmp/bg-one.png" + Environment.NewLine + "/tmp/bg-folder";
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(new[] { "/tmp/bg-one.png", "/tmp/bg-folder" }, codeEditor.Images);
            var preview = dialog.GetVisualDescendants().OfType<BackgroundImagePreviewControl>().First();
            Assert.NotNull(preview);
            var reset = dialog.GetVisualDescendants().OfType<Button>().First(b => string.Equals(b.Content as string, "Reset", StringComparison.Ordinal));
            Click(reset);
            ForceRender(dialog);
            codeEditor = dialog.WorkingSettings.BackgroundImageProfiles.First(p => p.Id == BackgroundImageProfileSettings.CodeEditorId);
            Assert.False(codeEditor.IsRandom);
            Assert.Equal(new[] { "/tmp/bg-one.png", "/tmp/bg-folder" }, codeEditor.Images);
            Assert.Equal("BottomRight", codeEditor.ImagePlacement);
            Assert.Equal(0.35, codeEditor.Opacity);
            Assert.Equal(100, codeEditor.Zoom);
            CapturePng(dialog, "settings-workstream-background-page");
        }
        finally
        {
            if (dialog.IsVisible) dialog.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [Fact]
    public void EnvironmentUseMemoryMappedIO_PersistsAndHonorsWorkspaceAndHexLoaders()
    {
        var dir = Path.Combine(Path.GetTempPath(), "dnspy-next-settings-mmap-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var settingsPath = Path.Combine(dir, "settings.json");
            var service = new SettingsService(dir, settingsPath);
            service.Load();
            service.Current.UseMemoryMappedIO = true;
            service.Save();
            Assert.True(new SettingsService(dir, settingsPath).Load().UseMemoryMappedIO);

            using var mapped = HexDocument.FromFile(SampleAssemblyPath, useMemoryMappedIO: true);
            using var inMemory = HexDocument.FromFile(SampleAssemblyPath, useMemoryMappedIO: false);
            Assert.True(mapped.IsMemoryMapped);
            Assert.False(inMemory.IsMemoryMapped);
            Assert.Equal(mapped.Bytes.Length, inMemory.Bytes.Length);
            Assert.Equal(mapped.Bytes.Take(64).ToArray(), inMemory.Bytes.Take(64).ToArray());

            var workspace = new AssemblyWorkspace();
            try
            {
                var loadOptions = new AssemblyLoadOptions { UseMemoryMappedIO = false, LoadSymbols = false };
                var loaded = workspace.LoadAssembly(SampleAssemblyPath, loadOptions);
                Assert.False(loaded.LoadedWithMemoryMappedIO);
                var mappedWorkspace = new AssemblyWorkspace();
                try
                {
                    var mappedLoaded = mappedWorkspace.LoadAssembly(SampleAssemblyPath, new AssemblyLoadOptions { UseMemoryMappedIO = true, LoadSymbols = false });
                    Assert.True(mappedLoaded.LoadedWithMemoryMappedIO);
                }
                finally
                {
                    mappedWorkspace.Dispose();
                }
            }
            finally
            {
                workspace.Dispose();
            }
        }
        finally
        {
            try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { }
        }
    }

}
