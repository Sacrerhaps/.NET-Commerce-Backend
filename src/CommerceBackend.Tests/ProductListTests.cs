using System.Data.Common;
using System.Net;
using CommerceBackend.Tests.Infrastructure;
using CommerceBackend.Web.Pages.Admin.Products;
using CommerceBackend.Web.Data;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Routing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Primitives;

namespace CommerceBackend.Tests;

/// <summary>Counts commands sent to the database (N+1 check).</summary>
sealed class CommandCounter : DbCommandInterceptor
{
    public int Number;
    public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData,
        InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref Number);
        return ValueTask.FromResult(result);
    }

    public override ValueTask<InterceptionResult<object>> ScalarExecutingAsync(DbCommand command, CommandEventData eventData,
        InterceptionResult<object> result, CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref Number);
        return ValueTask.FromResult(result);
    }
}

/// <summary>In-memory SQLite with a command counter attached and no server (volume and query count tests).</summary>
sealed class CountingDb : IDisposable
{
    readonly SqliteConnection connection = new("Data Source=:memory:");
    readonly DbContextOptions<CommerceDb> option;
    public CommandCounter Counter { get; } = new();

    public CountingDb()
    {
        connection.Open();
        option = new DbContextOptionsBuilder<CommerceDb>().UseSqlite(connection).AddInterceptors(Counter).Options;
        using var db = New();
        db.Database.Migrate();
    }

    public CommerceDb New() => new(option);

    /// <summary>
    /// Volume data: a number of products, a total number of variants (3 or 4 per product) and 13 categories. Product i: "Volume Product {i}",
    /// slug "volume-product-{i:D4}", manufacturer code "HCM {i}" (every 7th product is added manually: no code), every 5th product inactive.
    /// </summary>
    public void VolumeUpload(int product, int variant)
    {
        using var _ = OperationPerformer.System("volume-test");
        using var db = New();
        var categories = Enumerable.Range(1, 13).Select(i => new Category { Slug = $"category-{i}", Name = $"Category {i}", Order = i }).ToList();
        db.Categories.AddRange(categories);
        db.SaveChanges();
        var most = variant - product * 3;
        for (var part = 0; part < product; part += 250)
        {
            using var d = New();
            for (var i = part; i < Math.Min(product, part + 250); i++)
            {
                var u = new Product
                {
                    Slug = $"volume-product-{i:D4}",
                    Name = $"Volume Product {i}",
                    ManufacturerCode = i % 7 == 0 ? null : $"HCM {i}",
                    Active = i % 5 != 0,
                };
                u.Categories.Add(new ProductCategory { CategoryId = categories[i % 13].Id, Primary = true });
                u.Images.Add(new ProductImage { Path = $"/img/h{i}.webp" });
                for (var j = 0; j < (i < most ? 4 : 3); j++)
                    u.Variants.Add(new ProductVariant { Name = $"V{j}", StockCode = $"S{i}-{j}", GrossPrice = 1000 + i + j, VatRate = 10, Order = j });
                d.Products.Add(u);
            }
            d.SaveChanges();
        }
    }

    public void Dispose() => connection.Dispose();
}

/// <summary>
/// Product list: inactive and temporary products are listed; pagination reaches all 2042 products; a list request makes a
/// fixed number of queries; code search matches by the manufacturer code rule; "added manually" returns only products with an empty
/// code; the "not ready to publish" filter gives the same result as the publication check.
/// </summary>
public class ProductListTests
{
    static QueryCollection Query(Dictionary<string, StringValues> d) => new(d);

    static ProductListModel Model(CommerceDb db, int page = 1) => new(db)
    {
        PageContext = new PageContext(new ActionContext(new DefaultHttpContext(), new RouteData(), new CompiledPageActionDescriptor())),
        SitePage = page,
    };

