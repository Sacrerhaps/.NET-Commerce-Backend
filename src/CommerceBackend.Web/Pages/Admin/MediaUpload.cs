using System.Globalization;
using CommerceBackend.Web.Infrastructure;
using Microsoft.AspNetCore.Mvc;

namespace CommerceBackend.Web.Pages.Admin;

/// <summary>
/// Upload parts shared by the Media screen and the product Images tab.
/// Upload has two steps: the browser sends each file in a separate request to the "Prepare" handler (the file is checked, sizes
/// are produced, nothing is written to the database); when all are done the hashes go in a single POST to "Upload" and are saved in one transaction.
/// If JavaScript is off the files themselves come straight to "Upload" (at most 27 MB in total per request).
/// View: _MediaUpload.cshtml, client: wwwroot/js/panel-media.js.
/// </summary>
public static class MediaUpload
{
    /// <summary>
    /// Limit of a single request: 25 MB file + form overhead. Stays below IIS's default limit (30,000,000 bytes); web.config
    /// does not need changing.
    /// </summary>
    public const long RequestLimit = 27L * 1024 * 1024;

    /// <summary>At most how many files in one upload.</summary>
    public const int MaxFiles = 40;

    /// <summary>Fields of the upload form (name prefix "Upload.").</summary>
    public sealed class Input
    {
        /// <summary>Files selected when JavaScript is off.</summary>
        public List<IFormFile> Files { get; set; } = [];
        /// <summary>Hashes of the prepared files (the JavaScript path).</summary>
        public List<string> ReadyHash { get; set; } = [];
        /// <summary>Names of the prepared files (in the same order as ReadyHash).</summary>
        public List<string> ReadyName { get; set; } = [];
        /// <summary>Files rejected in the browser ("name: reason"); shown in the notification.</summary>
        public List<string> Red { get; set; } = [];
    }

    /// <summary>Prepares a single file and returns the result as JSON (200: hash, name, width, height; 400: error).</summary>
    public static async Task<IActionResult> PrepareAsync(MediaPipeline pipeline, IFormFile? file, CancellationToken ct)
    {
        if (file is null) return new JsonResult(new { error = "No file was received." }) { StatusCode = StatusCodes.Status400BadRequest };
        await using var stream = file.OpenReadStream();
        var s = await pipeline.PrepareAsync(stream, file.FileName, file.Length, ct);
        return s.Image is { } g
            ? new JsonResult(new { hash = g.Hash, name = g.OriginalName, width = g.Width, height = g.Height })
            : new JsonResult(new { error = s.Red }) { StatusCode = StatusCodes.Status400BadRequest };
    }

    /// <summary>
    /// Prepares all the images in the form: hashes (prepared earlier) and files (when JavaScript is off). The same content
    /// is counted once. Rejections are returned in "name: reason" form.
    /// </summary>
    public static async Task<(List<ReadyImage> Ready, List<string> Rejections)> BulkPrepareAsync(MediaPipeline pipeline, Input g, CancellationToken ct)
    {
        var ready = new List<ReadyImage>();
        var rejections = g.Red.Where(r => !string.IsNullOrWhiteSpace(r)).Select(r => Shorten(r.Trim(), 300)).Take(MaxFiles).ToList();
        var total = g.ReadyHash.Count + g.Files.Count;
        if (total > MaxFiles)
        {
            rejections.Add($"At most {MaxFiles} files can be uploaded at once; {total} files were selected.");
            return (ready, rejections);
        }

        for (var i = 0; i < g.ReadyHash.Count; i++)
        {
            var name = i < g.ReadyName.Count ? g.ReadyName[i] : null;
            var s = await pipeline.ReadyReadAsync(g.ReadyHash[i]?.Trim() ?? "", name, ct);
            if (s.Image is { } x) ready.Add(x);
            else rejections.Add($"{MediaPipeline.NameClear(name) ?? "file"}: {s.Red}");
        }
        foreach (var d in g.Files)
        {
            await using var stream = d.OpenReadStream();
            var s = await pipeline.PrepareAsync(stream, d.FileName, d.Length, ct);
            if (s.Image is { } x) ready.Add(x);
            else rejections.Add($"{MediaPipeline.NameClear(d.FileName) ?? "file"}: {s.Red}");
        }
        return (ready.DistinctBy(x => x.Hash).ToList(), rejections);
    }

    /// <summary>
    /// The focus value in the form (0 to 1). Read culture independently ("0.35" and "0,35"): even if the server's culture is tr-TR the dot is the decimal separator.
    /// False if empty, not a number or out of range.
    /// </summary>
    public static bool FocusResolve(string? text, out double value)
    {
        value = 0;
        if (string.IsNullOrWhiteSpace(text)) return false;
        if (!double.TryParse(text.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var d)) return false;
        if (double.IsNaN(d) || d < 0 || d > 1) return false;
        value = Math.Round(d, 4);
        return true;
    }

    /// <summary>Text for the form's focus field ("0.35").</summary>
    public static string FocusText(double d) => d.ToString("0.####", CultureInfo.InvariantCulture);

    /// <summary>Notification text: how many files were added, how many already existed, which were rejected.</summary>
    public static string Summary(int newValue, int varExisting, int trashReturning, IReadOnlyList<string> rejections, string? extra = null)
    {
        var parts = new List<string>();
        if (newValue > 0) parts.Add($"Images uploaded: {newValue}.");
        if (varExisting > 0) parts.Add($"Already in the library: {varExisting} (the existing record was used).");
        if (trashReturning > 0) parts.Add($"Restored from the trash to the library: {trashReturning}.");
        if (extra is not null) parts.Add(extra);
        if (rejections.Count > 0) parts.Add("Not uploaded: " + string.Join("; ", rejections) + ".");
        return Shorten(string.Join(" ", parts), 1500);
    }

    static string Shorten(string s, int n) => s.Length > n ? s[..(n - 1)] + "…" : s;
}

/// <summary>
/// Model of the _MediaUpload view. The form goes to the current page's "Upload" handler and the files to "Prepare" (both screens have
/// handlers with the same names).
/// </summary>
/// <param name="ClosedReason">When set, uploads are closed and the reason is written.</param>
/// <param name="Version">The product's version on the product tab (hidden field); empty on the Media screen.</param>
public sealed record MediaUploadForm(string Title, string Hint, string? ClosedReason, long? Version);

/// <summary>Model of the _FocusPicker view. Prefix is the prefix of the field names in the form (e.g. "Form" gives Form.FocusX).</summary>
public sealed record FocusPicker(string Prefix, string Identity, string Image, double X, double Y, string Name);
