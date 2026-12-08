using System.Globalization;
using System.Net;
using CommerceBackend.Tests.Infrastructure;
using CommerceBackend.Web;
using CommerceBackend.Web.Data;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.EntityFrameworkCore;

namespace CommerceBackend.Tests;

/// <summary>
/// Swatch page and the product's Color options tab: a color in use is not deleted but deactivated; an inactive color cannot be
/// chosen on the storefront, linked anew or be the default; linking a group, required/default/price difference and removing a group.
/// </summary>
public class SwatchPanelTests
{
    const string Product = "ostra-executive-bundle";

    static async Task<(int Group, int Anthracite, int Beige)> SwatchSetupAsync(CommerceFactory f)
    {
        using var db = f.Db();
        var g = new ColorGroup { Name = "Fabric A", Order = 1 };
        var a = new Color { Name = "Anthracite", SwatchCode = "K-101", Code = "#333333", Order = 1, ColorGroup = g };
        var b = new Color { Name = "Beige", SwatchCode = "K-102", Code = "#D8C8A8", Order = 2, ColorGroup = g };
        db.Colors.AddRange(a, b);
        await db.SaveChangesAsync();
        return (g.Id, a.Id, b.Id);
    }

    static Color Color(CommerceFactory f, int id)
    {
        using var db = f.Db();
        return db.Colors.AsNoTracking().Single(x => x.Id == id);
    }

    static List<ProductColorOption> Options(CommerceFactory f, int product)
    {
        using var db = f.Db();
        return db.ColorOptions.AsNoTracking().Where(x => x.ProductId == product).OrderBy(x => x.ColorId).ToList();
    }

    static Task<HttpResponseMessage> BindAsync(CommerceFactory f, HttpClient c, int product, int group) =>
        CatalogPanel.PostAsync(c, $"/admin/products/{product}/colors?handler=Bind",
            ("Version", CatalogPanel.S(CatalogPanel.ProductVersion(f, product))), ("GroupId", CatalogPanel.S(group)));

    [Fact]
    public async Task Adding_groups_and_colors_validates_code_and_hex_and_shows_usage_count()
    {
        var (f, c, _) = await CatalogPanel.OpenAsync();
        using var _f = f;
        var r = await CatalogPanel.PostAsync(c, "/admin/swatch?handler=GroupAdd", ("NewGroup.Name", "Leather"));
        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
        int group;
        using (var db = f.Db()) group = db.ColorGroups.Single(x => x.Name == "Leather").Id;
        Assert.Equal($"/admin/swatch?group={group}", Panel.Path(r));

        r = await CatalogPanel.PostAsync(c, "/admin/swatch?handler=GroupAdd", ("NewGroup.Name", " leather "));
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode); // same name

        r = await CatalogPanel.PostAsync(c, $"/admin/swatch?group={group}&handler=ColorAdd",
            ("NewColor.Name", "Tab"), ("NewColor.SwatchCode", "D-7"), ("NewColor.Code", "a52"));
        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
        Color tab;
        using (var db = f.Db()) tab = db.Colors.AsNoTracking().Single(x => x.Name == "Tab");
        Assert.Equal(("#AA5522", "D-7", group, true), (tab.Code, tab.SwatchCode, tab.ColorGroupId, tab.Active));

        r = await CatalogPanel.PostAsync(c, $"/admin/swatch?group={group}&handler=ColorAdd",
            ("NewColor.Name", "Black"), ("NewColor.SwatchCode", ""), ("NewColor.Code", "black"));
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        Assert.Contains("#RRGGBB", await CatalogPanel.BodyAsync(r));
        r = await CatalogPanel.PostAsync(c, $"/admin/swatch?group={group}&handler=ColorAdd",
            ("NewColor.Name", "Coffee"), ("NewColor.SwatchCode", "d-7"), ("NewColor.Code", ""));
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        Assert.Contains("is used by another color in this group", await CatalogPanel.BodyAsync(r));

