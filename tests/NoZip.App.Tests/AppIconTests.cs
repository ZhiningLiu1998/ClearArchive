using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Styling;
using Avalonia.Threading;
using No.Appearance;
using Xunit;
using static NoZip.App.Tests.UiDriver;

namespace NoZip.App.Tests;

public sealed class AppIconTests
{
    private static readonly AppIconAssets Assets = new("NoZip", "nozip");

    [AvaloniaFact]
    public void EachIconLoadsForTheWindowAndAtItsLargestFrameForImages()
    {
        var bitmaps = new HashSet<object>();
        foreach (var style in AppIconStyles.All)
        {
            Assert.NotNull(Assets.GetWindowIcon(style));
            var bitmap = Assets.GetBitmap(style);
            Assert.Equal(new PixelSize(256, 256), bitmap.PixelSize);
            Assert.True(bitmaps.Add(bitmap));
            Assert.Same(bitmap, Assets.GetBitmap(style));
        }
    }

    [AvaloniaFact]
    public void ChoosingAnIconShowsItAtOnceAndKeepsItAfterARestart()
    {
        using var folder = new SettingsFolder();
        var window = Open(new AppSettingsFile(folder.Path));
        try
        {
            AssertShows(window, AppIconStyle.Simple);

            ShowIconChoices(window);
            foreach (var (name, control) in new[] { ("Simple", "IconSimpleChoice"), ("Dot", "IconDotChoice"), ("Pixel", "IconPixelChoice") })
            {
                var choice = Control<RadioButton>(window, control);
                Assert.Equal(name, AutomationProperties.GetName(choice));
                Assert.Equal(name, ToolTip.GetTip(choice) as string);
            }
            Click(window, "IconDotChoice");
            Dispatcher.UIThread.RunJobs();

            AssertShows(window, AppIconStyle.Dot);
            Assert.False(Control<TextBlock>(window, "IconSaveError").IsVisible);
            Assert.Equal(AppIconStyle.Dot, new AppIconSettingsFile(new AppSettingsFile(folder.Path)).Load());
            var surface = TopLevel.GetTopLevel(Control<StackPanel>(window, "IconChoices"));
            Assert.NotNull(surface);
            Capture(surface, "settings-icon");
            SetTheme(window, dark: true);
            Capture(surface, "settings-icon-dark");
        }
        finally
        {
            Close(window);
        }

        var restarted = Open(new AppSettingsFile(folder.Path));
        try
        {
            AssertShows(restarted, AppIconStyle.Dot);
            Capture(restarted, "brand-dot");
        }
        finally
        {
            Close(restarted);
        }
    }

    [AvaloniaFact]
    public void SavingFrostedGlassKeepsTheIconAndTheIconKeepsFrostedGlass()
    {
        using var folder = new SettingsFolder();
        var window = Open(new AppSettingsFile(folder.Path));
        try
        {
            ShowIconChoices(window);
            Click(window, "IconPixelChoice");
            // The headless platform reports no blur level, so the frost counts as unsupported and its switch is
            // hidden here; the choice is set the way the switch sets it.
            window.Backdrop.Preferred = false;
            Dispatcher.UIThread.RunJobs();

            var file = new AppSettingsFile(folder.Path);
            Assert.False(new BackdropSettingsFile(file).Load());
            Assert.Equal(AppIconStyle.Pixel, new AppIconSettingsFile(file).Load());

            Click(window, "IconDotChoice");
            Dispatcher.UIThread.RunJobs();
            Assert.False(new BackdropSettingsFile(file).Load());
            Assert.Equal(AppIconStyle.Dot, new AppIconSettingsFile(file).Load());
        }
        finally
        {
            Close(window);
        }

        var restarted = Open(new AppSettingsFile(folder.Path));
        try
        {
            AssertShows(restarted, AppIconStyle.Dot);
            Assert.False(restarted.Backdrop.Preferred);
        }
        finally
        {
            Close(restarted);
        }
    }

