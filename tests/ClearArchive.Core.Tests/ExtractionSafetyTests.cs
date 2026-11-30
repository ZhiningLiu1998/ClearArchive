using System.Formats.Tar;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;

namespace ClearArchive.Core.Tests;

public sealed class ExtractionSafetyTests
{
    private readonly ArchiveService service = new();

    [Theory]
    [InlineData("../escape.txt")]
    [InlineData("..\\escape.txt")]
    [InlineData("folder/../../escape.txt")]
    [InlineData("folder\\..\\..\\escape.txt")]
    [InlineData("/absolute.txt")]
    [InlineData("\\absolute.txt")]
    [InlineData("//server/share/file.txt")]
    [InlineData("\\\\server\\share\\file.txt")]
    [InlineData("C:\\absolute.txt")]
    [InlineData("C:relative.txt")]
    [InlineData("folder/file.txt:stream")]
    [InlineData("\\\\?\\C:\\absolute.txt")]
    [InlineData("CON")]
    [InlineData("con.txt")]
    [InlineData("con .txt")]
    [InlineData("NUL")]
    [InlineData("aux.json")]
    [InlineData("PRN.csv")]
    [InlineData("COM1.txt")]
    [InlineData("com9")]
    [InlineData("LPT1")]
    [InlineData("lpt9.log")]
    [InlineData("COM¹.txt")]
    [InlineData("CLOCK$")]
    [InlineData("CONIN$")]
    [InlineData("CONOUT$")]
    [InlineData("folder./file.txt")]
    [InlineData("folder /file.txt")]
    [InlineData("folder/invalid?.txt")]
    [InlineData("folder/star*.txt")]
    [InlineData("folder/quote\".txt")]
    [InlineData("folder/pipe|.txt")]
    [InlineData("folder/<bad>.txt")]
    [InlineData("folder/control\u0001.txt")]
    public async Task RejectsUnsafeWindowsPathsBeforeWritingAnything(string unsafeKey)
    {
        using var work = new ArchiveTestDirectory();
        var archive = work.Zip(("safe.txt", "must not be written"), (unsafeKey, "unsafe"));
        await Assert.ThrowsAsync<InvalidDataException>(() => service.ExtractAsync(new(archive, work.Output)));
        Assert.False(Directory.Exists(work.Output));
        Assert.Single(Directory.GetFiles(work.Path));
    }

    [Fact]
    public async Task NormalizesSafeMixedAndRepeatedSeparators()
    {
        using var work = new ArchiveTestDirectory();
        const string originalKey = "./folder//nested\\file.txt";
        var archive = work.Zip((originalKey, "safe"));
        Assert.Equal(originalKey, Assert.Single((await service.OpenAsync(archive)).Entries).Key);
        await service.ExtractAsync(new(archive, work.Output));
        Assert.Equal("safe", await File.ReadAllTextAsync(
            System.IO.Path.Combine(work.Output, "folder", "nested", "file.txt")));
    }

    [Theory]
    [InlineData("one.txt", "ONE.TXT")]
    [InlineData("folder/file.txt", "folder\\file.txt")]
    [InlineData("folder/file.txt", "folder//file.txt")]
    [InlineData("folder/file.txt", "folder")]
    [InlineData("folder", "folder/file.txt")]
    public async Task RejectsCollidingWindowsDestinations(string first, string second)
    {
        using var work = new ArchiveTestDirectory();
        var archive = work.Zip((first, "first"), (second, "second"));
        await Assert.ThrowsAsync<InvalidDataException>(() => service.ExtractAsync(
            new(archive, work.Output, Overwrite: OverwritePolicy.Overwrite)));
        Assert.False(Directory.Exists(work.Output));
    }

    [Theory]
    [InlineData(unchecked((int)0xA1FF0000))]
    [InlineData((int)FileAttributes.ReparsePoint)]
    public async Task SkipsZipLinksAndExtractsRegularFiles(int attributes)
    {
        using var work = new ArchiveTestDirectory();
        var archivePath = work.FilePath("links.zip");
        using (var archive = ZipFile.Open(archivePath, ZipArchiveMode.Create))
        {
            var entry = archive.CreateEntry("link");
            entry.ExternalAttributes = attributes;
            using (var stream = entry.Open())
                stream.Write(Encoding.UTF8.GetBytes("../outside"));
            using (var stream = archive.CreateEntry("safe.txt").Open())
                stream.Write(Encoding.UTF8.GetBytes("safe"));
        }
        var result = await service.ExtractAsync(new(archivePath, work.Output));
        Assert.Equal(1, result.ExtractedFiles);
        Assert.Equal(0, result.SkippedFiles);
        Assert.Equal(1, result.SkippedLinks);
        Assert.Equal("safe", await File.ReadAllTextAsync(
            Assert.Single(Directory.GetFiles(work.Output, "*", SearchOption.AllDirectories))));
        Assert.False(Path.Exists(System.IO.Path.Combine(work.Output, "link")));
    }

