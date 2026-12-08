using System.Net;
using System.Text.Json;
using CommerceBackend.Tests.Infrastructure;
using CommerceBackend.Web.Infrastructure;
using CommerceBackend.Web.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace CommerceBackend.Tests;

// Tests for the findings of an independent review.

/// <summary>
/// A CSV import must find an existing row by its normalized key, not its raw text; when several rows point to the same address
/// the most recently updated one must win in the cache.
/// </summary>
public class RedirectMatchTests
{
    const string Title = "old_path,new_path,code,source\n";

    static int RowAdd(TestDb t, string oldPath, string newPath, string oldQuery = "", DateTime? update = null)
    {
        using var db = t.New();
        var y = new Redirect { OldPath = oldPath, OldQuery = oldQuery, NewPath = newPath };
        db.Redirects.Add(y);
        db.SaveChanges();
        // SaveChanges fills in the stamp; the row is written directly to make the order certain.
        if (update is { } g)
            db.Redirects.Where(x => x.Id == y.Id).ExecuteUpdate(s => s.SetProperty(x => x.UpdateDate, g));
        return y.Id;
    }

    static DateTime Date(int month) => new(2026, month, 1, 0, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void A_hand_written_row_is_found_by_the_normalized_key_and_its_key_becomes_normalized()
    {
        using var t = new TestDb();
        RowAdd(t, "/U/Ada-01/", "/product/old");
        RowAdd(t, "/Search", "/products", oldQuery: "Q=Chair&utm_source=x");

        using (var db = t.New())
        {
            var o = RedirectInTransferer.Upload(db, new StringReader(Title + "/u/ada-01,/product/new\n/search?q=chair,/products?q=chair\n"));
            Assert.Equal((0, 2, 0), (o.Added, o.Updated, o.Unchanged));
        }

        using var last = t.New();
        var rows = last.Redirects.OrderBy(x => x.Id).ToList();
        Assert.Equal(2, rows.Count);
        Assert.Equal(("/u/ada-01", "", "/product/new"), (rows[0].OldPath, rows[0].OldQuery, rows[0].NewPath));
        Assert.Equal(("/search", "q=chair", "/products?q=chair"), (rows[1].OldPath, rows[1].OldQuery, rows[1].NewPath));
    }

    [Fact]
    public void Extra_rows_pointing_to_the_same_address_are_deactivated_and_the_exact_match_is_updated()
    {
        using var t = new TestDb();
        var full = RowAdd(t, "/u/ada-01", "/product/a");
        var most = RowAdd(t, "/U/Ada-01/", "/product/b");
        // With no exact match, the case-insensitive match (the same key on SQL Server) is chosen.
        var large = RowAdd(t, "/U/ADA-02", "/product/c");
        var divide = RowAdd(t, "/u/ada-02/", "/product/d");

        var csv = Title + "/u/ada-01,/product/a\n/u/ada-02,/product/e\n";
        using (var db = t.New())
        {
            var o = RedirectInTransferer.Upload(db, new StringReader(csv));
            Assert.Equal((0, 1, 1, 2), (o.Added, o.Updated, o.Unchanged, o.InactiveTaken));
        }
        using (var db = t.New())
        {
            var o = RedirectInTransferer.Upload(db, new StringReader(csv));
            Assert.Equal((0, 0, 2, 0), (o.Added, o.Updated, o.Unchanged, o.InactiveTaken));
        }

        using var last = t.New();
        var s = last.Redirects.ToDictionary(x => x.Id);
        Assert.Equal(("/u/ada-01", "/product/a", true), (s[full].OldPath, s[full].NewPath, s[full].Active));
        Assert.False(s[most].Active);
        Assert.Equal(("/u/ada-02", "/product/e", true), (s[large].OldPath, s[large].NewPath, s[large].Active));
        Assert.False(s[divide].Active);
    }

    [Fact]
    public void In_the_cache_the_most_recently_updated_of_rows_with_the_same_address_wins_and_a_warning_is_written()
    {
        using var t = new TestDb();
        var oldA = RowAdd(t, "/u/ada-01", "/product/old", update: Date(1));
        var newA = RowAdd(t, "/U/Ada-01/", "/product/new", update: Date(10));
        // Reverse order: the smaller Id is newer. The update date decides the winner, not the Id.
        var newB = RowAdd(t, "/k/desk", "/products/new-desks", update: Date(10));
        var oldB = RowAdd(t, "/K/Desk/", "/products/old-desks", update: Date(1));

        var log = new CollectingLog();
        var cache = new RedirectCache(new Factory(t), new RedirectVersion(), TimeProvider.System, log);

        Assert.Equal("/product/new", cache.Find("/u/ada-01", null)?.NewPath);
        Assert.Equal("/products/new-desks", cache.Find("/K/DESK", null)?.NewPath);
        Assert.Equal(2, cache.Quantity);

        var warning = Assert.Single(log.Records, k => k.Level == LogLevel.Warning).Message;
        Assert.Contains($"#{oldA}", warning);
        Assert.Contains($"#{newA}", warning);
        Assert.Contains($"#{oldB}", warning);
        Assert.Contains($"#{newB}", warning);
    }

    [Fact]
    public async Task A_CSV_changes_the_target_of_a_hand_written_row_and_the_site_redirects_to_the_new_target()
    {
        using var f = new CommerceFactory();
        using (var db = f.Db())
        {
            db.Redirects.Add(new Redirect { OldPath = "/U/Ada-01", NewPath = "/product/ostra-executive-bundle" });
            db.SaveChanges();
        }
        var client = f.Client();
        Assert.Equal("/product/ostra-executive-bundle", (await client.GetAsync("/u/ada-01")).Headers.Location?.OriginalString);

        using (var db = f.Db())
            RedirectInTransferer.Upload(db, new StringReader(Title + "/u/ada-01,/product/aster-executive-bundle\n"));

        var r = await client.GetAsync("/u/ada-01");
        Assert.Equal(HttpStatusCode.MovedPermanently, r.StatusCode);
        Assert.Equal("/product/aster-executive-bundle", r.Headers.Location?.OriginalString);
        using var last = f.Db();
        Assert.Equal("/u/ada-01", Assert.Single(last.Redirects).OldPath);
    }

    sealed class Factory(TestDb t) : IDbContextFactory<CommerceDb>
    {
        public CommerceDb CreateDbContext() => t.New();
    }

    sealed class CollectingLog : ILogger<RedirectCache>
    {
        public List<(LogLevel Level, string Message)> Records { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Records.Add((logLevel, formatter(state, exception)));
    }
}

/// <summary>The development port is the same in launchSettings, Site:CanonicalAddress and the README.</summary>
public class DevelopmentPortTest
{
    [Fact]
    public void The_development_port_is_the_same_everywhere()
    {
        var root = FindRepoRoot();
        var web = Path.Combine(root, "src", "CommerceBackend.Web");

        using var development = JsonDocument.Parse(File.ReadAllText(Path.Combine(web, "appsettings.Development.json")));
        var canonical = new Uri(development.RootElement.GetProperty("Site").GetProperty("CanonicalAddress").GetString()!);
        var address = $"http://localhost:{canonical.Port}";

        using var start = JsonDocument.Parse(File.ReadAllText(Path.Combine(web, "Properties", "launchSettings.json")));
        foreach (var profile in start.RootElement.GetProperty("profiles").EnumerateObject())
        {
            var http = profile.Value.GetProperty("applicationUrl").GetString()!.Split(';').Where(a => a.StartsWith("http:", StringComparison.Ordinal));
            Assert.Equal(address, Assert.Single(http));
        }

        var readme = File.ReadAllText(Path.Combine(root, "README.md"));
        Assert.Contains($"`{address}`", readme);
        Assert.DoesNotContain("ConfiguredFactory", readme);
    }

    static string FindRepoRoot()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "src", "CommerceBackend.Web", "CommerceBackend.Web.csproj")))
                return d.FullName;
        throw new DirectoryNotFoundException("Repository root not found.");
    }
}
