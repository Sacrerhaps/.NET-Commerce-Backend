using CommerceBackend.Web.Data;
using Microsoft.EntityFrameworkCore;

namespace CommerceBackend.Web.Infrastructure.Content;

/// <summary>Result of "Test": the status code and description a visitor arriving at the target address would see.</summary>
public sealed record TargetStatus(int Code, string Description);

/// <summary>
/// Rules for adding a redirect from the panel. They protect the 301 map from being broken:
///   - The target is only a site-relative path; an external domain is rejected (our own domain is converted to a path).
///   - The old address is rejected if today it is a published product, category, page, blog text (scheduled included), legal text or an address of the site itself,
///     because the 301 search layer runs before routing and would shadow a live page.
///   - Loops and chains are rejected (the target is the source of another redirect, it returns to the start, or other rows
///     redirect to this old address): a visitor must reach the final address in a single step.
///   - Approved mapping rows (from the old site crawl: LiveScan, Wayback, SearchConsole) cannot be changed without Admin and a justification.
/// "Test" resolves the status code of the target logically (no network request): another redirect, a published page (200) or 404.
/// </summary>
public sealed class RedirectRules(CommerceDb db, StorefrontContent content, Catalog catalog, SiteAddress site)
{
    /// <summary>Single-segment addresses and static folders of the site itself (not shadowed by a redirect).</summary>
    static readonly string[] FixedPaths = ["/products", "/cart", "/account", "/dealer-ol", "/health", "/robots.txt", "/sitemap.xml", "/llms.txt", "/notfound",
        BlogRules.ListPath, BlogRules.RssPath];
    static readonly string[] FixedPrefixes = ["/admin", "/account", "/media", "/img", "/css", "/js", "/fonts", "/lib"];

    public static bool IsApproved(RedirectSource k) => k is RedirectSource.LiveScan or RedirectSource.Wayback or RedirectSource.SearchConsole;

    public static string SourceName(RedirectSource k) => k switch
    {
        RedirectSource.Manual => "Manual",
        RedirectSource.LiveScan => "Live scan",
        RedirectSource.Wayback => "Wayback",
        RedirectSource.SearchConsole => "Search Console",
        _ => "Address change",
    };

    /// <summary>
    /// <summary>
    /// The target typed by the user: a site-relative path (may include a query). A full address is converted to a path if it is on our own domain; other domains
    /// are rejected. The returned path starts with "/" and is ASCII (Turkish letters are percent encoded).
    /// </summary>
    public (string? Path, string? Error) TargetResolve(string? input)
    {
        var g = input?.Trim() ?? "";
        if (g.Length == 0) return (null, "The new address cannot be empty.");
        if (Uri.TryCreate(g, UriKind.Absolute, out var full) && (full.Scheme == Uri.UriSchemeHttp || full.Scheme == Uri.UriSchemeHttps))
        {
            var host = full.Host.ToLowerInvariant();
            var our = site.Root.Host.ToLowerInvariant();
            if (host != our && host != "www." + our && "www." + host != our)
                return (null, $"Cannot redirect to an external domain ({full.Host}); the new address must be inside this site (for example /products/sofas).");
            g = full.PathAndQuery;
        }
        else if (g.StartsWith("//", StringComparison.Ordinal) || g.StartsWith("/\\", StringComparison.Ordinal) || g.Contains("://", StringComparison.Ordinal))
            return (null, "Cannot redirect to an external domain; the new address must be a site path starting with '/'.");
        if (!g.StartsWith('/')) return (null, "The new address must be a site path starting with '/' (for example /products/sofas).");
        g = string.Concat(g.Select(c => c < 127 ? c.ToString() : Uri.EscapeDataString(c.ToString())));
        if (!RedirectKey.IsTargetValid(g)) return (null, "The new address cannot contain spaces; write them percent encoded (%20).");
        if (g.Length > CommerceDb.PathLength) return (null, $"The new address can be at most {CommerceDb.PathLength} characters.");
        return (g, null);
    }

