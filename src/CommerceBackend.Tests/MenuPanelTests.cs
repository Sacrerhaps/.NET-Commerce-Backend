using System.Net;
using System.Text.RegularExpressions;
using CommerceBackend.Tests.Infrastructure;
using CommerceBackend.Web.Infrastructure.Content;
using CommerceBackend.Web.Data;
using Microsoft.EntityFrameworkCore;
using static CommerceBackend.Tests.Infrastructure.EditorForm;

namespace CommerceBackend.Tests;

/// <summary>
/// Menus: target picker, at most two levels, hiding an item with an inactive target on the storefront and warning in the panel,
/// dropdown menu / indented mobile menu / footer column / legal strip rendering, concurrency, permissions.
/// </summary>
public class MenuPanelTests
{
    static async Task<(CommerceFactory F, HttpClient Content, HttpClient Storefront)> SetupAsync()
    {
        var f = Panel.Factory();
        await Panel.StaffAddAsync(f, "content@example.com", Panel.Password, AppRoles.Content);
        return (f, await Panel.LogInAsync(f, "content@example.com"), f.Client());
    }

    static string Form(MenuPosition k) => $"menu-{k}";

    static async Task<List<KeyValuePair<string, string>>> OpenAsync(HttpClient c, MenuPosition k) =>
        Fields(await c.GetStringAsync("/admin/menus"), Form(k));

    static Task<HttpResponseMessage> SaveAsync(HttpClient c, MenuPosition k, List<KeyValuePair<string, string>> fields) =>
        Panel.SendAsync(c, "/admin/menus", fields, $"/admin/menus?handler=Save&position={k}");

    /// <summary>Adds a new item row at the end of the form (the "Add item" button in the browser).</summary>
    static List<KeyValuePair<string, string>> ItemAdd(List<KeyValuePair<string, string>> a, MenuPosition k, string code, string label, string type,
        string? targetField = null, string? target = null, int level = 1, bool active = true, bool newTab = false)
    {
        Add(a, $"m:{k}:s", code);
        Add(a, $"m:{k}:o:{code}:id", "");
        Add(a, $"m:{k}:o:{code}:level", level.ToString());
        Add(a, $"m:{k}:o:{code}:label", label);
        Add(a, $"m:{k}:o:{code}:targetType", type);
        if (targetField is not null) Add(a, $"m:{k}:o:{code}:{targetField}", target ?? "");
        Add(a, $"m:{k}:o:{code}:active", active ? "1" : "0");
        Add(a, $"m:{k}:o:{code}:newTab", newTab ? "1" : "0");
        return a;
    }

    static int PageId(CommerceFactory f, string key)
    {
        using var db = f.Db();
        return db.Pages.AsNoTracking().Single(x => x.Key == key).Id;
    }

    // --- Initial state ---------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Menus_screen_shows_the_six_positions_with_the_seeded_items_and_no_draft_banner()
    {
        var (f, content, _) = await SetupAsync();
        using var _ = f;
        var html = await content.GetStringAsync("/admin/menus");
        Assert.DoesNotContain("Draft —", html);
        foreach (var k in new[] { "Parent", "Mobile", "Footer1", "Footer2", "Footer3", "Legal" }) Assert.Contains($"id=\"menu-{k}\"", html);

        // The seed builds groups from the categories that exist in the database: here only "Manager Chairs" exists (the Armchairs group).
        var parent = Fields(html, Form(MenuPosition.Parent));
        var codes = All(parent, "m:Parent:s");
        Assert.Equal(5, codes.Count);
        Assert.Equal(["Armchairs", "Manager Chairs", "Swatch", "About", "Contact"], codes.Select(k => Take(parent, $"m:Parent:o:{k}:label")));
        Assert.Equal(["Group", "Category", "Url", "Url", "Url"], codes.Select(k => Take(parent, $"m:Parent:o:{k}:targetType")));
        Assert.Equal(["1", "2", "1", "1", "1"], codes.Select(k => Take(parent, $"m:Parent:o:{k}:level")));
        Assert.Equal("/swatch", Take(parent, $"m:Parent:o:{codes[2]}:url"));
        Assert.Contains("value=\"Group\"", html);                                                         // the group option exists in the main and mobile menus
        var mobile = Fields(html, Form(MenuPosition.Mobile));
        Assert.Equal(["Group", "Category", "Url", "Url", "Url"], All(mobile, "m:Mobile:s").Select(k => Take(mobile, $"m:Mobile:o:{k}:targetType")));
        Assert.DoesNotContain(parent, a => a.Key.Contains("__K__", StringComparison.Ordinal));              // the template is not part of the form
        Assert.Contains("data-item-template", html);
        var f2 = Fields(html, Form(MenuPosition.Footer2));
        Assert.Equal("Corporate", Take(f2, "m:Footer2:title"));
        Assert.Equal(7, All(f2, "m:Footer2:s").Count);
        Assert.Empty(All(Fields(html, Form(MenuPosition.Legal)), "m:Legal:s"));
    }

