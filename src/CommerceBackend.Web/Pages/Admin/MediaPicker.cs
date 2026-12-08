using System.Globalization;
using CommerceBackend.Web.Infrastructure;
using CommerceBackend.Web.Data;
using Microsoft.EntityFrameworkCore;

namespace CommerceBackend.Web.Pages.Admin;

/// <summary>A single media file shown in the picker.</summary>
public sealed record MediaOption(int Id, string Name, string Small);

/// <summary>
/// Selecting from the media library for a category cover and a color sample (_MediaPicker). Upload and focus point are on the Media
/// screen; here only an existing file is chosen. A file in the trash cannot be chosen.
/// </summary>
public sealed record MediaPicker(
    string Title,
    string Handler,
    IReadOnlyDictionary<string, string> Rota,
    long? Version,
    string SearchParameter,
    string? Search,
    IReadOnlyDictionary<string, string> SearchHidden,
    IReadOnlyList<MediaOption> Results)
{
    public const int Quantity = 24;

    /// <summary>Address of the small image (480 px WebP; the naming rule of the media pipeline).</summary>
    public static string SmallPath(string hash) => MediaPath.Webp(hash, MediaPath.SmallWidth);

    /// <summary>Searches by name or alt text (the most recently uploaded when empty); items in the trash are excluded.</summary>
    public static async Task<List<MediaOption>> SearchAsync(CommerceDb db, string? search)
    {
        var q = db.MediaFiles.AsNoTracking().Where(x => !x.Unused);
        if (!string.IsNullOrWhiteSpace(search))
        {
            var pattern = "%" + search.Trim().Replace("%", "", StringComparison.Ordinal).Replace("_", "", StringComparison.Ordinal) + "%";
            q = q.Where(x => (x.OriginalName != null && EF.Functions.Like(x.OriginalName, pattern))
                             || (x.AltText != null && EF.Functions.Like(x.AltText, pattern)));
        }
        var rows = await q.OrderByDescending(x => x.Id).Take(Quantity)
            .Select(x => new { x.Id, x.OriginalName, x.AltText, x.Hash }).ToListAsync();
        return rows.Select(x => new MediaOption(x.Id, x.OriginalName ?? x.AltText ?? ("Media " + x.Id.ToString(CultureInfo.InvariantCulture)),
            SmallPath(x.Hash))).ToList();
    }
}
