using System.IO.Compression;
using System.Text;

namespace ClearArchive.App.Tests;

internal sealed class ArchiveFixture : IDisposable
{
    public string Root { get; } = Path.Combine(Path.GetTempPath(), "ClearArchive.UiTests", Guid.NewGuid().ToString("N"));
    public string ArchivePath => Path.Combine(Root, "sample.zip");
    public string Destination => Path.Combine(Root, "output");

    public IReadOnlyDictionary<string, string> Files { get; } = new Dictionary<string, string>
    {
        ["readme.txt"] = "ClearArchive UI test\n",
        ["documents/notes.txt"] = "Extract this file exactly.\n",
        ["documents/nested/日本語.txt"] = "Unicode names and contents: café 日本語\n"
    };

    public ArchiveFixture()
    {
        Directory.CreateDirectory(Root);
        using var archive = ZipFile.Open(ArchivePath, ZipArchiveMode.Create);
        foreach (var (name, content) in Files)
        {
            using var writer = new StreamWriter(archive.CreateEntry(name).Open(), new UTF8Encoding(false));
            writer.Write(content);
        }
    }

    public void Dispose()
    {
        if (Directory.Exists(Root))
            Directory.Delete(Root, recursive: true);
    }
}
