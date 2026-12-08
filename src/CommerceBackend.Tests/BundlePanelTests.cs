using System.Globalization;
using System.Net;
using CommerceBackend.Tests.Infrastructure;
using CommerceBackend.Web.Shared;
using CommerceBackend.Web.Pages.Admin.Products;
using CommerceBackend.Web.Data;
using Microsoft.EntityFrameworkCore;

namespace CommerceBackend.Tests;

/// <summary>
/// The product's Bundle parts tab: adding a product to itself, creating a loop and adding the same part twice are rejected;
/// an inactive part raises a warning; quantity/default/price effect/order are saved; the preview matches
/// MoneyMath.BundlePrice exactly and warns when the difference exceeds 1.
/// </summary>
public class BundlePanelTests
{
    const string Bundle = "aster-executive-bundle";   // ₺520.000

    static void BundleSetUp(CommerceFactory f, params string[] slugs)
    {
        using var db = f.Db();
        foreach (var u in db.Products.Where(x => slugs.Contains(x.Slug))) u.IsBundle = true;
        db.SaveChanges();
    }

    static Task<HttpResponseMessage> AddAsync(CommerceFactory f, HttpClient c, int bundle, int part) =>
        CatalogPanel.PostAsync(c, $"/admin/products/{bundle}/bundle?handler=Add",
            ("Version", CatalogPanel.S(CatalogPanel.ProductVersion(f, bundle))), ("PartProductId", CatalogPanel.S(part)));

    static List<BundlePart> Parts(CommerceFactory f, int bundle)
    {
        using var db = f.Db();
        return db.BundleParts.AsNoTracking().Where(x => x.BundleProductId == bundle).OrderBy(x => x.Order).ThenBy(x => x.Id).ToList();
    }

    static Task<HttpResponseMessage> SaveAsync(CommerceFactory f, HttpClient c, int bundle, IEnumerable<int>? order,
        params (int Id, string Quantity, bool Default, string Price, bool Remove)[] parts)
    {
        var fields = new List<(string, string)> { ("Version", CatalogPanel.S(CatalogPanel.ProductVersion(f, bundle))) };
        for (var i = 0; i < parts.Length; i++)
        {
            var p = parts[i];
            fields.Add(($"Parts[{i}].Id", CatalogPanel.S(p.Id)));
            fields.Add(($"Parts[{i}].Quantity", p.Quantity));
            fields.Add(($"Parts[{i}].PriceEffect", p.Price));
            if (p.Default) fields.Add(($"Parts[{i}].Default", "true"));
            if (p.Remove) fields.Add(($"Parts[{i}].Remove", "true"));
        }
        foreach (var id in order ?? parts.Select(p => p.Id)) fields.Add(("Order", CatalogPanel.S(id)));
        return CatalogPanel.PostAsync(c, $"/admin/products/{bundle}/bundle", [.. fields]);
    }

