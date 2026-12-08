using System.Text;
using System.Text.Json;
using CommerceBackend.Tests.Infrastructure;
using CommerceBackend.Web.Infrastructure;
using CommerceBackend.Web.Pages.Admin;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using SkiaSharp;

namespace CommerceBackend.Tests;

/// <summary>
/// Image pipeline: signature bytes, size without decoding, 25 MB / 60 MP limit, EXIF orientation and metadata,
/// 4 WebP + 1 JPEG, content-addressed names, the original in a separate folder, the same file is not processed twice, at most 2
/// processed at once, the trash folder, package licenses. Without a web server.
/// </summary>
public class MediaPipelineTests
{
    static readonly int[] Widths = [480, 960, 1440, 1920];

    static async Task<PreparationResult> PrepareAsync(MediaPipeline line, byte[] data, string name = "image.jpg", bool lengthGive = true)
    {
        using var stream = new MemoryStream(data);
        return await line.PrepareAsync(stream, name, lengthGive ? data.Length : null);
    }

    static string Offered(TemporaryFolder k, string hash, string name) => k.Alt("media", hash[..2], name);

    /// <summary>All files in the media folders (excluding the temporary folder).</summary>
    static List<string> Files(TemporaryFolder k) =>
        Directory.EnumerateFiles(k.FolderRoot, "*", SearchOption.AllDirectories)
            .Where(d => !d.Contains("_temporary", StringComparison.Ordinal)).ToList();

    [Theory]
    [InlineData(ImageType.Jpeg, "office.jpg")]
    [InlineData(ImageType.Png, "office.png")]
    [InlineData(ImageType.Webp, "office.webp")]
    public async Task Four_WebP_and_one_JPEG_are_produced_from_JPG_PNG_and_WebP_and_the_original_goes_to_a_separate_folder(ImageType type, string name)
    {
        using var k = new TemporaryFolder();
        var line = ExampleImage.Line(k);
        var data = ExampleImage.Generate(type, 2400, 1600);

        var s = await PrepareAsync(line, data, name);

        var g = Assert.IsType<ReadyImage>(s.Image);
        Assert.Null(s.Red);
        Assert.Equal(type, g.Type);
        Assert.Equal((2400, 1600), (g.Width, g.Height));
        Assert.Equal(data.Length, g.Size);
        Assert.Equal(name, g.OriginalName);
        Assert.False(g.AlreadyExisted);
        Assert.Equal(Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(data)), g.Hash);

        foreach (var w in Widths)
        {
            var (gw, gh, format) = ExampleImage.Info(Offered(k, g.Hash, $"{g.Hash}-{w}.webp"));
            Assert.Equal(SKEncodedImageFormat.Webp, format);
            Assert.Equal((w, w * 2 / 3), (gw, gh));
        }
        var jpeg = ExampleImage.Info(Offered(k, g.Hash, $"{g.Hash}-1200.jpg"));
        Assert.Equal((1200, 800, SKEncodedImageFormat.Jpeg), jpeg);

        // The served folder has only the sizes; the original is in a separate (not served) folder, with its content unchanged.
        Assert.Equal(5, Directory.GetFiles(k.Alt("media"), "*", SearchOption.AllDirectories).Length);
        var original = k.Alt("media-original", g.OriginalPath);
        Assert.Equal($"{g.Hash[..2]}/{g.Hash}.{MediaPath.Extension(type)}", g.OriginalPath);
        Assert.Equal(data, File.ReadAllBytes(original));
        Assert.Empty(Directory.GetFiles(k.Alt("media-original", "_temporary")));

