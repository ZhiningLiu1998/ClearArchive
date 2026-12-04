using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using No.Appearance;
using No.AppUpdates;
using NoZip.App.Controls;
using NoZip.Core;
using IconControl = NoZip.App.Controls.Icon;

namespace NoZip.App;

public partial class MainWindow : Window
{
    private enum SortColumn { Name, Size, Packed, Modified }

    /// <summary>Success wrote files; Done finished without error but wrote nothing.</summary>
    private enum StatusKind { Normal, Error, Success, Done }

    private static readonly CompareOptions NameCompareOptions = GetNameCompareOptions();
    private static readonly string[] ArchivePatterns =
        ["*.zip", "*.7z", "*.rar", "*.tar", "*.gz", "*.tgz", "*.bz2", "*.tbz2", "*.tbz", "*.xz", "*.txz"];

    private static readonly AppIconAssets IconAssets = new("NoZip", "nozip");

    private readonly IArchiveService _service;
    private readonly IAppIconSettings? _iconSettings;
    private readonly Dictionary<AppIconStyle, RadioButton> _iconChoices;
    private bool _showingIconStyle;
    private readonly Dictionary<SortColumn, (Button Header, IconControl Icon)> _sortHeaders;
    private ArchiveContents? _contents;
    private ArchiveNode? _folder;
    private string? _password;
    private Func<string, Task>? _passwordRetry;
    private CancellationTokenSource? _operation;
    private bool _closeWhenIdle;
    private string? _outputFolder;
    private Control? _focusBeforeOperation;
    // Summary items stand in columns an em space apart rather than joined by a symbol.
    private const string ColumnGap = "\u2003";

    private string _summary = "";
    private bool _focusWasVisible;
    private SortColumn _sortColumn = SortColumn.Name;
    private bool _sortDescending;

    // Settings, frosted glass and the icon style live in %LOCALAPPDATA%\NoZip\settings.json; until it exists,
    // the file of the app's newest earlier name is read and never changed.
    public MainWindow() : this(AppSettingsFile.ForApp("NoZip", "LarryZip", "ClearArchive"))
    {
    }

    private MainWindow(AppSettingsFile settings)
        : this(new ArchiveService(), new BackdropSettingsFile(settings), null, new AppIconSettingsFile(settings))
    {
        InitializeUpdates(AppUpdateService.CreateDefault("NoZip", () => !IsBusy));
    }

