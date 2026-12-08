using System.Diagnostics;
using System.Net;
using CommerceBackend.Tests.Infrastructure;
using CommerceBackend.Web;
using CommerceBackend.Web.Data;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace CommerceBackend.Tests;

/// <summary>A clock moved forward by hand (so a test does not have to wait for a period to expire).</summary>
sealed class ManualClock : TimeProvider
{
    long ticks = DateTimeOffset.UtcNow.UtcTicks;
    public override DateTimeOffset GetUtcNow() => new(Interlocked.Read(ref ticks), TimeSpan.Zero);
    public void Forward(TimeSpan s) => Interlocked.Add(ref ticks, s.Ticks);
}

/// <summary>A context factory that imitates a database outage and a hang.</summary>
sealed class ConfiguredFactory(TestDb t) : IDbContextFactory<CommerceDb>
{
    int call;
    public volatile bool Error;
    /// <summary>If given, the context is held until the event is set (at most 5 seconds).</summary>
    public ManualResetEventSlim? Checked;
    public ManualResetEventSlim Input { get; } = new();
    public int Call => Volatile.Read(ref call);

    public CommerceDb CreateDbContext()
    {
        Interlocked.Increment(ref call);
        Input.Set();
        Checked?.Wait(TimeSpan.FromSeconds(5));
        if (Error) throw new InvalidOperationException("the database is unreachable (test)");
        return t.New();
    }
}

static class TestDatabase
{
    /// <summary>Sets up the schema (and the development seed if asked) on a file database.</summary>
    public static void Setup(string path, bool seed = false, string? after = null)
    {
        using var db = new CommerceDb(new DbContextOptionsBuilder<CommerceDb>().UseSqlite($"Data Source={path}").Options);
        db.Database.Migrate();
        if (seed)
        {
            DevelopmentSeed.UploadAsync(db, WebRoot(), default, 10).GetAwaiter().GetResult();
            ContentSeed.UploadAsync(db).GetAwaiter().GetResult();
        }
        if (after is not null) db.Database.ExecuteSqlRaw(after);
    }

    static string WebRoot()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "CommerceBackend.Web", "CommerceBackend.Web.csproj")))
                return Path.Combine(d.FullName, "CommerceBackend.Web");
        throw new DirectoryNotFoundException("CommerceBackend.Web project folder not found.");
    }

    public static CommerceFactory Site(string connection, Dictionary<string, string?>? extra = null)
    {
        var setting = new Dictionary<string, string?>
        {
            ["ConnectionStrings:Commerce"] = connection,
            ["Database:AutomaticSetup"] = "false",
        };
        foreach (var (a, d) in extra ?? []) setting[a] = d;
        return new CommerceFactory { Environment = "Test", Settings = setting };
    }
}

/// <summary>How the catalog cache behaves on a database error (without a server).</summary>
public class CatalogResilienceTests
{
    [Fact]
    public void On_a_database_error_an_empty_catalog_is_returned_and_it_is_not_retried_during_the_wait()
    {
        using var t = new TestDb();
        t.ProductAdd("desk-a");
        var fab = new ConfiguredFactory(t) { Error = true };
        var clock = new ManualClock();
        var k = new Catalog(fab, t.Version, clock, NullLogger<Catalog>.Instance);

        Assert.Empty(k.Products);
        Assert.Empty(k.Categories());
        Assert.Null(k.Find("desk-a"));
        Assert.False(k.Sound);
        Assert.Equal(1, fab.Call);

        // During the wait not every access goes to the database again.
        clock.Forward(Catalog.ErrorAfterWaiting - TimeSpan.FromSeconds(1));
        for (var i = 0; i < 5; i++) _ = k.Products;
        Assert.Equal(1, fab.Call);

        // The database is back and the period has expired: it refreshes.
        fab.Error = false;
        clock.Forward(TimeSpan.FromSeconds(2));
        Assert.Single(k.Products);
        Assert.True(k.Sound);
        Assert.Equal(2, fab.Call);
    }

    [Fact]
    public void If_the_database_drops_while_a_good_snapshot_exists_the_old_one_is_used()
    {
        using var t = new TestDb();
        t.ProductAdd("desk-a");
        var fab = new ConfiguredFactory(t);
        var clock = new ManualClock();
        var k = new Catalog(fab, t.Version, clock, NullLogger<Catalog>.Instance);
        Assert.Single(k.Products);
        Assert.True(k.Sound);

        fab.Error = true;
        clock.Forward(Catalog.MaxLifetime + TimeSpan.FromSeconds(1));
        Assert.NotNull(k.Find("desk-a"));
        Assert.Single(k.Categories());
        Assert.False(k.Sound);
        Assert.Equal(2, fab.Call);

        clock.Forward(TimeSpan.FromSeconds(10));
        _ = k.Products;
        Assert.Equal(2, fab.Call);

        // A manual refresh tries again at once; if the database is still down the old snapshot stays.
        k.Refresh();
        Assert.Single(k.Products);
        Assert.Equal(3, fab.Call);
    }

