using System.IO.Compression;
using System.Text;

namespace ClearArchive.Core.Tests;

internal sealed class ArchiveTestDirectory : IDisposable
{
    public ArchiveTestDirectory()
    {
        Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"cleararchive-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(Path);
    }

    public string Path { get; }
    public string Output => System.IO.Path.Combine(Path, "output");
    public string FilePath(string name) => System.IO.Path.Combine(Path, name);
    public static string Fixture(string name) => System.IO.Path.Combine(AppContext.BaseDirectory, "Fixtures", name);

    public string Zip(params (string Name, string Data)[] entries)
    {
        var file = FilePath("input.zip");
        using var archive = ZipFile.Open(file, ZipArchiveMode.Create);
        foreach (var (name, data) in entries)
        {
            using var output = archive.CreateEntry(name, CompressionLevel.NoCompression).Open();
            output.Write(Encoding.UTF8.GetBytes(data));
        }
        return file;
    }

    public void Dispose() => Directory.Delete(Path, recursive: true);
}

internal sealed class ImmediateProgress<T>(Action<T> report) : IProgress<T>
{
    public void Report(T value) => report(value);
}
