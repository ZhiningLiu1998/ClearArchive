using Avalonia;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Styling;
using Xunit;

namespace NoZip.App.Tests;

public sealed class ThemeTests
{
    // NoZip's accent, from its logo (Styles/NoBrand.axaml), reaches the shared brushes and Fluent's controls.
    [AvaloniaTheory]
    [InlineData(false, "#845002", "#CFBEA5")]
    [InlineData(true, "#D2A473", "#5B4C3B")]
    public void TheAccentIsTheLogosInEachTheme(bool dark, string accent, string selection)
    {
        var theme = dark ? ThemeVariant.Dark : ThemeVariant.Light;
        Assert.Equal(Color.Parse(accent), Resource<ISolidColorBrush>("AccentBrush", theme).Color);
        Assert.Equal(Color.Parse(accent), Resource<ISolidColorBrush>("GlassAccentBrush", theme).Color);
        Assert.Equal(Color.Parse(selection), Resource<ISolidColorBrush>("SelectionBrush", theme).Color);
        Assert.Equal(Color.Parse(accent), Resource<Color>("SystemAccentColor", theme));
    }

    private static T Resource<T>(string key, ThemeVariant theme)
    {
        Assert.True(Application.Current!.TryGetResource(key, theme, out var value), $"{key} is missing.");
        return Assert.IsAssignableFrom<T>(value);
    }
}
