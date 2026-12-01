using System.Drawing;
using PhotoSauce.MagicScaler;
using PhotoSauce.MagicScaler.Transforms;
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
            pipeline.AddTransform(new FormatConversionTransform(PixelFormats.Bgra32bpp));
            var pixels = pipeline.PixelSource;
            using var bitmap = new SKBitmap(new SKImageInfo(pixels.Width, pixels.Height, SKColorType.Bgra8888, SKAlphaType.Opaque));
            pixels.CopyPixels(new Rectangle(0, 0, pixels.Width, pixels.Height), bitmap.RowBytes, bitmap.GetPixelSpan());
            using var encoded = bitmap.Encode(SKEncodedImageFormat.Jpeg, 88);
            return encoded?.ToArray();
        }
        catch (Exception error) when (InvalidImage(error))
        {
            return null;
        }
    }

    private static bool InvalidImage(Exception error) =>
        error is IOException or InvalidDataException or ArgumentException or InvalidOperationException or NotSupportedException;
}
