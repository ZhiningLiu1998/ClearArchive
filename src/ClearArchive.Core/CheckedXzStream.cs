using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using SharpCompress.Compressors.Deflate;
using SharpCompress.Compressors.Xz;

namespace ClearArchive.Core;

// SharpCompress decodes XZ blocks but skips their checks and the index CRC.
// Reuse its metadata readers and decoder, then validate each decoded block.
internal sealed class CheckedXzStream : Stream
{
    private static readonly ulong[] Crc64Table = Crc64.CreateTable(0xC96C5795D7870F42);
    private readonly XZStream stream;
    private readonly CheckType checkType;
    private readonly IReadOnlyList<BlockCheck> blocks;
    private readonly IncrementalHash? sha256;
    private CRC32 crc32 = new();
    private ulong crc64 = ulong.MaxValue;
    private int blockIndex;
    private ulong blockBytes;

    public CheckedXzStream(Stream input, CancellationToken token)
    {
        (checkType, blocks) = ReadChecks(input, token);
        if (checkType == CheckType.SHA256)
            sha256 = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        stream = new XZStream(input);
    }

    private static (CheckType, IReadOnlyList<BlockCheck>) ReadChecks(Stream input, CancellationToken token)
    {
        var header = XZHeader.FromStream(input);
        var checkSize = header.BlockCheckType switch
        {
            CheckType.NONE => 0,
            CheckType.CRC32 => 4,
            CheckType.CRC64 => 8,
            CheckType.SHA256 => 32,
            _ => throw new NotSupportedException("This XZ integrity check is not supported.")
        };
        var end = input.Length;
        while (end > 12)
        {
            token.ThrowIfCancellationRequested();
            input.Position = end - 1;
            if (input.ReadByte() != 0)
                break;
            end--;
        }
        if (end < 24 || (input.Length - end) % 4 != 0)
            throw new InvalidDataException("The XZ file is incomplete or has invalid padding.");
        var footerStart = end - 12;
        input.Position = footerStart;
        var footer = XZFooter.FromStream(input);
        if (footer.StreamFlags is not { Length: 2 } ||
            footer.StreamFlags[0] != 0 || footer.StreamFlags[1] != (byte)header.BlockCheckType)
            throw new InvalidDataException("The XZ header and footer do not match.");
        if (footer.BackwardSize < 8 || footer.BackwardSize > footerStart - 12)
            throw new InvalidDataException("The XZ index has an invalid size.");

        var indexStart = footerStart - footer.BackwardSize;
        input.Position = indexStart;
        var indexCrc = new CRC32();
        var buffer = new byte[81920];
        var remaining = footer.BackwardSize - 4;
        while (remaining > 0)
        {
            token.ThrowIfCancellationRequested();
            var count = (int)Math.Min(remaining, buffer.Length);
            input.ReadExactly(buffer.AsSpan(0, count));
            indexCrc.SlurpBlock(buffer, 0, count);
            remaining -= count;
        }
        Span<byte> crcBytes = stackalloc byte[4];
        input.ReadExactly(crcBytes);
        if (unchecked((uint)indexCrc.Crc32Result) != BinaryPrimitives.ReadUInt32LittleEndian(crcBytes))
            throw new InvalidDataException("The XZ index checksum is incorrect.");

        input.Position = indexStart;
        var index = XZIndex.FromStream(input, indexMarkerAlreadyVerified: false);
        if (input.Position != footerStart)
            throw new InvalidDataException("The XZ index size does not match the footer.");
        var checks = new List<BlockCheck>(index.Records.Count);
        long blockEnd = 12;
        foreach (var record in index.Records)
        {
            token.ThrowIfCancellationRequested();
            if (record.UnpaddedSize < (ulong)(5 + checkSize) || record.UnpaddedSize > (ulong)indexStart)
                throw new InvalidDataException("The XZ block has an invalid size.");
            blockEnd = checked(blockEnd + ((checked((long)record.UnpaddedSize) + 3) & ~3L));
            if (blockEnd > indexStart)
                throw new InvalidDataException("An XZ block extends into its index.");
            input.Position = blockEnd - checkSize;
            var expected = new byte[checkSize];
            input.ReadExactly(expected);
            checks.Add(new BlockCheck(record.UncompressedSize, expected));
        }
        if (blockEnd != indexStart)
            throw new NotSupportedException("Concatenated XZ streams are not supported.");
        input.Position = 0;
        return (header.BlockCheckType, checks);
    }

    public override int Read(byte[] buffer, int offset, int count)
    {
        var read = stream.Read(buffer, offset, count);
        Observe(buffer.AsMemory(offset, read), read == 0 && count > 0);
        return read;
    }

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        var read = await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
        Observe(buffer[..read], read == 0 && buffer.Length > 0);
        return read;
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    private void Observe(ReadOnlyMemory<byte> data, bool endOfStream)
    {
        FinishBlocks();
        while (!data.IsEmpty)
        {
            if (blockIndex == blocks.Count)
                throw new InvalidDataException("The XZ output is larger than its index.");
            var count = (int)Math.Min((ulong)data.Length, blocks[blockIndex].Size - blockBytes);
            var part = data[..count];
            switch (checkType)
            {
                case CheckType.CRC32:
                    if (MemoryMarshal.TryGetArray(part, out var array))
                        crc32.SlurpBlock(array.Array!, array.Offset, count);
                    else
                        crc32.SlurpBlock(part.ToArray(), 0, count);
                    break;
                case CheckType.CRC64:
                    crc64 = Crc64.CalculateHash(crc64, Crc64Table, part.Span);
                    break;
                case CheckType.SHA256:
                    sha256!.AppendData(part.Span);
                    break;
            }
            blockBytes += (ulong)count;
            data = data[count..];
            FinishBlocks();
        }
        if (endOfStream && blockIndex != blocks.Count)
            throw new InvalidDataException("The XZ output is shorter than its index.");
    }

    private void FinishBlocks()
    {
        while (blockIndex < blocks.Count && blockBytes == blocks[blockIndex].Size)
        {
            var expected = blocks[blockIndex].Expected;
            var actual = new byte[expected.Length];
            switch (checkType)
            {
                case CheckType.CRC32:
                    BinaryPrimitives.WriteUInt32LittleEndian(actual, unchecked((uint)crc32.Crc32Result));
                    break;
                case CheckType.CRC64:
                    BinaryPrimitives.WriteUInt64LittleEndian(actual, ~crc64);
                    break;
                case CheckType.SHA256:
                    actual = sha256!.GetHashAndReset();
                    break;
            }
            if (!actual.AsSpan().SequenceEqual(expected))
                throw new InvalidDataException("The XZ data checksum is incorrect.");
            blockIndex++;
            blockBytes = 0;
            crc32 = new CRC32();
            crc64 = ulong.MaxValue;
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            stream.Dispose();
            sha256?.Dispose();
        }
        base.Dispose(disposing);
    }

    public override bool CanRead => stream.CanRead;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    private sealed record BlockCheck(ulong Size, byte[] Expected);
}
