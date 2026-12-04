using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Styling;
using Avalonia.Threading;
using No.Appearance;
using No.AppUpdates;
using No.AppUpdates.Tests;
using Xunit;
using static NoZip.App.Tests.UiDriver;

namespace NoZip.App.Tests;

public sealed class GlassLayoutTests
{
    [AvaloniaTheory]
    [InlineData(480, false)]
    [InlineData(480, true)]
    [InlineData(900, false)]
    [InlineData(900, true)]
    public void GlassStylesKeepTheBrandAndToolbarAligned(int width, bool liquid)
    {
        var window = new MainWindow(new TestArchiveService()) { Width = width, Height = 600 };
        try
        {
            window.Backdrop.Style = liquid ? GlassStyle.Liquid : GlassStyle.Frosted;
            window.Show();
            Dispatcher.UIThread.RunJobs();
            var logo = Control<Image>(window, "BrandIcon").TranslatePoint(default, window);
            var open = Control<Button>(window, "OpenButton").TranslatePoint(default, window);
            Assert.NotNull(logo);
            Assert.NotNull(open);
            Assert.InRange(logo.Value.X - open.Value.X, -0.5, 0.5);
        }
        finally
        {
            window.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaTheory]
    [InlineData(480, 380, false, false)]
    [InlineData(480, 380, true, false)]
    [InlineData(900, 600, true, true)]
    public void GlassStylesKeepUpdatesAndExpandedSettingsInsideTheWindow(
        int width, int height, bool liquid, bool dark)
    {
        var directory = Directory.CreateTempSubdirectory("NoZip-glass-layout-");
        var settings = new BackdropSettingsFile(Path.Combine(directory.FullName, "settings.json"));
        var updates = new UpdatesWindowTests.FakeUpdates(new UpdateSnapshot
        {
            Phase = UpdatePhase.Current, CurrentVersion = "0.2.0", CanCheck = true
        });
        var window = new MainWindow(new TestArchiveService(), backdropSettings: settings, updates: updates)
        {
            Width = width, Height = height, RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light
        };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            Click(window, "SettingsButton");
            if (liquid)
                Click(window, "GlassLiquidChoice");
            Click(window, "AdvancedButton");
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(liquid, window.Classes.Contains(WindowBackdrop.LiquidClass));
            Assert.Equal(liquid ? GlassStyle.Liquid : null, settings.LoadStyle());
            Assert.False(window.Backdrop.IsActive); // This renderer has no system backdrop.
            var surface = TopLevel.GetTopLevel(Control<RadioButton>(window, "GlassLiquidChoice"));
            Assert.NotNull(surface);
            foreach (var name in new[]
                     { "GlassFrostedChoice", "GlassLiquidChoice", "GlassStrengthSlider", "UpdatesButton",
                         "AdvancedButton", "IconSimpleChoice", "IconDotChoice", "IconPixelChoice" })
            {
                var control = Control<Control>(window, name);
                Assert.True(control.IsEffectivelyVisible, name);
                var position = control.TranslatePoint(default, surface);
                Assert.NotNull(position);
                Assert.True(new Rect(surface.ClientSize).Inflate(0.5).Contains(
                    new Rect(position.Value, control.Bounds.Size)), $"{name} leaves the settings surface.");
            }
            Capture(surface, $"settings-{(liquid ? "liquid" : "frosted")}-{width}-{height}");
            Assert.IsType<Flyout>(Control<Button>(window, "SettingsButton").Flyout).Hide();
            Capture(window, $"panes-{(liquid ? "liquid" : "frosted")}-{width}-{height}");
        }
        finally
        {
            window.Close();
            Dispatcher.UIThread.RunJobs();
            directory.Delete(recursive: true);
        }
    }
}
