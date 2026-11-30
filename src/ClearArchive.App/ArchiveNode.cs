using ClearArchive.Core;

namespace ClearArchive.App;

/// <summary>A file or folder in the archive tree. Folders without an archive entry are implicit.</summary>
internal sealed class ArchiveNode
{
    private static readonly char[] Separators = ['/', '\\'];
    private List<ArchiveNode>? _children;
    private Dictionary<string, ArchiveNode>? _folders;

    private ArchiveNode(string name, string path, ArchiveNode? parent, bool isDirectory)
    {
        Name = name;
        Path = path;
        Parent = parent;
        IsDirectory = isDirectory;
    }

    public string Name { get; }

    /// <summary>Slash-separated path from the archive root; empty for the root.</summary>
    public string Path { get; }

    public ArchiveNode? Parent { get; }
    public bool IsDirectory { get; }

    /// <summary>The original entry key, or null for the root and implicit folders.</summary>
    public string? Key { get; private set; }

    /// <summary>Uncompressed bytes; for folders, the total of their files.</summary>
    public long Size { get; private set; }

    /// <summary>Compressed bytes; for folders, the total of their files.</summary>
    public long PackedSize { get; private set; }

    public DateTime? Modified { get; private set; }
    public int FileCount { get; private set; }
    public IReadOnlyList<ArchiveNode> Children => _children ?? (IReadOnlyList<ArchiveNode>)[];

    /// <summary>The key to request when this node is selected for extraction.</summary>
    public string SelectionKey => Key ?? Path;

    public static ArchiveNode Build(IEnumerable<ArchiveItem> items)
    {
        var root = new ArchiveNode("", "", null, isDirectory: true);
        foreach (var item in items)
        {
            var segments = item.Key.Split(Separators, StringSplitOptions.RemoveEmptyEntries)
                .Where(segment => segment != ".")
                .ToArray();
            if (segments.Length == 0)
                continue;

            var parent = root;
            var folderDepth = item.IsDirectory ? segments.Length : segments.Length - 1;
            for (var i = 0; i < folderDepth; i++)
                parent = parent.GetOrAddFolder(segments[i]);

            if (item.IsDirectory)
            {
                parent.Key ??= item.Key;
                parent.Modified ??= item.Modified;
                continue;
            }

            var name = segments[^1];
            parent.Add(new ArchiveNode(name, Join(parent.Path, name), parent, isDirectory: false)
            {
                Key = item.Key,
                Size = item.Size,
                PackedSize = item.CompressedSize,
                Modified = item.Modified
            });
            for (var folder = parent; folder is not null; folder = folder.Parent)
            {
                folder.Size += item.Size;
                folder.PackedSize += item.CompressedSize;
                folder.FileCount++;
            }
        }

        return root;
    }

    /// <summary>Descendants whose name contains the query, in tree order.</summary>
    public IEnumerable<ArchiveNode> Search(string query)
    {
        var pending = new Stack<ArchiveNode>(Children.Reverse());
        while (pending.TryPop(out var node))
        {
            if (node.Name.Contains(query, StringComparison.OrdinalIgnoreCase))
                yield return node;
            for (var i = node.Children.Count - 1; i >= 0; i--)
                pending.Push(node.Children[i]);
        }
    }

    public IEnumerable<ArchiveNode> AncestorsAndSelf()
    {
        var chain = new List<ArchiveNode>();
        for (var node = this; node is not null; node = node.Parent)
            chain.Add(node);
        chain.Reverse();
        return chain;
    }

    private ArchiveNode GetOrAddFolder(string name)
    {
        _folders ??= new Dictionary<string, ArchiveNode>(StringComparer.Ordinal);
        if (!_folders.TryGetValue(name, out var folder))
        {
            folder = new ArchiveNode(name, Join(Path, name), this, isDirectory: true);
            _folders.Add(name, folder);
            Add(folder);
        }
        return folder;
    }

    private void Add(ArchiveNode child) => (_children ??= []).Add(child);

    private static string Join(string parent, string name) => parent.Length == 0 ? name : parent + "/" + name;
}
