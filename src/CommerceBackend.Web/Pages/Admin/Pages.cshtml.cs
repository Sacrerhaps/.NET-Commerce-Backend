using System.Globalization;
using System.Text.Json.Nodes;
using CommerceBackend.Web.Infrastructure.Content;
using CommerceBackend.Web.Infrastructure.Panel;
using CommerceBackend.Web.Shared;
using CommerceBackend.Web.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using PageEntity = CommerceBackend.Web.Data.SitePage;

namespace CommerceBackend.Web.Pages.Admin;

/// <summary>A row of the page list.</summary>
public sealed record PageRow(int Id, string Title, PageType Type, string? Address, bool Active, bool Published, bool DraftVar,
    DateTime? LastChange, string? LastPerformer, int Usage, long Version, string? TemplateUsage = null);

/// <summary>"New page" form.</summary>
public sealed class NewPageInput
{
    /// <summary>free | shared</summary>
    public string Type { get; set; } = "free";
    public string? Title { get; set; }
    public string? Slug { get; set; }
    /// <summary>empty | info | campaign | copy</summary>
    public string Template { get; set; } = "empty";
    public int? SourcePageId { get; set; }
    /// <summary>Type of the single section of a shared section page.</summary>
    public string? SharedType { get; set; }
}

/// <summary>
/// Page list and "New page": home, fixed pages (route in code, content in the panel), free pages and shared sections. A new page
/// is created from an empty, info or campaign template or by copying another page, and is only ever written as a DRAFT (no published
/// page changes). Pages are not deleted, they are deactivated. Blog posts are not in this list (see the Blog screen), but the
/// shared section usage count does include blog posts.
/// </summary>
[Guide("pages")]
public sealed class PagesModel(CommerceDb db, IWebHostEnvironment environment) : PanelPageModel(db)
{
    public static readonly IReadOnlyList<(string Key, string Label)> Templates =
    [
        ("empty", "Empty page (page intro only)"),
        ("info", "Info page (intro and text)"),
        ("campaign", "Campaign page (intro, image and text, features, call to action)"),
        ("copy", "Copy of another page"),
    ];

    [BindProperty(SupportsGet = true, Name = "type")] public string? TypeFilter { get; set; }

    [BindProperty] public NewPageInput New { get; set; } = new();

    public IReadOnlyList<PageRow> Rows { get; private set; } = [];
    public IReadOnlyList<(int Id, string Title)> CopySources { get; private set; } = [];
    public IReadOnlyList<SectionType> SharedTypes { get; } = SectionSchema.Site.Types.Where(t => t.AllowedPages.Contains(PageType.Shared)).ToList();
    public IReadOnlyDictionary<string, int> Numbers { get; private set; } = new Dictionary<string, int>();

    public async Task<IActionResult> OnGetAsync()
    {
        await UploadAsync();
        return Page();
    }

    /// <summary>Deactivates or reactivates a page. The home page cannot be deactivated, and neither can a shared section that is in use.</summary>
    public async Task<IActionResult> OnPostStatusAsync(int pageId, bool active)
    {
        var previous = await Db.Pages.AsNoTracking().Where(x => x.Id == pageId).Select(x => x.Title).SingleOrDefaultAsync();
        if (previous is null) return NotFound();
        return await OperationAsync(async () =>
            {
                var page = await Db.Pages.SingleAsync(x => x.Id == pageId);
                VersionAudit(page);
                if (page.Active == active) return "The page is already in this state.";
                if (!active)
                {
                    if (page.Type == PageType.Home) { Error = "The home page cannot be deactivated."; return null; }
                    if (page.Type == PageType.Shared)
                    {
                        var n = (await UsagesAsync()).GetValueOrDefault(page.Key);
                        var template = PageKeys.TemplateUsage(page.Key);
                        if (UsageText(n, template) is { } usage)
                        {
                            Error = $"This shared section is {usage}, so it cannot be deactivated." +
                                   (n > 0 ? " Remove it from those pages first." : "") +
                                   (template is not null ? " The template usage cannot be removed from a page; to stop it showing on the site, hide the sections of this page." : "");
                            return null;
                        }
                    }
                }
                // Reactivating an inactive page that has a published version makes it visible: the redirect on its address is closed
                // (redirects run before pages; if it stayed open the page would remain behind the redirect).
                if (active && page.PublishedVersionId is not null && page.Type != PageType.Home
                    && StorefrontContent.PageAddress(page.Type, page.Key, page.Slug) is { } path
                    && await PageRedirect.PublishOpenAsync(Db, path) is { } directionError)
                {
                    Error = directionError;
                    return null;
                }
                page.Active = active;
                await Db.SaveChangesAsync();
                return active ? "The page was reactivated." : "The page was deactivated: it now returns 404 on the site. It is not deleted and can be reactivated at any time.";
            },
            againShow: async () => { await UploadAsync(); return Page(); });
    }

