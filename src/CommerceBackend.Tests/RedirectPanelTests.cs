using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using CommerceBackend.Tests.Infrastructure;
using CommerceBackend.Web.Infrastructure;
using CommerceBackend.Web.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static CommerceBackend.Tests.Infrastructure.EditorForm;

namespace CommerceBackend.Tests;

/// <summary>
/// Redirects and 404 addresses: an old address that shadows a live page, loops, chains and external domains are rejected; a row added from the
/// panel works immediately; CSV with a preview; approved mapping lock; the bot, .php and rate limit rules of the 404 log.
/// </summary>
public class RedirectPanelTests
{
    const string SitePage = "/admin/redirects";
    const string Browser = "Mozilla/5.0 (Macintosh; Intel Mac OS X 10_15_7) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/17.0 Safari/605.1.15";

    static async Task<(CommerceFactory F, HttpClient Admin, HttpClient Content, HttpClient Storefront)> SetupAsync()
    {
        var f = Panel.Factory();
        await Panel.StaffAddAsync(f, "admin@example.com", Panel.Password, AppRoles.Admin);
        await Panel.StaffAddAsync(f, "content@example.com", Panel.Password, AppRoles.Content);
        return (f, await Panel.LogInAsync(f, "admin@example.com"), await Panel.LogInAsync(f, "content@example.com"), f.Client());
    }

    static Task<HttpResponseMessage> AddAsync(HttpClient c, string old, string newValue, int code = 301, string? not = null) =>
        Panel.SendAsync(c, SitePage, [new("New.OldPath", old), new("New.NewPath", newValue), new("New.Code", code.ToString()), new("New.Not", not ?? "")], $"{SitePage}?handler=Add");

    static async Task<string> ErrorAsync(HttpResponseMessage r, HttpStatusCode expected = HttpStatusCode.BadRequest)
    {
        Assert.Equal(expected, r.StatusCode);
        return WebUtility.HtmlDecode(await r.Content.ReadAsStringAsync());
    }

    static Redirect Row(CommerceFactory f, string oldPath)
    {
        using var db = f.Db();
        return db.Redirects.AsNoTracking().Single(x => x.OldPath == oldPath);
    }

    static int Hits(CommerceFactory f)
    {
        using var db = f.Db();
        return db.Redirects.Count();
    }

    static void RowAdd(CommerceFactory f, string old, string newValue, RedirectSource source = RedirectSource.Manual, bool active = true, string oldQuery = "")
    {
        using var db = f.Db();
        db.Redirects.Add(new Redirect { OldPath = old, OldQuery = oldQuery, NewPath = newValue, Code = 301, Source = source, Active = active });
        db.SaveChanges();
    }

    // --- List -------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task List_source_status_and_search_filters_work_and_the_approved_mapping_badge_and_lock_are_shown()
    {
        var (f, admin, content, _) = await SetupAsync();
        using var _ = f;
        RowAdd(f, "/u/ada-01", "/product/aster-executive-bundle", RedirectSource.LiveScan);
        RowAdd(f, "/manual-written", "/products", RedirectSource.Manual);
        RowAdd(f, "/inactive-existing", "/products", RedirectSource.Manual, active: false);
        RowAdd(f, "/old-category", "/products/executive-bundles", RedirectSource.SlugChange);

        var all = await admin.GetStringAsync(SitePage);
        Assert.DoesNotContain("Draft band", all);
        foreach (var path in new[] { "/u/ada-01", "/manual-written", "/inactive-existing", "/old-category" }) Assert.Contains($">{path}</code>", all);
        Assert.Contains("Approved mapping", all);
        var approved = await admin.GetStringAsync(SitePage + "?source=approved");
        Assert.Contains(">/u/ada-01</code>", approved);
        Assert.DoesNotContain(">/manual-written</code>", approved);
        var inactive = await admin.GetStringAsync(SitePage + "?status=inactive");
        Assert.Contains(">/inactive-existing</code>", inactive);
        Assert.DoesNotContain(">/manual-written</code>", inactive);
        var search = await admin.GetStringAsync(SitePage + "?search=ada-0");
        Assert.Contains(">/u/ada-01</code>", search);
        Assert.DoesNotContain(">/manual-written</code>", search);
        Assert.Contains(">/old-category</code>", await admin.GetStringAsync(SitePage + "?source=slug"));

        // Content: an approved mapping row has no edit form ("Locked"); the other rows can be edited.
        var contentHtml = await content.GetStringAsync(SitePage);
        Assert.Contains("Locked", contentHtml);
        var u = Row(f, "/u/ada-01");
        Assert.DoesNotContain($"id=\"edit-{u.Id}\"", contentHtml);
        Assert.Contains($"id=\"edit-{Row(f, "/manual-written").Id}\"", contentHtml);
        Assert.Contains($"id=\"edit-{u.Id}\"", await admin.GetStringAsync(SitePage));
    }

