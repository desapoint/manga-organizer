using System.Buffers.Binary;
using SkiaSharp;

namespace MangaOrganizer.Server;

internal sealed record RasterImage(byte[] Bytes, string MediaType, int Width, int Height)
{
    public const int MaxSourceCoverMiB = 64;
    public const int MaxSourceCoverBytes = MaxSourceCoverMiB * 1024 * 1024;
    private const int MaxDimension = 16000;
    private const int MaxPixels = 48_000_000;
    private const int PageHeaderLimit = 64 * 1024;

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
        if (dimensions is not { } result || !IsSupportedSize(result.Width, result.Height))
        {
            return null;
        }

        return new(bytes, result.MediaType, result.Width, result.Height);
    }

    internal static (int Width, int Height)? ReadPageSize(Stream stream, int length)
    {
        var header = new byte[Math.Min(length, 256)];
        stream.ReadExactly(header);
        while (true)
        {
            if (header.Length == length)
                return stream.ReadByte() == -1 && Inspect(header) is { } image ? (image.Width, image.Height) : null;

            if (PageHeaderDimensions(header, length) is { } result)
                return IsSupportedSize(result.Width, result.Height) ? (result.Width, result.Height) : null;
            if (!MayHaveLongPageHeader(header))
                return null;
            if (header.Length >= PageHeaderLimit)
            {
                var consumed = header.Length;
                Array.Resize(ref header, length);
                stream.ReadExactly(header.AsSpan(consumed));
                return stream.ReadByte() == -1 && Inspect(header) is { } image ? (image.Width, image.Height) : null;
            }

            // JPEG metadata and boxed JPEG XL can place the dimensions beyond the first block.
            var used = header.Length;
            Array.Resize(ref header, Math.Min(length, Math.Min(PageHeaderLimit, used * 4)));
            stream.ReadExactly(header.AsSpan(used));
        }
    }

    private static bool MayHaveLongPageHeader(ReadOnlySpan<byte> image) =>
        IsJpegXl(image) || image.StartsWith<byte>([0xFF, 0xD8]) || image.StartsWith("BM"u8) ||
        image.StartsWith("GIF87a"u8) || image.StartsWith("GIF89a"u8);

    private static bool IsSupportedSize(int width, int height) =>
        width is >= 1 and <= MaxDimension && height is >= 1 and <= MaxDimension && (long)width * height <= MaxPixels;

    private static (string MediaType, int Width, int Height)? PageHeaderDimensions(byte[] header, int length)
    {
        ReadOnlySpan<byte> bytes = header;
        if (IsJpegXl(bytes)) return JpegXl.Dimensions(bytes);
        if (length >= 45 && bytes.StartsWith<byte>([137, 80, 78, 71, 13, 10, 26, 10]) &&
            BinaryPrimitives.ReadUInt32BigEndian(bytes[8..]) == 13 && bytes[12..16].SequenceEqual("IHDR"u8))
            return ("image/png", BinaryPrimitives.ReadInt32BigEndian(bytes[16..]), BinaryPrimitives.ReadInt32BigEndian(bytes[20..]));
        return Jpeg(bytes, headerOnly: true) ?? WebP(bytes, length) ?? BitmapFormat(header);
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

    private static (string MediaType, int Width, int Height)? Jpeg(ReadOnlySpan<byte> image, bool headerOnly = false)
    {
        if (image[0] != 0xFF || image[1] != 0xD8 || !headerOnly && (image[^2] != 0xFF || image[^1] != 0xD9))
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

    private static (string MediaType, int Width, int Height)? WebP(ReadOnlySpan<byte> image, int? length = null)
    {
        var imageLength = length ?? image.Length;
        if (image.Length < 30 || !image[..4].SequenceEqual("RIFF"u8) || !image.Slice(8, 4).SequenceEqual("WEBP"u8) ||
            BinaryPrimitives.ReadUInt32LittleEndian(image[4..]) != imageLength - 8)
        {
            return null;
        }

        var firstChunk = image.Slice(12, 4);
        var chunkLength = BinaryPrimitives.ReadUInt32LittleEndian(image[16..]);
        if (chunkLength > imageLength - 20)
        {
            return null;
        }

        if (firstChunk.SequenceEqual("VP8X"u8) && chunkLength >= 10)
        {
            return ("image/webp", 1 + ReadUInt24(image[24..]), 1 + ReadUInt24(image[27..]));
        }
        if (firstChunk.SequenceEqual("VP8L"u8) && chunkLength >= 5 && image[20] == 0x2F)
        {
            var packed = BinaryPrimitives.ReadUInt32LittleEndian(image[21..]);
            return ("image/webp", 1 + (int)(packed & 0x3FFF), 1 + (int)((packed >> 14) & 0x3FFF));
        }
        if (firstChunk.SequenceEqual("VP8 "u8) && chunkLength >= 10 && image[23] == 0x9D && image[24] == 0x01 && image[25] == 0x2A)
        {
            return ("image/webp", BinaryPrimitives.ReadUInt16LittleEndian(image[26..]) & 0x3FFF,
                BinaryPrimitives.ReadUInt16LittleEndian(image[28..]) & 0x3FFF);
        }

        return null;
    }

    private static int ReadUInt24(ReadOnlySpan<byte> data) => data[0] | (data[1] << 8) | (data[2] << 16);
}
