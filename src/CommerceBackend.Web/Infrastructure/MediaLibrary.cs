using CommerceBackend.Web.Data;
using Microsoft.EntityFrameworkCore;

namespace CommerceBackend.Web.Infrastructure;

/// <summary>
/// The database side of the media library. Files are produced by MediaPipeline; the record (MediaFile) is created here,
/// via SaveChanges. Media records are not deleted:
/// "move to trash" marks the record Unused and moves the files to the trash folder (Admin only; can be restored).
/// Where a media item is used: product image (ProductImage.MediaId), category cover (Category.CoverMediaId), color
/// sample (Color.MediaId), blog cover and page share image (SitePage.CoverImage, SitePage.ShareImage: the media
/// hash appears in the path). Images inside SitePage sections (the section JSON) are not counted.
/// </summary>
public static class MediaLibrary
{
    /// <summary>Files uploaded at least this many days ago and not used anywhere can be moved to the trash.</summary>
    public const int UnusedDay = 30;

    public enum RecordStatus { New, VarExisting, TrashReturned }

    /// <summary>
    /// Record of the prepared image. If a record with the same hash exists it is returned (the same file is not saved twice); if it is in the trash
    /// it is put back into the library (the files were regenerated during upload). Otherwise a new record is added. Does not save.
    /// </summary>
    public static async Task<(MediaFile Media, RecordStatus Status)> SaveAsync(CommerceDb db, ReadyImage g, CancellationToken ct = default)
    {
        var m = db.MediaFiles.Local.FirstOrDefault(x => x.Hash == g.Hash)
                ?? await db.MediaFiles.SingleOrDefaultAsync(x => x.Hash == g.Hash, ct);
        if (m is not null)
        {
            if (!m.Unused) return (m, RecordStatus.VarExisting);
            m.Unused = false;
            return (m, RecordStatus.TrashReturned);
        }

        m = new MediaFile
        {
            Hash = g.Hash,
            OriginalPath = g.OriginalPath,
            OriginalName = g.OriginalName,
            Width = g.Width,
            Height = g.Height,
            Size = g.Size,
            Type = MediaPath.MimeType(g.Type),
            AltText = null,
            Uploader = OperationPerformer.Valid.Name,
        };
        db.MediaFiles.Add(m);
        return (m, RecordStatus.New);
    }

    /// <summary>A single place where the media is used: type, name and address in the panel.</summary>
    public sealed record Usage(string Type, string Name, string Address);

    public static async Task<List<Usage>> UsagesAsync(CommerceDb db, int mediaId, CancellationToken ct = default)
    {
        var list = new List<Usage>();
        var products = await db.Images.AsNoTracking().Where(g => g.MediaId == mediaId)
            .Select(g => new { g.ProductId, g.Product.Name }).Distinct().OrderBy(x => x.Name).ToListAsync(ct);
        list.AddRange(products.Select(u => new Usage("Product image", u.Name,
            "/admin/products/" + u.ProductId.ToString(System.Globalization.CultureInfo.InvariantCulture) + "/images")));
        var categories = await db.Categories.AsNoTracking().Where(k => k.CoverMediaId == mediaId).Select(k => k.Name).ToListAsync(ct);
        list.AddRange(categories.Select(k => new Usage("Category cover", k, "/admin/categories")));
        var colors = await db.Colors.AsNoTracking().Where(r => r.MediaId == mediaId).Select(r => r.Name).ToListAsync(ct);
        list.AddRange(colors.Select(r => new Usage("Color sample", r, "/admin/swatch")));
        var hash = await db.MediaFiles.AsNoTracking().Where(m => m.Id == mediaId).Select(m => m.Hash).SingleOrDefaultAsync(ct);
        if (hash is null) return list;
        var pages = await db.Pages.AsNoTracking()
            .Where(s => (s.CoverImage != null && s.CoverImage.Contains(hash)) || (s.ShareImage != null && s.ShareImage.Contains(hash)))
            .OrderBy(s => s.Title).Select(s => new { s.Id, s.Title, s.CoverImage, s.ShareImage }).ToListAsync(ct);
        foreach (var s in pages)
        {
            var address = "/admin/page/" + s.Id.ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (s.CoverImage?.Contains(hash, StringComparison.Ordinal) == true) list.Add(new Usage("Blog cover", s.Title, address));
            if (s.ShareImage?.Contains(hash, StringComparison.Ordinal) == true) list.Add(new Usage("Share image", s.Title, address));
        }
        return list;
    }

    /// <summary>Media uploaded before the threshold, currently unused anywhere and not in the trash.</summary>
    public static IQueryable<MediaFile> UnusedQuery(CommerceDb db, DateTime threshold) =>
        db.MediaFiles.Where(m => !m.Unused
                                     && m.CreationDate < threshold
                                     && !db.Images.Any(g => g.MediaId == m.Id)
                                     && !db.Categories.Any(k => k.CoverMediaId == m.Id)
                                     && !db.Colors.Any(r => r.MediaId == m.Id)
                                     && !db.Pages.Any(s => (s.CoverImage != null && s.CoverImage.Contains(m.Hash))
                                                              || (s.ShareImage != null && s.ShareImage.Contains(m.Hash))));

    /// <summary>The current threshold (30 days before today, UTC).</summary>
    public static DateTime Threshold(TimeProvider clock) => clock.GetUtcNow().UtcDateTime.AddDays(-UnusedDay);

    /// <summary>
    /// Marks the record Unused and moves the files to the trash. The record is written first (in the caller's database transaction, not yet
    /// committed), then the files are moved; if the move fails an error is returned and the caller rolls back the operation. The caller checks that the record
    /// can be moved to the trash.
    /// </summary>
    public static async Task<string?> TrashMoveAsync(CommerceDb db, MediaPipeline pipeline, MediaFile m, CancellationToken ct = default)
    {
        if (MediaPath.MimeTypeResolve(m.Type) is not { } type) return "Unknown media type: " + m.Type;
        m.Unused = true;
        await db.SaveChangesAsync(ct);
        return pipeline.TrashMove(m.Hash, type);
    }

    /// <summary>Restores the record from the trash to the library and puts the files back (the reverse of TrashMoveAsync).</summary>
    public static async Task<string?> BackFetchAsync(CommerceDb db, MediaPipeline pipeline, MediaFile m, CancellationToken ct = default)
    {
        if (MediaPath.MimeTypeResolve(m.Type) is not { } type) return "Unknown media type: " + m.Type;
        m.Unused = false;
        await db.SaveChangesAsync(ct);
        return pipeline.BackFetch(m.Hash, type);
    }
}