    [Fact]
    public async Task Volume_of_2042_products_and_7745_variants_is_fully_reachable_with_a_constant_query_count()
    {
        using var t = new CountingDb();
        t.VolumeUpload(2042, 7745);
        using (var db = t.New())
        {
            Assert.Equal(2042, db.Products.Count());
            Assert.Equal(7745, db.Variants.Count());
        }

        var seen = new HashSet<int>();
        var queries = new List<int>();
        for (var s = 1; s <= 42; s++)
        {
            using var db = t.New();
            var m = Model(db, s);
            var before = t.Counter.Number;
            await m.UploadAsync(new ProductFilter());
            queries.Add(t.Counter.Number - before);
            Assert.Equal(2042, m.List.Info.Total);
            Assert.Equal(41, m.List.Info.PageCount);
            foreach (var u in m.List.Items) seen.Add(u.Id);
            if (s == 41) Assert.Equal(42, m.List.Items.Count);
            if (s == 42) Assert.Equal(41, m.List.Info.SitePage); // an out-of-range page is clamped to the last page
        }
        Assert.Equal(2042, seen.Count);
        // Inactive products are listed too (every 5th product is inactive).
        using (var db = t.New())
        {
            var m = Model(db);
            await m.UploadAsync(ProductFilter.Read(Query(new() { ["status"] = "inactive" })));
            Assert.Equal(409, m.List.Info.Total);
            Assert.Equal(409, m.Numbers.Inactive);
            Assert.Equal(1633, m.Numbers.Published);
        }

        // The query count does not depend on the number of rows: a 50-row, a 42-row and a single-row page use the same number of commands.
        Assert.Single(queries.Distinct());
        using (var db = t.New())
        {
            var m = Model(db);
            var before = t.Counter.Number;
            await m.UploadAsync(ProductFilter.Read(Query(new() { ["q"] = "hcm 1999" })));
            Assert.Single(m.List.Items);
            Assert.Equal(queries[0], t.Counter.Number - before);
        }
        Assert.InRange(queries[0], 1, 16);
    }

    [Fact]
    public async Task Price_range_stock_summary_and_last_change_are_filled_for_the_page()
    {
        using var t = new CountingDb();
        t.VolumeUpload(3, 10);
        using var db = t.New();
        var m = Model(db);
        await m.UploadAsync(new ProductFilter());
        var u0 = m.List.Items.Single(x => x.Name == "Volume Product 0");
        Assert.Equal(1000m, u0.Lowest);
        Assert.Equal(1003m, u0.Highest);
        Assert.Equal("₺1.000,00 – ₺1.003,00", ProductListModel.PriceRange(u0));
        Assert.Equal(4, u0.VariantCount);
        Assert.Equal("In stock", u0.StockSummary);
        Assert.Equal(db.Variants.Where(v => v.ProductId == u0.Id).Max(v => v.UpdateDate), u0.LastChange);
        Assert.True(u0.Ready);
        Assert.Equal("Category 1", u0.Category);
        Assert.Equal("/img/h0.webp", u0.Cover);
    }

    [Theory]
    [InlineData("kiva01")]
    [InlineData("KIVA 01")]
    [InlineData("kİva-01")] // Turkish-locale input: dotted capital I
    [InlineData("Kiva")]
    public async Task Code_search_matches_by_the_manufacturer_code_rule(string search)
    {
        using var t = new CountingDb();
        t.VolumeUpload(30, 90);
        using (var db = t.New())
        {
            db.Products.Single(x => x.Slug == "volume-product-0003").ManufacturerCode = "kiva-01";
            db.SaveChanges();
            Assert.Equal("KIVA 01", db.Products.Single(x => x.Slug == "volume-product-0003").ManufacturerCode);
        }
        using var d = t.New();
        var m = Model(d);
        await m.UploadAsync(ProductFilter.Read(Query(new() { ["q"] = search })));
        Assert.Equal("volume-product-0003", Assert.Single(m.List.Items).Slug);
    }

