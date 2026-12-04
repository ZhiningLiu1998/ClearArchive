namespace NoZip.Core;

public interface IArchiveService
{
    Task<ArchiveContents> OpenAsync(
        string path,
        string? password = null,
        CancellationToken cancellationToken = default);

    Task<ExtractionResult> ExtractAsync(
        ExtractionRequest request,
        IProgress<ExtractionProgress>? progress = null,
        CancellationToken cancellationToken = default);

    Task<CreationResult> CreateAsync(
        CreationRequest request,
        IProgress<ArchiveProgress>? progress = null,
        CancellationToken cancellationToken = default);

    Task<VerificationResult> VerifyAsync(
        string path,
        string? password = null,
        IProgress<ArchiveProgress>? progress = null,
        CancellationToken cancellationToken = default);
}

public sealed record ArchiveItem(
    string Key,
    long Size,
    long CompressedSize,
    bool IsDirectory,
    bool IsEncrypted,
    DateTime? Modified);

public sealed record ArchiveContents(string Path, IReadOnlyList<ArchiveItem> Entries, string Format);

public enum OverwritePolicy
{
    Skip,
    Overwrite
}

/// <param name="SelectedKeys">
/// Null extracts every entry; an empty list extracts nothing.
/// An original directory key, including an implicit directory, selects its descendants.
/// </param>
public sealed record ExtractionRequest(
    string ArchivePath,
    string Destination,
    IReadOnlyList<string>? SelectedKeys = null,
    string? Password = null,
    OverwritePolicy Overwrite = OverwritePolicy.Skip);

/// <param name="BytesWritten">Bytes written across this extraction, excluding skipped files.</param>
/// <param name="TotalBytes">Uncompressed size of selected files; some stream formats report zero.</param>
/// <param name="FilesCompleted">Files extracted or skipped so far.</param>
public sealed record ExtractionProgress(
    string Entry,
    long BytesWritten,
    long TotalBytes,
    int FilesCompleted,
    int TotalFiles);

public sealed record ExtractionResult(int ExtractedFiles, int SkippedFiles, string Destination)
{
    /// <summary>Selected archive links omitted from extraction and progress file totals.</summary>
    public int SkippedLinks { get; init; }
}

public enum ArchiveFormat { Zip, TarGZip }
public enum ArchiveCompression { Store, Fastest, Balanced, Smallest }

/// <param name="Overwrite">Replace an existing archive only after creation completes successfully.</param>
public sealed record CreationRequest(
    IReadOnlyList<string> Sources,
    string Destination,
    ArchiveFormat Format = ArchiveFormat.Zip,
    ArchiveCompression Compression = ArchiveCompression.Balanced,
    bool Overwrite = false);

public sealed record ArchiveProgress(
    string Entry, long BytesProcessed, long TotalBytes, int FilesCompleted, int TotalFiles);

public sealed record CreationResult(string Path, int Files, long SourceBytes);
public sealed record VerificationResult(string Path, int VerifiedFiles, int SkippedLinks);
