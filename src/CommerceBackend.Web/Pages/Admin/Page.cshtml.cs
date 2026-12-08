using System.Globalization;
using System.Text.Json.Nodes;
using CommerceBackend.Web.Infrastructure;
using CommerceBackend.Web.Infrastructure.Content;
using CommerceBackend.Web.Infrastructure.Panel;
using CommerceBackend.Web.Shared;
using CommerceBackend.Web.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using PageEntity = CommerceBackend.Web.Data.SitePage;

namespace CommerceBackend.Web.Pages.Admin;

/// <summary>A row of the version list (Versions card).</summary>
public sealed record VersionRow(int Id, DateTime Date, string Performer, string? Not, int SectionCount, bool Published, bool Draft);

public sealed record CategoryOption(int Id, string Name, bool Active);

public sealed record SharedOption(string Key, string Title);

/// <summary>
/// Page details form (title, address, search engine texts, share image, active flag; for blog posts also summary, cover image,
/// author and publication date): independent of the sections and applied immediately.
/// </summary>
public sealed class PageFeatures
{
    public string? Title { get; set; }
    public string? Slug { get; set; }
    public string? MetaTitle { get; set; }
    public string? MetaDescription { get; set; }
    public string? ShareImage { get; set; }
    public bool Active { get; set; }
    public string? Summary { get; set; }
    public string? CoverImage { get; set; }
    public string? Author { get; set; }
    /// <summary>datetime-local value, Turkey time (BlogRules.DateInput / DateRead).</summary>
    public string? PublicationDate { get; set; }
}

/// <summary>Data shared by the section forms when rendering: option lists, errors, row codes.</summary>
public sealed class SectionContext
{
    public IReadOnlyList<CategoryOption> Categories { get; init; } = [];
    public IReadOnlyList<SharedOption> SharedPages { get; init; } = [];
    public IReadOnlyDictionary<int, string> ProductNames { get; init; } = new Dictionary<int, string>();
    public IReadOnlyList<SectionIssue> Issues { get; init; } = [];
    public IReadOnlyDictionary<JsonObject, string> RowCodes { get; init; } = new Dictionary<JsonObject, string>();

    public IEnumerable<string> Errors(string sectionId, string? errorPath) =>
        Issues.Where(s => s.SectionId == sectionId && s.Field == errorPath).Select(s => s.Message);

    /// <summary>Form code of a row: the submitted code when the form is shown again after an error, otherwise the saved order ("r{i}").</summary>
    public string RowCode(JsonObject row, int order) => RowCodes.GetValueOrDefault(row) ?? "r" + order.ToString(CultureInfo.InvariantCulture);
}

/// <summary>
/// Page editor: the section list on the left (drag, arrow buttons, hide, copy, delete, live summary), the form of the selected section
/// on the right; "Save draft", "Publish"; versions and "Restore this version"; page details.
///   - Save draft adds a new PageVersion and points the draft pointer at it; the storefront is not affected.
///   - Publish moves the pointer (version rows do not change).
///   - Restore this version creates a new draft from the selected version; the published version is not touched.
///   - The form posts the whole section list; fields of a saved section that are not in the schema are preserved (SectionForm).
///   - Concurrency: the version of the page row (Version); if two people edit the same page, the second save gets a conflict screen.
///   - A blog post (PageType.Blog) is written in the same editor: publishing needs a summary and a cover, and the first publication sets
///     the publication date to now when it is empty; the Post details card carries the summary, cover, author and publication date.
///     The guide article becomes "blog-post" in that view.
/// </summary>
[Guide("page-edit")]
public sealed class SitePageModel(CommerceDb db, IWebHostEnvironment environment, TimeProvider clock, DocumentStore documents) : PanelPageModel(db)
{
    [FromRoute(Name = "id")] public int Id { get; set; }

    /// <summary>Id of the version the form was opened from (saved sections are copied from it; 0 = no version).</summary>
    [BindProperty] public int BasicVersionId { get; set; }

    /// <summary>Version note written when saving a draft.</summary>
    [BindProperty] public string? VersionNote { get; set; }

    [BindProperty] public PageFeatures Feature { get; set; } = new();

