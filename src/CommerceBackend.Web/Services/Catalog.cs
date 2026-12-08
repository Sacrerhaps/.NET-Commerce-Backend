using System.Globalization;
using CommerceBackend.Web.Infrastructure;
using CommerceBackend.Web.Models;
using CommerceBackend.Web.Shared;
using CommerceBackend.Web.Data;
using Microsoft.EntityFrameworkCore;

namespace CommerceBackend.Web;

/// <summary>
/// Storefront catalog. Keeps a read-only snapshot of the active products in memory so that pages do not hit the database.
/// The snapshot is rebuilt when a write affects the storefront (CatalogVersion) or after <see cref="MaxLifetime"/> at the latest
/// (for changes from another process, such as the seed console or a price list import tool).
/// If the database cannot be read, the exception does not reach the page: the last good snapshot (or an empty catalog) is used for
/// <see cref="ErrorAfterWaiting"/> and the error is logged. Layout code reads the catalog on every page, so a thrown
/// exception here would take down the whole site, including 404 and error pages.
/// This approach is enough up to a few thousand products; beyond that, list and search queries should move to the database.
/// </summary>
public sealed class Catalog(IDbContextFactory<CommerceDb> factory, CatalogVersion version, TimeProvider clock, ILogger<Catalog> log)
{
    public static readonly TimeSpan MaxLifetime = TimeSpan.FromMinutes(5);
    /// <summary>If building the snapshot fails, the current one is kept for this long (so every request does not hit the database again).</summary>
    internal static readonly TimeSpan ErrorAfterWaiting = TimeSpan.FromSeconds(30);
    static readonly CultureInfo Tr = CultureInfo.GetCultureInfo("tr-TR");

    sealed record View(
        long Version,
        DateTimeOffset End,
        bool Sound,
        IReadOnlyList<ProductCard> Products,
        IReadOnlyDictionary<string, ProductCard> SlugWith,
        IReadOnlyDictionary<string, string> OldFromslugNew,
        IReadOnlyDictionary<int, string> SearchText,
        IReadOnlyList<(string Name, string Slug, int Quantity, string? Image)> Categories,
        IReadOnlyDictionary<string, string> Focuses,
        IReadOnlyDictionary<string, CategoryMeta> CategoryMetas,
        IReadOnlyDictionary<int, ProductCard> IdentityWith,
        IReadOnlyDictionary<int, string> CategoryIds,
        IReadOnlyList<StorefrontSwatchGroup> Swatch,
        DateTime? SwatchUpdate,
        ILookup<string, int> CodeWith);

    readonly Lock lockObject = new();
    View? view;

    View Take()
    {
        var g = view;
        if (Valid(g)) return g!;

        // If another thread is already refreshing, the current snapshot is used meanwhile (so all requests do not queue
        // behind a SQL Server retry); waiting happens only when there is no snapshot yet, on first build.
        if (g is not null && !lockObject.TryEnter()) return g;
        if (g is null) lockObject.Enter();
        try
        {
            g = view;
            if (Valid(g)) return g!;
            // The version is taken BEFORE reading: a write that arrives during the read triggers another rebuild on the next access.
            var s = version.Value;
            view = g = Setup(s, g);
            return g;
        }
        finally { lockObject.Exit(); }
    }

    bool Valid(View? g) => g is not null && g.Version == version.Value && clock.GetUtcNow() < g.End;

    /// <summary>
    /// Expires the cache immediately (for example after a bulk operation in the panel); the next access rebuilds it.
    /// The snapshot is kept: if the rebuild fails, the last good one keeps being used.
    /// </summary>
    public void Refresh()
    {
        lock (lockObject)
            if (view is { } g) view = g with { End = DateTimeOffset.MinValue };
    }

    /// <summary>
    /// Whether the last build succeeded. If false, the site runs on the last good snapshot (or an empty catalog) (/health).
    /// An expired snapshot is refreshed first.
    /// </summary>
    public bool Sound => Take().Sound;

    /// <summary>The last build failed and there are no products to show: product pages should return 503 (see TransientFault).</summary>
    public bool Unreachable
    {
        get { var g = Take(); return !g.Sound && g.Products.Count == 0; }
    }