    // --- Target picker, save, storefront --------------------------------------------------------------------------------------------

    [Fact]
    public async Task Target_types_are_saved_and_nothing_is_written_when_nothing_changed()
    {
        var (f, content, _) = await SetupAsync();
        using var _ = f;
        int about = PageId(f, "about");
        int productId; int categoryId;
        using (var db = f.Db())
        {
            var u = db.Products.AsNoTracking().First(x => x.Active);
            productId = u.Id;
            var k = db.Categories.AsNoTracking().Include(x => x.Products).First(x => x.Active && x.Products.Count > 0);
            categoryId = k.Id;
        }

        // No change: nothing is written.
        var same = await OpenAsync(content, MenuPosition.Parent);
        (DateTime Version, int Item) ParentMenu()
        {
            using var db = f.Db();
            return (db.Menus.Single(m => m.Position == MenuPosition.Parent).UpdateDate, db.MenuItems.Count(o => o.Menu.Position == MenuPosition.Parent));
        }
        var before = ParentMenu();
        Assert.Equal(HttpStatusCode.Redirect, (await SaveAsync(content, MenuPosition.Parent, same)).StatusCode);
        Assert.Contains("No changes", await content.GetStringAsync("/admin/menus"));
        Assert.Equal(before, ParentMenu());

        var fields = await OpenAsync(content, MenuPosition.Parent);
        ItemAdd(fields, MenuPosition.Parent, "n1", "Company page", "SitePage", "page", about.ToString());
        ItemAdd(fields, MenuPosition.Parent, "n2", "One product", "Product", "product", productId.ToString(), newTab: true);
        ItemAdd(fields, MenuPosition.Parent, "n3", "One category", "Category", "category", categoryId.ToString());
        ItemAdd(fields, MenuPosition.Parent, "n4", "External address", "Url", "url", "https://www.example.com/path");
        Assert.Equal(HttpStatusCode.Redirect, (await SaveAsync(content, MenuPosition.Parent, fields)).StatusCode);

        // Saved items sit in the database with the right fields for the target type.
        using (var db = f.Db())
        {
            var item = db.MenuItems.AsNoTracking().Where(o => o.Menu.Position == MenuPosition.Parent).ToList();
            var page = item.Single(o => o.Label == "Company page");
            Assert.Equal((MenuTargetType.SitePage, (int?)about), (page.TargetType, page.TargetId));
            var product = item.Single(o => o.Label == "One product");
            Assert.Equal((MenuTargetType.Product, (int?)productId, true), (product.TargetType, product.TargetId, product.NewTab));
            var kat = item.Single(o => o.Label == "One category");
            Assert.Equal((MenuTargetType.Category, (int?)categoryId), (kat.TargetType, kat.TargetId));
            var dis = item.Single(o => o.Label == "External address");
            Assert.Equal((MenuTargetType.Url, "https://www.example.com/path"), (dis.TargetType, dis.Url));
            // The order is the form order: seeded items first, then the new ones.
            Assert.True(item.Single(o => o.Label == "Swatch").Order < page.Order);
            Assert.True(product.Order < dis.Order);
        }

        // Same in the panel: saved targets come back into the form.
        var back = await OpenAsync(content, MenuPosition.Parent);
        var codes = All(back, "m:Parent:s");
        Assert.Equal(9, codes.Count);
        Assert.Equal(["SitePage", "Product", "Category", "Url"], codes.Skip(5).Select(k => Take(back, $"m:Parent:o:{k}:targetType")));
        Assert.Equal(about.ToString(), Take(back, $"m:Parent:o:{codes[5]}:page"));
        Assert.Equal("1", Take(back, $"m:Parent:o:{codes[6]}:newTab"));
    }

