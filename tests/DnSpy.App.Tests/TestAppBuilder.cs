using Avalonia;
using Avalonia.Headless;
using DnSpy.App.Tests;

[assembly: AvaloniaTestApplication(typeof(TestAppBuilder))]

namespace DnSpy.App.Tests;

public static class TestAppBuilder
{
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions
            {
                UseHeadlessDrawing = false,
                ShouldRenderOnUIThread = true,
            })
            .UseSkia()
            .WithInterFont();
}