    public PageEntity? Record { get; private set; }
    public PageVersion? DraftVersion { get; private set; }
    public PageVersion? PublishedVersion { get; private set; }
    public JsonArray Sections { get; private set; } = [];
    public SectionContext Context { get; private set; } = new();
    public IReadOnlyList<VersionRow> Versions { get; private set; } = [];
    public IReadOnlyList<SectionType> AddableTypes { get; private set; } = [];
    /// <summary>Whether the draft differs from the published version (badge).</summary>
    public bool DraftDifferent { get; private set; }
    public string? StorefrontAddress { get; private set; }
    public bool Blog => Record?.Type == PageType.Blog;
    /// <summary>The blog post is published and active but its publication date is in the future (not on the site yet).</summary>
    public bool Scheduled { get; private set; }

    /// <summary>The sections the user typed, given back to the form when a save fails validation.</summary>
    SectionForm.Reading? read;
    IReadOnlyList<SectionIssue> issues = [];
    bool featureSent;

    public async Task<IActionResult> OnGetAsync()
    {
        if (!await UploadAsync()) return NotFound();
        return Page();
    }

    // --- Media and product picker (JSON) ---------------------------------------------------------------------------------------

    /// <summary>Image search in the media library (the "Choose from media" window in the editor). g: the width to write.</summary>
    public async Task<IActionResult> OnGetMediaAsync(string? q, int g = MediaPath.StorefrontWidth)
    {
        var width = MediaPath.WebpWidths.Contains(g) ? g : MediaPath.StorefrontWidth;
        var query = Db.MediaFiles.AsNoTracking().Where(x => !x.Unused);
        if (!string.IsNullOrWhiteSpace(q))
        {
            var pattern = "%" + q.Trim().Replace("%", "", StringComparison.Ordinal).Replace("_", "", StringComparison.Ordinal) + "%";
            query = query.Where(x => (x.OriginalName != null && EF.Functions.Like(x.OriginalName, pattern)) || (x.AltText != null && EF.Functions.Like(x.AltText, pattern)));
        }
        var rows = await query.OrderByDescending(x => x.Id).Take(MediaPicker.Quantity)
            .Select(x => new { x.Id, x.OriginalName, x.AltText, x.Hash, x.Width, x.Height }).ToListAsync();
        return new JsonResult(rows.Select(x => new
        {
            id = x.Id,
            name = x.OriginalName ?? x.AltText ?? ("Media " + x.Id.ToString(CultureInfo.InvariantCulture)),
            alt = x.AltText,
            small = MediaPath.Webp(x.Hash, MediaPath.SmallWidth),
            path = MediaPath.Webp(x.Hash, width),
            size = $"{x.Width} × {x.Height}",
        }));
    }

    /// <summary>Product search (the "products I pick by hand" window of the product section): name, manufacturer code or address.</summary>
    public async Task<IActionResult> OnGetProductAsync(string? q)
    {
        var query = Db.Products.AsNoTracking().Where(x => x.Active);
        if (!string.IsNullOrWhiteSpace(q))
        {
            var pattern = "%" + q.Trim().Replace("%", "", StringComparison.Ordinal).Replace("_", "", StringComparison.Ordinal) + "%";
            query = query.Where(x => EF.Functions.Like(x.Name, pattern) || (x.ManufacturerCode != null && EF.Functions.Like(x.ManufacturerCode, pattern)) || EF.Functions.Like(x.Slug, pattern));
        }
        var rows = await query.OrderBy(x => x.Name).Take(30).Select(x => new { x.Id, x.Name, x.ManufacturerCode }).ToListAsync();
        return new JsonResult(rows.Select(x => new { id = x.Id, name = x.Name, code = x.ManufacturerCode }));
    }

    // --- PDF upload (JSON) --------------------------------------------------------------------------------------------------

    /// <summary>Receives one part of a PDF (panel-document.js sends them in order). 200: the path is complete on the last part; 400: error. Does not write to the database.</summary>
    public async Task<IActionResult> OnPostDocumentAsync(string? identity, int order, long size, string? name, IFormFile? part)
    {
        if (part is null) return new JsonResult(new { error = "No file was received." }) { StatusCode = StatusCodes.Status400BadRequest };
        await using var stream = part.OpenReadStream();
        var s = await documents.PartWriteAsync(identity, order, size, name, stream, HttpContext.RequestAborted);
        return s.Red is null
            ? new JsonResult(new { path = s.Path, size = s.Path is null ? null : DocumentStore.SizeText(s.Size) })
            : new JsonResult(new { error = s.Red }) { StatusCode = StatusCodes.Status400BadRequest };
    }

