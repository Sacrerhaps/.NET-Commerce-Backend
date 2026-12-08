using CommerceBackend.Web.Data;
using Microsoft.EntityFrameworkCore;

namespace CommerceBackend.Web.Infrastructure.Content;

/// <summary>
/// Redirects the panel writes for page address changes. Same rules as category addresses (CategoryAddress), path based:
///   - A page's current address is always opened up: an active panel redirect (Manual, SlugChange) that leaves that address is
///     closed. If a row from another source (import, scan) exists, the operation is rejected so that a mapping row is never
///     closed silently.
///   - A slug change turns the old address into a 301 to the new address; rows that targeted the old address are moved
///     straight to the new address (no chains).
/// </summary>
public static class PageRedirect
{
    /// <summary>Storefront path of a free page.</summary>
    public static string Path(string slug) => "/" + slug;

    static bool IsPanels(RedirectSource k) => k is RedirectSource.Manual or RedirectSource.SlugChange;

    /// <summary>
    /// Opens up an address: closes the panel redirects that leave this address (without a query string). If an active row from
    /// another source exists, returns an error text and changes nothing.
    /// </summary>
    public static async Task<string?> OpenAsync(CommerceDb db, string path)
    {
        var (key, rows) = await ActiveRowsAsync(db, path);
        if (rows.FirstOrDefault(x => !IsPanels(x.Source)) is { } block)
            return $"{key} is the source of an imported redirect (#{block.Id} → {block.NewPath}), " +
                   "so this address cannot be given to a page. Choose a different address or review the redirect with a developer.";
        foreach (var s in rows) s.Active = false;
        return null;
    }

    /// <summary>
    /// Opens up the address of a page when it BECOMES VISIBLE (first publication, reactivation, first effective date of a legal
    /// text). Redirects run before pages, so a redirect added before the page was published would silently shadow it once it is
    /// (the Redirects screen only checks shadowing when a row is added). Panel redirects (Manual, SlugChange) are closed with
    /// this call; if an imported row exists, returns an error text and changes nothing (the publication is rejected).
    /// </summary>
    public static async Task<string?> PublishOpenAsync(CommerceDb db, string path)
    {
        var (key, rows) = await ActiveRowsAsync(db, path);
        if (rows.FirstOrDefault(x => !IsPanels(x.Source)) is { } block)
            return $"{key} is the source of an imported redirect (#{block.Id} → {block.NewPath}). " +
                   "If the page is published, this redirect would take precedence and visitors could not reach the page. " +
                   "Deactivate that row on the Redirects screen first (an approved mapping row needs the Admin role and a reason), then publish.";
        foreach (var s in rows) s.Active = false;
        return null;
    }

    static async Task<(string Key, List<Redirect> Rows)> ActiveRowsAsync(CommerceDb db, string path)
    {
        var key = RedirectKey.Path(path);
        return (key, await db.Redirects.Where(x => x.OldPath == key && x.OldQuery == "" && x.Active).ToListAsync());
    }

    /// <summary>
    /// Path change: the new address is opened up, the old address becomes a 301 to the new one, and rows that targeted the old
    /// address are moved to the new one. If an error text is returned, nothing was changed.
    /// </summary>
    public static async Task<string?> PathChangedAsync(CommerceDb db, string oldPath, string newPath, string? not = null)
    {
        if (await OpenAsync(db, newPath) is { } error) return error;
        var old = RedirectKey.Path(oldPath);
        var queriedPrefix = old + "?";
        var targets = await db.Redirects.Where(x => x.NewPath == old || x.NewPath.StartsWith(queriedPrefix)).ToListAsync();
        foreach (var h in targets) h.NewPath = newPath + h.NewPath[old.Length..];
        await WriteAsync(db, old, newPath, RedirectSource.SlugChange, not);
        return null;
    }

    /// <summary>Updates the row if it exists (a second row for the same old address is not allowed: unique index), otherwise adds it.</summary>
    static async Task WriteAsync(CommerceDb db, string oldPath, string newPath, RedirectSource source, string? not)
    {
        var row = await db.Redirects.SingleOrDefaultAsync(x => x.OldPath == oldPath && x.OldQuery == "");
        if (row is null)
        {
            db.Redirects.Add(new Redirect { OldPath = oldPath, NewPath = newPath, Code = 301, Source = source, Not = not });
            return;
        }
        row.NewPath = newPath;
        row.Code = 301;
        row.Active = true;
        if (IsPanels(row.Source)) { row.Source = source; if (not is not null) row.Not = not; }
    }
}

/// <summary>
/// Identity checks for section validation (does the category, product or shared page exist); the panel screens load the sets from the database.
/// </summary>
public sealed class PanelReferences(HashSet<int> categories, HashSet<int> products, HashSet<string> partners) : IContentReferences
{
    public bool CategoryVar(int id) => categories.Contains(id);
    public bool ProductVar(int id) => products.Contains(id);
    public bool SharedPageVar(string key) => partners.Contains(key);

    public static async Task<PanelReferences> UploadAsync(CommerceDb db)
    {
        var k = await db.Categories.AsNoTracking().Select(x => x.Id).ToListAsync();
        var u = await db.Products.AsNoTracking().Select(x => x.Id).ToListAsync();
        var o = await db.Pages.AsNoTracking().Where(x => x.Type == PageType.Shared).Select(x => x.Key).ToListAsync();
        return new PanelReferences(k.ToHashSet(), u.ToHashSet(), o.ToHashSet(StringComparer.Ordinal));
    }
}
