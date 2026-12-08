namespace CommerceBackend.Web.Infrastructure.Content;

/// <summary>
/// "Last known good" cache for settings and content (the same pattern as the catalog). Data is kept in memory and read again
/// when the version counter changes or after <see cref="MaxLifetime"/> (to pick up writes from other processes).
/// If a read fails, the exception does not reach the page: the last good data (or the empty value) is used for
/// <see cref="ErrorAfterWaiting"/> and the error is logged. Every page reads settings and menus, so a thrown exception here
/// would take down the whole site, including the 404 and error pages.
/// While a refresh runs, other requests return the current data without waiting; only the first load, when there is no data yet, waits.
/// </summary>
public sealed class LastKnownGoodCache<T>(string name, Func<long> version, Func<T> read, T empty, TimeProvider clock, ILogger log)
    where T : class
{
    public static readonly TimeSpan MaxLifetime = TimeSpan.FromMinutes(5);
    public static readonly TimeSpan ErrorAfterWaiting = TimeSpan.FromSeconds(30);

    sealed record View(long Version, DateTimeOffset End, bool Sound, T Data);

    readonly Lock lockObject = new();
    View? view;

    /// <summary>Current data (refreshes first when the lifetime has expired).</summary>
    public T Data => Take().Data;

    /// <summary>False when the last read failed and the last good data (or the empty value) is in use (/health).</summary>
    public bool Sound => Take().Sound;

    /// <summary>Marks the data as stale right away without discarding it (if the next read fails, the last good data stays).</summary>
    public void Refresh()
    {
        lock (lockObject)
            if (view is { } g) view = g with { End = DateTimeOffset.MinValue };
    }

    View Take()
    {
        var g = view;
        if (Valid(g)) return g!;
        if (g is not null && !lockObject.TryEnter()) return g;
        if (g is null) lockObject.Enter();
        try
        {
            g = view;
            if (Valid(g)) return g!;
            // The version is taken before reading: a write that lands during the read triggers another read on the next access.
            var s = version();
            view = g = Setup(s, g);
            return g;
        }
        finally { lockObject.Exit(); }
    }

    bool Valid(View? g) => g is not null && g.Version == version() && clock.GetUtcNow() < g.End;

    View Setup(long s, View? previous)
    {
        try
        {
            return new View(s, clock.GetUtcNow() + MaxLifetime, true, read());
        }
        catch (Exception ex)
        {
            log.LogError(ex, "{Name} could not be read; using the {Status}, will retry in {Waiting} seconds.",
                name, previous is null ? "empty data" : "last good data", (int)ErrorAfterWaiting.TotalSeconds);
            var end = clock.GetUtcNow() + ErrorAfterWaiting;
            return previous is not null ? previous with { Version = s, End = end, Sound = false } : new View(s, end, false, empty);
        }
    }
}
