using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using CommerceBackend.Web.Shared;
using CommerceBackend.Web.Pages.Admin.Products;
using CommerceBackend.Web.Data;
using Microsoft.AspNetCore.Http.Extensions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;

namespace CommerceBackend.Web.Pages.Admin;

/// <summary>
/// Product selection for a bulk operation. It comes from the product list in one of two forms:
///   scope=selected&amp;id=1&amp;id=2...   the checked rows (at most MaxSelected products);
///   scope=filter&amp;(ProductFilter names)  every product matching the filter. The set is queried again at each step
///                                        (preview, apply); if it changed in between, the fingerprint no longer matches and nothing is written.
/// </summary>
public sealed class BulkSelection
{
    public const int MaxSelected = 1000;

    static readonly CultureInfo Tr = CultureInfo.GetCultureInfo("tr-TR");

    public static readonly BulkSelection Empty = new();

    /// <summary>"selected", "filter" or null (no selection).</summary>
    public string? Scope { get; private init; }
    public IReadOnlyList<int> Ids { get; private init; } = [];
    public ProductFilter Filter { get; private init; } = new();
    /// <summary>Why the selection could not be read (for example no row is checked).</summary>
    public string? Error { get; private init; }

    public bool Var => Error is null && (IsFilter || (Scope == "selected" && Ids.Count > 0));
    public bool IsFilter => Scope == "filter";

    public static BulkSelection Read(IQueryCollection q)
    {
        var scope = q["scope"].ToString();
        if (scope == "filter") return new BulkSelection { Scope = scope, Filter = ProductFilter.Read(q) };
        if (scope != "selected") return Empty;

        var ids = new List<int>();
        foreach (var d in q["id"])
            if (int.TryParse(d, NumberStyles.None, CultureInfo.InvariantCulture, out var id) && id > 0) ids.Add(id);
        ids = ids.Distinct().ToList();
        if (ids.Count == 0)
            return new BulkSelection { Scope = scope, Error = "No product selected: check at least one row in the product list." };
        if (ids.Count > MaxSelected)
            return new BulkSelection
            {
                Scope = scope,
                Error = $"At most {MaxSelected.ToString("N0", Tr)} products can be selected. For more, filter the product list and use " +
                       "the bulk operation button for all matching products.",
            };
        return new BulkSelection { Scope = scope, Ids = ids };
    }

    /// <summary>The selection as a query string (hidden form fields and addresses).</summary>
    public IEnumerable<KeyValuePair<string, string>> Parameters()
    {
        if (Scope is null) yield break;
        yield return new("scope", Scope);
        if (IsFilter)
            foreach (var p in Filter.Parameters()) yield return p;
        else
            foreach (var id in Ids) yield return new("id", id.ToString(CultureInfo.InvariantCulture));
    }

    public string Address(string path = "/admin/bulk") => path + new QueryBuilder(Parameters()).ToQueryString();

    /// <summary>The selected products (tracked query: the operation modifies them).</summary>
    public IQueryable<Product> Products(CommerceDb db)
    {
        if (IsFilter) return Filter.Apply(db.Products);
        var ids = Ids.ToList();
        return db.Products.Where(u => ids.Contains(u.Id));
    }
}

/// <summary>
/// Bulk operation form. Fields are read as text (amounts in Turkish format: AmountText) and options by name. In the query
/// string they carry the "Operation." prefix so they do not clash with the product filter names (category, stock, sales).
/// </summary>
public sealed class BulkOperationInput
{
    /// <summary>price, stock, category, publish-take, inactive-take, sales-type, shipping-class or swatch.</summary>
    public string? Type { get; set; }

    // Price
    /// <summary>increase or decrease.</summary>
    public string? Direction { get; set; }
    /// <summary>percent or amount.</summary>
    public string? Unit { get; set; }
    public string? Value { get; set; }
    public bool FullLira { get; set; }

    // Stock and lead time
    /// <summary>Empty means leave unchanged; otherwise a StockStatus name.</summary>
    public string? StockStatus { get; set; }
    /// <summary>Empty means leave unchanged; "assign" uses DeadlineDay; "empty" clears it.</summary>
    public string? Deadline { get; set; }
    public string? DeadlineDay { get; set; }

    // Category
    /// <summary>add, remove or primary.</summary>
    public string? CategoryOperation { get; set; }
    public int? CategoryId { get; set; }

    // Unpublish
    /// <summary>primary (each product's primary category), products (/products) or address (TargetAddress).</summary>
    public string? Target { get; set; }
    public string? TargetAddress { get; set; }

    // Sales type, shipping class
    public string? SalesType { get; set; }
    public string? ShippingClass { get; set; }

