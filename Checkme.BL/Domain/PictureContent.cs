using System.Buffers.Binary;

namespace Checkme.BL.Domain;

/// <summary>Formats a picture may have (api-v2.md, Pictures).</summary>
public enum PictureType
{
    Jpeg,
    WebP,
}

/// <summary>Tells a picture from its content alone, whatever the sender calls it.</summary>
public static class PictureContent
{
    /// <summary>api-v2.md rule 10: 1 MB per picture.</summary>
    public const int MaxBytes = 1024 * 1024;

    /// <summary>Null when the content is neither a JPEG nor a WebP file.</summary>
    public static PictureType? Detect(ReadOnlySpan<byte> content) =>
        IsJpeg(content) ? PictureType.Jpeg
        : IsWebP(content) ? PictureType.WebP
        : null;

    /// <summary>
    /// The segments from the start marker to the first scan, with a frame header that gives a size on the way. More than
    /// the first three bytes, because those can be put before anything.
    /// </summary>
    private static bool IsJpeg(ReadOnlySpan<byte> content)
    {
        if (!content.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8]))
        {
            return false;
        }

        var rest = content[2..];
        var hasFrame = false;
        while (rest.Length >= 4 && rest[0] == 0xFF)
        {
            var marker = rest[1];
            if (marker == 0xFF)
            {
                rest = rest[1..]; // a fill byte
                continue;
            }

            var length = BinaryPrimitives.ReadUInt16BigEndian(rest[2..]);
            if (length < 2 || rest.Length < 2 + length)
            {
                return false;
            }

            var segment = rest.Slice(4, length - 2);
            rest = rest[(2 + length)..];
            switch (marker)
            {
                case 0xDA: // start of scan: the compressed data follows
                    return hasFrame && !rest.IsEmpty;
                case >= 0xC0 and <= 0xCF and not (0xC4 or 0xC8 or 0xCC): // frame header: precision, height, width, ...
                    if (segment.Length < 6
                        || BinaryPrimitives.ReadUInt16BigEndian(segment[1..]) == 0
                        || BinaryPrimitives.ReadUInt16BigEndian(segment[3..]) == 0)
                    {
                        return false;
                    }

                    hasFrame = true;
                    break;
                case < 0xC0 or (>= 0xD0 and <= 0xD9): // no such segment before the scan
                    return false;
            }
        }

        return false;
    }

    /// <summary>A RIFF container of type WEBP that is as long as it says and begins with one of the three picture chunks.</summary>
    private static bool IsWebP(ReadOnlySpan<byte> content) =>
        content.Length > 20
        && content.StartsWith("RIFF"u8)
        && BinaryPrimitives.ReadUInt32LittleEndian(content[4..]) + 8L == content.Length
        && content[8..].StartsWith("WEBP"u8)
        && content[12..15].SequenceEqual("VP8"u8)
        && content[15] is (byte)' ' or (byte)'L' or (byte)'X';
}