    // --- Add: rules ----------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Added_redirect_is_normalized_works_immediately_and_a_full_address_becomes_a_path()
    {
        var (f, _, content, storefront) = await SetupAsync();
        using var _ = f;
        Assert.Equal(HttpStatusCode.NotFound, (await storefront.GetAsync("/old/path")).StatusCode);
        var r = await AddAsync(content, "/Old/PATH/?utm_source=x&b=2&a=1", "/products/executive-bundles", not: "moved");
        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
        var s = Row(f, "/old/path");
        Assert.Equal(("a=1&b=2", "/products/executive-bundles", 301, RedirectSource.Manual, true, "moved"), (s.OldQuery, s.NewPath, s.Code, s.Source, s.Active, s.Not));

        // Works immediately: only a request with that query is redirected.
        var h = await storefront.GetAsync("/old/path?a=1&b=2");
        Assert.Equal(HttpStatusCode.MovedPermanently, h.StatusCode);
        Assert.Equal("/products/executive-bundles", h.Headers.Location!.OriginalString);
        Assert.Equal(HttpStatusCode.NotFound, (await storefront.GetAsync("/old/path")).StatusCode);
        var panel = await content.GetStringAsync(SitePage);
        Assert.Contains("added and active immediately", panel);
        Assert.Contains(">/old/path?a=1&amp;b=2</code>", panel);

        // Our own domain is converted to a path; the code can be 302.
        var root = f.Services.GetRequiredService<SiteAddress>().Root.GetLeftPart(UriPartial.Authority);
        r = await AddAsync(content, "/other-path", root + "/products/executive-bundles?x=1", 302);
        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
        Assert.Equal(("/products/executive-bundles?x=1", 302), (Row(f, "/other-path").NewPath, Row(f, "/other-path").Code));
        Assert.Equal(HttpStatusCode.Found, (await storefront.GetAsync("/other-path")).StatusCode);
    }

    [Fact]
    public async Task Old_address_that_shadows_a_live_page_is_rejected()
    {
        var (f, _, content, _) = await SetupAsync();
        using var _ = f;
        string category, product;
        using (var db = f.Db())
        {
            category = db.Categories.Include(x => x.Products).First(x => x.Active && x.Products.Count > 0).Slug;
            product = db.Products.First(x => x.Active).Slug;
        }
        var previous = Hits(f);
        foreach (var old in new[] { "/products", "/products/" + category, "/product/" + product, "/about", "/contact/", "/PRODUCTS/", "/cart", "/admin/settings", "/", "/robots.txt" })
        {
            var r = await AddAsync(content, old, "/products/other");
            var html = await ErrorAsync(r);
            Assert.True(html.Contains("shadow", StringComparison.Ordinal) || html.Contains("The home page (/) cannot be redirected", StringComparison.Ordinal), $"{old}: expected a rejection");
        }
        Assert.Equal(previous, Hits(f));

        // An unpublished page is not shadowed: the address of the draft "showroom" can be redirected; once it is published the redirect would shadow the page.
        Assert.Equal(HttpStatusCode.Redirect, (await AddAsync(content, "/showroom", "/products")).StatusCode);
        // The address of a product that does not exist is not shadowed.
        Assert.Equal(HttpStatusCode.Redirect, (await AddAsync(content, "/product/no-such-product", "/products")).StatusCode);
    }

    [Fact]
    public async Task Blog_list_rss_and_published_or_scheduled_posts_cannot_be_shadowed_by_a_redirect()
    {
        var (f, _, content, _) = await SetupAsync();
        using var _ = f;
        using (var db = f.Db())
        {
            BlogHelper.PostAdd(db, "published-post", "Published", DateTime.UtcNow.AddDays(-1));
            BlogHelper.PostAdd(db, "scheduled-post", "Scheduled", DateTime.UtcNow.AddDays(2));
            BlogHelper.PostAdd(db, "draft-post", "Draft", null, published: false);
        }
        var previous = Hits(f);
        foreach (var old in new[] { "/blog", "/blog/rss.xml" })
            Assert.Contains("(an address of the site itself)", await ErrorAsync(await AddAsync(content, old, "/products")));
        foreach (var old in new[] { "/blog/published-post", "/blog/scheduled-post" })
            Assert.Contains("(published blog text)", await ErrorAsync(await AddAsync(content, old, "/products")));
        Assert.Equal(previous, Hits(f));
        // The address of an unpublished post is not shadowed (the redirect is switched off when it is published).
        Assert.Equal(HttpStatusCode.Redirect, (await AddAsync(content, "/blog/draft-post", "/products")).StatusCode);
    }

