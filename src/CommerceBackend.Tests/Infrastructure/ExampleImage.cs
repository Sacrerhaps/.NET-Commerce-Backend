using System.Buffers.Binary;
using CommerceBackend.Web.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using SkiaSharp;

namespace CommerceBackend.Tests.Infrastructure;

/// <summary>Sample files produced for the image pipeline tests (encoded with SkiaSharp; no binary files are kept in the repository).</summary>
public static class ExampleImage
{
    /// <summary>An image with a red left half and a blue right half. A different seed produces different content (a different hash).</summary>
    public static byte[] Generate(ImageType type, int w = 2400, int h = 1600, int seed = 0, bool transparent = false)
    {
        using var bmp = new SKBitmap(new SKImageInfo(w, h, SKColorType.Rgba8888, SKAlphaType.Premul));
        using (var c = new SKCanvas(bmp))
        {
            c.Clear(transparent ? SKColors.Transparent : SKColors.Blue);
            using var p = new SKPaint { Color = SKColors.Red };
            c.DrawRect(0, 0, w / 2f, h, p);
            using var q = new SKPaint { Color = new SKColor((byte)(seed * 37 % 256), (byte)(seed * 11 % 256), 40) };
            c.DrawRect(0, 0, Math.Max(1, w / 50f), Math.Max(1, h / 50f), q);
        }
        using var pm = bmp.PeekPixels();
        using var d = type switch
        {
            ImageType.Jpeg => pm.Encode(new SKJpegEncoderOptions(90)),
            ImageType.Png => pm.Encode(new SKPngEncoderOptions()),
            _ => pm.Encode(new SKWebpEncoderOptions(transparent ? SKWebpEncoderCompression.Lossless : SKWebpEncoderCompression.Lossy, 90)),
        };
        return (d ?? throw new InvalidOperationException("The sample image could not be encoded.")).ToArray();
    }

    /// <summary>
    /// Adds EXIF to a JPEG: an orientation (1 to 8) and a Make tag that says "Hidden" (to check that metadata does not reach the output).
    /// </summary>
    public static byte[] ExifAdd(byte[] jpeg, ushort direction)
    {
        var tiff = new List<byte> { (byte)'M', (byte)'M', 0, 42, 0, 0, 0, 8, 0, 2 };
        // IFD entries must be in ascending tag order (TIFF 6.0): Make (0x010F) first, then Orientation (0x0112).
        tiff.AddRange([0x01, 0x0F, 0, 2, 0, 0, 0, 6, 0, 0, 0, 38]);                     // Make (ASCII, 6 bytes, offset 38)
        tiff.AddRange([0x01, 0x12, 0, 3, 0, 0, 0, 1, (byte)(direction >> 8), (byte)direction, 0, 0]); // Orientation (SHORT)
        tiff.AddRange([0, 0, 0, 0]);
        tiff.AddRange("Hidden\0"u8.ToArray());
        var body = "Exif\0\0"u8.ToArray().Concat(tiff).ToArray();
        var length = body.Length + 2;
        byte[] app1 = [0xFF, 0xE1, (byte)(length >> 8), (byte)length, .. body];
        return [.. jpeg.Take(2), .. app1, .. jpeg.Skip(2)];
    }

    /// <summary>Changes the header (IHDR) of a valid small PNG to claim a large size; the pixels do not change.</summary>
    public static byte[] PngTitleEnlarge(byte[] png, int w, int h)
    {
        var b = png.ToArray();
        // Signature (8) + length (4) + "IHDR" (4) = 16: width, 20: height; the CRC is over "IHDR" + 13 bytes of data, at 29.
        BinaryPrimitives.WriteInt32BigEndian(b.AsSpan(16), w);
        BinaryPrimitives.WriteInt32BigEndian(b.AsSpan(20), h);
        BinaryPrimitives.WriteUInt32BigEndian(b.AsSpan(29), Crc32(b.AsSpan(12, 17)));
        return b;
    }

    /// <summary>PNG chunk checksum (CRC-32, IEEE). Here so that no extra package is needed.</summary>
    static uint Crc32(ReadOnlySpan<byte> data)
    {
        var crc = 0xFFFFFFFFu;
        foreach (var b in data)
        {
            crc ^= b;
            for (var i = 0; i < 8; i++) crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320u : crc >> 1;
        }
        return ~crc;
    }

    /// <summary>Size and format from the file header (without decoding).</summary>
    public static (int W, int H, SKEncodedImageFormat Format) Info(string path)
    {
        using var codec = SKCodec.Create(path) ?? throw new InvalidOperationException("Could not read: " + path);
        return (codec.Info.Width, codec.Info.Height, codec.EncodedFormat);
    }

    /// <summary>An image pipeline built with the given folders (without a web server).</summary>
    public static MediaPipeline Line(TemporaryFolder k, Dictionary<string, string?>? extra = null, bool folderOpen = true)
    {
        var setting = new Dictionary<string, string?> { ["Media:Folder"] = k.Alt("media") };
        foreach (var (a, d) in extra ?? []) setting[a] = d;
        if (folderOpen && setting["Media:Folder"] is { } s) Directory.CreateDirectory(s);
        var config = new ConfigurationBuilder().AddInMemoryCollection(setting).Build();
        return new MediaPipeline(config, new Environment(k.FolderRoot), NullLogger<MediaPipeline>.Instance);
    }

    sealed class Environment(string root) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = "Test";
        public string ApplicationName { get; set; } = "CommerceBackend.Tests";
        public string ContentRootPath { get; set; } = root;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
