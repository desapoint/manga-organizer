using System.Drawing;
using PhotoSauce.MagicScaler;
using PhotoSauce.NativeCodecs.Libjxl;
using SkiaSharp;

namespace MangaOrganizer.Server;

internal static class JpegXl
{
    public const string MediaType = "image/jxl";

    static JpegXl() => CodecManager.Configure(codecs => codecs.UseLibjxl());

    public static (string MediaType, int Width, int Height)? Dimensions(ReadOnlySpan<byte> image)
    {
        try
        {
            var frames = ImageFileInfo.Load(image).Frames;
            return frames.Count > 0 ? (MediaType, frames[0].Width, frames[0].Height) : null;
        }
        catch (Exception error) when (InvalidImage(error))
        {
            return null;
        }
    }

    public static byte[]? ToJpeg(RasterImage image, int maxEdge = int.MaxValue)
    {
        try
        {
            using var stream = new MemoryStream(image.Bytes, writable: false);
            var scale = Math.Min(1d, (double)maxEdge / Math.Max(image.Width, image.Height));
            var settings = new ProcessImageSettings
            {
                Width = Math.Max(1, (int)Math.Round(image.Width * scale)),
                Height = Math.Max(1, (int)Math.Round(image.Height * scale)),
                MatteColor = Color.White,
            };
            using var pipeline = MagicImageProcessor.BuildPipeline(stream, settings);
            var pixels = pipeline.PixelSource;
            var colorType = pixels.Format == PixelFormats.Grey8bpp ? SKColorType.Gray8 : SKColorType.Bgra8888;
            if (colorType != SKColorType.Gray8 && pixels.Format != PixelFormats.Bgr24bpp && pixels.Format != PixelFormats.Bgra32bpp)
                return null;
            using var bitmap = new SKBitmap(new SKImageInfo(pixels.Width, pixels.Height, colorType, SKAlphaType.Opaque));
            var buffer = bitmap.GetPixelSpan();
            pixels.CopyPixels(new Rectangle(0, 0, pixels.Width, pixels.Height), bitmap.RowBytes, buffer);
            if (pixels.Format == PixelFormats.Bgr24bpp)
                ExpandBgrRows(buffer, bitmap.Width, bitmap.Height, bitmap.RowBytes);
            using var encoded = bitmap.Encode(SKEncodedImageFormat.Jpeg, 88);
            return encoded?.ToArray();
        }
        catch (Exception error) when (InvalidImage(error))
        {
            return null;
        }
    }

    private static void ExpandBgrRows(Span<byte> buffer, int width, int height, int stride)
    {
        // A BGR24 source writes three bytes per pixel at the start of each bitmap row.
        // Expand from the end so each pixel is read before its original bytes are overwritten.
        for (var y = 0; y < height; y++)
        {
            var row = buffer.Slice(y * stride, stride);
            for (var x = width - 1; x >= 0; x--)
            {
                var offset = x * 4;
                row.Slice(x * 3, 3).CopyTo(row.Slice(offset, 3));
                row[offset + 3] = 255;
            }
        }
    }

    private static bool InvalidImage(Exception error) =>
        error is IOException or InvalidDataException or ArgumentException or InvalidOperationException or NotSupportedException;
}