    // --- Sections save and publish ---------------------------------------------------------------------------------------

    public Task<IActionResult> OnPostDraftAsync() => SectionsSaveAsync(publish: false);

    public Task<IActionResult> OnPostPublishAsync() => SectionsSaveAsync(publish: true);

    async Task<IActionResult> SectionsSaveAsync(bool publish)
    {
        if (!await Db.Pages.AnyAsync(x => x.Id == Id)) return NotFound();
        return await OperationAsync(async () =>
            {
                read = null;
                issues = [];
                var page = await Db.Pages.Include(x => x.DraftVersion).Include(x => x.PublishedVersion).SingleOrDefaultAsync(x => x.Id == Id);
                if (page is null) { Error = "Page not found."; return null; }

                // The form is read first: on a conflict the user's input also stays on screen (so they can copy it).
                var basicJson = await Db.PageVersions.AsNoTracking().Where(x => x.Id == BasicVersionId && x.PageId == Id)
                    .Select(x => x.SectionsJson).SingleOrDefaultAsync();
                read = SectionForm.Read(Request.Form, SectionForm.Upload(basicJson), SectionSchema.Site);
                VersionAudit(page);
                var result = SectionSchema.Site.Validate(read.Sections, page.Type, await PanelReferences.UploadAsync(Db));
                issues = result.Errors;
                if (!result.Valid)
                {
                    Error = result.Errors.Count == 1 ? "Not saved: fix 1 issue (see the messages in red)." : $"Not saved: fix {result.Errors.Count} issues (see the messages in red).";
                    return null;
                }
                if (publish && result.Sections.Count == 0)
                {
                    Error = "A page without sections cannot be published; add at least one section first.";
                    return null;
                }
                // A blog post shows its summary and cover in the list: it is not published without them (saving a draft is not affected).
                if (publish && page.Type == PageType.Blog && BlogRules.PublicationBlock(page) is { } block) { Error = block; return null; }

                var json = result.Json;
                var draft = page.DraftVersion;
                var published = page.PublishedVersion;
                var target = draft is not null && draft.SectionsJson == json ? draft
                          : published is not null && published.SectionsJson == json ? published
                          : null;
                if (target is null)
                {
                    var not = string.IsNullOrWhiteSpace(VersionNote) ? null : VersionNote.Trim();
                    if (not is { Length: > 500 }) { Error = "The version note can have at most 500 characters."; return null; }
                    target = new PageVersion { PageId = Id, SectionsJson = json, SchemaVersion = SectionSchema.FormatVersion, Not = not };
                    Db.PageVersions.Add(target);
                }

                string message;
                if (publish)
                {
                    if (target == published && draft is null) return "This content is already published; no change.";
                    // The first publication makes the page visible: a redirect added earlier must not take precedence over it.
                    if (published is null && page.Active && await AddressOpenAsync(page) is { } directionError) { Error = directionError; return null; }
                    page.PublishedVersion = target;
                    page.DraftVersion = null;
                    if (page.Type == PageType.Blog)
                    {
                        var now = clock.GetUtcNow().UtcDateTime;
                        page.PublicationDate ??= now;
                        message = !page.Active
                            ? "The post was published but it is inactive, so it is not visible on the site. Make it active in the post details."
                            : page.PublicationDate > now
                                ? $"The post was published; it becomes visible on the site on {BlogRules.TimeText(page.PublicationDate.Value)} (scheduled publication)."
                                : "The post was published. It is visible on the site right away.";
                    }
                    else
                    {
                        message = page.Active
                            ? "The page was published. It is visible on the site right away."
                            : "The page was published but it is inactive, so it is not visible on the site. Make it active in the page details.";
                    }
                }
                else if (target == published)
                {
                    if (draft is null) return "No change; no draft was created.";
                    page.DraftVersion = null;
                    message = "The draft was removed because it is the same as the published version.";
                }
                else if (target == draft) return "No change; the draft is already current.";
                else
                {
                    page.DraftVersion = target;
                    message = "Draft saved. It is visible on the site only after you publish.";
                }
                await Db.SaveChangesAsync();
                return message;
            },
            againShow: async () => await UploadAsync() ? Page() : NotFound());
    }

