using Microsoft.AspNetCore.Http.Extensions;
using Microsoft.EntityFrameworkCore;

namespace CommerceBackend.Web.Infrastructure.Panel;

/// <summary>
/// Real (database-side) pagination: lists reach the whole volume (2042 products, 7745 variants), and per page only that page's
/// rows are read. Drawn in the view with the _Pagination partial. The sort must be given in the query (otherwise pages drift).
/// </summary>
public sealed class PagedList<T>
{
    public required IReadOnlyList<T> Items { get; init; }
    public required PageInfo Info { get; init; }

    /// <summary>Page starts at 1; an out-of-range page is pulled to the nearest valid page.</summary>
    public static async Task<PagedList<T>> CreateAsync(IQueryable<T> query, int page, int size = PageInfo.DefaultSize,
        CancellationToken ct = default)
    {
        size = Math.Clamp(size, 1, PageInfo.MaxSize);
        var total = await query.CountAsync(ct);
        var info = new PageInfo(page, size, total);
        var items = total == 0 ? [] : await query.Skip((info.SitePage - 1) * size).Take(size).ToListAsync(ct);
        return new PagedList<T> { Items = items, Info = info };
    }
}

/// <summary>Page number, size and total; page range calculations for the view.</summary>
public sealed record PageInfo
{
    public const int DefaultSize = 50;
    public const int MaxSize = 200;

    public PageInfo(int page, int size, int total)
    {
        Size = Math.Max(1, size);
        Total = Math.Max(0, total);
        PageCount = Math.Max(1, (Total + Size - 1) / Size);
        SitePage = Math.Clamp(page, 1, PageCount);
    }

    public int SitePage { get; }
    public int Size { get; }
    public int Total { get; }
    public int PageCount { get; }
    /// <summary>The order of the first and last row on this page (from 1; 0 for an empty list).</summary>
    public int First => Total == 0 ? 0 : (SitePage - 1) * Size + 1;
    public int Last => Math.Min(SitePage * Size, Total);

    /// <summary>Page numbers to show; null marks where "…" goes (1 … 4 5 6 … 41).</summary>
    public IReadOnlyList<int?> Numbers(int neighbor = 2)
    {
        var list = new List<int?>();
        for (var i = 1; i <= PageCount; i++)
        {
            if (i == 1 || i == PageCount || Math.Abs(i - SitePage) <= neighbor) list.Add(i);
            else if (list[^1] is not null) list.Add(null);
        }
        return list;
    }
}

/// <summary>Filter chip: label, quantity (if any), the address to go to when clicked, whether selected.</summary>
public sealed record FilterChip(string Label, string Address, bool Selected, int? Quantity = null);

/// <summary>
/// List addresses: a new address made by changing or removing one parameter in the current query string. When a filter changes
/// the page number is dropped (so page 7 after a filter does not show an empty list).
/// </summary>
public static class ListAddress
{
    public const string PageParameter = "page";

    /// <summary>Writes the parameter (removes it if the value is empty); drops the page parameter.</summary>
    public static string Change(HttpRequest request, string key, string? value) =>
        Setup(request, key, value, pageKeep: false);

    /// <summary>Changes only the page number; filters are preserved.</summary>
    public static string SitePage(HttpRequest request, int page) =>
        Setup(request, PageParameter, page <= 1 ? null : page.ToString(System.Globalization.CultureInfo.InvariantCulture), pageKeep: true);

    /// <summary>
    /// Filter chip. If the value is null it is the "All" chip: selected when the parameter is absent, and clicking it removes the parameter. A chip with a value
    /// removes the filter when clicked while selected, otherwise applies it.
    /// </summary>
    public static FilterChip Chip(HttpRequest request, string key, string? value, string label, int? quantity = null)
    {
        var existing = request.Query[key].ToString();
        var selected = value is null ? existing.Length == 0 : string.Equals(existing, value, StringComparison.Ordinal);
        return new FilterChip(label, Change(request, key, value is null || selected ? null : value), selected, quantity);
    }

    static string Setup(HttpRequest request, string key, string? value, bool pageKeep)
    {
        var q = new QueryBuilder();
        foreach (var (k, v) in request.Query)
        {
            if (k == key || (!pageKeep && k == PageParameter)) continue;
            foreach (var d in v) if (!string.IsNullOrEmpty(d)) q.Add(k, d);
        }
        if (!string.IsNullOrEmpty(value)) q.Add(key, value);
        return request.PathBase + request.Path + q.ToQueryString();
    }
}
