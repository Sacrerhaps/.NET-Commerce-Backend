using CommerceBackend.Web.Infrastructure;
using CommerceBackend.Web.Data;
using Microsoft.EntityFrameworkCore;

namespace CommerceBackend.Web.Pages.Admin;

/// <summary>Rules of the category tree: loop prevention, descendant lookup, sibling order.</summary>
public static class CategoryTree
{
    /// <summary>
    /// True if the category-to-parent map contains a loop (a category attached under itself or under one of its own
    /// descendants). A parent missing from the map counts as a root.
    /// </summary>
    public static bool LoopVar(IReadOnlyDictionary<int, int?> parent)
    {
        var clean = new HashSet<int>();
        foreach (var start in parent.Keys)
        {
            var path = new HashSet<int>();
            for (int? k = start; k is { } x && !clean.Contains(x); k = parent.GetValueOrDefault(x))
                if (!path.Add(x)) return true;
            clean.UnionWith(path);
        }
        return false;
    }

    /// <summary>All descendants of a category (excluding itself); the parent picker must not offer these or the category itself.</summary>
    public static HashSet<int> Subs(int id, IReadOnlyDictionary<int, int?> parent)
    {
        var children = parent.Where(x => x.Value is not null).ToLookup(x => x.Value!.Value, x => x.Key);
        var result = new HashSet<int>();
        var queue = new Queue<int>([id]);
        while (queue.TryDequeue(out var k))
            foreach (var c in children[k])
                if (result.Add(c)) queue.Enqueue(c);
        result.Remove(id);
        return result;
    }

    /// <summary>Order among siblings: Order, then name (Turkish collation), then id.</summary>
    public static IOrderedEnumerable<T> Sort<T>(IEnumerable<T> list, Func<T, int> order, Func<T, string> name, Func<T, int> id) =>
        list.OrderBy(order).ThenBy(name, StringComparer.Create(System.Globalization.CultureInfo.GetCultureInfo("tr-TR"), true)).ThenBy(id);
}

/// <summary>
/// How a category address (/products/{slug}) relates to the 301 map. Rules:
///   - The category's current address is always opened: an active redirect from that address written by the panel
///     (Manual, SlugChange) is closed. If a redirect from another source (old site mapping, scan) exists, the operation
///     is rejected: the 301 map is sensitive and such a row is never closed silently.
///   - On a slug change the old address redirects (301) to the new one, and rows that target the old address move to the new one.
///   - Product slug history is written by the data layer (ProductSlugHistory); for categories the page writes it.
/// </summary>
public static class CategoryAddress
{
    public const string Prefix = "/products/";

    public static string Path(string slug) => Prefix + slug;

    /// <summary>Redirect sources written by the panel itself; they close automatically when a category address is opened.</summary>
    static bool IsPanels(RedirectSource k) => k is RedirectSource.Manual or RedirectSource.SlugChange;

    /// <summary>
    /// Opens an address: closes panel rows that redirect from it (without a query string). If an active row from another
    /// source exists, returns an error text and changes nothing.
    /// </summary>
    public static async Task<string?> OpenAsync(CommerceDb db, string slug)
    {
        var path = RedirectKey.Path(Path(slug));
        var rows = await db.Redirects.Where(x => x.OldPath == path && x.OldQuery == "" && x.Active).ToListAsync();
        if (rows.FirstOrDefault(x => !IsPanels(x.Source)) is { } block)
            return $"{path} is the source of a redirect in the old site mapping (#{block.Id} -> {block.NewPath}); " +
                   "this address cannot be given to a category. Choose another address or have a developer review the redirect.";
        foreach (var s in rows) s.Active = false;
        return null;
    }

    /// <summary>
    /// Slug change: opens the new address, redirects (301) the old address to it, and moves rows that target the old address.
    /// If an error text is returned, nothing was changed.
    /// </summary>
    public static async Task<string?> SlugChangedAsync(CommerceDb db, string old, string newValue)
    {
        if (await OpenAsync(db, newValue) is { } error) return error;
        var oldPath = RedirectKey.Path(Path(old));
        var newPath = Path(newValue);

        // Rows pointing at the old address (query preserved) move too, so a visitor never takes two hops.
        var queriedPrefix = oldPath + "?";
        var targets = await db.Redirects.Where(x => x.NewPath == oldPath || x.NewPath.StartsWith(queriedPrefix)).ToListAsync();
        foreach (var h in targets) h.NewPath = newPath + h.NewPath[oldPath.Length..];

        await WriteAsync(db, oldPath, newPath, RedirectSource.SlugChange);
        return null;
    }

    /// <summary>An inactive category's address redirects to the chosen target (Source = Manual; closes when the category is reactivated).</summary>
    public static Task InactiveRedirectAsync(CommerceDb db, string slug, string target) =>
        WriteAsync(db, RedirectKey.Path(Path(slug)), target, RedirectSource.Manual);

    /// <summary>Updates the row if it exists (a second row for the same old address is not allowed: unique index), else adds it.</summary>
    static async Task WriteAsync(CommerceDb db, string oldPath, string newPath, RedirectSource source)
    {
        var row = await db.Redirects.SingleOrDefaultAsync(x => x.OldPath == oldPath && x.OldQuery == "");
        if (row is null)
        {
            db.Redirects.Add(new Redirect { OldPath = oldPath, NewPath = newPath, Code = 301, Source = source });
            return;
        }
        row.NewPath = newPath;
        row.Code = 301;
        row.Active = true;
        if (IsPanels(row.Source)) row.Source = source;
    }
}
