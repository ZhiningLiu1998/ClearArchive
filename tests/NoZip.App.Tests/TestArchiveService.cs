using NoZip.Core;

namespace NoZip.App.Tests;

internal sealed class TestArchiveService : IArchiveService
{
    public static IReadOnlyList<ArchiveItem> Entries { get; } =
    [
        new("readme.txt", 80, 50, false, false, null),
        new("large.bin", 500, 100, false, false, null),
        new("documents/notes.txt", 120, 70, false, false, null),
        new("documents/nested/report.csv", 40, 25, false, false, null)
    ];

    public Func<string, string?, CancellationToken, Task<ArchiveContents>> Open { get; set; } =
        (path, _, _) => Task.FromResult(new ArchiveContents(path, Entries, "Zip"));

    public Func<ExtractionRequest, IProgress<ExtractionProgress>?, CancellationToken, Task<ExtractionResult>> Extract { get; set; } =
        (request, _, _) => Task.FromResult(new ExtractionResult(1, 0, request.Destination));

    public List<(string Path, string? Password)> OpenCalls { get; } = [];
    public List<ExtractionRequest> ExtractionCalls { get; } = [];
    public List<CreationRequest> CreationCalls { get; } = [];
    public List<(string Path, string? Password)> VerificationCalls { get; } = [];

    public Func<CreationRequest, IProgress<ArchiveProgress>?, CancellationToken, Task<CreationResult>> Create { get; set; } =
        (request, _, _) => Task.FromResult(new CreationResult(request.Destination, request.Sources.Count, 0));
    public Func<string, string?, IProgress<ArchiveProgress>?, CancellationToken, Task<VerificationResult>> Verify { get; set; } =
        (path, _, _, _) => Task.FromResult(new VerificationResult(path, 4, 0));

    public Task<CreationResult> CreateAsync(CreationRequest request, IProgress<ArchiveProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        CreationCalls.Add(request);
        return Create(request, progress, cancellationToken);
    }

    public Task<VerificationResult> VerifyAsync(string path, string? password = null,
        IProgress<ArchiveProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        VerificationCalls.Add((path, password));
        return Verify(path, password, progress, cancellationToken);
    }

    public Task<ArchiveContents> OpenAsync(string path, string? password = null, CancellationToken cancellationToken = default)
    {
        OpenCalls.Add((path, password));
        return Open(path, password, cancellationToken);
    }

    public Task<ExtractionResult> ExtractAsync(
        ExtractionRequest request,
        IProgress<ExtractionProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ExtractionCalls.Add(request);
        return Extract(request, progress, cancellationToken);
    }
}
