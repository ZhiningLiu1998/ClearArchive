using System.IO.Compression;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LarryZip.Core;
using Xunit;
using static LarryZip.App.Tests.UiDriver;

namespace LarryZip.App.Tests;

public sealed class ArchiveWindowTests
{
    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EmptyWindowMakesOpeningAvailableAndExtractionUnavailable(bool dark)
    {
        await InWindow(new TestArchiveService(), window =>
        {
            SetTheme(window, dark);
            Assert.True(Control<Button>(window, "OpenButton").IsEffectivelyEnabled);
            Assert.False(Control<Button>(window, "ExtractAllButton").IsEffectivelyEnabled);
            Assert.False(Control<Button>(window, "ExtractSelectedButton").IsEffectivelyEnabled);
            Assert.Empty(Control<ListBox>(window, "EntryList").Items);
            Assert.False(Control<CheckBox>(window, "OverwriteCheckBox").IsChecked);
            AssertBrandRow(window);
            Capture(window, dark ? "empty-dark" : "empty");
            return Task.CompletedTask;
        });
    }

    [AvaloniaFact]
    public async Task KeyboardNavigationEntersImplicitFoldersAndReturnsToRoot()
    {
        using var fixture = new ArchiveFixture();
        await InWindow(new TestArchiveService(), async window =>
        {
            await window.OpenArchiveAsync(fixture.ArchivePath);
            Assert.Equal(3, Control<ListBox>(window, "EntryList").Items.Count);
            Click(window, Row(window, "documents"));
            Press(window, PhysicalKey.Enter);
            await Until(() => Control<Button>(window, "UpButton").IsEffectivelyEnabled, "Entering a folder did not enable Up.");
            Assert.NotNull(Row(window, "notes.txt"));
            Assert.NotNull(Row(window, "nested"));
            Capture(window, "folder-navigation");

            Click(window, Row(window, "nested"));
            Press(window, PhysicalKey.Enter);
            await Until(() => HasText(Control<ListBox>(window, "EntryList"), "report.csv"),
                "The nested folder did not open.");
            Capture(window, "nested-folder-navigation");
            Press(window, PhysicalKey.Backspace);
            await Until(() => HasText(Control<ListBox>(window, "EntryList"), "notes.txt"),
                "The nested folder did not return to its parent.");
            Press(window, PhysicalKey.Backspace);
            await Until(() => !Control<Button>(window, "UpButton").IsEffectivelyEnabled, "Backspace did not return to the root.");
            Assert.NotNull(Row(window, "readme.txt"));
            Assert.Equal("documents", Assert.IsType<EntryRow>(Control<ListBox>(window, "EntryList").SelectedItem).Name);
            Press(window, PhysicalKey.Enter);
            await Until(() => Control<Button>(window, "UpButton").IsEffectivelyEnabled, "The returned folder lost keyboard focus.");
            Press(window, PhysicalKey.ArrowUp, RawInputModifiers.Alt);
            await Until(() => !Control<Button>(window, "UpButton").IsEffectivelyEnabled, "Alt+Up did not return to the root.");
            Assert.Equal("documents", Assert.IsType<EntryRow>(Control<ListBox>(window, "EntryList").SelectedItem).Name);
            Press(window, PhysicalKey.Enter);
            await Until(() => Control<Button>(window, "UpButton").IsEffectivelyEnabled, "Alt+Up did not preserve keyboard focus.");
            Click(window, "UpButton");
            Assert.NotNull(Row(window, "readme.txt"));
            Assert.Equal("documents", Assert.IsType<EntryRow>(Control<ListBox>(window, "EntryList").SelectedItem).Name);
        });
    }

    [AvaloniaFact]
    public async Task SearchFindsNestedEntriesAndClearsStaleSelection()
    {
        using var fixture = new ArchiveFixture();
        await InWindow(new TestArchiveService(), async window =>
        {
            await window.OpenArchiveAsync(fixture.ArchivePath);
            Click(window, Row(window, "readme.txt"));
            Press(window, PhysicalKey.A, RawInputModifiers.Control);
            Assert.Equal(3, Control<ListBox>(window, "EntryList").SelectedItems!.Count);

            Type(window, "SearchBox", "report");
            await Until(() => Control<ListBox>(window, "EntryList").Items.Count == 1, "Search did not find the nested report.");
            Assert.True(HasText(Control<ListBox>(window, "EntryList"), "documents/nested/report.csv"));
            Assert.False(Control<Button>(window, "ExtractSelectedButton").IsEffectivelyEnabled);
            Capture(window, "search");

            Type(window, "SearchBox", "no matching entry");
            Assert.Empty(Control<ListBox>(window, "EntryList").Items);
            Assert.False(Control<Button>(window, "ExtractSelectedButton").IsEffectivelyEnabled);
            Capture(window, "search-empty");

            Type(window, "SearchBox", "");
            Assert.Equal(3, Control<ListBox>(window, "EntryList").Items.Count);
        });
    }

