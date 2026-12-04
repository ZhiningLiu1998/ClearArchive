using System.Formats.Tar;
using SharpCompress.Archives;
using SharpCompress.Common;

namespace NoZip.Core;

public sealed partial class ArchiveService
{
    public Task<VerificationResult> VerifyAsync(
        string path,
        string? password = null,
        IProgress<ArchiveProgress>? progress = null,
        CancellationToken cancellationToken = default) =>
        Task.Run(() => WithPasswordErrors(() => VerifyCoreAsync(path, password, progress, cancellationToken)),
            cancellationToken);

    private static async Task<VerificationResult> VerifyCoreAsync(
        string path, string? password, IProgress<ArchiveProgress>? progress, CancellationToken token)
    {
        var fullPath = ValidateArchivePath(path);
        var listing = await ReadListingWithPasswordAsync(fullPath, password, token).ConfigureAwait(false);
        if (listing.Entries.Any(x => x.IsAnti))
            throw new NotSupportedException("Archives with deletion entries are not supported.");
        var files = listing.Entries.Where(x => !x.Item.IsDirectory && !x.IsLink).ToArray();
        if (string.IsNullOrEmpty(password) && files.Any(x => x.Item.IsEncrypted))
            throw new ArchivePasswordException();
        if (files.Select(x => x.Item.Key).Distinct(StringComparer.Ordinal).Count() != files.Length)
            throw new InvalidDataException("The archive has duplicate file names.");
        var remaining = files.ToDictionary(x => x.Item.Key, StringComparer.Ordinal);
        var totalBytes = files.Sum(x => x.Item.Size);
        var completed = 0;
        long processed = 0;
        void Report(string entry) => progress?.Report(new(entry, processed, totalBytes, completed, files.Length));
        async Task Verify(EntryInfo info, Func<Stream> openStream, Action? abort = null)
        {
            Stream? input = null;
            try
            {
                input = openStream();
                await CopyVerifiedEntryAsync(info, input, Stream.Null, count =>
                {
                    processed = checked(processed + count);
                    Report(info.Item.Key);
                }, token).ConfigureAwait(false);
            }
            catch (Exception error) when (info.Item.IsEncrypted && IsEncryptedDataError(error))
            {
                abort?.Invoke();
                throw new ArchivePasswordException("The password is incorrect, or the encrypted data is damaged.", error);
            }
            catch
            {
                abort?.Invoke();
                throw;
            }
            finally { input?.Dispose(); }
            completed++;
            Report(info.Item.Key);
        }
        Report("");
        using var source = File.OpenRead(fullPath);
        if (listing.Kind == SourceKind.SingleCompressed)
        {
            await Verify(files.Single(), () => Decode(source, listing.Compression, token)).ConfigureAwait(false);
            ValidateCompressedEnd(source, listing.Compression);
        }
        else if (listing.Kind == SourceKind.Tar)
        {
            using var decoded = listing.Compression == OuterCompression.None ? source : Decode(source, listing.Compression, token);
            using var tar = new TarReader(decoded, leaveOpen: true);
            TarEntry? entry;
            while ((entry = await tar.GetNextEntryAsync(copyData: false, token).ConfigureAwait(false)) is not null)
            {
                token.ThrowIfCancellationRequested();
                if (remaining.Remove(entry.Name, out var info))
                    await Verify(info, () => entry.DataStream ?? Stream.Null).ConfigureAwait(false);
            }
            await decoded.CopyToAsync(Stream.Null, token).ConfigureAwait(false);
            ValidateCompressedEnd(source, listing.Compression);
        }
        else
        {
            using var archive = ArchiveFactory.Open(source, Options(password));
            var entries = archive.Entries.ToArray();
            if (archive.IsSolid || archive.Type == ArchiveType.SevenZip)
            {
                using var reader = archive.ExtractAllEntries();
                using var registration = token.Register(reader.Cancel);
                try
                {
                    while (await reader.MoveToNextEntryAsync(token).ConfigureAwait(false))
                    {
                        token.ThrowIfCancellationRequested();
                        if (reader.Entry.Key is { } key && remaining.Remove(key, out var info))
                        {
                            RejectLink(reader.Entry);
                            await Verify(info, reader.OpenEntryStream, reader.Cancel).ConfigureAwait(false);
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
            else
            {
                foreach (var entry in entries)
                {
                    token.ThrowIfCancellationRequested();
                    if (entry.Key is { } key && remaining.Remove(key, out var info))
                    {
                        RejectLink(entry);
                        await Verify(info, entry.OpenEntryStream).ConfigureAwait(false);
                    }
                }
            }
        }
        token.ThrowIfCancellationRequested();
        if (completed != files.Length)
            throw new InvalidDataException("The archive changed or ended before all files were checked.");
        return new(fullPath, completed, listing.Entries.Count(x => x.IsLink));
    }
}