    [Fact]
    public async Task Self_part_loop_and_duplicate_part_are_rejected_and_an_inactive_part_warns()
    {
        var (f, c, _) = await CatalogPanel.OpenAsync();
        using var _f = f;
        var a = CatalogPanel.ProductId(f, Bundle);
        var b = CatalogPanel.ProductId(f, "ember-mesh-manager-chair");   // ₺21.400
        var d = CatalogPanel.ProductId(f, "ostra-executive-bundle");
        var e = CatalogPanel.ProductId(f, "harbor-executive-bundle");

        // A part cannot be added to a product that is not marked as a bundle.
        var r = await AddAsync(f, c, a, b);
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        Assert.Contains("is not marked as a bundle", await CatalogPanel.BodyAsync(r));
        BundleSetUp(f, Bundle, "ostra-executive-bundle", "harbor-executive-bundle");

        r = await AddAsync(f, c, a, a);
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        Assert.Contains("cannot be a part of itself", await CatalogPanel.BodyAsync(r));

        r = await AddAsync(f, c, a, b);
        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
        Assert.Equal($"/admin/products/{a}/bundle", Panel.Path(r));
        var p = Assert.Single(Parts(f, a));
        Assert.Equal((b, 1, true, 21_400m), (p.PartProductId, p.Quantity, p.Default, p.PriceEffect));

        r = await AddAsync(f, c, a, b);
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        Assert.Contains("is already a part", await CatalogPanel.BodyAsync(r));
        Assert.Single(Parts(f, a));

        // Loop: Ostra to Aster is allowed; Aster to Ostra is a loop. Indirect: with Harbor to Ostra, Aster to Harbor is also a loop.
        Assert.Equal(HttpStatusCode.Redirect, (await AddAsync(f, c, d, a)).StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, (await AddAsync(f, c, e, d)).StatusCode);
        r = await AddAsync(f, c, a, d);
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        Assert.Contains("would create a loop", await CatalogPanel.BodyAsync(r));
        r = await AddAsync(f, c, a, e);
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        Assert.Contains("would create a loop", await CatalogPanel.BodyAsync(r));
        Assert.Single(Parts(f, a));

        // Search: blocked products are listed with the reason and cannot be added.
        var search = WebUtility.HtmlDecode(await c.GetStringAsync($"/admin/products/{a}/bundle?search=executive bundle"));
        Assert.Contains("This is the bundle itself", search);
        Assert.Contains("Loop: this product already contains the bundle as a part", search);
        Assert.Contains("data-guide=\"product-bundle\"", search);
        Assert.Contains("Already a part", WebUtility.HtmlDecode(await c.GetStringAsync($"/admin/products/{a}/bundle?search=EMBER")));

        // Inactive part warning.
        using (var db = f.Db())
        {
            db.Products.Single(x => x.Id == b).Active = false;
            await db.SaveChangesAsync();
        }
        var page = WebUtility.HtmlDecode(await c.GetStringAsync($"/admin/products/{a}/bundle"));
        Assert.Contains("1 part(s) inactive", page);
        Assert.Contains("Inactive product", page);
    }