    [AvaloniaFact]
    public void AnUnknownSavedIconStartsAsSimpleAndTheFileIsNotRewritten()
    {
        using var folder = new SettingsFolder();
        const string contents = "{\"frostedGlass\":false,\"iconStyle\":\"neon\"}";
        File.WriteAllText(folder.Path, contents);
        var window = Open(new AppSettingsFile(folder.Path));
        try
        {
            AssertShows(window, AppIconStyle.Simple);
            Assert.False(window.Backdrop.Preferred);
            Assert.Equal(contents, File.ReadAllText(folder.Path));
        }
        finally
        {
            Close(window);
        }
    }

    [AvaloniaFact]
    public void AFailedSaveKeepsThePreviousIconAndSaysSoUntilASaveSucceeds()
    {
        var settings = new ScriptedIconSettings { Succeeds = false };
        var window = new MainWindow(new TestArchiveService(), backdropPolicy: new AvailablePolicy(), iconSettings: settings);
        try
        {
            window.Show();
            ShowIconChoices(window);
            Click(window, "IconDotChoice");
            Dispatcher.UIThread.RunJobs();

            Assert.Equal(new[] { AppIconStyle.Dot }, settings.Saves);
            AssertShows(window, AppIconStyle.Simple);
            Assert.False(Control<RadioButton>(window, "IconDotChoice").IsChecked);
            var error = Control<TextBlock>(window, "IconSaveError");
            Assert.True(error.IsEffectivelyVisible);
            Assert.Contains("critical", error.Classes);
            Assert.False(string.IsNullOrWhiteSpace(error.Text));

            // The line stays when Settings opens again, until a save succeeds.
            Press(window, PhysicalKey.Escape);
            Dispatcher.UIThread.RunJobs();
            ShowIconChoices(window);
            Assert.True(error.IsEffectivelyVisible);
            settings.Succeeds = true;
            Click(window, "IconDotChoice");
            Dispatcher.UIThread.RunJobs();

            AssertShows(window, AppIconStyle.Dot);
            Assert.False(error.IsVisible);
        }
        finally
        {
            Close(window);
        }
    }

    [AvaloniaFact]
    public void AdvancedStartsCollapsedEachTimeSettingsOpens()
    {
        var window = new MainWindow(new TestArchiveService(), backdropPolicy: new AvailablePolicy());
        try
        {
            window.Show();
            var advanced = Control<ToggleButton>(window, "AdvancedButton");
            var rows = Control<StackPanel>(window, "AdvancedRows");
            Click(window, "SettingsButton");
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("Advanced", AutomationProperties.GetName(advanced));
            Assert.False(rows.IsVisible);

            Click(window, advanced);
            Dispatcher.UIThread.RunJobs();
            Assert.True(rows.IsEffectivelyVisible);
            Press(window, PhysicalKey.Escape);
            Dispatcher.UIThread.RunJobs();
            Assert.True(Control<Button>(window, "SettingsButton").IsFocused);

            Click(window, "SettingsButton");
            Dispatcher.UIThread.RunJobs();
            Assert.NotEqual(true, advanced.IsChecked);
            Assert.False(rows.IsVisible);
        }
        finally
        {
            Close(window);
        }
    }

