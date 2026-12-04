using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using NoZip.App.Controls;
using NoZip.Core;

namespace NoZip.App;

// New archive: the list area shows the items to add and the footer the file to save them in. An archive that was
// open stays loaded underneath and shows again when the new archive is closed; the new archive opens once made.
public partial class MainWindow
{
    private static readonly FilePickerFileType ZipFiles = new("ZIP archive") { Patterns = ["*.zip"] };
    private static readonly FilePickerFileType TarGZipFiles = new("TAR.GZ archive") { Patterns = ["*.tar.gz", "*.tgz"] };
    private static readonly (ArchiveFormat Value, string Label)[] Formats =
        [(ArchiveFormat.Zip, "ZIP"), (ArchiveFormat.TarGZip, "TAR.GZ")];
    private static readonly (ArchiveCompression Value, string Label)[] Compressions =
    [
        (ArchiveCompression.Store, "No compression"), (ArchiveCompression.Fastest, "Fastest"),
        (ArchiveCompression.Balanced, "Balanced"), (ArchiveCompression.Smallest, "Smallest")
    ];

    private ArchiveDraft? _draft;
    // The last new archive's choices, kept while the app runs.
    private ArchiveFormat _lastFormat = ArchiveFormat.Zip;
    private ArchiveCompression _lastCompression = ArchiveCompression.Balanced;
    private bool _settingSavePath;
    // Until Save as is edited, it follows the items.
    private bool _savePathEdited;
    // An existing file the user agreed to replace, in the system Save dialog or on the Replace card.
    private string? _replaceConfirmed;
    private CreationRequest? _pendingReplace;

    private bool Drafting => _draft is not null;

