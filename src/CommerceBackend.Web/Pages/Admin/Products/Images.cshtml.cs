using CommerceBackend.Web.Infrastructure;
using CommerceBackend.Web.Infrastructure.Panel;
using CommerceBackend.Web.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CommerceBackend.Web.Pages.Admin.Products;

/// <summary>
/// Product edit, Images tab: multi-file upload or picking from the media library, sorting (the first image is the cover),
/// alt text per image, focus point and removing images. Removing an image deletes its row; the file (MediaFile) stays in the
/// library. Every save carries the product version (VersionAudit(product)); the focus point lives on the media record itself,
/// so when it changes the media version is checked too.
/// </summary>
[Guide("product-images")]
[RequestSizeLimit(MediaUpload.RequestLimit)]
[RequestFormLimits(MultipartBodyLengthLimit = MediaUpload.RequestLimit)]
public sealed class ImagesModel(CommerceDb db, MediaPipeline pipeline) : ProductTabModel(db)
{
    public override ProductTab Tab => ProductTab.Images;

    public const int PickerSize = 24;

    /// <summary>"Pick from media library" section: open when ?media=1.</summary>
    [BindProperty(SupportsGet = true, Name = "media")] public int Media { get; set; }
    public bool PickerOpen => Media == 1;
    [BindProperty(SupportsGet = true, Name = "search")] public string? Search { get; set; }
    [BindProperty(SupportsGet = true), FromQuery(Name = "page")] public int SitePage { get; set; } = 1;

    [BindProperty] public MediaUpload.Input Upload { get; set; } = new();
    /// <summary>Image ids in the new order (panel-sort.js rewrites the order in the form).</summary>
    [BindProperty] public List<int> Order { get; set; } = [];
    [BindProperty] public List<ImageInput> Images { get; set; } = [];
    /// <summary>Media selected from the library.</summary>
    [BindProperty] public List<int> MediaIds { get; set; } = [];
    /// <summary>Image to remove.</summary>
    [BindProperty] public int? ImageId { get; set; }

    public sealed class ImageInput
    {
        public int Id { get; set; }
        public string? AltText { get; set; }
        /// <summary>Focus point (0 to 1, dot decimal). The "First" fields hold the value when the form was opened; if unchanged, media is not written.</summary>
        public string? FocusX { get; set; }
        public string? FocusY { get; set; }
        public string? FocusXFirst { get; set; }
        public string? FocusYFirst { get; set; }
        /// <summary>Media version when the form was opened.</summary>
        public long? MediaVersion { get; set; }
    }

    public sealed record ImageRow(int Id, string Path, string? AltText, int? MediaId, string? Hash, string? MediaAltText,
        double FocusX, double FocusY, DateTime? MediaUpdate, string? OriginalName, int? Width, int? Height)
    {
        public string Small => Hash is null ? Path : MediaPath.Webp(Hash, MediaPath.SmallWidth);
        public long? MediaVersion => MediaUpdate?.Ticks;
    }

    public sealed record PickerRow(int Id, string Hash, string? OriginalName, string? AltText, double FocusX, double FocusY);

    public List<ImageRow> List { get; private set; } = [];
    public PagedList<PickerRow>? Picker { get; private set; }
    public HashSet<int> LinkedMedia { get; private set; } = [];
    public string? UploadClosed => pipeline.ClosedReason;

    /// <summary>Alt text the storefront uses for an image with empty alt text (same rule as Catalog.ImageAltText).</summary>
    public string DefaultAlt(ImageRow g, int order) => Catalog.ImageAltText(null, g.MediaAltText, Title!.Name, order);

    public async Task<IActionResult> OnGetAsync()
    {
        if (!await UploadAsync()) return NotFound();
        return Page();
    }

    /// <summary>Prepares a single file (the first step for the JavaScript uploader); writes nothing to the database.</summary>
    public Task<IActionResult> OnPostPrepareAsync(IFormFile? file) => MediaUpload.PrepareAsync(pipeline, file, HttpContext.RequestAborted);

