using System.Collections.Frozen;
using System.Text.Json.Nodes;
using CommerceBackend.Web.Shared;
using CommerceBackend.Web.Data;
using Microsoft.EntityFrameworkCore;

namespace CommerceBackend.Web.Infrastructure.Content;

/// <summary>
/// A page on the storefront: the sections of the published version (converted to the current schema version, hidden ones included).
/// Update is the date of the published version. PublicationDate, Summary, CoverImage and Author are only filled for blog posts (list data on the page row).
/// </summary>
public sealed record StorefrontPage(int Id, string Key, PageType Type, string? Slug, string Title, string? MetaTitle,
    string? MetaDescription, string? ShareImage, IReadOnlyList<JsonObject> Sections, DateTime? Update = null,
    DateTime? PublicationDate = null, string? Summary = null, string? CoverImage = null, string? Author = null)
{
    /// <summary>
    /// Whether the page is visible to search engines: the selection in the "Page intro" section (yes when missing or hidden). When no,
    /// the page is noindex.
    /// </summary>
    public bool InIndex => !Sections.Any(b =>
        SectionSchema.Text(b["type"]) == SectionTypes.PageEntry
        && !(b["hidden"] is JsonValue g && g.TryGetValue<bool>(out var hidden) && hidden)
        && SectionSchema.Text((b["fields"] as JsonObject)?["directory"]) == "no");
}

public sealed record StorefrontMenuItem(int Id, string Label, MenuTargetType TargetType, int? TargetId, string? Url, int? Quantity,
    bool NewTab, IReadOnlyList<StorefrontMenuItem> Children);

public sealed record StorefrontMenu(MenuPosition Position, string? Title, IReadOnlyList<StorefrontMenuItem> Items);

/// <summary>
/// A menu link ready to render (target resolved; items with an inactive target are not in the list). An empty address means a title
/// without a link (MenuTargetType.Group): it opens its children and goes nowhere itself. CategorySlug, Image and ProductCount are for
/// menu cards with images: for a category target the category slug (the card draws the category icon) and product count, for a product
/// target the product cover; empty for other targets.
/// </summary>
public sealed record MenuLink(string Label, string? Address, bool NewTab, IReadOnlyList<MenuLink> Children,
    string? Image = null, int? ProductCount = null, string? CategorySlug = null)
{
    public bool Title => Address is null;
}

/// <summary>
/// Panel content on the storefront: published page versions, shared sections and menus are kept in memory.
/// Same "last known good" pattern as the catalog (LastKnownGoodCache): saving content raises ContentVersion and media focus changes raise
/// CatalogVersion, and the next request reloads; if the database cannot be read, the last good content (or an empty one) is used
/// and the site stays up. There is NO built-in default content in code: if a page is not published, its sections are not rendered.
/// Targets (category, product) are resolved from the catalog at render time: an inactive or missing target is hidden.
/// Blog posts (PageType.Blog) are also kept in publication date order; a scheduled post (publication date not reached yet) is
/// filtered out at read time and becomes visible when the date arrives, without a cache refresh.
/// </summary>
public sealed class StorefrontContent
{
    sealed record Data(
        FrozenDictionary<string, StorefrontPage> WithKey,
        FrozenDictionary<string, StorefrontPage> SlugWith,
        FrozenDictionary<int, StorefrontPage> IdentityWith,
        FrozenDictionary<MenuPosition, StorefrontMenu> Menus,
        FrozenDictionary<string, string> Focuses,
        FrozenDictionary<LegalTextType, IReadOnlyList<LegalVersion>> Legal,
        IReadOnlyList<StorefrontPage> Blog);

    static readonly Data Empty = new(
        FrozenDictionary<string, StorefrontPage>.Empty, FrozenDictionary<string, StorefrontPage>.Empty,
        FrozenDictionary<int, StorefrontPage>.Empty, FrozenDictionary<MenuPosition, StorefrontMenu>.Empty,
        FrozenDictionary<string, string>.Empty, FrozenDictionary<LegalTextType, IReadOnlyList<LegalVersion>>.Empty, []);

