using System.IO.Compression;
using System.Formats.Tar;
using System.Buffers.Binary;
using System.Text;

namespace ClearArchive.Core.Tests;

public sealed class ArchiveServiceTests
{
    private readonly ArchiveService service = new();

    [Theory]
    [InlineData("sample.zip", "ZIP")]
    [InlineData("sample.7z", "7z")]
    [InlineData("sample.tar", "TAR")]
    [InlineData("sample.tar.gz", "TAR + GZip")]
    [InlineData("sample.tar.bz2", "TAR + BZip2")]
    [InlineData("sample.tar.xz", "TAR + XZ")]
    public async Task ListsAndExtractsRealArchives(string fixture, string format)
    {
        using var work = new ArchiveTestDirectory();
        var path = ArchiveTestDirectory.Fixture(fixture);
        var contents = await service.OpenAsync(path);
        Assert.Equal(format, contents.Format);
        Assert.Equal(3, contents.Entries.Count(x => !x.IsDirectory));
        Assert.Contains(contents.Entries, x => x.Key == "folder/二.txt" && x.Size == 21);
        Assert.Contains(contents.Entries, x => x.IsDirectory && x.Key.TrimEnd('/') == "empty");
        var progress = new List<ExtractionProgress>();
        var result = await service.ExtractAsync(new(path, work.Output),
            new ImmediateProgress<ExtractionProgress>(progress.Add));
        Assert.Equal(3, result.ExtractedFiles);
        Assert.Equal(0, result.SkippedFiles);
        Assert.Equal(work.Output, result.Destination);
        Assert.Equal("ClearArchive fixture\n", await File.ReadAllTextAsync(System.IO.Path.Combine(work.Output, "root.txt")));
        Assert.Equal("First file\n", await File.ReadAllTextAsync(System.IO.Path.Combine(work.Output, "folder", "one.txt")));
        Assert.Equal("Second file, Unicode\n", await File.ReadAllTextAsync(System.IO.Path.Combine(work.Output, "folder", "二.txt")));
        Assert.True(Directory.Exists(System.IO.Path.Combine(work.Output, "empty")));
        Assert.Equal(3, progress[^1].FilesCompleted);
        Assert.Equal(3, progress[^1].TotalFiles);
        Assert.Equal(53, progress[^1].BytesWritten);
        Assert.Equal(53, progress[^1].TotalBytes);
        AssertNoTemporaryFiles(work.Output);
    }

    [Theory]
    [InlineData("single.txt.gz", "GZip", "single.txt")]
    [InlineData("single.txt.bz2", "BZip2", "single.txt")]
    [InlineData("single.txt.xz", "XZ", "single.txt")]
    [InlineData("named.gz", "GZip", "original.txt")]
    public async Task ExtractsSingleCompressedFiles(string fixture, string format, string key)
    {
        using var work = new ArchiveTestDirectory();
        var path = ArchiveTestDirectory.Fixture(fixture);
        var contents = await service.OpenAsync(path);
        var item = Assert.Single(contents.Entries);
        Assert.Equal(format, contents.Format);
        Assert.Equal(key, item.Key);
        var result = await service.ExtractAsync(new(path, work.Output));
        Assert.Equal(1, result.ExtractedFiles);
        Assert.Equal("ClearArchive fixture\n", await File.ReadAllTextAsync(System.IO.Path.Combine(work.Output, key)));
    }

    [Theory]
    [InlineData("sample.zip")]
    [InlineData("sample.7z")]
    [InlineData("sample.tar.gz")]
    public async Task SelectsFilesAndImplicitDirectories(string fixture)
    {
        using var work = new ArchiveTestDirectory();
        var path = ArchiveTestDirectory.Fixture(fixture);
        var result = await service.ExtractAsync(new(path, work.Output, ["folder/"]));
        Assert.Equal(2, result.ExtractedFiles);
        Assert.False(File.Exists(System.IO.Path.Combine(work.Output, "root.txt")));
        Assert.Equal(2, Directory.GetFiles(work.Output, "*", SearchOption.AllDirectories).Length);
        var one = System.IO.Path.Combine(work.Path, "one");
        result = await service.ExtractAsync(new(path, one, ["folder/one.txt"]));
        Assert.Equal(1, result.ExtractedFiles);
        Assert.Equal("First file\n", await File.ReadAllTextAsync(System.IO.Path.Combine(one, "folder", "one.txt")));
    }