    /// <summary>Saves the uploaded images to the library and appends them to the product.</summary>
    public async Task<IActionResult> OnPostUploadAsync()
    {
        var name = await ProductNameAsync();
        if (name is null) return NotFound();
        var (ready, rejections) = await MediaUpload.BulkPrepareAsync(pipeline, Upload, HttpContext.RequestAborted);
        if (ready.Count == 0)
        {
            Error = rejections.Count > 0 ? "No image was added. " + string.Join("; ", rejections) + "." : "Choose a file to upload.";
            Response.StatusCode = StatusCodes.Status400BadRequest;
            await UploadAsync();
            return Page();
        }

        return await OperationAsync(apply: async () =>
            {
                var u = await Db.Products.SingleAsync(x => x.Id == Id);
                VersionAudit(u);
                var linked = await LinkedMediaAsync();
                var order = await NextOrderAsync();
                int newValue = 0, varExisting = 0, trash = 0, added = 0, alreadyOnProduct = 0;
                foreach (var g in ready)
                {
                    var (m, status) = await MediaLibrary.SaveAsync(Db, g);
                    switch (status)
                    {
                        case MediaLibrary.RecordStatus.New: newValue++; break;
                        case MediaLibrary.RecordStatus.VarExisting: varExisting++; break;
                        default: trash++; break;
                    }
                    if (m.Id != 0 && linked.Contains(m.Id)) { alreadyOnProduct++; continue; }
                    Db.Images.Add(new ProductImage { ProductId = Id, Media = m, Path = MediaPath.Webp(g.Hash, MediaPath.StorefrontWidth), Order = order++ });
                    added++;
                }
                if (!await SaveAsync()) return null;
                var extra = (added > 0 ? (added == 1 ? "1 image added to the product." : $"{added} images added to the product.") : "No new image was added to the product.")
                         + (alreadyOnProduct > 0 ? $" {alreadyOnProduct} images were already on this product." : "");
                return MediaUpload.Summary(newValue, varExisting, trash, rejections, extra);
            },
            againShow: async () => { await UploadAsync(); return Page(); });
    }

    /// <summary>Appends the images picked from the media library to the product.</summary>
    public async Task<IActionResult> OnPostBindAsync()
    {
        var name = await ProductNameAsync();
        if (name is null) return NotFound();
        return await OperationAsync(apply: async () =>
            {
                var u = await Db.Products.SingleAsync(x => x.Id == Id);
                VersionAudit(u);
                var ids = MediaIds.Distinct().ToList();
                var media = await Db.MediaFiles.Where(m => ids.Contains(m.Id) && !m.Unused).ToListAsync();
                if (media.Count == 0) { Error = "Choose images from the library."; return null; }
                var linked = await LinkedMediaAsync();
                var order = await NextOrderAsync();
                var added = 0;
                foreach (var id in ids)
                {
                    if (media.FirstOrDefault(x => x.Id == id) is not { } m || linked.Contains(m.Id)) continue;
                    Db.Images.Add(new ProductImage { ProductId = Id, MediaId = m.Id, Path = MediaPath.Webp(m.Hash, MediaPath.StorefrontWidth), Order = order++ });
                    added++;
                }
                if (added == 0) { Error = "The selected images are already on this product."; return null; }
                await Db.SaveChangesAsync();
                return added == 1 ? "1 image added from the library." : $"{added} images added from the library.";
            },
            againShow: async () => { Media = 1; await UploadAsync(); return Page(); });
    }

    /// <summary>Saves order, alt texts and focus points.</summary>
    public async Task<IActionResult> OnPostSaveAsync()
    {
        var name = await ProductNameAsync();
        if (name is null) return NotFound();
        return await OperationAsync(apply: async () =>
            {
                var u = await Db.Products.SingleAsync(x => x.Id == Id);
                VersionAudit(u);
                var images = await Db.Images.Include(g => g.Media).Where(g => g.ProductId == Id).ToListAsync();

                if (Order.Count > 0)
                {
                    if (Order.Count != images.Count || !Order.ToHashSet().SetEquals(images.Select(g => g.Id)))
                    {
                        Error = "The image list changed after you opened this page; reload the page and sort again.";
                        return null;
                    }
                    for (var i = 0; i < Order.Count; i++) images.Single(g => g.Id == Order[i]).Order = i;
                }

                foreach (var gi in Images)
                {
                    if (images.FirstOrDefault(x => x.Id == gi.Id) is not { } g)
                    {
                        Error = "The image list changed after you opened this page; reload the page.";
                        return null;
                    }
                    var no = images.OrderBy(x => x.Order).ThenBy(x => x.Id).ToList().IndexOf(g) + 1;
                    var alt = string.IsNullOrWhiteSpace(gi.AltText) ? null : gi.AltText.Trim();
                    if (alt is { Length: > 512 }) { Error = $"The alt text of image {no} can be at most 512 characters."; return null; }
                    g.AltText = alt;

                    if (g.Media is not { } m) continue;
                    if (!MediaUpload.FocusResolve(gi.FocusX, out var x) || !MediaUpload.FocusResolve(gi.FocusY, out var y))
                    {
                        Error = $"The focus point of image {no} must be between 0 and 1 (0 = left/top, 1 = right/bottom).";
                        return null;
                    }
                    var firstX = MediaUpload.FocusResolve(gi.FocusXFirst, out var ix) ? ix : (double?)null;
                    var firstY = MediaUpload.FocusResolve(gi.FocusYFirst, out var iy) ? iy : (double?)null;
                    if (firstX == x && firstY == y) continue; // focus unchanged in this form: leave the media record alone
                    if (gi.MediaVersion is not long ms) { Error = "The form has no media version; reload the page."; return null; }
                    VersionAudit(m, ms);
                    m.FocusX = x;
                    m.FocusY = y;
                }

                await Db.SaveChangesAsync();
                return "Images saved.";
            },
            againShow: async () => { await UploadAsync(); return Page(); });
    }

