using Avalonia;
using Avalonia.Headless;
using Clear.Appearance;
using Xunit;

[assembly: AvaloniaTestApplication(typeof(ClearArchive.App.Tests.TestAppBuilder))]
[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace ClearArchive.App.Tests;

public static class TestAppBuilder
{
    public static AppBuilder BuildAvaloniaApp()
    {
        WindowCorners.ForceAppFrame = Environment.GetEnvironmentVariable("CLEAR_TEST_APP_FRAME") == "1";
        return AppBuilder.Configure<App>()
            .UseSkia()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
    }
}
