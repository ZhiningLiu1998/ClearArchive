using ClearArchive.Core;

namespace ClearArchive.App.Tests;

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
