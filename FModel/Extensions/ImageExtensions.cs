using System;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SkiaSharp;

namespace FModel.Extensions;

public static class ImageExtensions
{
    public static BitmapImage ToBitmapImage(this Stream stream, int decodePixelWidth = 0)
    {
        if (stream.CanSeek) stream.Position = 0;
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.StreamSource = stream;
        image.DecodePixelWidth = decodePixelWidth;
        image.EndInit();
        image.Freeze();
        return image;
    }

    public static BitmapSource ToBitmapSource(this SKBitmap bitmap, int maxSize)
    {
        if (bitmap.Width <= 0 || bitmap.Height <= 0)
            return null;

        var scale = Math.Min(1, (double) maxSize / Math.Max(bitmap.Width, bitmap.Height));
        var width = Math.Max(1, (int) (bitmap.Width * scale));
        var height = Math.Max(1, (int) (bitmap.Height * scale));
        using var pixels = new SKBitmap(width, height, SKColorType.Bgra8888, SKAlphaType.Premul);

        if (!bitmap.ScalePixels(pixels, new SKSamplingOptions(SKFilterMode.Linear)))
            return null;

        var image = BitmapSource.Create(pixels.Width, pixels.Height, 96, 96, PixelFormats.Pbgra32,
            null, pixels.GetPixels(), pixels.ByteCount, pixels.RowBytes);
        image.Freeze();
        return image;
    }
}
