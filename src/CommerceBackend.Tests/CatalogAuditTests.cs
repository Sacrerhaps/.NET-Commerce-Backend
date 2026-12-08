using System.Net;
using System.Text.RegularExpressions;
using CommerceBackend.Tests.Infrastructure;
using CommerceBackend.Web;
using CommerceBackend.Web.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CommerceBackend.Tests;

/// <summary>
/// Regression tests for review findings: unescaped HTML in storefront JS, a loop or an empty page as the target when deactivating,
/// an address change of an inactive product, the status label in the product header, the number on the overview.
/// Seed: 10 temporary products (Active and Temporary); five products each in the Executive Bundles and Manager Chairs categories.
/// </summary>
public class CatalogAuditTests
{
    const string Aster = "aster-executive-bundle";
    const string Ostra = "ostra-executive-bundle";

    static async Task<HttpClient> ContentAsync(CommerceFactory f, string email = "content@example.com")
    {
        await Panel.StaffAddAsync(f, email, Panel.Password, AppRoles.Content);
        return await Panel.LogInAsync(f, email);
    }

    static int ProductId(CommerceFactory f, string slug)
    {
        using var db = f.Db();
        return db.Products.AsNoTracking().Single(x => x.Slug == slug).Id;
    }

    static bool Active(CommerceFactory f, int id)
    {
        using var db = f.Db();
        return db.Products.AsNoTracking().Single(x => x.Id == id).Active;
    }

    static Task<HttpResponseMessage> InactiveTakeAsync(HttpClient c, int id, string address) =>
        ProductForm.SendAsync(c, ProductForm.Basic(id), [new("Target", "address"), new("TargetAddress", address)], "InactiveTake");

    // --- Deactivating: the target is verified by following the 301 map ----------------------------------------------

    [Fact]
    public async Task On_deactivating_a_target_that_ends_in_a_loop_or_an_empty_page_is_rejected_and_a_chain_is_accepted()
    {
        using var f = Panel.Factory();
        var c = await ContentAsync(f);
        int a = ProductId(f, Aster), b = ProductId(f, Ostra), halden = ProductId(f, "halden-executive-bundle"), newValue = ProductId(f, "harbor-executive-bundle");
        var storefront = Panel.Client(f);

        // A to B is valid: B is an open product page.
        Assert.Equal(HttpStatusCode.Redirect, (await InactiveTakeAsync(c, a, "/product/" + Ostra)).StatusCode);

        // B to A: A already redirects to B; if accepted, the cache would drop both records and both addresses would return 404.
        var red = await InactiveTakeAsync(c, b, "/product/" + Aster);
        Assert.Equal(HttpStatusCode.BadRequest, red.StatusCode);
        Assert.Contains("own address (/product/" + Ostra + ")", await red.Content.ReadAsStringAsync());
        Assert.True(Active(f, b));
        var catalog = f.Services.GetRequiredService<Catalog>();
        Assert.NotNull(catalog.Find(Ostra));
        var git = await storefront.GetAsync("/product/" + Aster);
        Assert.Equal((HttpStatusCode.MovedPermanently, "/product/" + Ostra), (git.StatusCode, Panel.Path(git)));

        // A nonexistent product, an inactive product with no redirect, a nonexistent or inactive category: the 301 would go to an empty page, so it is rejected.
        using (OperationPerformer.System("test"))
        using (var db = f.Db())
        {
            db.Products.Single(x => x.Id == halden).Active = false; // inactive with no redirect
            db.SaveChanges();
        }
        foreach (var (target, message) in new[]
                 {
                     ("/product/nonexistent-product", "no product at"),
                     ("/product/halden-executive-bundle", "does not open on the storefront and does not redirect elsewhere"),
                     ("/products/nonexistent-category", "no category at"),
                     ("/ürünler", "percent-encoded")  // Turkish-locale input: a non-ASCII letter in the address,
                 })
        {
            red = await InactiveTakeAsync(c, b, target);
            Assert.Equal(HttpStatusCode.BadRequest, red.StatusCode);
            Assert.Contains(message, await red.Content.ReadAsStringAsync());
        }
        Assert.True(Active(f, b));

        // A chain is accepted: C to A to B; the cache collapses it to a single step.
        Assert.Equal(HttpStatusCode.Redirect, (await InactiveTakeAsync(c, newValue, "/product/" + Aster)).StatusCode);
        git = await storefront.GetAsync("/product/harbor-executive-bundle");
        Assert.Equal((HttpStatusCode.MovedPermanently, "/product/" + Ostra), (git.StatusCode, Panel.Path(git)));

        // A bulk operation applies the same rule: redirecting B to A is a loop, so the product is skipped.
        var (_, html) = await BulkPage.OpenAsync(c, BulkPage.Address(BulkPage.Selected(b),
            "Operation.Type=inactive-take&Operation.Target=address&Operation.TargetAddress=" + Uri.EscapeDataString("/product/" + Aster)));
        Assert.Contains("Skipped by rule: 1 products", html);
        Assert.Contains("own address", html);
    }