    [Fact]
    public async Task Loop_chain_external_domain_self_redirect_invalid_code_and_repeated_old_address_are_rejected()
    {
        var (f, _, content, _) = await SetupAsync();
        using var _ = f;
        RowAdd(f, "/a", "/b-target");
        var previous = Hits(f);

        // Chain: the new address is the old address of another redirect.
        var chain = await ErrorAsync(await AddAsync(content, "/x", "/a"));
        Assert.Contains("Chain:", chain);
        Assert.Contains("/b-target", chain);
        // Chain (reverse): other rows redirect to this old address.
        var reverse = await ErrorAsync(await AddAsync(content, "/b-target", "/c"));
        Assert.Contains("Chain: other rows redirect to this old address", reverse);
        // Loop: the target already redirects to this old address.
        RowAdd(f, "/d", "/e");
        Assert.Contains("Loop:", await ErrorAsync(await AddAsync(content, "/e", "/d")));
        // Redirect to itself.
        Assert.Contains("is the old address of this record", await ErrorAsync(await AddAsync(content, "/own", "/own/")));
        // External domain and wrong targets.
        Assert.Contains("must be a site path starting with '/'", await ErrorAsync(await AddAsync(content, "/dis2", "products")));
        Assert.Contains("Cannot redirect to an external domain", await ErrorAsync(await AddAsync(content, "/dis3", "https://other-site.com/x")));
        Assert.Contains("Cannot redirect to an external domain", await ErrorAsync(await AddAsync(content, "/dis4", "//other-site.com/x")));
        Assert.Contains("Cannot redirect to an external domain", await ErrorAsync(await AddAsync(content, "/dis5", "http://www.google.com")));
        Assert.Contains("must be a site path starting with '/'", await ErrorAsync(await AddAsync(content, "/dis6", "javascript:alert(1)")));
        // Empty fields, code, home page.
        Assert.Contains("The old address cannot be empty", await ErrorAsync(await AddAsync(content, "", "/products")));
        Assert.Contains("The new address cannot be empty", await ErrorAsync(await AddAsync(content, "/f", "")));
        Assert.Contains("status code", await ErrorAsync(await AddAsync(content, "/g", "/products", 404)));
        // The same old address a second time.
        var repeat = await ErrorAsync(await AddAsync(content, "/A/", "/products"));
        Assert.Contains("already registered", repeat);
        Assert.Equal(previous + 1, Hits(f));                                                    // we only added the "/d" row
    }

    [Fact]
    public async Task Test_shows_the_status_code_of_the_target_and_writes_nothing()
    {
        var (f, _, content, _) = await SetupAsync();
        using var _ = f;
        RowAdd(f, "/other-old", "/products");
        async Task<string> Test(string old, string newValue) =>
            Regex.Replace(WebUtility.HtmlDecode(await (await Panel.SendAsync(content, SitePage, [new("New.OldPath", old), new("New.NewPath", newValue), new("New.Code", "301")], $"{SitePage}?handler=Test")).Content.ReadAsStringAsync()), "<[^>]+>", "");
        var previous = Hits(f);

        Assert.Contains("status code 200. Opens: published category page.", await Test("/new-old", "/products/executive-bundles"));
        Assert.Contains("status code 200. Opens: an address of the site itself.", await Test("/new-old", "/products"));
        Assert.Contains("status code 404. There is no page at this address", await Test("/new-old", "/nonexistent/page"));
        Assert.Contains("status code 301. The target is also a redirect", await Test("/new-old", "/other-old"));
        var shadow = await Test("/about", "/products");
        Assert.Contains("It would be rejected if saved:", shadow);
        Assert.Contains("shadow", shadow);
        Assert.Contains("Cannot redirect to an external domain", await Test("/new-old", "https://other.com"));
        Assert.Equal(previous, Hits(f));

        // Row test: the target of a registered redirect.
        var s = Row(f, "/other-old");
        var list = await content.GetStringAsync(SitePage);
        var r = await content.PostAsync($"{SitePage}?handler=RowTest&id={s.Id}", new FormUrlEncodedContent([new("__RequestVerificationToken", Panel.Token(list))]));
        Assert.Contains("status code <b>200</b>", await r.Content.ReadAsStringAsync());
    }

    // --- Approved mapping lock, deactivation ------------------------------------------------------------------------------------------

    [Fact]
    public async Task Content_cannot_change_an_approved_mapping_row_admin_changes_it_with_a_justification_deactivation_follows_the_same_rule()
    {
        var (f, admin, content, storefront) = await SetupAsync();
        using var _ = f;
        RowAdd(f, "/u/ada-01", "/products/executive-bundles", RedirectSource.LiveScan);
        var s = Row(f, "/u/ada-01");
        string Version() => Row(f, "/u/ada-01").UpdateDate.Ticks.ToString();
        var edit = $"{SitePage}?handler=Edit&id={s.Id}";
        List<KeyValuePair<string, string>> Fields(string newValue, string? justification = null) =>
            [new("Version", Version()), new("Edit.NewPath", newValue), new("Edit.Code", "301"), new("Edit.Active", "true"), new("Edit.Not", ""), new("Edit.Justification", justification ?? "")];

        // Content: 403, nothing changes (direct POST included).
        Assert.Equal(HttpStatusCode.Forbidden, (await Panel.SendAsync(content, SitePage, Fields("/products/manager-chairs", "I am writing a long justification"), edit)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Panel.SendAsync(content, SitePage, [new("Version", Version())], $"{SitePage}?handler=Status&id={s.Id}&active=false")).StatusCode);
        Assert.Equal("/products/executive-bundles", Row(f, "/u/ada-01").NewPath);
        Assert.True(Row(f, "/u/ada-01").Active);

        // Admin: rejected without a justification.
        var r = await Panel.SendAsync(admin, SitePage, Fields("/products/manager-chairs"), edit);
        Assert.Contains("A justification is required", await ErrorAsync(r));
        r = await Panel.SendAsync(admin, SitePage, Fields("/products/manager-chairs", "short"), edit);
        Assert.Contains("A justification is required", await ErrorAsync(r));
        Assert.Equal("/products/executive-bundles", Row(f, "/u/ada-01").NewPath);

        // Changes with a justification; the justification is written to the note; the source stays approved; it works immediately.
        r = await Panel.SendAsync(admin, SitePage, Fields("/products/manager-chairs", "Series discontinued, moved to the nearest category"), edit);
        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
        var newValue = Row(f, "/u/ada-01");
        Assert.Equal("/products/manager-chairs", newValue.NewPath);
        Assert.Equal(RedirectSource.LiveScan, newValue.Source);
        Assert.Contains("Series discontinued, moved to the nearest category", newValue.Not);
        Assert.Equal("/products/manager-chairs", (await storefront.GetAsync("/u/ada-01")).Headers.Location!.OriginalString);

        // Deactivation: rejected without a justification, allowed with one; an inactive address is not redirected, and redirects again once reactivated.
        r = await Panel.SendAsync(admin, SitePage, [new("Version", Version())], $"{SitePage}?handler=Status&id={s.Id}&active=false");
        Assert.Contains("A justification is required", await ErrorAsync(r));
        r = await Panel.SendAsync(admin, SitePage, [new("Version", Version()), new("Edit.Justification", "Wrong mapping, to be reviewed again")], $"{SitePage}?handler=Status&id={s.Id}&active=false");
        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
        Assert.False(Row(f, "/u/ada-01").Active);
        Assert.Equal(HttpStatusCode.NotFound, (await storefront.GetAsync("/u/ada-01")).StatusCode);
        r = await Panel.SendAsync(admin, SitePage, [new("Version", Version()), new("Edit.Justification", "Found to be correct again, reactivating")], $"{SitePage}?handler=Status&id={s.Id}&active=true");
        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
        Assert.Equal(HttpStatusCode.MovedPermanently, (await storefront.GetAsync("/u/ada-01")).StatusCode);
    }

