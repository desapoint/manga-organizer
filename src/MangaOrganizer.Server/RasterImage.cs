using System.Buffers.Binary;
using SkiaSharp;

namespace MangaOrganizer.Server;

internal sealed record RasterImage(byte[] Bytes, string MediaType, int Width, int Height)
{
    public const int MaxSourceCoverMiB = 64;
    public const int MaxSourceCoverBytes = MaxSourceCoverMiB * 1024 * 1024;
    private const int MaxDimension = 16000;
    private const int MaxPixels = 48_000_000;

    public static bool IsPageName(string path) => Path.GetExtension(path).ToLowerInvariant() is
        ".jpg" or ".jpeg" or ".jpe" or ".jfif" or ".png" or ".webp" or ".jxl" or ".gif" or ".bmp";

    public static RasterImage? Read(Stream stream, long length, int maxBytes)
    {
        if (length < 2 || length > maxBytes)
        {
            return null;
        }

        var bytes = new byte[(int)length];
        stream.ReadExactly(bytes);
        if (stream.ReadByte() != -1)
        {
            return null;
        }

        return Inspect(bytes);
    }

    public static RasterImage? Inspect(byte[] bytes)
    {
        ReadOnlySpan<byte> image = bytes;
        var dimensions = IsJpegXl(image)
            ? JpegXl.Dimensions(image)
            : image.Length >= 24 ? Png(image) ?? Jpeg(image) ?? WebP(image) ?? BitmapFormat(bytes) : null;
        if (dimensions is not { } result || result.Width is < 1 or > MaxDimension || result.Height is < 1 or > MaxDimension ||
            (long)result.Width * result.Height > MaxPixels)
        {
            return null;
        }

        return new(bytes, result.MediaType, result.Width, result.Height);
    }

    private static bool IsJpegXl(ReadOnlySpan<byte> image) =>
        image.StartsWith<byte>([0xFF, 0x0A]) || image.StartsWith<byte>([0, 0, 0, 12, 0x4A, 0x58, 0x4C, 0x20, 13, 10, 0x87, 10]);

    private static (string MediaType, int Width, int Height)? Png(ReadOnlySpan<byte> image)
    {
        if (image.Length < 45 || !image[..8].SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }) ||
            !image.Slice(12, 4).SequenceEqual("IHDR"u8) || BinaryPrimitives.ReadUInt32BigEndian(image[8..]) != 13)
        {
            return null;
        }

        for (var offset = 8; offset <= image.Length - 12;)
        {
            var length = BinaryPrimitives.ReadUInt32BigEndian(image[offset..]);
            if (length > image.Length - offset - 12) return null;
            if (image.Slice(offset + 4, 4).SequenceEqual("IEND"u8))
                return length == 0 ? ("image/png", BinaryPrimitives.ReadInt32BigEndian(image[16..]),
                    BinaryPrimitives.ReadInt32BigEndian(image[20..])) : null;
            offset += (int)length + 12;
        }
        return null;
    }

    private static (string MediaType, int Width, int Height)? BitmapFormat(byte[] image)
    {
        var bytes = image.AsSpan();
        var mediaType = bytes.StartsWith("GIF87a"u8) || bytes.StartsWith("GIF89a"u8) ? "image/gif"
            : bytes.StartsWith("BM"u8) ? "image/bmp" : null;
        if (mediaType is null) return null;
        using var data = SKData.CreateCopy(image);
        using var codec = SKCodec.Create(data);
        return codec is null ? null : (mediaType, codec.Info.Width, codec.Info.Height);
    }

    private static (string MediaType, int Width, int Height)? Jpeg(ReadOnlySpan<byte> image)
    {
        if (image[0] != 0xFF || image[1] != 0xD8 || image[^2] != 0xFF || image[^1] != 0xD9)
        {
            return null;
        }

        var offset = 2;
        while (offset + 3 < image.Length && image[offset++] == 0xFF)
        {
            if (image[offset] == 0xFF)
            {
                continue;
            }
            var marker = image[offset++];
            var length = BinaryPrimitives.ReadUInt16BigEndian(image[offset..]);
            if (length < 2 || length > image.Length - offset || marker is 0xDA or 0xD9)
            {
                return null;
            }

            if (marker is >= 0xC0 and <= 0xCF and not (0xC4 or 0xC8 or 0xCC) && length >= 8)
            {
                return ("image/jpeg", BinaryPrimitives.ReadUInt16BigEndian(image[(offset + 5)..]),
                    BinaryPrimitives.ReadUInt16BigEndian(image[(offset + 3)..]));
            }

            offset += length;
        }

        return null;
    }

    private static (string MediaType, int Width, int Height)? WebP(ReadOnlySpan<byte> image)
    {
        if (image.Length < 30 || !image[..4].SequenceEqual("RIFF"u8) || !image.Slice(8, 4).SequenceEqual("WEBP"u8) ||
            BinaryPrimitives.ReadUInt32LittleEndian(image[4..]) != image.Length - 8)
        {
            return null;
        }

        var firstChunk = image.Slice(12, 4);
        var length = BinaryPrimitives.ReadUInt32LittleEndian(image[16..]);
        if (length > image.Length - 20)
        {
            return null;
        }

        if (firstChunk.SequenceEqual("VP8X"u8) && length >= 10)
        {
            return ("image/webp", 1 + ReadUInt24(image[24..]), 1 + ReadUInt24(image[27..]));
        }
        if (firstChunk.SequenceEqual("VP8L"u8) && length >= 5 && image[20] == 0x2F)
        {
            var packed = BinaryPrimitives.ReadUInt32LittleEndian(image[21..]);
            return ("image/webp", 1 + (int)(packed & 0x3FFF), 1 + (int)((packed >> 14) & 0x3FFF));
        }
        if (firstChunk.SequenceEqual("VP8 "u8) && length >= 10 && image[23] == 0x9D && image[24] == 0x01 && image[25] == 0x2A)
        {
            return ("image/webp", BinaryPrimitives.ReadUInt16LittleEndian(image[26..]) & 0x3FFF,
                BinaryPrimitives.ReadUInt16LittleEndian(image[28..]) & 0x3FFF);
        }

        return null;
    }

    private static int ReadUInt24(ReadOnlySpan<byte> data) => data[0] | (data[1] << 8) | (data[2] << 16);
}
