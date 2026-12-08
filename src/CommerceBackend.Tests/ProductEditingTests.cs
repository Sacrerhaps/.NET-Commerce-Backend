using System.Globalization;
using System.Net;
using CommerceBackend.Tests.Infrastructure;
using CommerceBackend.Web.Infrastructure.Panel;
using CommerceBackend.Web.Shared;
using CommerceBackend.Web.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CommerceBackend.Tests;

/// <summary>
/// Editing products and creating new ones. Forms are submitted like a browser does (ProductForm): the page is opened,
/// the token and version are read, fields are posted; the result is checked in the database and the catalog.
/// Seed: 10 temporary products; the first is "Aster Executive Bundle" (₺520.000, Executive Bundles).
/// </summary>
public class ProductEditingTests
{
    const string FirstSlug = "aster-executive-bundle";

    static async Task<HttpClient> ContentAsync(CommerceFactory f, string email = "content@example.com") =>
        await Panel.LogInAsync(f, email);

    static async Task<(HttpClient C, int Id)> ContentAddAsync(CommerceFactory f, string email = "content@example.com")
    {
        var id = await Panel.StaffAddAsync(f, email, Panel.Password, AppRoles.Content);
        return (await ContentAsync(f, email), id);
    }

    static int ProductId(CommerceFactory f, string slug = FirstSlug)
    {
        using var db = f.Db();
        return db.Products.AsNoTracking().Single(x => x.Slug == slug).Id;
    }

    static Product ProductRead(CommerceFactory f, int id)
    {
        using var db = f.Db();
        return db.Products.AsNoTracking().Include(x => x.Variants).Include(x => x.Categories).Single(x => x.Id == id);
    }

    /// <summary>Names of the fields whose value differs between two reads of the same row (sorted).</summary>
    static List<string> ChangedFields<T>(CommerceDb db, T before, T after) where T : class =>
        db.Model.FindEntityType(typeof(T))!.GetProperties().Where(p => p.PropertyInfo is not null)
            .Where(p => !Equals(p.PropertyInfo!.GetValue(before), p.PropertyInfo!.GetValue(after)))
            .Select(p => p.Name).Order(StringComparer.Ordinal).ToList();

    static Dictionary<string, string> NewProductFields(int category, string name = "Attempt Desk", string sales = "Sales", string price = "12.400,00",
        string code = "", string shipping = "ShipsByCourier", bool bundle = false) => new()
    {
        ["Form.Name"] = name,
        ["Form.PrimaryCategory"] = category.ToString(CultureInfo.InvariantCulture),
        ["Form.SalesType"] = sales,
        ["Form.ManufacturerCode"] = code,
        ["Form.Marka"] = "",
        ["Form.ShippingClass"] = shipping,
        ["Form.IsBundle"] = bundle ? "true" : "false",
        ["Form.Price"] = price,
        ["Form.VatRate"] = "10",
        ["Form.StockStatus"] = "InStock",
    };

    static int CategoryId(CommerceFactory f, string slug = "executive-bundles")
    {
        using var db = f.Db();
        return db.Categories.AsNoTracking().Single(x => x.Slug == slug).Id;
    }

    static Dictionary<string, string> NewVariant(string name, string price) => new()
    {
        ["Name"] = name, ["Dimension"] = "", ["StockCode"] = "", ["Price"] = price, ["VatRate"] = "10", ["StockCount"] = "",
        ["StockStatus"] = "InStock", ["DeadlineDay"] = "", ["Active"] = "true",
    };

    // --- Only changed fields, catalog version, storefront ---------------------------------------------------------------