    /// <summary>
    /// What the (normalized) path is on the site today: a published product, category, page, legal text or an address of the site itself;
    /// null if none of these (no such live page).
    /// </summary>
    public string? LiveType(string path)
    {
        var y = RedirectKey.Path(path);
        if (y == "/") return "home";
        if (FixedPaths.Contains(y, StringComparer.Ordinal) || FixedPrefixes.Any(o => y == o || y.StartsWith(o + "/", StringComparison.Ordinal)))
            return "an address of the site itself";
        if (y.StartsWith("/product/", StringComparison.Ordinal) && catalog.Find(y["/product/".Length..]) is not null) return "published product page";
        if (y.StartsWith("/products/", StringComparison.Ordinal) && catalog.Categories().Any(k => k.Slug == y["/products/".Length..])) return "published category page";
        // A scheduled post also counts as live: it must not end up behind a redirect when its date arrives.
        if (y.StartsWith("/blog/", StringComparison.Ordinal) && content.BlogText(y["/blog/".Length..], scheduledIncluded: true) is not null) return "published blog text";
        var part = y.TrimStart('/');
        if (part.Length > 0 && !part.Contains('/'))
        {
            if (PageAddresses.FixedKeys.Contains(part) && content.SitePage(part) is not null) return "published page";
            if (content.FreePage(part) is not null) return "published page";
            if (LegalTextInfo.FindPath(part) is { } h && content.LegalEnabled(h.Type) is not null) return "published legal text";
        }
        return null;
    }

    /// <summary>Does the old address shadow a published page (rejected)? Error text or null.</summary>
    public string? ShadowError(string oldPath)
    {
        var type = LiveType(oldPath);
        return type is null
            ? null
            : $"The address {RedirectKey.Path(oldPath)} is in use on the site ({type}): a redirect would shadow the live page and visitors could never reach it. " +
              "Unpublish the page or change its address first, then redirect.";
    }

    /// <summary>
    /// Loop and chain check: if (old, new) is added, a visitor must reach the final address in a single step. excludingId: the row being edited
    /// (not compared with itself). Error text or null.
    /// </summary>
    public async Task<string?> ChainErrorAsync(string oldPath, string oldQuery, string newPath, int? excludingId = null)
    {
        var rows = (await db.Redirects.AsNoTracking().Where(x => x.Active && (excludingId == null || x.Id != excludingId)).ToListAsync())
            .Select(x => (x.Id, Path: RedirectKey.Path(x.OldPath), Query: RedirectKey.Query(x.OldQuery), x.NewPath)).ToList();
        var (hy, hs) = RedirectKey.Separate(newPath);

        if (RedirectKey.Catches(oldPath, oldQuery, hy, hs))
            return "The new address is the old address of this record: a redirect to itself is not possible.";
        // If the target is the old address of another redirect: a loop if that row returns to the start, otherwise a chain (both are rejected).
        var next = rows.FirstOrDefault(x => RedirectKey.Catches(x.Path, x.Query, hy, hs));
        if (next.NewPath is not null)
        {
            var (ny, ns) = RedirectKey.Separate(next.NewPath);
            return RedirectKey.Catches(oldPath, oldQuery, ny, ns)
                ? $"Loop: the new address ({newPath}) already redirects to this old address (#{next.Id} → {next.NewPath}); the visitor would circle forever."
                : $"Chain: the new address ({newPath}) is the old address of another redirect (#{next.Id} → {next.NewPath}). " +
                  $"The visitor would take two steps; redirect directly to the final address ({next.NewPath}).";
        }

        // If other rows redirect to this old address, they would become chains.
        var incoming = rows.Where(x =>
        {
            var (ty, ts) = RedirectKey.Separate(x.NewPath);
            return RedirectKey.Catches(oldPath, oldQuery, ty, ts);
        }).Take(3).ToList();
        if (incoming.Count > 0)
            return $"Chain: other rows redirect to this old address ({string.Join(", ", incoming.Select(x => $"#{x.Id} {x.Path}"))}); " +
                   "if this redirect is added they would take two steps. Point them to the new target first.";
        return null;
    }

    /// <summary>"Test": what does a visitor arriving at the target address see? (If it hits another redirect, the code of that redirect.)</summary>
    public async Task<TargetStatus> TargetStatusAsync(string newPath, int? excludingId = null)
    {
        var (hy, hs) = RedirectKey.Separate(newPath);
        var rows = (await db.Redirects.AsNoTracking().Where(x => x.Active && (excludingId == null || x.Id != excludingId)).ToListAsync())
            .Where(x => RedirectKey.Catches(RedirectKey.Path(x.OldPath), RedirectKey.Query(x.OldQuery), hy, hs)).ToList();
        if (rows.OrderByDescending(x => x.OldQuery.Length).FirstOrDefault() is { } y)
            return new TargetStatus(y.Code, $"The target is also a redirect (#{y.Id} → {y.NewPath}); the visitor takes two steps.");
        return LiveType(hy) is { } type
            ? new TargetStatus(200, $"Opens: {type}.")
            : new TargetStatus(404, "There is no page at this address: the visitor sees \"page not found\" (404).");
    }
}
