using System.Linq.Expressions;
using CommerceBackend.Web.Infrastructure;
using CommerceBackend.Web.Shared;
using CommerceBackend.Web.Data;
using Microsoft.EntityFrameworkCore;

namespace CommerceBackend.Web.Pages.Admin.Products;

/// <summary>Severity of a check item: Block stops publishing, Warning is only shown.</summary>
public enum CheckLevel { Block, Warning }

/// <summary>One item of the publication check; Tab is the product tab where the problem can be fixed.</summary>
public sealed record CheckArticle(string Key, string Text, bool Passed, CheckLevel Level, ProductTab Tab);

public sealed record PublicationCheckResult(IReadOnlyList<CheckArticle> Articles)
{
    public IEnumerable<CheckArticle> Blocks => Articles.Where(m => !m.Passed && m.Level == CheckLevel.Block);
    public IEnumerable<CheckArticle> Warnings => Articles.Where(m => !m.Passed && m.Level == CheckLevel.Warning);
    public bool Ready => !Blocks.Any();
}

/// <summary>Variant data the check looks at.</summary>
public readonly record struct CheckVariant(bool Active, decimal GrossPrice, decimal VatRate);

/// <summary>
/// Input of the check: built either from a tracked entity (product tabs) or from the list query projection; both paths
/// go through the same Audit.
/// </summary>
public sealed record CheckInput(
    string Name,
    SalesType SalesType,
    bool WithdrawalException,
    string? ExceptionJustification,
    bool PrimaryCategoryVar,
    bool PrimaryCategoryActive,
    int ImageCount,
    int ImageWithoutAltText,
    IReadOnlyList<CheckVariant> Variants,
    int DescriptionWord,
    bool MetaDescriptionEmpty);

/// <summary>
/// Publication check. Blocking rules: a name; an active primary category; at least 1 image; at least 1 active variant, and for
/// sales type Sales every active variant has a VAT included price above 0; VAT rate on active variants; a justification
/// when withdrawal exception is checked. Warnings only: a description under 50 words, images without alt text, an empty meta
/// description (generated automatically). The list screen's "not ready to publish" filter and count apply the same rule in the
/// database through the Ready expression (a test checks that both versions give the same result). Bulk operations use this class too.
/// </summary>
public static class PublicationCheck
{
    public const int MinWords = 50;

    /// <summary>The blocking rules as a database expression (list filter, counts, bulk operation).</summary>
    public static readonly Expression<Func<Product, bool>> Ready = u =>
        u.Name != ""
        && u.Categories.Any(k => k.Primary && k.Category.Active)
        && u.Images.Any()
        && u.Variants.Any(v => v.Active)
        && (u.SalesType != SalesType.Sales || !u.Variants.Any(v => v.Active && v.GrossPrice <= 0))
        && !u.Variants.Any(v => v.Active && v.VatRate <= 0)
        && (!u.WithdrawalException || (u.ExceptionJustification != null && u.ExceptionJustification != ""));

    /// <summary>The opposite of Ready (the "not ready to publish" filter).</summary>
    public static readonly Expression<Func<Product, bool>> ReadyNot =
        Expression.Lambda<Func<Product, bool>>(Expression.Not(Ready.Body), Ready.Parameters);