    [Fact]
    public async Task Manual_row_is_edited_and_deactivated_shadow_and_chain_are_rechecked_on_reactivation_and_a_concurrency_conflict_is_reported()
    {
        var (f, _, content, storefront) = await SetupAsync();
        using var _f = f;
        RowAdd(f, "/mine", "/products/executive-bundles");
        var s = Row(f, "/mine");
        string Version() => Row(f, "/mine").UpdateDate.Ticks.ToString();
        string Plain(int id) => $"{SitePage}?handler=Edit&id={id}";

        // Edit: target and not.
        var r = await Panel.SendAsync(content, SitePage, [new("Version", Version()), new("Edit.NewPath", "/products/manager-chairs"), new("Edit.Code", "302"), new("Edit.Active", "true"), new("Edit.Not", "temporary")], Plain(s.Id));
        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
        var newValue = Row(f, "/mine");
        Assert.Equal(("/products/manager-chairs", 302, "temporary"), (newValue.NewPath, newValue.Code, newValue.Not));
        Assert.Equal(HttpStatusCode.Found, (await storefront.GetAsync("/mine")).StatusCode);

        // Nothing is written if there is no change.
        var same = await Panel.SendAsync(content, SitePage, [new("Version", Version()), new("Edit.NewPath", "/products/manager-chairs"), new("Edit.Code", "302"), new("Edit.Active", "true"), new("Edit.Not", "temporary")], Plain(s.Id));
        Assert.Equal(HttpStatusCode.Redirect, same.StatusCode);
        Assert.Equal(newValue.UpdateDate, Row(f, "/mine").UpdateDate);

        // Deactivated (the row is not deleted); if a page later takes this address it cannot be reactivated.
        var previous = Version();
        r = await Panel.SendAsync(content, SitePage, [new("Version", Version())], $"{SitePage}?handler=Status&id={s.Id}&active=false");
        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
        Assert.False(Row(f, "/mine").Active);
        Assert.Equal(HttpStatusCode.NotFound, (await storefront.GetAsync("/mine")).StatusCode);
        // Concurrency: a second save with the old version conflicts.
        r = await Panel.SendAsync(content, SitePage, [new("Version", previous), new("Edit.NewPath", "/products"), new("Edit.Code", "301"), new("Edit.Active", "true"), new("Edit.Not", "")], Plain(s.Id));
        Assert.Equal(HttpStatusCode.Conflict, r.StatusCode);
        Assert.False(Row(f, "/mine").Active);

        // A live page later took the same address (for example the free page "mine" was published): reactivation is rejected because it would shadow it.
        using (var db = f.Db())
        {
            var page = new CommerceBackend.Web.Data.SitePage { Key = "mine", Type = PageType.Free, Slug = "mine", Title = "Mine" };
            db.Pages.Add(page);
            db.SaveChanges();
            var version = new PageVersion { PageId = page.Id, SectionsJson = "[]", SchemaVersion = 1 };
            db.PageVersions.Add(version);
            db.SaveChanges();
            page.PublishedVersionId = version.Id;
            db.SaveChanges();
        }
        r = await Panel.SendAsync(content, SitePage, [new("Version", Version())], $"{SitePage}?handler=Status&id={s.Id}&active=true");
        Assert.Contains("shadow", await ErrorAsync(r));
        Assert.False(Row(f, "/mine").Active);
    }

    // --- CSV ---------------------------------------------------------------------------------------------------------------------------