    // Swatch
    public int? ColorGroupId { get; set; }
    public bool Required { get; set; }

    /// <summary>The form as a query string (preview address; the apply form posts to it).</summary>
    public IEnumerable<KeyValuePair<string, string>> Parameters()
    {
        const string o = "Operation.";
        static string S(int x) => x.ToString(CultureInfo.InvariantCulture);
        if (Type is { Length: > 0 }) yield return new(o + nameof(Type), Type);
        if (Direction is { Length: > 0 }) yield return new(o + nameof(Direction), Direction);
        if (Unit is { Length: > 0 }) yield return new(o + nameof(Unit), Unit);
        if (Value is { Length: > 0 }) yield return new(o + nameof(Value), Value);
        if (FullLira) yield return new(o + nameof(FullLira), "true");
        if (StockStatus is { Length: > 0 }) yield return new(o + nameof(StockStatus), StockStatus);
        if (Deadline is { Length: > 0 }) yield return new(o + nameof(Deadline), Deadline);
        if (DeadlineDay is { Length: > 0 }) yield return new(o + nameof(DeadlineDay), DeadlineDay);
        if (CategoryOperation is { Length: > 0 }) yield return new(o + nameof(CategoryOperation), CategoryOperation);
        if (CategoryId is { } k) yield return new(o + nameof(CategoryId), S(k));
        if (Target is { Length: > 0 }) yield return new(o + nameof(Target), Target);
        if (TargetAddress is { Length: > 0 }) yield return new(o + nameof(TargetAddress), TargetAddress);
        if (SalesType is { Length: > 0 }) yield return new(o + nameof(SalesType), SalesType);
        if (ShippingClass is { Length: > 0 }) yield return new(o + nameof(ShippingClass), ShippingClass);
        if (ColorGroupId is { } g) yield return new(o + nameof(ColorGroupId), S(g));
        if (Required) yield return new(o + nameof(Required), "true");
    }
}

/// <summary>One preview row: which field of which product (and variant) goes from old to new. Price rows also carry the numbers.</summary>
public sealed record BulkRow(int ProductId, string Product, string? Record, string Field, string Old, string New,
    decimal? OldAmount = null, decimal? NewAmount = null)
{
    public decimal? Difference => NewAmount - OldAmount;
    /// <summary>Percent change (only when the old amount is above 0).</summary>
    public decimal? Ratio => OldAmount is > 0 && NewAmount is { } y ? (y - OldAmount.Value) / OldAmount.Value * 100m : null;
}

/// <summary>A product left out of the operation by a rule, with the reason (reported, nothing changes).</summary>
public sealed record BulkSkipped(int ProductId, string Product, string Reason);

/// <summary>
/// Preview of a bulk operation plus a digest of the pending changes. The same calculation runs for preview and apply;
/// if the Fingerprint (SHA-256 of the pending changes) differs, nothing is applied.
/// </summary>
public sealed class BulkPlan
{
    public required string Summary { get; init; }
    /// <summary>All change rows, in product order (slug), variants in their own order.</summary>
    public required IReadOnlyList<BulkRow> Rows { get; init; }
    public required IReadOnlyList<BulkSkipped> Skipped { get; init; }
    public required IReadOnlyList<string> Notes { get; init; }
    /// <summary>Variants caught by the median rule (PriceAudit); when not empty, apply needs an extra confirmation.</summary>
    public required IReadOnlyList<string> LowPrices { get; init; }
    public int SelectedProduct { get; init; }
    public int AffectedProduct { get; init; }
    /// <summary>Changed variant count (filled only for variant-level operations).</summary>
    public int AffectedVariant { get; init; }
    public int UnchangedProduct { get; init; }
    public decimal? AverageChange { get; init; }
    public decimal? MaxRatio { get; init; }
    public required IReadOnlyList<BulkRow> Largest { get; init; }
    public required string Fingerprint { get; init; }

    public bool Empty => Rows.Count == 0;

    /// <summary>When a change exceeds 25% or more than 500 products are affected, the user must type "CONFIRM" to apply.</summary>
    public bool ConfirmationMustBeTyped => AffectedProduct > BulkOperation.ConfirmationProductLimit || MaxRatio > BulkOperation.ConfirmationPercentLimit;
}

