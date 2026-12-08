using CommerceBackend.Web.Infrastructure.Panel;
using CommerceBackend.Web.Shared;
using CommerceBackend.Web.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CommerceBackend.Web.Pages.Admin.Products;

/// <summary>
/// Product list. Read directly from the database, not from the catalog cache: inactive and temporary products are
/// included, 50 products per page. The query count does not depend on the number of products on the page (no N+1):
/// categories, chip counts, the page (count and rows) and the page's variants are one query each. Search and filters live in
/// ProductFilter; the selection form sends either the selected rows or "all N products matching the filter" to bulk operations.
/// </summary>
[Guide("products")]
public sealed class ProductListModel(CommerceDb db) : PanelPageModel(db)
{
    public sealed class Row
    {
        public int Id { get; init; }
        public string Name { get; init; } = "";
        public string? Marka { get; init; }
        public string Slug { get; init; } = "";
        public string? ManufacturerCode { get; init; }
        public string? Category { get; init; }
        public string? Cover { get; init; }
        public bool Active { get; init; }
        public bool Temporary { get; init; }
        public SalesType SalesType { get; init; }
        public ShippingClass ShippingClass { get; init; }
        public bool PrimaryVar { get; init; }
        public bool PrimaryActive { get; init; }
        public int ImageCount { get; init; }
        public bool WithdrawalException { get; init; }
        public string? ExceptionJustification { get; init; }
        public DateTime Update { get; init; }

        // Filled after the page is read (from the variants query).
        public decimal? Lowest { get; set; }
        public decimal? Highest { get; set; }
        public string StockSummary { get; set; } = "—";
        public int VariantCount { get; set; }
        public bool Ready { get; set; }
        public DateTime LastChange { get; set; }
    }

    public sealed record CategoryOption(int Id, string Label, bool Active);

    public sealed record ChipCounts(int Total, int Published, int Temporary, int Inactive, int Imageless, int Undescribed, int ReadyNot, int Manual);

    [BindProperty(SupportsGet = true), FromQuery(Name = "page")] public int SitePage { get; set; } = 1;
    /// <summary>"name" (default; ordered by slug, so Turkish letters do not matter) or "change" (most recently changed first).</summary>
    [BindProperty(SupportsGet = true, Name = "order")] public string? Sorting { get; set; }

    public ProductFilter Filter { get; private set; } = new();
    public PagedList<Row> List { get; private set; } = null!;
    public ChipCounts Numbers { get; private set; } = null!;
    public IReadOnlyList<CategoryOption> Categories { get; private set; } = [];

    public Task OnGetAsync() => UploadAsync(ProductFilter.Read(Request.Query));

    /// <summary>Loads the page with the given filter (tests call it without a server too).</summary>
    public async Task UploadAsync(ProductFilter filter, CancellationToken ct = default)
    {
        Filter = filter;
        Categories = await CategoryOptionsAsync(Db, ct);

        var baseValue = filter.BaseApply(Db.Products.AsNoTracking());
        Numbers = new ChipCounts(
            await baseValue.CountAsync(ct),
            await ProductFilter.StatusApply(baseValue, "published").CountAsync(ct),
            await ProductFilter.StatusApply(baseValue, "temporary").CountAsync(ct),
            await ProductFilter.StatusApply(baseValue, "inactive").CountAsync(ct),
            await baseValue.CountAsync(ProductFilter.ImagelessPredicate, ct),
            await baseValue.CountAsync(ProductFilter.UndescribedPredicate, ct),
            await baseValue.CountAsync(PublicationCheck.ReadyNot, ct),
            await baseValue.CountAsync(ProductFilter.ManualPredicate, ct));

        var q = filter.Apply(Db.Products.AsNoTracking());
        q = Sorting == "change"
            ? q.OrderByDescending(u => u.UpdateDate).ThenByDescending(u => u.Id)
            : q.OrderBy(u => u.Slug).ThenBy(u => u.Id);
        var rows = q.Select(u => new Row
        {
            Id = u.Id,
            Name = u.Name,
            Marka = u.Marka,
            Slug = u.Slug,
            ManufacturerCode = u.ManufacturerCode,
            Category = u.Categories.Where(k => k.Primary).Select(k => k.Category.Name).FirstOrDefault(),
            Cover = u.Images.OrderBy(g => g.Order).ThenBy(g => g.Id).Select(g => g.Path).FirstOrDefault(),
            Active = u.Active,
            Temporary = u.Temporary,
            SalesType = u.SalesType,
            ShippingClass = u.ShippingClass,
            PrimaryVar = u.Categories.Any(k => k.Primary),
            PrimaryActive = u.Categories.Any(k => k.Primary && k.Category.Active),
            ImageCount = u.Images.Count,
            WithdrawalException = u.WithdrawalException,
            ExceptionJustification = u.ExceptionJustification,
            Update = u.UpdateDate,
        });
        List = await PagedList<Row>.CreateAsync(rows, SitePage, ct: ct);
        await DetailsFillAsync(List.Items, ct);
    }