    [Fact]
    public async Task Name_search_ignores_Turkish_letters_and_case_and_stock_codes_are_searched_too()
    {
        using var t = new CountingDb();
        t.VolumeUpload(20, 60);
        using (var db = t.New())
        {
            var u = db.Products.Single(x => x.Slug == "volume-product-0004");
            u.Name = "Upholstered Frequent Chair";
            u.Slug = "upholstered-frequent-chair";
            db.SaveChanges();
        }
        foreach (var search in new[] { "UPHOLSTERED", "upholstered", "frequent chair", "Chair Upholstered" })
        {
            using var d = t.New();
            var m = Model(d);
            await m.UploadAsync(ProductFilter.Read(Query(new() { ["q"] = search })));
            Assert.True(m.List.Items.Count == 1 && m.List.Items[0].Slug == "upholstered-frequent-chair", search);
        }
        using (var d = t.New())
        {
            var m = Model(d);
            await m.UploadAsync(ProductFilter.Read(Query(new() { ["q"] = "s12-2" })));
            Assert.Equal("volume-product-0012", Assert.Single(m.List.Items).Slug);
        }
        using (var d = t.New())
        {
            // LIKE special characters are escaped: "%" does not match everything.
            var m = Model(d);
            await m.UploadAsync(ProductFilter.Read(Query(new() { ["q"] = "%" })));
            Assert.Empty(m.List.Items);
        }
    }

    [Fact]
    public async Task Added_manually_filter_returns_only_products_without_a_manufacturer_code()
    {
        using var t = new CountingDb();
        t.VolumeUpload(50, 150);
        using var db = t.New();
        var m = Model(db);
        await m.UploadAsync(ProductFilter.Read(Query(new() { ["code"] = "none" })));
        var expected = Enumerable.Range(0, 50).Where(i => i % 7 == 0).Select(i => $"volume-product-{i:D4}").ToList();
        Assert.Equal(expected, m.List.Items.Select(x => x.Slug).ToList());
        Assert.All(m.List.Items, x => Assert.Null(x.ManufacturerCode));
        Assert.Equal(expected.Count, m.Numbers.Manual);
    }

    [Fact]
    public async Task Ready_expression_gives_the_same_result_as_the_publication_check()
    {
        using var t = new CountingDb();
        t.VolumeUpload(12, 36);
        using (var db = t.New())
        {
            var u = db.Products.Include(x => x.Variants).Include(x => x.Images).Include(x => x.Categories).ThenInclude(k => k.Category)
                .OrderBy(x => x.Slug).ToList();
            u[1].Images.Clear();                                         // no image
            foreach (var v in u[2].Variants) v.Active = false;             // no active variant
            u[3].Variants[0].GrossPrice = 0;                               // price 0 on a product for sale
            u[4].Variants[0].GrossPrice = 0;
            u[4].SalesType = SalesType.QuoteRequest;                          // price 0 does not block a quote-only product
            u[5].Variants[1].VatRate = 0;                                // no VAT rate
            u[6].WithdrawalException = true;                                     // exception without a justification
            u[7].WithdrawalException = true;
            u[7].ExceptionJustification = "Made to measure";
            u[8].Categories[0].Primary = false;                           // no primary category
            u[9].Categories[0].Category.Active = false;                     // primary category inactive (u[9] is a single product)
            u[10].Variants[0].Active = false;
            u[10].Variants[0].GrossPrice = 0;                              // the price of an inactive variant does not matter
            db.SaveChanges();
        }

        using var d = t.New();
        var sql = d.Products.Where(PublicationCheck.Ready).Select(x => x.Id).OrderBy(x => x).ToList();
        var memory = new List<int>();
        foreach (var id in d.Products.Select(x => x.Id).ToList())
            if (PublicationCheck.Audit((await PublicationCheck.UploadAsync(d, id, tracking: false))!).Ready) memory.Add(id);
        Assert.Equal(memory.OrderBy(x => x), sql);

        var readyNot = d.Products.OrderBy(x => x.Slug).Select(x => new { x.Slug, Ready = sql.Contains(x.Id) }).ToList();
        Assert.Equal([true, false, false, false, true, false, false, true, false, false, true, true], readyNot.Select(x => x.Ready));

        var m = Model(d);
        await m.UploadAsync(ProductFilter.Read(Query(new() { ["ready"] = "no" })));
        Assert.Equal(7, m.List.Info.Total);
        Assert.Equal(7, m.Numbers.ReadyNot);
        Assert.All(m.List.Items, x => Assert.False(x.Ready)); // the row label in the list follows the same rule
    }

