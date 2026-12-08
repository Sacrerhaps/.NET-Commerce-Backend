using System.Collections.Concurrent;
using System.Threading.Channels;
using CommerceBackend.Web.Data;
using Microsoft.EntityFrameworkCore;

namespace CommerceBackend.Web.Infrastructure;

/// <summary>
/// Log of 404 addresses: addresses visitors could not find and the last source page are listed in the panel, so a redirect for
/// an old address can be created with one click (otherwise this is done by hand from Search Console).
/// Rules:
///   - It must NOT slow down the storefront: on the request path it only writes to a bounded in-memory queue (dropped when full); a background
///     job writes to the database in bulk (NotFoundAddressWriter). If the database fails, it is only logged and the site is not affected.
///   - Only GET/HEAD requests that look human are counted: bots, crawlers, empty User-Agent; addresses of browsers/malware such as .php,
///     wp-*, .env, .git; image, script and style files; panel and static folders are not counted.
///   - At most <see cref="PerIpPerMinute"/> records per minute per IP, so a single source cannot inflate the log. The IP is kept in
///     memory only for this limit and is not written to the table. When the table exceeds <see cref="MaxRows"/> rows, a new address makes room by
///     removing the oldest rows seen only once (a log filled with random addresses must not push out real broken links; addresses seen more than once are kept);
///     rows older than 30 days are cleaned up.
///   - The address is stored normalized (RedirectKey.Path); from the Referer only the domain name and path are kept (the query string is dropped).
/// </summary>
public sealed class NotFoundAddressRecord(IDbContextFactory<CommerceDb> factory, TimeProvider clock, ILogger<NotFoundAddressRecord> log)
{
    public const int PerIpPerMinute = 20;
    public const int QueueLimit = 2000;
    public const int MaxRows = 20_000;
    const int MaxPathLength = 400;
    const int MaxIpRecords = 10_000;
    static readonly TimeSpan Retention = TimeSpan.FromDays(30);

    /// <summary>Extensions that are not counted (image, script, style, font, archive, configuration, server script).</summary>
    static readonly HashSet<string> IgnoredExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        "php", "php5", "phtml", "asp", "aspx", "jsp", "cgi", "pl", "env", "git", "svn", "ini", "sql", "bak", "old", "zip", "tar", "gz", "rar", "7z",
        "xml", "txt", "json", "yml", "yaml", "js", "css", "map", "png", "jpg", "jpeg", "gif", "svg", "ico", "webp", "avif", "woff", "woff2", "ttf", "eot", "otf",
    };

    static readonly string[] IgnoredPrefixes =
        ["/admin", "/health", "/media", "/img", "/css", "/js", "/fonts", "/lib", "/_framework", "/.well-known"];

    static readonly string[] IgnoredParts =
        ["wp", "wordpress", "cgi-bin", "phpmyadmin", "administrator", "vendor", "node_modules", "xmlrpc.php", "admin"];

    static readonly string[] BotParts =
    [
        "bot", "crawl", "spider", "slurp", "scan", "fetch", "monitor", "uptime", "curl", "wget", "python", "java/", "go-http", "okhttp", "httpclient",
        "libwww", "axios", "node-fetch", "headless", "facebookexternalhit", "preview", "lighthouse", "pingdom", "gtmetrix", "semrush", "ahrefs", "mj12", "dotbot",
    ];

    sealed record Record(string Path, string? Source, DateTime TimeUtc);

    readonly Channel<Record> channel = Channel.CreateBounded<Record>(new BoundedChannelOptions(QueueLimit)
    {
        // Wait + TryWrite: when the queue is full TryWrite returns false without waiting (the request path is never blocked); DropWrite would return true.
        FullMode = BoundedChannelFullMode.Wait, SingleReader = true,
    });
    readonly ConcurrentDictionary<string, (long Window, int Hits)> ips = new(StringComparer.Ordinal);
    long lastCleanup;

    /// <summary>Is this request counted? (Method, non-normalized path, User-Agent.) A pure rule, tested.</summary>
    public static bool IsCounted(string method, string path, string? userAgent)
    {
        if (!HttpMethods.IsGet(method) && !HttpMethods.IsHead(method)) return false;
        if (string.IsNullOrWhiteSpace(userAgent) || !userAgent.Contains("Mozilla", StringComparison.OrdinalIgnoreCase)) return false;
        if (BotParts.Any(b => userAgent.Contains(b, StringComparison.OrdinalIgnoreCase))) return false;
        var y = RedirectKey.Path(path);
        if (y == "/" || y.Length > MaxPathLength || y.Any(char.IsControl)) return false;
        if (IgnoredPrefixes.Any(o => y == o || y.StartsWith(o + "/", StringComparison.Ordinal))) return false;
        var parts = y.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Any(p => p.StartsWith("wp-", StringComparison.Ordinal) || p.StartsWith('.') || IgnoredParts.Contains(p, StringComparer.Ordinal))) return false;
        var last = parts[^1];
        var nokta = last.LastIndexOf('.');
        return nokta < 0 || !IgnoredExtensions.Contains(last[(nokta + 1)..]);
    }

    /// <summary>Called after a request ends with 404: if counted, written to the queue (does not block). Returns true if counted.</summary>
    public bool Allow(string method, string path, string? userAgent, string? referer, string? ip)
    {
        if (!IsCounted(method, path, userAgent) || !IpPermissionVar(ip ?? "?")) return false;
        return channel.Writer.TryWrite(new Record(RedirectKey.Path(path), Source(referer), clock.GetUtcNow().UtcDateTime));
    }

    /// <summary>Per-minute limit per IP (the window resets at the start of the minute).</summary>
    bool IpPermissionVar(string ip)
    {
        var minute = clock.GetUtcNow().ToUnixTimeSeconds() / 60;
        if (ips.Count > MaxIpRecords && Interlocked.Exchange(ref lastCleanup, minute) != minute) ips.Clear();
        var newValue = ips.AddOrUpdate(ip, _ => (minute, 1), (_, old) => old.Window == minute ? (minute, old.Hits + 1) : (minute, 1));
        return newValue.Hits <= PerIpPerMinute;
    }

    static string? Source(string? referer)
    {
        if (string.IsNullOrWhiteSpace(referer) || !Uri.TryCreate(referer, UriKind.Absolute, out var u) || u.Scheme is not ("http" or "https")) return null;
        var k = u.Host + u.AbsolutePath;
        return k.Length > CommerceDb.PathLength ? k[..CommerceDb.PathLength] : k;
    }

    /// <summary>Writes the queued items to the database (one update per address). Returns the number of addresses written.</summary>
    public async Task<int> EmptyAsync(CancellationToken ct = default)
    {
        var list = new List<Record>();
        while (list.Count < 1000 && channel.Reader.TryRead(out var k)) list.Add(k);
        if (list.Count == 0) return 0;
        try
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            var groups = list.GroupBy(x => x.Path, StringComparer.Ordinal).ToList();
            var paths = groups.Select(g => g.Key).ToList();
            var existing = await db.NotFoundAddresses.Where(x => paths.Contains(x.Path)).ToDictionaryAsync(x => x.Path, StringComparer.Ordinal, ct);
            var total = await db.NotFoundAddresses.CountAsync(ct);
            // If the table is full, new addresses make room by removing the oldest rows seen only once (except those updated in this round).
            var requiredPlace = groups.Count(g => !existing.ContainsKey(g.Key)) - Math.Max(0, MaxRows - total);
            if (requiredPlace > 0)
            {
                var todrop = await db.NotFoundAddresses.Where(x => x.Number == 1 && !paths.Contains(x.Path))
                    .OrderBy(x => x.LastSeen).Take(requiredPlace).ToListAsync(ct);
                db.NotFoundAddresses.RemoveRange(todrop);
                total -= todrop.Count;
            }
            var written = 0;
            foreach (var g in groups)
            {
                var last = g.OrderBy(x => x.TimeUtc).Last();
                var source = g.OrderBy(x => x.TimeUtc).LastOrDefault(x => x.Source is not null)?.Source;
                if (existing.TryGetValue(g.Key, out var s))
                {
                    s.Number += g.Count();
                    if (last.TimeUtc > s.LastSeen) s.LastSeen = last.TimeUtc;
                    if (source is not null) s.LastSource = source;
                }
                else if (total < MaxRows)
                {
                    db.NotFoundAddresses.Add(new NotFoundAddress
                    {
                        Path = g.Key, Number = g.Count(), FirstSeen = g.Min(x => x.TimeUtc), LastSeen = last.TimeUtc, LastSource = source,
                    });
                    total++;
                }
                written++;
            }
            // Clear old rows.
            var limit = clock.GetUtcNow().UtcDateTime - Retention;
            db.NotFoundAddresses.RemoveRange(await db.NotFoundAddresses.Where(x => x.LastSeen < limit).Take(500).ToListAsync(ct));
            await db.SaveChangesAsync(ct);
            return written;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.LogWarning(ex, "Writing the 404 log failed ({Quantity} records dropped); the site was not affected.", list.Count);
            return 0;
        }
    }
}