    /// <param name="backdropSettings">Where the glass choices are kept; null keeps them in memory only.</param>
    /// <param name="backdropPolicy">The system check for the backdrop; null reads the real system settings.</param>
    /// <param name="iconSettings">Where the icon style is kept; null keeps it in memory only.</param>
    /// <param name="updates">The update service behind Settings' Updates row; null hides the row.</param>
    public MainWindow(IArchiveService service, IBackdropSettings? backdropSettings = null,
        IBackdropPolicy? backdropPolicy = null, IAppIconSettings? iconSettings = null, IAppUpdateService? updates = null)
    {
        _service = service ?? throw new ArgumentNullException(nameof(service));
        _iconSettings = iconSettings;
        InitializeComponent();
        WindowCorners.Attach(this);
        Backdrop = WindowBackdrop.Attach(this, "SurfaceListBrush", backdropSettings, backdropPolicy);
        Backdrop.BindControls(GlassFrostedChoice, GlassLiquidChoice, GlassStrengthSlider, GlassStrengthReading,
            FrostedGlassReason, GlassSaveError);
        // Liquid glass: the toolbar and the footer are the panes; the brand row stays on the solid ground.
        LiquidField.Panes = Root.Children.OfType<Border>()
            .Where(border => border.Classes.Contains("chrome") && !border.Classes.Contains("brand")).ToArray();
        _iconChoices = new()
        {
            [AppIconStyle.Simple] = IconSimpleChoice,
            [AppIconStyle.Dot] = IconDotChoice,
            [AppIconStyle.Pixel] = IconPixelChoice
        };
        foreach (var (style, choice) in _iconChoices)
        {
            choice.IsCheckedChanged += (_, _) =>
            {
                if (choice.IsChecked == true)
                    ChooseIconStyle(style);
            };
        }
        IconChoices.KeyDown += OnIconChoicesKeyDown;
        AdvancedButton.IsCheckedChanged += (_, _) => AdvancedRows.IsVisible = AdvancedButton.IsChecked == true;
        ShowIconStyle(_iconSettings?.Load() ?? AppIconStyle.Simple);
        // A screen with another scaling shows the icons again, from its own frames.
        ScalingChanged += (_, _) => ShowIconImages();
        // Opening Settings focuses its first row that can take focus. The flyout's own focusing would pass focus
        // on to the window's next control when the popup is hosted inside the window.
        if (SettingsButton.Flyout is { } settings)
        {
            settings.Opened += (_, _) =>
            {
                var chosen = GlassLiquidChoice.IsChecked == true ? GlassLiquidChoice : GlassFrostedChoice;
                if (chosen.IsEffectivelyVisible && chosen.IsEffectivelyEnabled)
                    chosen.Focus();
                else if (UpdatesButton.IsEffectivelyVisible)
                    UpdatesButton.Focus();
                else
                    AdvancedButton.Focus();
            };
            settings.Closed += (_, _) => AdvancedButton.IsChecked = false;
            // Updates opens its own window: Settings closes first, then the row's other handlers run.
            UpdatesButton.Click += (_, _) => settings.Hide();
            // Escape closes Settings from any row and gives focus back to the gear, in every popup host.
            SettingsPanel.KeyDown += (_, e) =>
            {
                if (e.Key != Key.Escape || e.KeyModifiers != KeyModifiers.None)
                    return;
                settings.Hide();
                SettingsButton.Focus(NavigationMethod.Directional);
                e.Handled = true;
            };
        }
        _sortHeaders = new()
        {
            [SortColumn.Name] = (SortNameButton, SortNameIcon),
            [SortColumn.Size] = (SortSizeButton, SortSizeIcon),
            [SortColumn.Packed] = (SortPackedButton, SortPackedIcon),
            [SortColumn.Modified] = (SortModifiedButton, SortModifiedIcon)
        };

        OpenButton.Click += async (_, _) => await ShowFailuresAsync(PickArchiveAsync, "Can't show the open dialog");
        UpButton.Click += (_, _) => GoUp(NavigationMethod.Unspecified);
        Breadcrumbs.AddHandler(Button.ClickEvent, OnBreadcrumbClick);
        SearchBox.PropertyChanged += (_, e) =>
        {
            if (e.Property == TextBox.TextProperty)
                RefreshEntries();
        };
        SearchBox.KeyDown += OnSearchKeyDown;
        SortNameButton.Click += (_, _) => SortBy(SortColumn.Name);
        SortSizeButton.Click += (_, _) => SortBy(SortColumn.Size);
        SortPackedButton.Click += (_, _) => SortBy(SortColumn.Packed);
        SortModifiedButton.Click += (_, _) => SortBy(SortColumn.Modified);
        EntryList.SelectionChanged += (_, _) => UpdateCommands();
        EntryList.KeyDown += OnEntryListKeyDown;
        EntryList.AddHandler(KeyDownEvent, OnEntryListPreviewKeyDown, RoutingStrategies.Tunnel);
        EntryList.DoubleTapped += OnEntryDoubleTapped;
        EntryMenu.Opening += (_, _) => UpdateMenu();
        OpenFolderMenuItem.Click += (_, _) => OpenSelectedFolder(NavigationMethod.Unspecified);
        ExtractSelectedMenuItem.Click += async (_, _) => await ExtractAsync(selectedOnly: true);
        SelectAllMenuItem.Click += (_, _) => EntryList.SelectAll();
        PasswordBox.KeyDown += OnPasswordKeyDown;
        PasswordSubmitButton.Click += async (_, _) => await SubmitPasswordAsync();
        PasswordCancelButton.Click += (_, _) => CancelPassword();
        BrowseButton.Click += async (_, _) => await ShowFailuresAsync(BrowseDestinationAsync, "Can't show the folder dialog");
        ExtractSelectedButton.Click += async (_, _) => await ExtractAsync(selectedOnly: true);
        ExtractAllButton.Click += async (_, _) => await ExtractAsync(selectedOnly: false);
        CancelButton.Click += (_, _) => CancelOperation();
        OpenFolderButton.Click += async (_, _) => await ShowFailuresAsync(OpenOutputFolderAsync, "Can't open the destination folder");
        StatusDismissButton.Click += (_, _) => DismissStatus();
        Root.SizeChanged += (_, e) => Root.Classes.Set("compact", e.NewSize.Width < 640);
        AddHandler(DragDrop.DragEnterEvent, OnDragOver);
        AddHandler(DragDrop.DragOverEvent, OnDragOver);
        AddHandler(DragDrop.DragLeaveEvent, (_, _) => DropOverlay.IsVisible = false);
        AddHandler(DragDrop.DropEvent, OnDrop);
        TitleBarTheme.Apply(this);
        ActualThemeVariantChanged += (_, _) => TitleBarTheme.Apply(this, redraw: true);

        InitializeUpdates(updates);
        InitializeCreation();
        UpdateSortIcons();
        UpdateCommands();
    }

    // Implemented in MainWindow.Updates.cs and MainWindow.Create.cs; a call to one that is missing compiles away.
    partial void InitializeUpdates(IAppUpdateService? updates);

    partial void InitializeCreation();

    /// <summary>The window's glass backdrop and the user's choices for it.</summary>
    public WindowBackdrop Backdrop { get; }

    /// <summary>The icon style the brand row, the window and the taskbar show.</summary>
    public AppIconStyle IconStyle { get; private set; }

    private bool IsBusy => _operation is not null;

    /// <summary>A card over the content asks for a password or for replacing a file.</summary>
    private bool Prompting => PasswordPanel.IsVisible || ReplacePanel.IsVisible;