    /// <summary>"Restore this version": creates a new draft from the selected version (the published version and version rows do not change).</summary>
    public async Task<IActionResult> OnPostReturnToVersionAsync(int versionId)
    {
        if (!await Db.Pages.AnyAsync(x => x.Id == Id)) return NotFound();
        return await OperationAsync(async () =>
            {
                var page = await Db.Pages.Include(x => x.DraftVersion).Include(x => x.PublishedVersion).SingleOrDefaultAsync(x => x.Id == Id);
                if (page is null) { Error = "Page not found."; return null; }
                VersionAudit(page);
                var source = await Db.PageVersions.AsNoTracking().SingleOrDefaultAsync(x => x.Id == versionId && x.PageId == Id);
                if (source is null) { Error = "There is no such version."; return null; }
                if (page.DraftVersion is { } t && t.SectionsJson == source.SectionsJson) return "The draft already has the content of this version.";
                if (page.DraftVersion is null && page.PublishedVersion is { } y && y.SectionsJson == source.SectionsJson) return "The published version already has this content; no change.";

                var date = Clock.TurkeyClock(source.Date).ToString("d MMMM yyyy HH:mm", CultureInfo.GetCultureInfo("tr-TR"));
                var newValue = new PageVersion
                {
                    PageId = Id, SectionsJson = source.SectionsJson, SchemaVersion = source.SchemaVersion,
                    Not = $"Restored the version of {date}",
                };
                Db.PageVersions.Add(newValue);
                page.DraftVersion = newValue;
                await Db.SaveChangesAsync();
                return "The content of the selected version is now a new draft. Review it and publish; the published page did not change.";
            },
            againShow: async () => await UploadAsync() ? Page() : NotFound());
    }

    // --- Page details ----------------------------------------------------------------------------------------------------

    public async Task<IActionResult> OnPostFeatureAsync()
    {
        featureSent = true;
        if (!await Db.Pages.AnyAsync(x => x.Id == Id)) return NotFound();
        return await OperationAsync(async () =>
            {
                var page = await Db.Pages.SingleOrDefaultAsync(x => x.Id == Id);
                if (page is null) { Error = "Page not found."; return null; }
                VersionAudit(page);

                var title = Feature.Title?.Trim() ?? "";
                var name = page.Type == PageType.Blog ? "Post title" : "Page name";
                if (title.Length == 0) { Error = $"{name} cannot be empty."; return null; }
                if (title.Length > CommerceDb.ShortText) { Error = $"{name} can have at most {CommerceDb.ShortText} characters."; return null; }
                var metaTitle = Empty(Feature.MetaTitle);
                if (metaTitle is { Length: > CommerceDb.ShortText }) { Error = $"The search engine title can have at most {CommerceDb.ShortText} characters."; return null; }
                var metaDescription = Empty(Feature.MetaDescription);
                if (metaDescription is { Length: > 512 }) { Error = "The search engine description can have at most 512 characters."; return null; }
                var image = Empty(Feature.ShareImage);
                if (image is not null && (image.Length > CommerceDb.PathLength || !SectionSchema.ImagePathValid(image)))
                {
                    Error = "The share image must be an image inside the site (pick it from the media library).";
                    return null;
                }
                if (page.Type == PageType.Home && !Feature.Active) { Error = "The home page cannot be deactivated."; return null; }

                if (page.Type == PageType.Free)
                {
                    var slug = Feature.Slug?.Trim() ?? "";
                    if (PageAddresses.SlugError(slug, PageAddresses.StaticNames(environment)) is { } slugError) { Error = slugError; return null; }
                    if (slug != page.Slug)
                    {
                        if (await Db.Pages.AnyAsync(x => x.Slug == slug && x.Id != Id)) { Error = $"The address \"{slug}\" is already used by another page or blog post."; return null; }
                        if (page.Slug is { } oldSlug)
                        {
                            if (await PageRedirect.PathChangedAsync(Db, PageRedirect.Path(oldSlug), PageRedirect.Path(slug), $"Page address changed: {title}") is { } error)
                            { Error = error; return null; }
                        }
                        page.Slug = slug;
                    }
                }

                if (page.Type == PageType.Blog && !await PostInfoAsync(page, title)) return null;

                // Reactivating an inactive page that has a published version makes it visible: the redirect on its address is closed.
                if (!page.Active && Feature.Active && page.PublishedVersionId is not null && await AddressOpenAsync(page) is { } directionError2) { Error = directionError2; return null; }
                page.Title = title;
                page.MetaTitle = metaTitle;
                page.MetaDescription = metaDescription;
                page.ShareImage = image;
                page.Active = Feature.Active;
                await Db.SaveChangesAsync();
                if (page.Type == PageType.Blog)
                {
                    if (!page.Active || page.PublishedVersionId is null) return "Post details saved.";
                    // Moving the date of a published post forward takes it off the site until then; the message says so explicitly.
                    return page.PublicationDate is { } t && t > clock.GetUtcNow().UtcDateTime
                        ? $"Post details saved. The publication date is in the future: the post stays off the site until {BlogRules.TimeText(t)} (scheduled publication)."
                        : "Post details saved. It is visible on the site right away.";
                }
                return "Page details saved. It is visible on the site right away.";
            },
            againShow: async () => await UploadAsync() ? Page() : NotFound());
    }

