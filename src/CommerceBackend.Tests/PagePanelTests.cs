using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using CommerceBackend.Tests.Infrastructure;
using CommerceBackend.Web.Infrastructure.Content;
using CommerceBackend.Web.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PageEntity = CommerceBackend.Web.Data.SitePage;
using static CommerceBackend.Tests.Infrastructure.EditorForm;

namespace CommerceBackend.Tests;

/// <summary>
/// Pages and the section editor: draft, preview, publication, restoring a version, hide/copy/sort, preserving fields that are not in the
/// schema, validation, HTML cleaning, shared sections, new pages and address rules, fixed pages, conflicts, permissions.
/// </summary>
public class PagePanelTests
{
    /// <summary>The first line of the first home cover slide in the seed file (the starting title of the home page).</summary>
    static readonly string OldTitle = JsonNode.Parse(ContentSeed.Text())!["pages"]!.AsArray()
        .Single(x => x!["key"]!.GetValue<string>() == "home")!["sections"]![0]!["fields"]!["slides"]![0]!["row1"]!.GetValue<string>();

    static async Task<(CommerceFactory F, HttpClient Admin, HttpClient Content, HttpClient Storefront)> SetupAsync()
    {
        var f = Panel.Factory();
        await Panel.StaffAddAsync(f, "admin@example.com", Panel.Password, AppRoles.Admin);
        await Panel.StaffAddAsync(f, "content@example.com", Panel.Password, AppRoles.Content);
        return (f, await Panel.LogInAsync(f, "admin@example.com"), await Panel.LogInAsync(f, "content@example.com"), f.Client());
    }

    static int PageId(CommerceFactory f, string key)
    {
        using var db = f.Db();
        return db.Pages.AsNoTracking().Single(x => x.Key == key).Id;
    }

    static PageEntity SitePage(CommerceFactory f, string key)
    {
        using var db = f.Db();
        return db.Pages.AsNoTracking().Single(x => x.Key == key);
    }

    static JsonArray Json(CommerceFactory f, int versionId)
    {
        using var db = f.Db();
        return SectionSchema.Parse(db.PageVersions.AsNoTracking().Single(x => x.Id == versionId).SectionsJson);
    }

    /// <summary>Title of the first slide of the first section of the published version (checked in the database, not on the storefront).</summary>
    static string PublishedCoverTitle(CommerceFactory f, string key) =>
        Json(f, SitePage(f, key).PublishedVersionId!.Value)[0]!["fields"]!["slides"]![0]!["row1"]!.GetValue<string>();