/// <summary>
/// Bulk operations: price (percent or amount, increase or decrease, optional whole-lira rounding), stock status and lead
/// time, add to / remove from / make primary category, publish, unpublish, sales type, shipping class, swatch group binding.
/// Rules:
///   - Only the target field is written: entities are loaded and only that field changes, so SaveChanges updates only the
///     changed columns. The primary category changes only on "make primary"; removing a product's primary category is skipped.
///   - A changed variant or child row also advances the product version (UpdateDate), so an open edit form for that product
///     does not overwrite the change and gets a conflict instead.
///   - Products that cannot be changed by rule (failing the publication check, or a change that would drop a published product
///     off the list) are skipped and reported; products already in the requested state count as unchanged.
///   - The calculation changes the context but does not save: preview clears the ChangeTracker; apply (one database
///     transaction) calls SaveChanges only if the fingerprint matches the preview.
/// </summary>
public static class BulkOperation
{
    public const int PreviewRow = 50;
    public const int MaxCount = 5;
    public const int ConfirmationProductLimit = 500;
    public const decimal ConfirmationPercentLimit = 25m;
    public const string ConfirmationText = "CONFIRM";

    public static readonly IReadOnlyList<(string Value, string Label)> Types =
    [
        ("price", "Price increase / decrease"),
        ("stock", "Stock status and deadline"),
        ("category", "Category"),
        ("publish-take", "Publish"),
        ("inactive-take", "Unpublish"),
        ("sales-type", "Sales type"),
        ("shipping-class", "Shipping class"),
        ("swatch", "Bind swatch group"),
    ];

    static readonly CultureInfo Tr = CultureInfo.GetCultureInfo("tr-TR");

    public static string SalesLabel(SalesType s) => s == Data.SalesType.Sales ? "For sale" : "Quote only";

    public static string ShippingLabel(ShippingClass k) => k switch
    {
        Data.ShippingClass.ShipsByCourier => "Ships with product",
        Data.ShippingClass.FreightRequired => "Freight required",
        _ => "Quote only",
    };

    /// <summary>Reads an enum by name; numeric input (for example "7") is rejected.</summary>
    internal static bool EnumRead<T>(string? s, out T value) where T : struct, Enum
    {
        value = default;
        return s is { Length: > 0 } && !int.TryParse(s, out _) && Enum.TryParse(s, ignoreCase: false, out value) && Enum.IsDefined(value);
    }

    /// <summary>One-line description of the operation ("price 5% increase (whole lira)", "add to category: Desks").</summary>
    public static async Task<string> SummaryAsync(CommerceDb db, BulkOperationInput g, CancellationToken ct = default)
    {
        switch (g.Type)
        {
            case "price":
            {
                var value = AmountText.TryRead(g.Value, out var d) ? d : 0;
                var quantity = g.Unit == "percent" ? AmountText.Ratio(value) + "%" : MoneyMath.Show(value);
                return $"price {quantity} {(g.Direction == "decrease" ? "decrease" : "increase")}{(g.FullLira ? " (whole lira)" : "")}";
            }
            case "stock":
            {
                var parts = new List<string>();
                if (EnumRead<StockStatus>(g.StockStatus, out var sd)) parts.Add("stock status " + ProductListModel.StockLabel(sd));
                if (g.Deadline == "assign") parts.Add($"lead time {g.DeadlineDay} days");
                if (g.Deadline == "empty") parts.Add("lead time cleared");
                return parts.Count > 0 ? string.Join(", ", parts) : "stock";
            }
            case "category":
            {
                var name = g.CategoryId is { } k ? await db.Categories.AsNoTracking().Where(x => x.Id == k).Select(x => x.Name).SingleOrDefaultAsync(ct) : null;
                var operation = g.CategoryOperation switch { "remove" => "remove from category", "primary" => "make primary category", _ => "add to category" };
                return $"{operation}: {name ?? "?"}";
            }
            case "publish-take": return "publish";
            case "inactive-take": return "unpublish";
            case "sales-type": return "sales type: " + (EnumRead<SalesType>(g.SalesType, out var s) ? SalesLabel(s) : "?");
            case "shipping-class": return "shipping class: " + (EnumRead<ShippingClass>(g.ShippingClass, out var kg) ? ShippingLabel(kg) : "?");
            case "swatch":
            {
                var name = g.ColorGroupId is { } r ? await db.ColorGroups.AsNoTracking().Where(x => x.Id == r).Select(x => x.Name).SingleOrDefaultAsync(ct) : null;
                return $"bind swatch group: {name ?? "?"}";
            }
            default: return "bulk operation";
        }
    }

