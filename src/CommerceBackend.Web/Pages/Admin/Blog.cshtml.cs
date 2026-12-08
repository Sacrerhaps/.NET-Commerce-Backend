using System.Globalization;
using System.Text.Json.Nodes;
using CommerceBackend.Web.Infrastructure.Content;
using CommerceBackend.Web.Infrastructure.Panel;
using CommerceBackend.Web.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using PageEntity = CommerceBackend.Web.Data.SitePage;

namespace CommerceBackend.Web.Pages.Admin;

/// <summary>A row of the blog list. Last change: the newer of the draft and the published version.</summary>
public sealed record BlogRow(int Id, string Title, string? Slug, string? Author, DateTime? PublicationDate, bool Active, bool Published,
    bool DraftVar, DateTime? DraftDate, string? DraftPerformer, DateTime? PublicationVersionDate, string? PublicationPerformer, DateTime UpdateDate)
{
    bool DraftNew => DraftDate is { } t && (PublicationVersionDate is not { } y || t >= y);
    public DateTime? LastChange => DraftNew ? DraftDate : PublicationVersionDate;
    public string? LastPerformer => DraftNew ? DraftPerformer : PublicationPerformer;
    /// <summary>Hidden "Version" field of the status form (version of the page row).</summary>
    public long Version => UpdateDate.Ticks;
}

/// <summary>"New post" form.</summary>
public sealed class NewPostInput
{
    public string? Title { get; set; }
    public string? Slug { get; set; }
}

/// <summary>
/// Blog screen: post list (status filters, search, pagination), "New post" and deactivation. A blog post is a page
/// (PageType.Blog): its content is written as a draft in the page editor (/admin/page/{id}), previewed and published; the publication
/// date, summary, cover and author are on the Post details card of the editor. A new post always opens as a draft (nothing changes on the site).
/// Posts are not deleted, they are deactivated.
/// </summary>
[Guide("blog")]
public sealed class BlogModel(CommerceDb db, TimeProvider clock) : PanelPageModel(db)
{
    [BindProperty(SupportsGet = true, Name = "status")] public string? Status { get; set; }
    [BindProperty(SupportsGet = true, Name = "q")] public string? Search { get; set; }
    // Query only: Razor Pages also has a "page" route value (the page path), which must not be bound here.
    [BindProperty(SupportsGet = true), FromQuery(Name = "page")] public int SitePage { get; set; } = 1;

    [BindProperty] public NewPostInput New { get; set; } = new();

    public PagedList<BlogRow> List { get; private set; } = null!;
    /// <summary>Counts for the status chips (search applied, status filter not applied): all, published, scheduled, draft, change, inactive.</summary>
    public IReadOnlyDictionary<string, int> Numbers { get; private set; } = new Dictionary<string, int>();
    /// <summary>Whether any blog post exists (independent of search and filters); decides the empty screen text.</summary>
    public bool PostVar { get; private set; }
    public DateTime Now { get; private set; }

    public async Task<IActionResult> OnGetAsync()
    {
        await UploadAsync();
        return Page();
    }

    public async Task<IActionResult> OnPostNewAsync()
    {
        int? newId = null;
        return await OperationAsync(async () =>
            {
                newId = null;
                var title = New.Title?.Trim() ?? "";
                if (title.Length == 0) { Error = "The post title cannot be empty."; return null; }
                if (title.Length > CommerceDb.ShortText) { Error = $"The post title can have at most {CommerceDb.ShortText} characters."; return null; }
                var slug = string.IsNullOrWhiteSpace(New.Slug) ? Oner(title) : New.Slug.Trim();
                if (BlogRules.SlugError(slug) is { } slugError) { Error = slugError; return null; }
                if (await Db.Pages.AnyAsync(x => x.Key == slug || x.Slug == slug))
                {
                    Error = $"The address \"{slug}\" is already used by another post or page. Choose a different address.";
                    return null;
                }
                if (await PageRedirect.OpenAsync(Db, BlogRules.Path(slug)) is { } directionError) { Error = directionError; return null; }

                // The page and its version point at each other: save the page first, then the version, then the draft pointer (in the same operation).
                var page = new PageEntity { Key = slug, Type = PageType.Blog, Slug = slug, Title = title, Active = true };
                Db.Pages.Add(page);
                await Db.SaveChangesAsync();
                var version = new PageVersion
                {
                    PageId = page.Id,
                    SectionsJson = SectionSchema.Write(new JsonArray(SectionForm.Default(SectionTypes.TextType, SectionForm.NewIdentity()))),
                    SchemaVersion = SectionSchema.FormatVersion,
                    Not = "New blog post",
                };
                Db.PageVersions.Add(version);
                await Db.SaveChangesAsync();
                page.DraftVersionId = version.Id;
                await Db.SaveChangesAsync();
                newId = page.Id;
                return "The post was created as a draft. Write the content, fill in the Post details card, then publish.";
            },
            againShow: async () => { await UploadAsync(); return Page(); },
            after: () => Redirect("/admin/page/" + (newId ?? 0).ToString(CultureInfo.InvariantCulture)));
    }

