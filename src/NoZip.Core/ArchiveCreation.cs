using System.Formats.Tar;
using System.IO.Compression;

namespace NoZip.Core;

public sealed partial class ArchiveService
{
    public Task<CreationResult> CreateAsync(
        CreationRequest request,
        IProgress<ArchiveProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.Sources);
        var snapshot = request with { Sources = request.Sources.ToArray() };
        return Task.Run(() => CreateCoreAsync(snapshot, progress, cancellationToken), cancellationToken);
    }

    private static async Task<CreationResult> CreateCoreAsync(
        CreationRequest request, IProgress<ArchiveProgress>? progress, CancellationToken token)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(request.Destination);
        if (!Enum.IsDefined(request.Format) || !Enum.IsDefined(request.Compression))
            throw new ArgumentOutOfRangeException(nameof(request), "Choose a supported archive format and compression level.");
        var destination = Path.GetFullPath(request.Destination);
        ExtractionPaths.EnsureNoLinks(destination);
        if (Directory.Exists(destination) || (!request.Overwrite && File.Exists(destination)))
            throw new IOException("The destination already exists. Choose another name or confirm replacement.");
        var entries = PlanCreation(request.Sources, destination, token);
        var totalBytes = entries.Sum(x => x.Bytes);
        var totalFiles = entries.Count(x => !x.Directory);
        var parent = Path.GetDirectoryName(destination)!;
        ExtractionPaths.EnsureDirectory(parent);
        var temporary = Path.Combine(parent, $".nozip-{Guid.NewGuid():N}.partial");
        long processed = 0;
        var completed = 0;
        void Report(string name, int bytes = 0)
        {
            processed = checked(processed + bytes);
            progress?.Report(new(name, processed, totalBytes, completed, totalFiles));
        }
        var level = request.Compression switch
        {
            ArchiveCompression.Store => CompressionLevel.NoCompression,
            ArchiveCompression.Fastest => CompressionLevel.Fastest,
            ArchiveCompression.Smallest => CompressionLevel.SmallestSize,
            _ => CompressionLevel.Optimal
        };
        try
        {
            Report("");
            using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write,
                FileShare.None, 81920, FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                if (request.Format == ArchiveFormat.Zip)
                {
                    using var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true);
                    foreach (var item in entries)
                    {
                        token.ThrowIfCancellationRequested();
                        var entry = zip.CreateEntry(item.Name + (item.Directory ? "/" : ""), level);
                        entry.LastWriteTime = new DateTimeOffset(item.Modified.Year is < 1980 or > 2107
                            ? new DateTime(1980, 1, 1, 0, 0, 0, DateTimeKind.Utc) : item.Modified);
                        if (!item.Directory)
                        {
                            using var input = OpenCreationSource(item);
                            using var data = entry.Open();
                            var buffer = new byte[81920];
                            int count;
                            while ((count = await input.ReadAsync(buffer, token).ConfigureAwait(false)) != 0)
                            {
                                await data.WriteAsync(buffer.AsMemory(0, count), token).ConfigureAwait(false);
                                Report(item.Name, count);
                            }
                            if (input.Position != item.Bytes)
                                throw new IOException($"The source changed while being compressed: {item.Path}");
                            completed++;
                        }
                        Report(item.Name);
                    }
                }
                else
                {
                    using var gzip = new GZipStream(output, level, leaveOpen: true);
                    await using var tar = new TarWriter(gzip, TarEntryFormat.Pax, leaveOpen: true);
                    foreach (var item in entries)
                    {
                        token.ThrowIfCancellationRequested();
                        var entry = new PaxTarEntry(item.Directory ? TarEntryType.Directory : TarEntryType.RegularFile,
                            item.Name) { ModificationTime = item.Modified };
                        if (item.Directory)
                            await tar.WriteEntryAsync(entry, token).ConfigureAwait(false);
                        else
                        {
                            using var input = OpenCreationSource(item);
                            using var tracked = new CreationReadStream(input, count => Report(item.Name, count), token);
                            entry.DataStream = tracked;
                            await tar.WriteEntryAsync(entry, token).ConfigureAwait(false);
                            if (input.Position != item.Bytes)
                                throw new IOException($"The source changed while being compressed: {item.Path}");
                            completed++;
                        }
                        Report(item.Name);
                    }
                }
                await output.FlushAsync(token).ConfigureAwait(false);
                output.Flush(flushToDisk: true);
            }
            token.ThrowIfCancellationRequested();
            ExtractionPaths.EnsureNoLinks(destination);
            File.Move(temporary, destination, request.Overwrite);
            return new(destination, totalFiles, totalBytes);
        }
        finally
        {
            if (File.Exists(temporary))
                File.Delete(temporary);
        }
    }

    private static List<CreationEntry> PlanCreation(
        IReadOnlyList<string> sources, string destination, CancellationToken token)
    {
        if (sources.Count == 0)
            throw new ArgumentException("Choose at least one file or folder.", nameof(sources));
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var roots = sources.Select(path =>
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(path);
            return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        }).Distinct(comparer).ToArray();
        var entries = new List<CreationEntry>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in roots)
        {
            token.ThrowIfCancellationRequested();
            // A selected parent already includes this source.
            if (roots.Any(other => !comparer.Equals(root, other) && Directory.Exists(other) &&
                root.StartsWith(other + Path.DirectorySeparatorChar, comparison)))
                continue;
            var stack = new Stack<(string Path, string Name)>();
            stack.Push((root, Path.GetFileName(root)));
            while (stack.TryPop(out var current))
            {
                token.ThrowIfCancellationRequested();
                ExtractionPaths.EnsureNoLinks(current.Path);
                var attributes = File.GetAttributes(current.Path);
                var isDirectory = (attributes & FileAttributes.Directory) != 0;
                if (comparer.Equals(destination, current.Path) ||
                    (isDirectory && destination.StartsWith(current.Path + Path.DirectorySeparatorChar, comparison)))
                    throw new IOException("Save the archive outside the files or folders being compressed.");
                if (string.IsNullOrEmpty(current.Name))
                    throw new IOException("Choose a folder or file, not a drive root.");
                var name = ExtractionPaths.NormalizeEntry(current.Name, isDirectory).Replace(Path.DirectorySeparatorChar, '/');
                if (!names.Add(name))
                    throw new IOException($"More than one source would have the archive name \"{name}\". Choose them separately.");
                var bytes = isDirectory ? 0 : new FileInfo(current.Path).Length;
                entries.Add(new(current.Path, name, isDirectory, bytes, File.GetLastWriteTimeUtc(current.Path)));
                if (isDirectory)
                    foreach (var child in Directory.EnumerateFileSystemEntries(current.Path).OrderDescending(comparer))
                        stack.Push((child, name + "/" + Path.GetFileName(child)));
            }
        }
        return entries;
    }

    private static FileStream OpenCreationSource(CreationEntry entry)
    {
        ExtractionPaths.EnsureNoLinks(entry.Path);
        var input = new FileStream(entry.Path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        if (input.Length == entry.Bytes)
            return input;
        input.Dispose();
        throw new IOException($"The source changed while being compressed: {entry.Path}");
    }

    private sealed record CreationEntry(string Path, string Name, bool Directory, long Bytes, DateTime Modified);

    private sealed class CreationReadStream(Stream input, Action<int> progress, CancellationToken token) : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => input.CanSeek;
        public override bool CanWrite => false;
        public override long Length => input.Length;
        public override long Position { get => input.Position; set => input.Position = value; }
        public override int Read(byte[] buffer, int offset, int count)
        {
            token.ThrowIfCancellationRequested();
            var read = input.Read(buffer, offset, count);
            progress(read);
            return read;
        }
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            token.ThrowIfCancellationRequested();
            var read = await input.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            progress(read);
            return read;
        }
        public override long Seek(long offset, SeekOrigin origin) => input.Seek(offset, origin);
        public override void Flush() { }
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