    static async Task<HttpResponseMessage> CsvPreviewAsync(HttpClient c, string mod, string csv)
    {
        var page = await c.GetStringAsync($"{SitePage}?tab=csv");
        using var content = new MultipartFormDataContent
        {
            { new StringContent(Panel.Token(page)), "__RequestVerificationToken" },
            { new StringContent(mod), "CsvMode" },
            { new ByteArrayContent(Encoding.UTF8.GetBytes(csv)), "UploadedFile", "list.csv" },
        };
        return await c.PostAsync($"{SitePage}?handler=CsvPreview", content);
    }

    static Task<HttpResponseMessage> CsvApplyAsync(HttpClient c, string mod, string csv) =>
        Panel.SendAsync(c, $"{SitePage}?tab=csv", [new("CsvMode", mod), new("CsvText", csv)], $"{SitePage}?handler=CsvApply");

    const string AddressTitle = "old_path,new_path,code,source\n";

    [Fact]
    public async Task Address_csv_is_previewed_preview_writes_nothing_apply_writes_second_upload_changes_nothing_rejected_rows_are_not_written()
    {
        var (f, _, content, storefront) = await SetupAsync();
        using var _ = f;
        RowAdd(f, "/existing-one", "/products");
        var csv = AddressTitle +
                  "/new-one,/products/executive-bundles,301,\n" +
                  "/new-two,/products/manager-chairs,302,Manual\n" +
                  "/existing-one,/products/executive-bundles,,\n" +                                  // update
                  "/about,/products,,\n" +                                                // shadows a live page: rejected
                  "/dis,https://other.com/x,,\n" +                                            // external domain: rejected by the importer
                  "/chain-a,/chain-b,,\n/chain-b,/products,,\n" +                          // chain within the file: the first is rejected
                  "/approved,/products,,LiveScan\n";                                          // Content cannot upload an approved source
        var previous = Hits(f);

        var r = await CsvPreviewAsync(content, "address", csv);
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        var html = WebUtility.HtmlDecode(await r.Content.ReadAsStringAsync());
        Assert.Contains("8 rows", html);
        Assert.Contains("3 to add", html);                                                // new-one, new-two, chain-b
        Assert.Contains("1 to update", html);
        Assert.Contains("shadow", html);
        Assert.Contains("new_path must be a site path starting with '/'", html);
        Assert.Contains("chain: the new address (/chain-b)", html);
        Assert.Contains("only an Admin can upload or change it", html);
        Assert.Equal(previous, Hits(f));                                                         // the preview writes nothing
        Assert.Equal("/products", Row(f, "/existing-one").NewPath);

        r = await CsvApplyAsync(content, "address", csv);
        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
        Assert.Equal(previous + 3, Hits(f));
        Assert.Equal("/products/executive-bundles", Row(f, "/existing-one").NewPath);
        Assert.Equal(302, Row(f, "/new-two").Code);
        Assert.Equal(HttpStatusCode.MovedPermanently, (await storefront.GetAsync("/new-one")).StatusCode);      // works immediately
        using (var db = f.Db())
            Assert.DoesNotContain(db.Redirects, x => x.OldPath is "/about" or "/dis" or "/chain-a" or "/approved");

        // Second upload: nothing changes.
        var page = WebUtility.HtmlDecode(await (await CsvPreviewAsync(content, "address", csv)).Content.ReadAsStringAsync());
        Assert.Contains("0 to add", page);
        Assert.Contains("0 to update", page);
        Assert.Contains("4 unchanged", page);

        // Wrong header: the file is not read.
        var wrong = await CsvPreviewAsync(content, "address", "a,b,c\n/x,/y,301\n");
        Assert.Contains("The first row must be the header", await ErrorAsync(wrong));
        Assert.Contains("Choose a CSV file", await ErrorAsync(await Panel.SendAsync(content, $"{SitePage}?tab=csv", [new("CsvMode", "address")], $"{SitePage}?handler=CsvPreview")));
    }

    [Fact]
    public async Task Admin_can_upload_an_address_csv_with_an_approved_source_content_cannot_upload_a_mapping_csv()
    {
        var (f, admin, content, _) = await SetupAsync();
        using var _ = f;
        var csv = AddressTitle + "/u/old-product,/products/executive-bundles,301,LiveScan\n";
        Assert.Equal(HttpStatusCode.Redirect, (await CsvApplyAsync(admin, "address", csv)).StatusCode);
        Assert.Equal(RedirectSource.LiveScan, Row(f, "/u/old-product").Source);

        // Content cannot upload a row that changes an approved row either.
        var change = AddressTitle + "/u/old-product,/products/manager-chairs,301,Manual\n";
        var r = await CsvApplyAsync(content, "address", change);
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        Assert.Equal("/products/executive-bundles", Row(f, "/u/old-product").NewPath);

        // The mapping CSV (old console format) was removed: the panel reads only the address CSV and nothing is written.
        const string mapping = "old_path,klass,target_code,target_category,status,confirmation\n/u/x,C,,executive-bundles,AUTOMATIC CONFIRMATION,YES 2026-10-16 admin\n";
        Assert.Equal(HttpStatusCode.BadRequest, (await CsvApplyAsync(admin, "mapping", mapping)).StatusCode);
        Assert.Equal(1, Hits(f));
    }

