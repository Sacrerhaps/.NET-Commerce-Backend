using System.Globalization;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using CommerceBackend.Web.Shared;

namespace CommerceBackend.Web.Infrastructure;

// PDFs downloaded from the site (catalog, swatches, assembly guide). Separate from images: not resized, no database record;
// files live under Media:Folder/document, and the address is written into a section field (FieldType.Document).
//   The name comes from the content: "{file-name}-{first 12 hex characters of the hash}.pdf". A new catalog is saved under a new name, so the 1-year cache of /media does not
//   show the old one; uploading the same file twice returns the same address. Old files are not deleted: earlier page versions still link to them.
// Upload is chunked: the browser sends the file in PartSize requests in order (panel-document.js), and the parts are assembled in the
// temporary area of the original folder, which is not served. So a large catalog does not hit IIS's request limit (30 MB) and web.config does not need changing.

/// <summary>Result of a part: when Red is set the upload is over (the reason is written in the panel); when Path is set the last part has been saved.</summary>
public sealed record DocumentPartResult(string? Path, long Size, string? Red)
{
    internal static DocumentPartResult Reject(string reason) => new(null, 0, reason);
}

/// <summary>File store for downloadable PDFs (singular). Details: the description at the top of the file.</summary>
public sealed partial class DocumentStore(MediaPipeline pipeline, ILogger<DocumentStore> log)
{
    /// <summary>Largest uploadable file: 100 MB.</summary>
    public const long MaxSize = 100L * 1024 * 1024;
    /// <summary>Size of every part except the last: 8 MB.</summary>
    public const int PartSize = 8 * 1024 * 1024;
    /// <summary>For files larger than this the panel warns that it downloads slowly on a phone.</summary>
    public const long WarningSize = 30L * 1024 * 1024;

    const string Folder = "document";
    const string TemporaryPrefix = "document-";
    static readonly TimeSpan HalfLifetime = TimeSpan.FromHours(24);

    [GeneratedRegex(@"\A/media/document/[a-z0-9]+(?:-[a-z0-9]+)*-[0-9a-f]{12}\.pdf\z")]
    private static partial Regex PathPattern();

    [GeneratedRegex(@"\A[0-9a-f]{32}\z")]
    private static partial Regex IdentityPattern();

    /// <summary>Reason if uploads are off; null if on. The image processing library is not needed for documents.</summary>
    public string? ClosedReason
    {
        get
        {
            var k = pipeline.Folders;
            if (k.Block is not null) return k.Block;
            return Directory.Exists(k.Offered) ? null : $"Media folder not found ({k.Offered}); the file cannot be uploaded.";
        }
    }

    public static string SizeMessage => "The file is larger than 100 MB; upload a smaller PDF.";

    /// <summary>Whether this is the address of a document uploaded from the panel (format check; does not look at whether the file exists).</summary>
    public static bool PathValid(string? path) => path is not null && PathPattern().IsMatch(path);

    /// <summary>Size of the document in bytes; null if the address is invalid or the file is missing (the storefront does not render that row).</summary>
    public long? Size(string? path)
    {
        if (!PathValid(path) || pipeline.Folders.Offered is not { } root) return null;
        var file = new FileInfo(Path.Combine(root, Folder, Path.GetFileName(path!)));
        return file.Exists ? file.Length : null;
    }

    /// <summary>"24.5 MB" or "640 KB".</summary>
    public static string SizeText(long byteValue) => byteValue >= 1024 * 1024
        ? (byteValue / 1024m / 1024m).ToString("0.#", CultureInfo.InvariantCulture) + " MB"
        : Math.Max(1, byteValue / 1024).ToString(CultureInfo.InvariantCulture) + " KB";

