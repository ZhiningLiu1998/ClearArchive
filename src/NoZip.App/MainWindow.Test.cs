using NoZip.Core;

namespace NoZip.App;

// Test reads and checks every file of the open archive without writing anything, with the progress, Cancel and
// password card that extraction uses.
public partial class MainWindow
{
    private async Task TestArchiveAsync()
    {
        if (_contents is null || Drafting || IsBusy || Prompting)
            return;
        await RunTestAsync(_contents.Path, _password);
    }

    private async Task RunTestAsync(string path, string? password)
    {
        var token = BeginOperation("Preparing to test…");
        var progress = new Progress<ArchiveProgress>(report =>
        {
            if (_operation?.Token == token && !token.IsCancellationRequested)
                ShowProgress("Testing", report.Entry, report.BytesProcessed, report.TotalBytes, report.FilesCompleted, report.TotalFiles);
        });
        try
        {
            var result = await _service.VerifyAsync(path, password, progress, token);
            _password = password;
            HidePasswordPrompt();
            SetStatus(Describe(result), result.VerifiedFiles > 0 ? StatusKind.Success : StatusKind.Done);
        }
        catch (ArchivePasswordException ex)
        {
            RequestPassword(Path.GetFileName(path), "Enter the password to test this archive.",
                password is null ? null : ex.Message, retry => RunTestAsync(path, retry));
        }
        catch (OperationCanceledException)
        {
            EndPasswordRetry();
            SetStatus("Test canceled.");
        }
        catch (Exception ex)
        {
            EndPasswordRetry();
            SetStatus($"Test failed: {ex.Message}", StatusKind.Error);
        }
        finally
        {
            EndOperation();
        }
    }

    private static string Describe(VerificationResult result)
    {
        if (result.VerifiedFiles == 0)
            return "No files to test.";
        var text = $"No errors in {Format.Count(result.VerifiedFiles, "file")}.";
        return result.SkippedLinks switch
        {
            0 => text,
            1 => text + " 1 link was not tested.",
            var links => $"{text} {Format.Count(links, "link")} were not tested."
        };
    }
}
