using CommerceBackend.Web.Infrastructure.Content;
using CommerceBackend.Web.Infrastructure.Panel;
using CommerceBackend.Web.Shared;
using CommerceBackend.Web.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CommerceBackend.Web.Pages.Admin.Products;

/// <summary>
/// Product edit, Variants and price tab. Variant table: name, dimension, stock code, VAT included price (the single source
/// of the price is ProductVariant.GrossPrice), VAT rate, price excluding VAT (calculated), stock count (empty means not tracked),
/// stock status, deadline, active, order; plus a new variant. Variants are never deleted, only made inactive. If a changed or new
/// variant price is below half the median of the other active variants, saving without confirmation is refused (PriceAudit).
/// The version belongs to the product: a concurrent save from the Basic tab conflicts.
/// </summary>
[Guide("product-variants")]
public sealed class VariantsModel(CommerceDb db, SettingReader setting) : ProductTabModel(db)
{
    public override ProductTab Tab => ProductTab.Variants;

    /// <summary>One variant row of the form. Amounts arrive as text (AmountText; independent of the server culture).</summary>
    public sealed class VariantInput
    {
        public int Id { get; set; }
        public string? Name { get; set; }
        public string? Dimension { get; set; }
        public string? StockCode { get; set; }
        public string? Price { get; set; }
        public string? VatRate { get; set; }
        public int? StockCount { get; set; }
        public StockStatus StockStatus { get; set; } = StockStatus.MadeToOrder;
        public int? DeadlineDay { get; set; }
        public bool Active { get; set; } = true;

        /// <summary>If the new variant row is left empty (no name, price or stock code) it is not added.</summary>
        public bool Empty => string.IsNullOrWhiteSpace(Name) && string.IsNullOrWhiteSpace(Price) && string.IsNullOrWhiteSpace(StockCode);
    }

    [BindProperty] public List<VariantInput> Variants { get; set; } = [];
    [BindProperty] public VariantInput New { get; set; } = new();
    /// <summary>Variant ids in the new order (hidden fields of the sort list).</summary>
    [BindProperty] public List<int> Order { get; set; } = [];
    [BindProperty] public bool LowPriceConfirmation { get; set; }

    public SalesType SalesType { get; private set; }
    /// <summary>A low price warning was given: the form shows the confirmation checkbox.</summary>
    public bool LowPriceAsked { get; private set; }
    public static readonly decimal[] VatOptions = [20m, 10m, 1m, 0m];

    public async Task<IActionResult> OnGetAsync()
    {
        if (!await ProductTitleUploadAsync()) return NotFound();
        var u = await Db.Products.AsNoTracking().Include(x => x.Variants).SingleAsync(x => x.Id == Id);
        Version = VersionValue(u);
        SalesType = u.SalesType;
        Variants = u.Variants.OrderBy(v => v.Order).ThenBy(v => v.Id).Select(Input).ToList();
        New = new VariantInput { VatRate = AmountText.Ratio(await DefaultVatAsync(u)) };
        return Page();
    }

    public async Task<IActionResult> OnPostAsync()
    {
        if (!await ProductTitleUploadAsync()) return NotFound();
        return await OperationAsync(async () =>
        {
            var u = (await PublicationCheck.UploadAsync(Db, Id))!;
            VersionAudit(u);
            var before = PublicationCheck.Audit(u);
            if (!ModelState.IsValid)
            {
                Error = "One of the number fields could not be read (stock count and deadline must be whole numbers).";
                ModelState.Clear();
                return null;
            }

            var existing = u.Variants.ToDictionary(v => v.Id);
            if (Variants.Count != existing.Count || Variants.Select(g => g.Id).Distinct().Count() != existing.Count
                || Variants.Any(g => !existing.ContainsKey(g.Id)))
            {
                Error = "The variant list does not match this product; reload the page and try again.";
                return null;
            }

            var toCheck = new HashSet<ProductVariant>();
            for (var i = 0; i < Variants.Count; i++)
            {
                var g = Variants[i];
                var v = existing[g.Id];
                if (!Read(g, $"Variant {i + 1}", out var d)) return null;
                var reactivated = g.Active && !v.Active;
                if (d.Price != v.GrossPrice || reactivated) toCheck.Add(v);
                Write(v, d, g.Active);
            }

            if (Order.Count > 0)
            {
                if (Order.Count != existing.Count || Order.Distinct().Count() != existing.Count || Order.Any(id => !existing.ContainsKey(id)))
                {
                    Error = "The variant order could not be read; reload the page and try again.";
                    return null;
                }
                // If the order did not change, leave it alone: imported order values (for example all 0) should not be rewritten for nothing.
                var present = u.Variants.OrderBy(v => v.Order).ThenBy(v => v.Id).Select(v => v.Id);
                if (!present.SequenceEqual(Order))
                    for (var i = 0; i < Order.Count; i++)
                        if (existing[Order[i]].Order != i + 1) existing[Order[i]].Order = i + 1;
            }

            ProductVariant? added = null;
            if (!New.Empty)
            {
                if (!Read(New, "New variant", out var d)) return null;
                added = new ProductVariant { Name = d.Name, Order = (u.Variants.Count == 0 ? 0 : u.Variants.Max(x => x.Order)) + 1 };
                Write(added, d, New.Active);
                u.Variants.Add(added);
                toCheck.Add(added);
            }

            if (await StockCodeErrorAsync(u) is { } codeError)
            {
                Error = codeError;
                return null;
            }

            var actives = u.Variants.Where(v => v.Active).ToList();
            var lows = PriceAudit.Find(actives.Select(v => (v.Name, v.GrossPrice)).ToList(),
                actives.Select((v, i) => (v, i)).Where(x => toCheck.Contains(x.v)).Select(x => x.i));
            if (lows.Count > 0 && !LowPriceConfirmation)
            {
                LowPriceAsked = true;
                Error = "Not saved. " + PriceAudit.Message(lows) +
                       " An accessory or module should be added as a separate product or a bundle part. If the price is correct, check “I confirm the low price” and save again.";
                return null;
            }

            if (u.Active && PublicationCheck.NewBlocks(before, PublicationCheck.Audit(u)) is { Count: > 0 } blocks)
            {
                Error = "This change would make the published product fail the publication check: " + string.Join("; ", blocks.Select(e => e.Text)) +
                       ". Unpublish the product first or fix what is missing.";
                return null;
            }

            await Db.SaveChangesAsync();
            return added is null ? "Variants saved." : $"Variants saved; “{added.Name}” was added.";
        }, async () =>
        {
            await ProductTitleUploadAsync();
            SalesType = await Db.Products.Where(x => x.Id == Id).Select(x => x.SalesType).SingleAsync();
            return Page();
        });
    }