    public async Task<IActionResult> OnPostNewAsync()
    {
        int? newId = null;
        var result = await OperationAsync(async () =>
            {
                newId = null;
                var title = New.Title?.Trim() ?? "";
                if (title.Length == 0) { Error = "The page name cannot be empty."; return null; }
                if (title.Length > CommerceDb.ShortText) { Error = $"The page name can have at most {CommerceDb.ShortText} characters."; return null; }
                var isShared = New.Type == "shared";
                var slug = (string.IsNullOrWhiteSpace(New.Slug) ? PageAddresses.SlugOner(title) : New.Slug).Trim();

                // A shared section has no address: the slug is only a code (key). The free page address rules apply to free pages.
                if (!isShared && PageAddresses.SlugError(slug, PageAddresses.StaticNames(environment)) is { } slugError) { Error = slugError; return null; }
                if (isShared && (slug.Length == 0 || slug.Length > PageAddresses.MaxSlugLength)) { Error = "Enter a valid name for the shared section."; return null; }
                if (await Db.Pages.AnyAsync(x => x.Key == slug || x.Slug == slug)) { Error = $"The name \"{slug}\" is already used by another page or blog post. Choose a different name."; return null; }
                if (!isShared && await PageRedirect.OpenAsync(Db, PageRedirect.Path(slug)) is { } directionError) { Error = directionError; return null; }

                var type = isShared ? PageType.Shared : PageType.Free;
                JsonArray sections;
                string templateName;
                if (isShared)
                {
                    var bt = SectionSchema.Site.Find(New.SharedType);
                    if (bt is null || !bt.AllowedPages.Contains(PageType.Shared)) { Error = "Choose the type of the shared section."; return null; }
                    sections = [SectionForm.Default(bt, "shared")];
                    templateName = bt.Label;
                }
                else if (New.Template == "copy")
                {
                    var source = await Db.Pages.AsNoTracking().Include(x => x.DraftVersion).Include(x => x.PublishedVersion)
                        .SingleOrDefaultAsync(x => x.Id == New.SourcePageId && x.Type != PageType.Shared && x.Type != PageType.Blog);
                    if (source is null) { Error = "Choose the page to copy."; return null; }
                    var json = (source.DraftVersion ?? source.PublishedVersion)?.SectionsJson;
                    sections = SectionForm.Upload(json);
                    // A section that is not allowed on the target page type (for example one for shared section pages) is skipped in the copy.
                    foreach (var b in sections.OfType<JsonObject>().ToList())
                        if (SectionSchema.Site.Find(SectionSchema.Text(b["type"])) is { } t && !t.AllowedPages.Contains(type)) sections.Remove(b);
                    templateName = $"copied from the page {source.Title}";
                }
                else
                {
                    string[] types = New.Template switch
                    {
                        "info" => [SectionTypes.PageEntry, SectionTypes.Text],
                        "campaign" => [SectionTypes.PageEntry, SectionTypes.ImageText, SectionTypes.Features, SectionTypes.Cta],
                        _ => [SectionTypes.PageEntry],
                    };
                    sections = new JsonArray(types.Select(a => (JsonNode?)SectionForm.Default(SectionSchema.Site.Find(a)!, SectionForm.NewIdentity())).ToArray());
                    templateName = Templates.FirstOrDefault(s => s.Key == New.Template).Label ?? "Empty page";
                }

                // The page and its version point at each other: save the page first, then the version, then the draft pointer (in the same operation).
                var page = new PageEntity { Key = slug, Type = type, Slug = isShared ? null : slug, Title = title, Active = true };
                Db.Pages.Add(page);
                await Db.SaveChangesAsync();
                var version = new PageVersion
                {
                    PageId = page.Id, SectionsJson = SectionSchema.Write(sections), SchemaVersion = SectionSchema.FormatVersion, Not = "New page: " + templateName,
                };
                Db.PageVersions.Add(version);
                await Db.SaveChangesAsync();
                page.DraftVersionId = version.Id;
                await Db.SaveChangesAsync();
                newId = page.Id;
                return "The page was created as a draft. It becomes visible on the site once you fill in the content and publish it.";
            },
            againShow: async () => { await UploadAsync(); return Page(); },
            after: () => Redirect("/admin/page/" + (newId ?? 0).ToString(CultureInfo.InvariantCulture)));
        return result;
    }

