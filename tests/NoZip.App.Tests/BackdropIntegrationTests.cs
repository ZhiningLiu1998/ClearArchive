using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using No.Appearance;
using NoZip.Core;
using Xunit;
using static NoZip.App.Tests.UiDriver;

namespace NoZip.App.Tests;

public sealed class BackdropIntegrationTests
{
    [AvaloniaFact]
    public void ClosingSettingsCommitsThePendingStrengthBeforeTheDebounce()
    {
        var directory = Directory.CreateTempSubdirectory("NoZip-glass-save-");
        var path = Path.Combine(directory.FullName, "settings.json");
        var settings = new BackdropSettingsFile(path);
        var window = new MainWindow(new TestArchiveService(), backdropSettings: settings,
            backdropPolicy: new MutablePolicy());
        try
        {
            window.Show();
            Click(window, "SettingsButton");
            var flyout = Assert.IsType<Flyout>(Control<Button>(window, "SettingsButton").Flyout);
            Assert.True(flyout.IsOpen);
            // Deliver the value-change event directly; the headless host has no native backdrop.
            Control<Slider>(window, "GlassStrengthSlider").Value = 42;
            Assert.Null(settings.LoadIntensity());
            flyout.Hide();
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(42, settings.LoadIntensity());
        }
        finally
        {
            window.Close();
            Dispatcher.UIThread.RunJobs();
            directory.Delete(recursive: true);
        }
    }

    [AvaloniaFact]
    public async Task AppearanceChangesKeepTheArchiveSelectionAndRunningExtraction()
    {
        using var fixture = new ArchiveFixture();
        var completion = new TaskCompletionSource<ExtractionResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken extractionCancellation = default;
        var service = new TestArchiveService
        {
            Extract = (_, _, token) =>
            {
                extractionCancellation = token;
                return completion.Task;
            }
        };
        var policy = new MutablePolicy();
        var window = new MainWindow(service, backdropPolicy: policy);
        try
        {
            window.Show();
            await window.OpenArchiveAsync(fixture.ArchivePath);
            Click(window, Row(window, "readme.txt"));
            Type(window, "DestinationBox", fixture.Destination);
            var entries = Control<ListBox>(window, "EntryList");
            var selected = entries.SelectedItem;
            Click(window, "ExtractSelectedButton");
            await Until(() => service.ExtractionCalls.Count == 1, "Extraction did not start.");

            window.Backdrop.Preferred = false;
            window.Backdrop.Preferred = true;
            policy.Availability = BackdropAvailability.EnergySaver;
            window.Backdrop.Refresh();
            Dispatcher.UIThread.RunJobs();

            Assert.Single(service.OpenCalls);
            Assert.Single(service.ExtractionCalls);
            Assert.Same(selected, entries.SelectedItem);
            Assert.Equal(fixture.Destination, Control<TextBox>(window, "DestinationBox").Text);
            Assert.False(extractionCancellation.IsCancellationRequested);
            Assert.False(Control<Slider>(window, "GlassStrengthSlider").IsEnabled);
            Assert.True(Control<Button>(window, "CancelButton").IsEffectivelyEnabled);

            completion.SetResult(new ExtractionResult(1, 0, fixture.Destination));
            await Until(() => !Control<Button>(window, "CancelButton").IsEffectivelyVisible,
                "The original extraction did not complete after changing appearance.");
            Assert.Single(service.ExtractionCalls);
        }
        finally
        {
            completion.TrySetCanceled();
            window.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaFact]
    public void SettingsKeepsGlassStyleAvailableAndExplainsDisabledIntensity()
    {
        var policy = new MutablePolicy { Availability = BackdropAvailability.HighContrast };
        var window = new MainWindow(new TestArchiveService(), backdropPolicy: policy) { Width = 480, Height = 380 };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            var settings = Control<Button>(window, "SettingsButton");
            Assert.Equal("Settings", AutomationProperties.GetName(settings));

            Click(window, settings);
            Dispatcher.UIThread.RunJobs();
            var flyout = Assert.IsType<Flyout>(settings.Flyout);
            Assert.True(flyout.IsOpen);
            var frost = Control<Slider>(window, "GlassStrengthSlider");
            var style = Control<RadioButton>(window, "GlassFrostedChoice");
            var reason = Control<TextBlock>(window, "FrostedGlassReason");
            Assert.True(frost.IsEffectivelyVisible && reason.IsEffectivelyVisible);
            Assert.True(frost.Bounds.Width > 0 && reason.Bounds.Height > 0);
            Assert.Equal("Glass strength", AutomationProperties.GetName(frost));
            Assert.False(frost.IsEnabled);
            Assert.Contains("contrast", reason.Text ?? "", StringComparison.OrdinalIgnoreCase);
            Assert.True(window.Backdrop.Preferred);
            // On Windows the flyout is a window of its own; the headless host keeps it in the window's overlay.
            // Either way both rows lie inside the surface that shows them.
            var popup = TopLevel.GetTopLevel(frost);
            Assert.NotNull(popup);
            foreach (var row in new Control[] { frost, reason })
            {
                var origin = row.TranslatePoint(default, popup);
                Assert.NotNull(origin);
                Assert.InRange(origin.Value.X, -0.5, popup.ClientSize.Width - row.Bounds.Width + 0.5);
                Assert.InRange(origin.Value.Y, -0.5, popup.ClientSize.Height - row.Bounds.Height + 0.5);
            }
            Capture(popup, "settings-restricted");

            // The selected style remains usable even though intensity is disabled.
            var focused = window.FocusManager?.GetFocusedElement();
            Assert.False(frost.IsFocused);
            Assert.True(style.IsFocused,
                $"Opening Settings moved focus to {(focused as Control)?.Name ?? focused?.GetType().Name ?? "nothing"}.");
            Press(window, PhysicalKey.Escape);
            Dispatcher.UIThread.RunJobs();
            Assert.False(flyout.IsOpen);
            Assert.False(Control<Border>(window, "PasswordPanel").IsVisible);

            Click(window, settings);
            Dispatcher.UIThread.RunJobs();
            Assert.True(flyout.IsOpen);
            Click(window, settings);
            Dispatcher.UIThread.RunJobs();
            Assert.False(flyout.IsOpen);
            Click(window, settings);
            Dispatcher.UIThread.RunJobs();
            Assert.True(flyout.IsOpen);
            Press(window, PhysicalKey.Escape);
            Dispatcher.UIThread.RunJobs();
            Assert.False(flyout.IsOpen);

            // Unsupported systems keep the style choices and explain why strength is unavailable.
            policy.Availability = BackdropAvailability.Unsupported;
            window.Backdrop.Refresh();
            Dispatcher.UIThread.RunJobs();
            Assert.True(settings.IsEffectivelyVisible);
            Click(window, settings);
            Dispatcher.UIThread.RunJobs();
            Assert.True(flyout.IsOpen);
            Assert.True(Control<StackPanel>(window, "FrostedGlassGroup").IsVisible);
            Assert.False(frost.IsEnabled);
            Assert.True(style.IsFocused);
            Press(window, PhysicalKey.Escape);
            Dispatcher.UIThread.RunJobs();
            Assert.False(flyout.IsOpen);
        }
        finally
        {
            window.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }

    private sealed class MutablePolicy : IBackdropPolicy
    {
        public BackdropAvailability Availability { get; set; } = BackdropAvailability.Available;
        public BackdropAvailability Read(TopLevel topLevel) => Availability;
    }
}