    [Theory]
    [InlineData(TarEntryType.SymbolicLink, false)]
    [InlineData(TarEntryType.SymbolicLink, true)]
    [InlineData(TarEntryType.HardLink, false)]
    [InlineData(TarEntryType.HardLink, true)]
    public async Task SkipsTarLinksAndExtractsRegularFiles(TarEntryType type, bool gzip)
    {
        using var work = new ArchiveTestDirectory();
        var path = work.FilePath(gzip ? "links.tar.gz" : "links.tar");
        var outside = work.FilePath("outside.txt");
        await File.WriteAllTextAsync(outside, "untouched");
        using var tar = new MemoryStream();
        using (var writer = new TarWriter(tar, leaveOpen: true))
        {
            using var before = new MemoryStream(Encoding.UTF8.GetBytes("before"));
            writer.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, "before.txt") { DataStream = before });
            writer.WriteEntry(new PaxTarEntry(type, "link") { LinkName = "../outside.txt" });
            using var after = new MemoryStream(Encoding.UTF8.GetBytes("after"));
            writer.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, "after.txt") { DataStream = after });
        }
        tar.Position = 0;
        using (var file = File.Create(path))
        {
            if (gzip)
            {
                using var compressed = new GZipStream(file, CompressionLevel.Fastest);
                tar.CopyTo(compressed);
            }
            else
                tar.CopyTo(file);
        }

        var reports = new List<ExtractionProgress>();
        var result = await service.ExtractAsync(new(path, work.Output),
            new ImmediateProgress<ExtractionProgress>(reports.Add));
        Assert.Equal(2, result.ExtractedFiles);
        Assert.Equal(0, result.SkippedFiles);
        Assert.Equal(1, result.SkippedLinks);
        Assert.Equal(2, reports[^1].TotalFiles);
        Assert.Equal(2, reports[^1].FilesCompleted);
        Assert.Equal(11, reports[^1].BytesWritten);
        Assert.Equal("before", await File.ReadAllTextAsync(System.IO.Path.Combine(work.Output, "before.txt")));
        Assert.Equal("after", await File.ReadAllTextAsync(System.IO.Path.Combine(work.Output, "after.txt")));
        Assert.False(Path.Exists(System.IO.Path.Combine(work.Output, "link")));
        Assert.Equal("untouched", await File.ReadAllTextAsync(outside));

        var repeated = await service.ExtractAsync(new(path, work.Output));
        Assert.Equal(0, repeated.ExtractedFiles);
        Assert.Equal(2, repeated.SkippedFiles);
        Assert.Equal(1, repeated.SkippedLinks);
    }

    [Fact]
    public async Task SelectingOnlyALinkDoesNotCreateTheDestination()
    {
        using var work = new ArchiveTestDirectory();
        var path = work.FilePath("links.tar");
        using (var file = File.Create(path))
        using (var writer = new TarWriter(file))
        {
            writer.WriteEntry(new PaxTarEntry(TarEntryType.SymbolicLink, "link") { LinkName = "../outside" });
            using var data = new MemoryStream(Encoding.UTF8.GetBytes("safe"));
            writer.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, "safe.txt") { DataStream = data });
        }
        var result = await service.ExtractAsync(new(path, work.Output, ["link"]));
        Assert.Equal(0, result.ExtractedFiles);
        Assert.Equal(0, result.SkippedFiles);
        Assert.Equal(1, result.SkippedLinks);
        Assert.False(Directory.Exists(work.Output));

        var regularOnly = await service.ExtractAsync(new(path, work.Output, ["safe.txt"]));
        Assert.Equal(1, regularOnly.ExtractedFiles);
        Assert.Equal(0, regularOnly.SkippedLinks);
    }

    [Theory]
    [InlineData("destination")]
    [InlineData("ancestor")]
    [InlineData("child")]
    [InlineData("dangling")]
    public async Task RejectsPreexistingDirectoryLinks(string position)
    {
        using var work = new ArchiveTestDirectory();
        var archive = work.Zip(("folder/file.txt", "never write outside"));
        var outside = work.FilePath("outside");
        Directory.CreateDirectory(outside);
        var destination = work.Output;
        switch (position)
        {
            case "destination":
                Directory.CreateSymbolicLink(destination, outside);
                break;
            case "ancestor":
                Directory.CreateSymbolicLink(destination, outside);
                destination = System.IO.Path.Combine(destination, "new");
                break;
            case "child":
                Directory.CreateDirectory(destination);
                Directory.CreateSymbolicLink(System.IO.Path.Combine(destination, "folder"), outside);
                break;
            default:
                Directory.CreateDirectory(destination);
                Directory.CreateSymbolicLink(System.IO.Path.Combine(destination, "folder"), work.FilePath("missing"));
                break;
        }
        await Assert.ThrowsAsync<IOException>(() => service.ExtractAsync(new(archive, destination)));
        Assert.Empty(Directory.GetFileSystemEntries(outside));
    }

    [Theory]
    [InlineData(OverwritePolicy.Skip)]
    [InlineData(OverwritePolicy.Overwrite)]
    public async Task RejectsExistingFileSymlinkEvenWhenSkipping(OverwritePolicy overwrite)
    {
        using var work = new ArchiveTestDirectory();
        var archive = work.Zip(("target.txt", "replacement"));
        Directory.CreateDirectory(work.Output);
        var outside = work.FilePath("outside.txt");
        await File.WriteAllTextAsync(outside, "original");
        File.CreateSymbolicLink(System.IO.Path.Combine(work.Output, "target.txt"), outside);
        await Assert.ThrowsAsync<IOException>(() =>
            service.ExtractAsync(new(archive, work.Output, Overwrite: overwrite)));
        Assert.Equal("original", await File.ReadAllTextAsync(outside));
    }

    [Fact]
    public async Task ExplicitOverwriteReplacesHardlinkWithoutChangingItsOtherName()
    {
        using var work = new ArchiveTestDirectory();
        var archive = work.Zip(("target.txt", "replacement"));
        Directory.CreateDirectory(work.Output);
        var outside = work.FilePath("outside.txt");
        await File.WriteAllTextAsync(outside, "original");
        var destination = System.IO.Path.Combine(work.Output, "target.txt");
        if (OperatingSystem.IsWindows())
        {
            Assert.True(CreateHardLink(destination, outside, IntPtr.Zero),
                $"CreateHardLink failed with Windows error {Marshal.GetLastWin32Error()}.");
        }
        else
        {
            using var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = "ln",
                ArgumentList = { outside, destination },
                UseShellExecute = false
            })!;
            await process.WaitForExitAsync();
            Assert.Equal(0, process.ExitCode);
        }
        await service.ExtractAsync(new(archive, work.Output, Overwrite: OverwritePolicy.Overwrite));
        Assert.Equal("original", await File.ReadAllTextAsync(outside));
        Assert.Equal("replacement", await File.ReadAllTextAsync(destination));
    }

    [Fact]
    public async Task RefusesToReplaceItsSourceArchive()
    {
        using var work = new ArchiveTestDirectory();
        var archive = work.Zip(("input.zip", "replacement"));
        var original = await File.ReadAllBytesAsync(archive);
        await Assert.ThrowsAsync<IOException>(() =>
            service.ExtractAsync(new(archive, work.Path, Overwrite: OverwritePolicy.Overwrite)));
        Assert.Equal(original, await File.ReadAllBytesAsync(archive));
    }

    [Fact]
    public async Task SafeSelectionMayExcludeAnUnsafeEntry()
    {
        using var work = new ArchiveTestDirectory();
        var archive = work.Zip(("safe.txt", "safe"), ("../unsafe.txt", "unsafe"));
        var result = await service.ExtractAsync(new(archive, work.Output, ["safe.txt"]));
        Assert.Equal(1, result.ExtractedFiles);
        Assert.Equal("safe", await File.ReadAllTextAsync(System.IO.Path.Combine(work.Output, "safe.txt")));
    }

    [Fact]
    public async Task ExistingDirectoryIsNotTreatedAsAnOverwritableFile()
    {
        using var work = new ArchiveTestDirectory();
        var archive = work.Zip(("folder", "file bytes"));
        Directory.CreateDirectory(System.IO.Path.Combine(work.Output, "folder"));
        await Assert.ThrowsAsync<IOException>(() =>
            service.ExtractAsync(new(archive, work.Output, Overwrite: OverwritePolicy.Overwrite)));
        Assert.True(Directory.Exists(System.IO.Path.Combine(work.Output, "folder")));
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateHardLinkW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateHardLink(string fileName, string existingFileName, IntPtr securityAttributes);
}