    partial void InitializeCreation()
    {
        NewArchiveButton.Click += (_, _) => StartDraft();
        AddFilesButton.Click += async (_, _) => await ShowFailuresAsync(AddFilesAsync, "Can't show the open dialog");
        AddFolderButton.Click += async (_, _) => await ShowFailuresAsync(AddFolderAsync, "Can't show the folder dialog");
        CloseDraftButton.Click += (_, _) => CloseDraft(NavigationMethod.Unspecified);
        SourceList.SelectionChanged += (_, _) => UpdateCommands();
        SourceList.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Delete && e.KeyModifiers == KeyModifiers.None)
            {
                RemoveSelectedSources();
                e.Handled = true;
            }
        };
        SourceMenu.Opening += (_, _) =>
        {
            RemoveSourcesMenuItem.IsEnabled = !IsBusy && SourceList.SelectedItems?.Count > 0;
            SelectAllSourcesMenuItem.IsEnabled = SourceList.ItemCount > 0;
        };
        RemoveSourcesMenuItem.Click += (_, _) => RemoveSelectedSources();
        SelectAllSourcesMenuItem.Click += (_, _) => SourceList.SelectAll();
        SaveAsBox.PropertyChanged += (_, e) =>
        {
            if (e.Property == TextBox.TextProperty)
                OnSavePathEdited();
        };
        SaveAsBox.LostFocus += (_, _) => ResolveSavePath();
        SaveAsBox.KeyDown += async (_, e) =>
        {
            if (e.Key != Key.Enter || e.KeyModifiers != KeyModifiers.None)
                return;
            e.Handled = true;
            await CreateArchiveAsync();
        };
        SaveAsBrowseButton.Click += async (_, _) => await ShowFailuresAsync(BrowseSavePathAsync, "Can't show the save dialog");
        AdvancedToggle.IsCheckedChanged += (_, _) => UpdateCommands();
        BuildChoiceMenu(FormatButton, Formats, () => _draft?.Format, SetFormat);
        BuildChoiceMenu(CompressionButton, Compressions, () => _draft?.Compression, SetCompression);
        CreateButton.Click += async (_, _) => await CreateArchiveAsync();
        ReplaceButton.Click += async (_, _) => await ConfirmReplaceAsync();
        ReplaceCancelButton.Click += (_, _) => CancelReplace();
        TestButton.Click += async (_, _) => await TestArchiveAsync();
        TestMenuItem.Click += async (_, _) => await TestArchiveAsync();
    }

    /// <summary>Starts a new archive, or adds to the one shown, with <paramref name="paths"/>.</summary>
    private void StartDraft(IReadOnlyList<string>? paths = null, NavigationMethod method = NavigationMethod.Unspecified)
    {
        if (IsBusy || Prompting)
            return;
        if (_draft is null)
        {
            _draft = new ArchiveDraft { Format = _lastFormat, Compression = _lastCompression };
            _replaceConfirmed = null;
            SourceList.ItemsSource = _draft.Items;
            SetSavePath("", edited: false);
            // Advanced opens collapsed unless it holds a choice that is not the default.
            AdvancedToggle.IsChecked = _draft.Compression != ArchiveCompression.Balanced;
            ShowChoices();
            Title = "New archive - NoZip";
            SetStatus("");
        }
        if (paths is not null)
            AddSources(paths);
        UpdateCommands();
        FocusSources(method);
    }

    /// <summary>Closes the new archive; an archive that was open shows again as it was.</summary>
    private void CloseDraft(NavigationMethod method)
    {
        if (_draft is null || IsBusy)
            return;
        EndDraft();
        SetStatus("");
        UpdateCommands();
        if (_contents is not null)
            FocusEntries(EntryList.SelectedItem as EntryRow, method);
        else
            NewArchiveButton.Focus(method);
    }

    private void EndDraft()
    {
        if (_draft is null)
            return;
        _lastFormat = _draft.Format;
        _lastCompression = _draft.Compression;
        _draft = null;
        HideReplace();
        SourceList.ItemsSource = null;
        Title = _contents is null ? "NoZip" : $"{Path.GetFileName(_contents.Path)} - NoZip";
    }

    private void UpdateDraftCommands(bool busy, bool prompting)
    {
        var drafting = Drafting;
        var ready = drafting && !busy && !prompting;
        NewArchiveButton.IsVisible = !drafting;
        NewArchiveButton.IsEnabled = !busy && !prompting;
        AddFilesButton.IsVisible = AddFolderButton.IsVisible = DraftTitle.IsVisible = drafting;
        AddFilesButton.IsEnabled = AddFolderButton.IsEnabled = ready;
        CloseDraftButton.IsEnabled = drafting && !busy;
        UpButton.IsVisible = BreadcrumbScroller.IsVisible = SearchBox.IsVisible = !drafting;
        SourceList.IsVisible = drafting;
        SourceHeader.IsVisible = drafting && SourceList.ItemCount > 0;
        ExtractToLabel.IsVisible = DestinationPanel.IsVisible = BrowseButton.IsVisible = !drafting;
        OverwriteCheckBox.IsVisible = ActionButtons.IsVisible = !drafting;
        SaveAsLabel.IsVisible = SaveAsPanel.IsVisible = SaveAsBrowseButton.IsVisible = drafting;
        AdvancedToggle.IsVisible = DraftActions.IsVisible = drafting;
        AdvancedOptions.IsVisible = drafting && AdvancedToggle.IsChecked == true;
        SaveAsBox.IsEnabled = SaveAsBrowseButton.IsEnabled = AdvancedToggle.IsEnabled = ready;
        FormatButton.IsEnabled = CompressionButton.IsEnabled = ready;
        CreateButton.IsEnabled = ready && SourceList.ItemCount > 0 && !string.IsNullOrWhiteSpace(SaveAsBox.Text);
    }

    private string DraftSummary()
    {
        if (SourceList.ItemCount == 0)
            return "";
        var selected = SourceList.SelectedItems?.Count ?? 0;
        var items = Format.Count(SourceList.ItemCount, "item");
        return selected > 0 ? $"{items}{ColumnGap}{selected:N0} selected" : items;
    }

    private void AddSources(IEnumerable<string> paths)
    {
        if (_draft is null)
            return;
        var problem = _draft.Add(paths);
        if (!_savePathEdited)
            SetSavePath(_draft.DefaultPath(), edited: false);
        SetStatus(problem ?? "", problem is null ? StatusKind.Normal : StatusKind.Error);
        UpdateCommands();
    }

    private void RemoveSelectedSources()
    {
        if (_draft is null || IsBusy || SourceList.SelectedItems?.OfType<SourceRow>().ToList() is not { Count: > 0 } rows)
            return;
        var index = SourceList.SelectedIndex;
        foreach (var row in rows)
            _draft.Items.Remove(row);
        if (!_savePathEdited)
            SetSavePath(_draft.DefaultPath(), edited: false);
        if (_draft.Items.Count > 0)
            SourceList.SelectedIndex = Math.Clamp(index, 0, _draft.Items.Count - 1);
        UpdateCommands();
        FocusSources(NavigationMethod.Tab);
    }

    /// <summary>Keeps keyboard focus in the list of items, or on Add files while it is empty.</summary>
    private void FocusSources(NavigationMethod method)
    {
        Dispatcher.UIThread.Post(() =>
        {
            var index = Math.Max(0, SourceList.SelectedIndex);
            if (index < SourceList.ItemCount)
            {
                SourceList.ScrollIntoView(index);
                if (SourceList.ContainerFromIndex(index)?.Focus(method) == true)
                    return;
            }
            AddFilesButton.Focus(method);
        }, DispatcherPriority.Loaded);
    }

    private async Task AddFilesAsync()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Add files",
            AllowMultiple = true,
            SuggestedStartLocation = await StartFolderAsync()
        });
        AddPicked(files);
    }

    private async Task AddFolderAsync()
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Add folder",
            AllowMultiple = true,
            SuggestedStartLocation = await StartFolderAsync()
        });
        AddPicked(folders);
    }

    private void AddPicked(IEnumerable<IStorageItem> items)
    {
        var paths = items.Select(item => item.TryGetLocalPath()).OfType<string>().ToArray();
        if (paths.Length == 0 || !Drafting || IsBusy)
            return;
        AddSources(paths);
        FocusSources(NavigationMethod.Unspecified);
    }

    // Pickers start where the last item came from.
    private async Task<IStorageFolder?> StartFolderAsync() =>
        _draft is { Items.Count: > 0 } draft && Path.GetDirectoryName(draft.Items[^1].Path) is { } folder
            ? await StorageProvider.TryGetFolderFromPathAsync(folder)
            : null;

    private async Task BrowseSavePathAsync()
    {
        if (_draft is null)
            return;
        var current = SaveAsBox.Text?.Trim() ?? "";
        var zip = _draft.Format == ArchiveFormat.Zip;
        var options = new FilePickerSaveOptions
        {
            Title = "Save archive as",
            SuggestedFileName = Path.GetFileName(current) is { Length: > 0 } name ? name : null,
            DefaultExtension = zip ? "zip" : "tar.gz",
            FileTypeChoices = zip ? [ZipFiles, TarGZipFiles] : [TarGZipFiles, ZipFiles],
            ShowOverwritePrompt = true
        };
        if (ExistingParent(current) is { } start)
            options.SuggestedStartLocation = await StorageProvider.TryGetFolderFromPathAsync(start);
        if ((await StorageProvider.SaveFilePickerAsync(options))?.TryGetLocalPath() is not { } path || _draft is null)
            return;
        SetSavePath(path, edited: true);
        // The dialog itself asked before choosing an existing file.
        if (File.Exists(path))
            _replaceConfirmed = path;
    }

    private void SetSavePath(string path, bool edited)
    {
        _settingSavePath = true;
        try
        {
            SaveAsBox.Text = path;
        }
        finally
        {
            _settingSavePath = false;
        }
        _savePathEdited = edited;
        if (_draft is not null && ArchiveDraft.FormatOf(path) is { } format && format != _draft.Format)
        {
            _draft.Format = format;
            ShowChoices();
        }
        UpdateCommands();
    }

    // Typing an archive extension chooses its format; clearing the field lets it follow the items again.
    private void OnSavePathEdited()
    {
        if (_settingSavePath || _draft is null)
            return;
        var text = SaveAsBox.Text?.Trim() ?? "";
        _savePathEdited = text.Length > 0;
        if (ArchiveDraft.FormatOf(text) is { } format && format != _draft.Format)
        {
            _draft.Format = format;
            ShowChoices();
        }
        UpdateCommands();
    }

    /// <summary>Completes Save as to the file it names, as shown before the archive is made.</summary>
    private string? ResolveSavePath()
    {
        if (_draft?.Resolve(SaveAsBox.Text ?? "") is not { } path)
            return null;
        if (path != SaveAsBox.Text)
            SetSavePath(path, edited: true);
        return path;
    }

    // A suggested name is suggested again for the new extension, so it still names no existing file; a typed one keeps
    // its name.
    private void SetFormat(ArchiveFormat format)
    {
        if (_draft is null)
            return;
        _draft.Format = format;
        ShowChoices();
        if (!_savePathEdited)
            SetSavePath(_draft.DefaultPath(), edited: false);
        else if (SaveAsBox.Text?.Trim() is { Length: > 0 } text)
            SetSavePath(ArchiveDraft.WithExtension(text, format), edited: true);
    }

    private void SetCompression(ArchiveCompression compression)
    {
        if (_draft is null)
            return;
        _draft.Compression = compression;
        ShowChoices();
    }

    // The buttons show the choice; their names carry it for assistive technology.
    private void ShowChoices()
    {
        if (_draft is not { } draft)
            return;
        var format = Formats.First(choice => choice.Value == draft.Format).Label;
        var compression = Compressions.First(choice => choice.Value == draft.Compression).Label;
        FormatText.Text = format;
        CompressionText.Text = compression;
        AutomationProperties.SetName(FormatButton, $"Format, {format}");
        AutomationProperties.SetName(CompressionButton, $"Compression, {compression}");
    }

    private static void BuildChoiceMenu<T>(Button button, (T Value, string Label)[] choices, Func<T?> current, Action<T> choose)
        where T : struct, Enum
    {
        var menu = (MenuFlyout)button.Flyout!;
        foreach (var (value, label) in choices)
        {
            var item = new ChoiceMenuItem { Header = label, GroupName = button.Name, Tag = value };
            item.Click += (_, _) => choose(value);
            menu.Items.Add(item);
        }
        menu.Opening += (_, _) =>
        {
            var chosen = current();
            foreach (var item in menu.Items.OfType<MenuItem>())
                item.IsChecked = item.Tag is T value && chosen is { } c && EqualityComparer<T>.Default.Equals(value, c);
        };
    }

    private async Task CreateArchiveAsync()
    {
        if (_draft is not { Items.Count: > 0 } draft || IsBusy || Prompting)
            return;
        if (ResolveSavePath() is not { } path)
        {
            SetStatus("Enter a full path for the archive, or use Browse.", StatusKind.Error);
            SaveAsBox.Focus();
            return;
        }
        var request = new CreationRequest(draft.Items.Select(item => item.Path).ToArray(), path, draft.Format, draft.Compression);
        if (File.Exists(path))
        {
            if (!ArchiveDraft.SamePath(path, _replaceConfirmed))
            {
                RequestReplace(request);
                return;
            }
            request = request with { Overwrite = true };
        }
        await RunCreationAsync(request);
    }

    /// <summary>
    /// Asks before replacing a file. The status line keeps the question for assistive technology; the banner stays
    /// hidden while the card is open.
    /// </summary>
    private void RequestReplace(CreationRequest request)
    {
        var keyboard = (FocusManager?.GetFocusedElement() as Control)?.Classes.Contains(":focus-visible") == true;
        var name = Path.GetFileName(request.Destination);
        _pendingReplace = request;
        ReplaceTitle.Text = $"“{name}” already exists";
        ReplacePanel.IsVisible = true;
        SetStatus($"“{name}” already exists. Replace it with the new archive?");
        UpdateCommands();
        Dispatcher.UIThread.Post(() => ReplaceCancelButton.Focus(keyboard ? NavigationMethod.Tab : NavigationMethod.Unspecified),
            DispatcherPriority.Loaded);
    }

    private async Task ConfirmReplaceAsync()
    {
        if (_pendingReplace is not { } request || IsBusy)
            return;
        _replaceConfirmed = request.Destination;
        HideReplace();
        await RunCreationAsync(request with { Overwrite = true });
    }

    // Keeps the existing file and selects the name in Save as, ready for another one.
    private void CancelReplace()
    {
        if (!ReplacePanel.IsVisible)
            return;
        HideReplace();
        SetStatus("");
        UpdateCommands();
        var text = SaveAsBox.Text ?? "";
        var start = text.LastIndexOfAny(['\\', '/']) + 1;
        var extension = ArchiveDraft.FormatOf(text) is { } format && text.EndsWith(ArchiveDraft.Extension(format), StringComparison.OrdinalIgnoreCase)
            ? ArchiveDraft.Extension(format).Length
            : Path.GetExtension(text).Length;
        SaveAsBox.Focus(NavigationMethod.Tab);
        SaveAsBox.SelectionStart = start;
        SaveAsBox.SelectionEnd = Math.Max(start, text.Length - extension);
    }

    private void HideReplace()
    {
        _pendingReplace = null;
        ReplacePanel.IsVisible = false;
    }

    private async Task RunCreationAsync(CreationRequest request)
    {
        var name = Path.GetFileName(request.Destination);
        var token = BeginOperation($"Creating {name}…");
        var progress = new Progress<ArchiveProgress>(report =>
        {
            if (_operation?.Token == token && !token.IsCancellationRequested)
                ShowProgress("Adding", report.Entry, report.BytesProcessed, report.TotalBytes, report.FilesCompleted, report.TotalFiles);
        });
        CreationResult? result = null;
        try
        {
            result = await _service.CreateAsync(request, progress, token);
        }
        catch (OperationCanceledException)
        {
            SetStatus("Archive creation canceled.");
        }
        catch (Exception ex)
        {
            SetStatus($"Can't create {name}: {ex.Message}", StatusKind.Error);
        }
        finally
        {
            EndOperation();
        }
        if (result is null || _closeWhenIdle)
            return;
        // The new archive opens like one the user opened, with the outcome and Open folder in the banner.
        EndDraft();
        await OpenAsync(result.Path, password: null);
        if (_contents is not null && ArchiveDraft.SamePath(_contents.Path, Path.GetFullPath(result.Path)))
        {
            _outputFolder = ExistingFolder(Path.GetDirectoryName(result.Path) ?? "");
            SetStatus($"Created “{Path.GetFileName(result.Path)}” with {Format.Count(result.Files, "file")}.",
                StatusKind.Success, tip: result.Path);
            UpdateCommands();
        }
    }

    // What a drop will do, shown while dragging. Where the files cannot be read during the drag (the platform lists
    // them only on drop, or the other app's data fails), the prompt says what one file does and the drop decides.
    private string DropPrompt(IDataTransfer data)
    {
        if (Drafting)
            return "Drop to add";
        IStorageItem[]? items;
        try
        {
            items = data.TryGetFiles()?.ToArray();
        }
        catch (Exception)
        {
            items = null;
        }
        return StartsDraft(items) ? "Drop to add to a new archive" : "Drop to open";
    }

    private static bool StartsDraft(IStorageItem[]? items) => items is { Length: > 1 } or [IStorageFolder];
}
