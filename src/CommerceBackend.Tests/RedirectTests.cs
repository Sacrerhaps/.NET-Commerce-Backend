using System.Net;
using CommerceBackend.Tests.Infrastructure;
using CommerceBackend.Web.Infrastructure;
using CommerceBackend.Web.Data;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CommerceBackend.Tests;

/// <summary>A site that writes the redirect rows once and belongs to this test class only (it does not disturb the shared fixture).</summary>
public sealed class RedirectSite : IDisposable
{
    public CommerceFactory F { get; } = new();

    public RedirectSite()
    {
        using var db = F.Db();
        void Add(string old, string newValue, int code = 301, bool active = true)
        {
            var (path, query) = RedirectKey.Separate(old);
            db.Redirects.Add(new Redirect { OldPath = path, OldQuery = query, NewPath = newValue, Code = code, Active = active });
        }

        Add("/u/ada-titled-manager-chair-ada-01", "/product/aster-executive-bundle");
        Add("/k/Office Chairs", "/products/manager-chairs");
        Add("/search", "/products");
        Add("/search?q=chair", "/products?q=chair");
        Add("/list?color=black&type=single", "/products/waiting");
        Add("/temporary", "/products", code: 302);
        Add("/closed", "/products", active: false);
        Add("/img/logo-commerce.svg", "/img/new-logo.svg");   // an existing static file: the record wins
        Add("/loop-a", "/loop-b");
        Add("/loop-b", "/loop-a");
        Add("/itself", "/Itself/");
        Add("/query-loop", "/query-loop?x=1");                // a path-only record also catches its own target
        Add("/chain-1", "/chain-2");
        Add("/chain-2", "/products/executive-bundles");
        db.SaveChanges();
    }

    public void Dispose() => F.Dispose();
}

public class RedirectSearchLayerTests(RedirectSite s) : IClassFixture<RedirectSite>
{
    HttpClient Client => s.F.Client();

    [Theory]
    [InlineData("/u/ada-titled-manager-chair-ada-01", "/product/aster-executive-bundle")]
    [InlineData("/u/ada-titled-manager-chair-ada-01/", "/product/aster-executive-bundle")]
    [InlineData("/U/Ada-Titled-Manager-Chair-ADA-01", "/product/aster-executive-bundle")]
    [InlineData("/u//ada-titled-manager-chair-ada-01//", "/product/aster-executive-bundle")]
    [InlineData("/u/ada-titled-manager-chair-ada-01?utm_source=fb&x=1", "/product/aster-executive-bundle")]
    [InlineData("/k/office%20chairs", "/products/manager-chairs")]
    [InlineData("/k/Office%20Chairs/", "/products/manager-chairs")]
    [InlineData("/K/OFF%C4%B0CE%20CHAIRS", "/products/manager-chairs")]
    [InlineData("/chain-1", "/products/executive-bundles")]   // the chain collapses to a single step
    [InlineData("/img/logo-commerce.svg", "/img/new-logo.svg")]
    public async Task An_old_address_is_redirected_permanently(string request, string target)
    {
        var r = await Client.GetAsync(request);
        Assert.Equal(HttpStatusCode.MovedPermanently, r.StatusCode);
        Assert.Equal(target, r.Headers.Location?.OriginalString);
    }

    [Theory]
    [InlineData("/search?q=chair", "/products?q=chair")]
    [InlineData("/search?Q=Chair&utm_source=x", "/products?q=chair")]
    [InlineData("/search?q=desk", "/products")]
    [InlineData("/search", "/products")]
    [InlineData("/list?type=single&color=black", "/products/waiting")]
    [InlineData("/list?color=Black&type=single&fbclid=abc", "/products/waiting")]
    public async Task A_record_specific_to_a_query_comes_before_a_path_only_record(string request, string target)
    {
        var r = await Client.GetAsync(request);
        Assert.Equal(HttpStatusCode.MovedPermanently, r.StatusCode);
        Assert.Equal(target, r.Headers.Location?.OriginalString);
    }