    View Setup(long s, View? previous)
    {
        try
        {
            return Read(s);
        }
        catch (Exception ex)
        {
            log.LogError(ex, "Storefront catalog could not be built; using the current snapshot ({Quantity} products), will retry after {Waiting} seconds.",
                previous?.Products.Count ?? 0, (int)ErrorAfterWaiting.TotalSeconds);
            var end = clock.GetUtcNow() + ErrorAfterWaiting;
            return previous is not null
                ? previous with { Version = s, End = end, Sound = false }
                : new View(s, end, false, [], new Dictionary<string, ProductCard>(), new Dictionary<string, string>(),
                    new Dictionary<int, string>(), [], new Dictionary<string, string>(),
                    new Dictionary<string, CategoryMeta>(), new Dictionary<int, ProductCard>(), new Dictionary<int, string>(), [], null,
                    Array.Empty<int>().ToLookup(_ => ""));
        }
    }

    View Read(long s)
    {
        using var db = factory.CreateDbContext();

        var products = db.Products.AsNoTracking()
            .Where(u => u.Active)
            .Include(u => u.Categories).ThenInclude(k => k.Category)
            .Include(u => u.Variants.Where(v => v.Active))
            .Include(u => u.Images).ThenInclude(g => g.Media)
            .AsSplitQuery()
            .ToList();

        var colors = ColorGroupsRead(db);

        var cards = new List<ProductCard>(products.Count);
        var focuses = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var u in products)
        {
            var variants = u.Variants.OrderBy(v => v.Order).ThenBy(v => v.Id).ToList();
            var categories = u.Categories.Where(k => k.Category.Active)
                .OrderByDescending(k => k.Primary).ThenBy(k => k.Category.Order).ToList();
            if (variants.Count == 0 || categories.Count == 0) continue; // a product without a price or category is not shown

            var v0 = variants[0];
            var images = u.Images.OrderBy(x => x.Order).ThenBy(x => x.Id).ToList();
            foreach (var g in images)
                if (g.Media is { } m && !MediaPath.Center(m.FocusX, m.FocusY)) focuses[g.Path] = MediaPath.ObjectPosition(m.FocusX, m.FocusY);
            cards.Add(new ProductCard
            {
                Id = u.Id,
                Slug = u.Slug,
                Name = u.Name,
                Marka = u.Marka,
                Category = categories[0].Category.Name,
                CategorySlug = categories[0].Category.Slug,
                CategorySlugs = categories.Select(k => k.Category.Slug).ToList(),
                CategoryOrders = categories.ToDictionary(k => k.Category.Slug, k => k.Order, StringComparer.Ordinal),
                Price = v0.GrossPrice,
                LowestPrice = variants.Min(v => v.GrossPrice),
                VatRate = v0.VatRate,
                Sku = v0.StockCode ?? "",
                ProductCode = u.ManufacturerCode ?? v0.StockCode ?? "",
                ManufacturerCode = u.ManufacturerCode,
                Images = images.Select(x => x.Path).ToList(),
                AltTexts = images.Select((x, i) => ImageAltText(x.AltText, x.Media?.AltText, u.Name, i + 1)).ToList(),
                ShareImage = images.FirstOrDefault()?.Media is { } cover ? MediaPath.Jpeg(cover.Hash) : null,
                SmallCover = images.FirstOrDefault()?.Media is { } small ? MediaPath.Webp(small.Hash, MediaPath.SmallWidth) : null,
                Dimensions = variants.Select(v => v.Dimension).OfType<string>().Where(o => o.Length > 0).Distinct().ToList(),
                Options = Options(variants),
                Short = u.ShortDescription ?? "",
                Description = u.Description,
                MetaTitle = u.MetaTitle,
                MetaDescription = u.MetaDescription,
                SalesType = u.SalesType,
                StockStatus = v0.StockStatus,
                DeadlineDay = v0.DeadlineDay,
                WithdrawalException = u.WithdrawalException,
                Temporary = u.Temporary,
                ColorGroups = colors.GetValueOrDefault(u.Id) ?? [],
                Update = variants.Select(v => v.UpdateDate).Append(u.UpdateDate).Max(),
            });
        }
        cards = cards.OrderByDescending(k => k.Price).ThenBy(k => k.Name, StringComparer.Create(Tr, false)).ToList();

        var slugWith = cards.ToDictionary(k => k.Slug, StringComparer.Ordinal);
        var idWith = cards.ToDictionary(k => k.Id);
        var old = db.SlugHistory.AsNoTracking().Select(x => new { x.OldSlug, x.ProductId }).ToList()
            .Where(x => idWith.ContainsKey(x.ProductId) && !slugWith.ContainsKey(x.OldSlug))
            .ToDictionary(x => x.OldSlug, x => idWith[x.ProductId].Slug, StringComparer.Ordinal);