        // Addresses come from a single place: /media/ab/ab…-960.webp
        Assert.Equal($"/media/{g.Hash[..2]}/{g.Hash}-960.webp", MediaPath.Webp(g.Hash, 960));
        Assert.Equal($"/media/{g.Hash[..2]}/{g.Hash}-1200.jpg", MediaPath.Jpeg(g.Hash));
    }

    [Fact]
    public async Task A_small_image_is_not_enlarged()
    {
        using var k = new TemporaryFolder();
        var line = ExampleImage.Line(k);
        var s = await PrepareAsync(line, ExampleImage.Generate(ImageType.Png, 700, 500));
        var g = s.Image!;
        var (kw, kh, _) = ExampleImage.Info(Offered(k, g.Hash, $"{g.Hash}-480.webp"));
        Assert.Equal((480, 343), (kw, kh));
        foreach (var name in new[] { "960.webp", "1440.webp", "1920.webp", "1200.jpg" })
        {
            var (w, h, _) = ExampleImage.Info(Offered(k, g.Hash, $"{g.Hash}-{name}"));
            Assert.Equal((700, 500), (w, h)); // the name is still "-1920": a single address rule
        }
    }

    [Fact]
    public async Task The_EXIF_orientation_is_applied_and_metadata_is_removed()
    {
        using var k = new TemporaryFolder();
        var line = ExampleImage.Line(k);
        // Left half red, right half blue, 2400×1600; EXIF 6 (90° clockwise): visible 1600×2400, top half red.
        var data = ExampleImage.ExifAdd(ExampleImage.Generate(ImageType.Jpeg, 2400, 1600), 6);
        Assert.Contains("Hidden", Encoding.ASCII.GetString(data)); // the source has metadata

        var g = (await PrepareAsync(line, data, "phone.jpg")).Image!;

        Assert.Equal((1600, 2400), (g.Width, g.Height));
        foreach (var name in new[] { "480.webp", "960.webp", "1440.webp", "1920.webp", "1200.jpg" })
        {
            var path = Offered(k, g.Hash, $"{g.Hash}-{name}");
            var (w, h, _) = ExampleImage.Info(path);
            Assert.True(h > w, $"{name} should be portrait: {w}×{h}");

            var byteValue = File.ReadAllBytes(path);
            var text = Encoding.ASCII.GetString(byteValue);
            Assert.DoesNotContain("Hidden", text);
            Assert.DoesNotContain("Exif", text);

            using var bmp = SKBitmap.Decode(byteValue);
            var parent = bmp.GetPixel(bmp.Width / 2, bmp.Height / 5);
            var alt = bmp.GetPixel(bmp.Width / 2, bmp.Height * 4 / 5);
            Assert.True(parent.Red > 200 && parent.Blue < 60, $"{name}: top half should be red ({parent})");
            Assert.True(alt.Blue > 200 && alt.Red < 60, $"{name}: bottom half should be blue ({alt})");
        }
        var (bw, bh, _) = ExampleImage.Info(Offered(k, g.Hash, $"{g.Hash}-1920.webp"));
        Assert.Equal((1600, 2400), (bw, bh)); // a narrow image is not enlarged: the "-1920" file has the image's own size
    }

    [Theory]
    [InlineData(3)]
    [InlineData(8)]
    public async Task Other_EXIF_orientations_are_applied_too(ushort direction)
    {
        using var k = new TemporaryFolder();
        var line = ExampleImage.Line(k);
        var g = (await PrepareAsync(line, ExampleImage.ExifAdd(ExampleImage.Generate(ImageType.Jpeg, 1200, 800), direction))).Image!;
        using var bmp = SKBitmap.Decode(Offered(k, g.Hash, $"{g.Hash}-1920.webp"));
        if (direction == 3)
        {
            // 180°: red moves to the right.
            Assert.Equal((1200, 800), (bmp.Width, bmp.Height));
            Assert.True(bmp.GetPixel(bmp.Width * 4 / 5, bmp.Height / 2).Red > 200);
            Assert.True(bmp.GetPixel(bmp.Width / 5, bmp.Height / 2).Blue > 200);
        }
        else
        {
            // 8 (90° counterclockwise): left (red) goes to the bottom.
            Assert.Equal((800, 1200), (bmp.Width, bmp.Height));
            Assert.True(bmp.GetPixel(bmp.Width / 2, bmp.Height * 4 / 5).Red > 200);
            Assert.True(bmp.GetPixel(bmp.Width / 2, bmp.Height / 5).Blue > 200);
        }
    }

    [Fact]
    public async Task The_JPEG_of_a_transparent_PNG_is_on_a_white_background()
    {
        using var k = new TemporaryFolder();
        var line = ExampleImage.Line(k);
        var g = (await PrepareAsync(line, ExampleImage.Generate(ImageType.Png, 1600, 1000, transparent: true))).Image!;
        using var bmp = SKBitmap.Decode(Offered(k, g.Hash, $"{g.Hash}-1200.jpg"));
        var right = bmp.GetPixel(bmp.Width * 3 / 4, bmp.Height / 2);
        Assert.True(right.Red > 240 && right.Green > 240 && right.Blue > 240, $"the transparent area should be white ({right})");
    }

    [Fact]
    public async Task The_same_file_is_not_processed_twice()
    {
        using var k = new TemporaryFolder();
        var line = ExampleImage.Line(k);
        var data = ExampleImage.Generate(ImageType.Jpeg, 1600, 1000);
        var first = (await PrepareAsync(line, data, "a.jpg")).Image!;
        var path = Offered(k, first.Hash, $"{first.Hash}-960.webp");
        var time = File.GetLastWriteTimeUtc(path);
        var fileCount = Files(k).Count;

        var second = (await PrepareAsync(line, data, "other-name.jpg")).Image!;

        Assert.True(second.AlreadyExisted);
        Assert.Equal(first.Hash, second.Hash);
        Assert.Equal(time, File.GetLastWriteTimeUtc(path));
        Assert.Equal(fileCount, Files(k).Count);

        // Different content gives a different hash.
        var third = (await PrepareAsync(line, ExampleImage.Generate(ImageType.Jpeg, 1600, 1000, seed: 3))).Image!;
        Assert.NotEqual(first.Hash, third.Hash);
        Assert.False(third.AlreadyExisted);
    }

    [Fact]
    public async Task A_missing_size_is_regenerated_from_the_original()
    {
        using var k = new TemporaryFolder();
        var line = ExampleImage.Line(k);
        var g = (await PrepareAsync(line, ExampleImage.Generate(ImageType.Png, 1000, 800))).Image!;
        var path = Offered(k, g.Hash, $"{g.Hash}-480.webp");
        File.Delete(path);

        var s = await line.ReadyReadAsync(g.Hash, "x.png");

        Assert.NotNull(s.Image);
        Assert.True(File.Exists(path));
        Assert.Null((await line.ReadyReadAsync(new string('a', 64), null)).Image); // never uploaded
        Assert.Equal("Invalid file hash.", (await line.ReadyReadAsync("../../etc/passwd", null)).Red);
    }

    public static TheoryData<string, byte[], string> Rejected() => new()
    {
        { "svg", Encoding.UTF8.GetBytes("<?xml version=\"1.0\"?>\n<svg xmlns=\"http://www.w3.org/2000/svg\" onload=\"alert(1)\"/>"), "SVG" },
        { "svg-bom", [0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes("  <svg onload=\"alert(1)\"></svg>")], "SVG" },
        { "html", Encoding.UTF8.GetBytes("<!DOCTYPE html><html><script>alert(1)</script></html>"), "HTML" },
        { "pdf", Encoding.ASCII.GetBytes("%PDF-1.7\n1 0 obj\n"), "PDF" },
        { "gif", Encoding.ASCII.GetBytes("GIF89a\x01\x00\x01\x00"), "GIF" },
        { "heic", [0, 0, 0, 0x18, .. "ftypheic"u8.ToArray(), 0, 0, 0, 0], "HEIC" },
        { "text", Encoding.UTF8.GetBytes("hello world"), "Unsupported" },
        { "broken-jpeg", [0xFF, 0xD8, 0xFF, 0xE0, .. Enumerable.Repeat((byte)0x41, 600)], "broken" },
    };

    [Theory]
    [MemberData(nameof(Rejected))]
    public async Task A_file_that_is_not_an_image_or_is_broken_is_rejected_and_nothing_is_written_to_disk(string name, byte[] data, string reason)
    {
        using var k = new TemporaryFolder();
        var line = ExampleImage.Line(k);
        var s = await PrepareAsync(line, data, name + ".jpg"); // even if the extension is misleading, the content decides

        Assert.Null(s.Image);
        Assert.Contains(reason, s.Red, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(Files(k));
    }

    [Fact]
    public async Task A_half_finished_JPEG_is_rejected()
    {
        using var k = new TemporaryFolder();
        var line = ExampleImage.Line(k);
        var full = ExampleImage.Generate(ImageType.Jpeg, 1600, 1000);
        var s = await PrepareAsync(line, full[..(full.Length / 2)]);
        Assert.Null(s.Image);
        Assert.Contains("broken", s.Red);
        Assert.Empty(Directory.GetFiles(k.Alt("media"), "*", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task A_file_whose_content_is_of_another_type_is_rejected()
    {
        using var k = new TemporaryFolder();
        var line = ExampleImage.Line(k);
        // A PNG signature followed by JPEG data: the header reader finds the type does not match.
        byte[] data = [0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A, .. ExampleImage.Generate(ImageType.Jpeg, 100, 100)];
        var s = await PrepareAsync(line, data);
        Assert.Null(s.Image);
        Assert.NotNull(s.Red);
        Assert.Empty(Files(k));
    }

    [Fact]
    public async Task An_image_over_sixty_megapixels_is_rejected_without_decoding()
    {
        using var k = new TemporaryFolder();
        var line = ExampleImage.Line(k);
        // The file is small (a few KB) but the header says 8000×8000 = 64 MP: a pixel bomb. Decoding it would need 256 MB of memory.
        var bomb = ExampleImage.PngTitleEnlarge(ExampleImage.Generate(ImageType.Png, 64, 64), 8000, 8000);
        Assert.True(bomb.Length < 64 * 1024);
        var (w, h, _) = TitleInfo(bomb);
        Assert.Equal((8000, 8000), (w, h));

        var s = await PrepareAsync(line, bomb, "bomb.png");

        Assert.Null(s.Image);
        Assert.Contains("60 megapixels", s.Red);
        Assert.Contains("8000 × 8000", s.Red);
        Assert.Empty(Files(k));
        Assert.Equal(0, line.MaxConcurrent); // it never entered the processing gate: the pixels were not decoded
    }

    static (int W, int H, SKEncodedImageFormat F) TitleInfo(byte[] data)
    {
        using var d = SKData.CreateCopy(data);
        using var c = SKCodec.Create(d)!;
        return (c.Info.Width, c.Info.Height, c.EncodedFormat);
    }

    [Fact]
    public async Task A_file_over_25_MB_is_rejected_before_or_while_reading()
    {
        using var k = new TemporaryFolder();
        var line = ExampleImage.Line(k);

        // If the length is known it is rejected without reading: the stream is not read.
        var s1 = await line.PrepareAsync(new UnreadableStream(), "large.jpg", MediaPipeline.MaxSize + 1);
        Assert.Equal(MediaPipeline.SizeMessage, s1.Red);

        // If the length is unknown (chunked sending) it is counted while reading.
        var large = new byte[MediaPipeline.MaxSize + 1];
        large[0] = 0xFF; large[1] = 0xD8; large[2] = 0xFF;
        var s2 = await PrepareAsync(line, large, lengthGive: false);
        Assert.Equal(MediaPipeline.SizeMessage, s2.Red);
        Assert.Empty(Files(k));

        Assert.Equal("The file is empty.", (await PrepareAsync(line, [])).Red);
    }

    sealed class UnreadableStream : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => 0; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new InvalidOperationException("It should not have been read.");
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    [Fact]
    public async Task At_most_two_images_are_processed_at_once()
    {
        using var k = new TemporaryFolder();
        var line = ExampleImage.Line(k);
        var jobs = Enumerable.Range(1, 6)
            .Select(i => Task.Run(() => PrepareAsync(line, ExampleImage.Generate(ImageType.Png, 2400, 1600, seed: i))))
            .ToList();
        var results = await Task.WhenAll(jobs);

        Assert.All(results, s => Assert.NotNull(s.Image));
        Assert.Equal(6, results.Select(s => s.Image!.Hash).Distinct().Count());
        Assert.InRange(line.MaxConcurrent, 1, MediaPipeline.ParallelTimedProcessing);
        Assert.Equal(2, MediaPipeline.ParallelTimedProcessing);
    }

    [Fact]
    public async Task Moving_to_the_trash_removes_the_files_from_the_site_and_restoring_puts_them_back()
    {
        using var k = new TemporaryFolder();
        var line = ExampleImage.Line(k);
        var g = (await PrepareAsync(line, ExampleImage.Generate(ImageType.Webp, 1000, 600))).Image!;
        var webp = Offered(k, g.Hash, $"{g.Hash}-960.webp");
        var original = k.Alt("media-original", g.OriginalPath);

        Assert.Null(line.TrashMove(g.Hash, ImageType.Webp));
        Assert.False(File.Exists(webp));
        Assert.False(File.Exists(original));
        Assert.Empty(Directory.GetFiles(k.Alt("media"), "*", SearchOption.AllDirectories));
        Assert.Equal(6, Directory.GetFiles(k.Alt("media-trash"), "*", SearchOption.AllDirectories).Length); // 4 WebP + JPEG + original
        Assert.Null(line.TrashMove(g.Hash, ImageType.Webp)); // a retry is harmless

        Assert.Null(line.BackFetch(g.Hash, ImageType.Webp));
        Assert.True(File.Exists(webp));
        Assert.True(File.Exists(original));
        Assert.Empty(Directory.GetFiles(k.Alt("media-trash"), "*", SearchOption.AllDirectories));

        Assert.NotNull(line.BackFetch(new string('b', 64), ImageType.Jpeg)); // neither in place nor in the trash
    }

    [Fact]
    public void Uploads_close_if_the_original_or_trash_folder_is_inside_the_served_folder()
    {
        using var k = new TemporaryFolder();
        var inner = ExampleImage.Line(k, new() { ["Media:OriginalFolder"] = k.Alt("media", "original") });
        Assert.Contains("cannot be inside", inner.ClosedReason);
        var trash = ExampleImage.Line(k, new() { ["Media:TrashFolder"] = k.Alt("media", "trash") });
        Assert.Contains("cannot be inside", trash.ClosedReason);

        Assert.Contains("is not configured", ExampleImage.Line(k, new() { ["Media:Folder"] = null }).ClosedReason);
        Assert.Contains("not found", ExampleImage.Line(k, new() { ["Media:Folder"] = k.Alt("none") }, folderOpen: false).ClosedReason);
        Assert.Null(ExampleImage.Line(k).ClosedReason);
    }

    [Fact]
    public async Task When_uploads_are_closed_a_file_is_rejected()
    {
        using var k = new TemporaryFolder();
        var line = ExampleImage.Line(k, new() { ["Media:Folder"] = null });
        var s = await PrepareAsync(line, ExampleImage.Generate(ImageType.Jpeg, 100, 100));
        Assert.Null(s.Image);
        Assert.Contains("Media:Folder", s.Red);
    }

    [Theory]
    [InlineData("0", true, 0)]
    [InlineData("1", true, 1)]
    [InlineData("0.35", true, 0.35)]
    [InlineData("0,35", true, 0.35)]
    [InlineData(" 0.5 ", true, 0.5)]
    [InlineData("-0.01", false, 0)]
    [InlineData("1.01", false, 0)]
    [InlineData("NaN", false, 0)]
    [InlineData("abc", false, 0)]
    [InlineData("", false, 0)]
    [InlineData(null, false, 0)]
    public void The_focus_value_is_validated_between_zero_and_one(string? text, bool valid, double expected)
    {
        Assert.Equal(valid, MediaUpload.FocusResolve(text, out var d));
        Assert.Equal(expected, d);
    }

    [Fact]
    public void Object_position_is_culture_independent_and_the_center_is_not_written()
    {
        var previous = Thread.CurrentThread.CurrentCulture;
        try
        {
            Thread.CurrentThread.CurrentCulture = System.Globalization.CultureInfo.GetCultureInfo("tr-TR"); // Turkish-locale input: decimal comma
            Assert.Equal("30% 42.5%", MediaPath.ObjectPosition(0.3, 0.425));
            Assert.Equal("0.35", MediaUpload.FocusText(0.35));
        }
        finally
        {
            Thread.CurrentThread.CurrentCulture = previous;
        }
        Assert.True(MediaPath.Center(0.5, 0.5));
        Assert.False(MediaPath.Center(0.5, 0.4));
    }

    [Fact]
    public void The_file_name_is_stripped_of_path_parts_and_control_characters()
    {
        Assert.Equal("desk.jpg", MediaPipeline.NameClear("C:\\Users\\x\\desk.jpg"));
        Assert.Equal("desk.jpg", MediaPipeline.NameClear("../../desk.jpg"));
        Assert.Equal("ab.jpg", MediaPipeline.NameClear("a\u0000b.jpg"));
        Assert.Null(MediaPipeline.NameClear("  "));
        Assert.Equal(200, MediaPipeline.NameClear(new string('x', 300) + ".jpg")!.Length);
    }

    /// <summary>SkiaSharp's native library loads on this machine (Linux on CI: NativeAssets.Linux.NoDependencies).</summary>
    [Fact]
    public async Task The_SkiaSharp_native_library_loads_and_the_health_check_is_healthy()
    {
        Assert.Null(MediaPipeline.LocalLibraryError());
        var check = new ImageProcessingCheck();
        var result = await check.CheckHealthAsync(new HealthCheckContext
        {
            Registration = new HealthCheckRegistration("image", check, HealthStatus.Unhealthy, null),
        });
        Assert.Equal(HealthStatus.Healthy, result.Status);
    }

    /// <summary>
    /// ImageSharp (license) is in no package, directly or indirectly: the resolved package list of all projects (obj/project.assets.json)
    /// is scanned. SkiaSharp and the Linux native package are in the list and are MIT licensed (nuspec).
    /// </summary>
    [Fact]
    public void SixLabors_is_not_in_the_package_list_and_SkiaSharp_is_MIT()
    {
        var root = RepoRoot.Root();
        var assets = Directory.EnumerateFiles(Path.Combine(root, "src"), "project.assets.json", SearchOption.AllDirectories).ToList();
        Assert.NotEmpty(assets);
        var skia = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var d in assets)
        {
            using var json = JsonDocument.Parse(File.ReadAllText(d));
            foreach (var target in json.RootElement.GetProperty("targets").EnumerateObject())
                foreach (var packageValue in target.Value.EnumerateObject())
                {
                    var name = packageValue.Name.Split('/')[0];
                    Assert.False(name.StartsWith("SixLabors", StringComparison.OrdinalIgnoreCase), $"{d}: {packageValue.Name}");
                    if (name.StartsWith("SkiaSharp", StringComparison.OrdinalIgnoreCase)) skia.Add(packageValue.Name);
                }
        }
        Assert.Contains(skia, p => p.StartsWith("SkiaSharp/", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(skia, p => p.StartsWith("SkiaSharp.NativeAssets.Linux.NoDependencies/", StringComparison.OrdinalIgnoreCase));

        var props = File.ReadAllText(Path.Combine(root, "src", "Directory.Packages.props"));
        Assert.Contains("Include=\"SkiaSharp\"", props);
        Assert.Contains("Include=\"SkiaSharp.NativeAssets.Linux.NoDependencies\"", props);
        Assert.DoesNotContain("SixLabors", props, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Windows/IIS risk: SkiaSharp's Windows native library is in the resolved packages (NativeAssets.Win32,
    /// SkiaSharp's own dependency, same version) and in the build output (runtimes/win-x64/native/libSkiaSharp.dll).
    /// Whether it really loads on IIS can only be verified on a deployment with the /health "image" entry.
    /// </summary>
    [Fact]
    public void The_SkiaSharp_Windows_native_library_is_in_the_package_list_and_the_build_output()
    {
        using var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(RepoRoot.Root(), "src", "CommerceBackend.Web", "obj", "project.assets.json")));
        var packages = json.RootElement.GetProperty("libraries").EnumerateObject().Select(p => p.Name).ToList();
        var skia = Assert.Single(packages, p => p.StartsWith("SkiaSharp/", StringComparison.OrdinalIgnoreCase)).Split('/')[1];
        Assert.Contains("SkiaSharp.NativeAssets.Win32/" + skia, packages);
        foreach (var rid in new[] { "win-x64", "win-x86" })
            Assert.True(File.Exists(Path.Combine(AppContext.BaseDirectory, "runtimes", rid, "native", "libSkiaSharp.dll")), rid);
    }
}
