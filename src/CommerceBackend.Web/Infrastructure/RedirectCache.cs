using System.Collections.Frozen;
using CommerceBackend.Web.Data;
using Microsoft.EntityFrameworkCore;

namespace CommerceBackend.Web.Infrastructure;

/// <summary>
/// In-memory copy of the active 301 map; no database call per request.
/// Refreshed when a Redirect row is saved in this process (RedirectVersion) or at most every <see cref="MaxLifetime"/>
/// (another process, for example the CommerceBackend.Seed console, wrote). When building, chains are reduced to a single step
/// (A to B, B to C becomes A to C) and records that enter a loop or point to themselves are dropped, so the target of every
/// entry is not redirected again. If several active rows map to the same normalized address, the most recently updated one is used
/// and the others are written to the log as a warning.
/// </summary>
public sealed class RedirectCache(
    IDbContextFactory<CommerceDb> factory, RedirectVersion version, TimeProvider clock, ILogger<RedirectCache> log)
{
    public static readonly TimeSpan MaxLifetime = TimeSpan.FromMinutes(5);
    /// <summary>If the database cannot be read, the current map is used for this long (so the site is not locked up by retrying on every request).</summary>
    static readonly TimeSpan ErrorAfterWaiting = TimeSpan.FromSeconds(30);
    const int MaxSteps = 10;
    static readonly HashSet<int> ValidCodes = [301, 302, 303, 307, 308];

    public readonly record struct Target(string NewPath, int Code);

    sealed record View(long Version, DateTimeOffset End, FrozenDictionary<(string Path, string Query), Target> Map);

    readonly Lock lockObject = new();
    View? view;

    /// <summary>
    /// Target for a raw request path and query string (null if none). A record specific to the query first, otherwise the path-only record.
    /// <paramref name="path"/> is given percent encoded (Request.Path.ToUriComponent()); decoding happens once in Normalize.
    /// </summary>
    public Target? Find(string path, string? query)
    {
        var map = Take().Map;
        if (map.Count == 0) return null;
        return Resolve(map, RedirectKey.Path(path), RedirectKey.Query(query));
    }

    /// <summary>Number of valid records in the map (after chain and loop elimination).</summary>
    public int Quantity => Take().Map.Count;

    /// <summary>Expires the cache immediately (for example after a bulk operation outside SaveChanges such as ExecuteUpdate).</summary>
    public void Refresh()
    {
        lock (lockObject) view = null;
    }

    static Target? Resolve(IReadOnlyDictionary<(string, string), Target> map, string path, string query)
    {
        if (query.Length > 0 && map.TryGetValue((path, query), out var custom)) return custom;
        return map.TryGetValue((path, ""), out var general) ? general : null;
    }

    View Take()
    {
        var g = view;
        if (Valid(g)) return g!;

        // If another thread is already refreshing, the current map is used meanwhile; the first load waits.
        if (g is not null && !lockObject.TryEnter()) return g;
        if (g is null) lockObject.Enter();
        try
        {
            g = view;
            if (Valid(g)) return g!;
            // The version is taken BEFORE reading: a record that arrives during the read triggers a rebuild on the next access.
            var s = version.Value;
            view = g = Setup(s, g);
            return g;
        }
        finally { lockObject.Exit(); }
    }

    bool Valid(View? g) => g is not null && g.Version == version.Value && clock.GetUtcNow() < g.End;

    View Setup(long s, View? previous)
    {
        List<Redirect> rows;
        try
        {
            using var db = factory.CreateDbContext();
            rows = db.Redirects.AsNoTracking().Where(x => x.Active).ToList();
        }
        catch (Exception ex)
        {
            log.LogError(ex, "The redirect table could not be read; continuing with the current map ({Quantity} records).", previous?.Map.Count ?? 0);
            var empty = previous?.Map ?? FrozenDictionary<(string, string), Target>.Empty;
            return new View(s, clock.GetUtcNow() + ErrorAfterWaiting, empty);
        }

        // 1) Raw map: the key is normalized again (so a row written to the table by hand also matches correctly).
        //    If several rows map to the same key, the most recently updated wins (the newest added if equal).
        var raw = new Dictionary<(string Path, string Query), Target>();
        var winner = new Dictionary<(string Path, string Query), int>();
        var discarded = new List<string>();
        foreach (var r in rows.OrderByDescending(x => x.UpdateDate).ThenByDescending(x => x.Id))
        {
            var key = (RedirectKey.Path(r.OldPath), RedirectKey.Query(r.OldQuery));
            var newValue = r.NewPath?.Trim();
            if (!RedirectKey.IsTargetValid(newValue)) { discarded.Add($"#{r.Id} invalid target"); continue; }
            if (raw.TryAdd(key, new Target(newValue!, ValidCodes.Contains(r.Code) ? r.Code : 301))) winner[key] = r.Id;
            else discarded.Add($"#{r.Id} same address, using the most recently updated #{winner[key]}");
        }

        // 2) Follow the chain: if the target is itself caught, go to the end; a record that returns to the start or is too long is dropped.
        var last = new Dictionary<(string Path, string Query), Target>(raw.Count);
        foreach (var (key, first) in raw)
        {
            var seen = new HashSet<(string, string)> { key };
            var target = first.NewPath;
            var done = false;
            for (var step = 0; step < MaxSteps; step++)
            {
                var (hy, hs) = RedirectKey.Separate(target);
                var next = Resolve(raw, hy, hs);
                if (next is null) { done = true; break; }
                var nextKey = hs.Length > 0 && raw.ContainsKey((hy, hs)) ? (hy, hs) : (hy, "");
                if (!seen.Add(nextKey)) break;
                target = next.Value.NewPath;
            }
            if (done) last[key] = first with { NewPath = target };
            else discarded.Add($"{key.Item1}{(key.Item2.Length > 0 ? "?" + key.Item2 : "")} loop");
        }

        if (discarded.Count > 0)
            log.LogWarning("{Quantity} records were dropped from the redirect map: {List}", discarded.Count, string.Join("; ", discarded.Take(20)));

        return new View(s, clock.GetUtcNow() + MaxLifetime, last.ToFrozenDictionary());
    }
}