    // --- Unmatched addresses -------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("GET", "/u/ada-01", Browser, true)]
    [InlineData("HEAD", "/old-page.html", Browser, true)]
    [InlineData("GET", "/Old/Path/", Browser, true)]
    [InlineData("POST", "/u/ada-01", Browser, false)]
    [InlineData("GET", "/u/ada-01", null, false)]
    [InlineData("GET", "/u/ada-01", "", false)]
    [InlineData("GET", "/u/ada-01", "curl/8.4.0", false)]
    [InlineData("GET", "/u/ada-01", "Mozilla/5.0 (compatible; Googlebot/2.1; +http://www.google.com/bot.html)", false)]
    [InlineData("GET", "/u/ada-01", "Mozilla/5.0 (compatible; AhrefsBot/7.0)", false)]
    [InlineData("GET", "/u/ada-01", "Mozilla/5.0 Lighthouse", false)]
    [InlineData("GET", "/wp-login.php", Browser, false)]
    [InlineData("GET", "/wp-admin/admin-ajax.php", Browser, false)]
    [InlineData("GET", "/blog/wp-includes/x", Browser, false)]
    [InlineData("GET", "/xmlrpc.php", Browser, false)]
    [InlineData("GET", "/index.php", Browser, false)]
    [InlineData("GET", "/.env", Browser, false)]
    [InlineData("GET", "/.git/config", Browser, false)]
    [InlineData("GET", "/backup.sql", Browser, false)]
    [InlineData("GET", "/site.zip", Browser, false)]
    [InlineData("GET", "/img/none.png", Browser, false)]
    [InlineData("GET", "/image.jpg", Browser, false)]
    [InlineData("GET", "/x.js", Browser, false)]
    [InlineData("GET", "/admin/nonexistent", Browser, false)]
    [InlineData("GET", "/media/aa/none.webp", Browser, false)]
    [InlineData("GET", "/phpmyadmin/index", Browser, false)]
    [InlineData("GET", "/", Browser, false)]
    [InlineData("GET", "/%00x", Browser, false)]
    public void Counting_rule_does_not_count_bots_php_wp_env_file_extensions_panel_paths_or_post_requests(string method, string path, string? ua, bool expected) =>
        Assert.Equal(expected, NotFoundAddressRecord.IsCounted(method, path, ua));

    [Fact]
    public void Very_long_path_is_not_counted()
    {
        Assert.False(NotFoundAddressRecord.IsCounted("GET", "/" + new string('a', 450), Browser));
        Assert.True(NotFoundAddressRecord.IsCounted("GET", "/" + new string('a', 100), Browser));
    }

    static NotFoundAddressRecord Record(CommerceFactory f) => f.Services.GetRequiredService<NotFoundAddressRecord>();

    static List<NotFoundAddress> Addresses(CommerceFactory f)
    {
        using var db = f.Db();
        return db.NotFoundAddresses.AsNoTracking().OrderBy(x => x.Path).ToList();
    }

    [Fact]
    public async Task A_404_address_on_the_storefront_is_queued_the_database_fills_in_the_background_bots_and_php_requests_are_not_counted()
    {
        var (f, _, _, _) = await SetupAsync();
        using var _ = f;
        // Requests like a real browser: 404 goes to the queue (not to the database); the table is empty until it is flushed.
        var c = f.Client();
        foreach (var (path, ua, referer) in new[]
                 {
                     ("/u/ada-01", Browser, "https://www.google.com/search?q=ada&hidden=1"),
                     ("/u/ada-01", Browser, "https://other-site.com/page?x=1"),
                     ("/U/Ada-01/", Browser, (string?)null),
                     ("/old-page", Browser, (string?)null),
                     ("/wp-login.php", Browser, (string?)null),
                     ("/xmlrpc.php", Browser, (string?)null),
                     ("/.env", Browser, (string?)null),
                     ("/found-by-a-bot", "Mozilla/5.0 (compatible; Googlebot/2.1)", (string?)null),
                     ("/curl-address", "curl/8.0", (string?)null),
                 })
        {
            var request = new HttpRequestMessage(HttpMethod.Get, path);
            request.Headers.TryAddWithoutValidation("User-Agent", ua);
            if (referer is not null) request.Headers.Referrer = new Uri(referer);
            Assert.Equal(HttpStatusCode.NotFound, (await c.SendAsync(request)).StatusCode);
        }
        Assert.Empty(Addresses(f));                                                           // writing happens in the background: the request path did not touch the database
        Assert.True(await Record(f).EmptyAsync() >= 2);

        var rows = Addresses(f);
        Assert.Equal(["/old-page", "/u/ada-01"], rows.Select(x => x.Path));
        var ada = rows.Single(x => x.Path == "/u/ada-01");
        Assert.Equal(3, ada.Number);                                                           // counted per write ("/U/Ada-01/" normalizes to the same address)
        Assert.Equal("other-site.com/page", ada.LastSource);                                // only the domain name and path from the Referer; the query was dropped
        Assert.False(ada.Ignore);
        Assert.True(ada.LastSeen >= ada.FirstSeen);

        // A second flush increases the counter.
        var repeat = new HttpRequestMessage(HttpMethod.Get, "/u/ada-01");
        repeat.Headers.TryAddWithoutValidation("User-Agent", Browser);
        await c.SendAsync(repeat);
        await Record(f).EmptyAsync();
        Assert.Equal(4, Addresses(f).Single(x => x.Path == "/u/ada-01").Number);
        Assert.Equal(0, await Record(f).EmptyAsync());                                       // queue is empty
    }