    public static PublicationCheckResult Audit(CheckInput g)
    {
        var actives = g.Variants.Where(v => v.Active).ToList();
        var sales = g.SalesType == SalesType.Sales;
        return new PublicationCheckResult(
        [
            new("name", "Product name is filled in", g.Name.Trim().Length > 0, CheckLevel.Block, ProductTab.Basic),
            new("category",
                !g.PrimaryCategoryVar ? "No primary category selected"
                : g.PrimaryCategoryActive ? "Primary category selected and active"
                : "Primary category is inactive: activate it or choose another primary category",
                g.PrimaryCategoryVar && g.PrimaryCategoryActive, CheckLevel.Block, ProductTab.Basic),
            new("image", g.ImageCount > 0 ? $"{g.ImageCount} images" : "At least 1 image required",
                g.ImageCount > 0, CheckLevel.Block, ProductTab.Images),
            new("variant", actives.Count > 0 ? $"{actives.Count} active variants" : "At least 1 active variant required",
                actives.Count > 0, CheckLevel.Block, ProductTab.Variants),
            new("price",
                !sales ? "Quote-only product: no price is shown on the storefront"
                : actives.All(v => v.GrossPrice > 0) ? "Prices of active variants are set"
                : "Every active variant of a product for sale needs a VAT included price above 0",
                !sales || actives.All(v => v.GrossPrice > 0), CheckLevel.Block, ProductTab.Variants),
            new("vat", actives.All(v => v.VatRate > 0) ? "VAT rate is set" : "VAT rate is missing on active variants",
                actives.All(v => v.VatRate > 0), CheckLevel.Block, ProductTab.Variants),
            new("withdrawal",
                !g.WithdrawalException ? "No withdrawal exception" : "The withdrawal exception needs a justification",
                !g.WithdrawalException || !string.IsNullOrWhiteSpace(g.ExceptionJustification), CheckLevel.Block, ProductTab.Basic),
            new("description",
                g.DescriptionWord >= MinWords ? "Description is long enough" : $"Description is under {MinWords} words ({g.DescriptionWord} words)",
                g.DescriptionWord >= MinWords, CheckLevel.Warning, ProductTab.Basic),
            new("alt-text",
                g.ImageWithoutAltText == 0 ? "All images have alt text" : $"{g.ImageWithoutAltText} images have no alt text (the product name is used)",
                g.ImageWithoutAltText == 0, CheckLevel.Warning, ProductTab.Images),
            new("meta", g.MetaDescriptionEmpty ? "Meta description is empty: it will be generated automatically" : "Meta description is filled in",
                !g.MetaDescriptionEmpty, CheckLevel.Warning, ProductTab.Seo),
        ]);
    }

    /// <summary>
    /// Input from a tracked product. Categories (with Category), Variants and Images (with Media) must be loaded;
    /// UploadAsync does that.
    /// </summary>
    public static CheckInput Input(Product u)
    {
        var primary = u.Categories.FirstOrDefault(k => k.Primary);
        return new CheckInput(
            u.Name,
            u.SalesType,
            u.WithdrawalException,
            u.ExceptionJustification,
            primary is not null,
            primary?.Category.Active == true,
            u.Images.Count,
            u.Images.Count(g => string.IsNullOrWhiteSpace(g.AltText) && string.IsNullOrWhiteSpace(g.Media?.AltText)),
            u.Variants.Select(v => new CheckVariant(v.Active, v.GrossPrice, v.VatRate)).ToList(),
            HtmlCleaner.WordCount(u.Description),
            string.IsNullOrWhiteSpace(u.MetaDescription));
    }

    public static PublicationCheckResult Audit(Product u) => Audit(Input(u));

    /// <summary>
    /// Loads a product with the child rows the check needs (tracked by default, for saving); null if it does not exist.
    /// </summary>
    public static Task<Product?> UploadAsync(CommerceDb db, int id, bool tracking = true, CancellationToken ct = default) =>
        CheckFor(tracking ? db.Products : db.Products.AsNoTracking()).SingleOrDefaultAsync(u => u.Id == id, ct);

    /// <summary>The child rows the check looks at (same load for one product or many).</summary>
    public static IQueryable<Product> CheckFor(IQueryable<Product> q) => q
        .Include(u => u.Categories).ThenInclude(k => k.Category)
        .Include(u => u.Variants)
        .Include(u => u.Images).ThenInclude(g => g.Media)
        .AsSplitQuery();

    /// <summary>
    /// For a change that would make a published product fail the check: the blocking items that passed before and fail now.
    /// An item that already failed (for example an imported product without images) does not block saving other fields.
    /// </summary>
    public static IReadOnlyList<CheckArticle> NewBlocks(PublicationCheckResult before, PublicationCheckResult after)
    {
        var beforePassing = before.Articles.Where(m => m.Passed).Select(m => m.Key).ToHashSet(StringComparer.Ordinal);
        return after.Blocks.Where(m => beforePassing.Contains(m.Key)).ToList();
    }
}

