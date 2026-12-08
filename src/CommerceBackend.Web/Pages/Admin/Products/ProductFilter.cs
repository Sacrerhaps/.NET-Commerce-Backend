using System.Globalization;
using System.Linq.Expressions;
using CommerceBackend.Web.Shared;
using CommerceBackend.Web.Data;
using Microsoft.EntityFrameworkCore;

namespace CommerceBackend.Web.Pages.Admin.Products;

/// <summary>
/// Search and filters of the product list. Read from the query string and applied in the database. The list screen,
/// bulk operations ("all N products matching the filter") and the CSV export use this same class, so "matching the filter"
/// is the same set everywhere.
///
/// Query string (the list address and the selection form sent to bulk operations use the same names):
///   q           search in name, manufacturer code and stock code
///   category    category id (any category of the product)
///   status      published | temporary | inactive
///   sales       Sales | QuoteRequest            shipping  ShipsByCourier | FreightRequired | OnlyQuote
///   stock       InStock | MadeToOrder | SoldOut (at least one active variant in that state)
///   image=none  no images        description=none  empty description
///   ready=no    not ready to publish (PublicationCheck.Ready)      code=none  added manually (empty manufacturer code)
/// Bulk operation link: /admin/bulk?scope=selected&amp;id=1&amp;id=2... or /admin/bulk?scope=filter&amp;(these parameters).
/// </summary>
public sealed class ProductFilter
{
    public string? Q { get; init; }
    public int? Category { get; init; }
    public string? Status { get; init; }
    public SalesType? Sales { get; init; }
    public ShippingClass? Shipping { get; init; }
    public StockStatus? Stock { get; init; }
    public bool Imageless { get; init; }
    public bool Undescribed { get; init; }
    public bool ReadyNot { get; init; }
    public bool Manual { get; init; }

    public static readonly string[] Statuses = ["published", "temporary", "inactive"];

    /// <summary>Reads the query string; unrecognized values are ignored.</summary>
    public static ProductFilter Read(IQueryCollection s)
    {
        string? Take(string name) => s[name].ToString() is { Length: > 0 } v ? v.Trim() : null;
        // A numeric value (for example sales=7) is not accepted: names only.
        T? Select<T>(string name) where T : struct, Enum =>
            Take(name) is { } d && !int.TryParse(d, out _) && Enum.TryParse<T>(d, ignoreCase: true, out var e) && Enum.IsDefined(e) ? e : null;
        return new ProductFilter
        {
            Q = Take("q") is { } q ? q[..Math.Min(q.Length, 100)] : null,
            Category = int.TryParse(Take("category"), NumberStyles.None, CultureInfo.InvariantCulture, out var kat) ? kat : null,
            Status = Take("status") is { } d && Statuses.Contains(d) ? d : null,
            Sales = Select<SalesType>("sales"),
            Shipping = Select<ShippingClass>("shipping"),
            Stock = Select<StockStatus>("stock"),
            Imageless = Take("image") == "none",
            Undescribed = Take("description") == "none",
            ReadyNot = Take("ready") == "no",
            Manual = Take("code") == "none",
        };
    }

    /// <summary>The filter as query string parameters (hidden fields of the selection form, links).</summary>
    public IEnumerable<KeyValuePair<string, string>> Parameters()
    {
        if (Q is not null) yield return new("q", Q);
        if (Category is { } k) yield return new("category", k.ToString(CultureInfo.InvariantCulture));
        if (Status is not null) yield return new("status", Status);
        if (Sales is { } s) yield return new("sales", s.ToString());
        if (Shipping is { } kg) yield return new("shipping", kg.ToString());
        if (Stock is { } st) yield return new("stock", st.ToString());
        if (Imageless) yield return new("image", "none");
        if (Undescribed) yield return new("description", "none");
        if (ReadyNot) yield return new("ready", "no");
        if (Manual) yield return new("code", "none");
    }

    /// <summary>Search and dropdown filters (the chip counts are calculated on top of this).</summary>
    public IQueryable<Product> BaseApply(IQueryable<Product> q)
    {
        if (Q is not null) q = Search(q, Q);
        if (Category is { } k) q = q.Where(u => u.Categories.Any(x => x.CategoryId == k));
        if (Sales is { } s) q = q.Where(u => u.SalesType == s);
        if (Shipping is { } kg) q = q.Where(u => u.ShippingClass == kg);
        if (Stock is { } st) q = q.Where(u => u.Variants.Any(v => v.Active && v.StockStatus == st));
        return q;
    }