    /// <summary>Opens an archive and shows its root folder. Failures are shown in the window.</summary>
    public Task OpenArchiveAsync(string path) => OpenAsync(path, password: null);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled)
            return;

        if (e.KeyModifiers == KeyModifiers.Control && e.Key == Key.O && OpenButton.IsEnabled)
        {
            e.Handled = true;
            _ = ShowFailuresAsync(PickArchiveAsync, "Can't show the open dialog");
        }
        else if (e.KeyModifiers == KeyModifiers.Control && e.Key == Key.N && NewArchiveButton.IsEnabled && !Drafting)
        {
            e.Handled = true;
            StartDraft(method: NavigationMethod.Tab);
        }
        else if (e.KeyModifiers == KeyModifiers.Control && e.Key == Key.T && TestButton.IsEnabled)
        {
            e.Handled = true;
            _ = TestArchiveAsync();
        }
        else if (e.KeyModifiers == KeyModifiers.Control && e.Key == Key.F && SearchBox.IsEnabled)
        {
            e.Handled = true;
            SearchBox.Focus();
            SearchBox.SelectAll();
        }
        else if (!Drafting && ((e.KeyModifiers == KeyModifiers.Alt && e.Key == Key.Up) ||
                 (e.KeyModifiers == KeyModifiers.None && e.Key == Key.Back && e.Source is not TextBox)))
        {
            e.Handled = true;
            GoUp(NavigationMethod.Tab);
        }
        else if (e.KeyModifiers == KeyModifiers.None && e.Key == Key.Escape)
        {
            if (ReplacePanel.IsVisible)
                CancelReplace();
            else if (PasswordPanel.IsVisible)
                CancelPassword();
            // Esc in Save as does not throw the list away.
            else if (Drafting && !IsBusy && e.Source is not TextBox)
                CloseDraft(NavigationMethod.Tab);
            else
                return;
            e.Handled = true;
        }
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        // Let the service stop and remove its unfinished output before the process exits.
        if (IsBusy)
        {
            e.Cancel = true;
            _closeWhenIdle = true;
            CancelOperation();
        }
        base.OnClosing(e);
    }

    private async Task OpenAsync(string path, string? password)
    {
        if (IsBusy)
            return;

        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(path);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            CloseArchive();
            SetStatus($"Can't open {path}: {ex.Message}", StatusKind.Error);
            return;
        }

        var name = Path.GetFileName(fullPath);
        if (password is null)
            CloseArchive();
        var token = BeginOperation($"Opening {name}…");
        try
        {
            var contents = await _service.OpenAsync(fullPath, password, token);
            var root = await Task.Run(() => ArchiveNode.Build(contents.Entries), token);
            ShowArchive(contents, root, password);
        }
        catch (ArchivePasswordException ex)
        {
            Title = $"{name} - NoZip";
            RequestPassword(name, "Enter the password to open this archive.",
                password is null ? null : ex.Message, retry => OpenAsync(fullPath, retry));
        }
        catch (OperationCanceledException)
        {
            EndPasswordRetry();
            SetStatus("");
        }
        catch (Exception ex)
        {
            EndPasswordRetry();
            SetStatus($"Can't open {name}: {ex.Message}", StatusKind.Error);
        }
        finally
        {
            EndOperation();
        }
    }

    private void ShowArchive(ArchiveContents contents, ArchiveNode root, string? password)
    {
        EndDraft();
        _contents = contents;
        _password = password;
        HidePasswordPrompt();
        Title = $"{Path.GetFileName(contents.Path)} - NoZip";
        DestinationBox.Text = DefaultDestination(contents.Path, root);
        Navigate(root);
        _summary = $"{contents.Format}{ColumnGap}{Format.Count(root.FileCount, "file")}";
        if (root.Size > 0)
            _summary += $"{ColumnGap}{Format.Size(root.Size)}";
        SetStatus("");
        FocusEntries(null, NavigationMethod.Unspecified);
    }

    private void CloseArchive()
    {
        _contents = null;
        _folder = null;
        _password = null;
        _outputFolder = null;
        _summary = "";
        HidePasswordPrompt();
        Title = Drafting ? "New archive - NoZip" : "NoZip";
        SearchBox.Text = string.Empty;
        DestinationBox.Text = string.Empty;
        EntryList.ItemsSource = null;
        Breadcrumbs.ItemsSource = null;
        SetStatus("");
        UpdateCommands();
    }

    /// <summary>Single files are extracted beside the archive; everything else goes to a folder named after it.</summary>
    private static string DefaultDestination(string archivePath, ArchiveNode root)
    {
        var directory = Path.GetDirectoryName(archivePath) ?? "";
        if (root.Children is [{ IsDirectory: false }])
            return directory;
        var name = Path.GetFileNameWithoutExtension(archivePath);
        if (name.EndsWith(".tar", StringComparison.OrdinalIgnoreCase))
            name = name[..^4];
        return Path.Combine(directory, name.Length > 0 ? name : "extracted");
    }

    /// <summary>Shows a folder and returns the row for <paramref name="select"/>, which is selected.</summary>
    private EntryRow? Navigate(ArchiveNode folder, ArchiveNode? select = null)
    {
        _folder = folder;
        if (!string.IsNullOrEmpty(SearchBox.Text))
            SearchBox.Text = string.Empty;
        else
            RefreshEntries();

        var path = folder.AncestorsAndSelf().ToArray();
        Breadcrumbs.ItemsSource = path
            .Select((node, index) => new Crumb(node, index == 0 ? Path.GetFileName(_contents!.Path) : node.Name,
                isFirst: index == 0, isLast: index == path.Length - 1))
            .ToArray();
        Dispatcher.UIThread.Post(() => BreadcrumbScroller.ScrollToEnd(), DispatcherPriority.Loaded);

        var selected = select is null ? null : (EntryList.ItemsSource as IReadOnlyList<EntryRow>)?.FirstOrDefault(row => row.Node == select);
        if (selected is not null)
            EntryList.SelectedItem = selected;
        UpdateCommands();
        return selected;
    }

    /// <summary>
    /// Keeps keyboard focus in the list after its rows are replaced. Rows are created during layout,
    /// so focus moves after layout; an empty folder focuses Up (or Open at the root) instead.
    /// </summary>
    private void FocusEntries(EntryRow? row, NavigationMethod method)
    {
        Dispatcher.UIThread.Post(() =>
        {
            var index = row is null ? 0 : EntryList.Items.IndexOf(row);
            if (index >= 0 && index < EntryList.ItemCount)
            {
                EntryList.ScrollIntoView(index);
                if (EntryList.ContainerFromIndex(index)?.Focus(method) == true)
                    return;
            }
            (UpButton.IsEnabled ? UpButton : OpenButton).Focus(method);
        }, DispatcherPriority.Loaded);
    }

    private void RefreshEntries()
    {
        if (_folder is null)
        {
            EntryList.ItemsSource = null;
            UpdateCommands();
            return;
        }

        var query = SearchBox.Text?.Trim();
        var searching = !string.IsNullOrEmpty(query);
        var nodes = searching ? _folder.Search(query!) : _folder.Children;
        var rows = nodes.Select(node => new EntryRow(node, showPath: searching)).ToList();
        rows.Sort(CompareRows);
        EntryList.ItemsSource = rows;
        UpdateCommands();
    }

    private int CompareRows(EntryRow a, EntryRow b)
    {
        // Folders stay first in either direction, as in most file managers.
        if (a.IsDirectory != b.IsDirectory)
            return a.IsDirectory ? -1 : 1;
        var result = _sortColumn switch
        {
            SortColumn.Size => a.Node.Size.CompareTo(b.Node.Size),
            SortColumn.Packed => a.Node.PackedSize.CompareTo(b.Node.PackedSize),
            SortColumn.Modified => Nullable.Compare(a.Node.Modified, b.Node.Modified),
            _ => 0
        };
        if (result == 0)
            result = CultureInfo.CurrentCulture.CompareInfo.Compare(a.Name, b.Name, NameCompareOptions);
        return _sortDescending ? -result : result;
    }

    private void SortBy(SortColumn column)
    {
        _sortDescending = column == _sortColumn && !_sortDescending;
        _sortColumn = column;
        UpdateSortIcons();
        var selected = EntryList.SelectedItems?.OfType<EntryRow>().Select(row => row.Node).ToHashSet() ?? [];
        RefreshEntries();
        if (selected.Count > 0 && EntryList.ItemsSource is IReadOnlyList<EntryRow> rows)
        {
            foreach (var row in rows.Where(row => selected.Contains(row.Node)))
                EntryList.SelectedItems!.Add(row);
        }
    }

    private void UpdateSortIcons()
    {
        var chevron = (Geometry)this.FindResource(_sortDescending ? "IconChevronDown" : "IconChevronUp")!;
        foreach (var (column, (header, icon)) in _sortHeaders)
        {
            header.Classes.Set("active", column == _sortColumn);
            icon.IsVisible = column == _sortColumn;
            icon.Data = chevron;
        }
    }

    private void GoUp(NavigationMethod method)
    {
        if (_folder?.Parent is not { } parent)
            return;
        FocusEntries(Navigate(parent, select: _folder), method);
    }

    private void OpenFolder(EntryRow row, NavigationMethod method)
    {
        if (!row.IsDirectory)
            return;
        Navigate(row.Node);
        FocusEntries(null, method);
    }

    private void OpenSelectedFolder(NavigationMethod method)
    {
        if (EntryList.SelectedItems is { Count: 1 } && EntryList.SelectedItem is EntryRow row)
            OpenFolder(row, method);
    }

    // The brand row moves the window as its title bar does; a double click maximizes or restores it.
    private void OnBrandPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            return;
        if (e.ClickCount == 2)
            WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        else
            BeginMoveDrag(e);
        e.Handled = true;
    }

    // A chosen swatch is saved first and then shown in the brand row, the window and the taskbar. When it cannot be
    // saved, the previous style stays chosen and one line under the row says so until a save succeeds.
    private void ChooseIconStyle(AppIconStyle style)
    {
        if (_showingIconStyle || style == IconStyle)
            return;
        var saved = _iconSettings?.Save(style) ?? true;
        IconSaveError.IsVisible = !saved;
        if (!saved)
        {
            // Choose the previous swatch again once the radio group has settled on this one.
            Dispatcher.UIThread.Post(() => ShowIconStyle(IconStyle));
            return;
        }
        ShowIconStyle(style);
    }

    // The brand row and the swatches show each style's frame for their size at the window's scaling, not the largest
    // frame scaled down.
    private void ShowIconImages()
    {
        BrandIcon.Source = IconAssets.GetBitmap(IconStyle, BrandIcon.Width, RenderScaling);
        foreach (var (style, choice) in _iconChoices)
            if (choice.Content is Image image)
                image.Source = IconAssets.GetBitmap(style, image.Width, RenderScaling);
    }

    private void ShowIconStyle(AppIconStyle style)
    {
        IconStyle = style;
        Icon = IconAssets.GetWindowIcon(style);
        ShowIconImages();
        var choice = _iconChoices[style];
        _showingIconStyle = true;
        try
        {
            choice.IsChecked = true;
        }
        finally
        {
            _showingIconStyle = false;
        }
        KeyboardNavigation.SetTabOnceActiveElement(IconChoices, choice);
    }

    // The arrow keys move to the previous or next swatch, around the ends, and choose it.
    private void OnIconChoicesKeyDown(object? sender, KeyEventArgs e)
    {
        var step = e.Key switch
        {
            Key.Left or Key.Up => -1,
            Key.Right or Key.Down => 1,
            _ => 0
        };
        if (step == 0 || e.KeyModifiers != KeyModifiers.None)
            return;
        var styles = AppIconStyles.All.ToList();
        var from = Math.Max(0, styles.FindIndex(style => _iconChoices[style].IsFocused));
        var next = _iconChoices[styles[(from + step + styles.Count) % styles.Count]];
        next.Focus(NavigationMethod.Directional);
        next.IsChecked = true;
        e.Handled = true;
    }

    private void OnBreadcrumbClick(object? sender, RoutedEventArgs e)
    {
        if (e.Source is Control { DataContext: Crumb crumb } && crumb.Folder != _folder)
        {
            var child = _folder?.AncestorsAndSelf().SkipWhile(node => node != crumb.Folder).Skip(1).FirstOrDefault();
            FocusEntries(Navigate(crumb.Folder, select: child), NavigationMethod.Unspecified);
        }
        e.Handled = true;
    }

    private void OnEntryListKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.None)
        {
            OpenSelectedFolder(NavigationMethod.Tab);
            e.Handled = true;
        }
    }

    private void OnEntryListPreviewKeyDown(object? sender, KeyEventArgs e)
    {
        // A focused but unselected row (after opening a folder) is selected by the first arrow key
        // or Space, instead of the list moving past it.
        if (e.KeyModifiers == KeyModifiers.None && e.Key is Key.Up or Key.Down or Key.Space &&
            (e.Source as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true) is { IsSelected: false, DataContext: EntryRow row } &&
            (e.Key == Key.Space || EntryList.SelectedItems?.Count == 0))
        {
            EntryList.SelectedItem = row;
            e.Handled = true;
        }
    }

    private void OnEntryDoubleTapped(object? sender, TappedEventArgs e)
    {
        // Files are never launched from an archive; double-click only opens folders.
        if ((e.Source as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true)?.DataContext is EntryRow row)
            OpenFolder(row, NavigationMethod.Unspecified);
    }

    private void OnSearchKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers != KeyModifiers.None)
            return;
        if (e.Key == Key.Escape && !string.IsNullOrEmpty(SearchBox.Text))
        {
            SearchBox.Text = string.Empty;
            e.Handled = true;
        }
        else if (e.Key is Key.Down or Key.Enter && EntryList.ItemCount > 0)
        {
            FocusEntries(EntryList.SelectedItem as EntryRow, NavigationMethod.Tab);
            e.Handled = true;
        }
    }

    private void UpdateMenu()
    {
        var selected = EntryList.SelectedItems?.Count ?? 0;
        OpenFolderMenuItem.IsEnabled = selected == 1 && EntryList.SelectedItem is EntryRow { IsDirectory: true };
        ExtractSelectedMenuItem.IsEnabled = ExtractSelectedButton.IsEnabled;
        TestMenuItem.IsEnabled = TestButton.IsEnabled;
        SelectAllMenuItem.IsEnabled = EntryList.ItemCount > 0;
    }

    private async Task ExtractAsync(bool selectedOnly)
    {
        if (_contents is null || IsBusy || PasswordPanel.IsVisible)
            return;

        IReadOnlyList<string>? keys = null;
        if (selectedOnly)
        {
            keys = EntryList.SelectedItems?.OfType<EntryRow>().Select(row => row.Node.SelectionKey).Distinct().ToArray() ?? [];
            if (keys.Count == 0)
                return;
        }

        var destination = DestinationBox.Text?.Trim() ?? "";
        if (!Path.IsPathFullyQualified(destination))
        {
            SetStatus("Enter a full destination folder path, or choose one with Browse.", StatusKind.Error);
            DestinationBox.Focus();
            return;
        }

        var overwrite = OverwriteCheckBox.IsChecked == true ? OverwritePolicy.Overwrite : OverwritePolicy.Skip;
        await RunExtractionAsync(new ExtractionRequest(_contents.Path, destination, keys, _password, overwrite));
    }

    private async Task RunExtractionAsync(ExtractionRequest request)
    {
        var token = BeginOperation("Preparing to extract…");
        var progress = new Progress<ExtractionProgress>(report =>
        {
            if (_operation?.Token == token && !token.IsCancellationRequested)
                ShowProgress("Extracting", report.Entry, report.BytesWritten, report.TotalBytes, report.FilesCompleted, report.TotalFiles);
        });
        try
        {
            var result = await _service.ExtractAsync(request, progress, token);
            _password = request.Password;
            HidePasswordPrompt();
            _outputFolder = ExistingFolder(result.Destination);
            SetStatus(Describe(result), result.ExtractedFiles > 0 ? StatusKind.Success : StatusKind.Done,
                tip: result.Destination);
        }
        catch (ArchivePasswordException ex)
        {
            RequestPassword(Path.GetFileName(request.ArchivePath), "Enter the password to extract these files.",
                request.Password is null ? null : ex.Message,
                retry => RunExtractionAsync(request with { Password = retry }));
        }
        catch (OperationCanceledException)
        {
            EndPasswordRetry();
            _outputFolder = ExistingFolder(request.Destination);
            SetStatus("Extraction canceled. Files finished before canceling were kept.");
        }
        catch (Exception ex)
        {
            EndPasswordRetry();
            _outputFolder = ExistingFolder(request.Destination);
            SetStatus($"Extraction failed: {ex.Message}", StatusKind.Error);
        }
        finally
        {
            EndOperation();
        }
    }

    /// <summary>Shows a task's progress by bytes, or by files when the size is unknown, and the entry at hand.</summary>
    private void ShowProgress(string verb, string entry, long bytesDone, long totalBytes, int filesDone, int totalFiles)
    {
        if (totalBytes > 0)
        {
            OperationProgress.IsIndeterminate = false;
            OperationProgress.Maximum = totalBytes;
            OperationProgress.Value = Math.Min(bytesDone, totalBytes);
        }
        else if (totalFiles > 0)
        {
            OperationProgress.IsIndeterminate = false;
            OperationProgress.Maximum = totalFiles;
            OperationProgress.Value = Math.Min(filesDone, totalFiles);
        }
        if (!string.IsNullOrEmpty(entry))
            SummaryText.Text = $"{verb} {entry}";
    }

    /// <summary>A short result: the count and the destination folder name (the full path is in the tooltip).</summary>
    private static string Describe(ExtractionResult result)
    {
        var parts = new List<string>();
        if (result.ExtractedFiles > 0)
            parts.Add($"Extracted {Format.Count(result.ExtractedFiles, "file")} to “{FolderName(result.Destination)}”.");
        else if (result.SkippedFiles + result.SkippedLinks > 0)
            parts.Add("Nothing extracted.");
        else
            return "No files to extract.";
        if (result.SkippedFiles > 0)
            parts.Add(result.SkippedFiles == 1
                ? "1 existing file was skipped."
                : $"{Format.Count(result.SkippedFiles, "existing file")} were skipped.");
        if (result.SkippedLinks > 0)
            parts.Add(result.SkippedLinks == 1
                ? "1 link was not extracted."
                : $"{Format.Count(result.SkippedLinks, "link")} were not extracted.");
        return string.Join(" ", parts);
    }

    private static string FolderName(string path)
    {
        var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
        return name.Length > 0 ? name : path;
    }

    private static string? ExistingFolder(string path)
    {
        try
        {
            var fullPath = Path.GetFullPath(path);
            return Directory.Exists(fullPath) ? fullPath : null;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    /// <summary>
    /// Shows the password card. The status line keeps the same message for assistive technology and
    /// tests; the banner stays hidden while the card is open.
    /// </summary>
    private void RequestPassword(string archiveName, string hint, string? error, Func<string, Task> retry)
    {
        _passwordRetry = retry;
        PasswordTitle.Text = archiveName;
        PasswordHint.Text = hint;
        PasswordError.Text = error ?? "";
        PasswordError.IsVisible = error is not null;
        PasswordBox.Text = string.Empty;
        PasswordPanel.IsVisible = true;
        SetStatus(error ?? hint, error is null ? StatusKind.Normal : StatusKind.Error);
        UpdateCommands();
        Dispatcher.UIThread.Post(() => PasswordBox.Focus(), DispatcherPriority.Loaded);
    }

    private async Task SubmitPasswordAsync()
    {
        if (_passwordRetry is not { } retry || IsBusy)
            return;
        var password = PasswordBox.Text;
        if (string.IsNullOrEmpty(password))
        {
            PasswordBox.Focus();
            return;
        }
        PasswordBox.Text = string.Empty;
        await retry(password);
    }

    private void CancelPassword()
    {
        if (IsBusy)
            return;
        HidePasswordPrompt();
        SetStatus("");
        UpdateCommands();
        if (Drafting)
        {
            Title = "New archive - NoZip";
            FocusSources(NavigationMethod.Tab);
            return;
        }
        if (_contents is null)
            Title = "NoZip";
        if (_contents is not null)
            FocusEntries(EntryList.SelectedItem as EntryRow, NavigationMethod.Tab);
        else
            OpenButton.Focus();
    }

    /// <summary>
    /// Ends the password card of a retry that was canceled or failed for another reason, so its outcome shows in the
    /// banner; a wrong password asks again instead.
    /// </summary>
    private void EndPasswordRetry()
    {
        if (!PasswordPanel.IsVisible)
            return;
        HidePasswordPrompt();
        if (_contents is null)
            Title = Drafting ? "New archive - NoZip" : "NoZip";
    }

    private void HidePasswordPrompt()
    {
        _passwordRetry = null;
        PasswordBox.Text = string.Empty;
        PasswordError.Text = string.Empty;
        PasswordPanel.IsVisible = false;
    }

    private void OnPasswordKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.None)
        {
            e.Handled = true;
            _ = SubmitPasswordAsync();
        }
    }

    /// <summary>Holds back an update's restart while a task runs (MainWindow.Updates.cs).</summary>
    partial void BlockRestart(bool blocked);

    private CancellationToken BeginOperation(string activity)
    {
        // Disabled controls lose focus, so remember it and give it back when the operation ends.
        _focusBeforeOperation = FocusManager?.GetFocusedElement() as Control;
        _focusWasVisible = _focusBeforeOperation?.Classes.Contains(":focus-visible") == true;
        _operation = new CancellationTokenSource();
        BlockRestart(true);
        _outputFolder = null;
        if (!PasswordPanel.IsVisible)
            SetStatus("");
        SummaryText.Text = activity;
        OperationProgress.IsIndeterminate = true;
        OperationProgress.Value = 0;
        OperationProgress.IsVisible = true;
        CancelButton.IsEnabled = true;
        CancelButton.IsVisible = true;
        UpdateCommands();
        return _operation.Token;
    }

    private void EndOperation()
    {
        _operation?.Dispose();
        _operation = null;
        BlockRestart(false);
        OperationProgress.IsVisible = false;
        CancelButton.IsVisible = false;
        UpdateCommands();
        if (_closeWhenIdle)
        {
            Close();
            return;
        }
        if (FocusManager?.GetFocusedElement() is null)
        {
            var method = _focusWasVisible ? NavigationMethod.Tab : NavigationMethod.Unspecified;
            if (_focusBeforeOperation is not { IsEffectivelyEnabled: true, IsEffectivelyVisible: true } previous || !previous.Focus(method))
            {
                if (Drafting)
                    FocusSources(method);
                else if (_contents is not null)
                    FocusEntries(EntryList.SelectedItem as EntryRow, method);
                else
                    OpenButton.Focus(method);
            }
        }
        _focusBeforeOperation = null;
    }

    private void CancelOperation()
    {
        if (_operation is not { IsCancellationRequested: false } operation)
            return;
        operation.Cancel();
        CancelButton.IsEnabled = false;
        SummaryText.Text = "Canceling…";
    }

    private void SetStatus(string text, StatusKind kind = StatusKind.Normal, string? tip = null)
    {
        StatusText.Text = text;
        ToolTip.SetTip(StatusText, string.IsNullOrEmpty(text) ? null : tip ?? text);
        // "success" marks any finished extraction for automation; only one that wrote files shows a check.
        StatusText.Classes.Set("error", kind == StatusKind.Error);
        StatusText.Classes.Set("success", kind is StatusKind.Success or StatusKind.Done);
        StatusBanner.Classes.Set("error", kind == StatusKind.Error);
        StatusBanner.Classes.Set("success", kind == StatusKind.Success);
        StatusIcon.Data = (Geometry)this.FindResource(kind switch
        {
            StatusKind.Error => "IconError",
            StatusKind.Success => "IconCheckCircle",
            _ => "IconInfo"
        })!;
        StatusBanner.IsVisible = text.Length > 0 && !Prompting;
    }

    private void DismissStatus()
    {
        _outputFolder = null;
        SetStatus("");
        UpdateCommands();
        if (Drafting)
            FocusSources(NavigationMethod.Tab);
        else if (_contents is not null)
            FocusEntries(EntryList.SelectedItem as EntryRow, NavigationMethod.Tab);
    }

    private void UpdateCommands()
    {
        var busy = IsBusy;
        var open = _contents is not null;
        var drafting = Drafting;
        // A new archive covers an open archive's list and footer; the archive stays loaded underneath.
        var browsing = open && !drafting;
        var prompting = Prompting;
        var selected = EntryList.SelectedItems?.Count ?? 0;
        var count = EntryList.ItemCount;
        var query = SearchBox.Text?.Trim() ?? "";

        // With nothing open, Open is the one primary action; otherwise Extract all or Create is.
        OpenButton.IsEnabled = !busy && !ReplacePanel.IsVisible;
        OpenButton.Classes.Set("primary", !open && !drafting && !prompting);
        OpenButton.Classes.Set("push", open || drafting || prompting);
        SortNameButton.IsEnabled = SortSizeButton.IsEnabled = SortPackedButton.IsEnabled = SortModifiedButton.IsEnabled = browsing;
        UpButton.IsEnabled = browsing && _folder?.Parent is not null;
        SearchBox.IsEnabled = browsing;
        ListHeader.IsVisible = browsing;
        EntryList.IsVisible = !drafting;
        Footer.IsVisible = browsing || drafting || (busy && !prompting);
        // A pending password retry keeps the destination and options it was started with.
        DestinationBox.IsEnabled = BrowseButton.IsEnabled = OverwriteCheckBox.IsEnabled = browsing && !busy && !prompting;
        ExtractAllButton.IsEnabled = TestButton.IsEnabled = browsing && !busy && !prompting;
        ExtractSelectedButton.IsEnabled = browsing && !busy && !prompting && selected > 0;
        PasswordBox.IsEnabled = PasswordSubmitButton.IsEnabled = PasswordCancelButton.IsEnabled = !busy;
        OpenFolderButton.IsVisible = !busy && _outputFolder is not null;
        StatusBanner.IsVisible = !string.IsNullOrEmpty(StatusText.Text) && !prompting;
        PasswordScrim.IsVisible = (PasswordPanel.IsVisible && (open || drafting)) || ReplacePanel.IsVisible;
        UpdateDraftCommands(busy, prompting);

        if (!busy)
        {
            var scope = query.Length > 0 ? Format.Count(count, "result") : _summary;
            SummaryText.Text = drafting ? DraftSummary() : !open ? "" : selected > 0 ? $"{scope}{ColumnGap}{selected:N0} selected" : scope;
        }

        var empty =
            prompting || busy ? "" :
            drafting ? (SourceList.ItemCount > 0 ? "" : "Add files or folders, or drop them here") :
            open && count > 0 ? "" :
            !open ? "Drop an archive to open it" :
            query.Length > 0 ? "No results" :
            "This folder is empty";
        EmptyStateText.Text = empty;
        EmptyStateText.IsVisible = empty.Length > 0;
        DropZone.IsVisible = !busy && !prompting && (drafting ? SourceList.ItemCount == 0 : !open);
    }

    private async Task PickArchiveAsync()
    {
        if (IsBusy)
            return;
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Open archive",
            AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType("Archives") { Patterns = ArchivePatterns }, FilePickerFileTypes.All]
        });
        if (files.FirstOrDefault()?.TryGetLocalPath() is { } path)
            await OpenArchiveAsync(path);
    }

    private async Task BrowseDestinationAsync()
    {
        var options = new FolderPickerOpenOptions { Title = "Choose destination folder" };
        if (ExistingParent(DestinationBox.Text) is { } start)
            options.SuggestedStartLocation = await StorageProvider.TryGetFolderFromPathAsync(start);
        var folders = await StorageProvider.OpenFolderPickerAsync(options);
        if (folders.FirstOrDefault()?.TryGetLocalPath() is { } path)
            DestinationBox.Text = path;
    }

    private static string? ExistingParent(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path))
            return null;
        for (var current = path.Trim(); !string.IsNullOrEmpty(current); current = Path.GetDirectoryName(current))
        {
            if (Directory.Exists(current))
                return current;
        }
        return null;
    }

    private async Task OpenOutputFolderAsync()
    {
        if (_outputFolder is not { } folder)
            return;
        if (!Directory.Exists(folder))
        {
            _outputFolder = null;
            SetStatus("The destination folder no longer exists.", StatusKind.Error);
            UpdateCommands();
            return;
        }
        if (!await Launcher.LaunchDirectoryInfoAsync(new DirectoryInfo(folder)))
            SetStatus("Can't open the destination folder.", StatusKind.Error);
    }

    private void OnDragOver(object? sender, DragEventArgs e)
    {
        var accept = !IsBusy && !ReplacePanel.IsVisible && e.DataTransfer.Contains(DataFormat.File);
        e.DragEffects = accept ? DragDropEffects.Copy : DragDropEffects.None;
        if (accept && !DropOverlay.IsVisible)
            DropOverlayText.Text = DropPrompt(e.DataTransfer);
        DropOverlay.IsVisible = accept;
        e.Handled = true;
    }

    // One file opens, as before; a folder or several items start a new archive, and a new archive adds every drop.
    private async void OnDrop(object? sender, DragEventArgs e)
    {
        DropOverlay.IsVisible = false;
        e.Handled = true;
        if (IsBusy || ReplacePanel.IsVisible)
            return;
        IStorageItem[] items;
        try
        {
            items = e.DataTransfer.TryGetFiles()?.ToArray() ?? [];
        }
        catch (Exception ex)
        {
            // Data another app could not hand over is a failed drop, not a failed app.
            SetStatus($"Can't read the dropped items: {ex.Message}", StatusKind.Error);
            return;
        }
        var paths = items.Select(item => item.TryGetLocalPath()).OfType<string>().ToArray();
        if (paths.Length == 0)
            return;
        if (Drafting || StartsDraft(items))
        {
            // Like opening a dropped archive, starting a new one leaves a pending password prompt.
            if (PasswordPanel.IsVisible)
                CancelPassword();
            StartDraft(paths);
        }
        else
            await OpenArchiveAsync(paths[0]);
    }

    /// <summary>Shows a failed platform call (file dialog, launcher) instead of ending the app.</summary>
    private async Task ShowFailuresAsync(Func<Task> action, string failure)
    {
        try
        {
            await action();
        }
        catch (Exception ex)
        {
            SetStatus($"{failure}: {ex.Message}", StatusKind.Error);
        }
    }

    private static CompareOptions GetNameCompareOptions()
    {
        // Natural order ("file2" before "file10") where the globalization library supports it.
        const CompareOptions natural = CompareOptions.IgnoreCase | CompareOptions.NumericOrdering;
        try
        {
            CultureInfo.CurrentCulture.CompareInfo.Compare("a2", "a10", natural);
            return natural;
        }
        catch (Exception ex) when (ex is ArgumentException or PlatformNotSupportedException)
        {
            return CompareOptions.IgnoreCase;
        }
    }
}
