using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using DnSpy.App.Controls;
using DnSpy.App.Services;
using DnSpy.App.ViewModels;
using DnSpy.Core;
using Xunit;

namespace DnSpy.App.Tests;

public sealed class HexUiWiringTests
{
    private static string SampleAssemblyPath => typeof(DnSpy.SampleLibrary.TaskBoard).Assembly.Location;

    private static string WritePng(string dir, string name, string base64)
    {
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, name);
        File.WriteAllBytes(path, Convert.FromBase64String(base64));
        return path;
    }

    private const string RedPng = "iVBORw0KGgoAAAANSUhEUgAAABAAAAAQCAIAAACQkWg2AAAAIUlEQVR4nGP8z0AaYCJRPcOoBmIAE1GqkMCoBmIAyaEEAEAuAR9UPEsJAAAAAElFTkSuQmCC";
    private const string BluePng = "iVBORw0KGgoAAAANSUhEUgAAABAAAAAQCAIAAACQkWg2AAAAI0lEQVR4nGNkYPjPQApgIkk1w6gG4gATkergYFQDMYDkUAIAPjABH26QQDYAAAAASUVORK5CYII=";

    [AvaloniaFact]
    public void BackgroundImage_HexProfileHonorsFlatGatesAndConfigureHexDoesNotOverwriteProfile()
    {
        string dir = Path.Combine(Path.GetTempPath(), "dnspy-hex-bg-" + Guid.NewGuid().ToString("N"));
        try
        {
            var red = WritePng(dir, "red.png", RedPng);
            var blue = WritePng(dir, "blue.png", BluePng);
            BackgroundImageService.Reset();
            ThemeManager.Apply(ThemeKind.Dark);

            var settings = new AppSettings();
            foreach (var p in settings.BackgroundImageProfiles)
                p.IsEnabled = false;
            var hexProfile = settings.BackgroundImageProfiles.First(p => p.Id == BackgroundImageProfileSettings.HexEditorId);
            hexProfile.IsEnabled = true;
            hexProfile.Images.Add(red);
            settings.BackgroundImageApplyToHexEditor = false;
            settings.BackgroundImageApplyToHexViewer = true;
            BackgroundImageService.Configure(settings);
            Assert.True(BackgroundImageService.HasLoadedImage(BackgroundImageTarget.HexEditor));
            Assert.Equal(red, BackgroundImageService.CurrentImagePath(BackgroundImageTarget.HexEditor));
            Assert.False(BackgroundImageService.IsEnabledFor(BackgroundImageTarget.HexEditor, debuggerMemory: false));
            Assert.True(BackgroundImageService.IsEnabledFor(BackgroundImageTarget.HexEditor, debuggerMemory: true));

            // The other flat gate controls only the Debugger Memory hex views.
            settings.BackgroundImageApplyToHexEditor = true;
            settings.BackgroundImageApplyToHexViewer = false;
            BackgroundImageService.Configure(settings);
            Assert.True(BackgroundImageService.IsEnabledFor(BackgroundImageTarget.HexEditor, debuggerMemory: false));
            Assert.False(BackgroundImageService.IsEnabledFor(BackgroundImageTarget.HexEditor, debuggerMemory: true));

            // Legacy flat ConfigureHex must not replace a configured Hex Editor profile.
            BackgroundImageService.ConfigureHex(true, blue, 0.9, "Fill");
            Assert.Equal(red, BackgroundImageService.CurrentImagePath(BackgroundImageTarget.HexEditor));

            // The profile's own IsEnabled still disables both surfaces.
            hexProfile.IsEnabled = false;
            BackgroundImageService.Configure(settings);
            Assert.False(BackgroundImageService.IsEnabledFor(BackgroundImageTarget.HexEditor, debuggerMemory: false));
            Assert.False(BackgroundImageService.IsEnabledFor(BackgroundImageTarget.HexEditor, debuggerMemory: true));
        }
        finally
        {
            BackgroundImageService.Reset();
            try { if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    [AvaloniaFact]
    public async Task OpenHexAsync_UsesMemoryMappedIOForFileBackedAssemblyAndFallsBackForInMemoryEdits()
    {
        string profile = Path.Combine(Path.GetTempPath(), "dnspy-hex-mmap-" + Guid.NewGuid().ToString("N"));
        try
        {
            var settings = new SettingsService(profile);
            settings.Load();
            var vm = new MainWindowViewModel(settings, new HeadlessDialogService(), suppressStartupRestore: true);
            Assert.True(await vm.OpenAssemblyAsync(SampleAssemblyPath, showErrors: false));
            var assembly = vm.Workspace.Assemblies.Single();
            try
            {
                settings.Current.UseMemoryMappedIO = true;
                var mapped = await vm.OpenHexAsync(assembly);
                Assert.NotNull(mapped);
                Assert.NotNull(mapped!.HexDocument);
                Assert.True(mapped.HexDocument!.IsMemoryMapped);
                // Opening with a specific offset still uses the mapping path.
                var mappedOffset = await vm.OpenHexAsync(assembly, forceNewTab: true, offset: 0x10);
                Assert.NotNull(mappedOffset);
                Assert.True(mappedOffset!.HexDocument!.IsMemoryMapped);
                Assert.Equal(0x10, mappedOffset.PendingHexOffset);

                settings.Current.UseMemoryMappedIO = false;
                var inMemory = await vm.OpenHexAsync(assembly, forceNewTab: true);
                Assert.NotNull(inMemory);
                Assert.False(inMemory!.HexDocument!.IsMemoryMapped);

                // In-memory edits always use the serialized module bytes, not the stale disk map.
                settings.Current.UseMemoryMappedIO = true;
                var bytes = assembly.GetInMemoryModuleBytes();
                assembly.ReplaceEditedModule(File.ReadAllBytes(SampleAssemblyPath));
                var edited = await vm.OpenHexAsync(assembly, forceNewTab: true);
                Assert.NotNull(edited);
                Assert.NotNull(edited!.HexDocument);
                Assert.False(edited.HexDocument!.IsMemoryMapped);
                _ = bytes;
            }
            finally
            {
                try { vm.Workspace.Dispose(); } catch { }
            }
        }
        finally
        {
            try { if (Directory.Exists(profile)) Directory.Delete(profile, recursive: true); } catch { }
        }
    }
}