/// <summary>Empties the 404 queue into the database at a fixed interval; also writes the remainder on shutdown. Operations:NotFoundAutomaticWriting=false turns it off (tests).</summary>
public sealed class NotFoundAddressWriter(NotFoundAddressRecord record, IConfiguration configuration) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stopping)
    {
        if (!(configuration.GetValue<bool?>("Operations:NotFoundAutomaticWriting") ?? true)) return;
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(5));
        try
        {
            while (await timer.WaitForNextTickAsync(stopping)) await record.EmptyAsync(stopping);
        }
        catch (OperationCanceledException) { /* shutting down */ }
    }

    public override async Task StopAsync(CancellationToken ct)
    {
        await base.StopAsync(ct);
        if (configuration.GetValue<bool?>("Operations:NotFoundAutomaticWriting") ?? true) await record.EmptyAsync(CancellationToken.None);
    }
}

/// <summary>Counts 404s that remain outside the pipeline (when the last status the visitor saw is 404) in the log. Set up BEFORE the status code pages.</summary>
public sealed class NotFoundAddressSearchLayer(RequestDelegate next, NotFoundAddressRecord record)
{
    public async Task InvokeAsync(HttpContext c)
    {
        var path = c.Request.Path.Value ?? "/";
        await next(c);
        if (c.Response.StatusCode != StatusCodes.Status404NotFound) return;
        record.Allow(c.Request.Method, path, c.Request.Headers.UserAgent.ToString(), c.Request.Headers.Referer.ToString(), c.Connection.RemoteIpAddress?.ToString());
    }
}

public static class NotFoundAddressSetup
{
    public static IServiceCollection AddCommerceNotFoundAddresses(this IServiceCollection services)
    {
        services.AddSingleton<NotFoundAddressRecord>();
        services.AddHostedService<NotFoundAddressWriter>();
        return services;
    }

    /// <summary>After the 301 layer, before the status code pages.</summary>
    public static IApplicationBuilder UseCommerceNotFoundAddresses(this IApplicationBuilder app) => app.UseMiddleware<NotFoundAddressSearchLayer>();
}