    /// <summary>
    /// Applies the operation to the tracked entities and returns the preview (does not save). On a rule violation (unreadable
    /// value, a variant price falling below zero) it returns an error and no product changes. The caller clears the
    /// ChangeTracker (preview) or calls SaveChanges (apply).
    /// </summary>
    public static async Task<(BulkPlan? Plan, string? Error)> ScheduleAsync(CommerceDb db, BulkSelection selection, BulkOperationInput g,
        CancellationToken ct = default)
    {
        if (!selection.Var) return (null, selection.Error ?? "First select products in the product list.");
        var p = new Scheduler(db, selection, ct);
        var error = g.Type switch
        {
            "price" => await p.PriceAsync(g),
            "stock" => await p.StockAsync(g),
            "category" => await p.CategoryAsync(g),
            "publish-take" => await p.PublishTakeAsync(),
            "inactive-take" => await p.InactiveTakeAsync(g),
            "sales-type" => await p.SalesTypeAsync(g),
            "shipping-class" => await p.ShippingClassAsync(g),
            "swatch" => await p.SwatchAsync(g),
            null or "" => "Choose the operation to perform.",
            _ => "Unknown operation.",
        };
        if (error is not null)
        {
            db.ChangeTracker.Clear();
            return (null, error);
        }
        return (await p.FinishAsync(await SummaryAsync(db, g, ct)), null);
    }

    /// <summary>Calculation for one operation: rows, skipped items and counts accumulate here.</summary>
    sealed class Scheduler(CommerceDb db, BulkSelection selection, CancellationToken ct)
    {
        readonly List<BulkRow> rows = [];
        readonly List<BulkSkipped> skipped = [];
        readonly List<string> notes = [];
        readonly List<string> lowPrices = [];
        readonly HashSet<int> affected = [];
        readonly Dictionary<int, int> order = [];
        readonly Dictionary<int, Product> products = [];
        /// <summary>Redirects already reported as rows (old path); not reported again in the final scan.</summary>
        readonly HashSet<string> reportedRedirect = new(StringComparer.Ordinal);
        int selected, variant, unchanged;

        /// <summary>The selected products ordered by slug, with the requested child rows loaded (split queries).</summary>
        async Task<List<Product>> UploadAsync(Func<IQueryable<Product>, IQueryable<Product>> add)
        {
            var list = await add(selection.Products(db)).AsSplitQuery().OrderBy(u => u.Slug).ThenBy(u => u.Id).ToListAsync(ct);
            selected = list.Count;
            for (var i = 0; i < list.Count; i++)
            {
                order[list[i].Id] = i;
                products[list[i].Id] = list[i];
            }
            return list;
        }

        /// <summary>Child rows the publication check reads (PublicationCheck.Audit).</summary>
        static IQueryable<Product> CheckFor(IQueryable<Product> q) =>
            q.Include(u => u.Categories).ThenInclude(k => k.Category).Include(u => u.Variants).Include(u => u.Images);

        static IEnumerable<ProductVariant> Sorted(IEnumerable<ProductVariant> v) => v.OrderBy(x => x.Order).ThenBy(x => x.Id);

        static string VariantLabel(ProductVariant v) =>
            (v.StockCode is { Length: > 0 } k ? $"{v.Name} ({k})" : v.Name) + (v.Active ? "" : " · inactive");

        void Row(Product u, string? record, string field, string old, string newValue, decimal? oldAmount = null, decimal? newAmount = null) =>
            rows.Add(new BulkRow(u.Id, u.Name, record, field, old, newValue, oldAmount, newAmount));

        void Skip(Product u, string reason) => skipped.Add(new BulkSkipped(u.Id, u.Name, reason));

        /// <summary>
        /// Marks the product as changed by this operation. The version advances too, so an open edit form conflicts.
        /// CommerceDb pulls the stamp to the time of the save.
        /// </summary>
        void Affect(Product u)
        {
            if (affected.Add(u.Id)) u.UpdateDate = DateTime.UtcNow;
        }