    /// <summary>Values of a row after reading and validation.</summary>
    readonly record struct Values(string Name, string? Dimension, string? StockCode, decimal Price, decimal Vat, int? StockCount,
        StockStatus StockStatus, int? DeadlineDay);

    bool Read(VariantInput g, string row, out Values d)
    {
        d = default;
        var name = g.Name?.Trim() ?? "";
        if (name.Length == 0) return Reject($"{row}: the name cannot be empty (for a single-variant product use for example “Standard”).");
        if (name.Length > CommerceDb.DefaultLength) return Reject($"{row}: the name is too long.");
        var dimension = Empty(g.Dimension);
        if (dimension is { Length: > CommerceDb.DefaultLength }) return Reject($"{row}: the dimension is too long.");
        var code = Empty(g.StockCode);
        if (code is { Length: > CommerceDb.CodeLength }) return Reject($"{row}: the stock code can be at most 64 characters.");
        // An empty price is 0 (quote-only product); a product for sale with price 0 does not pass the publication check.
        var price = 0m;
        if (!string.IsNullOrWhiteSpace(g.Price) && (!AmountText.TryRead(g.Price, out price) || price < 0 || price > 100_000_000m))
            return Reject($"{row}: the VAT included price could not be read (for example 12.400,00).");
        if (!AmountText.TryRead(g.VatRate, out var vat) || vat < 0 || vat > 100)
            return Reject($"{row}: the VAT rate must be between 0 and 100.");
        if (g.StockCount is < 0) return Reject($"{row}: the stock count cannot be negative (empty means quantity is not tracked).");
        if (g.DeadlineDay is < 0 or > 3650) return Reject($"{row}: the deadline must be between 0 and 3650 days.");
        if (!Enum.IsDefined(g.StockStatus)) return Reject($"{row}: the stock status is invalid.");
        d = new Values(name, dimension, code, MoneyMath.Round(price), MoneyMath.Round(vat), g.StockCount, g.StockStatus, g.DeadlineDay);
        return true;
    }

    static void Write(ProductVariant v, Values d, bool active)
    {
        v.Name = d.Name;
        v.Dimension = d.Dimension;
        v.StockCode = d.StockCode;
        v.GrossPrice = d.Price;
        v.VatRate = d.Vat;
        v.StockCount = d.StockCount;
        v.StockStatus = d.StockStatus;
        v.DeadlineDay = d.DeadlineDay;
        v.Active = active;
    }

    /// <summary>Stock codes are unique across all variants (the database enforces it too; this gives a readable message).</summary>
    async Task<string?> StockCodeErrorAsync(Product u)
    {
        var codes = u.Variants.Select(v => v.StockCode).OfType<string>().ToList();
        if (codes.GroupBy(k => k, StringComparer.Ordinal).FirstOrDefault(g => g.Count() > 1) is { } duplicate)
            return $"The stock code “{duplicate.Key}” is used by two variants of this product; stock codes must be unique.";
        if (codes.Count == 0) return null;
        var other = await Db.Variants.AsNoTracking().Where(v => v.StockCode != null && codes.Contains(v.StockCode) && v.ProductId != u.Id)
            .Select(v => new { v.StockCode, Product = v.Product.Name }).FirstOrDefaultAsync();
        return other is null ? null : $"The stock code “{other.StockCode}” is already used by another product ({other.Product}).";
    }

    /// <summary>Suggested VAT for a new variant: the rate of the product's other variants; if it has none, the default VAT rate setting, otherwise the most used rate in the catalog.</summary>
    async Task<decimal> DefaultVatAsync(Product u)
    {
        if (u.Variants.Count > 0) return u.Variants.GroupBy(v => v.VatRate).OrderByDescending(g => g.Count()).First().Key;
        return await NewProductModel.MostCommonVatAsync(Db, setting);
    }

    static VariantInput Input(ProductVariant v) => new()
    {
        Id = v.Id,
        Name = v.Name,
        Dimension = v.Dimension,
        StockCode = v.StockCode,
        Price = AmountText.Write(v.GrossPrice),
        VatRate = AmountText.Ratio(v.VatRate),
        StockCount = v.StockCount,
        StockStatus = v.StockStatus,
        DeadlineDay = v.DeadlineDay,
        Active = v.Active,
    };

    /// <summary>Price excluding VAT (for display; computed with MoneyMath from the row texts). Empty dash if unreadable.</summary>
    public static string VatExcluding(VariantInput g) =>
        AmountText.TryRead(g.Price, out var f) && AmountText.TryRead(g.VatRate, out var k) && f >= 0 && k >= 0
            ? MoneyMath.Show(MoneyMath.Row(f, 1, k).Net)
            : "—";

    bool Reject(string message)
    {
        Error = message;
        return false;
    }

    static string? Empty(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}
