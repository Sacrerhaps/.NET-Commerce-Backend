using System.Buffers;
using System.Globalization;
using System.Security.Cryptography;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using SkiaSharp;

namespace CommerceBackend.Web.Infrastructure;

// Image upload pipeline. Configuration ("Media" section; relative paths are resolved against the content root):
//   Media:Folder          the folder served under /media (Media.cs). Generated sizes are written here.
//   Media:OriginalFolder  the uploaded file itself (sizes can be regenerated from it). NOT SERVED: the original carries EXIF
//                         (location, device). If empty, "<name>-original" next to Folder.
//   Media:TrashFolder      where files go when an Admin moves them to the trash. NOT SERVED. If empty, "<name>-trash".
// The original and trash folders cannot be inside the served folder (otherwise uploads are disabled and the reason is shown in the panel).
//
// The journey of a file:
//   1. The size limit (25 MB) is checked with Content-Length before reading and by counting while reading; the SHA-256
//      hash is taken while the file is written to a temporary folder (content address).
//   2. The type is detected from signature bytes (the extension and the type reported by the browser are ignored): only JPG, PNG, WebP. SVG, HTML,
//      PDF, GIF and HEIC are rejected because they are an open door.
//   3. SKCodec reads only the header: if width × height exceeds 60 megapixels it is rejected without decoding pixels.
//   4. If files for the same hash already exist nothing is processed (the same file is not uploaded twice).
//   5. Otherwise (at most 2 at a time): the EXIF orientation is applied, converted to sRGB, and 480/960/1440/1920 WebP (quality 80) and
//      one 1200 JPEG (feed and share image) are produced. Re-encoding drops EXIF/XMP: metadata is discarded.
//      Images are not enlarged: for a narrow image the largest size file has the image's own width (the name is still "-1920").
//   6. The original is moved to a separate folder. File names come from the content: "{hash}-{width}.webp", "{hash}-1200.jpg",
//      in a subfolder named after the first two characters (so thousands of files do not pile up in one folder): /media/ab/ab12…-960.webp.
// The database record (MediaFile) is not this class's job: MediaLibrary writes it, via SaveChanges.

/// <summary>Type of the uploaded file as recognized (from signature bytes).</summary>
public enum ImageType { Jpeg, Png, Webp }

/// <summary>The resolved full paths of the media folders. When Block is set, uploads are disabled (the reason is shown in the panel).</summary>
public sealed record MediaFolders(string? Offered, string? Original, string? Trash, string? Block)
{
    public static MediaFolders Resolve(IConfiguration setting, string contentRoot)
    {
        var offered = OperationsSetup.FolderResolve(setting["Media:Folder"], contentRoot);
        if (offered is null)
            return new(null, null, null, "The media folder is not configured (Media:Folder). To upload images, set the folder in the deployment configuration.");
        offered = Path.TrimEndingDirectorySeparator(offered);
        var original = OperationsSetup.FolderResolve(setting["Media:OriginalFolder"], contentRoot) ?? offered + "-original";
        var trash = OperationsSetup.FolderResolve(setting["Media:TrashFolder"], contentRoot) ?? offered + "-trash";
        foreach (var (name, path) in new[] { ("Media:OriginalFolder", original), ("Media:TrashFolder", trash) })
            if (OperationsSetup.ApplicationInside(path, offered) || OperationsSetup.ApplicationInside(offered, path))
                return new(offered, original, trash, $"{name} cannot be inside the served media folder (the location data in the originals would become public).");
        return new(offered, original, trash, null);
    }
}

/// <summary>Media addresses and sizes used on the site (single place).</summary>
public static class MediaPath
{
    /// <summary>Generated WebP widths (smallest to largest).</summary>
    public static readonly IReadOnlyList<int> WebpWidths = [480, 960, 1440, 1920];
    /// <summary>Feed and share (OG) image: JPEG.</summary>
    public const int JpegWidth = 1200;
    /// <summary>The storefront address of a product image (ProductImage.Path) is this size.</summary>
    public const int StorefrontWidth = 1440;
    /// <summary>Small image in panel lists.</summary>
    public const int SmallWidth = 480;
    /// <summary>Size shown in the focus picker.</summary>
    public const int PreviewWidth = 960;