        public async Task<string?> PriceAsync(BulkOperationInput g)
        {
            bool increase;
            switch (g.Direction)
            {
                case "increase": increase = true; break;
                case "decrease": increase = false; break;
                default: return "Choose whether the price goes up or down.";
            }
            bool percent;
            switch (g.Unit)
            {
                case "percent": percent = true; break;
                case "amount": percent = false; break;
                default: return "Choose whether the change is a percent or an amount.";
            }
            if (!AmountText.TryRead(g.Value, out var d) || d <= 0)
                return percent ? "Enter the percent as a number above 0 (for example 5 or 7,5)." : "Enter an amount above 0 (for example 250 or 1.250,00).";
            if (percent && increase && d > 1000) return "An increase can be at most 1000%.";
            if (percent && !increase && d >= 100) return "A decrease must be below 100%.";
            if (!percent && d > 100_000_000m) return "The amount is too large.";
            if (!percent && MoneyMath.Round(d) != d) return "The amount can have at most two decimal places.";
            var change = increase ? d : -d;

            var list = await UploadAsync(q => q.Include(u => u.Variants));
            int priceless = 0, belowZero = 0;
            var samples = new List<string>();
            foreach (var u in list)
            {
                var changed = new HashSet<ProductVariant>();
                foreach (var v in Sorted(u.Variants))
                {
                    var old = v.GrossPrice;
                    if (old <= 0)
                    {
                        priceless++;
                        continue;
                    }
                    var newValue = percent ? MoneyMath.PercentAdd(old, change) : MoneyMath.Round(old + change);
                    if (g.FullLira) newValue = MoneyMath.FullLira(newValue);
                    if (newValue <= 0)
                    {
                        belowZero++;
                        if (samples.Count < 3) samples.Add($"{u.Name} / {v.Name} {MoneyMath.Show(old)}");
                        continue;
                    }
                    if (newValue == old) continue;
                    v.GrossPrice = newValue;
                    changed.Add(v);
                    Row(u, VariantLabel(v), "Price (VAT included)", MoneyMath.Show(old), MoneyMath.Show(newValue), old, newValue);
                }
                if (changed.Count == 0)
                {
                    unchanged++;
                    continue;
                }
                variant += changed.Count;
                Affect(u);
                LowPriceAudit(u, changed);
            }

            if (belowZero > 0)
                return $"This operation would bring the price of {belowZero.ToString("N0", Tr)} variants to 0 or below; no price was changed. " +
                       $"Examples: {string.Join("; ", samples)}. Use a smaller amount or remove these products from the selection.";
            if (priceless > 0) notes.Add($"{priceless.ToString("N0", Tr)} variants with price 0 (quote only or no price entered) are left unchanged.");
            return null;
        }

        /// <summary>Warns when a changed active variant ends up below half the median price of the product's other active variants.</summary>
        void LowPriceAudit(Product u, HashSet<ProductVariant> changed)
        {
            var actives = Sorted(u.Variants).Where(v => v.Active).ToList();
            var lows = PriceAudit.Find(actives.Select(v => (v.Name, v.GrossPrice)).ToList(),
                actives.Select((v, i) => (v, i)).Where(x => changed.Contains(x.v)).Select(x => x.i));
            foreach (var x in lows) lowPrices.Add($"{u.Name}: {PriceAudit.Message([x])}");
        }

        public async Task<string?> StockAsync(BulkOperationInput g)
        {
            StockStatus? status = null;
            if (g.StockStatus is { Length: > 0 })
            {
                if (!EnumRead<StockStatus>(g.StockStatus, out var sd)) return "Could not read the stock status.";
                status = sd;
            }
            var deadlineChanges = false;
            int? deadline = null;
            switch (g.Deadline)
            {
                case null or "":
                    break;
                case "assign":
                    if (!int.TryParse(g.DeadlineDay?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var day) || day > 3650)
                        return "Enter the lead time as a number of days between 0 and 3650.";
                    deadlineChanges = true;
                    deadline = day;
                    break;
                case "empty":
                    deadlineChanges = true;
                    break;
                default:
                    return "Could not read the lead time option.";
            }
            if (status is null && !deadlineChanges)
                return "Choose a stock status or a lead time; with both on \"leave unchanged\" there is nothing to do.";

            var list = await UploadAsync(q => q.Include(u => u.Variants));
            foreach (var u in list)
            {
                var changed = 0;
                foreach (var v in Sorted(u.Variants))
                {
                    var bu = false;
                    if (status is { } newStatus && v.StockStatus != newStatus)
                    {
                        Row(u, VariantLabel(v), "Stock status", ProductListModel.StockLabel(v.StockStatus), ProductListModel.StockLabel(newStatus));
                        v.StockStatus = newStatus;
                        bu = true;
                    }
                    if (deadlineChanges && v.DeadlineDay != deadline)
                    {
                        Row(u, VariantLabel(v), "Lead time (days)", v.DeadlineDay?.ToString(Tr) ?? "—", deadline?.ToString(Tr) ?? "—");
                        v.DeadlineDay = deadline;
                        bu = true;
                    }
                    if (bu) changed++;
                }
                if (changed == 0)
                {
                    unchanged++;
                    continue;
                }
                variant += changed;
                Affect(u);
            }
            return null;
        }

