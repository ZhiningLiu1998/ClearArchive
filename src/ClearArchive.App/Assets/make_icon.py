"""Regenerate ClearArchive.ico: python3 make_icon.py ClearArchive.ico preview.png

Render the ClearArchive icon (rounded tile with an archive box) to ICO and PNG without third-party libraries."""
import struct, sys, zlib

BG_TOP, BG_BOTTOM = (0x2F, 0x7C, 0xF6), (0x1A, 0x5F, 0xD6)
WHITE, SLOT = (0xFF, 0xFF, 0xFF), (0x1A, 0x5F, 0xD6)

def rounded(x, y, x0, y0, x1, y1, r):
    if x < x0 or x > x1 or y < y0 or y > y1:
        return False
    cx = min(max(x, x0 + r), x1 - r)
    cy = min(max(y, y0 + r), y1 - r)
    return (x - cx) ** 2 + (y - cy) ** 2 <= r * r

def sample(u, v):
    """Colour at normalized coordinates (0..1), or None when transparent."""
    if not rounded(u, v, 0.03, 0.03, 0.97, 0.97, 0.21):
        return None
    t = v
    color = tuple(round(a + (b - a) * t) for a, b in zip(BG_TOP, BG_BOTTOM))
    lid = rounded(u, v, 0.20, 0.24, 0.80, 0.40, 0.05)
    body = rounded(u, v, 0.25, 0.43, 0.75, 0.78, 0.05)
    if lid or body:
        color = WHITE
        if rounded(u, v, 0.41, 0.50, 0.59, 0.57, 0.035):
            color = SLOT
    return color

def render(size, ss=6):
    rows = []
    for y in range(size):
        row = bytearray([0])
        for x in range(size):
            acc = [0, 0, 0, 0]
            for sy in range(ss):
                for sx in range(ss):
                    c = sample((x + (sx + 0.5) / ss) / size, (y + (sy + 0.5) / ss) / size)
                    if c is not None:
                        acc[0] += c[0]; acc[1] += c[1]; acc[2] += c[2]; acc[3] += 1
            n = ss * ss
            if acc[3]:
                row += bytes([acc[0] // acc[3], acc[1] // acc[3], acc[2] // acc[3], 255 * acc[3] // n])
            else:
                row += bytes(4)
        rows.append(bytes(row))
    raw = b"".join(rows)
    def chunk(kind, data):
        return struct.pack(">I", len(data)) + kind + data + struct.pack(">I", zlib.crc32(kind + data) & 0xFFFFFFFF)
    return (b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", struct.pack(">IIBBBBB", size, size, 8, 6, 0, 0, 0))
            + chunk(b"IDAT", zlib.compress(raw, 9)) + chunk(b"IEND", b""))

def main(ico_path, png_path):
    sizes = [16, 20, 24, 32, 40, 48, 64, 256]
    images = [render(s) for s in sizes]
    header = struct.pack("<HHH", 0, 1, len(sizes))
    offset = 6 + 16 * len(sizes)
    entries, data = b"", b""
    for size, png in zip(sizes, images):
        entries += struct.pack("<BBBBHHII", size % 256, size % 256, 0, 0, 1, 32, len(png), offset + len(data))
        data += png
    open(ico_path, "wb").write(header + entries + data)
    open(png_path, "wb").write(images[-1])

main(sys.argv[1], sys.argv[2])