        // Color editing and usage count.
        r = await CatalogPanel.PostAsync(c, $"/admin/swatch?color={tab.Id}&handler=ColorSave",
            ("Version", CatalogPanel.S(tab.UpdateDate.Ticks)), ("ColorForm.Name", "Tab leather"), ("ColorForm.SwatchCode", "D-7"), ("ColorForm.Code", "#AA5522"));
        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
        Assert.Equal("Tab leather", Color(f, tab.Id).Name);
        var product = CatalogPanel.ProductId(f, Product);
        Assert.Equal(HttpStatusCode.Redirect, (await BindAsync(f, c, product, group)).StatusCode);
        var page = await c.GetStringAsync("/admin/swatch");
        Assert.Contains("1 product", page);
        Assert.Contains("data-guide=\"swatch\"", page);
        Assert.DoesNotContain("Draft —", page);
    }

    [Fact]
    public async Task A_color_in_use_is_deactivated_not_deleted_and_an_inactive_color_cannot_be_chosen()
    {
        var (f, c, _) = await CatalogPanel.OpenAsync();
        using var _f = f;
        var (group, anthracite, beige) = await SwatchSetupAsync(f);
        var product = CatalogPanel.ProductId(f, Product);
        Assert.Equal(HttpStatusCode.Redirect, (await BindAsync(f, c, product, group)).StatusCode);
        Assert.Equal(2, Options(f, product).Count);

        var catalog = f.Services.GetRequiredService<Catalog>();
        var colors = catalog.Find(Product)!.ColorGroups.Single(x => x.Name == "Fabric A").Colors;
        Assert.Equal(["Anthracite", "Beige"], colors.Select(x => x.Name).Order());
        Assert.Contains("background:#333333", colors.Single(x => x.Name == "Anthracite").Style);

        // The swatch page has no delete; deactivating asks for confirmation and says how many products are affected.
        var panel = WebUtility.HtmlDecode(await c.GetStringAsync($"/admin/swatch?color={beige}"));
        Assert.Contains("This color is an option on 1 products", panel);
        Assert.DoesNotContain("handler=ColorDelete", panel);
        var b = Color(f, beige);
        var r = await CatalogPanel.PostAsync(c, $"/admin/swatch?color={beige}&handler=ColorInactive", ("Version", CatalogPanel.S(b.UpdateDate.Ticks)));
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        Assert.True(Color(f, beige).Active);
        r = await CatalogPanel.PostAsync(c, $"/admin/swatch?color={beige}&handler=ColorInactive", ("Version", CatalogPanel.S(b.UpdateDate.Ticks)), ("Confirmation", "yes"));
        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
        Assert.Equal($"/admin/swatch?color={beige}", Panel.Path(r));
        Assert.False(Color(f, beige).Active);
        using (var db = f.Db())
        {
            Assert.Equal(2, db.Colors.Count());               // not deleted
            Assert.Equal(2, Options(f, product).Count);        // the product's color setting is kept too
        }

        colors = catalog.Find(Product)!.ColorGroups.Single(x => x.Name == "Fabric A").Colors;
        Assert.Equal(["Anthracite"], colors.Select(x => x.Name));

        // Product tab: the inactive color is shown with a warning and cannot be the default.
        var tab = WebUtility.HtmlDecode(await c.GetStringAsync($"/admin/products/{product}/colors"));
        Assert.Contains("Inactive color: cannot be selected", tab);
        r = await SaveAsync(f, c, product, group, required: false, defaultValue: beige, (anthracite, true, ""), (beige, true, ""));
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        Assert.Contains("an inactive color cannot be the default", await CatalogPanel.BodyAsync(r));

        // Once an inactive color is removed it cannot be linked again.
        r = await SaveAsync(f, c, product, group, required: false, defaultValue: null, (anthracite, true, ""), (beige, false, ""));
        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
        Assert.Single(Options(f, product));
        Assert.DoesNotContain("Beige", WebUtility.HtmlDecode(await c.GetStringAsync($"/admin/products/{product}/colors")));
        r = await SaveAsync(f, c, product, group, required: false, defaultValue: null, (anthracite, true, ""), (beige, true, ""));
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        Assert.Contains("an inactive color cannot be linked to a product as an option", await CatalogPanel.BodyAsync(r));
        Assert.Single(Options(f, product));

        // When a group is deactivated all its colors leave the storefront; they return when it is activated.
        int secondProduct = CatalogPanel.ProductId(f, "harbor-executive-bundle");
        Assert.Equal(HttpStatusCode.Redirect, (await BindAsync(f, c, secondProduct, group)).StatusCode);
        Assert.Single(Options(f, secondProduct)); // only the active color gets linked
        ColorGroup g;
        using (var db = f.Db()) g = db.ColorGroups.AsNoTracking().Single(x => x.Id == group);
        r = await CatalogPanel.PostAsync(c, $"/admin/swatch?group={group}&handler=GroupInactive", ("Version", CatalogPanel.S(g.UpdateDate.Ticks)), ("Confirmation", "yes"));
        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
        Assert.Empty(catalog.Find(Product)!.ColorGroups);
        Assert.Equal(HttpStatusCode.BadRequest, (await BindAsync(f, c, CatalogPanel.ProductId(f, "halden-executive-bundle"), group)).StatusCode);
        using (var db = f.Db()) g = db.ColorGroups.AsNoTracking().Single(x => x.Id == group);
        r = await CatalogPanel.PostAsync(c, $"/admin/swatch?group={group}&handler=GroupActive", ("Version", CatalogPanel.S(g.UpdateDate.Ticks)));
        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
        Assert.Contains("Anthracite", catalog.Find(Product)!.ColorGroups.Single(x => x.Name == "Fabric A").Colors.Select(x => x.Name));
    }

    static Task<HttpResponseMessage> SaveAsync(CommerceFactory f, HttpClient c, int product, int group, bool required, int? defaultValue,
        params (int Color, bool Included, string Difference)[] colors)
    {
        var fields = new List<(string, string)>
        {
            ("Version", CatalogPanel.S(CatalogPanel.ProductVersion(f, product))),
            ("Groups[0].GroupId", CatalogPanel.S(group)),
            ("Groups[0].Default", defaultValue?.ToString(CultureInfo.InvariantCulture) ?? ""),
        };
        if (required) fields.Add(("Groups[0].Required", "true"));
        for (var i = 0; i < colors.Length; i++)
        {
            fields.Add(($"Groups[0].Colors[{i}].ColorId", CatalogPanel.S(colors[i].Color)));
            if (colors[i].Included) fields.Add(($"Groups[0].Colors[{i}].Included", "true"));
            fields.Add(($"Groups[0].Colors[{i}].PriceDifference", colors[i].Difference));
        }
        return CatalogPanel.PostAsync(c, $"/admin/products/{product}/colors", [.. fields]);
    }

    [Fact]
    public async Task Color_options_save_required_default_and_price_difference_and_a_group_can_be_removed()
    {
        var (f, c, _) = await CatalogPanel.OpenAsync();
        using var _f = f;
        var (group, anthracite, beige) = await SwatchSetupAsync(f);
        var product = CatalogPanel.ProductId(f, Product);
        var tab = await c.GetStringAsync($"/admin/products/{product}/colors");
        Assert.Contains("data-guide=\"product-colors\"", tab);
        Assert.DoesNotContain("Draft —", tab);
        Assert.Contains("Fabric A (2 color", tab);
        Assert.Equal(HttpStatusCode.Redirect, (await BindAsync(f, c, product, group)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await BindAsync(f, c, product, group)).StatusCode); // already linked

        // A dotted cent value is ambiguous: it is rejected and nothing is written.
        var r = await SaveAsync(f, c, product, group, required: true, defaultValue: anthracite, (anthracite, true, ""), (beige, true, "1500.50"));
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        Assert.Contains("ambiguous", await CatalogPanel.BodyAsync(r));
        Assert.All(Options(f, product), s => Assert.Equal((false, false, 0m), (s.Required, s.Default, s.PriceDifference)));
        // A difference that would push the product price negative is rejected (Ostra ₺209.887).
        r = await SaveAsync(f, c, product, group, required: true, defaultValue: anthracite, (anthracite, true, ""), (beige, true, "-300.000"));
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        // A group cannot be left with no colors.
        r = await SaveAsync(f, c, product, group, required: true, defaultValue: null, (anthracite, false, ""), (beige, false, ""));
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);

        r = await SaveAsync(f, c, product, group, required: true, defaultValue: anthracite, (anthracite, true, ""), (beige, true, "1.500,50"));
        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
        var s = Options(f, product);
        Assert.Equal((true, true, 0m), (s[0].Required, s[0].Default, s[0].PriceDifference));
        Assert.Equal((true, false, 1500.50m), (s[1].Required, s[1].Default, s[1].PriceDifference));
        // A swatch color is not a withdrawal exception.
        using (var db = f.Db()) Assert.False(db.Products.AsNoTracking().Single(x => x.Id == product).WithdrawalException);
        var storefrontColors = f.Services.GetRequiredService<Catalog>().Find(Product)!.ColorGroups.Single(x => x.Name == "Fabric A");
        Assert.True(storefrontColors.Required);
        Assert.Equal(1500.50m, storefrontColors.Colors.Single(x => x.Name == "Beige").PriceDifference);
        Assert.True(storefrontColors.Colors.Single(x => x.Name == "Anthracite").Default);

        // Saving with a stale product version conflicts.
        var old = CatalogPanel.ProductVersion(f, product);
        Assert.Equal(HttpStatusCode.Redirect, (await SaveAsync(f, c, product, group, required: false, defaultValue: anthracite, (anthracite, true, ""), (beige, true, "1.500,50"))).StatusCode);
        r = await CatalogPanel.PostAsync(c, $"/admin/products/{product}/colors",
            ("Version", CatalogPanel.S(old)), ("Groups[0].GroupId", CatalogPanel.S(group)), ("Groups[0].Default", ""),
            ("Groups[0].Colors[0].ColorId", CatalogPanel.S(anthracite)), ("Groups[0].Colors[0].Included", "true"),
            ("Groups[0].Colors[1].ColorId", CatalogPanel.S(beige)), ("Groups[0].Colors[1].Included", "true"));
        Assert.Equal(HttpStatusCode.Conflict, r.StatusCode);

        // Removing the group deletes all its rows.
        r = await CatalogPanel.PostAsync(c, $"/admin/products/{product}/colors?handler=Remove",
            ("Version", CatalogPanel.S(CatalogPanel.ProductVersion(f, product))), ("GroupId", CatalogPanel.S(group)));
        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
        Assert.Empty(Options(f, product));
    }
}
