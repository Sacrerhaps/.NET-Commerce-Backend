using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using CommerceBackend.Tests.Infrastructure;
using CommerceBackend.Web;
using CommerceBackend.Web.Infrastructure.Panel;
using CommerceBackend.Web.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CommerceBackend.Tests;

/// <summary>Shared test helpers for the category, swatch and bundle pages (signing in as Content editor, form posting).</summary>
static class CatalogPanel
{
    public const string Email = "content@example.com";

    /// <summary>Opens a panel factory plus a client signed in as a Content editor.</summary>
    public static async Task<(CommerceFactory F, HttpClient C, int User)> OpenAsync()
    {
        var f = Panel.Factory();
        var id = await Panel.StaffAddAsync(f, Email, Panel.Password, AppRoles.Content);
        return (f, await Panel.LogInAsync(f, Email), id);
    }

    /// <summary>Takes the form token from the categories page (it is the same on every form) and posts to the target.</summary>
    public static Task<HttpResponseMessage> PostAsync(HttpClient c, string target, params (string Name, string Value)[] fields) =>
        Panel.SendAsync(c, "/admin/categories", fields.Select(x => new KeyValuePair<string, string>(x.Name, x.Value)), target);

    public static string S(long version) => version.ToString(CultureInfo.InvariantCulture);

    public static string S(int id) => id.ToString(CultureInfo.InvariantCulture);

    public static long ProductVersion(CommerceFactory f, int product)
    {
        using var db = f.Db();
        return db.Products.AsNoTracking().Single(x => x.Id == product).UpdateDate.Ticks;
    }

    public static int ProductId(CommerceFactory f, string slug)
    {
        using var db = f.Db();
        return db.Products.AsNoTracking().Single(x => x.Slug == slug).Id;
    }

    public static async Task<string> BodyAsync(HttpResponseMessage r) => WebUtility.HtmlDecode(await r.Content.ReadAsStringAsync());
}

/// <summary>
/// Categories page: loops are rejected; a slug change writes a 301; order and parent are changed in the tree; the product order
/// within a category is used by the storefront; deactivation shows the affected product count, asks for confirmation, and a
/// product whose primary category is inactive is not listed on the storefront; no deletion; concurrency.
/// </summary>
public class CategoryPanelTests
{
    static Category Category(CommerceFactory f, string slug)
    {
        using var db = f.Db();
        return db.Categories.AsNoTracking().Single(x => x.Slug == slug);
    }

    static long Version(CommerceFactory f, string slug) => Category(f, slug).UpdateDate.Ticks;

    static long TreeVersion(CommerceFactory f)
    {
        using var db = f.Db();
        return db.Categories.AsNoTracking().Max(x => x.UpdateDate).Ticks;
    }

    static (string, string)[] Form(Category k, long version, string? name = null, string? slug = null, int? parent = null, bool topKeep = true,
        string? metaTitle = null) =>
    [
        ("Version", CatalogPanel.S(version)), ("Form.Name", name ?? k.Name), ("Form.Slug", slug ?? k.Slug),
        ("Form.ParentId", (topKeep ? parent ?? k.ParentId : parent)?.ToString(CultureInfo.InvariantCulture) ?? ""),
        ("Form.Login", k.Login ?? ""), ("Form.Description", k.Description ?? ""),
        ("Form.MetaTitle", metaTitle ?? k.MetaTitle ?? ""), ("Form.MetaDescription", k.MetaDescription ?? ""),
    ];

    static async Task<int> NewAsync(HttpClient c, string name, int? parent = null)
    {
        var r = await CatalogPanel.PostAsync(c, "/admin/categories?handler=New",
            ("New.Name", name), ("New.Slug", ""), ("New.ParentId", parent?.ToString(CultureInfo.InvariantCulture) ?? ""));
        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
        var path = Panel.Path(r)!;
        Assert.Matches("^/admin/categories/[0-9]+$", path);
        return int.Parse(path.Split('/')[^1], CultureInfo.InvariantCulture);
    }