        var categoryOrder = db.Categories.AsNoTracking().Where(k => k.Active)
            .Select(k => new
            {
                k.Id, k.Slug, k.Name, k.MetaTitle, k.MetaDescription, k.Login, k.Description,
                Cover = k.CoverMedia != null && !k.CoverMedia.Unused ? k.CoverMedia.Hash : null,
                FocusX = k.CoverMedia != null ? k.CoverMedia.FocusX : 0.5,
                FocusY = k.CoverMedia != null ? k.CoverMedia.FocusY : 0.5,
            })
            .ToList();
        // The focus point of the cover chosen in the panel becomes an object-position, like product images (Focus); used when the cover is cropped.
        foreach (var k in categoryOrder)
            if (k.Cover is { } h && !MediaPath.Center(k.FocusX, k.FocusY))
                focuses[MediaPath.Webp(h, MediaPath.SmallWidth)] = MediaPath.ObjectPosition(k.FocusX, k.FocusY);
        var categoryList = categoryOrder
            .Select(k => (k.Name, k.Slug, k.Cover, Products: CategoryInOrder(cards, k.Slug).ToList()))
            .Where(k => k.Products.Count > 0)
            .OrderByDescending(k => k.Products.Count).ThenBy(k => k.Name, StringComparer.Create(Tr, false))
            // Cover: the image chosen in the panel, else the first image of the first product that has one; null if none has an image (no placeholder).
            .Select(k => (k.Name, k.Slug, k.Products.Count, k.Cover is { } h ? MediaPath.Webp(h, MediaPath.SmallWidth) : k.Products.Select(u => u.Images.FirstOrDefault()).FirstOrDefault(g => g is not null)))
            .ToList();
        var metas = categoryOrder.ToDictionary(k => k.Slug, k => new CategoryMeta(k.MetaTitle, k.MetaDescription, k.Login, k.Description), StringComparer.Ordinal);

        // Search text: name + brand + stock code in slug form (ignores Turkish letters and accents).
        var search = cards.ToDictionary(k => k.Id, k => "-" + SlugManufacturer.Generate($"{k.Name} {k.Marka} {k.Sku}") + "-");

        // Panel content (menu items, product showcases, category banners) links products and categories by id; ones not on the storefront are skipped.
        var instorefront = categoryList.Select(k => k.Slug).ToHashSet(StringComparer.Ordinal);
        var categoryIds = categoryOrder.Where(k => instorefront.Contains(k.Slug)).ToDictionary(k => k.Id, k => k.Slug);

        var (swatch, swatchUpdate) = SwatchRead(db);