    /// <summary>Removes an image from the product: the row is deleted, the file stays in the library.</summary>
    public async Task<IActionResult> OnPostRemoveAsync()
    {
        var name = await ProductNameAsync();
        if (name is null) return NotFound();
        return await OperationAsync(apply: async () =>
            {
                var u = await Db.Products.SingleAsync(x => x.Id == Id);
                VersionAudit(u);
                var g = await Db.Images.SingleOrDefaultAsync(x => x.Id == ImageId && x.ProductId == Id);
                if (g is null) { Error = "Image not found on this product; reload the page."; return null; }
                Db.Images.Remove(g);
                await Db.SaveChangesAsync();
                return "Image removed. The file is still in the media library.";
            },
            againShow: async () => { await UploadAsync(); return Page(); });
    }

    Task<string?> ProductNameAsync() => Db.Products.AsNoTracking().Where(x => x.Id == Id).Select(x => x.Name).SingleOrDefaultAsync();

    async Task<HashSet<int>> LinkedMediaAsync() =>
        (await Db.Images.Where(g => g.ProductId == Id && g.MediaId != null).Select(g => g.MediaId!.Value).ToListAsync()).ToHashSet();

    async Task<int> NextOrderAsync() => (await Db.Images.Where(g => g.ProductId == Id).MaxAsync(g => (int?)g.Order) ?? -1) + 1;

    /// <summary>If the same file is uploaded by two requests at once, the second hits the unique hash constraint; give a clear message.</summary>
    async Task<bool> SaveAsync()
    {
        try
        {
            await Db.SaveChangesAsync();
            return true;
        }
        catch (DbUpdateException ex) when (ex is not DbUpdateConcurrencyException)
        {
            Error = "The same file is being saved by another upload right now; reload the page and try again.";
            return false;
        }
    }

    async Task<bool> UploadAsync()
    {
        if (!await ProductTitleUploadAsync()) return false;
        // On an error or conflict the form keeps the version the user already has (the new version is picked up only when the page is reloaded).
        if (Response.StatusCode is not (StatusCodes.Status400BadRequest or StatusCodes.Status409Conflict) || Version is null)
            Version = Title!.UpdateDate.Ticks;

        List = await Db.Images.AsNoTracking().Where(g => g.ProductId == Id).OrderBy(g => g.Order).ThenBy(g => g.Id)
            .Select(g => new ImageRow(g.Id, g.Path, g.AltText, g.MediaId,
                g.Media != null ? g.Media.Hash : null,
                g.Media != null ? g.Media.AltText : null,
                g.Media != null ? g.Media.FocusX : 0.5,
                g.Media != null ? g.Media.FocusY : 0.5,
                g.Media != null ? (DateTime?)g.Media.UpdateDate : null,
                g.Media != null ? g.Media.OriginalName : null,
                g.Media != null ? (int?)g.Media.Width : null,
                g.Media != null ? (int?)g.Media.Height : null))
            .ToListAsync();
        LinkedMedia = List.Select(x => x.MediaId).OfType<int>().ToHashSet();

        if (PickerOpen)
        {
            var q = MediaModel.SearchApply(Db.MediaFiles.AsNoTracking().Where(m => !m.Unused), Search)
                .OrderByDescending(m => m.CreationDate).ThenByDescending(m => m.Id)
                .Select(m => new PickerRow(m.Id, m.Hash, m.OriginalName, m.AltText, m.FocusX, m.FocusY));
            Picker = await PagedList<PickerRow>.CreateAsync(q, SitePage, PickerSize);
        }
        return true;
    }
}
