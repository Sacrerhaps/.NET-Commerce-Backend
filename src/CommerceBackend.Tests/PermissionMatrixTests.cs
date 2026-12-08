using System.Globalization;
using System.Net;
using CommerceBackend.Tests.Infrastructure;
using CommerceBackend.Web.Infrastructure;
using CommerceBackend.Web.Data;

namespace CommerceBackend.Tests;

/// <summary>Every role signs in once; the matrix tests share these sessions (they do not change data).</summary>
public sealed class PanelSessions : IAsyncLifetime
{
    public CommerceFactory F { get; } = Panel.Factory();
    public Dictionary<string, HttpClient> Client { get; } = [];
    /// <summary>A product from the seed (for the tab pages).</summary>
    public int ProductId { get; private set; }
    /// <summary>Id of the home page (for the page editor and preview).</summary>
    public int PageId { get; private set; }
    /// <summary>A draft blog post (for the post editor and preview).</summary>
    public int BlogId { get; private set; }

    public async Task InitializeAsync()
    {
        Client["anonymous"] = Panel.Client(F);
        foreach (var (name, roles) in new (string, string[])[]
                 {
                     ("admin", [AppRoles.Admin]), ("content", [AppRoles.Content]), ("order", [AppRoles.Order]),
                     ("roleless", []), ("content-order", [AppRoles.Content, AppRoles.Order]),
                 })
        {
            await Panel.StaffAddAsync(F, name + "@example.com", Panel.Password, roles);
            Client[name] = await Panel.LogInAsync(F, name + "@example.com");
        }

        using var db = F.Db();
        ProductId = db.Products.OrderBy(x => x.Id).First().Id;
        PageId = db.Pages.Single(x => x.Key == "home").Id;
        using (OperationPerformer.System("matrix"))
            BlogId = BlogHelper.PostAdd(db, "matrix-text", "Matrix text", null, published: false);
    }

    public string Path(string template) => template
        .Replace("{product}", ProductId.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)
        .Replace("{page}", PageId.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)
        .Replace("{blog}", BlogId.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal);

    public Task DisposeAsync()
    {
        F.Dispose();
        return Task.CompletedTask;
    }
}

/// <summary>
/// Role × page matrix: the expected values are written by hand here and not derived from PanelPermission, so a change in the
/// matrix forces a deliberate change of this table too. Every page in PanelPermission must also have a row in the table.
/// </summary>
public class PermissionMatrixTests(PanelSessions o) : IClassFixture<PanelSessions>
{
    //                                                 anonymous admin content order roleless content-order
    static readonly (string Path, int[] Expected)[] Table =
    [
        ("/admin",                                   [302, 200, 200, 200, 200, 200]),
        ("/admin/products",                           [302, 200, 200, 403, 403, 200]),
        ("/admin/products/new",                      [302, 200, 200, 403, 403, 200]),
        ("/admin/products/{product}",                    [302, 302, 302, 403, 403, 302]), // redirects to the Basic tab
        ("/admin/products/{product}/basic",              [302, 200, 200, 403, 403, 200]),
        ("/admin/products/{product}/variants",         [302, 200, 200, 403, 403, 200]),
        ("/admin/products/{product}/images",          [302, 200, 200, 403, 403, 200]),
        ("/admin/products/{product}/colors",            [302, 200, 200, 403, 403, 200]),
        ("/admin/products/{product}/bundle",              [302, 200, 200, 403, 403, 200]),
        ("/admin/products/{product}/seo",                [302, 200, 200, 403, 403, 200]),
        ("/admin/products/csv",                       [302, 200, 200, 403, 403, 200]),
        ("/admin/categories",                       [302, 200, 200, 403, 403, 200]),
        ("/admin/swatch",                           [302, 200, 200, 403, 403, 200]),
        ("/admin/media",                             [302, 200, 200, 403, 403, 200]),
        ("/admin/bulk",                             [302, 200, 200, 403, 403, 200]),
        ("/admin/settings",                           [302, 200, 200, 403, 403, 200]),
        ("/admin/pages",                          [302, 200, 200, 403, 403, 200]),
        ("/admin/page/{page}",                     [302, 200, 200, 403, 403, 200]),
        ("/admin/preview/page/{page}",            [302, 200, 200, 403, 403, 200]),
        ("/admin/blog",                              [302, 200, 200, 403, 403, 200]),
        ("/admin/page/{blog}",                      [302, 200, 200, 403, 403, 200]), // in the page editor for a blog post
        ("/admin/preview/page/{blog}",             [302, 200, 200, 403, 403, 200]),
        ("/admin/menus",                           [302, 200, 200, 403, 403, 200]),
        ("/admin/legal",                            [302, 200, 403, 403, 403, 403]),
        ("/admin/redirects",                    [302, 200, 200, 403, 403, 200]),
        ("/admin/requests",                          [302, 200, 403, 200, 403, 200]),
        ("/admin/users",                      [302, 200, 403, 403, 403, 403]),
        ("/admin/login",                             [200, 302, 302, 302, 302, 302]), // with a session it goes back to the panel
        // Removed pages: price lists are not uploaded from the panel; the old product draft is split into tabs.
        ("/admin/transfer",                             [404, 404, 404, 404, 404, 404]),
        ("/admin/product?slug=ostra-executive-bundle",      [404, 404, 404, 404, 404, 404]),
    ];