    [Fact]
    public async Task Adding_a_category_rejects_loops_and_tree_changes_order_and_parent()
    {
        var (f, c, _) = await CatalogPanel.OpenAsync();
        using var _f = f;
        var desks = await NewAsync(c, "Desks");
        var meeting = await NewAsync(c, "Meeting Desks", desks);
        var executive = Category(f, "executive-bundles");
        var chair = Category(f, "manager-chairs");
        var m = Category(f, "desks");
        Assert.Equal("meeting-desks", Category(f, "meeting-desks").Slug);
        Assert.Equal(desks, Category(f, "meeting-desks").ParentId);

        // The parent picker lists neither the category itself nor its subcategories.
        var page = await c.GetStringAsync($"/admin/categories/{desks}");
        var picker = Regex.Match(page, "id=\"Form_ParentId\"[\\s\\S]*?</select>").Value;
        Assert.Contains($"value=\"{executive.Id}\"", picker);
        Assert.DoesNotContain($"value=\"{desks}\"", picker);
        Assert.DoesNotContain($"value=\"{meeting}\"", picker);
        Assert.Contains("data-tree", page);
        Assert.Contains("data-guide=\"categories\"", page);
        Assert.DoesNotContain("Draft —", page);

        // Loop from the form: Desks cannot be moved under its own subcategory.
        var r = await CatalogPanel.PostAsync(c, $"/admin/categories/{desks}?handler=Save", Form(m, m.UpdateDate.Ticks, parent: meeting));
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        Assert.Contains("cannot be moved under its own subcategory", await CatalogPanel.BodyAsync(r));
        Assert.Null(Category(f, "desks").ParentId);

        // Loop from the tree: Desks to Meeting, Meeting to Desks.
        r = await CatalogPanel.PostAsync(c, "/admin/categories?handler=Tree",
            ("Version", CatalogPanel.S(TreeVersion(f))),
            ("TreeId", CatalogPanel.S(executive.Id)), ("TreeParent", ""),
            ("TreeId", CatalogPanel.S(chair.Id)), ("TreeParent", ""),
            ("TreeId", CatalogPanel.S(desks)), ("TreeParent", CatalogPanel.S(meeting)),
            ("TreeId", CatalogPanel.S(meeting)), ("TreeParent", CatalogPanel.S(desks)));
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        Assert.Contains("cannot be moved under its own subcategory", await CatalogPanel.BodyAsync(r));
        Assert.Null(Category(f, "desks").ParentId);

        // Valid tree: Desks first, Manager Chairs under Executive Bundles.
        r = await CatalogPanel.PostAsync(c, "/admin/categories?handler=Tree",
            ("Version", CatalogPanel.S(TreeVersion(f))),
            ("TreeId", CatalogPanel.S(desks)), ("TreeParent", ""),
            ("TreeId", CatalogPanel.S(meeting)), ("TreeParent", CatalogPanel.S(desks)),
            ("TreeId", CatalogPanel.S(executive.Id)), ("TreeParent", ""),
            ("TreeId", CatalogPanel.S(chair.Id)), ("TreeParent", CatalogPanel.S(executive.Id)));
        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
        Assert.Equal("/admin/categories", Panel.Path(r));
        Assert.Equal(1, Category(f, "desks").Order);
        Assert.Equal(2, Category(f, "executive-bundles").Order);
        Assert.Equal(executive.Id, Category(f, "manager-chairs").ParentId);

        // The notification appears once after the PRG redirect.
        var next = await c.GetStringAsync("/admin/categories");
        Assert.Contains("Category tree saved.", next);

        // Saving the order with a stale tree version conflicts (data is not overwritten).
        r = await CatalogPanel.PostAsync(c, "/admin/categories?handler=Tree",
            ("Version", CatalogPanel.S(executive.UpdateDate.Ticks)),
            ("TreeId", CatalogPanel.S(executive.Id)), ("TreeParent", ""),
            ("TreeId", CatalogPanel.S(chair.Id)), ("TreeParent", ""),
            ("TreeId", CatalogPanel.S(desks)), ("TreeParent", ""),
            ("TreeId", CatalogPanel.S(meeting)), ("TreeParent", ""));
        Assert.Equal(HttpStatusCode.Conflict, r.StatusCode);
        Assert.Equal(executive.Id, Category(f, "manager-chairs").ParentId);
    }