    [Fact]
    public async Task An_item_with_an_inactive_target_is_hidden_with_a_warning_in_the_panel_and_returns_when_the_target_is_active()
    {
        var (f, content, _) = await SetupAsync();
        using var _ = f;
        var draftPage = PageId(f, "showroom");                                           // a draft in the seed: not published
        int categoryId;
        using (var db = f.Db())
        {
            var k = db.Categories.Include(x => x.Products).First(x => x.Active && x.Products.Count > 0);
            categoryId = k.Id;
        }
        var fields = await OpenAsync(content, MenuPosition.Parent);
        ItemAdd(fields, MenuPosition.Parent, "n1", "Unpublished page", "SitePage", "page", draftPage.ToString());
        ItemAdd(fields, MenuPosition.Parent, "n2", "Category link", "Category", "category", categoryId.ToString());
        ItemAdd(fields, MenuPosition.Parent, "n3", "Closed item", "Url", "url", "/products", active: false);
        await SaveAsync(content, MenuPosition.Parent, fields);

        var panel = await content.GetStringAsync("/admin/menus");
        Assert.Contains("The target page is inactive or not published, so this item is not shown on the storefront.", panel);
        Assert.Contains("The item is not active, so it is not shown on the storefront.", panel);
        Assert.DoesNotContain("The target category is inactive", panel);

        // The category is deactivated: a warning appears in the panel.
        using (var db = f.Db())
        {
            db.Categories.Single(x => x.Id == categoryId).Active = false;
            db.SaveChanges();
        }
        Assert.Contains("The target category is inactive or has no products on the storefront", await content.GetStringAsync("/admin/menus"));
        using (var db = f.Db())
        {
            db.Categories.Single(x => x.Id == categoryId).Active = true;
            db.SaveChanges();
        }
        Assert.DoesNotContain("The target category is inactive", await content.GetStringAsync("/admin/menus"));      // the warning goes away when the target is active again
    }

    // --- At most two levels ----------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_third_level_a_sub_item_as_the_first_item_and_an_item_under_automatic_are_rejected_and_nothing_is_saved()
    {
        var (f, content, _) = await SetupAsync();
        using var _ = f;
        int itemCount;
        using (var db = f.Db()) itemCount = db.MenuItems.Count();

        // Level 3
        var fields = await OpenAsync(content, MenuPosition.Parent);
        ItemAdd(fields, MenuPosition.Parent, "n1", "Third level", "Url", "url", "/products", level: 3);
        var r = await SaveAsync(content, MenuPosition.Parent, fields);
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        var html = await r.Content.ReadAsStringAsync();
        Assert.Contains("A menu can have at most two levels", html);
        Assert.Contains("Not saved: fix 1 item.", html);
        Assert.Contains("value=\"Third level\"", html);                                    // what was typed is kept

        // Level 2 but there is no top item (the first item)
        fields = await OpenAsync(content, MenuPosition.Legal);
        ItemAdd(fields, MenuPosition.Legal, "n1", "Orphan sub-item", "Url", "url", "/data-protection", level: 2);
        r = await SaveAsync(content, MenuPosition.Legal, fields);
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        Assert.Contains("The first item cannot be a sub-item", await r.Content.ReadAsStringAsync());

        // Nothing goes under an automatic-from-categories item
        fields = await OpenAsync(content, MenuPosition.Parent);
        ItemAdd(fields, MenuPosition.Parent, "n1", "Automatic", "CategoriesAutomatic", "quantity", "2");
        ItemAdd(fields, MenuPosition.Parent, "n2", "Placed under it", "Url", "url", "/products", level: 2);
        r = await SaveAsync(content, MenuPosition.Parent, fields);
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        Assert.Contains("Items cannot be placed under", await r.Content.ReadAsStringAsync());

        using (var db = f.Db()) Assert.Equal(itemCount, db.MenuItems.Count());
    }

