using System.Globalization;
using CommerceBackend.Web.Infrastructure.Panel;
using CommerceBackend.Web.Shared;
using CommerceBackend.Web.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CommerceBackend.Web.Pages.Admin.Products;

/// <summary>
/// Product edit, Bundle parts tab. Products are searched and added as parts; per part the quantity, default (included in the
/// bundle price) or optional, price effect (VAT included, per part) and order are edited, and parts can be removed.
/// Save rules: a product cannot be its own part, no loops (the bundle cannot be reached through a part's parts), the same part
/// cannot be added twice. Inactive parts raise a warning. The preview comes from BundleRules (MoneyMath.BundlePrice).
/// Parts can only be added to a product marked as "bundle" (Basic tab).
/// </summary>
[Guide("product-bundle")]
public sealed class BundleModel(CommerceDb db) : ProductTabModel(db)
{
    public const int MaxQuantity = 999;
    const int SearchResult = 20;

    public override ProductTab Tab => ProductTab.Bundle;

    /// <summary>Part search text (GET ?search=).</summary>
    [BindProperty(SupportsGet = true, Name = "search")] public string? Search { get; set; }

    public sealed class PartInput
    {
        public int Id { get; set; }
        public string? Quantity { get; set; }
        public bool Default { get; set; }
        public string? PriceEffect { get; set; }
        public bool Remove { get; set; }
    }

    [BindProperty] public List<PartInput> Parts { get; set; } = [];
    /// <summary>New order of the parts (BundlePart ids).</summary>
    [BindProperty(Name = "Order")] public List<int> PartOrder { get; set; } = [];
    /// <summary>Toadd part product.</summary>
    [BindProperty] public int? PartProductId { get; set; }

    public sealed record PartRow(int Id, int PartProductId, string Name, string? Code, bool Active, bool IsBundle, string Quantity, bool Default,
        string PriceEffect, bool Remove, decimal? PartPrice);

    /// <summary>Search result; if Block is set the product cannot be added (the reason is shown).</summary>
    public sealed record Aday(int Id, string Name, string? Code, bool Active, decimal? Price, string? Block);

    public bool IsBundle { get; private set; }
    public IReadOnlyList<PartRow> Rows { get; private set; } = [];
    public IReadOnlyList<Aday> Candidates { get; private set; } = [];
    public BundlePreview? Preview { get; private set; }
    public int InactivePart { get; private set; }

    bool saveSent;

    public async Task<IActionResult> OnGetAsync()
    {
        if (!await ProductTitleUploadAsync()) return NotFound();
        Version = Title!.UpdateDate.Ticks; // product version
        await UploadAsync();
        return Page();
    }

    async Task<IActionResult> AgainShowAsync()
    {
        if (!await ProductTitleUploadAsync()) return NotFound();
        await UploadAsync();
        return Page();
    }

    async Task UploadAsync()
    {
        IsBundle = await Db.Products.AsNoTracking().Where(x => x.Id == Id).Select(x => x.IsBundle).SingleAsync();
        var parts = await Db.BundleParts.AsNoTracking().Where(x => x.BundleProductId == Id)
            .Select(x => new
            {
                x.Id, x.PartProductId, x.Quantity, x.Default, x.PriceEffect, x.Order,
                x.PartProduct.Name, x.PartProduct.ManufacturerCode, x.PartProduct.Active, x.PartProduct.IsBundle,
            })
            .ToListAsync();
        var prices = await DefaultPricesAsync(parts.Select(x => x.PartProductId).Append(Id).ToList());
        var sent = saveSent ? Parts.GroupBy(x => x.Id).ToDictionary(x => x.Key, x => x.First()) : [];

        // On an error screen the form's order is kept; otherwise the saved order.
        var order = saveSent && PartOrder.Count > 0
            ? PartOrder.Select((id, i) => (id, i)).ToDictionary(x => x.id, x => x.i)
            : null;
        Rows = parts
            .OrderBy(x => order?.GetValueOrDefault(x.Id, int.MaxValue) ?? x.Order).ThenBy(x => order is null ? 0 : x.Order).ThenBy(x => x.Id)
            .Select(x =>
            {
                var g = sent.GetValueOrDefault(x.Id);
                return new PartRow(x.Id, x.PartProductId, x.Name, x.ManufacturerCode, x.Active, x.IsBundle,
                    g?.Quantity ?? x.Quantity.ToString(CultureInfo.InvariantCulture), g?.Default ?? x.Default,
                    g?.PriceEffect ?? AmountReader.Write(x.PriceEffect), g?.Remove ?? false, prices.GetValueOrDefault(x.PartProductId));
            })
            .ToList();
        InactivePart = parts.Count(x => !x.Active);
        Preview = BundleRules.Preview(prices.GetValueOrDefault(Id), parts.Select(x => (x.Default, x.Quantity, x.PriceEffect)).ToList());

        Candidates = string.IsNullOrWhiteSpace(Search) ? [] : await CandidatesAsync(Search, parts.Select(x => x.PartProductId).ToHashSet());
    }

