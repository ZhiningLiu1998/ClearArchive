namespace NoZip.Core.Tests;

public sealed class ArchiveCreationTests
{
    private readonly ArchiveService service = new();

    [Theory]
    [InlineData(ArchiveFormat.Zip, ArchiveCompression.Store)]
    [InlineData(ArchiveFormat.Zip, ArchiveCompression.Fastest)]
    [InlineData(ArchiveFormat.Zip, ArchiveCompression.Balanced)]
    [InlineData(ArchiveFormat.Zip, ArchiveCompression.Smallest)]
    [InlineData(ArchiveFormat.TarGZip, ArchiveCompression.Store)]
    [InlineData(ArchiveFormat.TarGZip, ArchiveCompression.Fastest)]
    [InlineData(ArchiveFormat.TarGZip, ArchiveCompression.Balanced)]
    [InlineData(ArchiveFormat.TarGZip, ArchiveCompression.Smallest)]
    public async Task CreatesFilesFoldersAndEmptyDirectoriesThatRoundTrip(
        ArchiveFormat format, ArchiveCompression compression)
    {
        using var work = new ArchiveTestDirectory();
        var folder = work.FilePath("documents");
        Directory.CreateDirectory(Path.Combine(folder, "empty"));
        await File.WriteAllTextAsync(Path.Combine(folder, "二.txt"), "Unicode content");
        await File.WriteAllTextAsync(work.FilePath("root.txt"), "Root content");
        var target = work.FilePath(format == ArchiveFormat.Zip ? "result.zip" : "result.tar.gz");
        var progress = new List<ArchiveProgress>();
        var created = await service.CreateAsync(new([folder, work.FilePath("root.txt")], target, format, compression),
            new ImmediateProgress<ArchiveProgress>(progress.Add));
        Assert.Equal(target, created.Path);
        Assert.Equal(2, created.Files);
        Assert.Equal(27, created.SourceBytes);
        Assert.Equal(27, progress[^1].BytesProcessed);
        Assert.Equal(2, progress[^1].FilesCompleted);
        var contents = await service.OpenAsync(target);
        Assert.Contains(contents.Entries, item => item.IsDirectory && item.Key.TrimEnd('/') == "documents/empty");
        Assert.Equal(2, (await service.VerifyAsync(target)).VerifiedFiles);
        Assert.Equal(2, (await service.ExtractAsync(new(target, work.Output))).ExtractedFiles);
        Assert.Equal("Unicode content", await File.ReadAllTextAsync(Path.Combine(work.Output, "documents", "二.txt")));
        Assert.Equal("Root content", await File.ReadAllTextAsync(Path.Combine(work.Output, "root.txt")));
        Assert.Empty(Directory.GetFiles(work.Path, "*.partial"));
    }

    [Fact]
    public async Task SelectingAParentAndItsChildIncludesTheChildOnlyOnce()
    {
        using var work = new ArchiveTestDirectory();
        var folder = work.FilePath("docs");
        Directory.CreateDirectory(folder);
        var source = Path.Combine(folder, "one.txt");
        await File.WriteAllTextAsync(source, "one");
        var result = await service.CreateAsync(new([source, folder, source], work.FilePath("out.zip")));
        Assert.Equal(1, result.Files);
        Assert.Equal(3, result.SourceBytes);
    }

    [Fact]
    public async Task SameNamesFromDifferentFoldersAreRejectedBeforeOutputIsCreated()
    {
        using var work = new ArchiveTestDirectory();
        Directory.CreateDirectory(work.FilePath("a"));
        Directory.CreateDirectory(work.FilePath("b"));
        var first = work.FilePath("a/file.txt");
        var second = work.FilePath("b/file.txt");
        await File.WriteAllTextAsync(first, "a");
        await File.WriteAllTextAsync(second, "b");
        await Assert.ThrowsAsync<IOException>(() =>
            service.CreateAsync(new([first, second], work.FilePath("out.zip"))));
        Assert.False(File.Exists(work.FilePath("out.zip")));
    }

