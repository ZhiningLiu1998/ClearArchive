using System.Text;

namespace NoZip.Core.Tests;

public sealed class ArchiveVerificationTests
{
    private readonly ArchiveService service = new();

    [Theory]
    [InlineData("sample.zip", null, 3)]
    [InlineData("sample.7z", null, 3)]
    [InlineData("sample.tar", null, 3)]
    [InlineData("sample.tar.gz", null, 3)]
    [InlineData("sample.tar.bz2", null, 3)]
    [InlineData("sample.tar.xz", null, 3)]
    [InlineData("single.txt.gz", null, 1)]
    [InlineData("single.txt.bz2", null, 1)]
    [InlineData("single.txt.xz", null, 1)]
    [InlineData("zipcrypto.zip", "fixture-pass", 3)]
    [InlineData("aes.zip", "fixture-pass", 3)]
    [InlineData("encrypted.7z", "fixture-pass", 3)]
    [InlineData("encrypted-headers.7z", "fixture-pass", 3)]
    [InlineData("rar5-stored.rar", null, 1)]
    [InlineData("rar5-compressed.rar", null, 1)]
    [InlineData("rar5-solid.rar", null, 4)]
    [InlineData("rar4-encrypted.rar", "12345678", 2)]
    [InlineData("rar4-encrypted-headers.rar", "12345678", 2)]
    public async Task ChecksArchiveDataWithoutWritingAnyOutput(string fixture, string? password, int files)
    {
        using var work = new ArchiveTestDirectory();
        var path = work.FilePath(fixture);
        var original = await File.ReadAllBytesAsync(ArchiveTestDirectory.Fixture(fixture));
        await File.WriteAllBytesAsync(path, original);
        var progress = new List<ArchiveProgress>();
        var result = await service.VerifyAsync(path, password, new ImmediateProgress<ArchiveProgress>(progress.Add));
        Assert.Equal(new VerificationResult(path, files, 0), result);
        Assert.Equal(files, progress[^1].FilesCompleted);
        Assert.Single(Directory.EnumerateFileSystemEntries(work.Path));
        Assert.Equal(original, await File.ReadAllBytesAsync(path));
    }

    [Theory]
    [InlineData("rar4-links.rar", 2, 1)]
    [InlineData("rar5-symlink.rar", 1, 2)]
    [InlineData("rar5-hardlink.rar", 1, 1)]
    public async Task VerificationSkipsLinksAndStillChecksEveryRegularFile(string fixture, int files, int links)
    {
        using var work = new ArchiveTestDirectory();
        var path = work.FilePath(fixture);
        File.Copy(ArchiveTestDirectory.Fixture(fixture), path);
        var result = await service.VerifyAsync(path);
        Assert.Equal(new VerificationResult(path, files, links), result);
        Assert.Single(Directory.EnumerateFileSystemEntries(work.Path));
    }

    [Theory]
    [InlineData("rar4-encrypted.rar")]
    [InlineData("rar4-encrypted-headers.rar")]
    public async Task RarPasswordErrorsCanBeRetriedWithoutExtracting(string fixture)
    {
        var path = ArchiveTestDirectory.Fixture(fixture);
        await Assert.ThrowsAsync<ArchivePasswordException>(() => service.VerifyAsync(path));
        await Assert.ThrowsAsync<ArchivePasswordException>(() => service.VerifyAsync(path, "incorrect"));
        Assert.Equal(2, (await service.VerifyAsync(path, "12345678")).VerifiedFiles);
    }

    [Theory]
    [InlineData("zipcrypto.zip")]
    [InlineData("aes.zip")]
    [InlineData("encrypted.7z")]
    [InlineData("encrypted-headers.7z")]
    public async Task MissingOrIncorrectPasswordCanBeRetried(string fixture)
    {
        var path = ArchiveTestDirectory.Fixture(fixture);
        await Assert.ThrowsAsync<ArchivePasswordException>(() => service.VerifyAsync(path));
        var error = await Assert.ThrowsAsync<ArchivePasswordException>(() =>
            service.VerifyAsync(path, "not-the-fixture-value"));
        Assert.DoesNotContain("not-the-fixture-value", error.Message);
        Assert.Equal(3, (await service.VerifyAsync(path, "fixture-pass")).VerifiedFiles);
    }

    [Fact]
    public async Task DetectsPayloadCorruptionWithoutChangingTheArchive()
    {
        using var work = new ArchiveTestDirectory();
        const string payload = "check this uncompressed payload";
        var path = work.Zip(("file.txt", payload));
        var bytes = await File.ReadAllBytesAsync(path);
        bytes[bytes.AsSpan().IndexOf(Encoding.UTF8.GetBytes(payload))] ^= 0x10;
        await File.WriteAllBytesAsync(path, bytes);
        await Assert.ThrowsAsync<InvalidDataException>(() => service.VerifyAsync(path));
        Assert.Equal(bytes, await File.ReadAllBytesAsync(path));
        Assert.Single(Directory.EnumerateFileSystemEntries(work.Path));
    }

    [Fact]
    public async Task CancellationStopsVerificationWithoutProducingFiles()
    {
        using var work = new ArchiveTestDirectory();
        var path = work.Zip(("large.txt", new string('x', 1_000_000)));
        using var cancellation = new CancellationTokenSource();
        var progress = new ImmediateProgress<ArchiveProgress>(p =>
        {
            if (p.BytesProcessed > 0)
                cancellation.Cancel();
        });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            service.VerifyAsync(path, progress: progress, cancellationToken: cancellation.Token));
        Assert.Single(Directory.EnumerateFileSystemEntries(work.Path));
    }
}