    [Fact]
    public void Per_ip_minute_limit_queue_limit_and_write_failure_do_not_affect_the_site()
    {
        using var f = Panel.Factory();
        var record = Record(f);
        // Same IP: the first 20 are counted, the rest are dropped.
        var counted = Enumerable.Range(0, 60).Count(i => record.Allow("GET", $"/ip-limit-{i}", Browser, null, "203.0.113.7"));
        Assert.Equal(NotFoundAddressRecord.PerIpPerMinute, counted);
        // Another IP gets its own share.
        Assert.True(record.Allow("GET", "/other-ip", Browser, null, "203.0.113.8"));
        // Many different IPs: when the queue limit is exceeded the request path is not blocked and the excess is dropped.
        var accept = Enumerable.Range(0, NotFoundAddressRecord.QueueLimit + 500).Count(i => record.Allow("GET", $"/scattered-{i}", Browser, null, $"198.51.{i / 250}.{i % 250}"));
        var queued = counted + 1;
        Assert.Equal(NotFoundAddressRecord.QueueLimit - queued, accept);                  // a request with no room left returns false and is not blocked
    }

    [Fact]
    public async Task List_shows_the_most_frequent_404s_of_the_last_30_days_redirect_fills_the_form_ignore_and_undo_work_and_a_redirected_address_is_marked()
    {
        var (f, _, content, storefront) = await SetupAsync();
        using var _ = f;
        var now = DateTime.UtcNow;
        using (var db = f.Db())
        {
            db.NotFoundAddresses.AddRange(
                new NotFoundAddress { Path = "/many-requested", Number = 50, FirstSeen = now.AddDays(-10), LastSeen = now.AddHours(-1), LastSource = "www.google.com/search" },
                new NotFoundAddress { Path = "/least-requested", Number = 3, FirstSeen = now.AddDays(-2), LastSeen = now.AddDays(-1) },
                new NotFoundAddress { Path = "/many-old", Number = 999, FirstSeen = now.AddDays(-80), LastSeen = now.AddDays(-45) },   // older than 30 days
                new NotFoundAddress { Path = "/ignored", Number = 70, FirstSeen = now.AddDays(-3), LastSeen = now.AddDays(-1), Ignore = true });
            db.SaveChanges();
        }
        var html = await content.GetStringAsync($"{SitePage}?tab=404");
        Assert.True(html.IndexOf("/many-requested", StringComparison.Ordinal) < html.IndexOf("/least-requested", StringComparison.Ordinal), "the most requested comes first");
        Assert.Contains("www.google.com/search", html);
        Assert.DoesNotContain("/many-old", html);
        Assert.DoesNotContain(">/ignored<", html);
        Assert.Contains("href=\"/admin/redirects?old=%2Fmany-requested#new-redirect\"", html);          // the "Redirect" button

        // The redirect form comes filled with the old address; once added, the list shows "Has redirect".
        var form = await content.GetStringAsync($"{SitePage}?old=%2Fmany-requested");
        Assert.Equal("/many-requested", Take(Fields(form, "new-redirect-form"), "New.OldPath"));
        Assert.Equal(HttpStatusCode.Redirect, (await AddAsync(content, "/many-requested", "/products/executive-bundles")).StatusCode);
        var after = await content.GetStringAsync($"{SitePage}?tab=404");
        Assert.Contains("Has redirect", after);
        Assert.DoesNotContain("old=%2Fmany-requested", after);                                  // no button for an address that already has a redirect
        Assert.Equal(HttpStatusCode.MovedPermanently, (await storefront.GetAsync("/many-requested")).StatusCode);

        // Ignore and undo (the row is not deleted).
        int id;
        using (var db = f.Db()) id = db.NotFoundAddresses.Single(x => x.Path == "/least-requested").Id;
        var token = Panel.Token(await content.GetStringAsync($"{SitePage}?tab=404"));
        var r = await content.PostAsync($"{SitePage}?handler=Ignore&addressId={id}&ignore=true", new FormUrlEncodedContent([new("__RequestVerificationToken", token)]));
        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
        Assert.DoesNotContain(">/least-requested<", await content.GetStringAsync($"{SitePage}?tab=404"));
        Assert.Contains(">/least-requested<", await content.GetStringAsync($"{SitePage}?tab=404&source=ignored"));
        await content.PostAsync($"{SitePage}?handler=Ignore&addressId={id}&ignore=false", new FormUrlEncodedContent([new("__RequestVerificationToken", token)]));
        Assert.Contains(">/least-requested<", await content.GetStringAsync($"{SitePage}?tab=404"));
        using (var db = f.Db()) Assert.True(db.NotFoundAddresses.Any(x => x.Path == "/least-requested"));
    }