    /// <summary>
    /// Writes the next part. identity: 32 hex digits produced by the browser; size: total size of the file. Parts arrive in order: if the order is skipped,
    /// the part size does not match or the file is not a PDF, the half-written file is deleted and Red is returned. On the last part the file is moved into place.
    /// </summary>
    public async Task<DocumentPartResult> PartWriteAsync(string? identity, int order, long size, string? name, Stream part, CancellationToken ct = default)
    {
        if (ClosedReason is { } closed) return DocumentPartResult.Reject(closed);
        if (identity is null || !IdentityPattern().IsMatch(identity)) return DocumentPartResult.Reject("Invalid upload id.");
        if (size <= 0) return DocumentPartResult.Reject("The file is empty.");
        if (size > MaxSize) return DocumentPartResult.Reject(SizeMessage);
        var partCount = (size + PartSize - 1) / PartSize;
        if (order < 0 || order >= partCount) return DocumentPartResult.Reject("Invalid part order; select the file again.");
        var lastPart = order == partCount - 1;
        var expected = lastPart ? size - (long)order * PartSize : PartSize;

        var temporaryFolder = Path.Combine(pipeline.Folders.Original!, MediaPipeline.TemporaryName);
        Directory.CreateDirectory(temporaryFolder);
        if (order == 0) HalvesClear(temporaryFolder);
        var temporary = Path.Combine(temporaryFolder, TemporaryPrefix + identity);

        string? red = null;
        try
        {
            await using (var logout = new FileStream(temporary, order == 0 ? FileMode.CreateNew : FileMode.Open, FileAccess.ReadWrite, FileShare.None, 81920, useAsync: true))
            {
                if (logout.Length != (long)order * PartSize) red = "The upload was interrupted; select the file again.";
                else
                {
                    logout.Seek(0, SeekOrigin.End);
                    red = await CopyAsync(part, logout, expected, ct);
                    if (red is null && order == 0 && !await StartAsync(logout, ct)) red = "Only PDF files can be uploaded.";
                    if (red is null && lastPart && !await LastAsync(logout, ct)) red = "The PDF is incomplete or broken; export it again and upload.";
                }
            }
            if (red is null && !lastPart) return new DocumentPartResult(null, 0, null);
            if (red is null) return Place(temporary, name, size);
        }
        catch (FileNotFoundException) { return DocumentPartResult.Reject("The upload was interrupted; select the file again."); }
        catch (IOException e)
        {
            log.LogWarning(e, "Document part write failed ({Identity}, {Order}).", identity, order);
            red = "Writing the file failed; try again.";
        }
        catch (OperationCanceledException)
        {
            Delete(temporary);
            throw;
        }
        Delete(temporary);
        return DocumentPartResult.Reject(red);
    }

    DocumentPartResult Place(string temporary, string? name, long size)
    {
        string summary;
        using (var stream = File.OpenRead(temporary)) summary = Convert.ToHexStringLower(SHA256.HashData(stream))[..12];
        var body = SlugManufacturer.Generate(Path.GetFileNameWithoutExtension(name ?? ""));
        if (body.Length > 80) body = body[..80].TrimEnd('-');
        var fileName = $"{(body.Length == 0 ? "document" : body)}-{summary}.pdf";

        var folder = Path.Combine(pipeline.Folders.Offered!, Folder);
        Directory.CreateDirectory(folder);
        var target = Path.Combine(folder, fileName);
        if (File.Exists(target) && new FileInfo(target).Length == size) Delete(temporary);
        else File.Move(temporary, target, overwrite: true);
        return new DocumentPartResult($"{Media.Path}/{Folder}/{fileName}", size, null);
    }

    /// <summary>Writes the part; returns a reason if it is shorter or longer than expected.</summary>
    static async Task<string?> CopyAsync(Stream source, FileStream logout, long expected, CancellationToken ct)
    {
        var tampon = new byte[81920];
        long total = 0;
        int n;
        while ((n = await source.ReadAsync(tampon, ct)) > 0)
        {
            total += n;
            if (total > expected) return "The part size does not match; select the file again.";
            await logout.WriteAsync(tampon.AsMemory(0, n), ct);
        }
        if (total != expected) return "The part size does not match; select the file again.";
        await logout.FlushAsync(ct);
        return null;
    }

    /// <summary>Whether the file starts with "%PDF-" (the extension and the type reported by the browser are not checked).</summary>
    static async Task<bool> StartAsync(FileStream f, CancellationToken ct)
    {
        var start = new byte[5];
        f.Seek(0, SeekOrigin.Begin);
        var n = await f.ReadAtLeastAsync(start, start.Length, throwOnEndOfStream: false, ct);
        return n == start.Length && start.AsSpan().SequenceEqual("%PDF-"u8);
    }

    /// <summary>Whether it ends with "%%EOF" (catches a half-finished export).</summary>
    static async Task<bool> LastAsync(FileStream f, CancellationToken ct)
    {
        var last = new byte[Math.Min(2048, f.Length)];
        f.Seek(-last.Length, SeekOrigin.End);
        await f.ReadExactlyAsync(last, ct);
        return last.AsSpan().IndexOf("%%EOF"u8) >= 0;
    }

    /// <summary>Half-finished old uploads (the browser was closed) are deleted after one day.</summary>
    void HalvesClear(string folder)
    {
        try
        {
            foreach (var d in new DirectoryInfo(folder).EnumerateFiles(TemporaryPrefix + "*"))
                if (DateTime.UtcNow - d.LastWriteTimeUtc > HalfLifetime) d.Delete();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            log.LogWarning(e, "Could not clean up half-finished document uploads.");
        }
    }

    void Delete(string path)
    {
        try { File.Delete(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { log.LogWarning(e, "Could not delete temporary document: {Path}", path); }
    }
}
