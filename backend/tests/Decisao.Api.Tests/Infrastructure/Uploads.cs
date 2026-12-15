using SkiaSharp;

namespace Decisao.Api.Tests.Infrastructure;

/// <summary>The images and forms of the upload tests</summary>
public static class Uploads
{
    /// <summary>An opaque PNG of the size (red), or with an alpha growing along x</summary>
    public static byte[] Png(int width = 40, int height = 30, bool transparent = false)
    {
        using var bitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Unpremul));
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                bitmap.SetPixel(x, y, new SKColor(200, 30, 30, transparent ? (byte)(x * 6 % 256) : (byte)255));
            }
        }
        using var image = SKImage.FromBitmap(bitmap);
        return image.Encode(SKEncodedImageFormat.Png, 100).ToArray();
    }

    /// <summary>A multipart form with the file in the field "file", then the text fields (name, value, ...)</summary>
    public static MultipartFormDataContent Form(byte[] data, string name, string contentType, params string[] fields)
    {
        var form = new MultipartFormDataContent();
        for (var i = 0; i + 1 < fields.Length; i += 2)
        {
            form.Add(new StringContent(fields[i + 1]), fields[i]);
        }
        var file = new ByteArrayContent(data);
        file.Headers.ContentType = new(contentType);
        form.Add(file, "file", name);
        return form;
    }

    public static MultipartFormDataContent Image(string name, params string[] fields) => Form(Png(), name, "image/png", fields);
}
