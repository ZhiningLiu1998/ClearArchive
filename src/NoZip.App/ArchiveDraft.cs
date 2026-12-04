using System.Collections.ObjectModel;
using NoZip.Core;

namespace NoZip.App;

/// <summary>
/// The files and folders chosen for a new archive, which become its top level, and its format. An item that is
/// already listed, or inside a listed folder, is not added again; a folder takes the place of listed items inside it.
/// </summary>
internal sealed class ArchiveDraft
{
    private static readonly StringComparison PathComparison =
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
    private static readonly string[] ArchiveExtensions = [".tar.gz", ".tgz", ".zip"];

    public ObservableCollection<SourceRow> Items { get; } = [];
    public ArchiveFormat Format { get; set; }
    public ArchiveCompression Compression { get; set; }

    /// <summary>Adds the paths; returns why some were not added, or null when nothing was refused.</summary>
    public string? Add(IEnumerable<string> paths)
    {
        var taken = new List<string>();
        string? problem = null;
        foreach (var path in paths)
        {
            string full;
            try
            {
                full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                problem ??= $"Can't add {path}: {ex.Message}";
                continue;
            }
            var isDirectory = Directory.Exists(full);
            if (!isDirectory && !File.Exists(full))
            {
                problem ??= $"Can't find {path}.";
                continue;
            }
            var name = Path.GetFileName(full);
            if (name.Length == 0)
            {
                problem ??= "Choose a folder or file, not a drive root.";
                continue;
            }
            if (Items.Any(item => SamePath(item.Path, full) || (item.IsDirectory && IsInside(full, item.Path))))
                continue;
            var inside = isDirectory ? Items.Where(item => IsInside(item.Path, full)).ToList() : [];
            // Names are compared as the archive compares them, ignoring case.
            if (Items.Except(inside).Any(item => string.Equals(item.Name, name, StringComparison.OrdinalIgnoreCase)))
            {
                taken.Add(name);
                continue;
            }
            foreach (var item in inside)
                Items.Remove(item);
            Items.Add(new SourceRow(full, isDirectory));
        }
        return taken switch
        {
            [] => problem,
            [var name] => $"Not added: an item named “{name}” is already in the list.",
            _ => $"Not added: {taken.Count} items have the names of items already in the list."
        };
    }

    /// <summary>
    /// A path beside the first item that no file or folder uses yet. One item gives its name, several from one folder
    /// that folder's name, others “Archive”.
    /// </summary>
    public string DefaultPath() =>
        Items.Count == 0 ? "" : Unique(Path.GetDirectoryName(Items[0].Path)!, DefaultName());

    /// <summary>
    /// The archive the Save as text names: a folder gets the default name inside it, and a name without an archive
    /// extension gets the format's. Null when the text is not a full path.
    /// </summary>
    public string? Resolve(string text)
    {
        text = text.Trim();
        if (text.Length == 0 || !Path.IsPathFullyQualified(text))
            return null;
        string full;
        try
        {
            full = Path.GetFullPath(text);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
        if (Directory.Exists(full) || Path.EndsInDirectorySeparator(text))
            return Unique(full, DefaultName());
        return FormatOf(full) is null ? full + Extension(Format) : full;
    }

    public static string Extension(ArchiveFormat format) => format == ArchiveFormat.TarGZip ? ".tar.gz" : ".zip";

    /// <summary>The format a file name asks for by its extension, or null.</summary>
    public static ArchiveFormat? FormatOf(string path) =>
        path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) ? ArchiveFormat.Zip :
        path.EndsWith(".tar.gz", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".tgz", StringComparison.OrdinalIgnoreCase)
            ? ArchiveFormat.TarGZip
            : null;

    /// <summary>The path with the extension of <paramref name="format"/> in place of its archive extension.</summary>
    public static string WithExtension(string path, ArchiveFormat format)
    {
        if (FormatOf(path) == format)
            return path;
        var known = ArchiveExtensions.FirstOrDefault(extension => path.EndsWith(extension, StringComparison.OrdinalIgnoreCase));
        return (known is null ? path : path[..^known.Length]) + Extension(format);
    }

    public static bool SamePath(string? a, string? b) => string.Equals(a, b, PathComparison);

    private string DefaultName()
    {
        if (Items.Count == 0)
            return "Archive";
        var first = Items[0];
        string name;
        if (Items.Count == 1)
        {
            name = first.IsDirectory ? first.Name : Path.GetFileNameWithoutExtension(first.Name);
            if (name.Length == 0)
                name = first.Name;
        }
        else
        {
            var folder = Path.GetDirectoryName(first.Path);
            name = Items.All(item => SamePath(Path.GetDirectoryName(item.Path), folder)) ? Path.GetFileName(folder) ?? "" : "";
        }
        return name.Length > 0 ? name : "Archive";
    }

    private string Unique(string folder, string name)
    {
        var extension = Extension(Format);
        var path = Path.Combine(folder, name + extension);
        for (var i = 2; File.Exists(path) || Directory.Exists(path); i++)
            path = Path.Combine(folder, $"{name} ({i}){extension}");
        return path;
    }

    private static bool IsInside(string path, string folder) =>
        path.StartsWith(Path.TrimEndingDirectorySeparator(folder) + Path.DirectorySeparatorChar, PathComparison);
}

/// <summary>A file or folder to add to a new archive.</summary>
public sealed class SourceRow
{
    internal SourceRow(string path, bool isDirectory)
    {
        Path = path;
        Name = System.IO.Path.GetFileName(path);
        IsDirectory = isDirectory;
        try
        {
            FileSystemInfo info = isDirectory ? new DirectoryInfo(path) : new FileInfo(path);
            ModifiedText = Format.Date(info.LastWriteTime);
            if (info is FileInfo file)
                SizeText = Format.Size(file.Length);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary>The full path, shown as the row's tooltip.</summary>
    public string Path { get; }
    public string Name { get; }
    public bool IsDirectory { get; }
    public string SizeText { get; } = "";
    public string ModifiedText { get; } = "";
}
