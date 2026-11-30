using System.Buffers.Binary;
using System.IO.Compression;
using System.Runtime.InteropServices;
using SharpCompress.Compressors.Deflate;
using GZipStream = System.IO.Compression.GZipStream;

namespace ClearArchive.Core;

// GZipStream can return EOF for a truncated input. Check the single member's trailer
// before accepting that EOF; a cancelled or deliberately partial read is still allowed.
internal sealed class CheckedGZipStream : Stream
{
    private readonly GZipStream stream;
    private readonly CRC32 crc = new();
    private readonly uint expectedCrc;
    private readonly uint expectedSize;
    private long bytesRead;

    public CheckedGZipStream(Stream input)
    {
        if (input.Length - input.Position < 18)
            throw new InvalidDataException("The GZip file is incomplete.");
        var position = input.Position;
        input.Position = input.Length - 8;
        Span<byte> trailer = stackalloc byte[8];
        input.ReadExactly(trailer);
        expectedCrc = BinaryPrimitives.ReadUInt32LittleEndian(trailer);
        expectedSize = BinaryPrimitives.ReadUInt32LittleEndian(trailer[4..]);
        input.Position = position;
        stream = new GZipStream(input, CompressionMode.Decompress, leaveOpen: true);
    }

    public override int Read(byte[] buffer, int offset, int count)
    {
        var read = stream.Read(buffer, offset, count);
        crc.SlurpBlock(buffer, offset, read);
        ValidateRead(read, count);
        return read;
    }

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        var read = await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
        if (read > 0)
        {
            if (MemoryMarshal.TryGetArray((ReadOnlyMemory<byte>)buffer, out var array))
                crc.SlurpBlock(array.Array!, array.Offset, read);
            else
                crc.SlurpBlock(buffer[..read].ToArray(), 0, read);
        }
        ValidateRead(read, buffer.Length);
        return read;
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    private void ValidateRead(int read, int requested)
    {
        bytesRead = checked(bytesRead + read);
        if (read == 0 && requested > 0 &&
            (unchecked((uint)crc.Crc32Result) != expectedCrc || unchecked((uint)bytesRead) != expectedSize))
            throw new InvalidDataException("The GZip file is damaged or contains multiple members. Only single-member GZip files are supported.");
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            stream.Dispose();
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
}