    // --- Group title ---------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_group_with_no_visible_sub_item_is_not_rendered_with_a_warning_in_the_panel_and_returns_when_the_category_is_active()
    {
        var (f, content, _) = await SetupAsync();
        using var _ = f;
        Assert.DoesNotContain("This group has no sub-item visible on the storefront", await content.GetStringAsync("/admin/menus"));

        using (var db = f.Db())
        {
            db.Categories.Single(x => x.Slug == "manager-chairs").Active = false;
            db.SaveChanges();
        }
        var panel = await content.GetStringAsync("/admin/menus");
        Assert.Contains("This group has no sub-item visible on the storefront, so the group is not shown.", panel);

        using (var db = f.Db())
        {
            db.Categories.Single(x => x.Slug == "manager-chairs").Active = true;
            db.SaveChanges();
        }
        Assert.DoesNotContain("This group has no sub-item visible on the storefront", await content.GetStringAsync("/admin/menus"));
    }

    [Fact]
    public async Task A_group_title_is_saved_only_at_the_top_level_and_only_in_the_main_and_mobile_menus()
    {
        var (f, content, _) = await SetupAsync();
        using var _ = f;
        int itemCount;
        using (var db = f.Db()) itemCount = db.MenuItems.Count();

        // A group cannot be at the sub level.
        var fields = await OpenAsync(content, MenuPosition.Parent);
        ItemAdd(fields, MenuPosition.Parent, "g1", "Inner group", "Group", level: 2);
        var r = await SaveAsync(content, MenuPosition.Parent, fields);
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        Assert.Contains("A group title can only be used at the top level.", await r.Content.ReadAsStringAsync());

        // A footer column and the legal strip cannot have a group (the option is not offered either).
        var panelHtml = await content.GetStringAsync("/admin/menus");
        string FormHtml(MenuPosition k) => Regex.Match(panelHtml, $"<form[^>]*id=\"menu-{k}\".*?</form>", RegexOptions.Singleline).Value;
        Assert.Contains("<option value=\"Group\"", FormHtml(MenuPosition.Parent));
        Assert.Contains("<option value=\"Group\"", FormHtml(MenuPosition.Mobile));
        Assert.DoesNotContain("<option value=\"Group\"", FormHtml(MenuPosition.Footer1));
        Assert.DoesNotContain("<option value=\"Group\"", FormHtml(MenuPosition.Legal));
        fields = await OpenAsync(content, MenuPosition.Footer1);
        ItemAdd(fields, MenuPosition.Footer1, "g2", "Footer group", "Group");
        r = await SaveAsync(content, MenuPosition.Footer1, fields);
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        Assert.Contains("A group title can only be used in the main menu and the mobile menu.", await r.Content.ReadAsStringAsync());
        using (var db = f.Db()) Assert.Equal(itemCount, db.MenuItems.Count());

        // A new group in the main menu: a title with a category under it; it is saved.
        int categoryId;
        using (var db = f.Db()) categoryId = db.Categories.Single(x => x.Slug == "executive-bundles").Id;
        fields = await OpenAsync(content, MenuPosition.Parent);
        ItemAdd(fields, MenuPosition.Parent, "g3", "Executive", "Group");
        ItemAdd(fields, MenuPosition.Parent, "g4", "Executive Bundles", "Category", "category", categoryId.ToString(), level: 2);
        Assert.Equal(HttpStatusCode.Redirect, (await SaveAsync(content, MenuPosition.Parent, fields)).StatusCode);
        using (var db = f.Db())
        {
            var group = db.MenuItems.Single(x => x.Label == "Executive");
            Assert.Equal(MenuTargetType.Group, group.TargetType);
            Assert.Null(group.TargetId);
            Assert.Null(group.Url);
            Assert.Equal(group.Id, db.MenuItems.Single(x => x.Label == "Executive Bundles").ParentId);
        }
    }

    // --- Title, automatic, validation --------------------------------------------------------------------------------------------