    [AvaloniaFact]
    public async Task SelectedExtractionUsesOnlyTheVisibleSelectedEntryAndDefaultsToSkip()
    {
        using var fixture = new ArchiveFixture();
        var service = new TestArchiveService();
        await InWindow(service, async window =>
        {
            await window.OpenArchiveAsync(fixture.ArchivePath);
            Click(window, Row(window, "readme.txt"));
            Type(window, "DestinationBox", fixture.Destination);
            Click(window, "ExtractSelectedButton");
            await Until(() => service.ExtractionCalls.Count == 1, "Extract selected did not invoke the service.");
            var request = Assert.Single(service.ExtractionCalls);
            Assert.Equal(["readme.txt"], request.SelectedKeys);
            Assert.Equal(OverwritePolicy.Skip, request.Overwrite);
            Assert.Equal(fixture.Destination, request.Destination);
            Assert.Null(request.Password);
        });
    }

    [AvaloniaFact]
    public async Task SortingChangesTheVisibleOrderAndPreservesSelection()
    {
        using var fixture = new ArchiveFixture();
        await InWindow(new TestArchiveService(), async window =>
        {
            await window.OpenArchiveAsync(fixture.ArchivePath);
            Click(window, Row(window, "readme.txt"));
            var list = Control<ListBox>(window, "EntryList");
            Click(window, "SortSizeButton");
            Assert.Equal(["readme.txt", "large.bin"], list.Items.OfType<EntryRow>().Where(row => !row.IsDirectory).Select(row => row.Name));
            Assert.Equal("readme.txt", Assert.IsType<EntryRow>(list.SelectedItem).Name);
            Click(window, "SortSizeButton");
            Assert.Equal(["large.bin", "readme.txt"], list.Items.OfType<EntryRow>().Where(row => !row.IsDirectory).Select(row => row.Name));
            Assert.True(Assert.IsType<EntryRow>(list.Items[0]).IsDirectory);
            Click(window, "SortNameButton");
            Assert.Equal(["large.bin", "readme.txt"], list.Items.OfType<EntryRow>().Where(row => !row.IsDirectory).Select(row => row.Name));
        });
    }

    [AvaloniaTheory]
    [InlineData(false, 480)]
    [InlineData(true, 480)]
    [InlineData(false, 880)]
    [InlineData(true, 880)]
    public async Task RoundedHeaderKeepsItsTopAndBottomHitAreas(bool dark, int width)
    {
        using var fixture = new ArchiveFixture();
        await InWindow(new TestArchiveService(), async window =>
        {
            window.Width = width;
            SetTheme(window, dark);
            await window.OpenArchiveAsync(fixture.ArchivePath);
            Click(window, Row(window, "readme.txt"));
            var header = Control<Button>(window, "SortSizeButton");
            var list = Control<ListBox>(window, "EntryList");
            foreach (var atBottom in new[] { false, true })
            {
                Dispatcher.UIThread.RunJobs();
                var point = header.TranslatePoint(
                    new Point(header.Bounds.Width / 2, atBottom ? header.Bounds.Height - 0.5 : 0.5), window);
                Assert.NotNull(point);
                window.MouseMove(point.Value);
                window.MouseDown(point.Value, MouseButton.Left);
                window.MouseUp(point.Value, MouseButton.Left);
                Assert.Equal(atBottom ? ["large.bin", "readme.txt"] : ["readme.txt", "large.bin"],
                    list.Items.OfType<EntryRow>().Where(row => !row.IsDirectory).Select(row => row.Name));
                Assert.Equal("readme.txt", Assert.IsType<EntryRow>(list.SelectedItem).Name);
            }
            Capture(window, $"rounded-header-{(dark ? "dark" : "light")}-{width}");
        });
    }

    [AvaloniaTheory]
    [InlineData("")]
    [InlineData("relative-folder")]
    public async Task InvalidDestinationShowsHowToFixItWithoutStartingExtraction(string destination)
    {
        using var fixture = new ArchiveFixture();
        var service = new TestArchiveService();
        await InWindow(service, async window =>
        {
            await window.OpenArchiveAsync(fixture.ArchivePath);
            Type(window, "DestinationBox", destination);
            Click(window, "ExtractAllButton");
            Assert.Empty(service.ExtractionCalls);
            Assert.Contains("error", Control<TextBlock>(window, "StatusText").Classes);
            Assert.Contains("destination", Control<TextBlock>(window, "StatusText").Text!, StringComparison.OrdinalIgnoreCase);
        });
    }