        public async Task<string?> CategoryAsync(BulkOperationInput g)
        {
            if (g.CategoryOperation is not ("add" or "remove" or "primary")) return "Choose add, remove or make primary.";
            if (g.CategoryId is not { } kid) return "Choose a category.";
            var kat = await db.Categories.AsNoTracking().SingleOrDefaultAsync(k => k.Id == kid, ct);
            if (kat is null) return "Category not found.";
            if (g.CategoryOperation == "primary" && !kat.Active)
                return $"Category \"{kat.Name}\" is inactive, so products made primary in it would not be ready to publish. Activate the category on the Categories page first.";

            var list = await UploadAsync(q => q.Include(u => u.Categories).ThenInclude(k => k.Category));
            // A new link goes to the end of the category when it is manually ordered; otherwise order stays 0 and name order applies.
            var maxOrder = await db.ProductCategories.Where(x => x.CategoryId == kid).MaxAsync(x => (int?)x.Order, ct) ?? 0;
            int NextOrder() => maxOrder > 0 ? ++maxOrder : 0;

            foreach (var u in list)
            {
                var existing = u.Categories.FirstOrDefault(k => k.CategoryId == kid);
                var names = u.Categories.OrderByDescending(k => k.Primary).ThenBy(k => k.Category.Name, StringComparer.Create(Tr, false))
                    .Select(k => k.Category.Name).ToList();
                switch (g.CategoryOperation)
                {
                    case "add":
                        if (existing is not null)
                        {
                            unchanged++;
                            continue;
                        }
                        u.Categories.Add(new ProductCategory { ProductId = u.Id, CategoryId = kid, Primary = false, Order = NextOrder() });
                        Row(u, null, "Categories", List(names), List([.. names, kat.Name]));
                        break;

                    case "remove":
                        if (existing is null)
                        {
                            unchanged++;
                            continue;
                        }
                        if (existing.Primary)
                        {
                            Skip(u, $"\"{kat.Name}\" is this product's primary category; make another category primary first.");
                            continue;
                        }
                        db.ProductCategories.Remove(existing);
                        Row(u, null, "Categories", List(names), List(names.Where(a => a != kat.Name)));
                        break;

                    default: // primary
                        if (existing?.Primary == true)
                        {
                            unchanged++;
                            continue;
                        }
                        var oldPrimary = u.Categories.Where(k => k.Primary).ToList();
                        foreach (var b in oldPrimary) b.Primary = false;
                        if (existing is null)
                            u.Categories.Add(new ProductCategory { ProductId = u.Id, CategoryId = kid, Primary = true, Order = NextOrder() });
                        else
                            existing.Primary = true;
                        Row(u, null, "Primary category", oldPrimary.Count > 0 ? oldPrimary[0].Category.Name : "—",
                            kat.Name + (existing is null ? " (also added to the category)" : ""));
                        break;
                }
                Affect(u);
            }
            return null;
        }

        static string List(IEnumerable<string> names) => names.Any() ? string.Join(", ", names) : "—";

        static string Status(Product u) => ProductListModel.Status(u.Active, u.Temporary).Text;

        public async Task<string?> PublishTakeAsync()
        {
            var list = await UploadAsync(CheckFor);
            foreach (var u in list)
            {
                if (u.Active && !u.Temporary)
                {
                    unchanged++;
                    continue;
                }
                var k = PublicationCheck.Audit(u);
                if (!k.Ready)
                {
                    Skip(u, "Failed the publication check: " + string.Join("; ", k.Blocks.Select(m => m.Text)) + ".");
                    continue;
                }
                var old = Status(u);
                await ProductPublish.PublishTakeAsync(db, u, ct);
                Row(u, null, "Status", old, "Published");
                Affect(u);
            }
            return null;
        }

        public async Task<string?> InactiveTakeAsync(BulkOperationInput g)
        {
            if (g.Target is not ("primary" or "products" or "address")) return "Choose where the addresses of unpublished products should redirect.";
            if (g.Target == "address" && ProductPublish.TargetError(g.TargetAddress, "") is { } addressError) return addressError;

            var list = await UploadAsync(q => q.Include(u => u.Categories).ThenInclude(k => k.Category));
            foreach (var u in list)
            {
                if (!u.Active)
                {
                    unchanged++;
                    continue;
                }
                var primary = u.Categories.FirstOrDefault(k => k.Primary)?.Category;
                var target = g.Target switch
                {
                    "address" => g.TargetAddress!.Trim(),
                    "primary" when primary is { Active: true } => "/products/" + primary.Slug,
                    _ => "/products",
                };
                var old = Status(u);
                if (await ProductPublish.InactiveTakeAsync(db, u, target, ct) is { } error)
                {
                    Skip(u, error);
                    continue;
                }
                var path = ProductPublish.ProductPath(u.Slug);
                reportedRedirect.Add(path);
                Row(u, null, "Status", old, "Inactive");
                Row(u, null, "Address", path, target + " (301)");
                Affect(u);
            }
            return null;
        }