    /// <summary>Deactivates or reactivates a post. When a published post is reactivated, the panel redirect on its address is closed.</summary>
    public async Task<IActionResult> OnPostStatusAsync(int pageId, bool active)
    {
        var previous = await Db.Pages.AsNoTracking().Where(x => x.Id == pageId && x.Type == PageType.Blog).Select(x => x.Title).SingleOrDefaultAsync();
        if (previous is null) return NotFound();
        return await OperationAsync(async () =>
            {
                var page = await Db.Pages.SingleAsync(x => x.Id == pageId);
                VersionAudit(page);
                if (page.Active == active) return "The post is already in this state.";
                // Redirects run before pages: when a post becomes visible, the panel redirect on its address is closed.
                if (active && page.PublishedVersionId is not null && page.Slug is { } slug
                    && await PageRedirect.PublishOpenAsync(Db, BlogRules.Path(slug)) is { } directionError)
                {
                    Error = directionError;
                    return null;
                }
                page.Active = active;
                await Db.SaveChangesAsync();
                return active ? "The post was reactivated." : "The post was deactivated: it now returns 404 on the site. It is not deleted and can be reactivated at any time.";
            },
            againShow: async () => { await UploadAsync(); return Page(); });
    }

    /// <summary>Suggested address from a title: at most 64 characters, cut at the last dash rather than in the middle of a word.</summary>
    static string Oner(string title)
    {
        var s = PageAddresses.SlugOner(title);
        if (s.Length <= PageAddresses.MaxSlugLength) return s;
        s = s[..PageAddresses.MaxSlugLength];
        var dash = s.LastIndexOf('-');
        return (dash > 0 ? s[..dash] : s).Trim('-');
    }

    async Task UploadAsync()
    {
        Now = clock.GetUtcNow().UtcDateTime;
        var now = Now;
        var q = Db.Pages.AsNoTracking().Where(x => x.Type == PageType.Blog);
        PostVar = await q.AnyAsync();
        if (!string.IsNullOrWhiteSpace(Search))
        {
            var pattern = "%" + Search.Trim().Replace("%", "", StringComparison.Ordinal).Replace("_", "", StringComparison.Ordinal) + "%";
            q = q.Where(x => EF.Functions.Like(x.Title, pattern) || (x.Slug != null && EF.Functions.Like(x.Slug, pattern)));
        }

        Numbers = new Dictionary<string, int>
        {
            ["all"] = await q.CountAsync(),
            ["published"] = await q.CountAsync(x => x.Active && x.PublishedVersionId != null && x.PublicationDate <= now),
            ["scheduled"] = await q.CountAsync(x => x.Active && x.PublishedVersionId != null && x.PublicationDate > now),
            ["draft"] = await q.CountAsync(x => x.PublishedVersionId == null),
            ["change"] = await q.CountAsync(x => x.PublishedVersionId != null && x.DraftVersionId != null),
            ["inactive"] = await q.CountAsync(x => !x.Active),
        };

        q = Status switch
        {
            "published" => q.Where(x => x.Active && x.PublishedVersionId != null && x.PublicationDate <= now),
            "scheduled" => q.Where(x => x.Active && x.PublishedVersionId != null && x.PublicationDate > now),
            "draft" => q.Where(x => x.PublishedVersionId == null),
            "change" => q.Where(x => x.PublishedVersionId != null && x.DraftVersionId != null),
            "inactive" => q.Where(x => !x.Active),
            _ => q,
        };

        // Unpublished posts (no date) first, then by publication date, newest first.
        var sorted = q.OrderByDescending(x => x.PublicationDate == null).ThenByDescending(x => x.PublicationDate).ThenByDescending(x => x.Id)
            .Select(x => new BlogRow(x.Id, x.Title, x.Slug, x.Author, x.PublicationDate, x.Active, x.PublishedVersionId != null, x.DraftVersionId != null,
                x.DraftVersion != null ? (DateTime?)x.DraftVersion.Date : null, x.DraftVersion != null ? x.DraftVersion.Performer : null,
                x.PublishedVersion != null ? (DateTime?)x.PublishedVersion.Date : null, x.PublishedVersion != null ? x.PublishedVersion.Performer : null,
                x.UpdateDate));
        List = await PagedList<BlogRow>.CreateAsync(sorted, SitePage);
    }
}