    [Fact]
    public async Task HEAD_is_redirected_too()
    {
        var r = await Client.SendAsync(new HttpRequestMessage(HttpMethod.Head, "/u/ada-titled-manager-chair-ada-01"));
        Assert.Equal(HttpStatusCode.MovedPermanently, r.StatusCode);
        Assert.Equal("/product/aster-executive-bundle", r.Headers.Location?.OriginalString);
    }

    [Fact]
    public async Task POST_is_not_redirected()
    {
        var r = await Client.PostAsync("/u/ada-titled-manager-chair-ada-01", new StringContent(""));
        Assert.NotEqual(HttpStatusCode.MovedPermanently, r.StatusCode);
        Assert.Null(r.Headers.Location);
    }

    [Fact]
    public async Task The_code_in_the_record_is_used()
    {
        var r = await Client.GetAsync("/temporary");
        Assert.Equal(HttpStatusCode.Found, r.StatusCode);
        Assert.Equal("/products", r.Headers.Location?.OriginalString);
    }

    [Theory]
    [InlineData("/u/no-such-product")]
    [InlineData("/closed")]                // an inactive record
    [InlineData("/list")]                 // there is a record only for a specific query
    [InlineData("/list?color=black")]
    public async Task An_unmatched_address_stays_404(string request)
    {
        var r = await Client.GetAsync(request);
        Assert.Equal(HttpStatusCode.NotFound, r.StatusCode);
        Assert.Null(r.Headers.Location);
    }

    [Theory]
    [InlineData("/loop-a")]
    [InlineData("/loop-b")]
    [InlineData("/itself")]
    [InlineData("/Itself/")]
    [InlineData("/query-loop")]
    [InlineData("/query-loop?x=1")]
    public async Task A_record_that_loops_or_returns_to_itself_is_not_applied(string request)
    {
        var r = await Client.GetAsync(request);
        Assert.Equal(HttpStatusCode.NotFound, r.StatusCode);
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/products")]
    [InlineData("/products/executive-bundles")]
    [InlineData("/product/aster-executive-bundle")]
    [InlineData("/img/favicon.svg")]
    public async Task New_site_addresses_are_not_affected(string request)
    {
        var r = await Client.GetAsync(request);
        Assert.NotEqual(HttpStatusCode.MovedPermanently, r.StatusCode);   // an address that is not in the map is not redirected
        Assert.NotEqual(HttpStatusCode.Found, r.StatusCode);
        Assert.Null(r.Headers.Location);
    }

    [Fact]
    public void Only_valid_records_remain_in_the_map()
    {
        // 14 rows: 1 inactive, 2 loop, 1 self-redirect and 1 query loop are dropped.
        Assert.Equal(9, s.F.Services.GetRequiredService<RedirectCache>().Quantity);
    }
}

/// <summary>Cache refresh: every test sets up its own site.</summary>
public class RedirectCacheTests
{
    [Fact]
    public async Task The_cache_refreshes_at_once_when_a_row_is_saved()
    {
        using var f = new CommerceFactory();
        var client = f.Client();
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/old-page")).StatusCode);

        using (var db = f.Db())
        {
            db.Redirects.Add(new Redirect { OldPath = "/old-page", NewPath = "/products" });
            db.SaveChanges();
        }
        var r = await client.GetAsync("/old-page");
        Assert.Equal(HttpStatusCode.MovedPermanently, r.StatusCode);
        Assert.Equal("/products", r.Headers.Location?.OriginalString);

        using (var db = f.Db())
        {
            db.Redirects.Single(x => x.OldPath == "/old-page").NewPath = "/products/executive-bundles";
            await db.SaveChangesAsync();
        }
        r = await client.GetAsync("/old-page");
        Assert.Equal("/products/executive-bundles", r.Headers.Location?.OriginalString);

        using (var db = f.Db())
        {
            db.Redirects.Remove(db.Redirects.Single(x => x.OldPath == "/old-page"));
            db.SaveChanges();
        }
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/old-page")).StatusCode);
    }