    public static bool HashValid(string? h) => h is { Length: 64 } && h.All(c => char.IsAsciiDigit(c) || c is >= 'a' and <= 'f');

    public static string Webp(string hash, int width) =>
        $"{Media.Path}/{hash[..2]}/{hash}-{width.ToString(CultureInfo.InvariantCulture)}.webp";

    public static string Jpeg(string hash) => $"{Media.Path}/{hash[..2]}/{hash}-{JpegWidth.ToString(CultureInfo.InvariantCulture)}.jpg";

    /// <summary>
    /// Hash in a media library path ("/media/ab/{hash}-960.webp" or "-1200.jpg"); null if the path is not from the library. Every
    /// media item has all WebP widths and the JPEG: the path of any other size can be built from the hash.
    /// </summary>
    public static string? Hash(string? path)
    {
        if (path is null || !path.StartsWith(Media.Path + "/", StringComparison.Ordinal)) return null;
        var parts = path[(Media.Path.Length + 1)..].Split('/');
        if (parts.Length != 2 || parts[0].Length != 2 || !parts[0].All(c => char.IsAsciiDigit(c) || c is >= 'a' and <= 'f')) return null;
        var name = parts[1];
        var dash = name.LastIndexOf('-');
        var nokta = name.LastIndexOf('.');
        if (dash != 64 || nokta < dash) return null;
        var hash = name[..dash];
        var width = name[(dash + 1)..nokta];
        var extension = name[(nokta + 1)..];
        return HashValid(hash) && width.Length > 0 && width.All(char.IsAsciiDigit)
               && extension is "webp" or "jpg"
            ? hash
            : null;
    }

    /// <summary>Focus point (0 to 1) to CSS object-position ("30% 42.5%"); culture independent.</summary>
    public static string ObjectPosition(double x, double y) =>
        string.Create(CultureInfo.InvariantCulture, $"{Math.Round(x * 100, 1)}% {Math.Round(y * 100, 1)}%");

    /// <summary>Whether the focus is exactly the center (the default; not written separately on the storefront).</summary>
    public static bool Center(double x, double y) => Math.Abs(x - 0.5) < 0.0005 && Math.Abs(y - 0.5) < 0.0005;

    public static string Extension(ImageType t) => t switch { ImageType.Png => "png", ImageType.Webp => "webp", _ => "jpg" };

    public static string MimeType(ImageType t) => t switch { ImageType.Png => "image/png", ImageType.Webp => "image/webp", _ => "image/jpeg" };

    public static ImageType? MimeTypeResolve(string? mime) => mime switch
    {
        "image/jpeg" => ImageType.Jpeg,
        "image/png" => ImageType.Png,
        "image/webp" => ImageType.Webp,
        _ => null,
    };
}

/// <summary>Type check by signature bytes. The extension and the browser-reported type are not trusted; the content decides.</summary>
public static class ImageSignature
{
    /// <summary>Number of bytes that must be read for the check.</summary>
    public const int Length = 512;

