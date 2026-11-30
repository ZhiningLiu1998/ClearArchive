using System.Globalization;

namespace ClearArchive.App;

/// <summary>A row in the entry list. Search results show the full archive path.</summary>
public sealed class EntryRow
{
    internal EntryRow(ArchiveNode node, bool showPath)
    {
        Node = node;
        Name = showPath ? node.Path : node.Name;
    }

    internal ArchiveNode Node { get; }
    public string Name { get; }
    public bool IsDirectory => Node.IsDirectory;

    // Single-stream formats and compressed TAR files do not record one of the two sizes.
    public string SizeText => Node.Size == 0 && Node.PackedSize > 0 ? "" : Format.Size(Node.Size);
    public string PackedText => Node.PackedSize == 0 && Node.Size > 0 ? "" : Format.Size(Node.PackedSize);
    public string ModifiedText => Format.Date(Node.Modified);
}

/// <summary>A breadcrumb button for a folder on the current path.</summary>
public sealed class Crumb
{
    internal Crumb(ArchiveNode folder, string label, bool isFirst, bool isLast)
    {
        Folder = folder;
        Label = label;
        IsFirst = isFirst;
        IsLast = isLast;
    }

    internal ArchiveNode Folder { get; }
    public string Label { get; }
    public bool IsFirst { get; }
    public bool IsLast { get; }
}

internal static class Format
{
    private static readonly string[] Units = ["B", "KB", "MB", "GB", "TB"];

    public static string Size(long bytes)
    {
        if (bytes < 1024)
            return bytes.ToString(CultureInfo.CurrentCulture) + " B";
        double value = bytes;
        var unit = 0;
        while (value >= 1024 && unit < Units.Length - 1)
        {
            value /= 1024;
            unit++;
        }
        return value.ToString(value < 10 ? "0.#" : "0", CultureInfo.CurrentCulture) + " " + Units[unit];
    }

    public static string Date(DateTime? value)
    {
        if (value is not { } time)
            return "";
        // ZIP stores local time without a zone; formats that store UTC are shown in local time.
        if (time.Kind == DateTimeKind.Utc)
            time = time.ToLocalTime();
        return time.ToString("g", CultureInfo.CurrentCulture);
    }

    public static string Count(int count, string noun) =>
        count.ToString("N0", CultureInfo.CurrentCulture) + " " + (count == 1 ? noun : noun + "s");
}