    /// <summary>The table row of every page in PanelPermission.</summary>
    internal static readonly Dictionary<string, string> PagePath = new()
    {
        ["/Admin/Index"] = "/admin",
        ["/Admin/Products/Index"] = "/admin/products",
        ["/Admin/Products/New"] = "/admin/products/new",
        ["/Admin/Products/Edit"] = "/admin/products/{product}",
        ["/Admin/Products/Basic"] = "/admin/products/{product}/basic",
        ["/Admin/Products/Variants"] = "/admin/products/{product}/variants",
        ["/Admin/Products/Images"] = "/admin/products/{product}/images",
        ["/Admin/Products/Colors"] = "/admin/products/{product}/colors",
        ["/Admin/Products/Bundle"] = "/admin/products/{product}/bundle",
        ["/Admin/Products/Seo"] = "/admin/products/{product}/seo",
        ["/Admin/Products/Csv"] = "/admin/products/csv",
        ["/Admin/Categories"] = "/admin/categories",
        ["/Admin/Swatch"] = "/admin/swatch",
        ["/Admin/Media"] = "/admin/media",
        ["/Admin/Bulk"] = "/admin/bulk",
        ["/Admin/Settings"] = "/admin/settings",
        ["/Admin/Pages"] = "/admin/pages",
        ["/Admin/Page"] = "/admin/page/{page}",
        ["/Admin/Preview/Page"] = "/admin/preview/page/{page}",
        ["/Admin/Blog"] = "/admin/blog",
        ["/Admin/Menus"] = "/admin/menus",
        ["/Admin/Legal"] = "/admin/legal",
        ["/Admin/Redirects"] = "/admin/redirects",
        ["/Admin/Requests"] = "/admin/requests",
        ["/Admin/Users"] = "/admin/users",
    };

    static readonly string[] Whom = ["anonymous", "admin", "content", "order", "roleless", "content-order"];

    public static TheoryData<string, string, int> Matrix()
    {
        var d = new TheoryData<string, string, int>();
        foreach (var (path, expected) in Table)
            for (var i = 0; i < Whom.Length; i++)
                d.Add(Whom[i], path, expected[i]);
        return d;
    }

    [Theory]
    [MemberData(nameof(Matrix))]
    public async Task Role_page_matrix(string kim, string path, int expected)
    {
        var r = await o.Client[kim].GetAsync(o.Path(path));
        Assert.Equal(expected, (int)r.StatusCode);
        var html = await r.Content.ReadAsStringAsync();
        switch (expected)
        {
            case 302 when kim == "anonymous":
                Assert.StartsWith("/admin/login?returnUrl=", Panel.Path(r));
                break;
            case 302 when path.StartsWith("/admin/products/{product}", StringComparison.Ordinal):
                Assert.Equal(o.Path("/admin/products/{product}/basic"), Panel.Path(r));
                break;
            case 403:
                Assert.Contains("Admin", html); // still in the panel layout
                break;
        }
    }

    [Fact]
    public void The_matrix_covers_every_panel_page()
    {
        Assert.Equal(PanelPermission.Pages.Keys.Order(StringComparer.Ordinal), PagePath.Keys.Order(StringComparer.Ordinal));
        foreach (var path in PagePath.Values) Assert.Contains(Table, x => x.Path == path);
        Assert.DoesNotContain("/Admin/Transfer", PanelPermission.Pages.Keys);
    }