    public static (ImageType? Type, string? Red) Audit(ReadOnlySpan<byte> b)
    {
        if (b.Length == 0) return (null, "The file is empty.");
        if (b.Length >= 3 && b[0] == 0xFF && b[1] == 0xD8 && b[2] == 0xFF) return (ImageType.Jpeg, null);
        if (b.StartsWith((ReadOnlySpan<byte>)[0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A])) return (ImageType.Png, null);
        if (b.Length >= 12 && b[..4].SequenceEqual("RIFF"u8) && b.Slice(8, 4).SequenceEqual("WEBP"u8)) return (ImageType.Webp, null);

        if (b.StartsWith("%PDF"u8)) return (null, "A PDF is not accepted as an image.");
        if (b.StartsWith("GIF8"u8)) return (null, "GIF is not accepted; upload JPG, PNG or WebP.");
        if (b.Length >= 12 && b.Slice(4, 4).SequenceEqual("ftyp"u8))
            return (null, "HEIC/AVIF is not accepted; choose the \"Most Compatible\" format on your phone or convert the file to JPG.");

        // Text-based files: if it starts with "<" after the BOM and whitespace, it is SVG or HTML/XML.
        var text = b;
        if (text.StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF])) text = text[3..];
        while (text.Length > 0 && text[0] is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n') text = text[1..];
        if (text.Length > 0 && text[0] == (byte)'<')
        {
            var start = System.Text.Encoding.UTF8.GetString(text).ToLowerInvariant();
            return start.Contains("<svg", StringComparison.Ordinal)
                ? (null, "SVG is not accepted (a script can be embedded in it); upload JPG, PNG or WebP.")
                : (null, "An HTML or text file is not accepted as an image.");
        }
        return (null, "Unsupported file type; only JPG, PNG and WebP are accepted.");
    }
}

/// <summary>A prepared image (files written to disk). Width and height are with the EXIF orientation applied.</summary>
public sealed record ReadyImage(string Hash, ImageType Type, int Width, int Height, long Size, string OriginalPath, string? OriginalName,
    bool AlreadyExisted);

/// <summary>Result of preparation: Image or Red (a reason, shown to the user).</summary>
public sealed record PreparationResult(ReadyImage? Image, string? Red)
{
    internal static PreparationResult Reject(string reason) => new(null, reason);
}

/// <summary>Image processing service (singular). Details: the description at the top of the file.</summary>
public sealed class MediaPipeline(IConfiguration setting, IHostEnvironment environment, ILogger<MediaPipeline> log)
{
    /// <summary>Largest uploadable file: 25 MB.</summary>
    public const long MaxSize = 25L * 1024 * 1024;
    /// <summary>Limit above which an image is rejected without decoding (against pixel bombs): 60 megapixels.</summary>
    public const long MaxPixels = 60_000_000;
    /// <summary>At most this many images are processed at once (memory on a shared server: 60 MP is about 240 MB).</summary>
    public const int ParallelTimedProcessing = 2;
    /// <summary>If a processing wait lasts longer than this, the request returns "server busy".</summary>
    static readonly TimeSpan OrderWaiting = TimeSpan.FromMinutes(2);

    const int WebpQuality = 80;
    const int JpegQuality = 82;
    /// <summary>Temporary area inside the original folder (document uploads use it too).</summary>
    internal const string TemporaryName = "_temporary";

    readonly SemaphoreSlim gate = new(ParallelTimedProcessing, ParallelTimedProcessing);
    readonly Lock measurement = new();
    int nowProcessing;

    /// <summary>Measurement (test): the highest number of images processed at once.</summary>
    internal int MaxConcurrent { get; private set; }

    MediaFolders? folders;

    /// <summary>The native library check is done once per process (the result does not change).</summary>
    static readonly Lazy<string?> localLibrary = new(LocalLibraryError);

    /// <summary>Folders are read on first use (tests supply the configuration during Build).</summary>
    public MediaFolders Folders => folders ??= MediaFolders.Resolve(setting, environment.ContentRootPath);

    /// <summary>Reason if uploads are off (shown in the panel); null if on.</summary>
    public string? ClosedReason
    {
        get
        {
            var k = Folders;
            if (k.Block is not null) return k.Block;
            if (!Directory.Exists(k.Offered)) return $"Media folder not found ({k.Offered}); images cannot be uploaded.";
            return localLibrary.Value is { } error ? "Image processing does not work on this server (" + error + ")." : null;
        }
    }

    public static string SizeMessage => "The file is larger than 25 MB; upload a smaller file.";