    [Fact]
    public async Task While_a_refresh_runs_others_return_the_old_snapshot_without_waiting()
    {
        using var t = new TestDb();
        t.ProductAdd("desk-a");
        var fab = new ConfiguredFactory(t);
        var clock = new ManualClock();
        var k = new Catalog(fab, t.Version, clock, NullLogger<Catalog>.Instance);
        Assert.Single(k.Products);

        using var verified = new ManualResetEventSlim(false);
        fab.Input.Reset();
        fab.Checked = verified;
        clock.Forward(Catalog.MaxLifetime + TimeSpan.FromSeconds(1));

        var renewing = Task.Run(() => k.Products.Count);
        Assert.True(fab.Input.Wait(TimeSpan.FromSeconds(5)), "the refresh did not start");

        // While the refresh is stuck on the database other requests do not queue.
        var duration = Stopwatch.StartNew();
        Assert.Single(k.Products);
        Assert.NotNull(k.Find("desk-a"));
        duration.Stop();
        Assert.True(duration.Elapsed < TimeSpan.FromSeconds(1), $"the old snapshot was held for {duration.Elapsed}");
        Assert.False(renewing.IsCompleted);

        verified.Set();
        Assert.Equal(1, await renewing);
        Assert.Equal(2, fab.Call);
    }
}

/// <summary>When the database is unreachable or the schema is incomplete the site does not return a bare 500; /health reports the state honestly.</summary>
public class DatabaseDropTests
{
    public static TheoryData<string> Statuses => ["unreachable", "schemaless", "missing-table"];

    static string Connection(TemporaryFolder k, string status)
    {
        switch (status)
        {
            case "unreachable":
                return $"Data Source={k.Alt("nonexistent", "commerce.db")};Mode=ReadOnly";
            case "schemaless":
                return $"Data Source={k.Alt("empty.db")}";
            default:
                // The connection and Products exist, but catalog setup fails while reading SlugHistory.
                var path = k.Alt("missing.db");
                TestDatabase.Setup(path, seed: true, after: "DROP TABLE \"SlugHistory\"");
                return $"Data Source={path}";
        }
    }

    [Theory]
    [MemberData(nameof(Statuses))]
    public async Task When_the_database_is_missing_pages_do_not_return_a_bare_500(string status)
    {
        using var k = new TemporaryFolder();
        using var f = TestDatabase.Site(Connection(k, status));
        var c = f.Client();

        Assert.Equal(HttpStatusCode.OK, (await c.GetAsync("/Error")).StatusCode);

        var notfound = await c.GetAsync("/missing-page");
        Assert.Equal(HttpStatusCode.NotFound, notfound.StatusCode);
        Assert.Contains("<h1", await notfound.Content.ReadAsStringAsync());
    }

    [Theory]
    [MemberData(nameof(Statuses))]
    public async Task When_the_database_or_catalog_is_broken_health_returns_503_and_no_details_leak(string status)
    {
        using var k = new TemporaryFolder();
        using var f = TestDatabase.Site(Connection(k, status));

        var r = await f.Client().GetAsync("/health");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, r.StatusCode);
        Assert.Equal("Unhealthy", await r.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task When_the_database_comes_back_the_catalog_refreshes_by_itself()
    {
        using var k = new TemporaryFolder();
        var path = k.Alt("commerce.db");
        var clock = new ManualClock();
        using var main = TestDatabase.Site($"Data Source={path};Mode=ReadWrite"); // the file does not exist yet
        using var f = main.WithWebHostBuilder(b => b.ConfigureTestServices(s => s.AddSingleton<TimeProvider>(clock)));
        var c = f.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await c.GetAsync("/health")).StatusCode);

        TestDatabase.Setup(path, seed: true);
        clock.Forward(Catalog.ErrorAfterWaiting + TimeSpan.FromSeconds(1));

        // Even without a visitor the health probe refreshes the catalog; the warning clears by itself.
        var r = await c.GetAsync("/health");
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.Equal("Healthy", await r.Content.ReadAsStringAsync());
        Assert.Equal(10, f.Services.GetRequiredService<Catalog>().Products.Count);
        Assert.Contains(f.Services.GetRequiredService<Catalog>().Products, u => u.Name == "Aster Executive Bundle");
    }
}

public class StartupTimeTimeoutTest
{
    [Fact]
    public async Task If_the_startup_migration_check_hangs_it_warns_on_timeout_and_continues()
    {
        using var k = new TemporaryFolder();
        var path = k.Alt("locked.db");
        var log = k.Alt("log");

        // Another connection takes an exclusive lock on the file: reading hangs for SQLite's busy wait time (30 seconds).
        var lockObject = new SqliteConnection($"Data Source={path};Pooling=False");
        lockObject.Open();
        using (var cmd = lockObject.CreateCommand())
        {
            cmd.CommandText = "PRAGMA journal_mode=DELETE; CREATE TABLE t(a); BEGIN EXCLUSIVE;";
            cmd.ExecuteNonQuery();
        }

        TimeSpan passing;
        using (var f = TestDatabase.Site($"Data Source={path}", new()
        {
            ["Database:StartupTimeTimeoutSeconds"] = "1",
            ["Operations:LogFolder"] = log,
        }))
        {
            var duration = Stopwatch.StartNew();
            _ = f.Services; // startup (DataPrepareAsync) runs here
            passing = duration.Elapsed;
            lockObject.Dispose();
        }

        Assert.True(passing < TimeSpan.FromSeconds(10), $"startup took {passing}");
        var file = Assert.Single(Directory.GetFiles(log, "commerce-*.log"));
        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        var text = await new StreamReader(stream).ReadToEndAsync();
        Assert.Contains("The startup migration check did not finish within 1 seconds", text);
        Assert.Contains("pending migration unknown (timeout)", text);
    }
}
