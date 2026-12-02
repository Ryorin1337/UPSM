using SkiaSharp;

namespace UPSM.Core.Data;

/// <summary>
/// Generates blurred JPEG thumbnails from image bytes using SkiaSharp
/// for the Account Center namecard background.
/// </summary>
public static class ImageBlurHelper
{
    public static byte[]? CreateBlurredJpeg(
        byte[] sourceBytes,
        float sigma = 9f,
        int targetWidth = 420,
        int targetHeight = 220)
    {
        if (sourceBytes is null || sourceBytes.Length == 0) return null;

        using var src = SKBitmap.Decode(sourceBytes);
        if (src is null || src.Width <= 0 || src.Height <= 0) return null;

        float srcAspect = (float)src.Width / src.Height;
        float dstAspect = (float)targetWidth / targetHeight;
        SKRect srcRect;
        if (srcAspect > dstAspect)
        {
            float cropW = src.Height * dstAspect;
            float left = (src.Width - cropW) / 2f;
            srcRect = new SKRect(left, 0, left + cropW, src.Height);
        }
        else
        {
            float cropH = src.Width / dstAspect;
            float top = (src.Height - cropH) / 2f;
            srcRect = new SKRect(0, top, src.Width, top + cropH);
        }

        using var dst = new SKBitmap(targetWidth, targetHeight, SKColorType.Bgra8888, SKAlphaType.Opaque);
        using var canvas = new SKCanvas(dst);
        canvas.Clear(SKColors.Black);
        using var filter = SKImageFilter.CreateBlur(sigma, sigma, SKShaderTileMode.Clamp);
        using var paint = new SKPaint
        {
            ImageFilter = filter,
            FilterQuality = SKFilterQuality.Medium,
            IsAntialias = true,
        };
        canvas.DrawBitmap(src, srcRect, new SKRect(0, 0, targetWidth, targetHeight), paint);

        using var img = SKImage.FromBitmap(dst);
        using var encoded = img.Encode(SKEncodedImageFormat.Jpeg, 84);
        return encoded?.ToArray();
    }
}