    [Fact]
    public async Task EmptySelectionDoesNotCreateOutput()
    {
        using var work = new ArchiveTestDirectory();
        var result = await service.ExtractAsync(new(ArchiveTestDirectory.Fixture("sample.zip"), work.Output, []));
        Assert.Equal(0, result.ExtractedFiles);
        Assert.False(Directory.Exists(work.Output));
    }

    [Fact]
    public async Task UnknownSelectionFailsWithoutWriting()
    {
        using var work = new ArchiveTestDirectory();
        await Assert.ThrowsAsync<ArgumentException>(() =>
            service.ExtractAsync(new(ArchiveTestDirectory.Fixture("sample.zip"), work.Output, ["missing"])));
        Assert.False(Directory.Exists(work.Output));
    }

    [Fact]
    public async Task DefaultSkipsExistingAndExplicitOverwriteReplaces()
    {
        using var work = new ArchiveTestDirectory();
        var archive = work.Zip(("keep.txt", "new data"), ("new.txt", "added"));
        Directory.CreateDirectory(work.Output);
        var existing = System.IO.Path.Combine(work.Output, "keep.txt");
        await File.WriteAllTextAsync(existing, "original");
        var progress = new List<ExtractionProgress>();
        var result = await service.ExtractAsync(new(archive, work.Output),
            new ImmediateProgress<ExtractionProgress>(progress.Add));
        Assert.Equal(new ExtractionResult(1, 1, work.Output), result);
        Assert.Equal("original", await File.ReadAllTextAsync(existing));
        Assert.Equal(2, progress[^1].FilesCompleted);
        Assert.Equal(5, progress[^1].BytesWritten);
        result = await service.ExtractAsync(new(archive, work.Output, Overwrite: OverwritePolicy.Overwrite));
        Assert.Equal(2, result.ExtractedFiles);
        Assert.Equal("new data", await File.ReadAllTextAsync(existing));
    }