/// <summary>
/// Publishing and unpublishing. Works on a tracked product and the caller runs SaveChanges, so the product tab and bulk
/// operations apply the same rule.
///   Publish: Active=true and Temporary=false; manual redirects written while the product was inactive (its current and old
///            addresses) are turned off automatically and the product page opens again.
///   Unpublish: Active=false; the product address (/product/{slug}) becomes a 301 to the chosen target (Redirect, Source=Manual).
///            If a manual redirect was already written for the same old address it is reused (an old address is unique).
///            The target must lead to an open page after following the 301 map (TargetResolutionErrorAsync): loops and empty pages are rejected.
///   Address change: if an inactive product's address changes, the redirect is written for the new address too (InactiveAddressMoveAsync).
/// </summary>
public static class ProductPublish
{
    public static string ProductPath(string slug) => Paths.Normalize("/product/" + slug);

    public static async Task PublishTakeAsync(CommerceDb db, Product u, CancellationToken ct = default)
    {
        u.Active = true;
        u.Temporary = false;
        var oldSlugs = await db.SlugHistory.Where(x => x.ProductId == u.Id).Select(x => x.OldSlug).ToListAsync(ct);
        var paths = oldSlugs.Append(u.Slug).Select(ProductPath).Distinct().ToList();
        foreach (var y in await db.Redirects
                     .Where(x => paths.Contains(x.OldPath) && x.OldQuery == "" && x.Source == RedirectSource.Manual && x.Active)
                     .ToListAsync(ct))
            y.Active = false;
    }

    /// <summary>
    /// Validates the target path and returns the reason if it is invalid. A valid target is a site path starting with "/" (not "//"),
    /// not in the admin panel and not the product's own address.
    /// </summary>
    public static string? TargetError(string? target, string slug)
    {
        if (string.IsNullOrWhiteSpace(target)) return "Choose or enter the address to redirect to.";
        var h = target.Trim();
        if (!h.StartsWith('/') || h.StartsWith("//", StringComparison.Ordinal) || h.Any(char.IsWhiteSpace) || h.Contains('\\'))
            return "The address must be a path on this site starting with \"/\" (for example /products/desks).";
        if (h.Length > CommerceDb.PathLength) return "The address is too long.";
        // The redirect cache drops a target that cannot be written to a Location header (the address would stay 404).
        if (!RedirectKey.IsTargetValid(h)) return "The address contains Turkish or special characters; write it percent-encoded (for example copy the link from the site).";
        var path = Paths.Normalize(h);
        if (path == "/admin" || path.StartsWith("/admin/", StringComparison.Ordinal)) return "Cannot redirect to an admin panel address.";
        if (path == ProductPath(slug)) return "A product cannot redirect to its own address.";
        return null;
    }

    /// <summary>Unpublishes the product and redirects its address to the target; returns the reason on a rule violation (nothing changes).</summary>
    public static async Task<string?> InactiveTakeAsync(CommerceDb db, Product u, string target, CancellationToken ct = default)
    {
        if (TargetError(target, u.Slug) is { } error) return error;
        if (await TargetResolutionErrorAsync(db, u, target.Trim(), ct) is { } resolution) return resolution;
        var oldPath = ProductPath(u.Slug);
        var row = await db.Redirects.SingleOrDefaultAsync(x => x.OldPath == oldPath && x.OldQuery == "", ct);
        if (row is not null && row.Source != RedirectSource.Manual)
            return $"{oldPath} already has a redirect from another source ({row.Source}); change it on the Redirects screen.";

        u.Active = false;
        if (row is null)
            db.Redirects.Add(new Redirect { OldPath = oldPath, NewPath = target.Trim(), Code = 301, Source = RedirectSource.Manual });
        else
        {
            row.NewPath = target.Trim();
            row.Code = 301;
            row.Active = true;
        }
        return null;
    }

