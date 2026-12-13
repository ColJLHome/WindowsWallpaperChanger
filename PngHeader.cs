using System.Buffers.Binary;

namespace WallpaperChanger;

internal static class PngHeader
{
    private static ReadOnlySpan<byte> Start => [137, 80, 78, 71, 13, 10, 26, 10, 0, 0, 0, 13, 73, 72, 68, 82];
    private static ReadOnlySpan<byte> End => [0, 0, 0, 0, 73, 69, 78, 68, 174, 66, 96, 130];

    // Check the signature, IHDR and end marker without downloading the pixel data.
    // Unknown or malformed headers go through the existing image decoder.
    public static Size? Dimensions(Stream stream)
    {
        Span<byte> header = stackalloc byte[33];
        if (stream.Length < 57 || stream.ReadAtLeast(header, header.Length, false) != header.Length
            || !header[..16].SequenceEqual(Start))
            return null;
        var width = BinaryPrimitives.ReadInt32BigEndian(header[16..]);
        var height = BinaryPrimitives.ReadInt32BigEndian(header[20..]);
        if (width <= 0 || height <= 0 || header[24] != 8 || header[25] is not (0 or 2 or 3 or 4 or 6)
            || header[26] != 0 || header[27] != 0 || header[28] > 1) return null;
        uint crc = uint.MaxValue;
        foreach (var value in header[12..29])
        {
            crc ^= value;
            for (var bit = 0; bit < 8; bit++)
                crc = (crc >> 1) ^ ((crc & 1) == 0 ? 0 : 0xedb88320u);
        }
        if (~crc != BinaryPrimitives.ReadUInt32BigEndian(header[29..])) return null;
        stream.Seek(-12, SeekOrigin.End);
        stream.ReadExactly(header[..12]);
        return header[..12].SequenceEqual(End)
            ? new Size(width, height) : null;
    }

    // Only use the 1:1 RGB shortcut for ordinary 8-bit PNGs. Leave transparency,
    // colour management, EXIF orientation and unfamiliar chunks to the normal draw.
    public static bool IsPlainRgb(Stream stream)
    {
        try
        {
            Span<byte> header = stackalloc byte[33];
            if (stream.ReadAtLeast(header, header.Length, false) != header.Length
                || !header[..16].SequenceEqual(Start)
                || header[24] != 8 || header[25] != 2) return false;
            while (stream.ReadAtLeast(header[..8], 8, false) == 8)
            {
                var type = header[4..8];
                if (type.SequenceEqual("IDAT"u8)) return true;
                if (!type.SequenceEqual("tEXt"u8) && !type.SequenceEqual("iTXt"u8)
                    && !type.SequenceEqual("zTXt"u8) && !type.SequenceEqual("pHYs"u8)) return false;
                var skip = BinaryPrimitives.ReadUInt32BigEndian(header) + 4L;
                if (skip > stream.Length - stream.Position) return false;
                stream.Seek(skip, SeekOrigin.Current);
            }
            return false;
        }
        finally { stream.Position = 0; }
    }
}