    [Theory]
    [InlineData("content",
        new[] { "/admin/products", "/admin/categories", "/admin/swatch", "/admin/media", "/admin/bulk", "/admin/products/csv",
                "/admin/pages", "/admin/blog", "/admin/menus", "/admin/redirects", "/admin/settings" },
        new[] { "/admin/requests", "/admin/users", "/admin/transfer", "/admin/legal" })]
    [InlineData("order", new[] { "/admin/requests" },
        new[] { "/admin/products", "/admin/categories", "/admin/users", "/admin/blog" })]
    [InlineData("roleless", new string[0],
        new[] { "/admin/requests", "/admin/products", "/admin/media", "/admin/users" })]
    [InlineData("admin",
        new[] { "/admin/requests", "/admin/products", "/admin/categories", "/admin/swatch", "/admin/media", "/admin/bulk", "/admin/products/csv", "/admin/users",
                "/admin/pages", "/admin/blog", "/admin/menus", "/admin/legal", "/admin/redirects", "/admin/settings" },
        new[] { "/admin/transfer" })]
    public async Task The_menu_shows_only_pages_that_can_be_opened(string kim, string[] visible, string[] hidden)
    {
        var html = await o.Client[kim].GetStringAsync("/admin");
        var menu = html[html.IndexOf("<nav class=\"p-nav\">", StringComparison.Ordinal)..html.IndexOf("</nav>", StringComparison.Ordinal)];
        foreach (var y in visible) Assert.Contains($"href=\"{y}\"", menu);
        foreach (var y in hidden) Assert.DoesNotContain($"href=\"{y}\"", menu);
    }

    [Theory]
    [InlineData("/admin")]
    public async Task Pages_with_real_data_show_no_draft_banner(string path)
    {
        Assert.DoesNotContain("class=\"p-draft\"", await o.Client["admin"].GetStringAsync(path));
    }

    /// <summary>
    /// The catalog screens are finished: none of them shows a draft or sample data banner.
    /// </summary>
    [Theory]
    [InlineData("/admin/products")]
    [InlineData("/admin/products/new")]
    [InlineData("/admin/products/csv")]
    [InlineData("/admin/categories")]
    [InlineData("/admin/swatch")]
    [InlineData("/admin/media")]
    [InlineData("/admin/bulk")]
    [InlineData("/admin/products/{product}/basic")]
    [InlineData("/admin/products/{product}/variants")]
    [InlineData("/admin/products/{product}/images")]
    [InlineData("/admin/products/{product}/colors")]
    [InlineData("/admin/products/{product}/bundle")]
    [InlineData("/admin/products/{product}/seo")]
    public async Task Catalog_screens_show_no_draft_banner(string path)
    {
        var html = await o.Client["content"].GetStringAsync(o.Path(path));
        Assert.DoesNotContain("class=\"p-draft\"", html);
    }

    /// <summary>
    /// The site content screens are finished (Settings, Pages: list, editor, preview; Menus; Legal texts;
    /// Redirects): none of them shows a draft banner. Legal texts are open to Admin only.
    /// </summary>
    [Theory]
    [InlineData("/admin/settings")]
    [InlineData("/admin/pages")]
    [InlineData("/admin/page/{page}")]
    [InlineData("/admin/preview/page/{page}")]
    [InlineData("/admin/blog")]
    [InlineData("/admin/page/{blog}")]
    [InlineData("/admin/menus")]
    [InlineData("/admin/redirects")]
    [InlineData("/admin/legal")]
    public async Task Site_content_screens_show_no_draft_banner(string path)
    {
        var html = await o.Client["admin"].GetStringAsync(o.Path(path));
        Assert.DoesNotContain("class=\"p-draft\"", html);
    }

    [Fact]
    public async Task The_users_page_is_not_a_draft()
    {
        Assert.DoesNotContain("class=\"p-draft\"", await o.Client["admin"].GetStringAsync("/admin/users"));
    }

    [Fact]
    public async Task The_tabs_of_a_nonexistent_product_return_404()
    {
        Assert.Equal(HttpStatusCode.NotFound, (await o.Client["content"].GetAsync("/admin/products/999999/basic")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await o.Client["content"].GetAsync("/admin/products/999999")).StatusCode);
    }

    [Fact]
    public async Task The_product_tab_bar_shows_six_tabs_and_the_selected_one()
    {
        var html = await o.Client["content"].GetStringAsync(o.Path("/admin/products/{product}/images"));
        foreach (var s in new[] { "basic", "variants", "images", "colors", "bundle", "seo" })
            Assert.Contains($"href=\"{o.Path("/admin/products/{product}/" + s)}\"", html);
        Assert.Matches("class=\"p-tab is-on\" href=\"[^\"]+/images\" aria-current=\"page\"", html);
    }
}