    /// <summary>
    /// An inactive product's address changed: the old address's enabled manual redirect (written when it was unpublished) is also
    /// written for the new address, so the new address redirects (301) to the same target (otherwise it would return 404). The old
    /// address redirect is kept; when the product is published again both are turned off (PublishTakeAsync also turns off old
    /// addresses). If the new address has an enabled row from another source (import), it is left alone and the reason is returned.
    /// </summary>
    public static async Task<string?> InactiveAddressMoveAsync(CommerceDb db, string oldSlug, string newSlug, CancellationToken ct = default)
    {
        var oldPath = ProductPath(oldSlug);
        var newPath = ProductPath(newSlug);
        if (oldPath == newPath) return null;
        var inactive = await db.Redirects.SingleOrDefaultAsync(x => x.OldPath == oldPath && x.OldQuery == "" && x.Active && x.Source == RedirectSource.Manual, ct);
        if (inactive is null) return null;
        var row = await db.Redirects.SingleOrDefaultAsync(x => x.OldPath == newPath && x.OldQuery == "", ct);
        if (row is null)
        {
            db.Redirects.Add(new Redirect { OldPath = newPath, NewPath = inactive.NewPath, Code = 301, Source = RedirectSource.Manual });
            return null;
        }
        if (row.Source != RedirectSource.Manual)
            return $"{newPath} already has a redirect from another source ({row.Source}); this address cannot be given to an inactive product.";
        row.NewPath = inactive.NewPath;
        row.Code = 301;
        row.Active = true;
        return null;
    }

    /// <summary>At most this many steps are followed in a chain (the redirect cache limit).</summary>
    const int MaxSteps = 10;

    /// <summary>
    /// Does the target end at a page that opens? Follows the 301 map: enabled rows in the database plus the pending ones in this
    /// save (the previous products in a bulk operation). If the target redirects elsewhere, the chain is followed to the end; the
    /// cache collapses the chain into one step. Rejected:
    ///   - a chain that returns to the product's own address (or old address) and a chain that enters a loop: the cache drops all
    ///     records in the loop and the addresses return 404;
    ///   - a product address that does not open: no such product, or it is inactive without a redirect, or it is not on the
    ///     storefront (no active variant or no active category);
    ///   - a category address that does not open: no such category, it is inactive, or no storefront product is left in it once
    ///     this product (and those unpublished in this save) are gone (a category page without products returns 404).
    /// Other site paths (/products, fixed pages) are not checked.
    /// </summary>
    static async Task<string?> TargetResolutionErrorAsync(CommerceDb db, Product u, string target, CancellationToken ct)
    {
        // A bulk operation tracks thousands of products: avoid a change scan at every step (the state of added rows is known,
        // values are read from the entity itself).
        var automatic = db.ChangeTracker.AutoDetectChangesEnabled;
        db.ChangeTracker.AutoDetectChangesEnabled = false;
        try
        {
            var own = ProductPath(u.Slug);
            var address = target;
            for (var step = 0; step < MaxSteps; step++)
            {
                var (path, query) = RedirectKey.Separate(address);
                if (path == own)
                    return $"{target} redirects back to this product's own address ({own}) through other redirects. Every address in the loop " +
                           "would stop opening (404); choose another target.";
                if (await EnabledTargetAsync(db, path, query, ct) is not { } next)
                    return await PageErrorAsync(db, u, target, path, ct);
                address = next;
            }
            return $"{target} runs into a redirect loop or a chain that is too long; enter the address of a page that opens.";
        }
        finally
        {
            db.ChangeTracker.AutoDetectChangesEnabled = automatic;
        }
    }

    /// <summary>Target of the enabled redirect for a path and query (a row specific to the query first, then a path-only row); null if none.</summary>
    static async Task<string?> EnabledTargetAsync(CommerceDb db, string path, string query, CancellationToken ct)
    {
        // Read with tracking: a row changed in this save shows its current value and an added row is visible in Local. The old path
        // is stored normalized (the panel, CSV and import loader use the same function), so the comparison is direct.
        await db.Redirects.Where(x => x.OldPath == path).LoadAsync(ct);
        var candidates = db.Redirects.Local.Where(x => x.Active && x.OldPath == path).ToList();
        var row = (query.Length > 0 ? candidates.FirstOrDefault(x => RedirectKey.Query(x.OldQuery) == query) : null)
                    ?? candidates.FirstOrDefault(x => RedirectKey.Query(x.OldQuery).Length == 0);
        return row?.NewPath.Trim() is { Length: > 0 } y && RedirectKey.IsTargetValid(y) ? y : null;
    }