    [Fact]
    public async Task Column_title_changes_and_empty_hides_it_automatic_category_count_is_limited_and_an_invalid_address_is_rejected()
    {
        var (f, content, _) = await SetupAsync();
        using var _ = f;
        var fields = await OpenAsync(content, MenuPosition.Footer2);
        Change(fields, "m:Footer2:title", "Legal information");
        Assert.Equal(HttpStatusCode.Redirect, (await SaveAsync(content, MenuPosition.Footer2, fields)).StatusCode);
        Assert.Equal("Legal information", Take(await OpenAsync(content, MenuPosition.Footer2), "m:Footer2:title"));
        using (var db = f.Db()) Assert.Equal("Legal information", db.Menus.Single(m => m.Position == MenuPosition.Footer2).Title);
        fields = await OpenAsync(content, MenuPosition.Footer2);
        Change(fields, "m:Footer2:title", "");
        await SaveAsync(content, MenuPosition.Footer2, fields);
        Assert.True(string.IsNullOrEmpty(Take(await OpenAsync(content, MenuPosition.Footer2), "m:Footer2:title")));

        // Automatic: the count is limited.
        fields = await OpenAsync(content, MenuPosition.Parent);
        ItemAdd(fields, MenuPosition.Parent, "n1", "Automatic", "CategoriesAutomatic", "quantity", "0");
        var automatic = "n1";
        var r = await SaveAsync(content, MenuPosition.Parent, fields);
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        Assert.Contains("between 1 and 30", await r.Content.ReadAsStringAsync());
        Change(fields, $"m:Parent:o:{automatic}:quantity", "2");
        Assert.Equal(HttpStatusCode.Redirect, (await SaveAsync(content, MenuPosition.Parent, fields)).StatusCode);
        using (var db = f.Db())
        {
            var auto = db.MenuItems.Single(o => o.TargetType == MenuTargetType.CategoriesAutomatic && o.Label == "Automatic");
            Assert.Equal(2, auto.Quantity);
        }

        // Invalid address and empty label.
        fields = await OpenAsync(content, MenuPosition.Parent);
        ItemAdd(fields, MenuPosition.Parent, "n1", "Bad", "Url", "url", "javascript:alert(1)");
        ItemAdd(fields, MenuPosition.Parent, "n2", "", "Url", "url", "/products");
        ItemAdd(fields, MenuPosition.Parent, "n3", "Uncategorized", "Category", "category", "");
        r = await SaveAsync(content, MenuPosition.Parent, fields);
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        var html = await r.Content.ReadAsStringAsync();
        Assert.Contains("Not saved: fix 3 items.", html);
        Assert.Contains("The address must be a path inside the site (/products) or a full address starting with https://.", html);
        Assert.Contains("The label cannot be empty.", html);
        Assert.Contains("Choose a category.", html);
    }

    [Fact]
    public async Task An_item_removed_from_the_menu_is_deleted()
    {
        var (f, content, _) = await SetupAsync();
        using var _ = f;
        var fields = await OpenAsync(content, MenuPosition.Parent);
        var codes = All(fields, "m:Parent:s");
        int deletedId = int.Parse(Take(fields, $"m:Parent:o:{codes[4]}:id")!);                  // "Contact"
        Delete(fields, "m:Parent:s");
        var first = fields.FindIndex(a => a.Key.StartsWith("m:Parent:o:", StringComparison.Ordinal));
        fields.InsertRange(first, codes.Take(4).Select(k => new KeyValuePair<string, string>("m:Parent:s", k)));
        Assert.Equal(HttpStatusCode.Redirect, (await SaveAsync(content, MenuPosition.Parent, fields)).StatusCode);
        Assert.Equal(4, All(await OpenAsync(content, MenuPosition.Parent), "m:Parent:s").Count);
        using (var db = f.Db()) Assert.False(db.MenuItems.Any(x => x.Id == deletedId));
    }