    /// <summary>
    /// Checks the file in the stream and processes it if needed. If the length is known (Content-Length) it is checked before reading.
    /// When rejected, nothing permanent is written to disk.
    /// </summary>
    public async Task<PreparationResult> PrepareAsync(Stream input, string? name, long? length, CancellationToken ct = default)
    {
        if (ClosedReason is { } closed) return PreparationResult.Reject(closed);
        if (length == 0) return PreparationResult.Reject("The file is empty.");
        if (length > MaxSize) return PreparationResult.Reject(SizeMessage);

        var k = Folders;
        var temporaryFolder = Path.Combine(k.Original!, TemporaryName);
        Directory.CreateDirectory(temporaryFolder);
        var temporary = Path.Combine(temporaryFolder, Guid.NewGuid().ToString("N"));
        try
        {
            var start = new byte[ImageSignature.Length];
            var startLength = 0;
            long total = 0;
            using var summary = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            await using (var logout = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            {
                var tampon = ArrayPool<byte>.Shared.Rent(81920);
                try
                {
                    int n;
                    while ((n = await input.ReadAsync(tampon.AsMemory(0, 81920), ct)) > 0)
                    {
                        total += n;
                        if (total > MaxSize) return PreparationResult.Reject(SizeMessage);
                        if (startLength < start.Length)
                        {
                            var take = Math.Min(n, start.Length - startLength);
                            tampon.AsSpan(0, take).CopyTo(start.AsSpan(startLength));
                            startLength += take;
                        }
                        summary.AppendData(tampon, 0, n);
                        await logout.WriteAsync(tampon.AsMemory(0, n), ct);
                    }
                }
                finally
                {
                    ArrayPool<byte>.Shared.Return(tampon);
                }
            }

            var (type, red) = ImageSignature.Audit(start.AsSpan(0, startLength));
            if (type is not { } t) return PreparationResult.Reject(red!);

            var title = TitleRead(temporary, t);
            if (title.Red is not null) return PreparationResult.Reject(title.Red);

            var hash = Convert.ToHexStringLower(summary.GetHashAndReset());
            var original = OriginalFile(hash, t);
            var alreadyExisted = File.Exists(original) && DimensionsDone(hash);
            if (!alreadyExisted)
            {
                if (await GenerateAsync(temporary, hash, ct) is { } productionError) return PreparationResult.Reject(productionError);
                Move(temporary, original);
            }
            return new PreparationResult(new ReadyImage(hash, t, title.Width, title.Height, total,
                OriginalRelative(hash, t), NameClear(name), alreadyExisted), null);
        }
        finally
        {
            Delete(temporary);
        }
    }

    /// <summary>
    /// An image prepared earlier (two-step upload in the panel: files are prepared one by one first, then the hashes are saved in one operation
    /// group). Null if the original is missing; if one of the sizes is missing it is regenerated from the original.
    /// </summary>
    public async Task<PreparationResult> ReadyReadAsync(string hash, string? name, CancellationToken ct = default)
    {
        if (ClosedReason is { } closed) return PreparationResult.Reject(closed);
        if (!MediaPath.HashValid(hash)) return PreparationResult.Reject("Invalid file hash.");
        foreach (var t in Enum.GetValues<ImageType>())
        {
            var original = OriginalFile(hash, t);
            if (!File.Exists(original)) continue;
            var title = TitleRead(original, t);
            if (title.Red is not null) return PreparationResult.Reject(title.Red);
            var done = DimensionsDone(hash);
            if (!done && await GenerateAsync(original, hash, ct) is { } error) return PreparationResult.Reject(error);
            return new PreparationResult(new ReadyImage(hash, t, title.Width, title.Height, new FileInfo(original).Length,
                OriginalRelative(hash, t), NameClear(name), done), null);
        }
        return PreparationResult.Reject("The file was not found on the server; upload it again.");
    }

    /// <summary>Full paths of the generated sizes and the original (moving to the trash walks through them).</summary>
    IEnumerable<string> Files(string root, string hash, ImageType type, bool originalIncluded)
    {
        var folder = Path.Combine(root, hash[..2]);
        foreach (var g in MediaPath.WebpWidths) yield return Path.Combine(folder, $"{hash}-{g.ToString(CultureInfo.InvariantCulture)}.webp");
        yield return Path.Combine(folder, $"{hash}-{MediaPath.JpegWidth.ToString(CultureInfo.InvariantCulture)}.jpg");
        if (originalIncluded) yield return Path.Combine(folder, $"{hash}.{MediaPath.Extension(type)}");
    }

    /// <summary>
    /// Moves the files (sizes + original) to the trash folder; they are no longer served on the site. If one file cannot be moved, the ones already moved are put back
    /// and an error is returned. Already in the trash (a retry) counts as success.
    /// </summary>
    public string? TrashMove(string hash, ImageType type) => Bulk(hash, type, trashCorrect: true);

    /// <summary>Puts the files from the trash back. If they are found neither in place nor in the trash an error is returned (the file must be uploaded again).</summary>
    public string? BackFetch(string hash, ImageType type) => Bulk(hash, type, trashCorrect: false);

    string? Bulk(string hash, ImageType type, bool trashCorrect)
    {
        if (ClosedReason is { } closed) return closed;
        if (!MediaPath.HashValid(hash)) return "Invalid file hash.";
        var k = Folders;
        var inplace = Files(k.Offered!, hash, type, originalIncluded: false)
            .Append(OriginalFile(hash, type)).ToList();
        var inTrash = Files(k.Trash!, hash, type, originalIncluded: true).ToList();
        var (source, target) = trashCorrect ? (inplace, inTrash) : (inTrash, inplace);

        if (!trashCorrect && !source.Any(File.Exists) && !target.Any(File.Exists))
            return "Files not found in the trash folder; upload the image again.";

        var moved = new List<(string Source, string Target)>();
        try
        {
            for (var i = 0; i < source.Count; i++)
            {
                if (!File.Exists(source[i])) continue; // missing size or a retry: nothing to move
                Directory.CreateDirectory(Path.GetDirectoryName(target[i])!);
                File.Move(source[i], target[i], overwrite: true);
                moved.Add((source[i], target[i]));
            }
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log.LogError(ex, "Media files could not be moved ({Hash}, trash: {Trash}); putting back the ones already moved.", hash, trashCorrect);
            foreach (var (k1, h1) in moved)
                try { File.Move(h1, k1, overwrite: true); }
                catch (Exception ex2) when (ex2 is IOException or UnauthorizedAccessException)
                { log.LogError(ex2, "Media file could not be put back: {File}", h1); }
            return "The files could not be moved (" + ex.Message + "); nothing changed.";
        }
    }

    /// <summary>Whether image processing works on the server (whether the native library loads). The /health "image" entry.</summary>
    public static string? LocalLibraryError()
    {
        try
        {
            using var b = new SKBitmap(new SKImageInfo(2, 2, SKImageInfo.PlatformColorType, SKAlphaType.Premul));
            b.Erase(SKColors.White);
            using var pm = b.PeekPixels();
            using var d = pm.Encode(new SKWebpEncoderOptions(SKWebpEncoderCompression.Lossy, WebpQuality));
            return d is { Size: > 0 } ? null : "WebP could not be encoded.";
        }
        catch (Exception ex) when (ex is DllNotFoundException or TypeInitializationException or BadImageFormatException or EntryPointNotFoundException)
        {
            return "The SkiaSharp native library could not be loaded: " + ex.GetBaseException().Message;
        }
    }

    string OriginalFile(string hash, ImageType t) => Path.Combine(Folders.Original!, OriginalRelative(hash, t));

    /// <summary>Path of the original relative to the original folder (MediaFile.OriginalPath), e.g. "ab/ab12….jpg".</summary>
    static string OriginalRelative(string hash, ImageType t) => $"{hash[..2]}/{hash}.{MediaPath.Extension(t)}";

    bool DimensionsDone(string hash) => Files(Folders.Offered!, hash, ImageType.Jpeg, originalIncluded: false).All(File.Exists);

    /// <summary>The file name is for display and search only: path parts and control characters are dropped, and it is shortened.</summary>
    internal static string? NameClear(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        var plain = Path.GetFileName(name.Replace('\\', '/'));
        plain = new string(plain.Where(c => !char.IsControl(c)).ToArray()).Trim();
        return plain.Length == 0 ? null : plain.Length > 200 ? plain[..200] : plain;
    }

    readonly record struct Title(int Width, int Height, string? Red);

    /// <summary>Header only: size, type consistency, 60 MP limit. Pixels are not decoded.</summary>
    static Title TitleRead(string path, ImageType expected)
    {
        using var codec = SKCodec.Create(path, out _);
        if (codec is null) return new(0, 0, "The image could not be read: the file is broken or incomplete.");
        var format = codec.EncodedFormat switch
        {
            SKEncodedImageFormat.Jpeg => ImageType.Jpeg,
            SKEncodedImageFormat.Png => ImageType.Png,
            SKEncodedImageFormat.Webp => ImageType.Webp,
            _ => (ImageType?)null,
        };
        if (format != expected) return new(0, 0, "The file does not match its content type; upload JPG, PNG or WebP.");
        var (w, h) = (codec.Info.Width, codec.Info.Height);
        if (w <= 0 || h <= 0) return new(0, 0, "The image could not be read: no size.");
        if ((long)w * h > MaxPixels)
            return new(0, 0, string.Create(CultureInfo.InvariantCulture,
                $"The image is too large: {w} × {h} pixels ({(double)w * h / 1_000_000:0.#} megapixels). At most 60 megapixels; shrink it and upload again."));
        return SideSlanted(codec.EncodedOrigin) ? new(h, w, null) : new(w, h, null);
    }

    /// <summary>EXIF orientation 5 to 8: the image rotates 90°, width and height swap.</summary>
    static bool SideSlanted(SKEncodedOrigin o) => o is SKEncodedOrigin.LeftTop or SKEncodedOrigin.RightTop
        or SKEncodedOrigin.RightBottom or SKEncodedOrigin.LeftBottom;

    /// <summary>Produces the sizes inside the processing gate (at most 2 at once). Returns a reason on error (the file may not have been written).</summary>
    async Task<string?> GenerateAsync(string source, string hash, CancellationToken ct)
    {
        if (!await gate.WaitAsync(OrderWaiting, ct)) return "The server is processing other images right now; try again shortly.";
        try
        {
            lock (measurement)
            {
                nowProcessing++;
                if (nowProcessing > MaxConcurrent) MaxConcurrent = nowProcessing;
            }
            return Generate(source, hash);
        }
        finally
        {
            lock (measurement) nowProcessing--;
            gate.Release();
        }
    }

    string? Generate(string source, string hash)
    {
        using var codec = SKCodec.Create(source, out _);
        if (codec is null) return "The image could not be read: the file is broken or incomplete.";
        var direction = codec.EncodedOrigin;
        var side = SideSlanted(direction);
        var (ow, oh) = (codec.Info.Width, codec.Info.Height);
        var visibleG = side ? oh : ow;
        var visibleY = side ? ow : oh;
        var maxWidth = Math.Min(MediaPath.WebpWidths[^1], visibleG);

        // Scaled decoding: JPEG in 1/8 steps, WebP by free downscaling (PNG full size). So that it is not smaller than the largest output,
        // the requested scale is rounded up by half a step; if that does not fit, it is decoded at full size.
        var size = codec.Info.Size;
        if (maxWidth < visibleG)
        {
            var s = codec.GetScaledDimensions(Math.Min(1f, maxWidth / (float)visibleG + 0.0625f));
            if (s.Width > 0 && s.Height > 0 && (side ? s.Height : s.Width) >= maxWidth) size = s;
        }
        var alfa = codec.Info.AlphaType == SKAlphaType.Opaque ? SKAlphaType.Opaque : SKAlphaType.Premul;
        var info = new SKImageInfo(size.Width, size.Height, SKImageInfo.PlatformColorType, alfa, SKColorSpace.CreateSrgb());
        var present = new SKBitmap();
        try
        {
            if (!present.TryAllocPixels(info)) return "Could not allocate memory for the image; upload a smaller image.";
            var result = codec.GetPixels(info, present.GetPixels());
            if (result != SKCodecResult.Success) return "The image could not be decoded: the file is broken or incomplete.";

            // Halve reductions larger than 2x (2×2 average): shrinking in a single step leaves jagged edges.
            while ((side ? present.Height : present.Width) / 2 >= maxWidth)
            {
                var half = present.Resize(info.WithSize(Math.Max(1, present.Width / 2), Math.Max(1, present.Height / 2)),
                    new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.None));
                if (half is null) return "The image could not be resized.";
                present.Dispose();
                present = half;
            }

            // Targets go from largest to smallest; each is produced from the previous one (ratio ≤ 2). The first also applies the orientation.
            var targets = MediaPath.WebpWidths.Select(g => (Width: g, Jpeg: false))
                .Append((Width: MediaPath.JpegWidth, Jpeg: true))
                .OrderByDescending(x => x.Width).ThenBy(x => x.Jpeg).ToList();
            var folder = Path.Combine(Folders.Offered!, hash[..2]);
            Directory.CreateDirectory(folder);

            SKBitmap? previous = null;
            try
            {
                foreach (var (width, jpeg) in targets)
                {
                    var w = Math.Min(width, visibleG);
                    var h = Math.Max(1, (int)Math.Round(visibleY * (double)w / visibleG));
                    SKBitmap output;
                    if (previous is null) output = DirectionalDraw(present, direction, w, h, info);
                    else if (previous.Width == w && previous.Height == h) output = previous.Copy();
                    else output = previous.Resize(info.WithSize(w, h), new SKSamplingOptions(SKCubicResampler.Mitchell))
                                 ?? throw new InvalidOperationException("The image could not be resized.");

                    var name = $"{hash}-{width.ToString(CultureInfo.InvariantCulture)}.{(jpeg ? "jpg" : "webp")}";
                    var target = Path.Combine(folder, name);
                    if (!File.Exists(target)) Write(target, jpeg ? JpegEncode(output) : WebpEncode(output));
                    previous?.Dispose();
                    previous = output;
                }
            }
            finally
            {
                previous?.Dispose();
            }
            return null;
        }
        finally
        {
            present.Dispose();
        }
    }