    static string? Empty(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    /// <summary>
    /// Checks the blog post details (address, summary, cover, author, publication date) and writes them to the page. On a rule violation Error is
    /// set, false is returned and no field changes (the caller rolls the operation back). The summary, cover and publication date of a published post cannot be emptied.
    /// </summary>
    async Task<bool> PostInfoAsync(PageEntity page, string title)
    {
        var slug = Feature.Slug?.Trim() ?? "";
        if (BlogRules.SlugError(slug) is { } slugError) { Error = slugError; return false; }
        // Plain text for the list card, meta description and RSS: control and invisible format characters are removed, line breaks become \n.
        var summary = PlainText.ManyRow(Feature.Summary);
        if (summary is { Length: > BlogRules.SummaryMaxLength }) { Error = $"The summary can have at most {BlogRules.SummaryMaxLength} characters."; return false; }
        var cover = Empty(Feature.CoverImage);
        if (cover is not null && (cover.Length > CommerceDb.PathLength || !SectionSchema.ImagePathValid(cover)))
        {
            Error = "The cover image must be an image inside the site (pick it from the media library).";
            return false;
        }
        var author = PlainText.SingleRow(Feature.Author);
        if (author is { Length: > BlogRules.AuthorMaxLength }) { Error = $"The author name can have at most {BlogRules.AuthorMaxLength} characters."; return false; }
        var date = BlogRules.DateRead(Feature.PublicationDate, clock.GetUtcNow().UtcDateTime, out var dateError);
        if (dateError is not null) { Error = dateError; return false; }
        if (page.PublishedVersionId is not null)
        {
            if (summary is null) { Error = "The summary of a published post cannot be emptied."; return false; }
            if (cover is null) { Error = "The cover image of a published post cannot be emptied."; return false; }
            if (date is null) { Error = "The publication date of a published post cannot be emptied; choose a date."; return false; }
        }

        if (slug != page.Slug)
        {
            if (await Db.Pages.AnyAsync(x => x.Slug == slug && x.Id != Id)) { Error = $"The address \"{slug}\" is already used by another blog post or page."; return false; }
            if (page.Slug is { } oldSlug
                && await PageRedirect.PathChangedAsync(Db, BlogRules.Path(oldSlug), BlogRules.Path(slug), $"Blog post address changed: {title}") is { } error)
            { Error = error; return false; }
            page.Slug = slug;
        }
        page.Summary = summary;
        page.CoverImage = cover;
        page.Author = author;
        // The input has minute precision: if it shows the same minute as the saved time, the saved time is kept (so the seconds are not wiped and the version does not change for nothing).
        if (date is null || page.PublicationDate is not { } registered || BlogRules.DateInput(registered) != BlogRules.DateInput(date))
            page.PublicationDate = date;
        return true;
    }

    /// <summary>Opens up the redirect on the storefront address when a page becomes visible (the home page and shared sections have no address).</summary>
    Task<string?> AddressOpenAsync(PageEntity page) =>
        StorefrontContent.PageAddress(page.Type, page.Key, page.Slug) is { } path && page.Type != PageType.Home
            ? PageRedirect.PublishOpenAsync(Db, path)
            : Task.FromResult<string?>(null);

    // --- Upload ------------------------------------------------------------------------------------------------------------

    async Task<bool> UploadAsync()
    {
        Record = await Db.Pages.AsNoTracking().Include(x => x.DraftVersion).Include(x => x.PublishedVersion).SingleOrDefaultAsync(x => x.Id == Id);
        if (Record is null) return false;
        DraftVersion = Record.DraftVersion;
        PublishedVersion = Record.PublishedVersion;
        // On an error or conflict screen the version the form was opened from is kept, so saving without a refresh cannot overwrite someone else's change.
        if (read is null && !featureSent) Version = VersionValue(Record);
        var now = clock.GetUtcNow().UtcDateTime;
        var dateArrived = Record.Type != PageType.Blog || Record.PublicationDate <= now;
        Scheduled = Record.Type == PageType.Blog && Record.Active && Record.PublishedVersionId is not null && Record.PublicationDate > now;
        StorefrontAddress = Record.Active && Record.PublishedVersionId is not null && dateArrived
            ? StorefrontContent.PageAddress(Record.Type, Record.Key, Record.Slug)
            : null;

        // The version that opens: the draft if there is one, otherwise the published version. On an error screen the user's input and the version it was opened from are kept.
        if (read is not null)
        {
            Sections = read.Sections;
        }
        else
        {
            var basic = DraftVersion ?? PublishedVersion;
            BasicVersionId = basic?.Id ?? 0;
            Sections = SectionForm.Upload(basic?.SectionsJson);
            ModelState.Remove(nameof(BasicVersionId));
        }
        if (!featureSent)
            Feature = new PageFeatures
            {
                Title = Record.Title, Slug = Record.Slug, MetaTitle = Record.MetaTitle, MetaDescription = Record.MetaDescription,
                ShareImage = Record.ShareImage, Active = Record.Active,
                Summary = Record.Summary, CoverImage = Record.CoverImage, Author = Record.Author, PublicationDate = BlogRules.DateInput(Record.PublicationDate),
            };
        DraftDifferent = DraftVersion is not null && (PublishedVersion is null || DraftVersion.SectionsJson != PublishedVersion.SectionsJson);

        AddableTypes = SectionSchema.Site.Types.Where(t => t.AllowedPages.Contains(Record.Type)).ToList();

        var categories = await Db.Categories.AsNoTracking().OrderBy(x => x.Order).ThenBy(x => x.Name).Select(x => new CategoryOption(x.Id, x.Name, x.Active)).ToListAsync();
        var partners = await Db.Pages.AsNoTracking().Where(x => x.Type == PageType.Shared && x.Id != Id).OrderBy(x => x.Title)
            .Select(x => new SharedOption(x.Key, x.Title)).ToListAsync();
        var productIds = new HashSet<int>();
        foreach (var b in Sections.OfType<JsonObject>())
            if (b["fields"] is JsonObject take && take["products"] is JsonArray ua)
                foreach (var d in ua) if (SectionSchema.FullNumber(d) is { } uid) productIds.Add(uid);
        var productNames = productIds.Count == 0
            ? []
            : await Db.Products.AsNoTracking().Where(x => productIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, x => x.Name);
        Context = new SectionContext
        {
            Categories = categories, SharedPages = partners, ProductNames = productNames, Issues = issues,
            RowCodes = read?.RowCodes ?? new Dictionary<JsonObject, string>(),
        };

        var versions = await Db.PageVersions.AsNoTracking().Where(x => x.PageId == Id).OrderByDescending(x => x.Id).Take(40)
            .Select(x => new { x.Id, x.Date, x.Performer, x.Not, x.SectionsJson }).ToListAsync();
        Versions = versions.Select(x => new VersionRow(x.Id, x.Date, x.Performer, x.Not, SectionCount(x.SectionsJson),
            x.Id == Record.PublishedVersionId, x.Id == Record.DraftVersionId)).ToList();
        return true;
    }

    static int SectionCount(string json)
    {
        try { return SectionSchema.Parse(json).Count; }
        catch (System.Text.Json.JsonException) { return 0; }
    }
}