    [Fact]
    public async Task CorruptZipDoesNotReplaceExistingFileOrLeavePartial()
    {
        using var work = new ArchiveTestDirectory();
        const string payload = "unique payload that must pass a CRC check";
        var archive = work.Zip(("file.txt", payload));
        var bytes = await File.ReadAllBytesAsync(archive);
        var offset = bytes.AsSpan().IndexOf(Encoding.UTF8.GetBytes(payload));
        Assert.True(offset >= 0);
        bytes[offset] ^= 0x10;
        await File.WriteAllBytesAsync(archive, bytes);
        Directory.CreateDirectory(work.Output);
        var existing = System.IO.Path.Combine(work.Output, "file.txt");
        await File.WriteAllTextAsync(existing, "keep this");
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            service.ExtractAsync(new(archive, work.Output, Overwrite: OverwritePolicy.Overwrite)));
        Assert.Equal("keep this", await File.ReadAllTextAsync(existing));
        AssertNoTemporaryFiles(work.Output);
        Assert.Single(Directory.GetFiles(work.Output));
    }

    [Fact]
    public async Task MidFileCancellationPreservesExistingFileAndRemovesPartial()
    {
        using var work = new ArchiveTestDirectory();
        var archive = work.Zip(("large.txt", new string('x', 2_000_000)));
        Directory.CreateDirectory(work.Output);
        var existing = System.IO.Path.Combine(work.Output, "large.txt");
        await File.WriteAllTextAsync(existing, "keep this");
        using var cancellation = new CancellationTokenSource();
        var progress = new ImmediateProgress<ExtractionProgress>(p =>
        {
            if (p.BytesWritten > 0)
                cancellation.Cancel();
        });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.ExtractAsync(
            new(archive, work.Output, Overwrite: OverwritePolicy.Overwrite), progress, cancellation.Token));
        Assert.Equal("keep this", await File.ReadAllTextAsync(existing));
        AssertNoTemporaryFiles(work.Output);
        Assert.Single(Directory.GetFiles(work.Output));
    }

    [Fact]
    public async Task CancelledRequestsDoNotStartWork()
    {
        using var work = new ArchiveTestDirectory();
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var archive = ArchiveTestDirectory.Fixture("sample.zip");
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.OpenAsync(archive,
            cancellationToken: cancellation.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.ExtractAsync(
            new(archive, work.Output), cancellationToken: cancellation.Token));
        Assert.False(Directory.Exists(work.Output));
    }

    [Theory]
    [InlineData("sample.7z")]
    [InlineData("rar5-solid.rar")]
    [InlineData("blocks-sha256.txt.xz")]
    public async Task CancellationStopsSequentialDecodersAndRemovesPartialFiles(string fixture)
    {
        using var work = new ArchiveTestDirectory();
        using var cancellation = new CancellationTokenSource();
        var progress = new ImmediateProgress<ExtractionProgress>(p =>
        {
            if (p.BytesWritten > 0)
                cancellation.Cancel();
        });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.ExtractAsync(
            new(ArchiveTestDirectory.Fixture(fixture), work.Output), progress, cancellation.Token));
        Assert.Empty(Directory.GetFiles(work.Output, "*", SearchOption.AllDirectories));
    }

    [Theory]
    [InlineData("zipcrypto.zip")]
    [InlineData("aes.zip")]
    [InlineData("encrypted.7z")]
    [InlineData("encrypted-headers.7z")]
    public async Task PasswordProtectedFixturesExtractWithCorrectPassword(string fixture)
    {
        using var work = new ArchiveTestDirectory();
        var path = ArchiveTestDirectory.Fixture(fixture);
        var contents = await service.OpenAsync(path, "fixture-pass");
        Assert.Contains(contents.Entries, x => x.IsEncrypted);
        var result = await service.ExtractAsync(new(path, work.Output, Password: "fixture-pass"));
        Assert.Equal(3, result.ExtractedFiles);
        Assert.Equal("ClearArchive fixture\n", await File.ReadAllTextAsync(System.IO.Path.Combine(work.Output, "root.txt")));
        Assert.Equal("Second file, Unicode\n", await File.ReadAllTextAsync(System.IO.Path.Combine(work.Output, "folder", "二.txt")));
    }

    [Theory]
    [InlineData("zipcrypto.zip", null)]
    [InlineData("zipcrypto.zip", "fixture-incorrect-value")]
    [InlineData("aes.zip", null)]
    [InlineData("aes.zip", "fixture-incorrect-value")]
    [InlineData("encrypted.7z", null)]
    [InlineData("encrypted.7z", "fixture-incorrect-value")]
    [InlineData("encrypted-headers.7z", null)]
    [InlineData("encrypted-headers.7z", "fixture-incorrect-value")]
    public async Task InvalidPasswordFailsWithoutPartialFiles(string fixture, string? password)
    {
        using var work = new ArchiveTestDirectory();
        var exception = await Assert.ThrowsAsync<ArchivePasswordException>(() => service.ExtractAsync(
            new(ArchiveTestDirectory.Fixture(fixture), work.Output, Password: password)));
        if (password is not null)
            Assert.DoesNotContain(password, exception.Message, StringComparison.OrdinalIgnoreCase);
        if (Directory.Exists(work.Output))
            Assert.Empty(Directory.GetFiles(work.Output, "*", SearchOption.AllDirectories));
    }

    [Theory]
    [InlineData("encrypted-headers.7z", null)]
    [InlineData("encrypted-headers.7z", "fixture-incorrect-value")]
    [InlineData("rar4-encrypted-headers.rar", null)]
    [InlineData("rar4-encrypted-headers.rar", "fixture-incorrect-value")]
    public async Task EncryptedHeadersExposePasswordErrorsWhenOpening(string fixture, string? password)
    {
        await Assert.ThrowsAsync<ArchivePasswordException>(() =>
            service.OpenAsync(ArchiveTestDirectory.Fixture(fixture), password));
    }

    [Fact]
    public async Task MissingAndInvalidArchivesFailClearly()
    {
        using var work = new ArchiveTestDirectory();
        await Assert.ThrowsAsync<FileNotFoundException>(() => service.OpenAsync(work.FilePath("missing.zip")));
        var invalid = work.FilePath("invalid.zip");
        await File.WriteAllTextAsync(invalid, "This is not an archive.");
        await Assert.ThrowsAnyAsync<Exception>(() => service.OpenAsync(invalid));
        await Assert.ThrowsAnyAsync<Exception>(() => service.ExtractAsync(new(invalid, work.Output)));
        Assert.False(Directory.Exists(work.Output));
    }

    [Fact]
    public async Task EmptyArchiveListsAndExtractsNothing()
    {
        using var work = new ArchiveTestDirectory();
        var archive = work.Zip();
        Assert.Empty((await service.OpenAsync(archive)).Entries);
        Assert.Equal(0, (await service.ExtractAsync(new(archive, work.Output))).ExtractedFiles);
        Assert.False(Directory.Exists(work.Output));
    }

    [Theory]
    [InlineData("gz")]
    [InlineData("bz2")]
    [InlineData("xz")]
    public async Task TruncatedCompressedFileFailsWithoutPartialOutput(string extension)
    {
        using var work = new ArchiveTestDirectory();
        var bytes = await File.ReadAllBytesAsync(ArchiveTestDirectory.Fixture($"single.txt.{extension}"));
        var archive = work.FilePath($"truncated.txt.{extension}");
        await File.WriteAllBytesAsync(archive, bytes[..^12]);
        await Assert.ThrowsAnyAsync<Exception>(() => service.ExtractAsync(new(archive, work.Output)));
        if (Directory.Exists(work.Output))
            Assert.Empty(Directory.GetFiles(work.Output, "*", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task ConcatenatedXzIsRejectedInsteadOfTruncated()
    {
        using var work = new ArchiveTestDirectory();
        var bytes = await File.ReadAllBytesAsync(ArchiveTestDirectory.Fixture("single.txt.xz"));
        var archive = work.FilePath("concatenated.txt.xz");
        await File.WriteAllBytesAsync(archive, [.. bytes, .. bytes]);
        await Assert.ThrowsAsync<NotSupportedException>(() => service.ExtractAsync(new(archive, work.Output)));
        if (Directory.Exists(work.Output))
            Assert.Empty(Directory.GetFiles(work.Output, "*", SearchOption.AllDirectories));
    }

    [Theory]
    [InlineData("single.txt.gz")]
    [InlineData("sample.tar.gz")]
    public async Task RejectsMissingGzipTrailer(string fixture)
    {
        using var work = new ArchiveTestDirectory();
        var bytes = await File.ReadAllBytesAsync(ArchiveTestDirectory.Fixture(fixture));
        var archive = work.FilePath(fixture);
        await File.WriteAllBytesAsync(archive, bytes[..^8]);
        await Assert.ThrowsAnyAsync<Exception>(() => service.ExtractAsync(new(archive, work.Output)));
        Assert.False(Directory.Exists(work.Output));
    }

    [Fact]
    public async Task ConcatenatedGzipIsRejectedWithoutWriting()
    {
        using var work = new ArchiveTestDirectory();
        var bytes = await File.ReadAllBytesAsync(ArchiveTestDirectory.Fixture("single.txt.gz"));
        var archive = work.FilePath("concatenated.txt.gz");
        await File.WriteAllBytesAsync(archive, [.. bytes, .. bytes]);
        await Assert.ThrowsAsync<InvalidDataException>(() => service.ExtractAsync(new(archive, work.Output)));
        Assert.False(Directory.Exists(work.Output));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RejectsXzDataAndIndexChecksumErrors(bool indexChecksum)
    {
        using var work = new ArchiveTestDirectory();
        var bytes = await File.ReadAllBytesAsync(ArchiveTestDirectory.Fixture("single.txt.xz"));
        var footerStart = bytes.Length - 12;
        var indexSize = (BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(footerStart + 4, 4)) + 1) * 4;
        var checksumOffset = indexChecksum ? footerStart - 4 : footerStart - (int)indexSize - 8;
        bytes[checksumOffset] ^= 1;
        var archive = work.FilePath("corrupt.txt.xz");
        await File.WriteAllBytesAsync(archive, bytes);
        await Assert.ThrowsAsync<InvalidDataException>(() => service.ExtractAsync(new(archive, work.Output)));
        Assert.False(Directory.Exists(work.Output));
    }

    [Theory]
    [InlineData("none")]
    [InlineData("crc32")]
    [InlineData("crc64")]
    [InlineData("sha256")]
    public async Task ExtractsMultipleXzBlocksWithEachStandardIntegrityCheck(string check)
    {
        using var work = new ArchiveTestDirectory();
        var name = $"blocks-{check}.txt";
        var result = await service.ExtractAsync(new(ArchiveTestDirectory.Fixture(name + ".xz"), work.Output));
        Assert.Equal(1, result.ExtractedFiles);
        Assert.Equal(string.Concat(Enumerable.Repeat("ClearArchive fixture\n", 8192)),
            await File.ReadAllTextAsync(System.IO.Path.Combine(work.Output, name)));
    }

    [Theory]
    [InlineData("crc32", 4)]
    [InlineData("crc64", 8)]
    [InlineData("sha256", 32)]
    public async Task BadFinalXzBlockDoesNotReplaceExistingOutput(string check, int checksumSize)
    {
        using var work = new ArchiveTestDirectory();
        var bytes = await File.ReadAllBytesAsync(ArchiveTestDirectory.Fixture($"blocks-{check}.txt.xz"));
        var footerStart = bytes.Length - 12;
        var indexSize = (BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(footerStart + 4, 4)) + 1) * 4;
        bytes[footerStart - (int)indexSize - checksumSize] ^= 1;
        var path = work.FilePath("changed.txt.xz");
        await File.WriteAllBytesAsync(path, bytes);
        Directory.CreateDirectory(work.Output);
        var existing = System.IO.Path.Combine(work.Output, "changed.txt");
        await File.WriteAllTextAsync(existing, "original");
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            service.ExtractAsync(new(path, work.Output, Overwrite: OverwritePolicy.Overwrite)));
        Assert.Equal("original", await File.ReadAllTextAsync(existing));
        Assert.Single(Directory.GetFiles(work.Output));
        AssertNoTemporaryFiles(work.Output);
    }

    [Fact]
    public async Task ExtractsEmptyXzStream()
    {
        using var work = new ArchiveTestDirectory();
        var result = await service.ExtractAsync(new(ArchiveTestDirectory.Fixture("empty.txt.xz"), work.Output));
        Assert.Equal(1, result.ExtractedFiles);
        Assert.Empty(await File.ReadAllBytesAsync(System.IO.Path.Combine(work.Output, "empty.txt")));
    }

    [Theory]
    [InlineData(4)]
    [InlineData(8)]
    public async Task AcceptsValidXzStreamPadding(int paddingLength)
    {
        using var work = new ArchiveTestDirectory();
        var bytes = await File.ReadAllBytesAsync(ArchiveTestDirectory.Fixture("single.txt.xz"));
        var path = work.FilePath("padded.txt.xz");
        await File.WriteAllBytesAsync(path, [.. bytes, .. new byte[paddingLength]]);
        Assert.Equal(1, (await service.ExtractAsync(new(path, work.Output))).ExtractedFiles);
        Assert.Equal("ClearArchive fixture\n", await File.ReadAllTextAsync(System.IO.Path.Combine(work.Output, "padded.txt")));
    }

    [Fact]
    public async Task SelectsNormalizedImplicitDirectoryWithoutChangingOriginalKeys()
    {
        using var work = new ArchiveTestDirectory();
        const string key = "./docs//2024\\file.txt";
        var path = work.Zip((key, "selected"), ("elsewhere.txt", "not selected"));
        Assert.Contains((await service.OpenAsync(path)).Entries, x => x.Key == key);
        var result = await service.ExtractAsync(new(path, work.Output, ["docs/2024"]));
        Assert.Equal(1, result.ExtractedFiles);
        Assert.Equal("selected", await File.ReadAllTextAsync(System.IO.Path.Combine(work.Output, "docs", "2024", "file.txt")));
    }

    [Fact]
    public async Task SelectingAnExplicitRootDirectoryIncludesItsDescendants()
    {
        using var work = new ArchiveTestDirectory();
        var path = work.Zip(("./", ""), ("./folder/file.txt", "selected"));
        var result = await service.ExtractAsync(new(path, work.Output, ["./"]));
        Assert.Equal(1, result.ExtractedFiles);
        Assert.Equal("selected", await File.ReadAllTextAsync(System.IO.Path.Combine(work.Output, "folder", "file.txt")));
    }

    [Theory]
    [InlineData(TarEntryFormat.Pax)]
    [InlineData(TarEntryFormat.Gnu)]
    public async Task SupportsModernTarLongNamesWithoutExposingMetadataEntries(TarEntryFormat format)
    {
        using var work = new ArchiveTestDirectory();
        var path = work.FilePath("long.tar");
        var key = $"{new string('a', 120)}/file.txt";
        using (var file = File.Create(path))
        using (var writer = new TarWriter(file, format))
        {
            TarEntry entry = format == TarEntryFormat.Pax
                ? new PaxTarEntry(TarEntryType.RegularFile, key)
                : new GnuTarEntry(TarEntryType.RegularFile, key);
            using var data = new MemoryStream(Encoding.UTF8.GetBytes("long name"));
            entry.DataStream = data;
            writer.WriteEntry(entry);
        }
        Assert.Equal(key, Assert.Single((await service.OpenAsync(path)).Entries).Key);
        Assert.Equal(1, (await service.ExtractAsync(new(path, work.Output))).ExtractedFiles);
        Assert.Equal("long name", await File.ReadAllTextAsync(System.IO.Path.Combine(work.Output, key)));
    }

    private static void AssertNoTemporaryFiles(string destination) =>
        Assert.Empty(Directory.GetFiles(destination, "*.partial", SearchOption.AllDirectories));
}