    /// <summary>JSON text without escaping non-ASCII letters to \u sequences (to search the content).</summary>
    static string JsonText(JsonNode n) => n.ToJsonString(new System.Text.Json.JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });

    /// <summary>Visible content: the storefront read model (a page is returned when it is published and active).</summary>
    static StorefrontContent Content(CommerceFactory f) => f.Services.GetRequiredService<StorefrontContent>();

    static int VersionCount(CommerceFactory f, int pageId)
    {
        using var db = f.Db();
        return db.PageVersions.Count(x => x.PageId == pageId);
    }

    static async Task<List<KeyValuePair<string, string>>> OpenAsync(HttpClient c, int pageId) =>
        Fields(await c.GetStringAsync(Address(pageId)));

    // --- Initial state --------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Editor_lists_the_sections_of_the_home_page_and_shows_the_form_templates_and_versions()
    {
        var (f, _, content, _) = await SetupAsync();
        using var _ = f;
        var id = PageId(f, "home");
        var html = await content.GetStringAsync(Address(id));
        var fields = Fields(html);

        Assert.Equal(["cover", "collections", "storefront", "references"], All(fields, "Order"));
        Assert.Equal("cover_slide", Take(fields, "b:cover:type"));
        Assert.Equal("6,2", Take(fields, "b:cover:a:transitionDuration"));
        Assert.Equal(["r0", "r1", "r2"], All(fields, "b:cover:r:slides"));
        Assert.Equal(OldTitle, Take(fields, "b:cover:a:slides:r0:row1"));
        Assert.Equal("left", Take(fields, "b:cover:a:slides:r0:placement"));
        Assert.Equal("reference-banner", Take(fields, "b:references:a:page"));
        Assert.Equal("1", Take(fields, "b:cover:l:slides"));
        Assert.NotEqual(0, int.Parse(Take(fields, "BasicVersionId")!));

        // Section templates on the page (not part of the form): one for each type.
        foreach (var type in new[] { "cover_slide", "text", "image_text", "gallery", "features", "faq", "cta", "contact_box", "form", "gap" })
            Assert.Contains($"data-section-template=\"{type}\"", html);
        Assert.DoesNotContain(fields, a => a.Key.Contains("__ID__", StringComparison.Ordinal) || a.Key.Contains("__K__", StringComparison.Ordinal));
        Assert.Contains("Versions", html);
        Assert.Contains("First setup", html);
        Assert.Matches(@"/js/panel-page[.?]", html);
    }

    // --- Draft, preview, publication, restoring a version ---------------------------------------------------------------------------------

    [Fact]
    public async Task Saving_a_draft_does_not_change_the_storefront_preview_shows_the_draft_publishing_updates_it_and_restoring_a_version_creates_a_new_draft()
    {
        var (f, _, content, _) = await SetupAsync();
        using var _ = f;
        var id = PageId(f, "home");
        var firstVersion = SitePage(f, "home").PublishedVersionId!.Value;
        Assert.Equal(OldTitle, PublishedCoverTitle(f, "home"));

        // 1) Save draft: the storefront stays the same, there is a new version row, the draft pointer is set and the published version is the same.
        var fields = await OpenAsync(content, id);
        Change(fields, "b:cover:a:slides:r0:row1", "Brand new title");
        Change(fields, "VersionNote", "campaign title");
        var r = await SendAsync(content, id, "Draft", fields);
        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
        var s = SitePage(f, "home");
        Assert.Equal(firstVersion, s.PublishedVersionId);
        Assert.NotNull(s.DraftVersionId);
        Assert.Equal(2, VersionCount(f, id));
        Assert.Equal(OldTitle, PublishedCoverTitle(f, "home"));                      // the published version did not change

        var editor = await content.GetStringAsync(Address(id));
        Assert.Contains("Draft saved", editor);
        Assert.Contains("data-draft-badge", editor);
        Assert.Contains("campaign title", editor);                                   // the version note is in the list
        Assert.Equal("Brand new title", Take(Fields(editor), "b:cover:a:slides:r0:row1"));   // the editor opens the draft

        // 2) Preview: shows the draft with the storefront layout, noindex, staff only.
        var preview = await content.GetStringAsync($"/admin/preview/page/{id}");
        Assert.Contains("Draft", preview);
        Assert.Contains("handler=Storefront", preview);
        var frame = await content.GetAsync($"/admin/preview/page/{id}?handler=Storefront");
        Assert.Equal(HttpStatusCode.OK, frame.StatusCode);
        Assert.Equal("noindex, nofollow", frame.Headers.GetValues("X-Robots-Tag").Single());
        var frameHtml = await frame.Content.ReadAsStringAsync();
        Assert.Contains("Brand new title", frameHtml);
        Assert.Matches("<meta name=\"robots\" content=\"noindex", frameHtml);
        Assert.Contains("no-store", frame.Headers.CacheControl?.ToString());
        var oldPreview = await content.GetStringAsync($"/admin/preview/page/{id}?handler=Storefront&version={firstVersion}");
        Assert.Contains(OldTitle, oldPreview);
        Assert.DoesNotContain("Brand new title", oldPreview);

        // 3) Publish: the storefront is updated and the draft goes away.
        r = await SendAsync(content, id, "Publish", await OpenAsync(content, id));
        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
        Assert.Equal("Brand new title", PublishedCoverTitle(f, "home"));
        s = SitePage(f, "home");
        Assert.Null(s.DraftVersionId);
        Assert.Equal(2, VersionCount(f, id));                                                // same content as the draft: no new row was created
        var publicationAfter = await content.GetStringAsync(Address(id));
        Assert.Contains("The page was published", publicationAfter);
        Assert.DoesNotContain("data-draft-badge", publicationAfter);

        // 4) Restore the first version: a new draft (the storefront does not change), and publishing brings back the old title.
        var newversion = SitePage(f, "home").PublishedVersionId!.Value;
        Assert.NotEqual(firstVersion, newversion);
        Assert.Equal("Brand new title", PublishedCoverTitle(f, "home"));
        var pageHtml = await content.GetStringAsync(Address(id));
        var restore = await Panel.SendAsync(content, Address(id), [new("Version", Take(Fields(pageHtml), "Version")!)], $"{Address(id)}?handler=ReturnToVersion&versionId={firstVersion}");
        Assert.Equal(HttpStatusCode.Redirect, restore.StatusCode);
        s = SitePage(f, "home");
        Assert.Equal(newversion, s.PublishedVersionId);
        Assert.NotNull(s.DraftVersionId);
        Assert.NotEqual(firstVersion, s.DraftVersionId);                                          // not the old row but a new draft row
        Assert.Equal("Brand new title", PublishedCoverTitle(f, "home"));                // restoring into a draft does not change what is published
        Assert.Equal(OldTitle, Json(f, s.DraftVersionId!.Value)[0]!["fields"]!["slides"]![0]!["row1"]!.GetValue<string>());
        await SendAsync(content, id, "Publish", await OpenAsync(content, id));
        Assert.Equal(OldTitle, PublishedCoverTitle(f, "home"));
    }

    [Fact]
    public async Task Only_staff_can_see_the_preview_and_a_version_of_another_page_or_a_missing_page_returns_404()
    {
        var (f, admin, content, _) = await SetupAsync();
        using var _ = f;
        await Panel.StaffAddAsync(f, "order@example.com", Panel.Password, AppRoles.Order);
        var order = await Panel.LogInAsync(f, "order@example.com");
        var id = PageId(f, "home");
        foreach (var path in new[] { $"/admin/preview/page/{id}", $"/admin/preview/page/{id}?handler=Storefront" })
        {
            Assert.Equal(HttpStatusCode.Redirect, (await Panel.Client(f).GetAsync(path)).StatusCode);   // anonymous: sent to sign-in
            Assert.Equal(HttpStatusCode.Forbidden, (await order.GetAsync(path)).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync(path)).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await content.GetAsync(path)).StatusCode);
        }
        Assert.Equal(HttpStatusCode.NotFound, (await content.GetAsync("/admin/preview/page/99999")).StatusCode);
        var otherVersion = SitePage(f, "reference-banner").PublishedVersionId!.Value;
        Assert.Equal(HttpStatusCode.NotFound, (await content.GetAsync($"/admin/preview/page/{id}?version={otherVersion}")).StatusCode);
        // Cover: the preview of a page with no draft shows the published version.
        Assert.Contains(OldTitle, await content.GetStringAsync($"/admin/preview/page/{id}?handler=Storefront"));
    }

    // --- Hide, copy, sort, delete --------------------------------------------------------------------------------------------

    [Fact]
    public async Task Hide_copy_and_sort_are_reflected_on_the_storefront_and_a_deleted_section_leaves_the_page()
    {
        var (f, _, content, _) = await SetupAsync();
        using var _ = f;
        var id = PageId(f, "home");

        var fields = await OpenAsync(content, id);
        Change(fields, "b:collections:hidden", "1");                                     // hide
        SectionCopy(fields, "storefront", "bcopy001");                                        // copy (new id)
        Order(fields, "references", "cover", "storefront", "bcopy001", "collections");        // sort
        Assert.Equal(HttpStatusCode.Redirect, (await SendAsync(content, id, "Publish", fields)).StatusCode);

        var published = Json(f, SitePage(f, "home").PublishedVersionId!.Value);
        Assert.Equal(["references", "cover", "storefront", "bcopy001", "collections"], published.Select(b => b!["id"]!.GetValue<string>()));
        Assert.True(published[4]!["hidden"]!.GetValue<bool>());
        Assert.False(published[0]!["hidden"]!.GetValue<bool>());
        Assert.True(JsonNode.DeepEquals(published[2]!["fields"], published[3]!["fields"]));                     // the copy has the same content

        Assert.Equal(2, published.Count(b => b!["type"]!.GetValue<string>() == "product_storefront"));  // the product storefront and its copy: two category blocks

        // Delete: taking the section out of the form is enough; it stays in the earlier version.
        fields = await OpenAsync(content, id);
        Order(fields, "cover", "storefront", "references");
        foreach (var name in fields.Select(a => a.Key).Where(k => k.StartsWith("b:collections:", StringComparison.Ordinal) || k.StartsWith("b:bcopy001:", StringComparison.Ordinal)).Distinct().ToList())
            Delete(fields, name);
        await SendAsync(content, id, "Publish", fields);
        published = Json(f, SitePage(f, "home").PublishedVersionId!.Value);
        Assert.Equal(["cover", "storefront", "references"], published.Select(b => b!["id"]!.GetValue<string>()));
        Assert.Equal(3, VersionCount(f, id));                                                 // first, hide/copy/sort, delete: the history stays
    }

    // --- Fields that are not in the schema are preserved ------------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_field_a_row_field_and_an_unrecognized_section_outside_the_schema_are_kept_on_save_and_travel_with_their_own_row_when_rows_are_reordered()
    {
        var (f, _, content, _) = await SetupAsync();
        using var _ = f;
        var id = PageId(f, "home");
        int versionId;
        using (var db = f.Db())
        {
            var page = db.Pages.Include(x => x.PublishedVersion).Single(x => x.Id == id);
            var array = SectionSchema.Parse(page.PublishedVersion!.SectionsJson);
            array[0]!["fields"]!["newField"] = "fromfuture";
            array[0]!["fields"]!["slides"]![1]!["mysterious"] = 42;
            array.Add(new JsonObject { ["id"] = "future", ["type"] = "future_type", ["version"] = 9, ["hidden"] = false, ["fields"] = new JsonObject { ["x"] = 1 } });
            var newValue = new PageVersion { PageId = id, SectionsJson = SectionSchema.Write(array), SchemaVersion = 1, Not = "test" };
            db.PageVersions.Add(newValue);
            db.SaveChanges();
            page.DraftVersionId = newValue.Id;
            db.SaveChanges();
            versionId = newValue.Id;
        }
        var html = await content.GetStringAsync(Address(id));
        Assert.Contains("Unrecognized section", html);
        var fields = Fields(html);
        Assert.Equal(["cover", "collections", "storefront", "references", "future"], All(fields, "Order"));
        Assert.DoesNotContain(fields, a => a.Key.StartsWith("b:future:", StringComparison.Ordinal));      // an unrecognized section renders no fields in the form

        // Change the slide order (r1 first) and fix one value.
        var order = All(fields, "b:cover:r:slides");
        Delete(fields, "b:cover:r:slides");
        var add = fields.FindIndex(a => a.Key == "b:cover:l:slides") + 1;
        fields.InsertRange(add, new[] { order[1], order[0], order[2] }.Select(k => new KeyValuePair<string, string>("b:cover:r:slides", k)));
        Change(fields, "b:cover:a:transitionDuration", "7");
        Assert.Equal(HttpStatusCode.Redirect, (await SendAsync(content, id, "Draft", fields)).StatusCode);

        var s = SitePage(f, "home");
        Assert.NotEqual(versionId, s.DraftVersionId);
        var saved = Json(f, s.DraftVersionId!.Value);
        var cover = saved[0]!["fields"]!;
        Assert.Equal("fromfuture", cover["newField"]!.GetValue<string>());                   // a field outside the schema at section level
        Assert.Equal(7, cover["transitionDuration"]!.GetValue<int>());
        Assert.Equal(42, cover["slides"]![0]!["mysterious"]!.GetValue<int>());                // a row field outside the schema, with its own row (r1) now first
        Assert.Null(cover["slides"]![1]!["mysterious"]);
        Assert.Equal("future", saved[4]!["id"]!.GetValue<string>());                   // an unrecognized section as it was
        Assert.Equal(9, saved[4]!["version"]!.GetValue<int>());
        Assert.Equal(1, saved[4]!["fields"]!["x"]!.GetValue<int>());
    }

    // --- Validation ----------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task An_invalid_url_and_a_missing_required_field_are_rejected_nothing_is_saved_and_the_input_is_kept()
    {
        var (f, _, content, _) = await SetupAsync();
        using var _ = f;
        var id = PageId(f, "home");
        var previous = VersionCount(f, id);
        var fields = await OpenAsync(content, id);
        Change(fields, "b:cover:a:slides:r0:buttonLink", "javascript:alert(1)");
        Change(fields, "b:cover:a:slides:r1:row1", "");
        Change(fields, "b:cover:a:transitionDuration", "hundred");
        Change(fields, "b:cover:a:slides:r2:row2", "Not corrected but a valid line");
        var r = await SendAsync(content, id, "Draft", fields);
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        var html = await r.Content.ReadAsStringAsync();
        Assert.Contains("Not saved: fix 3 issues", html);
        Assert.Contains("Button address: must be a path inside the site (/products) or an address starting with https://.", html);
        Assert.Contains("Title: line 1: cannot be empty.", html);
        Assert.Contains("Transition duration (second): must be a number.", html);
        Assert.Contains("value=\"javascript:alert(1)\"", html);                              // the input comes back
        Assert.Contains("Not corrected but a valid line", html);
        Assert.Equal(previous, VersionCount(f, id));
        Assert.Null(SitePage(f, "home").DraftVersionId);

        // Corrected from the error screen and posted (the form is still open with the same version).
        var corrected = Fields(html);
        Change(corrected, "b:cover:a:slides:r0:buttonLink", "/products");
        Change(corrected, "b:cover:a:slides:r1:row1", "Second title");
        Change(corrected, "b:cover:a:transitionDuration", "5");
        Assert.Equal(HttpStatusCode.Redirect, (await SendAsync(content, id, "Draft", corrected)).StatusCode);
        Assert.Equal(previous + 1, VersionCount(f, id));
    }

    [Fact]
    public async Task A_page_without_sections_cannot_be_published_but_a_draft_can_be_saved_and_no_row_is_created_without_changes()
    {
        var (f, _, content, _) = await SetupAsync();
        using var _ = f;
        var id = PageId(f, "home");
        var previous = VersionCount(f, id);

        // Without changes neither a version row nor a draft is created.
        var r = await SendAsync(content, id, "Draft", await OpenAsync(content, id));
        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
        Assert.Contains("No change", await content.GetStringAsync(Address(id)));
        Assert.Equal(previous, VersionCount(f, id));
        Assert.Null(SitePage(f, "home").DraftVersionId);

        var empty = Order(await OpenAsync(content, id));
        r = await SendAsync(content, id, "Publish", empty);
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        Assert.Contains("A page without sections cannot be published", await r.Content.ReadAsStringAsync());
        r = await SendAsync(content, id, "Draft", Order(await OpenAsync(content, id)));
        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);                                 // an empty draft can be saved
        Assert.Equal(previous + 1, VersionCount(f, id));
    }

    // --- HTML cleaning, new page, address rules -------------------------------------------------------------------------

    static async Task<int> NewPageAsync(HttpClient c, string title, string slug, string template = "info", string type = "free", int? source = null, string? sharedType = null)
    {
        var fields = new List<KeyValuePair<string, string>>
        {
            new("New.Type", type), new("New.Title", title), new("New.Slug", slug), new("New.Template", template),
        };
        if (source is { } k) fields.Add(new("New.SourcePageId", k.ToString()));
        if (sharedType is not null) fields.Add(new("New.SharedType", sharedType));
        var r = await Panel.SendAsync(c, "/admin/pages", fields, "/admin/pages?handler=New");
        Assert.True(r.StatusCode == HttpStatusCode.Redirect, $"The new page could not be created: {(int)r.StatusCode} {await r.Content.ReadAsStringAsync()}");
        return int.Parse(Regex.Match(Panel.Path(r)!, @"/admin/page/(\d+)").Groups[1].Value);
    }

    [Fact]
    public async Task A_new_page_opens_as_a_draft_HTML_is_cleaned_it_is_visible_once_published_and_a_slug_change_redirects_the_old_address()
    {
        var (f, _, content, storefront) = await SetupAsync();
        using var _ = f;
        var id = await NewPageAsync(content, "Test page", "test-page");
        var s = SitePage(f, "test-page");
        Assert.Equal(PageType.Free, s.Type);
        Assert.Equal("test-page", s.Slug);
        Assert.Null(s.PublishedVersionId);
        Assert.NotNull(s.DraftVersionId);
        Assert.Null(Content(f).FreePage("test-page"));                                           // a draft is not visible on the site

        var fields = await OpenAsync(content, id);
        var sections = All(fields, "Order");
        Assert.Equal(2, sections.Count);
        var text = sections.Single(b => Take(fields, $"b:{b}:type") == "text");
        var login = sections.Single(b => Take(fields, $"b:{b}:type") == "page_entry");
        Change(fields, $"b:{login}:a:text", "A short intro sentence");
        Change(fields, $"b:{text}:a:title", "Text title");
        Change(fields, $"b:{text}:a:content",
            "<p onclick=\"bad()\">Hello <strong>bold</strong> <script>alert(1)</script><a href=\"javascript:alert(2)\">bad</a> <a href=\"/products\">good</a></p>");
        Assert.Equal(HttpStatusCode.Redirect, (await SendAsync(content, id, "Publish", fields)).StatusCode);

        var published = Content(f).FreePage("test-page");                                          // visible on the site once published
        Assert.NotNull(published);
        Assert.Equal("Test page", published.Title);
        var record = Json(f, SitePage(f, "test-page").PublishedVersionId!.Value).OfType<JsonObject>().Single(b => b["type"]!.GetValue<string>() == "text");
        var clean = record["fields"]!["content"]!.GetValue<string>();
        Assert.Equal("Text title", record["fields"]!["title"]!.GetValue<string>());
        Assert.Contains("Hello", clean);
        Assert.Contains("<strong>bold</strong>", clean);
        Assert.Contains("href=\"/products\"", clean);
        Assert.DoesNotContain("alert(", clean);
        Assert.DoesNotContain("onclick", clean, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("javascript:", clean, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("script", clean, StringComparison.OrdinalIgnoreCase);                                          // the saved data is clean
        Assert.Equal("A short intro sentence", Json(f, SitePage(f, "test-page").PublishedVersionId!.Value).OfType<JsonObject>()
            .Single(b => b["type"]!.GetValue<string>() == "page_entry")["fields"]!["text"]!.GetValue<string>());

        // Slug change: the old address becomes a 301 to the new one, the new address is opened up, and rows pointing at the old address are not chained.
        var oz = Fields(await content.GetStringAsync(Address(id)), "feature-form");
        Change(oz, "Feature.Slug", "new-address");
        Change(oz, "Feature.MetaTitle", "Search engine title");
        Assert.Equal(HttpStatusCode.Redirect, (await Panel.SendAsync(content, Address(id), oz, $"{Address(id)}?handler=Feature")).StatusCode);
        var r = await storefront.GetAsync("/test-page");
        Assert.Equal(HttpStatusCode.MovedPermanently, r.StatusCode);
        Assert.Equal("/new-address", r.Headers.Location!.OriginalString);
        Assert.NotNull(Content(f).FreePage("new-address"));
        Assert.Null(Content(f).FreePage("test-page"));
        Assert.Equal("Search engine title", Content(f).FreePage("new-address")!.MetaTitle);
        using (var db = f.Db())
        {
            var direction = db.Redirects.Single(x => x.OldPath == "/test-page");
            Assert.Equal((RedirectSource.SlugChange, "/new-address", 301, true), (direction.Source, direction.NewPath, direction.Code, direction.Active));
        }
        oz = Fields(await content.GetStringAsync(Address(id)), "feature-form");
        Change(oz, "Feature.Slug", "last-address");
        await Panel.SendAsync(content, Address(id), oz, $"{Address(id)}?handler=Feature");
        Assert.Equal("/last-address", (await storefront.GetAsync("/test-page")).Headers.Location!.OriginalString);        // no chain: straight to the last address
        Assert.Equal("/last-address", (await storefront.GetAsync("/new-address")).Headers.Location!.OriginalString);
    }

    [Theory]
    [InlineData("products")]
    [InlineData("about")]
    [InlineData("showroom")]
    [InlineData("data-protection")]
    [InlineData("admin")]
    [InlineData("cart")]
    [InlineData("robots.txt")]
    [InlineData("css")]
    [InlineData("Campaign")]
    [InlineData("autumn campaign")]
    [InlineData("autumn_campaign")]
    [InlineData("caf\u00e9-menu")]
    [InlineData("-start")]
    public async Task A_page_address_that_clashes_with_an_existing_route_or_is_invalid_is_rejected(string slug)
    {
        var (f, _, content, _) = await SetupAsync();
        using var _ = f;
        var previous = PageCount(f);
        var r = await Panel.SendAsync(content, "/admin/pages", [new("New.Type", "free"), new("New.Title", "Attempt"), new("New.Slug", slug), new("New.Template", "empty")],
            "/admin/pages?handler=New");
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        Assert.Equal(previous, PageCount(f));
    }

    static int PageCount(CommerceFactory f)
    {
        using var db = f.Db();
        return db.Pages.Count();
    }

    [Fact]
    public async Task A_page_address_that_clashes_with_an_imported_redirect_is_rejected_and_a_panel_redirect_row_is_closed()
    {
        var (f, _, content, _) = await SetupAsync();
        using var _ = f;
        using (var db = f.Db())
        {
            db.Redirects.Add(new Redirect { OldPath = "/old-campaign", NewPath = "/products", Source = RedirectSource.LiveScan });
            db.Redirects.Add(new Redirect { OldPath = "/manual-written", NewPath = "/products", Source = RedirectSource.Manual });
            db.SaveChanges();
        }
        var r = await Panel.SendAsync(content, "/admin/pages", [new("New.Type", "free"), new("New.Title", "Old"), new("New.Slug", "old-campaign"), new("New.Template", "empty")],
            "/admin/pages?handler=New");
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        Assert.Contains("imported redirect", await r.Content.ReadAsStringAsync());

        var id = await NewPageAsync(content, "Manual", "manual-written", "empty");
        using (var db = f.Db()) Assert.False(db.Redirects.Single(x => x.OldPath == "/manual-written").Active);   // the page took the address
        var fields = await OpenAsync(content, id);
        await SendAsync(content, id, "Publish", fields);
        Assert.NotNull(Content(f).FreePage("manual-written"));
    }

    // --- Shared sections and fixed pages ----------------------------------------------------------------------------------------

    [Fact]
    public async Task Changing_a_shared_section_updates_the_home_page_that_embeds_it()
    {
        var (f, _, content, _) = await SetupAsync();
        using var _ = f;
        var sharedId = PageId(f, "reference-banner");
        var previous = SitePage(f, "reference-banner").PublishedVersionId!.Value;
        Assert.Contains("Free shipping", JsonText(Json(f, previous)));

        var fields = await OpenAsync(content, sharedId);
        Change(fields, "b:reference:a:signals:r0:title", "Test Shipping Title");
        Assert.Equal(HttpStatusCode.Redirect, (await SendAsync(content, sharedId, "Publish", fields)).StatusCode);
        var published = JsonText(Json(f, SitePage(f, "reference-banner").PublishedVersionId!.Value));
        Assert.Contains("Test Shipping Title", published);
        Assert.DoesNotContain("\"title\":\"Free shipping\"", published);
        // The home version that embeds the shared section is not touched: only the pointer moves, and the content is read from the shared page.
        Assert.Equal("reference-banner", Json(f, SitePage(f, "home").PublishedVersionId!.Value)[3]!["fields"]!["page"]!.GetValue<string>());
        Assert.DoesNotContain("Test Shipping Title", JsonText(Json(f, SitePage(f, "home").PublishedVersionId!.Value)));

        // A shared page has exactly one section.
        fields = await OpenAsync(content, sharedId);
        SectionCopy(fields, "reference", "bsecond1");
        Order(fields, "reference", "bsecond1");
        var r = await SendAsync(content, sharedId, "Draft", fields);
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        Assert.Contains("A shared section page has exactly one section.", await r.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task A_fixed_page_is_published_from_a_draft_and_appears_on_the_site_and_in_listings_while_a_coming_soon_page_does_not()
    {
        var (f, _, content, _) = await SetupAsync();
        using var _ = f;
        Assert.Null(Content(f).SitePage("showroom"));
        var id = PageId(f, "showroom");
        var fields = await OpenAsync(content, id);
        Assert.Equal(["login"], All(fields, "Order"));
        Change(fields, "b:login:a:directory", "yes");
        Change(fields, "b:login:a:text", "Who we are");
        Order(fields, "login", "bmetin001");
        Add(fields, "b:bmetin001:type", "text");
        Add(fields, "b:bmetin001:a:title", "About Commerce");
        Add(fields, "b:bmetin001:a:content", "<p>Our company and our values.</p>");
        Assert.Equal(HttpStatusCode.Redirect, (await SendAsync(content, id, "Publish", fields)).StatusCode);

        Assert.NotNull(Content(f).SitePage("showroom"));
        var map = Content(f).MapPages().Select(x => x.Path).ToList();
        Assert.Contains("/showroom", map);
        Assert.DoesNotContain("/about", map);                                        // a "coming soon" page is not in the listing
        Assert.DoesNotContain("/contact", map);
        var published = Json(f, SitePage(f, "showroom").PublishedVersionId!.Value);
        Assert.Equal(["login", "bmetin001"], published.Select(b => b!["id"]!.GetValue<string>()));
        Assert.Equal("Who we are", published[0]!["fields"]!["text"]!.GetValue<string>());
        Assert.Contains("Our company and our values.", published[1]!["fields"]!["content"]!.GetValue<string>());

        // Deactivate: not visible on the site and not in listings; then reactivate.
        var list = await content.GetStringAsync("/admin/pages");
        var showroom = SitePage(f, "showroom");
        var inactive = await content.PostAsync($"/admin/pages?handler=Status&pageId={id}&active=false",
            new FormUrlEncodedContent([new("Version", PanelVersion(showroom)), new("__RequestVerificationToken", Panel.Token(list))]));
        Assert.Equal(HttpStatusCode.Redirect, inactive.StatusCode);
        Assert.False(SitePage(f, "showroom").Active);
        Assert.Null(Content(f).SitePage("showroom"));
        Assert.DoesNotContain("/showroom", Content(f).MapPages().Select(x => x.Path));
        var again = await content.PostAsync($"/admin/pages?handler=Status&pageId={id}&active=true",
            new FormUrlEncodedContent([new("Version", PanelVersion(SitePage(f, "showroom"))), new("__RequestVerificationToken", Panel.Token(list))]));
        Assert.Equal(HttpStatusCode.Redirect, again.StatusCode);
        Assert.NotNull(Content(f).SitePage("showroom"));
    }

    [Fact]
    public async Task The_home_page_and_a_shared_section_in_use_cannot_be_deactivated()
    {
        var (f, _, content, _) = await SetupAsync();
        using var _ = f;
        foreach (var (key, message) in new[] { ("home", "The home page cannot be deactivated."), ("reference-banner", "This shared section is used by 1 page(s), so it cannot be deactivated. Remove it from those pages first."),
                     ("product-faq", "This shared section is used by the product page template, so it cannot be deactivated.") })
        {
            var s = SitePage(f, key);
            var list = await content.GetStringAsync("/admin/pages");
            var r = await content.PostAsync($"/admin/pages?handler=Status&pageId={s.Id}&active=false",
                new FormUrlEncodedContent([new("Version", PanelVersion(s)), new("__RequestVerificationToken", Panel.Token(list))]));
            Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
            Assert.Contains(message, WebUtility.HtmlDecode(await r.Content.ReadAsStringAsync()));
            Assert.True(SitePage(f, key).Active);
        }
        Assert.Equal(OldTitle, PublishedCoverTitle(f, "home"));
    }

    static string PanelVersion(PageEntity s) => s.UpdateDate.Ticks.ToString(System.Globalization.CultureInfo.InvariantCulture);

    // --- Redirect and publication order (a page published later must not stay behind a redirect) -------------------

    static Task<HttpResponseMessage> RedirectAddAsync(HttpClient c, string old, string newValue) =>
        Panel.SendAsync(c, "/admin/redirects", [new("New.OldPath", old), new("New.NewPath", newValue), new("New.Code", "301"), new("New.Not", "")],
            "/admin/redirects?handler=Add");

    static Redirect RedirectRow(CommerceFactory f, string oldPath)
    {
        using var db = f.Db();
        return db.Redirects.AsNoTracking().Single(x => x.OldPath == oldPath);
    }

    /// <summary>Writes a text section into the "Showroom" draft and publishes it (the page returns 200 on the site).</summary>
    static async Task<HttpResponseMessage> ShowroomPublishAsync(HttpClient content, int id)
    {
        var fields = await OpenAsync(content, id);
        Change(fields, "b:login:a:directory", "yes");
        Change(fields, "b:login:a:text", "Who we are");
        Order(fields, "login", "bmetin001");
        Add(fields, "b:bmetin001:type", "text");
        Add(fields, "b:bmetin001:a:title", "About Commerce");
        Add(fields, "b:bmetin001:a:content", "<p>Our company and our values.</p>");
        return await SendAsync(content, id, "Publish", fields);
    }

    [Fact]
    public async Task A_redirect_added_on_the_address_of_an_unpublished_page_is_closed_when_the_page_is_published_and_the_page_opens()
    {
        var (f, _, content, storefront) = await SetupAsync();
        using var _ = f;
        var id = PageId(f, "showroom");
        Assert.Null(Content(f).SitePage("showroom"));
        Assert.Equal(HttpStatusCode.Redirect, (await RedirectAddAsync(content, "/showroom", "/contact")).StatusCode);   // the page is not live: accepted
        Assert.Equal("/contact", (await storefront.GetAsync("/showroom")).Headers.Location!.OriginalString);

        Assert.Equal(HttpStatusCode.Redirect, (await ShowroomPublishAsync(content, id)).StatusCode);

        var page = Content(f).SitePage("showroom");
        Assert.NotNull(page);                                                               // it did not stay behind the redirect
        Assert.Contains("Our company and our values.", JsonText(Json(f, SitePage(f, "showroom").PublishedVersionId!.Value)));
        Assert.False(RedirectRow(f, "/showroom").Active);                              // the row was not deleted, it was closed
    }

    [Fact]
    public async Task An_active_imported_redirect_row_on_the_page_address_rejects_the_first_publication_and_nothing_is_saved()
    {
        var (f, _, content, storefront) = await SetupAsync();
        using var _ = f;
        var id = PageId(f, "showroom");
        using (var db = f.Db())
        {
            db.Redirects.Add(new Redirect { OldPath = "/showroom", NewPath = "/contact", Code = 301, Source = RedirectSource.LiveScan });
            db.SaveChanges();
        }

        var r = await ShowroomPublishAsync(content, id);
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        Assert.Contains("If the page is published, this redirect would take precedence", WebUtility.HtmlDecode(await r.Content.ReadAsStringAsync()));
        Assert.Null(SitePage(f, "showroom").PublishedVersionId);
        Assert.True(RedirectRow(f, "/showroom").Active);                               // the mapping row was not touched
        Assert.Equal(HttpStatusCode.MovedPermanently, (await storefront.GetAsync("/showroom")).StatusCode);
    }

    [Fact]
    public async Task A_redirect_added_on_the_address_of_an_inactive_page_is_closed_when_the_page_is_reactivated_by_the_status_button_and_by_the_page_details()
    {
        var (f, _, content, storefront) = await SetupAsync();
        using var _ = f;
        var id = PageId(f, "showroom");
        Assert.Equal(HttpStatusCode.Redirect, (await ShowroomPublishAsync(content, id)).StatusCode);

        async Task<HttpResponseMessage> Status(bool active)
        {
            var list = await content.GetStringAsync("/admin/pages");
            return await content.PostAsync($"/admin/pages?handler=Status&pageId={id}&active={(active ? "true" : "false")}",
                new FormUrlEncodedContent([new("Version", PanelVersion(SitePage(f, "showroom"))), new("__RequestVerificationToken", Panel.Token(list))]));
        }

        // 1) Reactivate with the status button.
        Assert.Equal(HttpStatusCode.Redirect, (await Status(false)).StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, (await RedirectAddAsync(content, "/showroom", "/contact")).StatusCode);   // an inactive page is not live: accepted
        Assert.Equal(HttpStatusCode.MovedPermanently, (await storefront.GetAsync("/showroom")).StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, (await Status(true)).StatusCode);
        Assert.NotNull(Content(f).SitePage("showroom"));
        Assert.False(RedirectRow(f, "/showroom").Active);

        // 2) Reactivate with the "Active" box of the page details form: reopen the row (Redirects screen), deactivate the page, then reactivate with the box.
        Assert.Equal(HttpStatusCode.Redirect, (await Status(false)).StatusCode);
        using (var db = f.Db())
        {
            db.Redirects.Single(x => x.OldPath == "/showroom").Active = true;
            db.SaveChanges();
        }
        Assert.Equal(HttpStatusCode.MovedPermanently, (await storefront.GetAsync("/showroom")).StatusCode);
        var oz = Fields(await content.GetStringAsync(Address(id)), "feature-form");
        Change(oz, "Feature.Active", "true");
        Assert.Equal(HttpStatusCode.Redirect, (await Panel.SendAsync(content, Address(id), oz, $"{Address(id)}?handler=Feature")).StatusCode);
        Assert.True(SitePage(f, "showroom").Active);
        Assert.NotNull(Content(f).SitePage("showroom"));
        Assert.False(RedirectRow(f, "/showroom").Active);
    }

    [Fact]
    public async Task A_shared_section_called_by_a_template_shows_as_in_use_in_the_list_and_cannot_be_deactivated()
    {
        var (f, _, content, _) = await SetupAsync();
        using var _ = f;
        // The product page template calls the "Product page FAQ" shared section from code: it counts as in use even when no page embeds it.
        var s = SitePage(f, PageKeys.ProductFaq);
        var list = await content.GetStringAsync("/admin/pages");
        Assert.Contains("used by the product page template", WebUtility.HtmlDecode(list));

        var r = await content.PostAsync($"/admin/pages?handler=Status&pageId={s.Id}&active=false",
            new FormUrlEncodedContent([new("Version", PanelVersion(s)), new("__RequestVerificationToken", Panel.Token(list))]));
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        var error = WebUtility.HtmlDecode(await r.Content.ReadAsStringAsync());
        Assert.Contains("so it cannot be deactivated.", error);
        Assert.Contains("hide the sections", error);
        Assert.True(SitePage(f, PageKeys.ProductFaq).Active);
    }

    [Fact]
    public async Task The_trust_banner_is_not_called_by_a_template_so_it_is_not_in_use_once_removed_from_the_home_page_and_can_be_deactivated()
    {
        var (f, _, content, _) = await SetupAsync();
        using var _ = f;
        var home = PageId(f, "home");
        var fields = await OpenAsync(content, home);
        Order(fields, "cover", "collections", "storefront");                                   // remove the "shared" section (trust banner) from the home page
        Assert.Equal(HttpStatusCode.Redirect, (await SendAsync(content, home, "Publish", fields)).StatusCode);

        var s = SitePage(f, "reference-banner");
        var list = await content.GetStringAsync("/admin/pages");
        Assert.DoesNotContain("product and category page template", WebUtility.HtmlDecode(list));
        Assert.Contains("Not used anywhere", list);                              // no template usage: only page usage is counted
        Assert.DoesNotContain(Json(f, SitePage(f, "home").PublishedVersionId!.Value), b => b!["id"]!.GetValue<string>() == "references");

        var r = await content.PostAsync($"/admin/pages?handler=Status&pageId={s.Id}&active=false",
            new FormUrlEncodedContent([new("Version", PanelVersion(s)), new("__RequestVerificationToken", Panel.Token(list))]));
        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);                                 // it can be deactivated
        Assert.False(SitePage(f, "reference-banner").Active);
        Assert.NotNull(Content(f).SitePage("home"));                                         // the home page is not affected
    }

    // --- Section types are saved and shown in the preview ---------------------------------------------------------------------------------------------

    [Fact]
    public async Task New_section_types_are_saved_and_their_fields_show_in_the_preview_faq_gallery_contact_cta_gap()
    {
        var (f, _, content, _) = await SetupAsync();
        using var _ = f;
        using (var db = f.Db())
        {
            db.Settings.Add(new Setting { Key = "Phone", Value = "+90 212 555 01 00" });
            db.Settings.Add(new Setting { Key = "Address", Value = "1 Example Street, Example City" });
            db.SaveChanges();
        }
        var id = await NewPageAsync(content, "All types", "all-types", "empty");
        var fields = await OpenAsync(content, id);
        var login = All(fields, "Order").Single();
        Change(fields, $"b:{login}:a:text", "Intro");
        Order(fields, login, "bsss0001", "bgal0001", "bozel001", "biletis01", "bform0001", "bcta00001", "bbos00001", "bgm000001");

        // FAQ
        Add(fields, "b:bsss0001:type", "faq");
        Add(fields, "b:bsss0001:l:questions", "1");
        Add(fields, "b:bsss0001:r:questions", "n1"); Add(fields, "b:bsss0001:r:questions", "n2");
        Add(fields, "b:bsss0001:a:questions:n1:question", "How much is shipping?"); Add(fields, "b:bsss0001:a:questions:n1:answer", "A flat fee of {ShippingFee}.\nSecond line.");
        Add(fields, "b:bsss0001:a:questions:n2:question", "Delivery duration?"); Add(fields, "b:bsss0001:a:questions:n2:answer", "With an empty placeholder: {Phone}{Email}.");
        // Gallery
        Add(fields, "b:bgal0001:type", "gallery");
        Add(fields, "b:bgal0001:a:ratio", "3-2"); Add(fields, "b:bgal0001:a:column", "2");
        Add(fields, "b:bgal0001:l:images", "1");
        Add(fields, "b:bgal0001:r:images", "n1"); Add(fields, "b:bgal0001:r:images", "n2");
        Add(fields, "b:bgal0001:a:images:n1:image", "/img/hero/hero-office-1.jpg"); Add(fields, "b:bgal0001:a:images:n1:altText", "Office 1");
        Add(fields, "b:bgal0001:a:images:n2:image", "/img/hero/hero-office-2.jpg");
        // Features
        Add(fields, "b:bozel001:type", "features");
        Add(fields, "b:bozel001:l:items", "1"); Add(fields, "b:bozel001:r:items", "n1");
        Add(fields, "b:bozel001:a:items:n1:title", "Durable"); Add(fields, "b:bozel001:a:items:n1:text", "Ten years.");
        // Contact info (from settings), form (the WhatsApp setting is in the seed), CTA (button only), gap, image and text
        Add(fields, "b:biletis01:type", "contact_box"); Add(fields, "b:biletis01:a:title", "Contact us");
        Add(fields, "b:bform0001:type", "form"); Add(fields, "b:bform0001:a:buttonText", "Send");
        Add(fields, "b:bcta00001:type", "cta"); Add(fields, "b:bcta00001:a:buttonText", "Go to products"); Add(fields, "b:bcta00001:a:buttonLink", "/products");
        Add(fields, "b:bbos00001:type", "gap"); Add(fields, "b:bbos00001:g:gap", "wide");
        Add(fields, "b:bgm000001:type", "image_text"); Add(fields, "b:bgm000001:a:image", "/img/hero/hero-lotus.jpg");
        Add(fields, "b:bgm000001:a:place", "right"); Add(fields, "b:bgm000001:a:title", "Image title"); Add(fields, "b:bgm000001:a:content", "<p>Body</p>");

        var record = await SendAsync(content, id, "Publish", fields);
        Assert.True(record.StatusCode == HttpStatusCode.Redirect, await record.Content.ReadAsStringAsync());
        var saved = Json(f, SitePage(f, "all-types").PublishedVersionId!.Value);
        Assert.Equal(["page_entry", "faq", "gallery", "features", "contact_box", "form", "cta", "gap", "image_text"],
            saved.Select(b => b!["type"]!.GetValue<string>()));
        Assert.Equal(2, saved[1]!["fields"]!["questions"]!.AsArray().Count);
        Assert.Equal("A flat fee of {ShippingFee}.\nSecond line.", saved[1]!["fields"]!["questions"]![0]!["answer"]!.GetValue<string>());
        Assert.Equal(2, saved[2]!["fields"]!["images"]!.AsArray().Count);
        Assert.Equal("3-2", saved[2]!["fields"]!["ratio"]!.GetValue<string>());
        Assert.Equal("/products", saved[6]!["fields"]!["buttonLink"]!.GetValue<string>());
        Assert.Equal("wide", saved[7]!["view"]!["gap"]!.GetValue<string>());

        // The preview (a plain, neutral page) lists the fields of every section.
        var html = await content.GetStringAsync($"/admin/preview/page/{id}?handler=Storefront");
        Assert.Contains("How much is shipping?", html);
        Assert.Contains("Office 1", html);
        Assert.Contains("Durable", html);
        Assert.Contains("Contact us", html);
        Assert.Contains("Go to products", html);
        Assert.Contains("Image title", html);
        Assert.Contains("/img/hero/hero-lotus.jpg", html);
    }

    // --- New page templates ----------------------------------------------------------------------------------------------

    [Fact]
    public async Task New_page_templates_and_a_copy_write_only_a_draft_and_the_source_page_does_not_change()
    {
        var (f, _, content, _) = await SetupAsync();
        using var _ = f;
        var mainBefore = SitePage(f, "home");
        var mainVersionCount = VersionCount(f, mainBefore.Id);

        await NewPageAsync(content, "Empty", "empty-page", "empty");
        await NewPageAsync(content, "Info", "info-page", "info");
        await NewPageAsync(content, "Campaign", "campaign-page", "campaign");
        await NewPageAsync(content, "Home copy", "main-copy", "copy", source: mainBefore.Id);
        string[] Types(string key)
        {
            var s = SitePage(f, key);
            Assert.Null(s.PublishedVersionId);                                                 // none of them is published
            return Json(f, s.DraftVersionId!.Value).Select(b => b!["type"]!.GetValue<string>()).ToArray();
        }
        Assert.Equal(["page_entry"], Types("empty-page"));
        Assert.Equal(["page_entry", "text"], Types("info-page"));
        Assert.Equal(["page_entry", "image_text", "features", "cta"], Types("campaign-page"));
        Assert.Equal(["cover_slide", "category_banner", "product_storefront", "shared"], Types("main-copy"));
        foreach (var name in new[] { "empty-page", "info-page", "campaign-page", "main-copy" })
            Assert.Null(Content(f).FreePage(name));                                         // a draft is not visible on the site

        var mainAfter = SitePage(f, "home");
        Assert.Equal(mainBefore.PublishedVersionId, mainAfter.PublishedVersionId);                   // the source page did not change
        Assert.Equal(mainVersionCount, VersionCount(f, mainBefore.Id));
        Assert.Equal(OldTitle, PublishedCoverTitle(f, "home"));

        // A shared section: no address of its own, created with a single section type.
        await NewPageAsync(content, "Campaign banner", "campaign-banner", type: "shared", sharedType: "cta");
        var o = SitePage(f, "campaign-banner");
        Assert.Equal(PageType.Shared, o.Type);
        Assert.Null(o.Slug);
        Assert.Equal(["cta"], Json(f, o.DraftVersionId!.Value).Select(b => b!["type"]!.GetValue<string>()));
    }

    // --- Concurrency, permissions ----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task When_two_people_edit_the_same_page_the_second_save_gets_a_conflict_screen_and_the_input_stays_on_screen()
    {
        var (f, admin, content, _) = await SetupAsync();
        using var _ = f;
        var id = PageId(f, "home");
        var firstFields = await OpenAsync(content, id);
        var secondFields = await OpenAsync(admin, id);                                     // both opened it at the same time

        Change(firstFields, "b:cover:a:slides:r0:row1", "First person title");
        Assert.Equal(HttpStatusCode.Redirect, (await SendAsync(content, id, "Draft", firstFields)).StatusCode);
        var draft = SitePage(f, "home").DraftVersionId;

        Change(secondFields, "b:cover:a:slides:r0:row1", "Second person title");
        var r = await SendAsync(admin, id, "Draft", secondFields);
        Assert.Equal(HttpStatusCode.Conflict, r.StatusCode);
        var html = await r.Content.ReadAsStringAsync();
        Assert.Contains("Second person title", html);                                          // the input is not lost
        Assert.Equal(draft, SitePage(f, "home").DraftVersionId);                            // the second save was not made
        // The form on the conflict screen stays open with the old version: saving without a refresh conflicts again (nothing is overwritten).
        var again = await SendAsync(admin, id, "Draft", Fields(html));
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
    }

    [Fact]
    public async Task Sales_role_cannot_open_the_editor_a_post_without_a_token_is_rejected_and_operations_are_for_content_and_admin_only()
    {
        var (f, admin, content, _) = await SetupAsync();
        using var _ = f;
        await Panel.StaffAddAsync(f, "order@example.com", Panel.Password, AppRoles.Order);
        var order = await Panel.LogInAsync(f, "order@example.com");
        var id = PageId(f, "home");
        Assert.Equal(HttpStatusCode.Forbidden, (await order.GetAsync(Address(id))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await order.GetAsync(Address(id) + "?handler=Media")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await order.GetAsync(Address(id) + "?handler=Product&q=chair")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await order.PostAsync(Address(id) + "?handler=Publish", new FormUrlEncodedContent([]))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await order.GetAsync("/admin/pages")).StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, (await Panel.Client(f).PostAsync(Address(id) + "?handler=Publish", new FormUrlEncodedContent([]))).StatusCode);   // anonymous: sent to sign-in

        // A POST without a token: 400, nothing is written.
        var previous = VersionCount(f, id);
        foreach (var operatorValue in new[] { "Draft", "Publish", "Feature", "ReturnToVersion&versionId=1" })
            Assert.Equal(HttpStatusCode.BadRequest, (await content.PostAsync($"{Address(id)}?handler={operatorValue}", new FormUrlEncodedContent([new("Order", "cover")]))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await content.PostAsync("/admin/pages?handler=New", new FormUrlEncodedContent([]))).StatusCode);
        Assert.Equal(previous, VersionCount(f, id));
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync(Address(id))).StatusCode);
    }

    [Fact]
    public async Task Media_and_product_pickers_return_JSON_and_the_path_of_the_chosen_image_is_used_with_its_focus_point()
    {
        var (f, _, content, _) = await SetupAsync();
        using var _ = f;
        var hash = new string('a', 64);
        using (var db = f.Db())
        {
            db.MediaFiles.Add(new MediaFile { Hash = hash, OriginalPath = "aa/x.jpg", OriginalName = "cover-attempt.jpg", Width = 2400, Height = 1200, Size = 1000, Type = "image/jpeg", FocusX = 0.2, FocusY = 0.7 });
            db.SaveChanges();
        }
        var id = PageId(f, "home");
        var media = JsonNode.Parse(await content.GetStringAsync(Address(id) + "?handler=Media&q=cover-attempt&g=1920"))!.AsArray();
        Assert.Single(media);
        Assert.Equal($"/media/aa/{hash}-1920.webp", media[0]!["path"]!.GetValue<string>());
        Assert.Equal($"/media/aa/{hash}-480.webp", media[0]!["small"]!.GetValue<string>());
        Assert.Empty(JsonNode.Parse(await content.GetStringAsync(Address(id) + "?handler=Media&q=no-such-file"))!.AsArray());
        var products = JsonNode.Parse(await content.GetStringAsync(Address(id) + "?handler=Product&q=ostra"))!.AsArray();
        Assert.NotEmpty(products);

        var fields = await OpenAsync(content, id);
        Change(fields, "b:cover:a:slides:r0:image", media[0]!["path"]!.GetValue<string>());
        await SendAsync(content, id, "Publish", fields);
        var path = $"/media/aa/{hash}-1920.webp";
        Assert.Equal(path, Json(f, SitePage(f, "home").PublishedVersionId!.Value)[0]!["fields"]!["slides"]![0]!["image"]!.GetValue<string>());
        Assert.Contains("20%", Content(f).ImageFocus(path));                                  // the focus point is in the storefront read model
        Assert.Contains("70%", Content(f).ImageFocus(path));
    }

    [Fact]
    public async Task A_broken_version_field_prevents_saving_and_the_form_returns_400_with_a_clear_message()
    {
        var (f, _, content, _) = await SetupAsync();
        using var _ = f;
        var id = PageId(f, "home");
        var fields = await OpenAsync(content, id);
        Change(fields, "b:cover:a:slides:r0:row1", "Should not save");
        Change(fields, "Version", "broken");

        var r = await SendAsync(content, id, "Draft", fields);

        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        Assert.NotEmpty(await r.Content.ReadAsStringAsync());
        Assert.Equal(1, VersionCount(f, id));
        Assert.Null(SitePage(f, "home").DraftVersionId);
    }
}