    /// <summary>Draws the source at (w × h) rotated by the EXIF orientation.</summary>
    static SKBitmap DirectionalDraw(SKBitmap source, SKEncodedOrigin direction, int w, int h, SKImageInfo info)
    {
        var output = new SKBitmap(info.WithSize(w, h));
        using var canvas = new SKCanvas(output);
        canvas.Clear(SKColors.Transparent);
        var (kw, kh) = (source.Width, source.Height);
        var (yw, yh) = SideSlanted(direction) ? (kh, kw) : (kw, kh);
        canvas.Scale(w / (float)yw, h / (float)yh);
        var m = DirectionMatrix(direction, kw, kh);
        canvas.Concat(in m);
        canvas.DrawBitmap(source, 0, 0, new SKSamplingOptions(SKCubicResampler.Mitchell), null);
        return output;
    }

    /// <summary>
    /// EXIF orientation to a mapping from source coordinates to visible coordinates (w, h are the source size). EXIF 6 (RightTop): the source's
    /// top row goes right and its left column goes to the top: x' = h − y, y' = x.
    /// </summary>
    internal static SKMatrix DirectionMatrix(SKEncodedOrigin direction, int w, int h) => direction switch
    {
        SKEncodedOrigin.TopRight => new SKMatrix(-1, 0, w, 0, 1, 0, 0, 0, 1),
        SKEncodedOrigin.BottomRight => new SKMatrix(-1, 0, w, 0, -1, h, 0, 0, 1),
        SKEncodedOrigin.BottomLeft => new SKMatrix(1, 0, 0, 0, -1, h, 0, 0, 1),
        SKEncodedOrigin.LeftTop => new SKMatrix(0, 1, 0, 1, 0, 0, 0, 0, 1),
        SKEncodedOrigin.RightTop => new SKMatrix(0, -1, h, 1, 0, 0, 0, 0, 1),
        SKEncodedOrigin.RightBottom => new SKMatrix(0, -1, h, -1, 0, w, 0, 0, 1),
        SKEncodedOrigin.LeftBottom => new SKMatrix(0, 1, 0, -1, 0, w, 0, 0, 1),
        _ => SKMatrix.Identity,
    };