    // --- Concurrency, permissions --------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task When_two_people_edit_the_same_position_the_second_save_gets_a_conflict_screen()
    {
        var (f, content, _) = await SetupAsync();
        using var _ = f;
        await Panel.StaffAddAsync(f, "admin@example.com", Panel.Password, AppRoles.Admin);
        var admin = await Panel.LogInAsync(f, "admin@example.com");
        var first = await OpenAsync(content, MenuPosition.Parent);
        var second = await OpenAsync(admin, MenuPosition.Parent);

        ItemAdd(first, MenuPosition.Parent, "n1", "First person item", "Url", "url", "/first");
        Assert.Equal(HttpStatusCode.Redirect, (await SaveAsync(content, MenuPosition.Parent, first)).StatusCode);
        ItemAdd(second, MenuPosition.Parent, "n1", "Second person item", "Url", "url", "/second");
        var r = await SaveAsync(admin, MenuPosition.Parent, second);
        Assert.Equal(HttpStatusCode.Conflict, r.StatusCode);
        var html = await r.Content.ReadAsStringAsync();
        Assert.Contains("Second person item", html);                                            // what was typed stays on the screen
        using var db = f.Db();
        Assert.DoesNotContain(db.MenuItems, x => x.Label == "Second person item");
    }

    [Fact]
    public async Task Blog_target_needs_no_address_warns_when_no_post_is_visible_and_posts_are_not_in_the_page_picker()
    {
        var (f, content, _) = await SetupAsync();
        using var _ = f;
        using (var db = f.Db()) BlogHelper.PostAdd(db, "draft-post", "Draft post title", null, published: false);
        var html = await content.GetStringAsync("/admin/menus");
        Assert.Contains("<option value=\"Blog\"", html);
        Assert.DoesNotContain("Draft post title", html);                                               // blog posts are not in the page picker

        var fields = await OpenAsync(content, MenuPosition.Footer1);
        ItemAdd(fields, MenuPosition.Footer1, "n1", "Blog", "Blog");
        Assert.Equal(HttpStatusCode.Redirect, (await SaveAsync(content, MenuPosition.Footer1, fields)).StatusCode);
        using (var db = f.Db())
        {
            var item = db.MenuItems.AsNoTracking().Single(o => o.TargetType == MenuTargetType.Blog);
            Assert.Equal(("Blog", (int?)null, (string?)null, MenuPosition.Footer1), (item.Label, item.TargetId, item.Url, db.Menus.Single(m => m.Id == item.MenuId).Position));
        }
        Assert.Contains("There is no visible blog post, so this item is not shown on the storefront.", await content.GetStringAsync("/admin/menus"));

        using (var db = f.Db()) BlogHelper.PostAdd(db, "visible-post", "Visible post", DateTime.UtcNow.AddMinutes(-1));
        Assert.DoesNotContain("There is no visible blog post", await content.GetStringAsync("/admin/menus"));

        // Also available at the second level of the main menu.
        var parent = await OpenAsync(content, MenuPosition.Parent);
        ItemAdd(parent, MenuPosition.Parent, "n1", "Blog posts", "Blog", level: 2);
        Assert.Equal(HttpStatusCode.Redirect, (await SaveAsync(content, MenuPosition.Parent, parent)).StatusCode);
    }

    [Fact]
    public async Task Sales_role_cannot_open_menus_a_post_without_a_token_is_rejected_and_an_unknown_position_returns_404()
    {
        var (f, content, _) = await SetupAsync();
        using var _ = f;
        await Panel.StaffAddAsync(f, "order@example.com", Panel.Password, AppRoles.Order);
        var order = await Panel.LogInAsync(f, "order@example.com");
        Assert.Equal(HttpStatusCode.Forbidden, (await order.GetAsync("/admin/menus")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await order.GetAsync("/admin/menus?handler=Product&q=a")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await order.PostAsync("/admin/menus?handler=Save&position=Parent", new FormUrlEncodedContent([]))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await content.PostAsync("/admin/menus?handler=Save&position=Parent", new FormUrlEncodedContent([new("m:Parent:s", "x")]))).StatusCode);
        var fields = await OpenAsync(content, MenuPosition.Parent);
        var r = await Panel.SendAsync(content, "/admin/menus", fields, "/admin/menus?handler=Save&position=99");
        Assert.Equal(HttpStatusCode.NotFound, r.StatusCode);
        var products = await content.GetStringAsync("/admin/menus?handler=Product&q=ostra");
        Assert.StartsWith("[", products);
    }
}
