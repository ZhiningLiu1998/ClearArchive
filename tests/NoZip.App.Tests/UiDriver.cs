using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Xunit;

namespace NoZip.App.Tests;

internal static class UiDriver
{
    public static T Control<T>(Window window, string name) where T : Control =>
        window.FindControl<T>(name) ?? throw new InvalidOperationException($"Missing {typeof(T).Name}: {name}");

    public static void Click(Window window, string name) => Click(window, Control<Control>(window, name));

    public static void Click(Window window, Control control)
    {
        Dispatcher.UIThread.RunJobs();
        Assert.True(control.IsEffectivelyVisible, $"{control.Name} is not visible.");
        Assert.True(control.IsEffectivelyEnabled, $"{control.Name} is disabled.");
        Assert.True(control.Bounds.Width > 0 && control.Bounds.Height > 0, $"{control.Name} has no layout.");
        var point = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)
            ?? throw new InvalidOperationException($"{control.Name} is not inside the window.");
        window.MouseMove(point);
        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);
    }

    public static void Type(Window window, string name, string text)
    {
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();
        var input = Control<TextBox>(window, name);
        Assert.True(input.Focus(), $"{name} cannot receive keyboard focus.");
        Press(window, PhysicalKey.A, RawInputModifiers.Control);
        Press(window, PhysicalKey.Backspace);
        if (text.Length > 0)
            window.KeyTextInput(text);
        Assert.Equal(text, input.Text ?? string.Empty);
    }

    public static void Press(Window window, PhysicalKey key, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        window.KeyPressQwerty(key, modifiers);
        window.KeyReleaseQwerty(key, modifiers);
    }

    public static async Task Until(Func<bool> condition, string failure)
    {
        var timer = Stopwatch.StartNew();
        while (timer.Elapsed < TimeSpan.FromSeconds(10))
        {
            Dispatcher.UIThread.RunJobs();
            if (condition())
                return;
            await Task.Delay(15);
        }
        Assert.Fail(failure);
    }

    public static void Capture(TopLevel window, string name)
    {
        // NOZIP_TEST_ARTIFACTS, or the earlier LARRYZIP_TEST_ARTIFACTS.
        var directory = new[] { "NOZIP_TEST_ARTIFACTS", "LARRYZIP_TEST_ARTIFACTS" }
            .Select(Environment.GetEnvironmentVariable).FirstOrDefault(value => !string.IsNullOrWhiteSpace(value));
        if (directory is null)
            return;
        Directory.CreateDirectory(directory);
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();
        using var image = window.CaptureRenderedFrame();
        Assert.NotNull(image);
        image.Save(Path.Combine(directory, name + ".png"));
    }

    public static ListBoxItem Row(Window window, string text)
    {
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();
        return Control<ListBox>(window, "EntryList").GetVisualDescendants().OfType<ListBoxItem>()
            .FirstOrDefault(row => row.GetVisualDescendants().OfType<TextBlock>()
                .Any(label => label.Text == text))
        ?? throw new InvalidOperationException($"No visible archive entry named {text}.");
    }

    public static bool HasText(Control parent, string text) =>
        parent.GetVisualDescendants().OfType<TextBlock>().Any(label => label.Text?.Contains(text, StringComparison.Ordinal) == true);
}
