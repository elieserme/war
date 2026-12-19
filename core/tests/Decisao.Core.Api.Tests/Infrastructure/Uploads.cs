using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace Decisao.Core.Api.Tests.Infrastructure;

/// <summary>Pure-BCL PNG images and multipart forms for upload tests (no native imaging dependency)</summary>
public static class Uploads
{
    public static byte[] Png(int width = 40, int height = 30, bool transparent = false)
    {
        var raw = new byte[height * (1 + width * 4)];
        for (var y = 0; y < height; y++)
        {
            var row = y * (1 + width * 4);
            for (var x = 0; x < width; x++)
            {
                var p = row + 1 + x * 4;
                raw[p] = 200;
                raw[p + 1] = 30;
                raw[p + 2] = 30;
                raw[p + 3] = transparent ? (byte)(x * 6 % 256) : (byte)255;
            }
        }

        using var png = new MemoryStream();
        png.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        var header = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(header, width);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), height);
        header[8] = 8;
        header[9] = 6;
        Chunk(png, "IHDR", header);

        using (var data = new MemoryStream())
        {
            using (var z = new ZLibStream(data, CompressionLevel.Fastest, leaveOpen: true))
                z.Write(raw);
            Chunk(png, "IDAT", data.ToArray());
        }

        Chunk(png, "IEND", []);
        return png.ToArray();
    }

    private static void Chunk(Stream png, string type, byte[] data)
    {
        Span<byte> number = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(number, data.Length);
        png.Write(number);
        var typed = Encoding.ASCII.GetBytes(type).Concat(data).ToArray();
        png.Write(typed);
        BinaryPrimitives.WriteUInt32BigEndian(number, Crc32(typed));
        png.Write(number);
    }

    private static uint Crc32(byte[] data)
    {
        var crc = 0xFFFFFFFFu;
        foreach (var b in data)
        {
            crc ^= b;
            for (var k = 0; k < 8; k++)
                crc = (crc & 1) != 0 ? 0xEDB88320u ^ (crc >> 1) : crc >> 1;
        }
        return crc ^ 0xFFFFFFFFu;
    }

    public static MultipartFormDataContent Form(byte[] data, string name, string contentType, params string[] fields)
    {
        var form = new MultipartFormDataContent();
        for (var i = 0; i + 1 < fields.Length; i += 2)
            form.Add(new StringContent(fields[i + 1]), fields[i]);

        var file = new ByteArrayContent(data);
        file.Headers.ContentType = new(contentType);
        form.Add(file, "file", name);
        return form;
    }

    public static MultipartFormDataContent Image(string name, params string[] fields) => Form(Png(), name, "image/png", fields);
}