    [Fact]
    public async Task Changing_a_slug_writes_a_301_moves_redirects_to_the_old_address_and_can_be_reverted()
    {
        var (f, c, _) = await CatalogPanel.OpenAsync();
        using var _f = f;
        using (var db = f.Db())
        {
            // A mapping row that points to the category address and one that "holds" the category address.
            db.Redirects.Add(new Redirect { OldPath = "/k/executive-bundles", NewPath = "/products/executive-bundles", Source = RedirectSource.Wayback });
            db.Redirects.Add(new Redirect { OldPath = "/products/old-chair", NewPath = "/products", Source = RedirectSource.Wayback });
            await db.SaveChangesAsync();
        }
        var site = f.Client();
        var catalog = f.Services.GetRequiredService<Catalog>();
        Assert.Contains(catalog.Categories(), x => x.Slug == "executive-bundles");

        var k = Category(f, "executive-bundles");
        var r = await CatalogPanel.PostAsync(c, $"/admin/categories/{k.Id}?handler=Save", Form(k, k.UpdateDate.Ticks, slug: "Executive Room Bundles"));
        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
        Assert.Equal("executive-room-bundles", Category(f, "executive-room-bundles").Slug);
        using (var db = f.Db())
        {
            var y = db.Redirects.AsNoTracking().Single(x => x.OldPath == "/products/executive-bundles");
            Assert.Equal("/products/executive-room-bundles", y.NewPath);
            Assert.Equal(RedirectSource.SlugChange, y.Source);
            Assert.True(y.Active);
            Assert.Equal("/products/executive-room-bundles", db.Redirects.AsNoTracking().Single(x => x.OldPath == "/k/executive-bundles").NewPath);
        }
        var old = await site.GetAsync("/products/executive-bundles");
        Assert.Equal(HttpStatusCode.MovedPermanently, old.StatusCode);
        Assert.Equal("/products/executive-room-bundles", Panel.Path(old));
        Assert.Equal("/products/executive-room-bundles", Panel.Path(await site.GetAsync("/k/executive-bundles"))); // single hop
        Assert.Contains(catalog.Categories(), x => x.Slug == "executive-room-bundles");
        Assert.DoesNotContain(catalog.Categories(), x => x.Slug == "executive-bundles");

        // Going back to the old address: the redirect from it closes and the page opens again.
        k = Category(f, "executive-room-bundles");
        r = await CatalogPanel.PostAsync(c, $"/admin/categories/{k.Id}?handler=Save", Form(k, k.UpdateDate.Ticks, slug: "executive-bundles"));
        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
        Assert.Contains(catalog.Categories(), x => x.Slug == "executive-bundles");
        Assert.Equal("/products/executive-bundles", Panel.Path(await site.GetAsync("/products/executive-room-bundles")));
        Assert.Equal("/products/executive-bundles", Panel.Path(await site.GetAsync("/k/executive-bundles")));

        // The address of another category and an address that is the source of a mapping row cannot be used.
        k = Category(f, "executive-bundles");
        r = await CatalogPanel.PostAsync(c, $"/admin/categories/{k.Id}?handler=Save", Form(k, k.UpdateDate.Ticks, slug: "manager-chairs"));
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        Assert.Contains("is used by another category", await CatalogPanel.BodyAsync(r));
        r = await CatalogPanel.PostAsync(c, $"/admin/categories/{k.Id}?handler=Save", Form(k, k.UpdateDate.Ticks, slug: "old-chair"));
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        Assert.Contains("is the source of a redirect in the old site mapping", await CatalogPanel.BodyAsync(r));
        Assert.Equal("executive-bundles", Category(f, "executive-bundles").Slug);
    }