    /// <summary>Default variant price of the products (the first active variant by order, the storefront price). None if there is no variant.</summary>
    async Task<Dictionary<int, decimal>> DefaultPricesAsync(List<int> products)
    {
        var variants = await Db.Variants.AsNoTracking().Where(v => products.Contains(v.ProductId) && v.Active)
            .Select(v => new { v.ProductId, v.Order, v.Id, v.GrossPrice }).ToListAsync();
        return variants.GroupBy(v => v.ProductId)
            .ToDictionary(g => g.Key, g => g.OrderBy(v => v.Order).ThenBy(v => v.Id).First().GrossPrice);
    }

    /// <summary>
    /// Searches name (ignoring Turkish letters and case: by slug form), manufacturer code (by the ManufacturerCodes rule) and stock
    /// code. The product itself, existing parts and products that would create a loop stay in the list but cannot be added (the reason is shown).
    /// </summary>
    async Task<List<Aday>> CandidatesAsync(string search, HashSet<int> parts)
    {
        var words = SlugManufacturer.Generate(search).Split('-', StringSplitOptions.RemoveEmptyEntries);
        var code = ManufacturerCodes.Normalize(search);
        var stock = search.Trim().ToUpperInvariant();
        var ids = new HashSet<int>();
        if (words.Length > 0)
        {
            var byname = Db.Products.AsNoTracking();
            foreach (var k in words) byname = byname.Where(u => u.Slug.Contains(k));
            ids.UnionWith(await byname.OrderBy(u => u.Name).Select(u => u.Id).Take(SearchResult).ToListAsync());
        }
        if (code is not null)
            ids.UnionWith(await Db.Products.AsNoTracking().Where(u => u.ManufacturerCode != null && u.ManufacturerCode.Contains(code))
                .OrderBy(u => u.Name).Select(u => u.Id).Take(SearchResult).ToListAsync());
        ids.UnionWith(await Db.Variants.AsNoTracking().Where(v => v.StockCode != null && v.StockCode.ToUpper().Contains(stock))
            .Select(v => v.ProductId).Distinct().Take(SearchResult).ToListAsync());
        var found = await Db.Products.AsNoTracking().Where(u => ids.Contains(u.Id)).OrderBy(u => u.Name).Take(SearchResult)
            .Select(u => new { u.Id, u.Name, u.ManufacturerCode, u.Active }).ToListAsync();
        var prices = await DefaultPricesAsync(found.Select(x => x.Id).ToList());
        var edges = await EdgesAsync();
        return found.Select(u => new Aday(u.Id, u.Name, u.ManufacturerCode, u.Active, prices.GetValueOrDefault(u.Id),
                u.Id == Id ? "This is the bundle itself"
                : parts.Contains(u.Id) ? "Already a part"
                : BundleRules.LoopSets(Id, u.Id, edges) ? "Loop: this product already contains the bundle as a part"
                : null))
            .ToList();
    }

    /// <summary>All bundle-to-part edges (for the loop check; the table is small).</summary>
    async Task<ILookup<int, int>> EdgesAsync() =>
        (await Db.BundleParts.AsNoTracking().Select(x => new { x.BundleProductId, x.PartProductId }).ToListAsync())
        .ToLookup(x => x.BundleProductId, x => x.PartProductId);

    // ---------------- Add part ----------------