    /// <summary>Encoded without a color space label: pixels are already sRGB, no profile is written to the file (no metadata).</summary>
    static byte[] WebpEncode(SKBitmap b)
    {
        using var pm = new SKPixmap(b.Info.WithColorSpace(null), b.GetPixels(), b.RowBytes);
        using var d = pm.Encode(new SKWebpEncoderOptions(SKWebpEncoderCompression.Lossy, WebpQuality))
                      ?? throw new InvalidOperationException("WebP could not be encoded.");
        return d.ToArray();
    }

    /// <summary>JPEG has no transparency: a transparent image is placed on a white background.</summary>
    static byte[] JpegEncode(SKBitmap b)
    {
        using var background = new SKBitmap(b.Info.WithAlphaType(SKAlphaType.Opaque));
        using (var canvas = new SKCanvas(background))
        {
            canvas.Clear(SKColors.White);
            canvas.DrawBitmap(b, 0, 0, SKSamplingOptions.Default, null);
        }
        using var pm = new SKPixmap(background.Info.WithColorSpace(null), background.GetPixels(), background.RowBytes);
        using var d = pm.Encode(new SKJpegEncoderOptions(JpegQuality, SKJpegEncoderDownsample.Downsample420, SKJpegEncoderAlphaOption.Ignore))
                      ?? throw new InvalidOperationException("JPEG could not be encoded.");
        return d.ToArray();
    }

