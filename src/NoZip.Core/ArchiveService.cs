using System.Formats.Tar;
using SharpCompress.Archives;
using SharpCompress.Archives.Tar;
using SharpCompress.Archives.SevenZip;
using SharpCompress.Common;
using SharpCompress.Common.Rar;
using SharpCompress.Common.SevenZip;
using SharpCompress.Compressors.BZip2;
using SharpCompress.Compressors.Deflate;
using SharpCompress.Readers;

namespace NoZip.Core;

public sealed partial class ArchiveService : IArchiveService
{
    public Task<ArchiveContents> OpenAsync(
        string path,
        string? password = null,
        CancellationToken cancellationToken = default) =>
        Task.Run(() => WithPasswordErrors(async () =>
        {
            var fullPath = ValidateArchivePath(path);
            var listing = await ReadListingWithPasswordAsync(fullPath, password, cancellationToken).ConfigureAwait(false);
            return new ArchiveContents(fullPath, listing.Entries.Select(x => x.Item).ToArray(), listing.Format);
        }), cancellationToken);

    public Task<ExtractionResult> ExtractAsync(
        ExtractionRequest request,
        IProgress<ExtractionProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var snapshot = request with { SelectedKeys = request.SelectedKeys?.ToArray() };
        return Task.Run(() => WithPasswordErrors(() =>
            ExtractCoreAsync(snapshot, progress, cancellationToken)), cancellationToken);
    }

    private static async Task<ExtractionResult> ExtractCoreAsync(
        ExtractionRequest request,
        IProgress<ExtractionProgress>? progress,
        CancellationToken token)
    {
        var archivePath = ValidateArchivePath(request.ArchivePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.Destination);
        if (!Enum.IsDefined(request.Overwrite))
            throw new ArgumentOutOfRangeException(nameof(request), "Unknown overwrite policy.");
        var destination = Path.TrimEndingDirectorySeparator(Path.GetFullPath(request.Destination));
        ExtractionPaths.EnsureNoLinks(destination);
        token.ThrowIfCancellationRequested();
        if (request.SelectedKeys is { Count: 0 })
            return new ExtractionResult(0, 0, destination);

        var listing = await ReadListingWithPasswordAsync(archivePath, request.Password, token).ConfigureAwait(false);
        var selected = SelectEntries(listing.Entries, request.SelectedKeys);
        var skippedLinks = selected.RemoveAll(x => x.IsLink);
        var plan = PlanExtraction(selected, destination, archivePath);
        if (string.IsNullOrEmpty(request.Password) && selected.Any(x => x.Item.IsEncrypted))
            throw new ArchivePasswordException();
        var state = new ExtractionState(plan, progress);
        state.Report("");
        if (plan.Count == 0)
            return new ExtractionResult(0, 0, destination) { SkippedLinks = skippedLinks };
        ExtractionPaths.EnsureDirectory(destination);

        if (listing.Kind == SourceKind.SingleCompressed)
        {
            var entry = plan.Single();
            using var input = File.OpenRead(archivePath);
            await ExtractEntryAsync(entry, () => Decode(input, listing.Compression, token), null,
                request.Overwrite, state, token, () => ValidateCompressedEnd(input, listing.Compression))
                .ConfigureAwait(false);
        }
        else if (listing.Kind == SourceKind.Tar)
        {
            using var input = File.OpenRead(archivePath);
            using var decoded = listing.Compression == OuterCompression.None ? input : Decode(input, listing.Compression, token);
            using var reader = new TarReader(decoded, leaveOpen: true);
            var byKey = plan.ToDictionary(x => x.Info.Item.Key, StringComparer.Ordinal);
            TarEntry? entry;
            while ((entry = await reader.GetNextEntryAsync(copyData: false, token).ConfigureAwait(false)) is not null)
            {
                token.ThrowIfCancellationRequested();
                if (byKey.TryGetValue(entry.Name, out var planned))
                {
                    if (IsTarLink(entry))
                        throw new InvalidDataException($"Archive links are not extracted: {entry.Name}");
                    await ExtractEntryAsync(planned, () => entry.DataStream ?? Stream.Null, null,
                        request.Overwrite, state, token).ConfigureAwait(false);
                }
            }
            await decoded.CopyToAsync(Stream.Null, token).ConfigureAwait(false);
            ValidateCompressedEnd(input, listing.Compression);
        }
        else
        {
            using var input = File.OpenRead(archivePath);
            using var archive = ArchiveFactory.Open(input, Options(request.Password));
            // RAR's solid flag probes headers; load them first so its cipher is not restarted mid-header.
            var archiveEntries = archive.Entries.ToArray();
            if (archive.IsSolid || archive.Type == ArchiveType.SevenZip)
            {
                using var reader = archive.ExtractAllEntries();
                await ExtractReaderAsync(reader, plan, request.Overwrite, state, token).ConfigureAwait(false);
            }
            else
            {
                var byKey = plan.ToDictionary(x => x.Info.Item.Key, StringComparer.Ordinal);
                foreach (var entry in archiveEntries)
                {
                    token.ThrowIfCancellationRequested();
                    if (entry.Key is not null && byKey.TryGetValue(entry.Key, out var planned))
                    {
                        RejectLink(entry);
                        await ExtractEntryAsync(planned, entry.OpenEntryStream, null,
                            request.Overwrite, state, token).ConfigureAwait(false);
                    }
                }
            }
        }
        token.ThrowIfCancellationRequested();
        if (state.Completed != state.TotalFiles)
            throw new InvalidDataException("The archive changed or ended before all selected files were read.");
        return new ExtractionResult(state.Extracted, state.Skipped, destination) { SkippedLinks = skippedLinks };
    }