        return new View(s, clock.GetUtcNow() + MaxLifetime, true, cards, slugWith, old, search, categoryList, focuses, metas,
            idWith, categoryIds, swatch, swatchUpdate, CodeWith(cards));
    }

    /// <summary>Normalized product code (ManufacturerCodes) to the ids of products with that code; a product whose code is typed in search comes first.</summary>
    static ILookup<string, int> CodeWith(IEnumerable<ProductCard> cards) =>
        cards.Select(k => (Code: ManufacturerCodes.Normalize(k.ProductCode), k.Id)).Where(x => x.Code is not null).ToLookup(x => x.Code!, x => x.Id, StringComparer.Ordinal);

    /// <summary>Active products, by price (highest first).</summary>
    public IReadOnlyList<ProductCard> Products => Take().Products;

    public ProductCard? Find(string slug) => Take().SlugWith.GetValueOrDefault(slug);

    /// <summary>Storefront product by id (products linked from panel content); null if not on the storefront.</summary>
    public ProductCard? FindIdentity(int id) => Take().IdentityWith.GetValueOrDefault(id);

    /// <summary>Slug of a storefront category (active, with products) by id; null otherwise.</summary>
    public string? CategorySlug(int id) => Take().CategoryIds.GetValueOrDefault(id);

    /// <summary>The product's current slug for a request that arrives with an old slug (null if none).</summary>
    public string? CurrentSlug(string oldSlug) => Take().OldFromslugNew.GetValueOrDefault(oldSlug);

    /// <summary>
    /// Categories that have products, by product count (most first). Image: the category cover, else the image of the first product
    /// that has one, or null if no product has an image. Banners and menu cards then draw the category icon instead (CategorySimgeleri).
    /// </summary>
    public IEnumerable<(string Name, string Slug, int Quantity, string? Image)> Categories() => Take().Categories;

    /// <summary>Products of a category, in the in-category order (CategoryWithinSort).</summary>
    public IEnumerable<ProductCard> Category(string slug) => CategoryInOrder(Products, slug);

    /// <summary>
    /// Whether a manual order was set for the category in the panel (some storefront product has a non-zero order). The list
    /// title of the category page depends on it: without a manual order the list is by price and the title says so.
    /// </summary>
    public bool CategoryManualSorted(string slug) =>
        Products.Any(u => u.CategoryOrders.TryGetValue(slug, out var s) && s != 0);

    /// <summary>
    /// In-category order; the storefront and the panel's Categories page use the same rule. First the order set in the panel
    /// (ProductCategory.Order, smaller first), then the general storefront order for ties: price highest first, then name.
    /// If no order was set (all 0), the list is by price (highest first).
    /// </summary>
    public static IOrderedEnumerable<T> CategoryWithinSort<T>(IEnumerable<T> list, Func<T, int> order, Func<T, decimal> price,
        Func<T, string> name, Func<T, int> id) =>
        list.OrderBy(order).ThenByDescending(price).ThenBy(name, StringComparer.Create(Tr, false)).ThenBy(id);

    /// <summary>Texts written in the panel for the category page: meta title and description, intro text, guide text (null if empty).</summary>
    public CategoryMeta? CategoryMeta(string slug) => Take().CategoryMetas.GetValueOrDefault(slug);

    /// <summary>
    /// Swatch groups: only active colors of active groups, in panel swatch order; groups with no active color are omitted.
    /// A swatch change in the panel raises the catalog version and the snapshot is rebuilt on the next request.
    /// </summary>
    public IReadOnlyList<StorefrontSwatchGroup> Swatch => Take().Swatch;

    /// <summary>Time of the latest swatch change; null if there are no swatches.</summary>
    public DateTime? SwatchUpdate => Take().SwatchUpdate;

    static IEnumerable<ProductCard> CategoryInOrder(IEnumerable<ProductCard> products, string slug) =>
        CategoryWithinSort(products.Where(u => u.CategoryOrders.ContainsKey(slug)), u => u.CategoryOrders[slug], u => u.Price, u => u.Name, u => u.Id);

    /// <summary>
    /// Swatch page data: active colors of active groups, in group and color order (same sort rule as the product page).
    /// Sample image path and hex are used only after validation (ColorView); the image of a trashed media file is not shown.
    /// </summary>
    static (IReadOnlyList<StorefrontSwatchGroup> Groups, DateTime? Update) SwatchRead(CommerceDb db)
    {
        var rows = db.Colors.AsNoTracking()
            .Where(r => r.Active && r.ColorGroup.Active)
            .Select(r => new
            {
                r.Id, r.Name, r.SwatchCode, r.Code, r.ImagePath, InTrash = r.Media != null && r.Media.Unused, r.Order,
                r.ColorGroupId, GroupName = r.ColorGroup.Name, GroupOrder = r.ColorGroup.Order,
                r.UpdateDate, GroupUpdate = r.ColorGroup.UpdateDate,
            })
            .ToList();
        if (rows.Count == 0) return ([], null);
        var name = StringComparer.Create(Tr, true);
        var groups = rows.GroupBy(x => (x.ColorGroupId, x.GroupName, x.GroupOrder))
            .OrderBy(g => g.Key.GroupOrder).ThenBy(g => g.Key.GroupName, name).ThenBy(g => g.Key.ColorGroupId)
            .Select(g => new StorefrontSwatchGroup(g.Key.ColorGroupId, g.Key.GroupName, g
                .OrderBy(x => x.Order).ThenBy(x => x.Name, name).ThenBy(x => x.Id)
                .Select(x => new StorefrontSwatchColor(x.Id, x.Name, x.SwatchCode,
                    x.InTrash ? null : ColorView.ImagePath(x.ImagePath), ColorView.HexCode(x.Code)))
                .ToList()))
            .ToList();
        return (groups, rows.Max(x => x.UpdateDate > x.GroupUpdate ? x.UpdateDate : x.GroupUpdate));
    }

    /// <summary>
    /// Selectable colors per product: only active colors of active groups (an inactive color cannot be chosen on the storefront),
    /// in group and color order.
    /// </summary>
    static Dictionary<int, IReadOnlyList<StorefrontColorGroup>> ColorGroupsRead(CommerceDb db)
    {
        var rows = db.ColorOptions.AsNoTracking()
            .Where(x => x.Product.Active && x.Color.Active && x.ColorGroup.Active && x.Color.ColorGroupId == x.ColorGroupId)
            .Select(x => new
            {
                x.ProductId, x.ColorGroupId, GroupName = x.ColorGroup.Name, GroupOrder = x.ColorGroup.Order, x.Required, x.Default, x.PriceDifference,
                x.ColorId, x.Color.Name, x.Color.SwatchCode, x.Color.Code, x.Color.ImagePath, x.Color.Order,
            })
            .ToList();
        var name = StringComparer.Create(Tr, true);
        return rows.GroupBy(x => x.ProductId).ToDictionary(u => u.Key, u => (IReadOnlyList<StorefrontColorGroup>)u
            .GroupBy(x => (x.ColorGroupId, x.GroupName, x.GroupOrder))
            .OrderBy(g => g.Key.GroupOrder).ThenBy(g => g.Key.GroupName, name).ThenBy(g => g.Key.ColorGroupId)
            .Select(g => new StorefrontColorGroup(g.Key.ColorGroupId, g.Key.GroupName, g.Any(x => x.Required), g
                .OrderBy(x => x.Order).ThenBy(x => x.Name, name).ThenBy(x => x.ColorId)
                .Select(x => new StorefrontColor(x.ColorId, x.Name, x.SwatchCode, ColorView.Style(x.ImagePath, x.Code), x.Default, x.PriceDifference))
                .ToList()))
            .ToList());
    }

    /// <summary>
    /// Focus point of an image as a CSS object-position ("30% 42%"); null for an image that is not from the media library or
    /// whose focus is the center (nothing is written to the page). Used only where the image is cropped (object-fit: cover);
    /// product cards and product pages show images uncropped.
    /// </summary>
    public string? Focus(string? imagePath) => imagePath is null ? null : Take().Focuses.GetValueOrDefault(imagePath);

    /// <summary>
    /// Options chosen by name on the product page: when several enabled variants have distinct names and dimensions do not
    /// tell them apart (none has a dimension, or all share one), each is offered with its own price (for example fabric/net group C
    /// versus genuine leather). Variants with different dimensions stay in the dimension picker; the result is empty for them. When
    /// options exist the dimension picker is not rendered and the dimension stays in the technical details.
    /// </summary>
    public static IReadOnlyList<StorefrontOption> Options(IReadOnlyList<ProductVariant> sortedVariants) =>
        sortedVariants.Count > 1
        && sortedVariants.Select(v => v.Dimension?.Trim()).Where(o => !string.IsNullOrEmpty(o)).Distinct(StringComparer.Ordinal).Count() <= 1
        && sortedVariants.Select(v => v.Name.Trim()).Distinct(StringComparer.Ordinal).Count() == sortedVariants.Count
            ? sortedVariants.Select(v => new StorefrontOption(v.Name.Trim(), v.GrossPrice)).ToList()
            : [];

    /// <summary>
    /// Storefront alt text: the image's own alt text, else the media file's, else the product name; from the second image on, the
    /// order number is appended to the name ("Ostra Executive Bundle 2"). The panel shows the same rule in the empty field.
    /// </summary>
    public static string ImageAltText(string? imageAlt, string? mediaAlt, string productName, int order) =>
        !string.IsNullOrWhiteSpace(imageAlt) ? imageAlt.Trim()
        : !string.IsNullOrWhiteSpace(mediaAlt) ? mediaAlt.Trim()
        : order <= 1 ? productName : $"{productName} {order.ToString(CultureInfo.InvariantCulture)}";

    /// <summary>
    /// Searches name, brand and stock code, ignoring case and Turkish letters ("upholstered" matches "Upholstered"); with several
    /// words, all must appear. (A tr-TR comparison is not used because it treats the Turkish o-umlaut and o as different letters.)
    /// If the query fully matches a product code ("arch 03", "ARCH03" match "ARCH 03"), that product comes first; "03" matches ARCH 103,
    /// 203, 303 and other matches follow in the same order.
    /// </summary>
    public IEnumerable<ProductCard> Search(string query, IEnumerable<ProductCard>? setValue = null)
    {
        var words = SlugManufacturer.Generate(query).Split('-', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0) return setValue ?? Products;
        var g = Take();
        var full = ManufacturerCodes.Normalize(query) is { } code ? g.CodeWith[code].ToHashSet() : [];
        var text = g.SearchText;
        var matching = (setValue ?? Products)
            .Where(u => full.Contains(u.Id) || text.TryGetValue(u.Id, out var m) && words.All(k => m.Contains(k, StringComparison.Ordinal)));
        return full.Count == 0 ? matching : matching.OrderBy(u => full.Contains(u.Id) ? 0 : 1);
    }

    public static string Price(decimal f) => MoneyMath.Show(f);

    public static string Slug(string s) => SlugManufacturer.Generate(s);
}