        public async Task<string?> SalesTypeAsync(BulkOperationInput g)
        {
            if (!EnumRead<SalesType>(g.SalesType, out var newValue)) return "Choose a sales type.";
            var list = await UploadAsync(CheckFor);
            foreach (var u in list)
            {
                if (u.SalesType == newValue)
                {
                    unchanged++;
                    continue;
                }
                var before = u.Active ? PublicationCheck.Audit(u) : null;
                var old = u.SalesType;
                u.SalesType = newValue;
                if (before is not null && PublicationCheck.NewBlocks(before, PublicationCheck.Audit(u)) is { Count: > 0 } blocks)
                {
                    u.SalesType = old;
                    Skip(u, "Would fail the publication check for a published product (" + string.Join("; ", blocks.Select(e => e.Text)) +
                            "). Fix what is missing first, or unpublish the product.");
                    continue;
                }
                Row(u, null, "Sales type", SalesLabel(old), SalesLabel(newValue));
                Affect(u);
            }
            return null;
        }

        public async Task<string?> ShippingClassAsync(BulkOperationInput g)
        {
            if (!EnumRead<ShippingClass>(g.ShippingClass, out var newValue)) return "Choose a shipping class.";
            var list = await UploadAsync(q => q);
            foreach (var u in list)
            {
                if (u.ShippingClass == newValue)
                {
                    unchanged++;
                    continue;
                }
                Row(u, null, "Shipping class", ShippingLabel(u.ShippingClass), ShippingLabel(newValue));
                u.ShippingClass = newValue;
                Affect(u);
            }
            return null;
        }

        public async Task<string?> SwatchAsync(BulkOperationInput g)
        {
            if (g.ColorGroupId is not { } gid) return "Choose a swatch group.";
            var group = await db.ColorGroups.AsNoTracking().Include(x => x.Colors).SingleOrDefaultAsync(x => x.Id == gid, ct);
            if (group is null) return "Swatch group not found.";
            if (!group.Active) return $"Group \"{group.Name}\" is inactive; activate it on the Swatches page first.";
            var colors = group.Colors.Where(r => r.Active).OrderBy(r => r.Order).ThenBy(r => r.Name, StringComparer.Create(Tr, false)).ToList();
            if (colors.Count == 0) return $"Group \"{group.Name}\" has no active colors.";

            var list = await UploadAsync(q => q.Include(u => u.ColorOptions));
            foreach (var u in list)
            {
                var existing = u.ColorOptions.Select(r => r.ColorId).ToHashSet();
                var missing = colors.Where(r => !existing.Contains(r.Id)).ToList();
                if (missing.Count == 0)
                {
                    unchanged++;
                    continue;
                }
                // If the group is already bound, new colors take its required flag so the group stays consistent.
                var ingroup = u.ColorOptions.Where(r => r.ColorGroupId == gid).ToList();
                var required = ingroup.Count > 0 ? ingroup[0].Required : g.Required;
                foreach (var r in missing)
                    u.ColorOptions.Add(new ProductColorOption { ProductId = u.Id, ColorGroupId = gid, ColorId = r.Id, Required = required, Default = false, PriceDifference = 0 });
                var names = string.Join(", ", missing.Select(r => r.SwatchCode is { Length: > 0 } code ? $"{r.Name} ({code})" : r.Name));
                Row(u, null, $"Swatch: {group.Name}",
                    ingroup.Count == 0 ? "not linked" : $"{ingroup.Count} colors",
                    $"{ingroup.Count + missing.Count} colors, {(required ? "required" : "optional")} (added: {names})");
                Affect(u);
            }
            return null;
        }

        /// <summary>
        /// Final scan: redirects written indirectly (for example manual redirects closed on publish) become rows; then
        /// the counts, the largest changes and the fingerprint.
        /// </summary>
        public async Task<BulkPlan> FinishAsync(string summary)
        {
            db.ChangeTracker.DetectChanges();
            await RedirectRowsAsync();

            var prices = rows.Where(s => s.OldAmount is not null && s.NewAmount is not null).ToList();
            var rates = prices.Select(s => s.Ratio).OfType<decimal>().ToList();
            var sorted = rows.Select((s, i) => (s, i)).OrderBy(x => order.GetValueOrDefault(x.s.ProductId, int.MaxValue)).ThenBy(x => x.i)
                .Select(x => x.s).ToList();
            return new BulkPlan
            {
                Summary = summary,
                Rows = sorted,
                Skipped = skipped.OrderBy(a => order.GetValueOrDefault(a.ProductId, int.MaxValue)).ToList(),
                Notes = notes,
                LowPrices = lowPrices,
                SelectedProduct = selected,
                AffectedProduct = affected.Count,
                AffectedVariant = variant,
                UnchangedProduct = unchanged,
                AverageChange = rates.Count > 0 ? Math.Round(rates.Average(), 2) : null,
                MaxRatio = rates.Count > 0 ? rates.Max(x => Math.Abs(x)) : null,
                Largest = prices.OrderByDescending(s => Math.Abs(s.Difference!.Value)).ThenBy(s => order.GetValueOrDefault(s.ProductId))
                    .Take(MaxCount).ToList(),
                Fingerprint = ChangeFingerprint.Calculate(db),
            };
        }