    [AvaloniaFact]
    public async Task OpenFailureShowsAnErrorAndAllowsAnotherArchiveToOpen()
    {
        using var fixture = new ArchiveFixture();
        var service = new TestArchiveService
        {
            Open = (_, _, _) => Task.FromException<ArchiveContents>(new InvalidDataException("This is not a supported archive."))
        };
        await InWindow(service, async window =>
        {
            await window.OpenArchiveAsync(fixture.ArchivePath);
            Assert.Contains("error", Control<TextBlock>(window, "StatusText").Classes);
            Assert.Contains("not a supported archive", Control<TextBlock>(window, "StatusText").Text);
            Assert.Contains("not a supported archive", new TextBlockAutomationPeer(Control<TextBlock>(window, "StatusText")).GetName());
            Assert.False(Control<Control>(window, "PasswordPanel").IsEffectivelyVisible);
            Capture(window, "open-error");

            service.Open = (path, _, _) => Task.FromResult(new ArchiveContents(path, TestArchiveService.Entries, "Zip"));
            await window.OpenArchiveAsync(fixture.ArchivePath);
            Assert.Equal(3, Control<ListBox>(window, "EntryList").Items.Count);
            Assert.True(Control<Button>(window, "ExtractAllButton").IsEffectivelyEnabled);
            Assert.DoesNotContain("error", Control<TextBlock>(window, "StatusText").Classes);
        });
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PasswordFailureCanBeRetriedInTheSameWindow(bool dark)
    {
        using var fixture = new ArchiveFixture();
        var service = new TestArchiveService
        {
            Open = (path, password, _) => password == "correct test password"
                ? Task.FromResult(new ArchiveContents(path, TestArchiveService.Entries, "Zip"))
                : Task.FromException<ArchiveContents>(new ArchivePasswordException("The archive password is missing or incorrect."))
        };
        await InWindow(service, async window =>
        {
            SetTheme(window, dark);
            await window.OpenArchiveAsync(fixture.ArchivePath);
            Assert.True(Control<Control>(window, "PasswordPanel").IsEffectivelyVisible);
            await Until(() => Control<TextBox>(window, "PasswordBox").IsFocused,
                "The password field did not receive keyboard focus.");
            Capture(window, dark ? "password-dark" : "password");
            Type(window, "PasswordBox", "wrong test password");
            Click(window, "PasswordSubmitButton");
            await Until(() => service.OpenCalls.Count == 2, "The password was not submitted.");
            Assert.True(Control<Control>(window, "PasswordPanel").IsEffectivelyVisible);
            Assert.Contains("error", Control<TextBlock>(window, "StatusText").Classes);
            Capture(window, dark ? "password-error-dark" : "password-error");

            Type(window, "PasswordBox", "correct test password");
            Click(window, "PasswordSubmitButton");
            await Until(() => Control<ListBox>(window, "EntryList").Items.Count == 3, "A correct password did not open the archive.");
            Assert.False(Control<Control>(window, "PasswordPanel").IsEffectivelyVisible);
            Assert.Equal("correct test password", service.OpenCalls[^1].Password);
            Assert.True(string.IsNullOrEmpty(Control<TextBox>(window, "PasswordBox").Text));
        });
    }

    [AvaloniaFact]
    public async Task CancellingAPasswordPromptReturnsToAnUsableWindow()
    {
        using var fixture = new ArchiveFixture();
        var service = new TestArchiveService
        {
            Open = (_, _, _) => Task.FromException<ArchiveContents>(new ArchivePasswordException("A password is required."))
        };
        await InWindow(service, async window =>
        {
            await window.OpenArchiveAsync(fixture.ArchivePath);
            Type(window, "PasswordBox", "temporary test value");
            Click(window, "PasswordCancelButton");
            Assert.False(Control<Control>(window, "PasswordPanel").IsEffectivelyVisible);
            Assert.True(Control<Button>(window, "OpenButton").IsEffectivelyEnabled);
            Assert.Single(service.OpenCalls);
            Assert.True(string.IsNullOrEmpty(Control<TextBox>(window, "PasswordBox").Text));
        });
    }

    [AvaloniaTheory]
    [InlineData(1000L)]
    [InlineData(0L)]
    public async Task ExtractionReportsProgressAndCancelReachesTheService(long totalBytes)
    {
        using var fixture = new ArchiveFixture();
        var cancelled = false;
        var service = new TestArchiveService
        {
            Extract = async (request, progress, token) =>
            {
                progress?.Report(new ExtractionProgress("large.bin", 250, totalBytes, 1, 2));
                try
                {
                    await Task.Delay(Timeout.Infinite, token);
                    return new ExtractionResult(0, 0, request.Destination);
                }
                finally { cancelled = token.IsCancellationRequested; }
            }
        };
        await InWindow(service, async window =>
        {
            await window.OpenArchiveAsync(fixture.ArchivePath);
            Type(window, "DestinationBox", fixture.Destination);
            Click(window, "ExtractAllButton");
            var progress = Control<ProgressBar>(window, "OperationProgress");
            await Until(
                () => totalBytes == 0 ? progress.Maximum == 2 && progress.Value == 1 : progress.Value > 0 && !progress.IsIndeterminate,
                "Extraction progress was not displayed.");
            Assert.False(progress.IsIndeterminate);
            Assert.InRange(progress.Value / progress.Maximum, totalBytes == 0 ? 0.49 : 0.24, totalBytes == 0 ? 0.51 : 0.26);
            Assert.False(Control<Button>(window, "OpenButton").IsEffectivelyEnabled);
            Capture(window, totalBytes == 0 ? "extracting-file-progress" : "extracting");

            Click(window, "CancelButton");
            await Until(() => cancelled && Control<Button>(window, "OpenButton").IsEffectivelyEnabled, "Cancel did not stop extraction.");
            Assert.Contains("cancel", Control<TextBlock>(window, "StatusText").Text!, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("success", Control<TextBlock>(window, "StatusText").Classes);
        });
    }

    [AvaloniaFact]
    public async Task AnExtractionPasswordRetryPreservesTheRequestedFilesAndDestination()
    {
        using var fixture = new ArchiveFixture();
        var service = new TestArchiveService
        {
            Extract = (request, _, _) => request.Password == "correct extraction password"
                ? Task.FromResult(new ExtractionResult(1, 0, request.Destination))
                : Task.FromException<ExtractionResult>(new ArchivePasswordException("The archive password is incorrect."))
        };
        await InWindow(service, async window =>
        {
            await window.OpenArchiveAsync(fixture.ArchivePath);
            Click(window, Row(window, "readme.txt"));
            Type(window, "DestinationBox", fixture.Destination);
            Click(window, "ExtractSelectedButton");
            await Until(() => Control<Control>(window, "PasswordPanel").IsEffectivelyVisible, "Encrypted extraction did not request a password.");
            Type(window, "PasswordBox", "wrong extraction password");
            Click(window, "PasswordSubmitButton");
            await Until(() => service.ExtractionCalls.Count == 2, "The extraction password was not retried.");
            Assert.True(Control<Control>(window, "PasswordPanel").IsEffectivelyVisible);
            Assert.Contains("error", Control<TextBlock>(window, "StatusText").Classes);

            Type(window, "PasswordBox", "correct extraction password");
            Click(window, "PasswordSubmitButton");
            await Until(() => Control<TextBlock>(window, "StatusText").Classes.Contains("success"), "Correct extraction password did not complete extraction.");
            Assert.Equal(["readme.txt"], service.ExtractionCalls[^1].SelectedKeys);
            Assert.Equal(fixture.Destination, service.ExtractionCalls[^1].Destination);
            Assert.False(Control<Control>(window, "PasswordPanel").IsEffectivelyVisible);
            Assert.True(string.IsNullOrEmpty(Control<TextBox>(window, "PasswordBox").Text));
        });
    }

    [AvaloniaFact]
    public async Task AnExtractionErrorIsActionableAndDoesNotLeaveTheWindowBusy()
    {
        using var fixture = new ArchiveFixture();
        var service = new TestArchiveService
        {
            Extract = (_, _, _) => Task.FromException<ExtractionResult>(new IOException("The destination is not writable."))
        };
        await InWindow(service, async window =>
        {
            await window.OpenArchiveAsync(fixture.ArchivePath);
            Type(window, "DestinationBox", fixture.Destination);
            Click(window, "ExtractAllButton");
            await Until(() => Control<TextBlock>(window, "StatusText").Classes.Contains("error"), "Extraction failure did not show an error.");
            Assert.Contains("destination is not writable", Control<TextBlock>(window, "StatusText").Text);
            Assert.True(Control<Button>(window, "OpenButton").IsEffectivelyEnabled);
            Assert.True(Control<Button>(window, "ExtractAllButton").IsEffectivelyEnabled);
            Assert.False(Control<Control>(window, "PasswordPanel").IsEffectivelyVisible);
            Capture(window, "extraction-error");
        });
    }

    [AvaloniaFact]
    public async Task EmptyZipExtractionReportsNoFilesWithoutOfferingAMissingOutputFolder()
    {
        using var fixture = new ArchiveFixture();
        using (var archive = ZipFile.Open(fixture.ArchivePath, ZipArchiveMode.Update))
            foreach (var entry in archive.Entries.ToArray())
                entry.Delete();

        await InWindow(new ArchiveService(), async window =>
        {
            await window.OpenArchiveAsync(fixture.ArchivePath);
            Assert.Empty(Control<ListBox>(window, "EntryList").Items);
            Assert.False(Control<Button>(window, "ExtractSelectedButton").IsEffectivelyEnabled);
            Type(window, "DestinationBox", fixture.Destination);
            Click(window, "ExtractAllButton");
            await Until(() => Control<TextBlock>(window, "StatusText").Classes.Contains("success"), "Empty ZIP extraction did not finish.");
            Assert.Equal("No files to extract.", Control<TextBlock>(window, "StatusText").Text);
            Assert.False(Directory.Exists(fixture.Destination));
            Assert.False(Control<Button>(window, "OpenFolderButton").IsEffectivelyVisible);
            Assert.True(Control<Button>(window, "ExtractAllButton").IsEffectivelyEnabled);
            Capture(window, "empty-archive");
        });
    }

    [AvaloniaFact]
    public async Task RealZipExtractionSkipsExistingFilesUntilOverwriteIsChosen()
    {
        using var fixture = new ArchiveFixture();
        Directory.CreateDirectory(fixture.Destination);
        var existing = Path.Combine(fixture.Destination, "readme.txt");
        await File.WriteAllTextAsync(existing, "Keep my existing file.");
        await InWindow(new ArchiveService(), async window =>
        {
            await window.OpenArchiveAsync(fixture.ArchivePath);
            Type(window, "DestinationBox", fixture.Destination);
            Click(window, "ExtractAllButton");
            await Until(() => Control<TextBlock>(window, "StatusText").Classes.Contains("success"), "ZIP extraction did not complete.");
            Assert.Equal("Keep my existing file.", await File.ReadAllTextAsync(existing));
            foreach (var (key, content) in fixture.Files.Where(pair => pair.Key != "readme.txt"))
                Assert.Equal(content, await File.ReadAllTextAsync(Path.Combine(fixture.Destination, key)));
            Capture(window, "extracted-skip");

            Click(window, "OverwriteCheckBox");
            Assert.True(Control<CheckBox>(window, "OverwriteCheckBox").IsChecked);
            Click(window, "ExtractAllButton");
            await Until(() => Control<TextBlock>(window, "StatusText").Classes.Contains("success"), "Overwrite extraction did not complete.");
            Assert.Equal(fixture.Files["readme.txt"], await File.ReadAllTextAsync(existing));
        });
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RealZipLinksAreListedButSkippedWithAVisibleNotice(bool onlyLinks)
    {
        using var fixture = new ArchiveFixture();
        var outside = Path.Combine(fixture.Root, "outside.txt");
        await File.WriteAllTextAsync(outside, "Keep the file outside the destination.");
        using (var archive = ZipFile.Open(fixture.ArchivePath, ZipArchiveMode.Update))
        {
            if (onlyLinks)
                foreach (var entry in archive.Entries.ToArray())
                    entry.Delete();
            var link = archive.CreateEntry("external-link");
            link.ExternalAttributes = unchecked((int)0xA1FF0000);
            using var writer = new StreamWriter(link.Open());
            writer.Write("../outside.txt");
        }

        await InWindow(new ArchiveService(), async window =>
        {
            await window.OpenArchiveAsync(fixture.ArchivePath);
            Assert.NotNull(Row(window, "external-link"));
            Type(window, "DestinationBox", fixture.Destination);
            Click(window, "ExtractAllButton");
            await Until(() => Control<TextBlock>(window, "StatusText").Classes.Contains("success"), "Extraction with a link did not finish.");
            Assert.Contains("1 link was not extracted", Control<TextBlock>(window, "StatusText").Text);
            Assert.DoesNotContain("already existed", Control<TextBlock>(window, "StatusText").Text);
            Assert.False(Path.Exists(Path.Combine(fixture.Destination, "external-link")));
            var outputExists = Directory.Exists(fixture.Destination);
            var count = outputExists ? Directory.EnumerateFiles(fixture.Destination, "*", SearchOption.AllDirectories).Count() : 0;
            Assert.Equal(onlyLinks ? 0 : fixture.Files.Count, count);
            if (!onlyLinks)
                foreach (var (key, content) in fixture.Files)
                    Assert.Equal(content, await File.ReadAllTextAsync(Path.Combine(fixture.Destination, key)));
            Assert.Equal("Keep the file outside the destination.", await File.ReadAllTextAsync(outside));
            Capture(window, onlyLinks ? "only-links" : "extracted-skipped-links");
            Assert.Equal(outputExists, Control<Button>(window, "OpenFolderButton").IsEffectivelyVisible);
        });
    }

    [AvaloniaFact]
    public async Task RealZipSearchAndSelectionExtractOnlyTheUnicodeFile()
    {
        using var fixture = new ArchiveFixture();
        await InWindow(new ArchiveService(), async window =>
        {
            await window.OpenArchiveAsync(fixture.ArchivePath);
            Type(window, "SearchBox", "日本語");
            Assert.Single(Control<ListBox>(window, "EntryList").Items);
            Click(window, Row(window, "documents/nested/日本語.txt"));
            Type(window, "DestinationBox", fixture.Destination);
            Click(window, "ExtractSelectedButton");
            await Until(() => Control<TextBlock>(window, "StatusText").Classes.Contains("success"), "Selected extraction did not complete.");
            var output = Assert.Single(Directory.EnumerateFiles(fixture.Destination, "*", SearchOption.AllDirectories));
            Assert.Equal(Path.Combine(fixture.Destination, "documents", "nested", "日本語.txt"), output);
            Assert.Equal(fixture.Files["documents/nested/日本語.txt"], await File.ReadAllTextAsync(output));
        });
    }

    [AvaloniaFact]
    public async Task RealZipFolderSelectionExtractsDescendantsOnly()
    {
        using var fixture = new ArchiveFixture();
        await InWindow(new ArchiveService(), async window =>
        {
            await window.OpenArchiveAsync(fixture.ArchivePath);
            Click(window, Row(window, "documents"));
            Type(window, "DestinationBox", fixture.Destination);
            Click(window, "ExtractSelectedButton");
            await Until(() => Control<TextBlock>(window, "StatusText").Classes.Contains("success"), "Folder extraction did not complete.");
            Assert.False(File.Exists(Path.Combine(fixture.Destination, "readme.txt")));
            Assert.Equal(2, Directory.EnumerateFiles(fixture.Destination, "*", SearchOption.AllDirectories).Count());
            Assert.Equal(fixture.Files["documents/notes.txt"], await File.ReadAllTextAsync(Path.Combine(fixture.Destination, "documents/notes.txt")));
        });
    }

    [AvaloniaTheory]
    [InlineData("zipcrypto.zip")]
    [InlineData("encrypted-headers.7z")]
    public async Task RealEncryptedArchivesCanBeOpenedAndExtractedFromThePasswordPrompt(string name)
    {
        using var fixture = new ArchiveFixture();
        var archive = Path.Combine(AppContext.BaseDirectory, "Fixtures", name);
        await InWindow(new ArchiveService(), async window =>
        {
            await window.OpenArchiveAsync(archive);
            if (Control<Control>(window, "PasswordPanel").IsEffectivelyVisible)
            {
                Type(window, "PasswordBox", "fixture-pass");
                Click(window, "PasswordSubmitButton");
                await Until(() => Control<Button>(window, "ExtractAllButton").IsEffectivelyEnabled, "The encrypted archive did not open with its password.");
            }
            Type(window, "DestinationBox", fixture.Destination);
            Click(window, "ExtractAllButton");
            await Until(
                () => Control<Control>(window, "PasswordPanel").IsEffectivelyVisible ||
                      Control<TextBlock>(window, "StatusText").Classes.Contains("success"),
                "Encrypted extraction neither requested a password nor completed.");
            if (Control<Control>(window, "PasswordPanel").IsEffectivelyVisible)
            {
                Type(window, "PasswordBox", "fixture-pass");
                Click(window, "PasswordSubmitButton");
            }
            await Until(() => Control<TextBlock>(window, "StatusText").Classes.Contains("success"), "Encrypted extraction did not complete with its password.");
            Assert.Equal(3, Directory.EnumerateFiles(fixture.Destination, "*", SearchOption.AllDirectories).Count());
            Assert.Equal("ClearArchive fixture\n", await File.ReadAllTextAsync(Path.Combine(fixture.Destination, "root.txt")));
            Assert.Equal("Second file, Unicode\n", await File.ReadAllTextAsync(Path.Combine(fixture.Destination, "folder", "二.txt")));
        });
    }

    [AvaloniaFact]
    public async Task SmallWindowKeepsEssentialActionsVisibleAndNamed()
    {
        using var fixture = new ArchiveFixture();
        await InWindow(new ArchiveService(), async window =>
        {
            window.Width = window.MinWidth;
            window.Height = window.MinHeight;
            await window.OpenArchiveAsync(fixture.ArchivePath);
            Dispatcher.UIThread.RunJobs();
            foreach (var name in new[] { "OpenButton", "SearchBox", "EntryList", "DestinationBox", "ExtractAllButton", "ExtractSelectedButton" })
            {
                var control = Control<Control>(window, name);
                Assert.True(control.IsEffectivelyVisible, $"{name} is hidden at the minimum window size.");
                Assert.Equal(name, AutomationProperties.GetAutomationId(control));
                Assert.False(string.IsNullOrWhiteSpace(AutomationProperties.GetName(control)), $"{name} has no accessible name.");
                var origin = control.TranslatePoint(new Point(), window)!.Value;
                Assert.InRange(origin.X, 0, window.ClientSize.Width);
                Assert.InRange(origin.Y, 0, window.ClientSize.Height);
                Assert.True(origin.X + control.Bounds.Width <= window.ClientSize.Width + 1, $"{name} is clipped horizontally.");
                Assert.True(origin.Y + control.Bounds.Height <= window.ClientSize.Height + 1, $"{name} is clipped vertically.");
            }
            AssertBrandRow(window);
            Type(window, "SearchBox", "notes");
            Assert.Single(Control<ListBox>(window, "EntryList").Items);
            Capture(window, "small-window");
        });
    }

    [AvaloniaTheory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task UnicodeSelectionAndKeyboardFocusRemainUsableAcrossThemesAndSizes(bool dark, bool small)
    {
        using var fixture = new ArchiveFixture();
        using (var archive = ZipFile.Open(fixture.ArchivePath, ZipArchiveMode.Update))
        {
            foreach (var name in new[] { "résumé.txt", "数据.csv", "release-notes.txt", "manifest.json" })
            {
                using var writer = new StreamWriter(archive.CreateEntry(name).Open());
                writer.Write(name == "manifest.json" ? "{}" : "A small archive entry for visual and keyboard checks.");
            }
        }
        await InWindow(new ArchiveService(), async window =>
        {
            SetTheme(window, dark);
            if (small)
            {
                window.Width = 480;
                window.Height = 380;
            }
            await window.OpenArchiveAsync(fixture.ArchivePath);
            var entries = Control<ListBox>(window, "EntryList");
            Assert.True(entries.Items.Count >= 5);
            // The app-drawn caption leaves fewer visible rows in a small window.
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            entries.ScrollIntoView(Assert.Single(entries.Items.OfType<EntryRow>(), row => row.Name == "résumé.txt"));
            Capture(window, $"browser-{(dark ? "dark" : "light")}-{(small ? "small" : "normal")}-scrolled");
            Click(window, Row(window, "résumé.txt"));
            Press(window, PhysicalKey.ArrowUp);
            Press(window, PhysicalKey.ArrowDown);
            Assert.Equal("résumé.txt", Assert.IsType<EntryRow>(Control<ListBox>(window, "EntryList").SelectedItem).Name);
            FocusByTab(window, Control<ListBox>(window, "EntryList"));
            Assert.True(Control<ListBox>(window, "EntryList").IsKeyboardFocusWithin);
            Assert.True(Control<Button>(window, "ExtractSelectedButton").IsEffectivelyEnabled);
            var name = $"browser-{(dark ? "dark" : "light")}-{(small ? "small" : "normal")}";
            Capture(window, name + "-selection");
            FocusByTab(window, Control<Button>(window, "OpenButton"));
            Capture(window, name + "-toolbar-focus");
            FocusByTab(window, Control<TextBox>(window, "SearchBox"));
            Capture(window, name + "-search-focus");
            FocusByTab(window, Control<TextBox>(window, "DestinationBox"));
            Capture(window, name + "-destination-focus");
            var overwrite = Control<CheckBox>(window, "OverwriteCheckBox");
            FocusByTab(window, overwrite);
            Assert.False(overwrite.IsChecked);
            Press(window, PhysicalKey.Space);
            Assert.True(overwrite.IsChecked);
            Capture(window, name + "-overwrite-focus");
            Press(window, PhysicalKey.Space);
            Assert.False(overwrite.IsChecked);

            var menu = Control<ContextMenu>(window, "EntryMenu");
            menu.Open(Control<ListBox>(window, "EntryList"));
            Assert.True(menu.IsOpen);
            Capture(window, name + "-context-menu");
            menu.Close();
        });
    }

    [AvaloniaFact]
    public async Task ThemeChangesUpdateExistingControlsWithoutResettingTheOpenArchive()
    {
        using var fixture = new ArchiveFixture();
        await InWindow(new ArchiveService(), async window =>
        {
            SetTheme(window, false);
            await window.OpenArchiveAsync(fixture.ArchivePath);
            Type(window, "DestinationBox", fixture.Destination);
            Click(window, Row(window, "readme.txt"));
            var entries = Control<ListBox>(window, "EntryList");
            var selected = entries.SelectedItem;
            var count = entries.ItemCount;
            var open = Control<Button>(window, "OpenButton");
            var search = Control<TextBox>(window, "SearchBox");
            var lightSurface = ColorOf(window.Background);
            // With an archive open, Open is a push button: transparent, so its text and outline carry the theme.
            Assert.Contains("push", open.Classes);
            var lightButtonText = ColorOf(open.Foreground);
            var lightButtonEdge = ColorOf(open.BorderBrush);
            var lightText = ColorOf(search.Foreground);

            SetTheme(window, true);
            Assert.NotEqual(lightSurface, ColorOf(window.Background));
            Assert.NotEqual(lightButtonText, ColorOf(open.Foreground));
            Assert.NotEqual(lightButtonEdge, ColorOf(open.BorderBrush));
            Assert.NotEqual(lightText, ColorOf(search.Foreground));
            Assert.Same(selected, entries.SelectedItem);
            Assert.Equal(count, entries.ItemCount);
            Assert.Equal(fixture.Destination, Control<TextBox>(window, "DestinationBox").Text);
            Assert.True(Control<Button>(window, "ExtractSelectedButton").IsEffectivelyEnabled);
            Capture(window, "live-theme-dark");

            SetTheme(window, false);
            Assert.Equal(lightSurface, ColorOf(window.Background));
            Assert.Equal(lightButtonText, ColorOf(open.Foreground));
            Assert.Equal(lightButtonEdge, ColorOf(open.BorderBrush));
            Assert.Equal(lightText, ColorOf(search.Foreground));
            Assert.Same(selected, entries.SelectedItem);
            Assert.Equal(fixture.Destination, Control<TextBox>(window, "DestinationBox").Text);
            Capture(window, "live-theme-light-restored");
        });

        static Color ColorOf(IBrush? brush) => Assert.IsAssignableFrom<ISolidColorBrush>(brush).Color;
    }

    [AvaloniaFact]
    public async Task FileDragShowsAnAffordanceAndLeavingOrDraggingTextClearsIt()
    {
        await InWindow(new TestArchiveService(), window =>
        {
            var files = new DataTransfer();
            var item = new DataTransferItem();
            // Drag-over only consumes the advertised format; payload resolution belongs to Drop.
            item.Set(DataFormat.File, () => null);
            files.Add(item);
            var position = new Point(window.ClientSize.Width / 2, window.ClientSize.Height / 2);
            var over = new DragEventArgs(DragDrop.DragOverEvent, files, window, position, KeyModifiers.None);
            window.RaiseEvent(over);
            Assert.Equal(DragDropEffects.Copy, over.DragEffects);
            Assert.True(Control<Control>(window, "DropOverlay").IsEffectivelyVisible);
            Capture(window, "file-drag-over");

            window.RaiseEvent(new DragEventArgs(DragDrop.DragLeaveEvent, files, window, position, KeyModifiers.None));
            Assert.False(Control<Control>(window, "DropOverlay").IsEffectivelyVisible);
            var text = new DataTransfer();
            text.Add(DataTransferItem.CreateText("This is text, not an archive file."));
            var invalid = new DragEventArgs(DragDrop.DragOverEvent, text, window, position, KeyModifiers.None);
            window.RaiseEvent(invalid);
            Assert.Equal(DragDropEffects.None, invalid.DragEffects);
            Assert.False(Control<Control>(window, "DropOverlay").IsEffectivelyVisible);
            return Task.CompletedTask;
        });
    }

    private static void FocusByTab(Window window, Control target)
    {
        for (var attempt = 0; attempt < 40; attempt++)
        {
            Press(window, PhysicalKey.Tab);
            Dispatcher.UIThread.RunJobs();
            if (target.IsKeyboardFocusWithin)
                return;
        }
        Assert.Fail($"Tab navigation did not reach {target.Name}.");
    }

    // The brand row is the window's first line, the app's icon and name above the toolbar; the icon lines up with
    // the toolbar's first button.
    private static void AssertBrandRow(MainWindow window)
    {
        Dispatcher.UIThread.RunJobs();
        var row = Control<Border>(window, "BrandRow");
        Assert.True(row.IsEffectivelyVisible, "The brand row is hidden.");
        // Measured from the window's content, which an app-drawn title bar and frame inset.
        var content = WindowBounds(Control<Grid>(window, "Root"), window);
        var bounds = WindowBounds(row, window);
        Assert.InRange(bounds.Top - content.Top, -0.5, 0.5);
        Assert.InRange(bounds.Left - content.Left, -0.5, 0.5);
        Assert.InRange(bounds.Width - content.Width, -0.5, 0.5);
        var logo = Assert.Single(row.GetVisualDescendants().OfType<Image>());
        var name = Assert.Single(row.GetVisualDescendants().OfType<TextBlock>());
        Assert.Equal("LarryZip", name.Text);
        Assert.True(logo.Source is { Size.Width: >= 22 }, "The brand icon did not load at its full size.");
        var logoBounds = WindowBounds(logo, window);
        Assert.True(bounds.Contains(logoBounds) && bounds.Contains(WindowBounds(name, window)),
            "The brand icon or name leaves its row.");
        var open = WindowBounds(Control<Button>(window, "OpenButton"), window);
        Assert.True(open.Top >= bounds.Bottom - 0.5, "The brand row covers the toolbar.");
        Assert.InRange(logoBounds.Left - open.Left, -0.5, 0.5);
        // An app-drawn title bar (Windows 10, software rendering, CLEAR_TEST_APP_FRAME=1) keeps only the drag area
        // and the window buttons; the brand row names the window.
        var titleBar = window.GetVisualDescendants().OfType<Grid>().FirstOrDefault(grid => grid.Name == "PART_TitleBar");
        if (titleBar is not null && window.WindowState != WindowState.FullScreen)
        {
            Assert.DoesNotContain(titleBar.GetVisualDescendants(),
                part => (part is Image or TextBlock) && part.IsEffectivelyVisible);
            Assert.Contains(titleBar.GetVisualDescendants().OfType<Button>(),
                button => AutomationProperties.GetAutomationId(button) == "WindowCloseButton" && button.IsEffectivelyVisible);
        }
    }

    private static Rect WindowBounds(Control control, Window window) =>
        new(control.TranslatePoint(new Point(), window)
            ?? throw new InvalidOperationException($"{control.Name} is not inside the window."), control.Bounds.Size);

    private static void SetTheme(Window window, bool dark)
    {
        var theme = dark ? ThemeVariant.Dark : ThemeVariant.Light;
        window.RequestedThemeVariant = theme;
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(theme, window.ActualThemeVariant);
    }

    private static async Task InWindow(IArchiveService service, Func<MainWindow, Task> run)
    {
        var window = new MainWindow(service);
        try
        {
            window.Show();
            await run(window);
        }
        finally
        {
            window.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }
}
