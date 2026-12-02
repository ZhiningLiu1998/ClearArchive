using Avalonia;
using Avalonia.Headless;
using Larry.Appearance;
using Xunit;

[assembly: AvaloniaTestApplication(typeof(LarryZip.App.Tests.TestAppBuilder))]
[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace LarryZip.App.Tests;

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