    [Fact]
    public async Task Saving_basic_tab_writes_only_changed_fields_cleans_description_and_redirects_old_address()
    {
        using var f = Panel.Factory();
        var (c, _) = await ContentAddAsync(f);
        var id = ProductId(f);
        var before = ProductRead(f, id);

        var r = await ProductForm.SendAsync(c, ProductForm.Basic(id), ProductForm.BasicFields(f, id, d =>
        {
            d["Form.Name"] = "Aster Executive Bundle Walnut";
            d["Form.Slug"] = "Aster Walnut";
            d["Form.Marka"] = "Commerce";
            d["Form.Description"] = "<div>Walnut <b onclick=\"x()\">veneer</b><script>alert(1)</script> " +
                                 "<a href=\"javascript:alert(2)\">look</a> <span style=\"color:red\">color</span></div><h1>Dimensions</h1>";
        }));
        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
        Assert.Equal(ProductForm.Basic(id), Panel.Path(r));

        using (var db = f.Db())
        {
            var u = db.Products.AsNoTracking().Single(x => x.Id == id);
            Assert.Equal("aster-walnut", u.Slug);
            Assert.Equal("Commerce", u.Marka);
            foreach (var forbidden in new[] { "script", "alert", "onclick", "javascript", "style", "<span", "<div", "<h1" })
                Assert.DoesNotContain(forbidden, u.Description, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("<b>veneer</b>", u.Description);
            Assert.Contains("<h2>Dimensions</h2>", u.Description);
            Assert.Contains("color", u.Description);

            Assert.Equal(["Description", "Marka", "Name", "Slug", "UpdateDate"], ChangedFields(db, before, u));
            Assert.Equal(FirstSlug, db.SlugHistory.AsNoTracking().Single(x => x.ProductId == id).OldSlug);
        }

        // Post-redirect-get: the notification is shown once on the first page load after the redirect.
        var page = await c.GetStringAsync(ProductForm.Basic(id));
        Assert.Contains("Product saved. The old address (/product/aster-executive-bundle) now redirects permanently to the new address.", page);
        Assert.DoesNotContain("p-alert--ok", await c.GetStringAsync(ProductForm.Basic(id)));

        var catalogNew = f.Services.GetRequiredService<CommerceBackend.Web.Catalog>();
        Assert.Equal("aster-walnut", catalogNew.CurrentSlug(FirstSlug));   // the old address resolves to the new one
        var card = catalogNew.Find("aster-walnut")!;
        Assert.Contains("<b>veneer</b>", card.Description);
        Assert.DoesNotContain("alert(", card.Description);

        // Saving without changing any field does not advance the product version.
        var version = ProductRead(f, id).UpdateDate;
        r = await ProductForm.SendAsync(c, ProductForm.Basic(id), ProductForm.BasicFields(f, id));
        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
        Assert.Equal(version, ProductRead(f, id).UpdateDate);
    }

    [Fact]
    public async Task Price_change_bumps_catalog_version_and_catalog_shows_new_price()
    {
        using var f = Panel.Factory();
        var (c, _) = await ContentAddAsync(f);
        var id = ProductId(f);
        var catalogBefore = f.Services.GetRequiredService<CommerceBackend.Web.Catalog>();
        Assert.Equal(520_000m, catalogBefore.Find(FirstSlug)!.Price); // catalog snapshot is set up

        var catalog = f.Services.GetRequiredService<CatalogVersion>();
        var version = catalog.Value;
        var before = ProductRead(f, id).Variants.Single();
        var r = await ProductForm.SendAsync(c, ProductForm.Variant(id), ProductForm.VariantFields(f, id, (_, d) => d["Price"] = "640.000,00"));
        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
        Assert.True(catalog.Value > version);

        using (var db = f.Db())
        {
            var v = db.Variants.AsNoTracking().Single(x => x.ProductId == id);
            Assert.Equal(640_000m, v.GrossPrice);
            Assert.Equal(["GrossPrice", "UpdateDate"], ChangedFields(db, before, v));
        }

        Assert.Equal(640_000m, catalogBefore.Find(FirstSlug)!.Price);
        Assert.Equal(640_000m, catalogBefore.Category("executive-bundles").Single(x => x.Slug == FirstSlug).Price); // the category list reads from the same source
    }

    [Fact]
    public async Task Variants_are_added_and_sorted_stock_codes_stay_unique_and_Turkish_amounts_are_read()
    {
        using var f = Panel.Factory();
        var (c, _) = await ContentAddAsync(f);
        var id = ProductId(f);

        var r = await ProductForm.SendAsync(c, ProductForm.Variant(id), ProductForm.VariantFields(f, id, newValue: NewVariant("Large", "700000")));
        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
        r = await ProductForm.SendAsync(c, ProductForm.Variant(id), ProductForm.VariantFields(f, id,
            (i, d) => d["StockCode"] = i == 0 ? "PDM-1" : "PDM-2",
            newValue: new(NewVariant("Middle", "650.500,50")) { ["StockCode"] = "PDM-3", ["StockCount"] = "4", ["DeadlineDay"] = "21" }));
        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
        var vs = ProductRead(f, id).Variants.OrderBy(v => v.Order).ToList();
        Assert.Equal(["Standard", "Large", "Middle"], vs.Select(v => v.Name));
        Assert.Equal([520_000m, 700_000m, 650_500.50m], vs.Select(v => v.GrossPrice));
        Assert.Equal((4, 21), (vs[2].StockCount!.Value, vs[2].DeadlineDay!.Value));

        // Order: the order of the hidden "Order" fields is the new order.
        var fields = ProductForm.VariantFields(f, id).Where(x => x.Key != "Order").ToList();
        foreach (var v in new[] { vs[2], vs[0], vs[1] }) fields.Add(new("Order", v.Id.ToString(CultureInfo.InvariantCulture)));
        Assert.Equal(HttpStatusCode.Redirect, (await ProductForm.SendAsync(c, ProductForm.Variant(id), fields)).StatusCode);
        Assert.Equal(["Middle", "Standard", "Large"], ProductRead(f, id).Variants.OrderBy(v => v.Order).Select(v => v.Name));

        // The same stock code on another product, or twice on the same product: not saved.
        var other = ProductId(f, "ostra-executive-bundle");
        r = await ProductForm.SendAsync(c, ProductForm.Variant(other), ProductForm.VariantFields(f, other, (_, d) => d["StockCode"] = "PDM-1"));
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        Assert.Contains("is already used by another product", await r.Content.ReadAsStringAsync());
        r = await ProductForm.SendAsync(c, ProductForm.Variant(id), ProductForm.VariantFields(f, id, (_, d) => d["StockCode"] = "SAME"));
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        Assert.Equal("PDM-1", ProductRead(f, id).Variants.Single(v => v.Name == "Standard").StockCode);

        // Unreadable amount: not saved, and the message names the row.
        r = await ProductForm.SendAsync(c, ProductForm.Variant(id), ProductForm.VariantFields(f, id, (i, d) => { if (i == 0) d["Price"] = "twelve thousand"; }));
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        Assert.Contains("Variant 1: the VAT included price could not be read", await r.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Low_priced_variant_is_refused_without_confirmation_and_saved_with_it()
    {
        using var f = Panel.Factory();
        var (c, _) = await ContentAddAsync(f);
        var id = ProductId(f);

        // A "module" variant priced at ₺2.024 on a ₺520.000 product.
        var r = await ProductForm.SendAsync(c, ProductForm.Variant(id), ProductForm.VariantFields(f, id, newValue: NewVariant("Module", "2.024,00")));
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        var html = await r.Content.ReadAsStringAsync();
        Assert.Contains("“Module” ₺2.024,00: the median of the other variants is ₺520.000,00, and this is below half of it.", html);
        Assert.Contains("name=\"LowPriceConfirmation\"", html);
        Assert.Single(ProductRead(f, id).Variants);

        r = await ProductForm.SendAsync(c, ProductForm.Variant(id),
            ProductForm.VariantFields(f, id, newValue: NewVariant("Module", "2.024,00"), lowPriceConfirmation: true));
        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
        Assert.Equal(2, ProductRead(f, id).Variants.Count);

        // A price above half the median passes without a warning.
        r = await ProductForm.SendAsync(c, ProductForm.Variant(id), ProductForm.VariantFields(f, id, newValue: NewVariant("Compact", "400.000")));
        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
    }

    [Fact]
    public async Task A_save_that_makes_a_published_product_fail_the_check_is_refused()
    {
        using var f = Panel.Factory();
        var (c, _) = await ContentAddAsync(f);
        var id = ProductId(f);

        var r = await ProductForm.SendAsync(c, ProductForm.Variant(id), ProductForm.VariantFields(f, id, (_, d) => d["Active"] = "false"));
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        Assert.Contains("fail the publication check", await r.Content.ReadAsStringAsync());
        Assert.True(ProductRead(f, id).Variants.Single().Active);

        // Moving the primary category to an inactive category is refused too (a product with an inactive primary category is not ready to publish).
        int inactive;
        using (var db = f.Db())
        {
            var k = new Category { Slug = "old-series", Name = "Old Series", Active = false };
            db.Categories.Add(k);
            db.SaveChanges();
            inactive = k.Id;
        }
        r = await ProductForm.SendAsync(c, ProductForm.Basic(id), ProductForm.BasicFields(f, id,
            d => d["Form.PrimaryCategory"] = inactive.ToString(CultureInfo.InvariantCulture), [CategoryId(f), inactive]));
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        Assert.Contains("Primary category is inactive", await r.Content.ReadAsStringAsync());
        Assert.Equal(CategoryId(f), ProductRead(f, id).Categories.Single(k => k.Primary).CategoryId);
    }

    // --- Concurrency ------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Two_sessions_open_the_same_product_and_the_second_save_conflicts_without_overwriting()
    {
        using var f = Panel.Factory();
        var (c1, _) = await ContentAddAsync(f, "first@example.com");
        var (c2, _) = await ContentAddAsync(f, "second@example.com");
        var id = ProductId(f);

        var a1 = await ProductForm.OpenAsync(c1, ProductForm.Basic(id));
        var a2 = await ProductForm.OpenAsync(c2, ProductForm.Basic(id));
        var v2 = await ProductForm.OpenAsync(c2, ProductForm.Variant(id));

        var r1 = await ProductForm.PostAsync(c1, ProductForm.Basic(id), a1, ProductForm.BasicFields(f, id, d => d["Form.Name"] = "First name"));
        Assert.Equal(HttpStatusCode.Redirect, r1.StatusCode);

        var r2 = await ProductForm.PostAsync(c2, ProductForm.Basic(id), a2, ProductForm.BasicFields(f, id, d => d["Form.Name"] = "Second name"));
        Assert.Equal(HttpStatusCode.Conflict, r2.StatusCode);
        var html = await r2.Content.ReadAsStringAsync();
        Assert.Contains(PanelPageModel.ConflictMessage, html);
        Assert.Equal("First name", ProductRead(f, id).Name);

        // The version belongs to the product: a Variants form opened before the Basic save conflicts too.
        var rv = await ProductForm.PostAsync(c2, ProductForm.Variant(id), v2, ProductForm.VariantFields(f, id, (_, d) => d["Price"] = "1.000,00"));
        Assert.Equal(HttpStatusCode.Conflict, rv.StatusCode);
        Assert.Equal(520_000m, ProductRead(f, id).Variants.Single().GrossPrice);

        // Publish and unpublish check the version too.
        var rp = await ProductForm.PostAsync(c2, ProductForm.Basic(id), a2, [new("Target", "products")], "InactiveTake");
        Assert.Equal(HttpStatusCode.Conflict, rp.StatusCode);
        Assert.True(ProductRead(f, id).Active);
    }

    // --- New product, publication check, every product type on the same template, unpublish --------------------------------

    [Fact]
    public async Task New_product_is_added_inactive_and_cannot_be_published_while_the_check_fails()
    {
        using var f = Panel.Factory();
        var (c, _) = await ContentAddAsync(f);
        var id = await ProductForm.NewProductAsync(c, NewProductFields(CategoryId(f), price: ""));

        var u = ProductRead(f, id);
        Assert.Equal(("attempt-desk", false, false, (string?)null), (u.Slug, u.Active, u.Temporary, u.ManufacturerCode));
        var v = Assert.Single(u.Variants);
        Assert.Equal(("Standard", 0m, 10m, StockStatus.InStock), (v.Name, v.GrossPrice, v.VatRate, v.StockStatus));
        Assert.Equal(CategoryId(f), Assert.Single(u.Categories, k => k.Primary).CategoryId);

        var page = await c.GetStringAsync(ProductForm.Basic(id));
        Assert.Contains("Product added as inactive", page);
        Assert.Contains("At least 1 image required", page);
        Assert.Contains("data-guide=\"product-basic\"", page);
        Assert.Null(f.Services.GetRequiredService<CommerceBackend.Web.Catalog>().Find("attempt-desk"));   // inactive: not in the catalog

        var r = await ProductForm.SendAsync(c, ProductForm.Basic(id), [], "PublishTake");
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        var error = await r.Content.ReadAsStringAsync();
        Assert.Contains("Could not publish. Missing: At least 1 image required", error);
        Assert.Contains("above 0", error);
        Assert.False(ProductRead(f, id).Active);

        ProductForm.ImageAdd(f, id);
        r = await ProductForm.SendAsync(c, ProductForm.Basic(id), [], "PublishTake");
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode); // the price is still 0
        Assert.Equal(HttpStatusCode.Redirect,
            (await ProductForm.SendAsync(c, ProductForm.Variant(id), ProductForm.VariantFields(f, id, (_, d) => d["Price"] = "9.990"))).StatusCode);
        r = await ProductForm.SendAsync(c, ProductForm.Basic(id), [], "PublishTake");
        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
        Assert.True(ProductRead(f, id).Active);
        Assert.Equal(9_990m, f.Services.GetRequiredService<CommerceBackend.Web.Catalog>().Find("attempt-desk")!.Price);
    }

    [Fact]
    public async Task New_product_checks_required_fields_normalizes_manufacturer_code_and_suffixes_clashing_addresses()
    {
        using var f = Panel.Factory();
        var (c, _) = await ContentAddAsync(f);
        var kat = CategoryId(f);
        int Number() { using var db = f.Db(); return db.Products.Count(); }
        var quantity = Number();

        foreach (var (change, message) in new (Action<Dictionary<string, string>>, string)[]
                 {
                     (d => d["Form.Name"] = " ", "Product name is required."),
                     (d => d["Form.PrimaryCategory"] = "", "Choose a primary category."),
                     (d => d["Form.PrimaryCategory"] = "999999", "Choose a primary category."),
                     (d => d["Form.SalesType"] = "", "Choose a sales type."),
                     (d => d["Form.Price"] = "-5", "The VAT included price could not be read"),
                 })
        {
            var fields = NewProductFields(kat);
            change(fields);
            var red = await ProductForm.SendAsync(c, "/admin/products/new", fields);
            Assert.Equal(HttpStatusCode.BadRequest, red.StatusCode);
            Assert.Contains(message, await red.Content.ReadAsStringAsync());
        }
        Assert.Equal(quantity, Number());

        var coded = await ProductForm.NewProductAsync(c, NewProductFields(kat, "Kiva Desk", code: "kiva-01"));
        Assert.Equal("KIVA 01", ProductRead(f, coded).ManufacturerCode);
        var r = await ProductForm.SendAsync(c, "/admin/products/new", NewProductFields(kat, "Kiva Desk", code: "KIVA01"));
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        Assert.Contains("Manufacturer code “KIVA 01” is already used by another product.", await r.Content.ReadAsStringAsync());

        var manual = await ProductForm.NewProductAsync(c, NewProductFields(kat, "Kiva Desk"));
        Assert.Equal(("kiva-desk-2", (string?)null), (ProductRead(f, manual).Slug, ProductRead(f, manual).ManufacturerCode));

        // The Basic tab cannot take another product's code; clearing the code makes the product "added manually".
        r = await ProductForm.SendAsync(c, ProductForm.Basic(manual), ProductForm.BasicFields(f, manual, d => d["Form.ManufacturerCode"] = "Kiva 01"));
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        r = await ProductForm.SendAsync(c, ProductForm.Basic(coded), ProductForm.BasicFields(f, coded, d => d["Form.ManufacturerCode"] = "  "));
        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
        Assert.Null(ProductRead(f, coded).ManufacturerCode);

        var list = await c.GetStringAsync("/admin/products?code=none&q=kiva");
        Assert.Contains("Bulk operation on all 2 matching products", list);

        // Basic: an empty name is refused with its own message; an empty address is generated from the name.
        r = await ProductForm.SendAsync(c, ProductForm.Basic(manual), ProductForm.BasicFields(f, manual, d => d["Form.Name"] = ""));
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        Assert.Contains("Product name cannot be empty.", await r.Content.ReadAsStringAsync());
        r = await ProductForm.SendAsync(c, ProductForm.Basic(manual), ProductForm.BasicFields(f, manual, d =>
        {
            d["Form.Name"] = "Kiva Desk White";
            d["Form.Slug"] = "";
        }));
        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
        Assert.Equal("kiva-desk-white", ProductRead(f, manual).Slug);
    }

    public static TheoryData<string> ProductTypes() => new() { "single", "many", "bundle", "quote", "freight" };

    [Theory]
    [MemberData(nameof(ProductTypes))]
    public async Task Every_product_type_added_from_the_panel_appears_in_the_catalog(string tip)
    {
        using var f = Panel.Factory();
        var (c, _) = await ContentAddAsync(f);
        var name = $"Attempt {tip} product";
        var id = await ProductForm.NewProductAsync(c, NewProductFields(CategoryId(f, "manager-chairs"), name,
            sales: tip == "quote" ? "QuoteRequest" : "Sales", price: tip == "quote" ? "" : "12.400,00",
            shipping: tip == "freight" ? "FreightRequired" : "ShipsByCourier", bundle: tip == "bundle"));
        if (tip == "many")
            foreach (var (variantName, price) in new[] { ("160 cm", "13.900,00"), ("180 cm", "15.500,00") })
                Assert.Equal(HttpStatusCode.Redirect,
                    (await ProductForm.SendAsync(c, ProductForm.Variant(id), ProductForm.VariantFields(f, id, newValue: NewVariant(variantName, price)))).StatusCode);
        if (tip == "bundle")
            using (var db = f.Db())
            {
                // The bundle parts tab is not part of this test: the part is linked directly in the database.
                db.BundleParts.Add(new BundlePart { BundleProductId = id, PartProductId = ProductId(f, "fjord-mesh-manager-chair"), Quantity = 2 });
                db.SaveChanges();
            }
        ProductForm.ImageAdd(f, id, "/img/product/aster-executive-bundle/1.webp");
        var r = await ProductForm.SendAsync(c, ProductForm.Basic(id), [], "PublishTake");
        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);

        var slug = ProductRead(f, id).Slug;
        var card = f.Services.GetRequiredService<CommerceBackend.Web.Catalog>().Find(slug);
        Assert.NotNull(card);
        Assert.Equal(name, card.Name);
        if (tip == "quote")
            Assert.Equal(SalesType.QuoteRequest, card.SalesType);
        else
            Assert.Equal(12_400m, card.Price);
    }

    [Fact]
    public async Task Unpublished_product_redirects_to_the_chosen_target_and_the_redirect_turns_off_when_published_again()
    {
        using var f = Panel.Factory();
        var (c, _) = await ContentAddAsync(f);
        var id = ProductId(f);
        var kat = CategoryId(f);
        const string path = "/product/" + FirstSlug;

        foreach (var (target, address, message) in new[]
                 {
                     ("", "", "Choose where the address should redirect to."),
                     ("address", "//bad.example", "must be a path on this site"),
                     ("address", "https://bad.example/x", "must be a path on this site"),
                     ("address", "/admin/products", "Cannot redirect to an admin panel address."),
                     ("address", path, "A product cannot redirect to its own address."),
                 })
        {
            var red = await ProductForm.SendAsync(c, ProductForm.Basic(id), [new("Target", target), new("TargetAddress", address)], "InactiveTake");
            Assert.Equal(HttpStatusCode.BadRequest, red.StatusCode);
            Assert.Contains(message, await red.Content.ReadAsStringAsync());
        }
        Assert.True(ProductRead(f, id).Active);

        // The default target is the primary category (preselected in the dialog).
        Assert.Contains($"name=\"Target\" value=\"category:{kat}\" checked=\"checked\"", await c.GetStringAsync(ProductForm.Basic(id)));
        var r = await ProductForm.SendAsync(c, ProductForm.Basic(id), [new("Target", $"category:{kat}")], "InactiveTake");
        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
        using (var db = f.Db())
        {
            Assert.False(db.Products.AsNoTracking().Single(x => x.Id == id).Active);
            var y = db.Redirects.AsNoTracking().Single(x => x.OldPath == path);
            Assert.Equal(("/products/executive-bundles", 301, RedirectSource.Manual, true), (y.NewPath, y.Code, y.Source, y.Active));
        }
        var storefront = Panel.Client(f);
        var response = await storefront.GetAsync(path);
        Assert.Equal(HttpStatusCode.MovedPermanently, response.StatusCode);
        Assert.Equal("/products/executive-bundles", Panel.Path(response));
        Assert.DoesNotContain(f.Services.GetRequiredService<CommerceBackend.Web.Catalog>().Category("executive-bundles"), x => x.Slug == FirstSlug);
        Assert.Contains("/products/executive-bundles", await c.GetStringAsync(ProductForm.Basic(id))); // the panel says where it goes

        r = await ProductForm.SendAsync(c, ProductForm.Basic(id), [], "PublishTake");
        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
        using (var db = f.Db())
        {
            var u = db.Products.AsNoTracking().Single(x => x.Id == id);
            Assert.True(u.Active && !u.Temporary);
            Assert.False(db.Redirects.AsNoTracking().Single(x => x.OldPath == path).Active);
        }
        Assert.NotNull(f.Services.GetRequiredService<CommerceBackend.Web.Catalog>().Find(FirstSlug));

        // Unpublishing a second time reuses the same row (an old address is unique).
        r = await ProductForm.SendAsync(c, ProductForm.Basic(id), [new("Target", "address"), new("TargetAddress", "/products")], "InactiveTake");
        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
        using (var db = f.Db())
        {
            var y = db.Redirects.AsNoTracking().Single(x => x.OldPath == path);
            Assert.Equal(("/products", true), (y.NewPath, y.Active));
        }
        Assert.Equal("/products", Panel.Path(await storefront.GetAsync(path)));
    }

    // --- SEO ----------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Empty_SEO_fields_show_the_automatic_value_in_the_panel_and_filled_values_reach_the_catalog()
    {
        using var f = Panel.Factory();
        var (c, _) = await ContentAddAsync(f);
        var id = ProductId(f);
        var seo = $"/admin/products/{id}/seo";
        const string automaticTitle = "Aster Executive Bundle";   // with the category and the site suffix it would exceed 60 characters
        string siteName;
        using (var db = f.Db()) siteName = db.Settings.AsNoTracking().Single(x => x.Key == "SiteName").Value;
        var automaticDescription = $"Aster Executive Bundle · ₺520.000,00 (VAT included). {siteName}.";

        var panel = await c.GetStringAsync(seo);
        Assert.Contains($"placeholder=\"{automaticTitle}\"", panel);                    // the faded automatic value
        Assert.Contains($"placeholder=\"{automaticDescription}\"", panel);
        Assert.Contains("data-guide=\"product-seo\"", panel);
        Assert.Contains("p-google__title", panel);                                    // search result preview
        Assert.Contains($"Page title {(automaticTitle + ProductSeo.SiteSuffix(siteName)).Length} / 60 characters", panel);

        var catalog = f.Services.GetRequiredService<CommerceBackend.Web.Catalog>();
        Assert.Equal((null, null), (catalog.Find(FirstSlug)!.MetaTitle, catalog.Find(FirstSlug)!.MetaDescription));

        var r = await ProductForm.SendAsync(c, seo, [new("MetaTitle", "  Aster · walnut executive bundle "), new("MetaDescription", "Executive bundle with walnut veneer.")]);
        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
        Assert.Equal(("Aster · walnut executive bundle", "Executive bundle with walnut veneer."), (catalog.Find(FirstSlug)!.MetaTitle, catalog.Find(FirstSlug)!.MetaDescription));

        r = await ProductForm.SendAsync(c, seo, [new("MetaTitle", new string('a', 300)), new("MetaDescription", "")]);
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        Assert.Equal("Aster · walnut executive bundle", ProductRead(f, id).MetaTitle);

        // Clearing returns to the automatic value; if there is a short description its first sentence is used.
        r = await ProductForm.SendAsync(c, seo, [new("MetaTitle", ""), new("MetaDescription", " ")]);
        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
        Assert.Equal(((string?)null, (string?)null), (ProductRead(f, id).MetaTitle, ProductRead(f, id).MetaDescription));
        Assert.Equal(HttpStatusCode.Redirect, (await ProductForm.SendAsync(c, ProductForm.Basic(id),
            ProductForm.BasicFields(f, id, d => d["Form.ShortDescription"] = "Walnut veneer, 2.40 m desk. Leather chair included."))).StatusCode);
        Assert.Equal("Walnut veneer, 2.40 m desk. Leather chair included.", catalog.Find(FirstSlug)!.Short);
    }

    // --- Token and role checks on the POSTs -------------------------------------------------------------------------------

    [Fact]
    public async Task Product_forms_reject_submissions_without_a_token_or_without_permission()
    {
        using var f = Panel.Factory();
        var (c, _) = await ContentAddAsync(f);
        await Panel.StaffAddAsync(f, "order@example.com", Panel.Password, AppRoles.Order);
        var order = await Panel.LogInAsync(f, "order@example.com");
        var id = ProductId(f);
        var quantity = 0;
        using (var db = f.Db()) quantity = db.Products.Count();
        var version = ProductRead(f, id).UpdateDate;

        var targets = new[]
        {
            ProductForm.Basic(id), ProductForm.Basic(id) + "?handler=PublishTake", ProductForm.Basic(id) + "?handler=InactiveTake",
            ProductForm.Variant(id), $"/admin/products/{id}/seo", "/admin/products/new",
        };
        foreach (var h in targets)
        {
            var r = await c.PostAsync(h, new FormUrlEncodedContent([new("Form.Name", "Tokenless"), new("Target", "products")]));
            Assert.True(r.StatusCode == HttpStatusCode.BadRequest, $"{h}: {(int)r.StatusCode}");
        }

        var token = Panel.Token(await order.GetStringAsync("/admin"));
        foreach (var h in targets)
        {
            var r = await order.PostAsync(h, new FormUrlEncodedContent([new("__RequestVerificationToken", token), new("Form.Name", "Orderer")]));
            Assert.True(r.StatusCode == HttpStatusCode.Forbidden, $"{h}: {(int)r.StatusCode}");
        }

        Assert.Equal(version, ProductRead(f, id).UpdateDate);
        using (var db = f.Db()) Assert.Equal(quantity, db.Products.Count());
        Assert.Equal("Aster Executive Bundle", ProductRead(f, id).Name);
    }

    [Fact]
    public async Task Edit_tabs_show_real_data_and_no_draft_banner()
    {
        using var f = Panel.Factory();
        var (c, _) = await ContentAddAsync(f);
        var id = ProductId(f);
        foreach (var (tab, expected) in new[]
                 {
                     ("basic", "value=\"Aster Executive Bundle\""), ("variants", "value=\"520.000,00\""),
                     ("seo", "Search result preview"),
                 })
        {
            var html = await c.GetStringAsync($"/admin/products/{id}/{tab}");
            Assert.DoesNotContain("Draft —", html);
            Assert.Contains(expected, html);
            Assert.Contains("name=\"__RequestVerificationToken\"", html);
        }
        var newValue = await c.GetStringAsync("/admin/products/new");
        Assert.DoesNotContain("Draft —", newValue);
        Assert.Matches("<option value=\"10\"[^>]*selected", newValue); // the most frequent VAT rate in the catalog
    }
    [Fact]
    public async Task New_product_form_suggests_the_default_VAT_rate_setting_or_the_most_common_catalog_rate_when_unset()
    {
        using var f = Panel.Factory();
        var (c, _) = await ContentAddAsync(f);
        void SettingWrite(string value)
        {
            using var db = f.Db();
            var row = db.Settings.SingleOrDefault(x => x.Key == "DefaultVatRate");
            if (row is null) db.Settings.Add(new Setting { Key = "DefaultVatRate", Value = value });
            else row.Value = value;
            db.SaveChanges();
        }

        Assert.Matches("<option value=\"10\"[^>]*selected", await c.GetStringAsync("/admin/products/new"));   // no setting: the most frequent rate in the catalog
        SettingWrite("20");
        var html = await c.GetStringAsync("/admin/products/new");
        Assert.Matches("<option value=\"20\"[^>]*selected", html);                            // the setting is suggested (single source)
        Assert.DoesNotMatch("<option value=\"10\"[^>]*selected", html);
        SettingWrite("");
        Assert.Matches("<option value=\"10\"[^>]*selected", await c.GetStringAsync("/admin/products/new"));   // when the setting is cleared, the old rule applies
    }
}
