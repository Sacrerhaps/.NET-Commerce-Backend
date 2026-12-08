using CommerceBackend.Web.Infrastructure;
using CommerceBackend.Web.Infrastructure.Panel;
using CommerceBackend.Web.Data;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;

namespace CommerceBackend.Web.Pages.Admin;

/// <summary>
/// Media library: upload, search, alt text, focus point, where it is used; unused
/// files and the Admin's "move to trash / restore" operation. Media records are never deleted. File pipeline: Infrastructure/MediaPipeline.cs,
/// record: Infrastructure/MediaLibrary.cs.
/// </summary>
[Guide("media")]
[RequestSizeLimit(MediaUpload.RequestLimit)]
[RequestFormLimits(MultipartBodyLengthLimit = MediaUpload.RequestLimit)]
public sealed class MediaModel(CommerceDb db, MediaPipeline pipeline, IAuthorizationService permission, TimeProvider clock) : PanelPageModel(db)
{
    public const int PageSize = 48;
    public const string UnusedFilter = "unused";
    public const string TrashFilter = "trash";

    [BindProperty(SupportsGet = true, Name = "search")] public string? Search { get; set; }
    /// <summary>Empty: library; "unused": uploaded more than 30 days ago and unused; "trash": in the trash.</summary>
    [BindProperty(SupportsGet = true, Name = "status")] public string? Status { get; set; }
    [BindProperty(SupportsGet = true), FromQuery(Name = "page")] public int SitePage { get; set; } = 1;
    /// <summary>The media whose details are open.</summary>
    [BindProperty(SupportsGet = true, Name = "select")] public int? Select { get; set; }

    [BindProperty] public MediaUpload.Input Upload { get; set; } = new();
    [BindProperty] public LayoutInput Form { get; set; } = new();

    public sealed class LayoutInput
    {
        public string? AltText { get; set; }
        /// <summary>0 to 1, text with a dot as decimal separator (MediaUpload.FocusResolve).</summary>
        public string? FocusX { get; set; }
        public string? FocusY { get; set; }
    }

    public sealed record Row(int Id, string Hash, string? OriginalName, string? AltText, int Width, int Height, long Size,
        string Type, DateTime Date, bool InTrash, int Usage);

    public PagedList<Row> List { get; private set; } = null!;
    public int LibraryCount { get; private set; }
    public int UnusedCount { get; private set; }
    public int TrashCount { get; private set; }
    public bool Admin { get; private set; }
    public string? UploadClosed => pipeline.ClosedReason;

    /// <summary>Detail panel (when Select is set).</summary>
    public MediaFile? Selected { get; private set; }
    public List<MediaLibrary.Usage> Usages { get; private set; } = [];
    public bool SelectedTrashMovable { get; private set; }

    public async Task<IActionResult> OnGetAsync()
    {
        await UploadAsync();
        if (Select is not null && Selected is null) return NotFound();
        if (Selected is not null)
        {
            Version = VersionValue(Selected);
            Form = new LayoutInput
            {
                AltText = Selected.AltText,
                FocusX = MediaUpload.FocusText(Selected.FocusX),
                FocusY = MediaUpload.FocusText(Selected.FocusY),
            };
        }
        return Page();
    }

    /// <summary>Prepares a single file (the first step of the JavaScript flow); does not write to the database.</summary>
    public Task<IActionResult> OnPostPrepareAsync(IFormFile? file) => MediaUpload.PrepareAsync(pipeline, file, HttpContext.RequestAborted);

    /// <summary>Saves the prepared images to the library in a single database transaction.</summary>
    public async Task<IActionResult> OnPostUploadAsync()
    {
        var (ready, rejections) = await MediaUpload.BulkPrepareAsync(pipeline, Upload, HttpContext.RequestAborted);
        if (ready.Count == 0)
        {
            Error = rejections.Count > 0 ? "No image was uploaded. " + string.Join("; ", rejections) + "." : "Select a file to upload.";
            Response.StatusCode = StatusCodes.Status400BadRequest;
            await UploadAsync();
            return Page();
        }

        int? singleId = null;
        return await OperationAsync(apply: async () =>
            {
                int newValue = 0, varExisting = 0, trash = 0;
                var records = new List<MediaFile>();
                foreach (var g in ready)
                {
                    var (m, status) = await MediaLibrary.SaveAsync(Db, g);
                    records.Add(m);
                    switch (status)
                    {
                        case MediaLibrary.RecordStatus.New: newValue++; break;
                        case MediaLibrary.RecordStatus.VarExisting: varExisting++; break;
                        default: trash++; break;
                    }
                }
                if (!await SaveAsync()) return null;
                if (records.Count == 1) singleId = records[0].Id;
                return MediaUpload.Summary(newValue, varExisting, trash, rejections);
            },
            againShow: async () => { await UploadAsync(); return Page(); },
            after: () => RedirectToPage(new { select = singleId }));
    }