    [AvaloniaFact]
    public void TheSwatchesFormOneRadioGroupForTheKeyboard()
    {
        var window = new MainWindow(new TestArchiveService(), backdropPolicy: new AvailablePolicy());
        try
        {
            window.Show();
            ShowIconChoices(window);
            var simple = Control<RadioButton>(window, "IconSimpleChoice");
            var dot = Control<RadioButton>(window, "IconDotChoice");
            var pixel = Control<RadioButton>(window, "IconPixelChoice");

            // Tab from Advanced enters the group at the chosen swatch.
            Assert.True(Control<ToggleButton>(window, "AdvancedButton").Focus(NavigationMethod.Tab));
            Press(window, PhysicalKey.Tab);
            Dispatcher.UIThread.RunJobs();
            Assert.True(simple.IsFocused);

            // The arrow keys move to the next swatch, around the ends, and choose it at once.
            Press(window, PhysicalKey.ArrowRight);
            Assert.True(dot.IsFocused && dot.IsChecked == true);
            Assert.Equal(AppIconStyle.Dot, window.IconStyle);
            Press(window, PhysicalKey.ArrowDown);
            Assert.True(pixel.IsFocused && pixel.IsChecked == true);
            Press(window, PhysicalKey.ArrowRight);
            Assert.True(simple.IsFocused && simple.IsChecked == true);
            Press(window, PhysicalKey.ArrowLeft);
            Assert.True(pixel.IsFocused && pixel.IsChecked == true);
            AssertShows(window, AppIconStyle.Pixel);

            // Space and Enter choose the focused swatch.
            Assert.True(dot.Focus(NavigationMethod.Tab));
            Press(window, PhysicalKey.Space);
            Dispatcher.UIThread.RunJobs();
            AssertShows(window, AppIconStyle.Dot);
            Assert.True(simple.Focus(NavigationMethod.Tab));
            Press(window, PhysicalKey.Enter);
            Dispatcher.UIThread.RunJobs();
            AssertShows(window, AppIconStyle.Simple);
        }
        finally
        {
            Close(window);
        }
    }

    private static MainWindow Open(AppSettingsFile file)
    {
        var window = new MainWindow(new TestArchiveService(), new BackdropSettingsFile(file), new AvailablePolicy(),
            new AppIconSettingsFile(file));
        window.Show();
        Dispatcher.UIThread.RunJobs();
        return window;
    }

    private static void SetTheme(Window window, bool dark)
    {
        var theme = dark ? ThemeVariant.Dark : ThemeVariant.Light;
        window.RequestedThemeVariant = theme;
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(theme, window.ActualThemeVariant);
    }

    private static void Close(Window window)
    {
        window.Close();
        Dispatcher.UIThread.RunJobs();
    }

    private static void ShowIconChoices(Window window)
    {
        var settings = Control<Button>(window, "SettingsButton");
        if (settings.Flyout?.IsOpen != true)
            Click(window, settings);
        Dispatcher.UIThread.RunJobs();
        var advanced = Control<ToggleButton>(window, "AdvancedButton");
        if (advanced.IsChecked != true)
            Click(window, advanced);
        Dispatcher.UIThread.RunJobs();
        Assert.True(Control<StackPanel>(window, "IconChoices").IsEffectivelyVisible);
    }

    // The brand row, the window (and so the taskbar) and the chosen swatch all show the style.
    private static void AssertShows(MainWindow window, AppIconStyle style)
    {
        Assert.Equal(style, window.IconStyle);
        Assert.Same(Assets.GetWindowIcon(style), window.Icon);
        Assert.Same(Assets.GetBitmap(style), Control<Image>(window, "BrandIcon").Source);
        var name = style switch
        {
            AppIconStyle.Dot => "IconDotChoice",
            AppIconStyle.Pixel => "IconPixelChoice",
            _ => "IconSimpleChoice"
        };
        Assert.True(Control<RadioButton>(window, name).IsChecked);
        Assert.Same(Assets.GetBitmap(style), Assert.IsType<Image>(Control<RadioButton>(window, name).Content).Source);
    }

    private sealed class AvailablePolicy : IBackdropPolicy
    {
        public BackdropAvailability Read(TopLevel topLevel) => BackdropAvailability.Available;
    }

    private sealed class ScriptedIconSettings : IAppIconSettings
    {
        public bool Succeeds { get; set; } = true;
        public List<AppIconStyle> Saves { get; } = [];
        public AppIconStyle Load() => AppIconStyle.Simple;

        public bool Save(AppIconStyle style)
        {
            Saves.Add(style);
            return Succeeds;
        }
    }

    private sealed class SettingsFolder : IDisposable
    {
        private readonly string _directory = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(), "NoZip.AppIconTests", Guid.NewGuid().ToString("N"));

        public SettingsFolder() => Directory.CreateDirectory(_directory);

        public string Path => System.IO.Path.Combine(_directory, "settings.json");

        public void Dispose() => Directory.Delete(_directory, true);
    }
}