    [Fact]
    public async Task In_a_bulk_deactivation_the_last_product_that_would_empty_its_category_is_skipped_and_the_category_page_stays_open()
    {
        using var f = Panel.Factory();
        var c = await ContentAsync(f);
        string[] slugs = ["solo-upholstered-manager-chair", "alma-upholstered-manager-chair", "fjord-mesh-manager-chair",
            "ember-mesh-manager-chair", "onyx-mesh-manager-chair"];
        var ids = slugs.Select(s => ProductId(f, s)).ToArray();

        var (_, html) = await BulkPage.OpenAsync(c, BulkPage.Address(BulkPage.Selected(ids), "Operation.Type=inactive-take&Operation.Target=primary"));
        Assert.Contains("Skipped by rule: 1 products", html);
        Assert.Contains("No storefront product would be left in category", html);
        Assert.Equal(HttpStatusCode.Redirect, (await BulkPage.ApplyAsync(c, html)).StatusCode);

        Assert.Equal(1, ids.Count(id => Active(f, id)));
        var storefront = Panel.Client(f);
        var catalog = f.Services.GetRequiredService<Catalog>();
        Assert.Contains(catalog.Categories(), x => x.Slug == "manager-chairs");
        foreach (var s in slugs)
        {
            if (catalog.Find(s) is not null) continue;   // the one product that stayed published
            var r = await storefront.GetAsync("/product/" + s);
            Assert.True(r.StatusCode == HttpStatusCode.MovedPermanently && Panel.Path(r) == "/products/manager-chairs", s);
        }
    }

    [Fact]
    public async Task When_a_category_is_deactivated_it_is_not_redirected_to_a_parent_category_without_products()
    {
        var (f, c, _) = await CatalogPanel.OpenAsync();
        using var _f = f;
        int alt;
        long version;
        using (OperationPerformer.System("test"))
        using (var db = f.Db())
        {
            var parent = new Category { Slug = "empty-parent", Name = "Empty parent" };
            var a = new Category { Slug = "alt-kat", Name = "Alt", Parent = parent };
            db.Categories.AddRange(parent, a);
            db.SaveChanges();
            (alt, version) = (a.Id, a.UpdateDate.Ticks);
        }

        // The parent category has no products of its own on the site: its page returns 404, so the 301 does not go there.
        var r = await CatalogPanel.PostAsync(c, $"/admin/categories/{alt}?handler=Inactive", ("Version", CatalogPanel.S(version)), ("Target", "parent"));
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        Assert.Contains("has no products on the storefront", await CatalogPanel.BodyAsync(r));
        r = await CatalogPanel.PostAsync(c, $"/admin/categories/{alt}?handler=Inactive", ("Version", CatalogPanel.S(version)), ("Target", "products"));
        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
    }

    // --- An inactive product whose address changes: the new address also redirects to the target -----------------------------------------