    /// <summary>Alt text and focus point (with the media's own version).</summary>
    public Task<IActionResult> OnPostSaveAsync(int id) => OperationAsync(apply: async () =>
        {
            var m = await Db.MediaFiles.SingleOrDefaultAsync(x => x.Id == id);
            if (m is null) { Error = "Media not found."; return null; }
            VersionAudit(m);
            if (!MediaUpload.FocusResolve(Form.FocusX, out var x) || !MediaUpload.FocusResolve(Form.FocusY, out var y))
            {
                Error = "The focus point must be between 0 and 1 (0 = left/top, 1 = right/bottom).";
                return null;
            }
            var alt = string.IsNullOrWhiteSpace(Form.AltText) ? null : Form.AltText.Trim();
            if (alt is { Length: > 512 }) { Error = "Alt text can be at most 512 characters."; return null; }
            m.AltText = alt;
            m.FocusX = x;
            m.FocusY = y;
            if (!await SaveAsync()) return null;
            return "Media saved: " + (m.OriginalName ?? m.Hash[..12]) + ".";
        },
        againShow: async () => { Select = id; await UploadAsync(); return Page(); },
        after: () => RedirectToPage(new RouteValueDictionary(Rota(id).ToDictionary(x => x.Key, x => (object?)x.Value))));

    /// <summary>Moves an unused media item to the trash (Admin only).</summary>
    public async Task<IActionResult> OnPostTrashMoveAsync(int id)
    {
        if (!await AdminIsAsync()) return Forbid();
        return await OperationAsync(apply: async () =>
            {
                var m = await Db.MediaFiles.SingleOrDefaultAsync(x => x.Id == id);
                if (m is null) { Error = "Media not found."; return null; }
                if (!await TrashMovableAsync(id)) { Error = TrashImmovableMessage; return null; }
                if (await MediaLibrary.TrashMoveAsync(Db, pipeline, m) is { } error) { Error = error; return null; }
                return "Moved to the trash: " + (m.OriginalName ?? m.Hash[..12]) + ". The files are no longer served on the site; they can be restored from the In trash list.";
            },
            againShow: async () => { Select = id; await UploadAsync(); return Page(); },
            after: () => RedirectToPage(new { select = (int?)null, status = UnusedFilter }));
    }

    /// <summary>Moves all unused items to the trash (Admin only, confirmed).</summary>
    public async Task<IActionResult> OnPostAllTrashMoveAsync()
    {
        if (!await AdminIsAsync()) return Forbid();
        return await OperationAsync(apply: async () =>
            {
                if (!ConfirmationGiven()) { Error = "Confirmation was not given; nothing was moved."; return null; }
                var list = await MediaLibrary.UnusedQuery(Db, MediaLibrary.Threshold(clock)).OrderBy(x => x.Id).ToListAsync();
                if (list.Count == 0) { Error = "There is no media to move to the trash."; return null; }
                var moved = new List<MediaFile>();
                foreach (var m in list)
                {
                    if (await MediaLibrary.TrashMoveAsync(Db, pipeline, m) is { } error)
                    {
                        // The ones already moved are put back; the database transaction is rolled back too (nothing changes).
                        foreach (var t in moved) pipeline.BackFetch(t.Hash, MediaPath.MimeTypeResolve(t.Type)!.Value);
                        Error = error;
                        return null;
                    }
                    moved.Add(m);
                }
                return $"{moved.Count} media items moved to the trash. The files are no longer served on the site; they can be restored from the In trash list.";
            },
            againShow: async () => { await UploadAsync(); return Page(); },
            after: () => RedirectToPage(new { status = TrashFilter }));
    }

    /// <summary>Restores the media from the trash to the library and puts its files back in place (Admin only).</summary>
    public async Task<IActionResult> OnPostBackFetchAsync(int id)
    {
        if (!await AdminIsAsync()) return Forbid();
        return await OperationAsync(apply: async () =>
            {
                var m = await Db.MediaFiles.SingleOrDefaultAsync(x => x.Id == id);
                if (m is null) { Error = "Media not found."; return null; }
                if (!m.Unused) { Error = "This media is not in the trash."; return null; }
                if (await MediaLibrary.BackFetchAsync(Db, pipeline, m) is { } error) { Error = error; return null; }
                return "Restored: " + (m.OriginalName ?? m.Hash[..12]) + ".";
            },
            againShow: async () => { Select = id; await UploadAsync(); return Page(); },
            after: () => RedirectToPage(new { select = id, status = (string?)null }));
    }