    [Fact]
    public async Task ExistingArchiveRequiresExplicitReplacement()
    {
        using var work = new ArchiveTestDirectory();
        var source = work.FilePath("file.txt");
        var destination = work.FilePath("out.zip");
        await File.WriteAllTextAsync(source, "new");
        await File.WriteAllTextAsync(destination, "keep");
        await Assert.ThrowsAsync<IOException>(() => service.CreateAsync(new([source], destination)));
        Assert.Equal("keep", await File.ReadAllTextAsync(destination));
        await service.CreateAsync(new([source], destination, Overwrite: true));
        Assert.Equal(1, (await service.VerifyAsync(destination)).VerifiedFiles);
    }

    [Theory]
    [InlineData(ArchiveFormat.Zip)]
    [InlineData(ArchiveFormat.TarGZip)]
    public async Task CancellationPreservesOldArchiveAndRemovesPartial(ArchiveFormat format)
    {
        using var work = new ArchiveTestDirectory();
        var source = work.FilePath("large.txt");
        var target = work.FilePath("out.zip");
        await File.WriteAllTextAsync(source, new string('x', 1_000_000));
        await File.WriteAllTextAsync(target, "keep");
        using var cancellation = new CancellationTokenSource();
        var progress = new ImmediateProgress<ArchiveProgress>(p =>
        {
            if (p.BytesProcessed > 0)
                cancellation.Cancel();
        });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            service.CreateAsync(new([source], target, format, Overwrite: true), progress, cancellation.Token));
        Assert.Equal("keep", await File.ReadAllTextAsync(target));
        Assert.Empty(Directory.GetFiles(work.Path, "*.partial"));
    }

    [Fact]
    public async Task OutputCannotReplaceASourceOrBeCreatedInsideASelectedFolder()
    {
        using var work = new ArchiveTestDirectory();
        var source = work.FilePath("file.txt");
        await File.WriteAllTextAsync(source, "original");
        await Assert.ThrowsAsync<IOException>(() =>
            service.CreateAsync(new([source], source, Overwrite: true)));
        await Assert.ThrowsAsync<IOException>(() =>
            service.CreateAsync(new([work.Path], work.FilePath("out.zip"))));
        Assert.Equal("original", await File.ReadAllTextAsync(source));
        Assert.False(File.Exists(work.FilePath("out.zip")));
    }

    [Fact]
    public async Task SourceChangingBeforeReadLeavesDestinationUntouched()
    {
        using var work = new ArchiveTestDirectory();
        var source = work.FilePath("file.txt");
        var target = work.FilePath("out.zip");
        await File.WriteAllTextAsync(source, "before");
        await File.WriteAllTextAsync(target, "original");
        var progress = new ImmediateProgress<ArchiveProgress>(p =>
        {
            if (p.Entry.Length == 0)
                File.WriteAllText(source, "changed after planning");
        });
        await Assert.ThrowsAsync<IOException>(() =>
            service.CreateAsync(new([source], target, Overwrite: true), progress));
        Assert.Equal("original", await File.ReadAllTextAsync(target));
        Assert.Empty(Directory.GetFiles(work.Path, "*.partial"));
    }

    [Fact]
    public async Task InvalidSelectionAndCompressionFailBeforeCreatingOutput()
    {
        using var work = new ArchiveTestDirectory();
        var target = work.FilePath("out.zip");
        await Assert.ThrowsAsync<ArgumentException>(() => service.CreateAsync(new([], target)));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            service.CreateAsync(new([], target, Compression: (ArchiveCompression)99)));
        await Assert.ThrowsAsync<FileNotFoundException>(() =>
            service.CreateAsync(new([work.FilePath("missing.txt")], target)));
        Assert.False(File.Exists(target));
    }
}