    readonly LastKnownGoodCache<Data> cache;
    readonly SettingReader setting;
    readonly Catalog catalog;
    readonly TimeProvider clock;

    public StorefrontContent(IDbContextFactory<CommerceDb> factory, ContentVersion contentVersion, CatalogVersion catalogVersion,
        SettingReader setting, Catalog catalog, TimeProvider clock, ILogger<StorefrontContent> log)
    {
        this.setting = setting;
        this.catalog = catalog;
        this.clock = clock;
        // Both counters only go up, so their sum is a change indicator.
        cache = new("Storefront content", () => contentVersion.Value + catalogVersion.Value, () =>
        {
            using var db = factory.CreateDbContext();
            return Read(db);
        }, Empty, clock, log);
    }

    public SettingReader Setting => setting;

    /// <summary>Whether the last read succeeded (/health "content").</summary>
    public bool Sound => cache.Sound;

    public void Refresh() => cache.Refresh();

    /// <summary>Whether the home page is published (/health "content").</summary>
    public bool HomePublished => SitePage(PageKeys.Home) is not null;

    /// <summary>The active page with a published version, by key; null when there is none.</summary>
    public StorefrontPage? SitePage(string key) => cache.Data.WithKey.GetValueOrDefault(key);

    /// <summary>
    /// Pages for listings: published fixed and free pages (except those whose "Page intro" says not to show in search engines),
    /// legal texts with an effective version and visible blog posts (with the /blog list when there are any).
    /// A legal text address is written like its canonical one (trailing slash, LegalTextInfo.Path).
    /// </summary>
    public IReadOnlyList<(string Path, DateTime? Last)> MapPages()
    {
        var blog = BlogPosts();
        var blogPaths = blog.Count == 0
            ? []
            : blog.Select(y => (Path: BlogRules.Path(y.Slug!), Last: (DateTime?)BlogRules.Update(y)))
                .Prepend((Path: BlogRules.ListPath, Last: (DateTime?)blog.Max(BlogRules.Update)));
        return cache.Data.WithKey.Values
            .Where(s => s.Type is PageType.Fixed or PageType.Free && s.InIndex)
            .Select(s => (Path: PageAddress(s)!, Last: s.Update))
            .Where(x => x.Path is not null)
            .Concat(LegalTextInfo.All.Select(b => (b.Path, Enabled: LegalEnabled(b.Type))).Where(x => x.Enabled is not null)
                .Select(x => (x.Path, Last: (DateTime?)x.Enabled!.EffectiveDate)))
            .Concat(blogPaths)
            .OrderBy(x => x.Path, StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>
    /// Visible blog posts, newest first: active, with a published version and a publication date that has arrived. The date of a
    /// scheduled post is compared at read time (no cache refresh needed).
    /// </summary>
    public IReadOnlyList<StorefrontPage> BlogPosts()
    {
        var all = cache.Data.Blog;
        if (all.Count == 0) return all;
        var now = clock.GetUtcNow().UtcDateTime;
        return all.Where(y => y.PublicationDate <= now).ToList();
    }

    /// <summary>
    /// A blog post by its slug; with scheduledIncluded, a published and active post whose publication date has not arrived yet is returned
    /// too (for the redirect shadow check). Null when missing.
    /// </summary>
    public StorefrontPage? BlogText(string slug, bool scheduledIncluded = false) =>
        cache.Data.SlugWith.GetValueOrDefault(slug) is { Type: PageType.Blog, PublicationDate: { } t } y
        && (scheduledIncluded || t <= clock.GetUtcNow().UtcDateTime)
            ? y
            : null;

    /// <summary>Focus point (object-position) of a media library image; null when the focus is centered or the image is not from the library.</summary>
    public string? ImageFocus(string? path) => path is null ? null : cache.Data.Focuses.GetValueOrDefault(path);

    /// <summary>
    /// The legal text version in effect now: the newest version whose effective date has arrived (until a future-dated version
    /// takes effect, the previous one is shown; the date is compared at read time, no cache refresh needed). Null when there is none.
    /// </summary>
    public LegalVersion? LegalEnabled(LegalTextType type)
    {
        if (!cache.Data.Legal.TryGetValue(type, out var versions)) return null;
        var now = clock.GetUtcNow().UtcDateTime;
        return versions.Where(x => x.EffectiveDate <= now).OrderByDescending(x => x.EffectiveDate).ThenByDescending(x => x.Version).FirstOrDefault();
    }

    /// <summary>
    /// The HTML of a legal text to publish: goes through HtmlCleaner and placeholders are resolved from Settings (values are HTML encoded).
    /// A placeholder with no value is written as <paramref name="emptyShow"/> (default "[not specified]"): the panel does not allow an
    /// empty placeholder at publication time, and if a setting is emptied later the text does not end up as half a sentence.
    /// </summary>
    public string LegalHtml(string? content, Func<string, string>? emptyShow = null)
    {
        var clean = HtmlCleaner.Clear(content);
        if (clean is null) return "";
        var empty = emptyShow ?? (_ => "[not specified]");
        return PlaceHolders.Resolve(clean, name => setting.PlaceHolderValue(name) is { } d ? StorefrontText.Encode(d) : empty(name)).Text ?? "";
    }

    /// <summary>Free page ("/{slug}").</summary>
    public StorefrontPage? FreePage(string slug) =>
        cache.Data.SlugWith.GetValueOrDefault(slug) is { Type: PageType.Free } s ? s : null;

    /// <summary>Sections of a page to render: hidden and unrecognized sections are skipped; the anchor goes to the first section of each type.</summary>
    public IReadOnlyList<StorefrontSection> Sections(StorefrontPage? page) =>
        page is null ? [] : Sections(page.Sections, cache.Data.Focuses);

    /// <summary>Sections of a shared section page (embedded by a template or a "shared" section); empty when not published.</summary>
    public IReadOnlyList<StorefrontSection> SharedSections(string key) =>
        SitePage(key) is { Type: PageType.Shared } s ? Sections(s) : [];

    IReadOnlyList<StorefrontSection> Sections(IEnumerable<JsonObject> sections, IReadOnlyDictionary<string, string> focuses)
    {
        var list = new List<StorefrontSection>();
        var anchors = new HashSet<string>(StringComparer.Ordinal);
        foreach (var b in sections)
        {
            if (SectionSchema.Site.Find(SectionSchema.Text(b["type"])) is not { } type) continue;
            if (b["hidden"] is JsonValue g && g.TryGetValue<bool>(out var hidden) && hidden) continue;
            var anchor = type.Anchor is { } c && anchors.Add(c) ? c : null;
            list.Add(new StorefrontSection(type, SectionSchema.Text(b["id"]) ?? "", b["fields"] as JsonObject ?? [],
                SectionSchema.Classes(type, b["view"] as JsonObject), anchor, setting, this, focuses));
        }
        return list;
    }

    /// <summary>Title and resolved links of a menu (an inactive or missing target is hidden).</summary>
    public (string? Title, IReadOnlyList<MenuLink> Links) Menu(MenuPosition position)
    {
        if (!cache.Data.Menus.TryGetValue(position, out var m)) return (null, []);
        var links = Resolve(m.Items);
        // A title without a link only makes sense in the header and mobile menus (the panel rejects it in other positions too).
        if (position is not (MenuPosition.Parent or MenuPosition.Mobile)) links = links.Where(b => !b.Title).ToList();
        return (string.IsNullOrWhiteSpace(m.Title) ? null : m.Title, links);
    }

    IReadOnlyList<MenuLink> Resolve(IReadOnlyList<StorefrontMenuItem> items, bool root = true)
    {
        var result = new List<MenuLink>();
        foreach (var o in items)
        {
            if (o.TargetType == MenuTargetType.CategoriesAutomatic)
            {
                var categories = catalog.Categories();
                foreach (var k in o.Quantity is { } n ? categories.Take(n) : categories)
                    result.Add(CategoryLink(k.Name, k, o.NewTab, []));
                continue;
            }
            if (o.TargetType == MenuTargetType.Group)
            {
                // A group exists only at the top level; it is not rendered when no visible child is left (category inactive, target deleted).
                if (!root) continue;
                var children = Resolve(o.Children, root: false);
                if (children.Count > 0) result.Add(new MenuLink(o.Label, null, false, children));
                continue;
            }
            if (Address(o) is not { } address) continue;
            var alt = Resolve(o.Children, root: false);
            result.Add(o.TargetType switch
            {
                MenuTargetType.Category when catalog.Categories().FirstOrDefault(k => "/products/" + k.Slug == address) is { Slug: not null } k =>
                    CategoryLink(o.Label, k, o.NewTab, alt),
                MenuTargetType.Product when o.TargetId is { } u && catalog.FindIdentity(u) is { } card =>
                    new MenuLink(o.Label, address, o.NewTab, alt, card.Images.FirstOrDefault()),
                _ => new MenuLink(o.Label, address, o.NewTab, alt),
            });
        }
        return result;
    }

    MenuLink CategoryLink(string label, (string Name, string Slug, int Quantity, string? Image) k, bool newTab, IReadOnlyList<MenuLink> children) =>
        new(label, "/products/" + k.Slug, newTab, children, ProductCount: k.Quantity, CategorySlug: k.Slug);

    string? Address(StorefrontMenuItem o) => TargetAddress(o.TargetType, o.TargetId, o.Url);

    /// <summary>
    /// Storefront address of a menu target; null when the target is inactive or not on the storefront (the item is hidden there and
    /// shows a warning in the panel). Category: active with products on the storefront; product: on the storefront; page: active with a
    /// published version; legal text: has an effective version. "Automatic from categories" does not resolve to a single address (null).
    /// </summary>
    public string? TargetAddress(MenuTargetType type, int? targetId, string? url) => type switch
    {
        MenuTargetType.Url => string.IsNullOrWhiteSpace(url) ? null : url,
        MenuTargetType.Category => targetId is { } k && catalog.CategorySlug(k) is { } slug ? "/products/" + slug : null,
        MenuTargetType.Product => targetId is { } u && catalog.FindIdentity(u) is { } card ? "/product/" + card.Slug : null,
        MenuTargetType.SitePage => targetId is { } s && cache.Data.IdentityWith.GetValueOrDefault(s) is { } page && IsOnsite(page) ? PageAddress(page) : null,
        MenuTargetType.LegalText => targetId is { } h && Enum.IsDefined((LegalTextType)h) && LegalEnabled((LegalTextType)h) is not null
            ? LegalTextInfo.Find((LegalTextType)h).Path
            : null,
        MenuTargetType.Blog => BlogPosts().Count > 0 ? BlogRules.ListPath : null,
        _ => null,
    };

    /// <summary>A scheduled blog post (publication date in the future) is not on the site yet; other pages are on the site once published.</summary>
    bool IsOnsite(StorefrontPage s) => s.Type != PageType.Blog || s.PublicationDate <= clock.GetUtcNow().UtcDateTime;

    /// <summary>
    /// Storefront address of a page: home "/", fixed page "/{key}" (route in code), free "/{slug}", blog post "/blog/{slug}"; none for shared
    /// pages. A fixed page whose route no longer exists in code ("removed") has no address, so a leftover fixed page in the database never
    /// puts an address that returns 404 into listings, menus or canonical addresses.
    /// </summary>
    public static string? PageAddress(StorefrontPage s) => PageAddress(s.Type, s.Key, s.Slug);

    /// <summary>The same rule without a storefront record (from the database entity); used by the panel redirect checks.</summary>
    public static string? PageAddress(PageType type, string key, string? slug) => type switch
    {
        PageType.Home => "/",
        PageType.Fixed when PageAddresses.FixedKeys.Contains(key, StringComparer.Ordinal) => "/" + key,
        PageType.Free when slug is { Length: > 0 } => "/" + slug,
        PageType.Blog when slug is { Length: > 0 } => BlogRules.Path(slug),
        _ => null,
    };

    /// <summary>
    /// Preview (staff only, /admin/preview): reads the requested version (or the draft, or the published one) outside the cache and
    /// renders it through the same section pipeline as the storefront. An inactive page is shown too.
    /// </summary>
    public async Task<(StorefrontPage SitePage, PageVersion Version, IReadOnlyList<StorefrontSection> Sections)?> PreviewAsync(
        CommerceDb db, int pageId, int? versionId, CancellationToken ct = default)
    {
        var s = await db.Pages.AsNoTracking().SingleOrDefaultAsync(x => x.Id == pageId, ct);
        if (s is null) return null;
        var target = versionId ?? s.DraftVersionId ?? s.PublishedVersionId;
        if (target is null) return null;
        var version = await db.PageVersions.AsNoTracking().SingleOrDefaultAsync(x => x.Id == target && x.PageId == pageId, ct);
        if (version is null) return null;
        var sections = Prepare(version.SectionsJson);
        var page = new StorefrontPage(s.Id, s.Key, s.Type, s.Slug, s.Title, s.MetaTitle, s.MetaDescription, s.ShareImage, sections,
            null, s.PublicationDate, s.Summary, s.CoverImage, s.Author);
        var focuses = await FocusesAsync(db, sections, ct, extraPaths: [s.CoverImage]);
        return (page, version, Sections(sections, focuses));
    }

    /// <summary>Sections from saved JSON (converted to the current schema version).</summary>
    static List<JsonObject> Prepare(string json)
    {
        var list = new List<JsonObject>();
        foreach (var d in SectionSchema.Parse(json))
        {
            if (d is not JsonObject b) continue;
            SectionSchema.Site.Convert(b);
            list.Add(b);
        }
        return list;
    }

    static Data Read(CommerceDb db)
    {
        var pages = db.Pages.AsNoTracking()
            .Where(x => x.Active && x.PublishedVersionId != null)
            .Select(x => new
            {
                x.Id, x.Key, x.Type, x.Slug, x.Title, x.MetaTitle, x.MetaDescription, x.ShareImage, Json = x.PublishedVersion!.SectionsJson,
                Date = x.PublishedVersion!.Date, x.PublicationDate, x.Summary, x.CoverImage, x.Author,
            })
            .ToList()
            .Select(x => new StorefrontPage(x.Id, x.Key, x.Type, x.Slug, x.Title, x.MetaTitle, x.MetaDescription, x.ShareImage, Prepare(x.Json), x.Date,
                x.PublicationDate, x.Summary, x.CoverImage, x.Author))
            .ToList();
        // Blog list: posts with a publication date, newest first (for the same time, the later opened first).
        var blog = pages.Where(x => x.Type == PageType.Blog && x.PublicationDate is not null && x.Slug is { Length: > 0 })
            .OrderByDescending(x => x.PublicationDate).ThenByDescending(x => x.Id).ToList();

        var menus = db.Menus.AsNoTracking().Include(x => x.Items).ToList();
        var storefrontMenus = menus.ToFrozenDictionary(m => m.Position, m =>
        {
            var active = m.Items.Where(o => o.Active).ToList();
            // At most two levels: root items and their direct children (a third level is rejected in the panel and not rendered here).
            IReadOnlyList<StorefrontMenuItem> Level(int? parent, int depth) => active
                .Where(o => o.ParentId == parent)
                .OrderBy(o => o.Order).ThenBy(o => o.Id)
                .Select(o => new StorefrontMenuItem(o.Id, o.Label, o.TargetType, o.TargetId, o.Url, o.Quantity, o.NewTab,
                    depth < 2 ? Level(o.Id, depth + 1) : []))
                .ToList();
            return new StorefrontMenu(m.Position, m.Title, Level(null, 1));
        });

        var focuses = FocusesAsync(db, pages.SelectMany(s => s.Sections), CancellationToken.None, asyncValue: false,
            extraPaths: pages.Select(s => s.CoverImage)).GetAwaiter().GetResult();

        var legal = db.LegalTexts.AsNoTracking().OrderBy(x => x.Type).ThenBy(x => x.Version).ToList()
            .GroupBy(x => x.Type)
            .ToFrozenDictionary(g => g.Key, g => (IReadOnlyList<LegalVersion>)g
                .Select(x => new LegalVersion(x.Type, x.Version, x.Title, x.Content, x.VersionNote, x.EffectiveDate, x.Performer)).ToList());

        return new Data(
            pages.ToFrozenDictionary(s => s.Key, StringComparer.Ordinal),
            pages.Where(s => s.Slug is { Length: > 0 }).ToFrozenDictionary(s => s.Slug!, StringComparer.Ordinal),
            pages.ToFrozenDictionary(s => s.Id),
            storefrontMenus,
            focuses,
            legal,
            blog);
    }

    /// <summary>
    /// Focus points (object-position) of the media library images used in sections (and in <paramref name="extraPaths"/>: blog cover).
    /// Images with a centered focus or not in the media library are left out (nothing is written to the storefront). Same rule as for product images.
    /// </summary>
    static async Task<FrozenDictionary<string, string>> FocusesAsync(CommerceDb db, IEnumerable<JsonObject> sections, CancellationToken ct,
        bool asyncValue = true, IEnumerable<string?>? extraPaths = null)
    {
        var paths = new Dictionary<string, string>(StringComparer.Ordinal); // path → hash
        void Add(string? path)
        {
            if (MediaPath.Hash(path) is { } h) paths[path!] = h;
        }
        void Tara(JsonNode? d)
        {
            switch (d)
            {
                case JsonObject o: foreach (var (_, v) in o) Tara(v); break;
                case JsonArray a: foreach (var v in a) Tara(v); break;
                case JsonValue v when v.TryGetValue<string>(out var s): Add(s); break;
            }
        }
        foreach (var b in sections) Tara(b);
        foreach (var y in extraPaths ?? []) Add(y);
        if (paths.Count == 0) return FrozenDictionary<string, string>.Empty;

        var hashes = paths.Values.Distinct().ToList();
        var query = db.MediaFiles.AsNoTracking().Where(x => hashes.Contains(x.Hash)).Select(x => new { x.Hash, x.FocusX, x.FocusY });
        var media = asyncValue ? await query.ToListAsync(ct) : query.ToList();
        var focus = media.Where(x => !MediaPath.Center(x.FocusX, x.FocusY))
            .ToDictionary(x => x.Hash, x => MediaPath.ObjectPosition(x.FocusX, x.FocusY), StringComparer.Ordinal);
        return paths.Where(y => focus.ContainsKey(y.Value)).ToFrozenDictionary(y => y.Key, y => focus[y.Value], StringComparer.Ordinal);
    }
}

/// <summary>Page keys referenced in code (SitePage.Key): the pages a template calls.</summary>
public static class PageKeys
{
    public const string Home = "home";
    /// <summary>
    /// Frequently asked questions under product pages (a shared section; shared questions and placeholders come from the panel). Questions
    /// generated from the product data are put in front of them.
    /// </summary>
    public const string ProductFaq = "product-faq";

    /// <summary>
    /// Shared sections that page templates call from code: they appear in no page section list, so the "usage count" does not count them.
    /// Deactivating them would silently empty the template, so they cannot be deactivated (edit their content or hide their sections).
    /// Value: a description of where it is used that fits the sentence "... is used in"; null if it is not a template shared section.
    /// The trust and reference banner ("reference-banner") is not here: product and category page templates do not call it, it is only
    /// embedded by the home "shared" section; the usage list shows "used on N pages" for it and it can be deactivated once removed from the home page.
    /// </summary>
    public static string? TemplateUsage(string key) => key switch
    {
        ProductFaq => "the product page template",
        _ => null,
    };
}
