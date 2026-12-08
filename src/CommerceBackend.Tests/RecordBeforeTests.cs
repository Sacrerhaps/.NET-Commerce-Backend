using System.Net;
using CommerceBackend.Tests.Infrastructure;
using CommerceBackend.Web.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CommerceBackend.Tests;

/// <summary>
/// CommerceDb.RecordBefore: detached updates, retrying after a failed save, a new product taking an old slug,
/// more than 2 decimal places, and redirects that point to a product whose slug changes.
/// </summary>
public class RecordBeforeTests
{
    static Task Save(CommerceDb db, bool asyncValue) => asyncValue ? db.SaveChangesAsync() : Task.FromResult(db.SaveChanges());

    static void SetStockCode(TestDb t, int productId, string code)
    {
        using var db = t.New();
        db.Variants.Single(x => x.ProductId == productId).StockCode = code;
        db.SaveChanges();
    }

    // --- Detached update (panel form, Update / Attach + Modified) ---

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Detached_variant_update_saves_the_new_price(bool asyncValue)
    {
        using var t = new TestDb();
        var id = t.ProductAdd(price: 11_000m);
        ProductVariant v;
        using (var db = t.New()) v = db.Variants.AsNoTracking().Single(x => x.ProductId == id);

        v.GrossPrice = 12_500m;  // object coming back from a form
        using (var db = t.New())
        {
            db.Variants.Update(v);
            await Save(db, asyncValue);
        }

        using var read = t.New();
        Assert.Equal(12_500m, read.Variants.Single(x => x.ProductId == id).GrossPrice);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Detached_update_that_changes_only_the_name_keeps_the_price(bool asyncValue)
    {
        using var t = new TestDb();
        var id = t.ProductAdd(price: 11_000m);
        ProductVariant v;
        using (var db = t.New()) v = db.Variants.AsNoTracking().Single(x => x.ProductId == id);

        v.Name = "Only name changed";
        using (var db = t.New())
        {
            db.Variants.Update(v);
            await Save(db, asyncValue);
        }

        using var read = t.New();
        Assert.Equal("Only name changed", read.Variants.Single().Name);
        Assert.Equal(11_000m, read.Variants.Single().GrossPrice);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Detached_product_update_writes_slug_history(bool asyncValue)
    {
        using var t = new TestDb();
        var id = t.ProductAdd(slug: "old-name");
        Product u;
        using (var db = t.New()) u = db.Products.AsNoTracking().Single(x => x.Id == id);

        u.Slug = "new-name";
        using (var db = t.New())
        {
            db.Attach(u).State = EntityState.Modified;
            await Save(db, asyncValue);
        }

        using var read = t.New();
        var g = Assert.Single(read.SlugHistory.ToList());
        Assert.Equal("old-name", g.OldSlug);
        Assert.Equal(id, g.ProductId);
    }

    [Fact]
    public async Task Detached_slug_change_maps_the_old_slug_to_the_new_one()
    {
        using var f = new CommerceFactory();
        var id = ProductAdd(f, "broken-desk");
        Product copy;
        using (var db = f.Db()) copy = db.Products.AsNoTracking().Single(x => x.Id == id);

        copy.Slug = "broken-desk-2";
        using (var db = f.Db())
        {
            db.Products.Update(copy);
            await db.SaveChangesAsync();
        }

        // The old slug maps to the new slug in the catalog.
        Assert.Equal("broken-desk-2", f.Services.GetRequiredService<CommerceBackend.Web.Catalog>().CurrentSlug("broken-desk"));
    }

    // --- Retrying a save on the same context after a failure ---

    [Fact]
    public void Slug_history_is_written_once_after_a_failed_save()
    {
        using var t = new TestDb();
        SetStockCode(t, t.ProductAdd(slug: "full"), "DSK-1");
        var id = t.ProductAdd(slug: "old-name");

        using var db = t.New();
        db.Products.Single(x => x.Id == id).Slug = "new-name";
        var conflicting = new ProductVariant { ProductId = id, Name = "Extra", StockCode = "DSK-1", GrossPrice = 1_000m, VatRate = 10m };
        db.Variants.Add(conflicting);
        Assert.Throws<DbUpdateException>(() => db.SaveChanges());

        conflicting.StockCode = "DSK-9";
        db.SaveChanges();

        using var read = t.New();
        var g = Assert.Single(read.SlugHistory.ToList());
        Assert.Equal("old-name", g.OldSlug);
        Assert.Equal(id, g.ProductId);
    }

    [Fact]
    public void No_history_is_written_when_the_slug_is_reverted_after_a_failed_save()
    {
        using var t = new TestDb();
        SetStockCode(t, t.ProductAdd(slug: "full"), "DSK-1");
        var id = t.ProductAdd(slug: "old-name");

        using var db = t.New();
        var u = db.Products.Single(x => x.Id == id);
        u.Slug = "new-name";
        var conflicting = new ProductVariant { ProductId = id, Name = "Extra", StockCode = "DSK-1", GrossPrice = 1_000m, VatRate = 10m };
        db.Variants.Add(conflicting);
        Assert.Throws<DbUpdateException>(() => db.SaveChanges());

        u.Slug = "old-name";   // reverted
        conflicting.StockCode = "DSK-9";
        db.SaveChanges();

        using var read = t.New();
        Assert.Empty(read.SlugHistory.ToList());
    }

    // --- A new product takes another product's old slug ---

    [Fact]
    public void Stale_history_row_is_removed_when_a_new_product_takes_the_old_slug()
    {
        using var t = new TestDb();
        var a = t.ProductAdd(slug: "shared");
        using (var db = t.New()) { db.Products.Single(x => x.Id == a).Slug = "a-new"; db.SaveChanges(); }  // shared → A

        t.ProductAdd(slug: "shared");  // the new product took "shared": a current slug wins over history

        using var read = t.New();
        Assert.Empty(read.SlugHistory.Where(x => x.OldSlug == "shared").ToList());
    }

    [Fact]
    public void No_history_row_when_a_product_added_in_the_same_save_takes_the_freed_slug()
    {
        using var t = new TestDb();
        var a = t.ProductAdd(slug: "shared");

        using (var db = t.New())
        {
            // Deliberately reversed order: the added product is tracked before the product that frees the slug.
            var c = new Product { Slug = "shared", Name = "C" };
            c.Variants.Add(new ProductVariant { Name = "Standard", GrossPrice = 1_000m, VatRate = 10m });
            db.Products.Add(c);
            db.Products.Single(x => x.Id == a).Slug = "a-new";
            db.SaveChanges();
        }

        using var read = t.New();
        Assert.Empty(read.SlugHistory.Where(x => x.OldSlug == "shared").ToList());
    }

    // --- More than 2 decimals (SQL Server decimal(18,2) rounds, SQLite stores as is) ---

    [Fact]
    public void Extra_decimal_places_are_rounded_on_save()
    {
        using var t = new TestDb();
        var id = t.ProductAdd(price: 1_481.472m);
        using (var db = t.New())
        {
            db.Variants.Add(new ProductVariant { ProductId = id, Name = "Extra", GrossPrice = 0.005m, VatRate = 20.004m });
            db.SaveChanges();
        }

        using var read = t.New();
        var v = read.Variants.OrderBy(x => x.Id).ToList();
        Assert.Equal(1_481.47m, v[0].GrossPrice);
        Assert.Equal(0.01m, v[1].GrossPrice);   // MoneyMath: AwayFromZero
        Assert.Equal(20m, v[1].VatRate);
    }

    [Fact]
    public void Rewriting_a_price_with_the_raw_value_keeps_the_rounded_value()
    {
        using var t = new TestDb();
        var id = t.ProductAdd(price: 1_481.47m);  // as stored in SQL Server
        using (var db = t.New())
        {
            db.Variants.Single(x => x.ProductId == id).GrossPrice = 1_481.472m;  // an import writes the raw value again
            db.SaveChanges();
        }

        using var read = t.New();
        Assert.Equal(1_481.47m, read.Variants.Single().GrossPrice);
    }

    [Fact]
    public void Color_difference_and_part_price_effect_are_rounded()
    {
        using var t = new TestDb();
        var bundle = t.ProductAdd(slug: "bundle");
        var part = t.ProductAdd(slug: "part");
        using (var db = t.New())
        {
            var group = new ColorGroup { Name = "Fabric" };
            var color = new Color { ColorGroup = group, Name = "Gray" };
            db.ColorOptions.Add(new ProductColorOption { ProductId = bundle, ColorGroup = group, Color = color, PriceDifference = 10.555m });
            db.BundleParts.Add(new BundlePart { BundleProductId = bundle, PartProductId = part, PriceEffect = -99.994m });
            db.SaveChanges();
        }

        using var read = t.New();
        Assert.Equal(10.56m, read.ColorOptions.Single().PriceDifference);
        Assert.Equal(-99.99m, read.BundleParts.Single().PriceEffect);
    }

    // --- Redirect targets when a slug changes ---

    [Fact]
    public void Slug_change_moves_redirects_that_point_to_the_old_product_address()
    {
        using var t = new TestDb();
        var id = t.ProductAdd(slug: "desk");
        using (var db = t.New())
        {
            db.Redirects.AddRange(
                new Redirect { OldPath = "/old-1", NewPath = "/product/desk" },
                new Redirect { OldPath = "/old-2", NewPath = "/product/desk?color=white" },
                new Redirect { OldPath = "/old-3", NewPath = "/product/desk-leg" },
                new Redirect { OldPath = "/old-4", NewPath = "/products/desk" });
            db.SaveChanges();
        }

        using (var db = t.New())
        {
            db.Products.Single(x => x.Id == id).Slug = "desk-new";
            db.SaveChanges();
        }

        using var read = t.New();
        var h = read.Redirects.ToDictionary(x => x.OldPath, x => x.NewPath);
        Assert.Equal("/product/desk-new", h["/old-1"]);
        Assert.Equal("/product/desk-new?color=white", h["/old-2"]);
        Assert.Equal("/product/desk-leg", h["/old-3"]);   // exact slug only, not a prefix
        Assert.Equal("/products/desk", h["/old-4"]);
    }

    [Fact]
    public void Chained_slug_changes_in_one_save_do_not_mix_up_redirects()
    {
        using var t = new TestDb();
        var a = t.ProductAdd(slug: "x");
        var b = t.ProductAdd(slug: "y");
        using (var db = t.New())
        {
            db.Redirects.AddRange(
                new Redirect { OldPath = "/old-x", NewPath = "/product/x" },
                new Redirect { OldPath = "/old-y", NewPath = "/product/y" });
            db.SaveChanges();
        }

        using (var db = t.New())
        {
            db.Products.Single(u => u.Id == a).Slug = "y";   // A takes the slug that B frees
            db.Products.Single(u => u.Id == b).Slug = "z";
            db.SaveChanges();
        }

        using var read = t.New();
        var h = read.Redirects.ToDictionary(x => x.OldPath, x => x.NewPath);
        Assert.Equal("/product/y", h["/old-x"]);
        Assert.Equal("/product/z", h["/old-y"]);
        var history = read.SlugHistory.ToDictionary(x => x.OldSlug, x => x.ProductId);
        Assert.Equal(a, history["x"]);
        Assert.False(history.ContainsKey("y"));   // "y" is now A's current slug
    }

    [Fact]
    public async Task After_a_slug_change_the_old_address_redirects_to_the_new_product_in_one_step()
    {
        using var f = new CommerceFactory();
        var id = ProductAdd(f, "audit-desk");
        using (var db = f.Db())
        {
            db.Redirects.Add(new Redirect { OldPath = "/u/audit-desk", NewPath = "/product/audit-desk" });
            db.SaveChanges();
        }

        var c = f.Client();
        var before = await c.GetAsync("/u/audit-desk");   // the redirect cache is built in this state
        Assert.Equal(HttpStatusCode.MovedPermanently, before.StatusCode);
        Assert.Equal("/product/audit-desk", Position(before));

        using (var db = f.Db())
        {
            db.Products.Single(x => x.Id == id).Slug = "audit-desk-2";
            db.SaveChanges();
        }

        var after = await c.GetAsync("/u/audit-desk");
        Assert.Equal(HttpStatusCode.MovedPermanently, after.StatusCode);
        Assert.Equal("/product/audit-desk-2", Position(after));
        Assert.NotNull(f.Services.GetRequiredService<CommerceBackend.Web.Catalog>().Find("audit-desk-2"));
    }

    static int ProductAdd(CommerceFactory f, string slug)
    {
        using var db = f.Db();
        var u = new Product { Slug = slug, Name = slug };
        u.Categories.Add(new ProductCategory { Category = db.Categories.OrderBy(k => k.Id).First(), Primary = true });
        u.Variants.Add(new ProductVariant { Name = "Standard", GrossPrice = 9_000m, VatRate = 10m });
        db.Products.Add(u);
        db.SaveChanges();
        return u.Id;
    }

    static string Position(HttpResponseMessage r)
    {
        var l = r.Headers.Location!;
        return l.IsAbsoluteUri ? l.PathAndQuery : l.OriginalString;
    }
}