        async Task RedirectRowsAsync()
        {
            var changed = db.ChangeTracker.Entries<Redirect>()
                .Where(e => e.State is EntityState.Added or EntityState.Modified && !reportedRedirect.Contains(e.Entity.OldPath))
                .Select(e => e.Entity).ToList();
            if (changed.Count == 0) return;

            // The old path is a product's current or former path: look in the loaded products first, then in the slug history.
            var pathProduct = products.Values.ToDictionary(u => ProductPublish.ProductPath(u.Slug), u => u.Id, StringComparer.Ordinal);
            var unknown = changed.Where(y => !pathProduct.ContainsKey(y.OldPath) && y.OldPath.StartsWith("/product/", StringComparison.Ordinal))
                .Select(y => y.OldPath["/product/".Length..]).Distinct().ToList();
            if (unknown.Count > 0)
                foreach (var s in await db.SlugHistory.AsNoTracking().Where(x => unknown.Contains(x.OldSlug)).Select(x => new { x.OldSlug, x.ProductId }).ToListAsync(ct))
                    pathProduct.TryAdd(ProductPublish.ProductPath(s.OldSlug), s.ProductId);

            foreach (var y in changed.OrderBy(y => y.OldPath, StringComparer.Ordinal))
            {
                var productId = pathProduct.GetValueOrDefault(y.OldPath);
                var name = products.TryGetValue(productId, out var u) ? u.Name : "—";
                var old = db.Entry(y).State == EntityState.Added ? "did not exist" : $"{y.OldPath} → {y.NewPath}";
                rows.Add(new BulkRow(productId, name, null, "Redirect", old, y.Active ? $"{y.OldPath} → {y.NewPath}" : "closed"));
            }
        }
    }
}

/// <summary>
/// Digest (SHA-256, hex) of the pending changes in the context. It is computed at preview, comes back with the form, and is
/// recomputed at apply. If the two differ, the data changed in between and what would be applied is not what the preview
/// showed, so nothing is saved (bulk operation and CSV import). Time stamps and database-generated ids are not part of it.
/// </summary>
public static class ChangeFingerprint
{
    static readonly HashSet<string> Stamps = [nameof(ITimeStamped.CreationDate), nameof(ITimeStamped.UpdateDate)];

    public static string Calculate(CommerceDb db)
    {
        db.ChangeTracker.DetectChanges();
        var rows = new List<string>();
        foreach (var e in db.ChangeTracker.Entries())
        {
            var type = e.Metadata.ClrType.Name;
            switch (e.State)
            {
                case EntityState.Modified:
                    var key = Key(e.Metadata, p => e.Property(p.Name).OriginalValue);
                    foreach (var p in e.Properties)
                        if (p.IsModified && !Stamps.Contains(p.Metadata.Name) && !Equals(p.OriginalValue, p.CurrentValue))
                            rows.Add($"~|{type}|{key}|{p.Metadata.Name}|{Write(p.OriginalValue)}|{Write(p.CurrentValue)}");
                    break;
                case EntityState.Added:
                    rows.Add($"+|{type}|" + string.Join("|", e.Properties
                        .Where(p => !Stamps.Contains(p.Metadata.Name) && !(p.Metadata.IsPrimaryKey() && p.Metadata.ValueGenerated != ValueGenerated.Never))
                        .OrderBy(p => p.Metadata.Name, StringComparer.Ordinal)
                        .Select(p => p.Metadata.Name + "=" + Write(p.CurrentValue))));
                    break;
                case EntityState.Deleted:
                    rows.Add($"-|{type}|{Key(e.Metadata, p => e.Property(p.Name).OriginalValue)}");
                    break;
            }
        }
        rows.Sort(StringComparer.Ordinal);
        var summary = SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("\n", rows)));
        return Convert.ToHexStringLower(summary);
    }

    static string Key(IEntityType t, Func<IProperty, object?> value) =>
        string.Join(",", t.FindPrimaryKey()!.Properties.Select(p => Write(value(p))));

    static string Write(object? d) => d switch
    {
        null => "∅",
        DateTime t => t.Ticks.ToString(CultureInfo.InvariantCulture),
        decimal m => m.ToString("0.############################", CultureInfo.InvariantCulture),
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        _ => d.ToString() ?? "",
    };
}