    /// <summary>All filters: the base filters plus status and marker chips.</summary>
    public IQueryable<Product> Apply(IQueryable<Product> q)
    {
        q = StatusApply(BaseApply(q), Status);
        if (Imageless) q = q.Where(ImagelessPredicate);
        if (Undescribed) q = q.Where(UndescribedPredicate);
        if (ReadyNot) q = q.Where(PublicationCheck.ReadyNot);
        if (Manual) q = q.Where(ManualPredicate);
        return q;
    }

    public static IQueryable<Product> StatusApply(IQueryable<Product> q, string? status) => status switch
    {
        "published" => q.Where(u => u.Active && !u.Temporary),
        "temporary" => q.Where(u => u.Active && u.Temporary),
        "inactive" => q.Where(u => !u.Active),
        _ => q,
    };

    public static readonly Expression<Func<Product, bool>> ImagelessPredicate = u => !u.Images.Any();
    public static readonly Expression<Func<Product, bool>> UndescribedPredicate = u => u.Description == null || u.Description == "";
    public static readonly Expression<Func<Product, bool>> ManualPredicate = u => u.ManufacturerCode == null;

    /// <summary>
    /// Search that ignores letter case and Turkish letters; any one of these is a match:
    ///   name: every word (in slug form) appears in the product address, or the name contains the text;
    ///   manufacturer code: by the Shared.ManufacturerCodes rule ("kiva01" matches "KIVA 01") the code contains it;
    ///   stock code: any variant's stock code contains the text.
    /// </summary>
    static IQueryable<Product> Search(IQueryable<Product> q, string text)
    {
        var pattern = "%" + LikeEscape(text) + "%";
        var code = ManufacturerCodes.Normalize(text);
        var words = SlugManufacturer.Generate(text).Split('-', StringSplitOptions.RemoveEmptyEntries);

        Expression<Func<Product, bool>> predicate = u => EF.Functions.Like(u.Name, pattern, "\\")
                                                 || u.Variants.Any(v => v.StockCode != null && EF.Functions.Like(v.StockCode, pattern, "\\"));
        if (code is not null)
            predicate = Predicate.Or(predicate, u => u.ManufacturerCode != null && u.ManufacturerCode.Contains(code));
        if (words.Length > 0 && words.Any(k => k.Length > 1))
        {
            Expression<Func<Product, bool>>? slug = null;
            foreach (var k in words)
            {
                Expression<Func<Product, bool>> part = u => u.Slug.Contains(k);
                slug = slug is null ? part : Predicate.And(slug, part);
            }
            predicate = Predicate.Or(predicate, slug!);
        }
        return q.Where(predicate);
    }

    static string LikeEscape(string s) => s.Replace("\\", "\\\\", StringComparison.Ordinal)
        .Replace("%", "\\%", StringComparison.Ordinal).Replace("_", "\\_", StringComparison.Ordinal).Replace("[", "\\[", StringComparison.Ordinal);
}

/// <summary>Combines two predicates that share a parameter into one predicate EF can translate.</summary>
static class Predicate
{
    public static Expression<Func<T, bool>> And<T>(Expression<Func<T, bool>> a, Expression<Func<T, bool>> b) =>
        Merge(a, b, Expression.AndAlso);

    public static Expression<Func<T, bool>> Or<T>(Expression<Func<T, bool>> a, Expression<Func<T, bool>> b) =>
        Merge(a, b, Expression.OrElse);

    static Expression<Func<T, bool>> Merge<T>(Expression<Func<T, bool>> a, Expression<Func<T, bool>> b,
        Func<Expression, Expression, BinaryExpression> operation)
    {
        var p = a.Parameters[0];
        var body = new Modifier(b.Parameters[0], p).Visit(b.Body);
        return Expression.Lambda<Func<T, bool>>(operation(a.Body, body), p);
    }

    sealed class Modifier(ParameterExpression old, ParameterExpression newValue) : ExpressionVisitor
    {
        protected override Expression VisitParameter(ParameterExpression node) => node == old ? newValue : node;
    }
}