    [Fact]
    public async Task Deactivating_shows_affected_products_asks_confirmation_redirects_and_closes_when_activated()
    {
        var (f, c, _) = await CatalogPanel.OpenAsync();
        using var _f = f;
        var site = f.Client();
        var catalog = f.Services.GetRequiredService<Catalog>();
        var k = Category(f, "executive-bundles");

        var page = WebUtility.HtmlDecode(await c.GetStringAsync($"/admin/categories/{k.Id}"));
        Assert.Contains("This category has 5 products; for 5 of them it is the primary category", page);
        Assert.Contains("data-confirmation-summary=\"This category has 5 products", page);
        Assert.DoesNotContain("handler=Delete", page); // categories are not deleted

        var r = await CatalogPanel.PostAsync(c, $"/admin/categories/{k.Id}?handler=Inactive", ("Version", CatalogPanel.S(k.UpdateDate.Ticks)), ("Target", "products"));
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        Assert.Contains("Confirm deactivation in the confirmation dialog", await CatalogPanel.BodyAsync(r));
        Assert.True(Category(f, "executive-bundles").Active);

        r = await CatalogPanel.PostAsync(c, $"/admin/categories/{k.Id}?handler=Inactive",
            ("Version", CatalogPanel.S(k.UpdateDate.Ticks)), ("Target", "products"), ("Confirmation", "yes"));
        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
        Assert.False(Category(f, "executive-bundles").Active);
        using (var db = f.Db())
        {
            Assert.Equal(5, db.ProductCategories.Count(x => x.CategoryId == k.Id)); // links are kept
            var y = db.Redirects.AsNoTracking().Single(x => x.OldPath == "/products/executive-bundles");
            Assert.Equal(("/products", RedirectSource.Manual, true), (y.NewPath, y.Source, y.Active));
        }
        var address = await site.GetAsync("/products/executive-bundles");
        Assert.Equal(HttpStatusCode.MovedPermanently, address.StatusCode);
        Assert.Equal("/products", Panel.Path(address));
        // A product whose primary (and only) category is inactive is not listed on the storefront.
        Assert.Null(catalog.Find("aster-executive-bundle"));
        Assert.DoesNotContain(catalog.Categories(), x => x.Slug == "executive-bundles");

        k = Category(f, "executive-bundles");
        r = await CatalogPanel.PostAsync(c, $"/admin/categories/{k.Id}?handler=Active", ("Version", CatalogPanel.S(k.UpdateDate.Ticks)));
        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
        Assert.True(Category(f, "executive-bundles").Active);
        using (var db = f.Db())
            Assert.False(db.Redirects.AsNoTracking().Single(x => x.OldPath == "/products/executive-bundles").Active);
        Assert.Contains(catalog.Categories(), x => x.Slug == "executive-bundles");
        Assert.NotNull(catalog.Find("aster-executive-bundle"));
    }

    [Fact]
    public async Task Product_order_within_a_category_is_saved_and_the_catalog_lists_in_that_order()
    {
        var (f, c, _) = await CatalogPanel.OpenAsync();
        using var _f = f;
        var k = Category(f, "manager-chairs");
        string[] requested = ["solo-upholstered-manager-chair", "alma-upholstered-manager-chair", "fjord-mesh-manager-chair",
            "ember-mesh-manager-chair", "onyx-mesh-manager-chair"];
        var ids = requested.Select(s => CatalogPanel.ProductId(f, s)).ToList();

        // Without a manual order the category is sorted by price, highest first. The panel list shows the same order.
        var catalog = f.Services.GetRequiredService<Catalog>();
        var priceOrder = catalog.Category("manager-chairs").Select(x => x.Slug).ToList();
        Assert.Equal(requested.Order().ToList(), priceOrder.Order().ToList());
        Assert.NotEqual(requested, priceOrder); // the manual order below really is a change
        Assert.False(catalog.CategoryManualSorted("manager-chairs"));
        var panelEmpty = await c.GetStringAsync($"/admin/categories/{k.Id}");
        Assert.Equal(priceOrder.Select(s => CatalogPanel.ProductId(f, s)),
            Regex.Matches(panelEmpty, "name=\"Order\" value=\"([0-9]+)\"").Select(m => int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture)));