    public async Task<IActionResult> OnPostAddAsync()
    {
        if (!await ProductTitleUploadAsync()) return NotFound();
        return await OperationAsync(async () =>
            {
                var u = await Db.Products.Include(x => x.Parts).SingleAsync(x => x.Id == Id);
                VersionAudit(u);
                if (!u.IsBundle)
                {
                    Error = "This product is not marked as a bundle. First mark it as \"Bundle\" on the Basic tab.";
                    return null;
                }
                var p = PartProductId is { } pid ? await Db.Products.AsNoTracking().SingleOrDefaultAsync(x => x.Id == pid) : null;
                if (p is null)
                {
                    Error = "The product to add was not found.";
                    return null;
                }
                if (p.Id == u.Id)
                {
                    Error = "A product cannot be a part of itself.";
                    return null;
                }
                if (u.Parts.Any(x => x.PartProductId == p.Id))
                {
                    Error = $"\"{p.Name}\" is already a part of this bundle; increase its quantity instead.";
                    return null;
                }
                if (BundleRules.LoopSets(u.Id, p.Id, await EdgesAsync()))
                {
                    Error = $"\"{p.Name}\" cannot be added: it would create a loop (\"{p.Name}\" contains this bundle directly or through its own parts).";
                    return null;
                }
                var price = (await DefaultPricesAsync([p.Id])).GetValueOrDefault(p.Id);
                u.Parts.Add(new BundlePart
                {
                    PartProductId = p.Id, Quantity = 1, Default = true, PriceEffect = price,
                    Order = u.Parts.Select(x => (int?)x.Order).Max() + 1 ?? 1,
                });
                await Db.SaveChangesAsync();
                return $"\"{p.Name}\" was added as a part (quantity 1, default part). Price effect was filled in with the part's own price ({MoneyMath.Show(price)}); adjust it to match the bundle price."
                       + (p.Active ? "" : " Warning: this product is inactive.");
            },
            AgainShowAsync);
    }

    // ---------------- Save ----------------

    public async Task<IActionResult> OnPostAsync()
    {
        if (!await ProductTitleUploadAsync()) return NotFound();
        saveSent = true;
        return await OperationAsync(SaveAsync, AgainShowAsync);
    }

    async Task<string?> SaveAsync()
    {
        var u = await Db.Products.Include(x => x.Parts).ThenInclude(x => x.PartProduct).SingleAsync(x => x.Id == Id);
        VersionAudit(u);
        var ids = u.Parts.Select(x => x.Id).ToHashSet();
        var sent = Parts.Select(x => x.Id).ToList();
        if (!ids.SetEquals(sent) || sent.Distinct().Count() != sent.Count
            || (PartOrder.Count > 0 && (!ids.SetEquals(PartOrder) || PartOrder.Distinct().Count() != PartOrder.Count)))
        {
            Error = "The parts of the bundle changed after you opened the page. Reload the page and try again.";
            return null;
        }

        var map = u.Parts.ToDictionary(x => x.Id);
        var removed = 0;
        foreach (var g in Parts)
        {
            var t = map[g.Id];
            var name = t.PartProduct.Name;
            if (g.Remove)
            {
                u.Parts.Remove(t);
                Db.BundleParts.Remove(t);
                removed++;
                continue;
            }
            if (!int.TryParse(g.Quantity?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var quantity) || quantity is < 1 or > MaxQuantity)
            {
                Error = $"{name}: quantity must be a whole number from 1 to {MaxQuantity}.";
                return null;
            }
            if (!AmountReader.Read(g.PriceEffect, out var price, out var error))
            {
                Error = $"{name}: {error}";
                return null;
            }
            if (price < 0)
            {
                Error = $"{name}: price effect cannot be negative (per part, VAT included).";
                return null;
            }
            t.Quantity = quantity;
            t.Default = g.Default;
            t.PriceEffect = price;
        }

        // Order: the remaining parts follow the form order; nothing is written if the order did not change.
        var remaining = (PartOrder.Count > 0 ? PartOrder : u.Parts.OrderBy(x => x.Order).ThenBy(x => x.Id).Select(x => x.Id).ToList())
            .Where(id => u.Parts.Any(x => x.Id == id)).ToList();
        var present = u.Parts.OrderBy(x => x.Order).ThenBy(x => x.Id).Select(x => x.Id).ToList();
        if (!present.SequenceEqual(remaining))
            for (var i = 0; i < remaining.Count; i++) map[remaining[i]].Order = i + 1;

        await Db.SaveChangesAsync();
        return removed > 0
            ? $"Bundle parts saved; {removed} part(s) removed."
            : "Bundle parts saved.";
    }
}