    /// <summary>
    /// Usage sentence of a shared section (for example "used by 2 pages and the product page template"); null when it is not used
    /// anywhere. n: number of pages that embed it with a "shared" section; template: description of the templates that call it from code.
    /// </summary>
    public static string? UsageText(int n, string? template)
    {
        var places = new List<string>(2);
        if (n > 0) places.Add($"{n} page(s)");
        if (template is not null) places.Add(template);
        return places.Count == 0 ? null : "used by " + string.Join(" and ", places);
    }

    async Task<Dictionary<string, int>> UsagesAsync()
    {
        var usage = new Dictionary<string, HashSet<int>>(StringComparer.Ordinal);
        var pages = await Db.Pages.AsNoTracking().Include(x => x.PublishedVersion).Include(x => x.DraftVersion).ToListAsync();
        foreach (var s in pages)
            foreach (var json in new[] { s.PublishedVersion?.SectionsJson, s.DraftVersion?.SectionsJson })
                foreach (var b in SectionForm.Upload(json).OfType<JsonObject>())
                    if (SectionSchema.Text(b["type"]) == SectionTypes.Shared && SectionSchema.Text((b["fields"] as JsonObject)?["page"]) is { Length: > 0 } a)
                    {
                        if (!usage.TryGetValue(a, out var setValue)) usage[a] = setValue = [];
                        setValue.Add(s.Id);
                    }
        return usage.ToDictionary(x => x.Key, x => x.Value.Count, StringComparer.Ordinal);
    }

    async Task UploadAsync()
    {
        var usage = await UsagesAsync();
        var records = await Db.Pages.AsNoTracking().Where(x => x.Type != PageType.Blog).Include(x => x.PublishedVersion).Include(x => x.DraftVersion).ToListAsync();
        var rows = records.Select(s =>
        {
            var last = new[] { s.DraftVersion, s.PublishedVersion }.Where(x => x is not null).OrderByDescending(x => x!.Date).FirstOrDefault();
            return new PageRow(s.Id, s.Title, s.Type,
                StorefrontContent.PageAddress(new StorefrontPage(s.Id, s.Key, s.Type, s.Slug, s.Title, null, null, null, [])),
                s.Active, s.PublishedVersionId is not null,
                s.DraftVersionId is not null && (s.PublishedVersion is null || s.DraftVersion!.SectionsJson != s.PublishedVersion.SectionsJson),
                last?.Date, last?.Performer, usage.GetValueOrDefault(s.Key), VersionValue(s),
                s.Type == PageType.Shared ? PageKeys.TemplateUsage(s.Key) : null);
        }).ToList();

        Numbers = new Dictionary<string, int>
        {
            ["all"] = rows.Count,
            ["fixed"] = rows.Count(x => x.Type is PageType.Home or PageType.Fixed),
            ["free"] = rows.Count(x => x.Type == PageType.Free),
            ["shared"] = rows.Count(x => x.Type == PageType.Shared),
            ["draft"] = rows.Count(x => x.DraftVar || !x.Published),
        };
        IEnumerable<PageRow> list = rows;
        list = TypeFilter switch
        {
            "fixed" => list.Where(x => x.Type is PageType.Home or PageType.Fixed),
            "free" => list.Where(x => x.Type == PageType.Free),
            "shared" => list.Where(x => x.Type == PageType.Shared),
            "draft" => list.Where(x => x.DraftVar || !x.Published),
            _ => list,
        };
        var tr = CultureInfo.GetCultureInfo("tr-TR");
        Rows = list.OrderBy(x => x.Type == PageType.Home ? 0 : x.Type == PageType.Fixed ? 1 : x.Type == PageType.Free ? 2 : 3)
            .ThenBy(x => x.Title, StringComparer.Create(tr, true)).ToList();
        CopySources = records.Where(x => x.Type != PageType.Shared).OrderBy(x => x.Title, StringComparer.Create(tr, true))
            .Select(x => (x.Id, x.Title)).ToList();
    }
}