        // An incomplete list is rejected.
        var r = await CatalogPanel.PostAsync(c, $"/admin/categories/{k.Id}?handler=ProductOrder",
            [("Version", CatalogPanel.S(k.UpdateDate.Ticks)), .. ids.Skip(1).Select(id => ("Order", CatalogPanel.S(id)))]);
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);

        r = await CatalogPanel.PostAsync(c, $"/admin/categories/{k.Id}?handler=ProductOrder",
            [("Version", CatalogPanel.S(k.UpdateDate.Ticks)), .. ids.Select(id => ("Order", CatalogPanel.S(id)))]);
        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
        using (var db = f.Db())
        {
            var sequences = db.ProductCategories.AsNoTracking().Where(x => x.CategoryId == k.Id).ToDictionary(x => x.ProductId, x => x.Order);
            Assert.Equal([1, 2, 3, 4, 5], ids.Select(id => sequences[id]));
        }
        Assert.Equal(requested, catalog.Category("manager-chairs").Select(x => x.Slug));
        Assert.True(catalog.CategoryManualSorted("manager-chairs")); // manual order was set

        // The panel list follows the new order; a second save with a stale version conflicts.
        var panel = await c.GetStringAsync($"/admin/categories/{k.Id}");
        Assert.Equal(ids, Regex.Matches(panel, "name=\"Order\" value=\"([0-9]+)\"").Select(m => int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture)));
        r = await CatalogPanel.PostAsync(c, $"/admin/categories/{k.Id}?handler=ProductOrder",
            [("Version", CatalogPanel.S(k.UpdateDate.Ticks)), .. Enumerable.Reverse(ids).Select(id => ("Order", CatalogPanel.S(id)))]);
        Assert.Equal(HttpStatusCode.Conflict, r.StatusCode);
        Assert.Contains("not saved", await CatalogPanel.BodyAsync(r));
    }

    [Fact]
    public async Task Cover_meta_and_concurrency()
    {
        var (f, c, _) = await CatalogPanel.OpenAsync();
        using var _f = f;
        var hash = new string('a', 62) + "bc";
        int media;
        using (var db = f.Db())
        {
            var m = new MediaFile { Hash = hash, OriginalPath = "original/x.jpg", OriginalName = "executive-cover.jpg", Type = "image/jpeg" };
            db.MediaFiles.Add(m);
            await db.SaveChangesAsync();
            media = m.Id;
        }
        var k = Category(f, "executive-bundles");
        var page = await c.GetStringAsync($"/admin/categories/{k.Id}?media=executive");
        Assert.Contains("executive-cover.jpg", page);
        Assert.Contains($"/media/aa/{hash}-480.webp", page);

        var r = await CatalogPanel.PostAsync(c, $"/admin/categories/{k.Id}?handler=Cover",
            ("Version", CatalogPanel.S(k.UpdateDate.Ticks)), ("MediaId", CatalogPanel.S(media)));
        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
        Assert.Equal(media, Category(f, "executive-bundles").CoverMediaId);
        Assert.Equal($"/media/aa/{hash}-480.webp", f.Services.GetRequiredService<Catalog>().Categories().Single(x => x.Slug == "executive-bundles").Image);

        // Meta title and description are kept in the catalog.
        k = Category(f, "executive-bundles");
        var form = Form(k, k.UpdateDate.Ticks, metaTitle: "Executive Room Bundles").ToList();
        form[^1] = ("Form.MetaDescription", "Executive room for bundles.");
        r = await CatalogPanel.PostAsync(c, $"/admin/categories/{k.Id}?handler=Save", [.. form]);
        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
        var meta = f.Services.GetRequiredService<Catalog>().CategoryMeta("executive-bundles")!;
        Assert.Equal(("Executive Room Bundles", "Executive room for bundles."), (meta.MetaTitle, meta.MetaDescription));

        // Two sessions: the second save arrives with the old version, gets the conflict screen, and data is not overwritten.
        await Panel.StaffAddAsync(f, "mehmet@example.com", Panel.Password, AppRoles.Content);
        var mehmet = await Panel.LogInAsync(f, "mehmet@example.com");
        var startup = Category(f, "executive-bundles");
        r = await CatalogPanel.PostAsync(c, $"/admin/categories/{startup.Id}?handler=Save", Form(startup, startup.UpdateDate.Ticks, name: "Executive Bundles A"));
        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
        r = await Panel.SendAsync(mehmet, "/admin/categories",
            Form(startup, startup.UpdateDate.Ticks, name: "Executive Bundles B").Select(x => new KeyValuePair<string, string>(x.Item1, x.Item2)),
            $"/admin/categories/{startup.Id}?handler=Save");
        Assert.Equal(HttpStatusCode.Conflict, r.StatusCode);
        var body = await CatalogPanel.BodyAsync(r);
        Assert.Contains("not saved", body);
        Assert.Contains(PanelPageModel.ConflictMessage, body);
        Assert.Equal("Executive Bundles A", Category(f, "executive-bundles").Name);

        // The cover is removed.
        k = Category(f, "executive-bundles");
        r = await CatalogPanel.PostAsync(c, $"/admin/categories/{k.Id}?handler=Cover", ("Version", CatalogPanel.S(k.UpdateDate.Ticks)));
        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
        Assert.Null(Category(f, "executive-bundles").CoverMediaId);
    }

    /// <summary>
    /// The intro and guide text written in the panel are visible on the category page (no field is saved in the panel and then
    /// invisible); the guide text is rich text, cleaned to allowed tags on save and on render. It does not appear in search results.
    /// The focus point of the chosen cover becomes the object-position of the category dot.
    /// </summary>
    [Fact]
    public async Task Intro_and_guide_text_are_kept_in_the_catalog_and_cleaned_and_cover_focus_is_kept()
    {
        var (f, c, _) = await CatalogPanel.OpenAsync();
        using var _f = f;
        var catalog = f.Services.GetRequiredService<Catalog>();
        Assert.True(catalog.CategoryMeta("executive-bundles") is null or { Login: null, Description: null });

        var k = Category(f, "executive-bundles");
        var form = Form(k, k.UpdateDate.Ticks).ToList();
        form[4] = ("Form.Login", "  Admin room for bundle options.  ");
        form[5] = ("Form.Description", "<h1>How to choose?</h1><p>Desk <strong>width</strong> to fit the room.</p><script>alert(1)</script><p onclick=\"x()\">Maintenance</p>");
        var r = await CatalogPanel.PostAsync(c, $"/admin/categories/{k.Id}?handler=Save", [.. form]);
        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
        var registered = WebUtility.HtmlDecode(Category(f, "executive-bundles").Description!);
        Assert.DoesNotContain("<script", registered);
        Assert.DoesNotContain("onclick", registered);
        Assert.Contains("<h2>How to choose?</h2>", registered);

        var meta = catalog.CategoryMeta("executive-bundles")!;
        Assert.Equal("Admin room for bundle options.", meta.Login);
        Assert.StartsWith("<h2>How to choose?</h2><p>Desk <strong>width</strong> to fit the room.</p>", WebUtility.HtmlDecode(meta.Description!));
        Assert.DoesNotContain("alert(1)", meta.Description);

        // Saving an untouched form again does not change the text (an empty save does not advance the version).
        k = Category(f, "executive-bundles");
        r = await CatalogPanel.PostAsync(c, $"/admin/categories/{k.Id}?handler=Save", Form(k, k.UpdateDate.Ticks));
        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
        Assert.Equal(k.UpdateDate, Category(f, "executive-bundles").UpdateDate);

        // Cover and focus are kept in the catalog (focus as an object-position); the storefront category list draws the category icon instead of the cover.
        var hash = new string('d', 62) + "ef";
        using (var db = f.Db())
        {
            var m = new MediaFile { Hash = hash, OriginalPath = "original/k.jpg", Type = "image/jpeg", FocusX = 0.3, FocusY = 0.25 };
            db.MediaFiles.Add(m);
            await db.SaveChangesAsync();
            k = Category(f, "executive-bundles");
            r = await CatalogPanel.PostAsync(c, $"/admin/categories/{k.Id}?handler=Cover",
                ("Version", CatalogPanel.S(k.UpdateDate.Ticks)), ("MediaId", CatalogPanel.S(m.Id)));
            Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
        }
        var cover = $"/media/dd/{hash}-480.webp";
        Assert.Equal(cover, catalog.Categories().Single(x => x.Slug == "executive-bundles").Image);
        Assert.Equal("30% 25%", catalog.Focus(cover));
    }

    [Fact]
    public async Task Sales_role_cannot_write_categories_and_a_request_without_a_token_is_rejected()
    {
        var (f, c, _) = await CatalogPanel.OpenAsync();
        using var _f = f;
        await Panel.StaffAddAsync(f, "order@example.com", Panel.Password, AppRoles.Order);
        var s = await Panel.LogInAsync(f, "order@example.com");
        var k = Category(f, "executive-bundles");
        var token = Panel.Token(await s.GetStringAsync("/admin")); // its own token: only the permission is tested
        var r = await s.PostAsync($"/admin/categories/{k.Id}?handler=Inactive", new FormUrlEncodedContent(
            [new("Version", CatalogPanel.S(k.UpdateDate.Ticks)), new("Confirmation", "yes"), new("__RequestVerificationToken", token)]));
        Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode);
        r = await c.PostAsync($"/admin/categories/{k.Id}?handler=Inactive", new FormUrlEncodedContent(
            [new("Version", CatalogPanel.S(k.UpdateDate.Ticks)), new("Confirmation", "yes")]));
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        Assert.True(Category(f, "executive-bundles").Active);
    }
}