    /// <summary>Whether the final address (no further redirect) is a product or category page that opens; otherwise the reason.</summary>
    static async Task<string?> PageErrorAsync(CommerceDb db, Product u, string target, string path, CancellationToken ct)
    {
        const string ProductPrefix = "/product/";
        if (path.StartsWith(ProductPrefix, StringComparison.Ordinal) && path.IndexOf('/', ProductPrefix.Length) < 0)
        {
            var slug = path[ProductPrefix.Length..];
            var id = await db.Products.Where(x => x.Slug == slug).Select(x => (int?)x.Id).FirstOrDefaultAsync(ct)
                     ?? await db.SlugHistory.Where(x => x.OldSlug == slug).Select(x => (int?)x.ProductId).FirstOrDefaultAsync(ct);
            if (id is null) return $"There is no product at {target}; enter the address of a page that opens.";
            if (id == u.Id)
                return $"{target} is an old address of this product; it would lead back to this product (loop). Choose another target.";
            // Current state of the tracked product (in a bulk operation it may have been unpublished in this save).
            var targetProduct = await db.Products.SingleAsync(x => x.Id == id, ct);
            var open = targetProduct.Active
                       && await db.Variants.AnyAsync(v => v.ProductId == id && v.Active, ct)
                       && await db.ProductCategories.AnyAsync(k => k.ProductId == id && k.Category.Active, ct);
            return open ? null : $"The product at {target} (\"{targetProduct.Name}\") does not open on the storefront and does not redirect elsewhere; the 301 would lead to an empty page. Choose another target.";
        }

        if (path.StartsWith(CategoryAddress.Prefix, StringComparison.Ordinal) && path.IndexOf('/', CategoryAddress.Prefix.Length) < 0)
        {
            var slug = path[CategoryAddress.Prefix.Length..];
            var k = await db.Categories.FirstOrDefaultAsync(x => x.Slug == slug, ct);
            if (k is null) return $"There is no category at {target}; enter the address of a page that opens.";
            if (!k.Active) return $"Category \"{k.Name}\" is inactive and its page does not open. Choose another target.";
            // A category page without products does not open: at least one storefront product must remain after this product and those
            // unpublished in this save (tracked current state, the previous products in a bulk operation). Tracked products are found by id
            // (no scan, so bulk operations stay fast).
            var candidates = await db.Products.AsNoTracking()
                .Where(x => x.Active && x.Id != u.Id && x.Variants.Any(v => v.Active) && x.Categories.Any(c => c.CategoryId == k.Id))
                .Select(x => x.Id).ToListAsync(ct);
            var local = db.Products.Local;
            var remaining = candidates.Any(id => local.FindEntry(id)?.Entity.Active != false);
            return remaining ? null : $"No storefront product would be left in category \"{k.Name}\" after this one; the category page would not open. " +
                                  "Choose all products (/products) or another category as the target.";
        }
        return null;
    }
}

/// <summary>
/// Audits a variant price against the product's other active variants (a module priced 66,088 could be set to 2,024 by
/// mistake). A warning is given when an active variant's VAT included price is below half the median of the other active
/// variants; saving without confirmation is not allowed. The variants tab, bulk operations and CSV use the same rule.
/// </summary>
public static class PriceAudit
{
    public sealed record LowPrice(string Variant, decimal Price, decimal Median);

    /// <param name="actives">All active variants of the product after saving (name, price).</param>
    /// <param name="toCheck">Only these are warned about (variants with a changed price, new variants or reactivated ones).</param>
    public static IReadOnlyList<LowPrice> Find(IReadOnlyList<(string Name, decimal Price)> actives, IEnumerable<int> toCheck)
    {
        var result = new List<LowPrice>();
        foreach (var i in toCheck.Distinct())
        {
            var others = actives.Where((_, j) => j != i).Select(x => x.Price).ToList();
            if (others.Count == 0) continue;
            var median = Median(others);
            if (median > 0 && actives[i].Price < median / 2) result.Add(new LowPrice(actives[i].Name, actives[i].Price, median));
        }
        return result;
    }

    public static decimal Median(IReadOnlyCollection<decimal> values)
    {
        if (values.Count == 0) throw new ArgumentException("Median needs at least one value.", nameof(values));
        var s = values.Order().ToList();
        var o = s.Count / 2;
        return s.Count % 2 == 1 ? s[o] : MoneyMath.Round((s[o - 1] + s[o]) / 2);
    }

    public static string Message(IEnumerable<LowPrice> lows) =>
        string.Join(" ", lows.Select(d =>
            $"“{d.Variant}” {MoneyMath.Show(d.Price)}: the median of the other variants is {MoneyMath.Show(d.Median)}, and this is below half of it."));
}