    private static async Task ExtractReaderAsync(
        IReader reader,
        IReadOnlyList<PlannedEntry> plan,
        OverwritePolicy overwrite,
        ExtractionState state,
        CancellationToken token)
    {
        var byKey = plan.ToDictionary(x => x.Info.Item.Key, StringComparer.Ordinal);
        using var registration = token.Register(reader.Cancel);
        try
        {
            while (await reader.MoveToNextEntryAsync(token).ConfigureAwait(false))
            {
                token.ThrowIfCancellationRequested();
                if (reader.Entry.Key is not null && byKey.TryGetValue(reader.Entry.Key, out var planned))
                {
                    RejectLink(reader.Entry);
                    await ExtractEntryAsync(planned, reader.OpenEntryStream, reader.Cancel,
                        overwrite, state, token).ConfigureAwait(false);
                }
            }
        }
        catch (Exception) when (token.IsCancellationRequested)
        {
            throw new OperationCanceledException(token);
        }
        catch
        {
            reader.Cancel();
            throw;
        }
    }

    private static async Task ExtractEntryAsync(
        PlannedEntry planned,
        Func<Stream> openStream,
        Action? abortReader,
        OverwritePolicy overwrite,
        ExtractionState state,
        CancellationToken token,
        Action? validateEnd = null)
    {
        var item = planned.Info.Item;
        token.ThrowIfCancellationRequested();
        ExtractionPaths.EnsureNoLinks(planned.Path);
        if (item.IsDirectory)
        {
            ExtractionPaths.EnsureDirectory(planned.Path);
            return;
        }
        if (Directory.Exists(planned.Path))
            throw new IOException($"A directory already exists at the file destination: {planned.Path}");
        if (File.Exists(planned.Path) && overwrite == OverwritePolicy.Skip)
        {
            state.Skipped++;
            state.Report(item.Key);
            return;
        }

        var parent = Path.GetDirectoryName(planned.Path)!;
        ExtractionPaths.EnsureDirectory(parent);
        var temporary = Path.Combine(parent, $".nozip-{Guid.NewGuid():N}.partial");
        Stream? source = null;
        try
        {
            source = openStream();
            using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write,
                FileShare.None, 81920, FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                await CopyVerifiedEntryAsync(planned.Info, source, output, count =>
                {
                    state.BytesWritten = checked(state.BytesWritten + count);
                    state.Report(item.Key);
                }, token).ConfigureAwait(false);
                await output.FlushAsync(token).ConfigureAwait(false);
            }

            validateEnd?.Invoke();
            source.Dispose();
            source = null;
            token.ThrowIfCancellationRequested();
            ExtractionPaths.EnsureNoLinks(planned.Path);
            if (item.Modified is { Year: >= 1601 } modified)
                File.SetLastWriteTimeUtc(temporary, modified.ToUniversalTime());
            try
            {
                File.Move(temporary, planned.Path, overwrite == OverwritePolicy.Overwrite);
                state.Extracted++;
            }
            catch (IOException) when (overwrite == OverwritePolicy.Skip && File.Exists(planned.Path))
            {
                // Another writer created the destination after the initial existence check.
                state.Skipped++;
            }
            state.Report(item.Key);
        }
        catch (Exception error) when (item.IsEncrypted && IsEncryptedDataError(error))
        {
            abortReader?.Invoke();
            throw new ArchivePasswordException("The password is incorrect, or the encrypted data is damaged.", error);
        }
        catch
        {
            abortReader?.Invoke();
            throw;
        }
        finally
        {
            try
            {
                source?.Dispose();
            }
            finally
            {
                if (File.Exists(temporary))
                    File.Delete(temporary);
            }
        }
    }

    private static async Task CopyVerifiedEntryAsync(
        EntryInfo info, Stream source, Stream output, Action<int> progress, CancellationToken token)
    {
        var crc = info.Crc.HasValue ? new CRC32() : null;
        long written = 0;
        var buffer = new byte[81920];
        int count;
        while ((count = await source.ReadAsync(buffer, token).ConfigureAwait(false)) != 0)
        {
            token.ThrowIfCancellationRequested();
            await output.WriteAsync(buffer.AsMemory(0, count), token).ConfigureAwait(false);
            crc?.SlurpBlock(buffer, 0, count);
            written = checked(written + count);
            progress(count);
        }
        if (info.ExpectedSize is { } expected && written != expected)
            throw new InvalidDataException($"The extracted size does not match the archive entry: {info.Item.Key}");
        if (crc is not null && unchecked((uint)crc.Crc32Result) != info.Crc)
            throw new InvalidDataException($"The file checksum is incorrect (damaged archive or wrong password): {info.Item.Key}");
    }

    private static List<EntryInfo> SelectEntries(IReadOnlyList<EntryInfo> entries, IReadOnlyList<string>? keys)
    {
        if (keys is null)
            return entries.ToList();
        var selected = new HashSet<EntryInfo>();
        foreach (var key in keys)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(key);
            var normalized = SelectionKey(key);
            var directory = normalized + "/";
            var rootDirectory = normalized.Length == 0 &&
                entries.Any(x => x.Item.IsDirectory && x.Item.Key.Equals(key, StringComparison.Ordinal));
            var matches = entries.Where(x =>
                rootDirectory ||
                x.Item.Key.Equals(key, StringComparison.Ordinal) ||
                SelectionKey(x.Item.Key).Equals(normalized, StringComparison.Ordinal) ||
                SelectionKey(x.Item.Key).StartsWith(directory, StringComparison.Ordinal)).ToArray();
            if (matches.Length == 0)
                throw new ArgumentException($"The selection is no longer in the archive: {key}", nameof(keys));
            selected.UnionWith(matches);
        }
        return entries.Where(selected.Contains).ToList();
    }

    private static string SelectionKey(string key) =>
        string.Join('/', key.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries).Where(x => x != "."));

    private static List<PlannedEntry> PlanExtraction(
        IEnumerable<EntryInfo> entries, string destination, string archivePath)
    {
        var result = new List<PlannedEntry>();
        var names = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        var explicitDirectories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var info in entries)
        {
            var item = info.Item;
            if (info.IsAnti)
                throw new InvalidDataException($"7z anti-items are not supported: {item.Key}");
            var relative = ExtractionPaths.NormalizeEntry(item.Key, item.IsDirectory);
            var path = ExtractionPaths.DestinationPath(destination, relative);
            if (path.Equals(archivePath, OperatingSystem.IsWindows()
                ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
                throw new IOException("The destination would replace the source archive.");
            ExtractionPaths.EnsureNoLinks(path);
            if (names.TryGetValue(relative, out var directory))
            {
                if (!directory || !item.IsDirectory)
                    throw new InvalidDataException($"Multiple archive entries use the same Windows path: {item.Key}");
            }
            names[relative] = item.IsDirectory;
            var parent = Path.GetDirectoryName(relative);
            while (!string.IsNullOrEmpty(parent))
            {
                if (names.TryGetValue(parent, out var parentIsDirectory) && !parentIsDirectory)
                    throw new InvalidDataException($"An archive file is also used as a directory: {item.Key}");
                names[parent] = true;
                parent = Path.GetDirectoryName(parent);
            }
            if (!item.IsDirectory || explicitDirectories.Add(relative))
                result.Add(new PlannedEntry(info, path));
        }
        return result;
    }

    private static async Task<ArchiveListing> ReadListingWithPasswordAsync(
        string path, string? password, CancellationToken token)
    {
        try
        {
            return await ReadListingAsync(path, password, token).ConfigureAwait(false);
        }
        catch (Exception error) when (password is not null && IsEncryptedDataError(error))
        {
            // Some encrypted-header decoders report a generic data error for a wrong password.
            // A password-free read establishes encryption before asking the user to retry.
            try
            {
                await ReadListingAsync(path, null, token).ConfigureAwait(false);
            }
            catch (SharpCompress.Common.CryptographicException)
            {
                throw new ArchivePasswordException(
                    "The password is incorrect, or the encrypted header is damaged.", error);
            }
            catch (Exception probeError) when (IsEncryptedDataError(probeError))
            {
            }
            throw;
        }
    }

    private static async Task<ArchiveListing> ReadListingAsync(
        string path, string? password, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        OuterCompression compression;
        using (var input = File.OpenRead(path))
            compression = DetectCompression(input);
        if (compression != OuterCompression.None)
        {
            bool isTar;
            using (var input = File.OpenRead(path))
            using (var decoded = Decode(input, compression, token))
            {
                var prefix = new byte[512];
                var length = await decoded.ReadAtLeastAsync(prefix, prefix.Length,
                    throwOnEndOfStream: false, cancellationToken: token).ConfigureAwait(false);
                isTar = length == prefix.Length && TarArchive.IsTarFile(new MemoryStream(prefix, false));
            }
            if (isTar)
                return await ReadTarListingAsync(path, compression, token).ConfigureAwait(false);

            var key = Path.GetFileNameWithoutExtension(path);
            DateTime? modified = null;
            if (compression == OuterCompression.GZip)
            {
                using var input = File.OpenRead(path);
                using var gzip = ArchiveFactory.Open(input, Options(password));
                var entry = gzip.Entries.Single();
                key = string.IsNullOrEmpty(entry.Key) ? key : entry.Key;
                modified = entry.LastModifiedTime;
            }
            if (string.IsNullOrEmpty(key))
                key = "contents";
            var item = new ArchiveItem(key, 0, new FileInfo(path).Length, false, false, modified);
            return new ArchiveListing(SourceKind.SingleCompressed, compression, CompressionName(compression),
                [new EntryInfo(item, null, null, false, false)]);
        }

        using (var input = File.OpenRead(path))
        using (var archive = ArchiveFactory.Open(input, Options(password)))
        {
            if (archive.Type is not (ArchiveType.Zip or ArchiveType.SevenZip or ArchiveType.Rar or ArchiveType.Tar))
                throw new NotSupportedException($"This archive format is not supported: {archive.Type}");
            if (archive.Type == ArchiveType.Tar)
                return await ReadTarListingAsync(path, OuterCompression.None, token).ConfigureAwait(false);
            var entries = new List<EntryInfo>();
            foreach (var entry in archive.Entries)
            {
                token.ThrowIfCancellationRequested();
                if (!entry.IsComplete)
                    throw new InvalidDataException("The archive is incomplete. Open a complete, single-volume archive.");
                entries.Add(Describe(entry, archive.Type));
            }
            var format = archive.Type switch
            {
                ArchiveType.SevenZip => "7z",
                ArchiveType.Tar => "TAR",
                ArchiveType.Rar => "RAR",
                _ => "ZIP"
            };
            return new ArchiveListing(SourceKind.Archive, compression, format, entries);
        }
    }

    private static async Task<ArchiveListing> ReadTarListingAsync(
        string path, OuterCompression compression, CancellationToken token)
    {
        using var input = File.OpenRead(path);
        using var decoded = compression == OuterCompression.None ? input : Decode(input, compression, token);
        using var reader = new TarReader(decoded, leaveOpen: true);
        var entries = new List<EntryInfo>();
        TarEntry? entry;
        while ((entry = await reader.GetNextEntryAsync(copyData: false, token).ConfigureAwait(false)) is not null)
        {
            token.ThrowIfCancellationRequested();
            if (entry.EntryType is not (TarEntryType.RegularFile or TarEntryType.V7RegularFile or
                TarEntryType.Directory or TarEntryType.SymbolicLink or TarEntryType.HardLink))
                throw new NotSupportedException($"This TAR entry type is not supported: {entry.Name}");
            entries.Add(new EntryInfo(new ArchiveItem(entry.Name, entry.Length,
                compression == OuterCompression.None ? entry.Length : 0,
                entry.EntryType == TarEntryType.Directory, false, entry.ModificationTime.UtcDateTime),
                entry.Length, null, IsTarLink(entry), false));
        }
        await decoded.CopyToAsync(Stream.Null, token).ConfigureAwait(false);
        ValidateCompressedEnd(input, compression);
        return new ArchiveListing(SourceKind.Tar, compression,
            compression == OuterCompression.None ? "TAR" : $"TAR + {CompressionName(compression)}", entries);
    }

    private static bool IsTarLink(TarEntry entry) =>
        entry.EntryType is TarEntryType.SymbolicLink or TarEntryType.HardLink;

    private static EntryInfo Describe(IEntry entry, ArchiveType type)
    {
        if (entry.Key is null)
            throw new InvalidDataException("The archive contains an entry without a name.");
        if (entry.Size < 0 || entry.CompressedSize < 0)
            throw new InvalidDataException($"The archive contains an invalid file size: {entry.Key}");
        uint? crc = null;
        if ((type == ArchiveType.Zip && (!entry.IsEncrypted || entry.Crc != 0)) || type == ArchiveType.Rar)
            crc = unchecked((uint)entry.Crc);
        else if (type == ArchiveType.SevenZip && entry.Crc != 0)
            crc = unchecked((uint)entry.Crc);
        return new EntryInfo(new ArchiveItem(entry.Key, entry.Size, entry.CompressedSize,
            entry.IsDirectory, entry.IsEncrypted, entry.LastModifiedTime), entry.Size, crc,
            IsLink(entry), entry is SevenZipArchiveEntry { IsAnti: true });
    }

    private static bool IsLink(IEntry entry)
    {
        if (!string.IsNullOrEmpty(entry.LinkTarget) || entry is RarEntry { IsRedir: true })
            return true;
        var attributes = unchecked((uint)(entry.Attrib ?? 0));
        var extended = unchecked((uint)((entry as SevenZipEntry)?.ExtendedAttrib ?? 0));
        return (attributes & (uint)FileAttributes.ReparsePoint) != 0 ||
            IsUnixLink(attributes) || IsUnixLink(attributes >> 16) ||
            IsUnixLink(extended) || IsUnixLink(extended >> 16);
    }

    private static bool IsUnixLink(uint mode) => (mode & 0xF000) == 0xA000;

    private static void RejectLink(IEntry entry)
    {
        if (IsLink(entry))
            throw new InvalidDataException($"Archive links are not extracted: {entry.Key}");
    }

    private static ReaderOptions Options(string? password) =>
        new() { Password = password, LeaveStreamOpen = true };

    private static async Task<T> WithPasswordErrors<T>(Func<Task<T>> action)
    {
        try
        {
            return await action().ConfigureAwait(false);
        }
        catch (SharpCompress.Common.CryptographicException error)
        {
            throw new ArchivePasswordException("The archive password is missing or incorrect.", error);
        }
        catch (System.Security.Cryptography.CryptographicException error)
        {
            throw new ArchivePasswordException("The archive password is missing or incorrect.", error);
        }
        catch (SharpCompressException error)
        {
            throw new InvalidDataException("The archive is damaged or uses an unsupported compression method.", error);
        }
    }

    private static bool IsEncryptedDataError(Exception error) =>
        error is InvalidDataException or EndOfStreamException or InvalidOperationException or SharpCompressException or
            System.Security.Cryptography.CryptographicException;

    private static string ValidateArchivePath(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var fullPath = Path.GetFullPath(path);
        if (!File.Exists(fullPath))
            throw new FileNotFoundException("The archive file does not exist.", fullPath);
        return fullPath;
    }

    private static OuterCompression DetectCompression(Stream input)
    {
        Span<byte> signature = stackalloc byte[6];
        var count = input.Read(signature);
        if (count >= 2 && signature[0] == 0x1F && signature[1] == 0x8B)
            return OuterCompression.GZip;
        if (count >= 3 && signature[0] == 'B' && signature[1] == 'Z' && signature[2] == 'h')
            return OuterCompression.BZip2;
        if (count == 6 && signature.SequenceEqual(new byte[] { 0xFD, 0x37, 0x7A, 0x58, 0x5A, 0x00 }))
            return OuterCompression.Xz;
        return OuterCompression.None;
    }

    private static Stream Decode(Stream input, OuterCompression compression, CancellationToken token) => compression switch
    {
        OuterCompression.GZip => new CheckedGZipStream(input),
        OuterCompression.BZip2 => new BZip2Stream(input, SharpCompress.Compressors.CompressionMode.Decompress, true),
        OuterCompression.Xz => new CheckedXzStream(input, token),
        _ => throw new ArgumentOutOfRangeException(nameof(compression))
    };

    private static void ValidateCompressedEnd(Stream input, OuterCompression compression)
    {
        if (compression != OuterCompression.Xz)
            return;
        // XZStream decodes one stream. Do not silently discard concatenated streams.
        var padding = 0;
        int next;
        while ((next = input.ReadByte()) == 0)
            padding++;
        if (next != -1 || padding % 4 != 0)
            throw new NotSupportedException("Concatenated XZ streams are not supported.");
    }

    private static string CompressionName(OuterCompression compression) => compression switch
    {
        OuterCompression.GZip => "GZip",
        OuterCompression.BZip2 => "BZip2",
        OuterCompression.Xz => "XZ",
        _ => throw new ArgumentOutOfRangeException(nameof(compression))
    };

    private enum SourceKind { Archive, Tar, SingleCompressed }
    private enum OuterCompression { None, GZip, BZip2, Xz }
    private sealed record EntryInfo(ArchiveItem Item, long? ExpectedSize, uint? Crc, bool IsLink, bool IsAnti);
    private sealed record PlannedEntry(EntryInfo Info, string Path);
    private sealed record ArchiveListing(SourceKind Kind, OuterCompression Compression,
        string Format, IReadOnlyList<EntryInfo> Entries);

    private sealed class ExtractionState
    {
        private readonly IProgress<ExtractionProgress>? progress;
        public ExtractionState(IReadOnlyList<PlannedEntry> entries, IProgress<ExtractionProgress>? progress)
        {
            this.progress = progress;
            TotalFiles = entries.Count(x => !x.Info.Item.IsDirectory);
            TotalBytes = entries.Where(x => !x.Info.Item.IsDirectory).Sum(x => x.Info.Item.Size);
        }
        public long TotalBytes { get; }
        public int TotalFiles { get; }
        public int Extracted { get; set; }
        public int Skipped { get; set; }
        public int Completed => Extracted + Skipped;
        public long BytesWritten { get; set; }
        public void Report(string entry) =>
            progress?.Report(new ExtractionProgress(entry, BytesWritten, TotalBytes, Completed, TotalFiles));
    }
}