    /// <summary>So that a half-written file is never visible: written under a temporary name first, then moved. If the same name was written by another request, that one stays.</summary>
    static void Write(string target, byte[] data)
    {
        var temporary = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
        File.WriteAllBytes(temporary, data);
        Move(temporary, target);
    }

    static void Move(string source, string target)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        try
        {
            File.Move(source, target, overwrite: false);
        }
        catch (IOException) when (File.Exists(target))
        {
            // Content-addressed: the same name is the same content; the copy that loses the race is discarded.
            Delete(source);
        }
    }

    static void Delete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}

/// <summary>/health "image": whether SkiaSharp's native library loads on this server (libSkiaSharp.dll on Windows/IIS).</summary>
sealed class ImageProcessingCheck : IHealthCheck
{
    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default) =>
        Task.FromResult(MediaPipeline.LocalLibraryError() is { } error
            ? new HealthCheckResult(context.Registration.FailureStatus, error)
            : HealthCheckResult.Healthy());
}

public static class MediaPipelineSetup
{
    /// <summary>Image processing service + /health "image" check.</summary>
    public static IServiceCollection AddCommerceMediaPipeline(this IServiceCollection services)
    {
        services.AddSingleton<MediaPipeline>();
        services.AddSingleton<DocumentStore>(); // PDFs to download (catalog)
        services.AddHealthChecks().AddCheck<ImageProcessingCheck>("image");
        return services;
    }
}
