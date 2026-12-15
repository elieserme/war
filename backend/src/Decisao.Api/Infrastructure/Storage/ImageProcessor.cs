using Decisao.Api.Common.Problems;
using SkiaSharp;

namespace Decisao.Api.Infrastructure.Storage;

/// <summary>An uploaded image as it is kept: the image, its thumbnail and their type</summary>
public sealed record ProcessedImage(byte[] Image, byte[] Thumbnail, string ContentType, string Extension);

/// <summary>
/// The normalization of an uploaded image (02 §9.3): JPEG, PNG or WebP by content, at most
/// 8000 px on a side and 24 megapixels, turned by the EXIF orientation, without metadata, at most 1600 px on the
/// longest side plus a 320 px thumbnail. Written as JPEG (quality 82), or PNG when there is
/// transparency.
/// </summary>
public static class ImageProcessor
{
    private const int MaxInputSide = 8000;
    // At most 24 MP decoded (about 96 MB as RGBA): a small PNG of 8000×8000 would take 256 MB
    // per upload (API-17)
    private const long MaxInputPixels = 24_000_000;
    private const int MaxSide = 1600;
    private const int ThumbSide = 320;
    private const int JpegQuality = 82;

    private static bool IsJpeg(byte[] b) => b.Length >= 3 && b[0] == 0xFF && b[1] == 0xD8 && b[2] == 0xFF;

    private static bool IsPng(byte[] b) => b.Length >= 8 && b.AsSpan(0, 8).SequenceEqual(new byte[] { 0x89, (byte)'P', (byte)'N', (byte)'G', 13, 10, 0x1A, 10 });

    private static bool IsWebP(byte[] b) => b.Length >= 12 && b[0] == 'R' && b[1] == 'I' && b[2] == 'F' && b[3] == 'F'
        && b[8] == 'W' && b[9] == 'E' && b[10] == 'B' && b[11] == 'P';

    /// <summary>Whether the bytes start as one of the images taken (JPEG, PNG, WebP)</summary>
    public static bool IsImage(byte[] data) => IsJpeg(data) || IsPng(data) || IsWebP(data);

    private static ProblemException Invalid() => Problem.Invalid("file", "Imagem inválida ou corrompida.").ToException();

    public static ProcessedImage Process(byte[] data)
    {
        if (!IsJpeg(data) && !IsPng(data) && !IsWebP(data))
        {
            throw new Problem(415, "unsupported_media_type", "Tipo de arquivo não suportado", "Envie uma imagem JPEG, PNG ou WebP.")
                .ToException();
        }
        using var codec = SKCodec.Create(new MemoryStream(data)) ?? throw Invalid();
        if (codec.Info.Width <= 0 || codec.Info.Height <= 0)
        {
            throw Invalid();
        }
        if (codec.Info.Width > MaxInputSide || codec.Info.Height > MaxInputSide
            || (long)codec.Info.Width * codec.Info.Height > MaxInputPixels)
        {
            throw Problem.Invalid("file", "A imagem pode ter no máximo 8000 pixels de lado e 24 megapixels.").ToException();
        }
        var info = new SKImageInfo(codec.Info.Width, codec.Info.Height, SKColorType.Rgba8888, SKAlphaType.Unpremul);
        using var decoded = new SKBitmap(info);
        var result = codec.GetPixels(info, decoded.GetPixels());
        if (result is not (SKCodecResult.Success or SKCodecResult.IncompleteInput))
        {
            throw Invalid();
        }
        using var source = Orient(decoded, codec.EncodedOrigin);
        var alpha = codec.Info.AlphaType != SKAlphaType.Opaque && !Opaque(source);
        using var scaled = Scale(source, MaxSide);
        using var thumb = Scale(scaled, ThumbSide);
        return alpha
            ? new ProcessedImage(Encode(scaled, SKEncodedImageFormat.Png), Encode(thumb, SKEncodedImageFormat.Png), "image/png", "png")
            : new ProcessedImage(Encode(scaled, SKEncodedImageFormat.Jpeg), Encode(thumb, SKEncodedImageFormat.Jpeg), "image/jpeg", "jpg");
    }

    /// <summary>Whether every pixel is opaque: a PNG with an alpha channel may still have none transparent</summary>
    private static bool Opaque(SKBitmap bitmap)
    {
        var bytes = bitmap.GetPixelSpan();
        for (var i = 3; i < bytes.Length; i += 4)
        {
            if (bytes[i] != 255)
            {
                return false;
            }
        }
        return true;
    }

    /// <summary>The pixels as the EXIF orientation says they are seen</summary>
    private static SKBitmap Orient(SKBitmap source, SKEncodedOrigin origin)
    {
        float w = source.Width, h = source.Height;
        // x' = scaleX·x + skewX·y + transX; y' = skewY·x + scaleY·y + transY
        SKMatrix? matrix = origin switch
        {
            SKEncodedOrigin.TopRight => new SKMatrix(-1, 0, w, 0, 1, 0, 0, 0, 1),
            SKEncodedOrigin.BottomRight => new SKMatrix(-1, 0, w, 0, -1, h, 0, 0, 1),
            SKEncodedOrigin.BottomLeft => new SKMatrix(1, 0, 0, 0, -1, h, 0, 0, 1),
            SKEncodedOrigin.LeftTop => new SKMatrix(0, 1, 0, 1, 0, 0, 0, 0, 1),
            SKEncodedOrigin.RightTop => new SKMatrix(0, -1, h, 1, 0, 0, 0, 0, 1),
            SKEncodedOrigin.RightBottom => new SKMatrix(0, -1, h, -1, 0, w, 0, 0, 1),
            SKEncodedOrigin.LeftBottom => new SKMatrix(0, 1, 0, -1, 0, w, 0, 0, 1),
            _ => null,
        };
        if (matrix is not { } m)
        {
            return source.Copy();
        }
        var swapped = origin is SKEncodedOrigin.LeftTop or SKEncodedOrigin.RightTop or SKEncodedOrigin.RightBottom or SKEncodedOrigin.LeftBottom;
        var turned = new SKBitmap(source.Info.WithSize(swapped ? source.Height : source.Width, swapped ? source.Width : source.Height));
        using var canvas = new SKCanvas(turned);
        canvas.Clear(SKColors.Transparent);
        canvas.SetMatrix(m);
        // Flips and quarter turns onto whole pixels: nearest sampling copies them unchanged
        canvas.DrawBitmap(source, 0, 0, SKSamplingOptions.Default);
        return turned;
    }

    private static SKBitmap Scale(SKBitmap image, int side)
    {
        var longest = Math.Max(image.Width, image.Height);
        if (longest <= side)
        {
            return image.Copy();
        }
        var ratio = (double)side / longest;
        var size = new SKSizeI(Math.Max((int)Math.Round(image.Width * ratio), 1), Math.Max((int)Math.Round(image.Height * ratio), 1));
        return image.Resize(image.Info.WithSize(size), new SKSamplingOptions(SKCubicResampler.Mitchell))
            ?? throw Invalid();
    }

    private static byte[] Encode(SKBitmap bitmap, SKEncodedImageFormat format)
    {
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(format, format == SKEncodedImageFormat.Jpeg ? JpegQuality : 100) ?? throw Invalid();
        return data.ToArray();
    }
}