    [Fact]
    public async Task Old_rows_are_cleaned_up_and_the_counter_of_an_existing_address_increases()
    {
        var (f, _, _, _) = await SetupAsync();
        using var _ = f;
        var now = DateTime.UtcNow;
        using (var db = f.Db())
        {
            db.NotFoundAddresses.Add(new NotFoundAddress { Path = "/30-day-old", Number = 5, FirstSeen = now.AddDays(-60), LastSeen = now.AddDays(-31) });
            db.NotFoundAddresses.Add(new NotFoundAddress { Path = "/30-day-new", Number = 5, FirstSeen = now.AddDays(-60), LastSeen = now.AddDays(-29) });
            db.NotFoundAddresses.Add(new NotFoundAddress { Path = "/existing-404", Number = 5, FirstSeen = now.AddDays(-2), LastSeen = now.AddDays(-1) });
            db.SaveChanges();
        }
        var record = Record(f);
        record.Allow("GET", "/existing-404", Browser, null, "203.0.113.50");
        record.Allow("GET", "/new-404", Browser, "https://example.com/a?b=1", "203.0.113.50");
        Assert.Equal(2, await record.EmptyAsync());
        var list = Addresses(f);
        Assert.DoesNotContain(list, x => x.Path == "/30-day-old");                       // the row older than 30 days was cleaned up
        Assert.Contains(list, x => x.Path == "/30-day-new");                             // the row newer than 30 days stayed
        Assert.Equal(6, list.Single(x => x.Path == "/existing-404").Number);
        Assert.Equal("example.com/a", list.Single(x => x.Path == "/new-404").LastSource);
    }

    [Fact]
    public async Task When_the_table_is_full_the_oldest_addresses_seen_only_once_make_room_and_those_seen_several_times_are_kept()
    {
        var (f, _, _, _) = await SetupAsync();
        using var _ = f;
        var now = DateTime.UtcNow;
        using (var db = f.Db())
        {
            db.NotFoundAddresses.Add(new NotFoundAddress { Path = "/real-broken-link", Number = 12, FirstSeen = now.AddDays(-25), LastSeen = now.AddDays(-20) });   // the oldest but requested many times
            db.NotFoundAddresses.Add(new NotFoundAddress { Path = "/single-onetime-old", Number = 1, FirstSeen = now.AddDays(-10), LastSeen = now.AddDays(-10) });
            db.NotFoundAddresses.AddRange(Enumerable.Range(0, NotFoundAddressRecord.MaxRows - 2)
                .Select(i => new NotFoundAddress { Path = $"/trash-{i}", Number = 1, FirstSeen = now.AddHours(-6), LastSeen = now.AddMinutes(-5) }));
            db.SaveChanges();
        }
        Assert.Equal(NotFoundAddressRecord.MaxRows, Addresses(f).Count);

        var record = Record(f);
        Assert.True(record.Allow("GET", "/new-real-404", Browser, "https://www.google.com/x", "203.0.113.60"));
        await record.EmptyAsync();

        var list = Addresses(f);
        Assert.Equal(NotFoundAddressRecord.MaxRows, list.Count);                         // the ceiling was not exceeded
        Assert.Contains(list, x => x.Path == "/new-real-404");                            // the new address is saved even though the table is full
        Assert.DoesNotContain(list, x => x.Path == "/single-onetime-old");                    // the oldest address seen once made room
        Assert.Contains(list, x => x.Path == "/real-broken-link");                      // the address seen several times was kept
    }

    [Fact]
    public void Redirects_page_CSV_header_hints_do_not_overflow_horizontally_on_a_phone_the_rule_is_in_the_stylesheet()
    {
        // Measured in the browser at 390 px (the CSV tab overflowed to 433 px); the unbreakable header row (old_path,new_path,code,...) must be breakable.
        var css = File.ReadAllText(Path.Combine(RepoRoot.Root(), "src", "CommerceBackend.Web", "wwwroot", "css", "panel-redirect.css"));
        Assert.Matches(@"\.p-hint code\{[^}]*overflow-wrap:anywhere", css);
    }

    // --- Permission ---------------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Sales_role_cannot_open_it_post_without_token_is_rejected_every_operation_is_for_content_and_admin_only()
    {
        var (f, _, content, _) = await SetupAsync();
        using var _ = f;
        await Panel.StaffAddAsync(f, "order@example.com", Panel.Password, AppRoles.Order);
        var order = await Panel.LogInAsync(f, "order@example.com");
        foreach (var path in new[] { SitePage, SitePage + "?tab=404", SitePage + "?tab=csv" })
            Assert.Equal(HttpStatusCode.Forbidden, (await order.GetAsync(path)).StatusCode);
        foreach (var operatorValue in new[] { "Add", "Test", "Ignore", "CsvPreview", "CsvApply", "Edit&id=1", "Status&id=1&active=false", "RowTest&id=1" })
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await order.PostAsync($"{SitePage}?handler={operatorValue}", new FormUrlEncodedContent([]))).StatusCode);
            Assert.Equal(HttpStatusCode.Redirect, (await Panel.Client(f).PostAsync($"{SitePage}?handler={operatorValue}", new FormUrlEncodedContent([]))).StatusCode);    // anonymous: to login
        }
        foreach (var operatorValue in new[] { "Add", "Test", "CsvApply" })
            Assert.Equal(HttpStatusCode.BadRequest, (await content.PostAsync($"{SitePage}?handler={operatorValue}", new FormUrlEncodedContent([new("New.OldPath", "/a"), new("New.NewPath", "/b")]))).StatusCode);   // tokenless
        Assert.Equal(0, Hits(f));
    }
}