    [Fact]
    public async Task A_write_by_another_process_is_seen_at_the_latest_when_the_maximum_lifetime_ends()
    {
        var clock = new ManualClock(DateTimeOffset.UtcNow);
        using var main = new CommerceFactory();
        var f = main.WithWebHostBuilder(b => b.ConfigureTestServices(s => s.AddSingleton<TimeProvider>(clock)));
        var client = f.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        CommerceDb Db() => f.Services.GetRequiredService<IDbContextFactory<CommerceDb>>().CreateDbContext();

        using (var db = Db())
        {
            db.Redirects.Add(new Redirect { OldPath = "/other", NewPath = "/products" });
            db.SaveChanges();
        }
        Assert.Equal("/products", (await client.GetAsync("/other")).Headers.Location?.OriginalString);

        // A write that does not go through SaveChanges (such as the console or manual SQL): the interceptor does not see it and the version does not rise.
        using (var db = Db())
            db.Redirects.Where(x => x.OldPath == "/other").ExecuteUpdate(x => x.SetProperty(y => y.NewPath, "/products/executive-bundles"));
        Assert.Equal("/products", (await client.GetAsync("/other")).Headers.Location?.OriginalString);

        clock.Advance(RedirectCache.MaxLifetime + TimeSpan.FromSeconds(1));
        Assert.Equal("/products/executive-bundles", (await client.GetAsync("/other")).Headers.Location?.OriginalString);
    }

    [Fact]
    public void The_version_rises_only_on_a_successful_redirect_save()
    {
        using var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();
        var version = new RedirectVersion();
        var o = new DbContextOptionsBuilder<CommerceDb>().UseSqlite(connection).AddInterceptors(new RedirectChangeInterceptor(version)).Options;
        using (var db = new CommerceDb(o)) db.Database.Migrate();

        using (var db = new CommerceDb(o))
        {
            db.Settings.Add(new Setting { Key = "Phone", Value = "0212" });
            db.SaveChanges();
        }
        Assert.Equal(0, version.Value);

        using (var db = new CommerceDb(o))
        {
            db.Redirects.Add(new Redirect { OldPath = "/a", NewPath = "/b" });
            db.SaveChanges();
        }
        Assert.Equal(1, version.Value);

        using (var db = new CommerceDb(o))
        {
            db.Redirects.Add(new Redirect { OldPath = "/a", NewPath = "/c" });   // the same key: unique index
            Assert.Throws<DbUpdateException>(() => db.SaveChanges());
        }
        Assert.Equal(1, version.Value);
    }

    /// <summary>
    /// The panel runs every POST (and undo) inside a transaction: if the version rose before the commit, a request in between would build the map from old
    /// data and store it under the new version, and the new 301 would stay invisible for up to 5 minutes (the same rule as CatalogChangeInterceptor).
    /// </summary>
    [Fact]
    public void In_a_user_transaction_the_version_rises_after_the_commit_and_does_not_rise_if_rolled_back()
    {
        using var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();
        var version = new RedirectVersion();
        var o = new DbContextOptionsBuilder<CommerceDb>().UseSqlite(connection).AddInterceptors(new RedirectChangeInterceptor(version)).Options;
        using (var db = new CommerceDb(o)) db.Database.Migrate();

        using (var db = new CommerceDb(o))
        {
            using var operation = db.Database.BeginTransaction();
            db.Redirects.Add(new Redirect { OldPath = "/a", NewPath = "/b" });
            db.SaveChanges();
            Assert.Equal(0, version.Value);
            operation.Rollback();
        }
        Assert.Equal(0, version.Value);

        using (var db = new CommerceDb(o))
        {
            using var operation = db.Database.BeginTransaction();
            db.Redirects.Add(new Redirect { OldPath = "/a", NewPath = "/b" });
            db.SaveChanges();
            db.Redirects.Add(new Redirect { OldPath = "/c", NewPath = "/d" });
            db.SaveChanges();
            Assert.Equal(0, version.Value); // not committed yet
            operation.Commit();
        }
        Assert.Equal(1, version.Value); // two saves in the same transaction give a single rise

        using (var db = new CommerceDb(o))
        {
            db.Redirects.Single(x => x.OldPath == "/c").Active = false; // a save without a transaction: immediately
            db.SaveChanges();
        }
        Assert.Equal(2, version.Value);
    }

    sealed class ManualClock(DateTimeOffset start) : TimeProvider
    {
        DateTimeOffset now = start;
        public override DateTimeOffset GetUtcNow() => now;
        public void Advance(TimeSpan duration) => now += duration;
    }
}