    [Fact]
    public async Task Parts_are_saved_and_the_preview_matches_BundlePrice_and_warns_on_a_difference_above_one()
    {
        var (f, c, _) = await CatalogPanel.OpenAsync();
        using var _f = f;
        BundleSetUp(f, Bundle);
        var a = CatalogPanel.ProductId(f, Bundle);
        string[] partSlugs = ["ostra-executive-bundle", "ember-mesh-manager-chair", "fjord-mesh-manager-chair", "solo-upholstered-manager-chair"];
        foreach (var s in partSlugs)
            Assert.Equal(HttpStatusCode.Redirect, (await AddAsync(f, c, a, CatalogPanel.ProductId(f, s))).StatusCode);
        var p = Parts(f, a);
        Assert.Equal([1, 2, 3, 4], p.Select(x => x.Order));

        // Invalid quantity and price are rejected and nothing is written.
        var r = await SaveAsync(f, c, a, null, (p[0].Id, "0", true, "300.000", false), (p[1].Id, "1", true, "90.000", false),
            (p[2].Id, "2", false, "15.000", false), (p[3].Id, "1", false, "40.000", false));
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        r = await SaveAsync(f, c, a, null, (p[0].Id, "1", true, "-5", false), (p[1].Id, "1", true, "90.000", false),
            (p[2].Id, "2", false, "15.000", false), (p[3].Id, "1", false, "40.000", false));
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        Assert.Equal(p.Select(x => x.PriceEffect), Parts(f, a).Select(x => x.PriceEffect));

        // Example: desk 300.000 (default), sidetable 90.000 (default), 2 x guest chair 15.000 (optional), library 40.000 (optional).
        r = await SaveAsync(f, c, a, [p[1].Id, p[0].Id, p[2].Id, p[3].Id], (p[0].Id, "1", true, "300.000", false), (p[1].Id, "1", true, "90.000", false),
            (p[2].Id, "2", false, "15.000", false), (p[3].Id, "1", false, "40.000", false));
        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
        var newValue = Parts(f, a);
        Assert.Equal([p[1].Id, p[0].Id, p[2].Id, p[3].Id], newValue.Select(x => x.Id));
        Assert.Equal([(1, true, 90_000m), (1, true, 300_000m), (2, false, 15_000m), (1, false, 40_000m)], newValue.Select(x => (x.Quantity, x.Default, x.PriceEffect)));

        // Preview: parts ₺390.000, bundle ₺520.000, difference ₺130.000 (more than 1: warning); all from MoneyMath.BundlePrice.
        var page = WebUtility.HtmlDecode(await c.GetStringAsync($"/admin/products/{a}/bundle"));
        Assert.Contains("₺390.000,00", page);
        Assert.Contains("₺520.000,00", page);
        Assert.Contains("₺130.000,00", page);
        Assert.Contains("more than 1", page);
        var selection = newValue.Select(x => new PartSelection(x.Default, false, x.Quantity, x.PriceEffect));
        Assert.Equal(130_000m, MoneyMath.BundlePrice(520_000m, selection));                                 // all defaults removed
        var o = BundleRules.Preview(520_000m, newValue.Select(x => (x.Default, x.Quantity, x.PriceEffect)).ToList());
        Assert.Equal((390_000m, 130_000m), (o.PartSum, o.Difference!.Value));
        Assert.Equal(520_000m - 90_000m + 30_000m, MoneyMath.BundlePrice(520_000m,
            newValue.Select(x => new PartSelection(x.Default, x.Default ? x.PriceEffect != 90_000m : x.PriceEffect == 15_000m, x.Quantity, x.PriceEffect))));

        // The bundle price matches the parts (difference at most 1): no warning.
        void Price(decimal amount)
        {
            using var db = f.Db();
            db.Variants.Single(x => x.ProductId == a).GrossPrice = amount;
            db.SaveChanges();
        }
        Price(390_000.75m);
        page = WebUtility.HtmlDecode(await c.GetStringAsync($"/admin/products/{a}/bundle"));
        Assert.DoesNotContain("more than 1", page);
        Assert.Contains("The parts match the bundle price", page);
        Price(380_000m);
        page = WebUtility.HtmlDecode(await c.GetStringAsync($"/admin/products/{a}/bundle"));
        Assert.Contains("more than 1", page);
        Assert.Contains("the price goes negative", page);

        // A part is removed.
        var removed = newValue[3];
        r = await SaveAsync(f, c, a, null, (newValue[0].Id, "1", true, "90.000", false), (newValue[1].Id, "1", true, "300.000", false),
            (newValue[2].Id, "2", false, "15.000", false), (removed.Id, "1", false, "40.000", true));
        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
        Assert.Equal(3, Parts(f, a).Count);
        Assert.DoesNotContain(Parts(f, a), x => x.Id == removed.Id);

        // Saving with a stale version conflicts.
        var old = CatalogPanel.ProductVersion(f, a);
        using (var db = f.Db())
        {
            db.Products.Single(x => x.Id == a).MetaTitle = "Someone else's change";
            await db.SaveChangesAsync();
        }
        var last = Parts(f, a);
        r = await CatalogPanel.PostAsync(c, $"/admin/products/{a}/bundle",
            [("Version", CatalogPanel.S(old)), .. last.SelectMany((x, i) => new[]
            {
                ($"Parts[{i}].Id", CatalogPanel.S(x.Id)), ($"Parts[{i}].Quantity", "3"), ($"Parts[{i}].PriceEffect", "1"),
            })]);
        Assert.Equal(HttpStatusCode.Conflict, r.StatusCode);
        Assert.DoesNotContain(Parts(f, a), x => x.Quantity == 3);
    }
}
