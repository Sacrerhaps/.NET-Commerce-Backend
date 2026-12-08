using CommerceBackend.Tests.Infrastructure;
using CommerceBackend.Web.Data;
using Microsoft.EntityFrameworkCore;

namespace CommerceBackend.Tests;

public class DataTests
{
    [Fact]
    public void When_the_slug_changes_the_old_one_goes_to_history_and_is_cleaned_up_when_reverted()
    {
        using var t = new TestDb();
        var id = t.ProductAdd(slug: "old-name");

        using (var db = t.New())
        {
            db.Products.Single(x => x.Id == id).Slug = "new-name";
            db.SaveChanges();
        }
        using (var db = t.New())
            Assert.Equal("old-name", Assert.Single(db.SlugHistory.ToList()).OldSlug);

        using (var db = t.New())
        {
            db.Products.Single(x => x.Id == id).Slug = "old-name";  // reverted: "old-name" is current again, so there must be no redirect
            db.SaveChanges();
        }
        using var last = t.New();
        Assert.Equal("new-name", Assert.Single(last.SlugHistory.ToList()).OldSlug);
    }

    [Fact]
    public void If_an_old_slug_passes_to_another_product_it_redirects_to_the_last_owner()
    {
        using var t = new TestDb();
        var a = t.ProductAdd(slug: "shared");
        var b = t.ProductAdd(slug: "b-product");

        using (var db = t.New()) { db.Products.Single(x => x.Id == a).Slug = "a-new"; db.SaveChanges(); }  // shared → A
        using (var db = t.New()) { db.Products.Single(x => x.Id == b).Slug = "shared"; db.SaveChanges(); }   // B took "shared": A's row is dead
        using (var db = t.New()) { db.Products.Single(x => x.Id == b).Slug = "b-last"; db.SaveChanges(); }   // shared → B

        using var last = t.New();
        var row = last.SlugHistory.Single(x => x.OldSlug == "shared");
        Assert.Equal(b, row.ProductId);
    }

    [Fact]
    public void Timestamps_are_UTC_and_the_creation_date_does_not_change()
    {
        using var t = new TestDb();
        var id = t.ProductAdd();
        DateTime creation;
        using (var db = t.New())
        {
            var u = db.Products.Single(x => x.Id == id);
            Assert.Equal(DateTimeKind.Utc, u.CreationDate.Kind);
            creation = u.CreationDate;
            u.CreationDate = DateTime.UtcNow.AddYears(-5);  // an attempt to tamper by hand
            u.Name = "Changed";
            db.SaveChanges();
        }
        using var read = t.New();
        var last = read.Products.Single(x => x.Id == id);
        Assert.Equal(creation, last.CreationDate);
        Assert.True(last.UpdateDate >= creation);
    }

    [Fact]
    public void The_catalog_version_rises_only_on_a_storefront_change()
    {
        using var t = new TestDb();
        var before = t.Version.Value;
        t.ProductAdd();
        Assert.True(t.Version.Value > before);

        var search = t.Version.Value;
        using (var db = t.New())
        {
            db.Settings.Add(new Setting { Key = "Phone", Value = "0212" });
            db.SaveChanges();
        }
        Assert.Equal(search, t.Version.Value);
    }

    [Fact]
    public void The_same_stock_code_cannot_be_on_two_variants()
    {
        using var t = new TestDb();
        var id = t.ProductAdd();
        using var db = t.New();
        db.Variants.Add(new ProductVariant { ProductId = id, Name = "A", StockCode = "DSK-1", GrossPrice = 1, VatRate = 10 });
        db.Variants.Add(new ProductVariant { ProductId = id, Name = "B", StockCode = "DSK-1", GrossPrice = 1, VatRate = 10 });
        Assert.Throws<DbUpdateException>(() => db.SaveChanges());
    }
}
