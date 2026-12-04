using Avalonia.Input;
using Avalonia.Interactivity;
using No.AppUpdates;

namespace NoZip.App;

public partial class MainWindow
{
    private UpdatesEntry? _updatesEntry;
    private bool _keyboardInput;

    // The injectable constructor calls this with its argument, null unless a test passes a service; the production
    // constructor then calls it once more with the real one. Without a service the Updates row stays hidden. Nothing
    // here checks for updates: only the user's click does, and only Restart to update closes the window.
    partial void InitializeUpdates(IAppUpdateService? updates)
    {
        if (_updatesEntry is not null)
            return;
        UpdatesButton.IsVisible = updates is not null;
        if (updates is null)
            return;
        _updatesEntry = new UpdatesEntry(this, updates, "NoZip", UpdatesButton, UpdatesStatus, UpdatesBadge,
            SettingsButton, SettingsBadge)
        {
            AppIcon = scaling => IconAssets.GetBitmap(IconStyle, UpdatesWindow.AppIconSize, scaling),
            PrepareWindow = window => TitleBarTheme.Apply(window),
            RestartBlockedReason = IsBusy ? RestartBlockedText : null
        };
        UpdatesButton.Click += OnUpdatesClick;
        // Whether the row was reached by keyboard decides if the window opens with a focus ring. Settings is a pop-up,
        // and its input routes through this window.
        AddHandler(KeyDownEvent, (_, _) => _keyboardInput = true, RoutingStrategies.Tunnel, true);
        AddHandler(PointerPressedEvent, (_, _) => _keyboardInput = false, RoutingStrategies.Tunnel, true);
    }

    // Settings has already closed its flyout. A task in progress goes on while the window is open. Afterwards focus goes
    // back to the Settings button, as Esc in Settings gives it.
    private async void OnUpdatesClick(object? sender, RoutedEventArgs e)
    {
        if (_updatesEntry is null)
            return;
        var keyboard = _keyboardInput;
        await _updatesEntry.ShowAsync(keyboard);
        if (IsVisible)
            SettingsButton.Focus(keyboard ? NavigationMethod.Tab : NavigationMethod.Unspecified);
    }

    private const string RestartBlockedText = "Finish or cancel the current task first.";

    // Opening, extracting, creating and testing hold back Restart to update; checking and downloading go on.
    partial void BlockRestart(bool blocked)
    {
        if (_updatesEntry is not null)
            _updatesEntry.RestartBlockedReason = blocked ? RestartBlockedText : null;
    }
}