    [Fact]
    public async Task List_screen_shows_inactive_and_temporary_products_and_the_selection_goes_to_bulk_operations()
    {
        using var f = Panel.Factory();
        await Panel.StaffAddAsync(f, "content@example.com", Panel.Password, AppRoles.Content);
        var c = await Panel.LogInAsync(f, "content@example.com");
        string inactiveName;
        using (var db = f.Db())
        {
            var u = db.Products.OrderBy(x => x.Id).First();
            u.Active = false;
            inactiveName = u.Name;
            db.SaveChanges();
            Assert.True(db.Products.Count(x => x.Temporary) > 0);
        }

        var html = await c.GetStringAsync("/admin/products");
        Assert.DoesNotContain("Draft —", html);
        using (var db = f.Db())
            foreach (var name in db.Products.Select(x => x.Name).ToList())
                Assert.Contains(name.Replace("&", "&amp;", StringComparison.Ordinal), html);
        Assert.Contains("<span class=\"p-tag\">Inactive</span>", html);
        Assert.Contains("p-tag p-tag--warn\">Temporary</span>", html);
        Assert.Contains("data-guide=\"products\"", html);
        Assert.Contains("action=\"/admin/bulk\"", html);
        Assert.Contains("name=\"scope\" value=\"selected\"", html);
        Assert.Contains("name=\"scope\" value=\"filter\"", html);
        Assert.Contains("data-label=\"Price\"", html); // card view below 820 px

        // The filter is carried into the selection form as hidden fields: "all matching the filter" sends the same set.
        var inactive = await c.GetStringAsync("/admin/products?status=inactive&q=" + Uri.EscapeDataString(inactiveName));
        Assert.Contains("<input type=\"hidden\" name=\"status\" value=\"inactive\">", inactive);
        Assert.Contains("Bulk operation on all 1 matching products", inactive);

        var empty = await c.GetStringAsync("/admin/products?q=no-such-product");
        Assert.Contains("No products match this search and these filters.", empty);
    }

    [Fact]
    public async Task Order_role_and_anonymous_users_cannot_see_the_list()
    {
        using var f = Panel.Factory();
        await Panel.StaffAddAsync(f, "order@example.com", Panel.Password, AppRoles.Order);
        var c = await Panel.LogInAsync(f, "order@example.com");
        Assert.Equal(HttpStatusCode.Forbidden, (await c.GetAsync("/admin/products")).StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, (await Panel.Client(f).GetAsync("/admin/products")).StatusCode);
    }

    [Fact]
    public void Filter_is_read_from_the_query_string_and_written_back_with_the_same_parameters()
    {
        var q = Query(new()
        {
            ["q"] = " desk ", ["category"] = "4", ["status"] = "temporary", ["sales"] = "quoterequest", ["shipping"] = "FreightRequired",
            ["stock"] = "7", ["image"] = "none", ["description"] = "present", ["ready"] = "no", ["code"] = "none",
        });
        var f = ProductFilter.Read(q);
        Assert.Equal("desk", f.Q);
        Assert.Equal(4, f.Category);
        Assert.Equal("temporary", f.Status);
        Assert.Equal(SalesType.QuoteRequest, f.Sales);
        Assert.Equal(ShippingClass.FreightRequired, f.Shipping);
        Assert.Null(f.Stock); // a numeric value is not recognized
        Assert.True(f.Imageless && f.ReadyNot && f.Manual);
        Assert.False(f.Undescribed);
        Assert.Equal(
            "q=desk&category=4&status=temporary&sales=QuoteRequest&shipping=FreightRequired&image=none&ready=no&code=none",
            string.Join("&", f.Parameters().Select(p => $"{p.Key}={p.Value}")));
        Assert.Null(ProductFilter.Read(Query(new() { ["status"] = "deleted" })).Status);
    }
}