    /// <summary>List state kept by forms and redirects: filter, search, page (and the selected media if given).</summary>
    public Dictionary<string, string> Rota(int? select = null)
    {
        var d = new Dictionary<string, string>();
        if (!string.IsNullOrEmpty(Status)) d["status"] = Status;
        if (!string.IsNullOrWhiteSpace(Search)) d["search"] = Search.Trim();
        if (SitePage > 1) d["page"] = SitePage.ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (select is int s) d["select"] = s.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return d;
    }

    /// <summary>Address of this page: list state (filter, search, page) preserved, only the selected media changes.</summary>
    public string SelectionAddress(int? select)
    {
        var q = new Microsoft.AspNetCore.Http.Extensions.QueryBuilder(Rota(select));
        return Request.PathBase + Request.Path + q.ToQueryString();
    }

    const string TrashImmovableMessage =
        "This media cannot be moved to the trash: it is used somewhere or was uploaded less than 30 days ago.";

    async Task<bool> AdminIsAsync() => (await permission.AuthorizeAsync(User, PanelPermission.Admin)).Succeeded;

    Task<bool> TrashMovableAsync(int id) => MediaLibrary.UnusedQuery(Db, MediaLibrary.Threshold(clock)).AnyAsync(x => x.Id == id);

    /// <summary>If the same file is uploaded in two requests at once, the second hits the unique hash rule: a clear message.</summary>
    async Task<bool> SaveAsync()
    {
        try
        {
            await Db.SaveChangesAsync();
            return true;
        }
        catch (DbUpdateException ex) when (ex is not DbUpdateConcurrencyException)
        {
            Error = "The same file is currently being saved by another upload; refresh the page and try again.";
            return false;
        }
    }

    async Task UploadAsync()
    {
        Admin = await AdminIsAsync();
        var threshold = MediaLibrary.Threshold(clock);
        var unused = MediaLibrary.UnusedQuery(Db, threshold).AsNoTracking();

        LibraryCount = await Db.MediaFiles.CountAsync(x => !x.Unused);
        UnusedCount = await unused.CountAsync();
        TrashCount = await Db.MediaFiles.CountAsync(x => x.Unused);

        var q = Status switch
        {
            UnusedFilter => unused,
            TrashFilter => Db.MediaFiles.AsNoTracking().Where(x => x.Unused),
            _ => Db.MediaFiles.AsNoTracking().Where(x => !x.Unused),
        };
        q = SearchApply(q, Search);
        var sorted = q.OrderByDescending(x => x.CreationDate).ThenByDescending(x => x.Id)
            .Select(m => new Row(m.Id, m.Hash, m.OriginalName, m.AltText, m.Width, m.Height, m.Size, m.Type, m.CreationDate,
                m.Unused,
                Db.Images.Count(g => g.MediaId == m.Id) + Db.Categories.Count(k => k.CoverMediaId == m.Id) + Db.Colors.Count(r => r.MediaId == m.Id)
                + Db.Pages.Count(s => (s.CoverImage != null && s.CoverImage.Contains(m.Hash)) || (s.ShareImage != null && s.ShareImage.Contains(m.Hash)))));
        List = await PagedList<Row>.CreateAsync(sorted, SitePage, PageSize);

        if (Select is int select)
        {
            Selected = await Db.MediaFiles.AsNoTracking().SingleOrDefaultAsync(x => x.Id == select);
            if (Selected is not null)
            {
                Usages = await MediaLibrary.UsagesAsync(Db, select);
                SelectedTrashMovable = await unused.AnyAsync(x => x.Id == select);
            }
        }
    }

    /// <summary>
    /// Searches name and alt text (LIKE; case sensitivity depends on the database collation). 6+ hex characters are also searched as the start of
    /// the file hash, and "#12" as a media number.
    /// </summary>
    internal static IQueryable<MediaFile> SearchApply(IQueryable<MediaFile> q, string? search)
    {
        if (string.IsNullOrWhiteSpace(search)) return q;
        var t = search.Trim();
        if (t.Length > 100) t = t[..100];
        if (t.StartsWith('#') && int.TryParse(t[1..], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var no))
            return q.Where(x => x.Id == no);
        var pattern = "%" + t.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("%", "\\%", StringComparison.Ordinal)
            .Replace("_", "\\_", StringComparison.Ordinal) + "%";
        var small = t.ToLowerInvariant();
        var hashStart = small.Length >= 6 && small.All(char.IsAsciiHexDigit) ? small : null;
        return q.Where(x => EF.Functions.Like(x.OriginalName!, pattern, "\\") || EF.Functions.Like(x.AltText!, pattern, "\\")
                            || (hashStart != null && x.Hash.StartsWith(hashStart)));
    }
}
