using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using No.AppUpdates;
using No.AppUpdates.Tests;
using NoZip.Core;
using Xunit;
using static NoZip.App.Tests.UiDriver;

namespace NoZip.App.Tests;

public sealed class UpdateIntegrationTests
{
    [AvaloniaFact]
    public async Task AnActiveVerificationBlocksRestartButTheReadyUpdateSurvives()
    {
        using var fixture = new ArchiveFixture();
        var completion = new TaskCompletionSource<VerificationResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var archives = new TestArchiveService { Verify = (_, _, _, _) => completion.Task };
        var updates = new UpdatesWindowTests.FakeUpdates(new UpdateSnapshot
        {
            CurrentVersion = "0.2.0", LatestVersion = "0.3.0", Phase = UpdatePhase.Ready, CanInstall = true
        });
        var window = new MainWindow(archives, updates: updates);
        try
        {
            window.Show();
            await window.OpenArchiveAsync(fixture.ArchivePath);
            Assert.Empty(updates.Calls);
            Click(window, "TestButton");
            await Until(() => archives.VerificationCalls.Count == 1, "The archive test did not start.");
            Click(window, "SettingsButton");
            Click(window, "UpdatesButton");
            var dialog = Assert.Single(window.OwnedWindows.OfType<UpdatesWindow>());
            var restart = Control<Button>(dialog, "RestartButton");
            Assert.False(restart.IsEnabled);
            Assert.Contains("task", Control<TextBlock>(dialog, "ReasonText").Text);
            Assert.Empty(updates.Calls);
            completion.SetResult(new VerificationResult(fixture.ArchivePath, 4, 0));
            await Until(() => restart.IsEnabled, "Finishing the archive test did not release Restart.");
            Press(dialog, PhysicalKey.Escape);
            Dispatcher.UIThread.RunJobs();
            Assert.True(window.IsVisible);
            Assert.False(updates.Disposed);
            Assert.True(Control<Avalonia.Controls.Shapes.Ellipse>(window, "SettingsBadge").IsVisible);
            Assert.Empty(updates.Calls);
            updates.RequestRestart();
            Dispatcher.UIThread.RunJobs();
            Assert.False(window.IsVisible);
            Assert.True(updates.Disposed);
        }
        finally
        {
            completion.TrySetCanceled();
            window.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }
}