    /// <summary>Variants of the page (price range, stock, ready to publish) and the last change, in a single query.</summary>
    async Task DetailsFillAsync(IReadOnlyList<Row> rows, CancellationToken ct)
    {
        if (rows.Count == 0) return;
        var ids = rows.Select(s => s.Id).ToList();

        var variants = (await Db.Variants.AsNoTracking().Where(v => ids.Contains(v.ProductId))
                .Select(v => new { v.ProductId, v.Active, v.GrossPrice, v.VatRate, v.StockStatus, v.StockCount, v.DeadlineDay, v.UpdateDate })
                .ToListAsync(ct))
            .ToLookup(v => v.ProductId);

        foreach (var s in rows)
        {
            var vs = variants[s.Id].ToList();
            var actives = vs.Where(v => v.Active).ToList();
            s.VariantCount = vs.Count;
            if (actives.Count > 0)
            {
                s.Lowest = actives.Min(v => v.GrossPrice);
                s.Highest = actives.Max(v => v.GrossPrice);
            }
            s.StockSummary = StockSummary(actives.Select(v => (v.StockStatus, v.StockCount, v.DeadlineDay)).ToList());
            s.Ready = PublicationCheck.Audit(new CheckInput(s.Name, s.SalesType, s.WithdrawalException, s.ExceptionJustification,
                s.PrimaryVar, s.PrimaryActive, s.ImageCount, 0,
                vs.Select(v => new CheckVariant(v.Active, v.GrossPrice, v.VatRate)).ToList(), PublicationCheck.MinWords, false)).Ready;

            s.LastChange = vs.Select(v => v.UpdateDate).Append(s.Update).Max();
        }
    }

    /// <summary>"In stock · 12 units", "Made to order · 21 days", "2 in stock, 1 made to order".</summary>
    public static string StockSummary(IReadOnlyList<(StockStatus Status, int? Quantity, int? Deadline)> actives)
    {
        if (actives.Count == 0) return "No active variants";
        if (actives.Select(x => x.Status).Distinct().Count() > 1)
            return string.Join(", ", actives.GroupBy(x => x.Status).OrderBy(g => g.Key)
                .Select(g => $"{g.Count()} {StockLabel(g.Key).ToLowerInvariant()}"));
        var d = actives[0].Status;
        var quantity = actives.Sum(x => x.Quantity ?? 0);
        var deadline = actives.Select(x => x.Deadline).OfType<int>().DefaultIfEmpty().Max();
        return d switch
        {
            StockStatus.InStock when actives.Any(x => x.Quantity is not null) => $"In stock · {quantity} units",
            StockStatus.MadeToOrder when deadline > 0 => $"Made to order · {deadline} days",
            _ => StockLabel(d),
        };
    }

    public static string StockLabel(StockStatus d) => d switch
    {
        StockStatus.InStock => "In stock",
        StockStatus.MadeToOrder => "Made to order",
        _ => "Sold out",
    };

    /// <summary>Labeled list for category pickers ("Parent › Child"), ordered by order, then name.</summary>
    public static async Task<IReadOnlyList<CategoryOption>> CategoryOptionsAsync(CommerceDb db, CancellationToken ct = default)
    {
        var all = await db.Categories.AsNoTracking().OrderBy(k => k.Order).ThenBy(k => k.Name)
            .Select(k => new { k.Id, k.Name, k.ParentId, k.Active }).ToListAsync(ct);
        var names = all.ToDictionary(k => k.Id, k => (k.Name, k.ParentId));
        string Label(int id)
        {
            var parts = new List<string>();
            for (int? i = id; i is { } x && parts.Count < 5 && names.TryGetValue(x, out var k); i = k.ParentId) parts.Insert(0, k.Name);
            return string.Join(" › ", parts);
        }
        return all.Select(k => new CategoryOption(k.Id, Label(k.Id), k.Active)).ToList();
    }

    /// <summary>Status label and CSS class: Inactive / Temporary / Published.</summary>
    public static (string Text, string Class) Status(bool active, bool temporary) =>
        !active ? ("Inactive", "p-tag") : temporary ? ("Temporary", "p-tag p-tag--warn") : ("Published", "p-tag p-tag--ok");

    public static string PriceRange(Row s) => s.Lowest is not { } a ? "—"
        : s.Highest is { } b && b != a ? $"{MoneyMath.Show(a)} – {MoneyMath.Show(b)}" : MoneyMath.Show(a);
}
