using System.Buffers.Binary;

namespace ClearArchive.Core.Tests;

public sealed class RarFixtureTests
{
    private readonly ArchiveService service = new();

    [Fact]
    public async Task ReadsRar4AndExtractsSelectedRegularFiles()
    {
        using var work = new ArchiveTestDirectory();
        var path = ArchiveTestDirectory.Fixture("rar4-links.rar");
        var contents = await service.OpenAsync(path);
        Assert.Equal("RAR", contents.Format);
        Assert.Contains(contents.Entries, x => x.Key == "test.txt" && x.Size == 20);
        var result = await service.ExtractAsync(new(path, work.Output, ["test.txt", "testdir/test.txt"]));
        Assert.Equal(2, result.ExtractedFiles);
        Assert.Equal(0, result.SkippedLinks);
        Assert.Equal("test text document\r\n",
            await File.ReadAllTextAsync(System.IO.Path.Combine(work.Output, "test.txt")));
    }

    [Fact]
    public async Task ReadsStoredRar5()
    {
        using var work = new ArchiveTestDirectory();
        var path = ArchiveTestDirectory.Fixture("rar5-stored.rar");
        Assert.Single((await service.OpenAsync(path)).Entries);
        Assert.Equal(1, (await service.ExtractAsync(new(path, work.Output))).ExtractedFiles);
        Assert.Equal("hello libarchive test suite!\n",
            await File.ReadAllTextAsync(System.IO.Path.Combine(work.Output, "helloworld.txt")));
    }

    [Fact]
    public async Task ReadsCompressedRar5()
    {
        using var work = new ArchiveTestDirectory();
        var path = ArchiveTestDirectory.Fixture("rar5-compressed.rar");
        await service.ExtractAsync(new(path, work.Output));
        VerifyData(await File.ReadAllBytesAsync(System.IO.Path.Combine(work.Output, "test.bin")), 0, 1200);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReadsSolidRar5IncludingASelectionAfterSkippedEntries(bool selected)
    {
        using var work = new ArchiveTestDirectory();
        var path = ArchiveTestDirectory.Fixture("rar5-solid.rar");
        var result = await service.ExtractAsync(new(path, work.Output, selected ? ["test4.bin"] : null));
        Assert.Equal(selected ? 1 : 4, result.ExtractedFiles);
        foreach (var number in selected ? new[] { 4 } : new[] { 1, 2, 3, 4 })
            VerifyData(await File.ReadAllBytesAsync(System.IO.Path.Combine(work.Output, $"test{number}.bin")),
                number, 4096);
    }

    [Theory]
    [InlineData("rar4-links.rar", 2, 1)]
    [InlineData("rar5-symlink.rar", 1, 2)]
    [InlineData("rar5-hardlink.rar", 1, 1)]
    public async Task SkipsRarLinksAndExtractsRegularFiles(string fixture, int files, int links)
    {
        using var work = new ArchiveTestDirectory();
        var result = await service.ExtractAsync(new(ArchiveTestDirectory.Fixture(fixture), work.Output));
        Assert.Equal(files, result.ExtractedFiles);
        Assert.Equal(0, result.SkippedFiles);
        Assert.Equal(links, result.SkippedLinks);
        var output = Directory.GetFiles(work.Output, "*", SearchOption.AllDirectories);
        Assert.Equal(files, output.Length);
        foreach (var path in output)
        {
            Assert.Equal(fixture == "rar4-links.rar" ? 20 : 5, new FileInfo(path).Length);
            Assert.Equal(0, (int)(File.GetAttributes(path) & FileAttributes.ReparsePoint));
        }
        foreach (var key in new[] { "testlink", "symlink.txt", "dirlink", "hardlink.txt" })
            Assert.False(Path.Exists(System.IO.Path.Combine(work.Output, key)));
    }

    [Theory]
    [InlineData("rar4-encrypted.rar")]
    [InlineData("rar4-encrypted-headers.rar")]
    public async Task ExtractsEncryptedRar4(string fixture)
    {
        using var work = new ArchiveTestDirectory();
        var path = ArchiveTestDirectory.Fixture(fixture);
        var contents = await service.OpenAsync(path, "12345678");
        Assert.Contains(contents.Entries, x => x.IsEncrypted);
        var result = await service.ExtractAsync(new(path, work.Output, Password: "12345678"));
        Assert.Equal(2, result.ExtractedFiles);
        Assert.Equal("data of foo.txt\n", await File.ReadAllTextAsync(System.IO.Path.Combine(work.Output, "foo.txt")));
        Assert.Equal("data of bar.txt\n", await File.ReadAllTextAsync(System.IO.Path.Combine(work.Output, "bar.txt")));
    }

    [Theory]
    [InlineData("rar4-encrypted.rar")]
    [InlineData("rar4-encrypted-headers.rar")]
    public async Task WrongRarPasswordFailsAndLeavesNoFiles(string fixture)
    {
        using var work = new ArchiveTestDirectory();
        await Assert.ThrowsAsync<ArchivePasswordException>(() => service.ExtractAsync(
            new(ArchiveTestDirectory.Fixture(fixture), work.Output, Password: "incorrect")));
        if (Directory.Exists(work.Output))
            Assert.Empty(Directory.GetFiles(work.Output, "*", SearchOption.AllDirectories));
    }

    private static void VerifyData(byte[] data, int magic, int expectedLength)
    {
        Assert.Equal(expectedLength, data.Length);
        for (var offset = 0; offset < data.Length; offset += 4)
        {
            var k = offset / 4 + 1;
            Assert.Equal(Math.Max(0, k * k - 3 * k + 1 + magic),
                BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(offset, 4)));
        }
    }
}