    [Fact]
    public async Task When_an_inactive_products_address_changes_the_new_address_also_redirects_and_on_publishing_both_close()
    {
        using var f = Panel.Factory();
        var c = await ContentAsync(f);
        var id = ProductId(f, Ostra);
        var storefront = Panel.Client(f);
        const string old = "/product/" + Ostra, newValue = "/product/ostra-new", target = "/products/executive-bundles";

        Assert.Equal(HttpStatusCode.Redirect, (await InactiveTakeAsync(c, id, target)).StatusCode);
        var r = await ProductForm.SendAsync(c, ProductForm.Basic(id), ProductForm.BasicFields(f, id, d => d["Form.Slug"] = "ostra-new"));
        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);

        foreach (var path in new[] { old, newValue })
        {
            var git = await storefront.GetAsync(path);
            Assert.Equal((HttpStatusCode.MovedPermanently, target), (git.StatusCode, Panel.Path(git)));
        }

        // When it is published again both redirects close: the new address opens and the old address redirects to the new one.
        Assert.Equal(HttpStatusCode.Redirect, (await ProductForm.SendAsync(c, ProductForm.Basic(id), [], "PublishTake")).StatusCode);
        using (var db = f.Db())
            Assert.False(db.Redirects.AsNoTracking().Any(x => (x.OldPath == old || x.OldPath == newValue) && x.Active));
        var catalog = f.Services.GetRequiredService<Catalog>();
        Assert.NotNull(catalog.Find("ostra-new"));
        Assert.Equal("ostra-new", catalog.CurrentSlug(Ostra));   // the old address redirects to the new address
    }

    // --- The product header shows the same single status label as the list --------------------------------------------

    [Fact]
    public async Task The_product_tab_header_shows_the_same_single_status_label_as_the_list()
    {
        using var f = Panel.Factory();
        var c = await ContentAsync(f);
        var id = ProductId(f, Aster); // seed: Active and Temporary

        var html = await c.GetStringAsync(ProductForm.Basic(id));
        var parent = Regex.Match(html, "<div class=\"p-product-parent__status\">(.*?)</div>", RegexOptions.Singleline).Groups[1].Value;
        Assert.Contains(">Temporary</span>", parent);
        Assert.DoesNotContain("Published", parent);
        var card = Regex.Match(html, "<h2 id=\"publication-title\">Publication status</h2>(.*?)</div>", RegexOptions.Singleline).Groups[1].Value;
        Assert.Contains(">Temporary</span>", card);

        Assert.Equal(HttpStatusCode.Redirect, (await ProductForm.SendAsync(c, ProductForm.Basic(id), [], "PublishTake")).StatusCode);
        html = await c.GetStringAsync(ProductForm.Variant(id));
        parent = Regex.Match(html, "<div class=\"p-product-parent__status\">(.*?)</div>", RegexOptions.Singleline).Groups[1].Value;
        Assert.Contains(">Published</span>", parent);
        Assert.DoesNotContain("Temporary", parent);
    }

    // --- The overview "Not ready to publish" number is real, and table cells are labeled --------------------------

    [Fact]
    public async Task The_overview_not_ready_to_publish_count_matches_the_list_filter()
    {
        using var f = Panel.Factory();
        var c = await ContentAsync(f);
        using (OperationPerformer.System("test"))
        using (var db = f.Db())
        {
            var tip = db.Products.OrderBy(x => x.Id).Take(3).Select(x => x.Id).ToList();
            db.Images.RemoveRange(db.Images.Where(x => tip.Contains(x.ProductId)));
            db.SaveChanges();
        }

        var html = await c.GetStringAsync("/admin");
        Assert.Matches("Not ready to publish</span><b>3</b>", html);
        Assert.Contains("href=\"/admin/products?ready=no\"", html);
        var list = await c.GetStringAsync("/admin/products?ready=no");
        Assert.Equal(3, Regex.Matches(list, "p-tag p-tag--bad\">Not ready to publish<").Count);

        // In the card view (390 px) no cell is left without a label.
        var table = Regex.Match(html, "<table class=\"p-table\">.*?</table>", RegexOptions.Singleline).Value;
        Assert.DoesNotMatch("<td(?![^>]*data-label)[^>]*>", table);
    }
}
