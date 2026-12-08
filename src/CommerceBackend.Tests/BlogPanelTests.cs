using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using CommerceBackend.Tests.Infrastructure;
using CommerceBackend.Web;
using CommerceBackend.Web.Infrastructure.Content;
using CommerceBackend.Web.Shared;
using CommerceBackend.Web.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PageEntity = CommerceBackend.Web.Data.SitePage;
using static CommerceBackend.Tests.Infrastructure.EditorForm;

namespace CommerceBackend.Tests;

/// <summary>
/// Blog panel: the Blog screen (list, filters, search, pagination, new post, deactivation), the post editor (Post details card, publication
/// rules, scheduled publication, address change), preview, related products, role matrix.
/// </summary>
public class BlogPanelTests
{
    const string Text = "Notes on seat depth and back support of an office chair.";

    /// <summary>Visible content: the storefront read model (a blog post is returned when it is published, active and its date has arrived).</summary>
    static StorefrontContent Content(CommerceFactory f) => f.Services.GetRequiredService<StorefrontContent>();

    static bool Visible(CommerceFactory f, string slug) => Content(f).BlogText(slug) is not null;

    static bool InList(CommerceFactory f, string slug) => Content(f).BlogPosts().Any(y => y.Slug == slug);

    static bool OnMap(CommerceFactory f, string slug) => Content(f).MapPages().Any(x => x.Path == BlogRules.Path(slug));

    static async Task<(CommerceFactory F, HttpClient Admin, HttpClient Content, HttpClient Storefront)> SetupAsync()
    {
        var f = Panel.Factory();
        await Panel.StaffAddAsync(f, "admin@example.com", Panel.Password, AppRoles.Admin);
        await Panel.StaffAddAsync(f, "content@example.com", Panel.Password, AppRoles.Content);
        return (f, await Panel.LogInAsync(f, "admin@example.com"), await Panel.LogInAsync(f, "content@example.com"), f.Client());
    }

    static PageEntity Post(CommerceFactory f, int id)
    {
        using var db = f.Db();
        return db.Pages.AsNoTracking().Single(x => x.Id == id);
    }

    static int PageCount(CommerceFactory f)
    {
        using var db = f.Db();
        return db.Pages.Count();
    }

    static async Task<HttpResponseMessage> NewSendAsync(HttpClient c, string title, string? slug = null)
    {
        var fields = new List<KeyValuePair<string, string>> { new("New.Title", title) };
        if (slug is not null) fields.Add(new("New.Slug", slug));
        return await Panel.SendAsync(c, "/admin/blog", fields, "/admin/blog?handler=New");
    }

    static async Task<int> NewPostAsync(HttpClient c, string title, string? slug = null)
    {
        var r = await NewSendAsync(c, title, slug);
        Assert.True(r.StatusCode == HttpStatusCode.Redirect, $"The new post could not be created: {(int)r.StatusCode} {Regex.Match(await r.Content.ReadAsStringAsync(), "role=\"alert\"[^>]*>([^<]*)").Groups[1].Value}");
        return int.Parse(Regex.Match(Panel.Path(r)!, @"^/admin/page/(\d+)$").Groups[1].Value, CultureInfo.InvariantCulture);
    }

    /// <summary>Opens the post details form, changes the given fields and posts it (field names without the Feature. prefix).</summary>
    static async Task<HttpResponseMessage> InfoSaveAsync(HttpClient c, int id, params (string Name, string Value)[] changes)
    {
        var oz = Fields(await c.GetStringAsync(Address(id)), "feature-form");
        foreach (var (name, value) in changes) Change(oz, "Feature." + name, value);
        return await Panel.SendAsync(c, Address(id), oz, $"{Address(id)}?handler=Feature");
    }

    /// <summary>Opens the editor, writes content into the text section and posts it with the given handler (Draft or Publish).</summary>
    static async Task<HttpResponseMessage> ContentSendAsync(HttpClient c, int id, string handler, string content = "<p>" + Text + "</p>")
    {
        var fields = Fields(await c.GetStringAsync(Address(id)));
        var text = All(fields, "Order").First(b => Take(fields, $"b:{b}:type") == "text");
        Change(fields, $"b:{text}:a:content", content);
        return await SendAsync(c, id, handler, fields);
    }

    static async Task PublishAsync(HttpClient c, int id, string summary = "Five things to check when choosing a chair.", string? date = null, string? author = null)
    {
        var change = new List<(string, string)> { ("Summary", summary), ("CoverImage", BlogHelper.Cover) };
        if (date is not null) change.Add(("PublicationDate", date));
        if (author is not null) change.Add(("Author", author));
        var r = await InfoSaveAsync(c, id, [.. change]);
        Assert.True(r.StatusCode == HttpStatusCode.Redirect, $"Post details were not saved: {(int)r.StatusCode} {await r.Content.ReadAsStringAsync()}");
        r = await ContentSendAsync(c, id, "Publish");
        Assert.True(r.StatusCode == HttpStatusCode.Redirect, $"The post was not published: {(int)r.StatusCode} {await r.Content.ReadAsStringAsync()}");
    }

    static Dictionary<string, int> Chips(string html) =>
        Regex.Matches(html, @"<a class=""p-chip[^""]*""[^>]*>\s*([^<]+?)\s*<b>([\d.]+)</b>")
            .ToDictionary(m => m.Groups[1].Value.Trim(), m => int.Parse(m.Groups[2].Value.Replace(".", ""), CultureInfo.InvariantCulture));

    static int RowCount(string html) => Regex.Matches(html, "<td data-label=\"Post\">").Count;

    // --- Blog screen -----------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Blog_screen_with_no_posts_shows_an_empty_state_zero_chips_and_the_new_post_form()
    {
        var (f, _, content, _) = await SetupAsync();
        using var _ = f;
        var r = await content.GetAsync("/admin/blog");
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        var html = await r.Content.ReadAsStringAsync();
        Assert.Contains("There are no blog posts yet. Create the first post below", html);
        var chips = Chips(html);
        Assert.Equal(["All", "Published", "Scheduled", "Not published", "Has draft", "Inactive"], chips.Keys);
        Assert.All(chips.Values, n => Assert.Equal(0, n));
        Assert.Contains("name=\"New.Title\"", html);
        Assert.Contains("name=\"New.Slug\"", html);
        Assert.Contains("Create as draft", html);
        Assert.Contains("data-guide=\"blog\"", html);
        Assert.Contains("p-hint--empty", html);                                 // the "if left empty" notes of the form fields
        Assert.DoesNotContain("Draft —", html);
        Assert.DoesNotContain("<table", html);
    }

    [Fact]
    public async Task New_post_opens_as_a_draft_redirects_to_the_editor_and_is_not_on_the_site()
    {
        var (f, _, content, _) = await SetupAsync();
        using var _ = f;
        var id = await NewPostAsync(content, "Office chair selection", "office-chair-selection");
        var s = Post(f, id);
        Assert.Equal((PageType.Blog, "office-chair-selection", "office-chair-selection", "Office chair selection", true), (s.Type, s.Key, s.Slug, s.Title, s.Active));
        Assert.NotNull(s.DraftVersionId);
        Assert.Null(s.PublishedVersionId);
        Assert.Null(s.PublicationDate);
        Assert.False(Visible(f, "office-chair-selection"));                                      // a draft is not visible on the site
        Assert.Empty(Content(f).BlogPosts());

        var editor = await content.GetStringAsync(Address(id));
        Assert.Contains("The post was created as a draft.", editor);

        // An empty address is suggested from the title; a long title is not cut in the middle of a word.
        var longValue = await NewPostAsync(content, "What to look for when choosing waiting room chairs and guest chairs for a meeting room");
        var suggestion = Post(f, longValue).Slug!;
        Assert.True(suggestion.Length <= PageAddresses.MaxSlugLength);
        Assert.StartsWith("what-to-look-for-when-choosing-waiting", suggestion);
        Assert.False(suggestion.EndsWith('-'));
    }

    [Theory]
    [InlineData("caf\u00e9-menu")]
    [InlineData("two words")]
    [InlineData("Upper")]
    [InlineData("-start")]
    [InlineData("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")]
    public async Task New_post_with_an_invalid_address_is_rejected(string slug)
    {
        var (f, _, content, _) = await SetupAsync();
        using var _ = f;
        var previous = PageCount(f);
        var r = await NewSendAsync(content, "Attempt", slug);
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        Assert.Contains("The post address", await r.Content.ReadAsStringAsync());
        Assert.Equal(previous, PageCount(f));
    }

    [Fact]
    public async Task New_post_address_cannot_clash_with_pages_but_reserved_names_are_free_for_posts()
    {
        var (f, _, content, _) = await SetupAsync();
        using var _ = f;
        // The key of a fixed page and the address of an existing free page cannot be given to a post.
        var r = await NewSendAsync(content, "Contact post", "contact");
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        Assert.Contains("is already used by another post or page", WebUtility.HtmlDecode(await r.Content.ReadAsStringAsync()));
        r = await Panel.SendAsync(content, "/admin/pages",
            [new("New.Type", "free"), new("New.Title", "November campaign"), new("New.Slug", "campaign-november"), new("New.Template", "empty")],
            "/admin/pages?handler=New");
        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await NewSendAsync(content, "Campaign text", "campaign-november")).StatusCode);

        // A name reserved for free pages (swatch) is fine for a post: its address is under /blog/.
        await NewPostAsync(content, "Swatch guide", "swatch");

        // A name taken by a post cannot be given to a free page either.
        await NewPostAsync(content, "October notes", "autumn-campaign");
        var previous = PageCount(f);
        r = await Panel.SendAsync(content, "/admin/pages",
            [new("New.Type", "free"), new("New.Title", "October"), new("New.Slug", "autumn-campaign"), new("New.Template", "empty")],
            "/admin/pages?handler=New");
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        Assert.Contains("The name \"autumn-campaign\" is already used by another page or blog post", WebUtility.HtmlDecode(await r.Content.ReadAsStringAsync()));
        Assert.Equal(previous, PageCount(f));
    }

    // --- Editor and preview ------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Editor_for_a_blog_post_shows_the_guide_the_menu_and_the_post_details_card()
    {
        var (f, _, content, _) = await SetupAsync();
        using var _ = f;
        var id = await NewPostAsync(content, "Ergonomics notes", "ergonomics-notes");
        var html = await content.GetStringAsync(Address(id));
        Assert.Contains("data-guide=\"blog-post\"", html);
        Assert.Contains("Post details", html);
        Assert.Contains("Blog post", html);
        Assert.Contains("href=\"/admin/blog\">← Blog</a>", html);
        foreach (var name in new[] { "Feature.Summary", "Feature.CoverImage", "Feature.Author", "Feature.PublicationDate", "Feature.Slug" })
            Assert.Contains($"name=\"{name}\"", html);
        Assert.Contains("type=\"datetime-local\"", html);
        Assert.Matches("class=\"p-nav__a is-on\" aria-current=\"page\" href=\"/admin/blog\"", html);
        var add = Regex.Match(html, "<select[^>]*data-section-add-type[^>]*>(.*?)</select>", RegexOptions.Singleline).Groups[1].Value;
        foreach (var type in new[] { "text", "image_text", "gallery", "features", "faq", "cta", "gap", "shared", "related_products" })
            Assert.Contains($"value=\"{type}\"", add);
        foreach (var type in new[] { "cover_slide", "category_banner", "product_storefront", "reference_banner", "page_entry", "contact_box", "form", "contact_card" })
            Assert.DoesNotContain($"value=\"{type}\"", add);

        Assert.DoesNotContain("Ergonomics notes", await content.GetStringAsync("/admin/pages"));   // not in the page list
        Assert.Contains("Blog posts are not in this list", await content.GetStringAsync("/admin/pages"));
        var preview = await content.GetStringAsync($"/admin/preview/page/{id}");
        Assert.Contains("data-guide=\"blog-post\"", preview);
        Assert.Matches("class=\"p-nav__a is-on\" aria-current=\"page\" href=\"/admin/blog\"", preview);
    }

    [Fact]
    public async Task Post_without_summary_and_cover_cannot_be_published_but_the_draft_can_be_saved()
    {
        var (f, _, content, _) = await SetupAsync();
        using var _ = f;
        var id = await NewPostAsync(content, "Waiting area", "waiting-area");
        Assert.Equal(HttpStatusCode.Redirect, (await ContentSendAsync(content, id, "Draft")).StatusCode);
        var r = await ContentSendAsync(content, id, "Publish");
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        Assert.Contains("The post cannot be published: the post details card is missing the summary and cover image. Fill it in and save first.",
            WebUtility.HtmlDecode(await r.Content.ReadAsStringAsync()));
        Assert.Null(Post(f, id).PublishedVersionId);

        Assert.Equal(HttpStatusCode.Redirect, (await InfoSaveAsync(content, id, ("Summary", "Short summary."))).StatusCode);
        r = await ContentSendAsync(content, id, "Publish");
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        Assert.Contains("the post details card is missing the cover image.", WebUtility.HtmlDecode(await r.Content.ReadAsStringAsync()));
        Assert.Null(Post(f, id).PublicationDate);
    }

    [Fact]
    public async Task Publishing_sets_the_publication_date_to_the_first_publication_time_and_shows_the_post_in_the_list()
    {
        var (f, _, content, _) = await SetupAsync();
        using var _ = f;
        var id = await NewPostAsync(content, "Chair selection guide", "chair-selection");
        var before = DateTime.UtcNow.AddSeconds(-1);
        await PublishAsync(content, id, summary: "Ways to choose the right chair.", author: "Jane Doe");
        var s = Post(f, id);
        Assert.NotNull(s.PublishedVersionId);
        Assert.InRange(s.PublicationDate!.Value, before, DateTime.UtcNow.AddSeconds(1));
        Assert.Contains("The post was published. It is visible on the site right away.", await content.GetStringAsync(Address(id)));

        var post = Content(f).BlogText("chair-selection");
        Assert.NotNull(post);
        Assert.True(InList(f, "chair-selection"));
        Assert.True(OnMap(f, "chair-selection"));
        Assert.Equal("Chair selection guide", post.Title);
        Assert.Equal("Ways to choose the right chair.", post.Summary);
        Assert.Equal("Jane Doe", post.Author);
        Assert.Equal(BlogHelper.Cover, post.CoverImage);
        Assert.Equal(s.PublicationDate, post.PublicationDate);
        Assert.Contains(Text, string.Concat(post.Sections.Select(b => b.ToJsonString(new System.Text.Json.JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))));
    }

    [Fact]
    public async Task A_future_publication_date_is_a_scheduled_publication_and_becomes_visible_once_the_date_is_past()
    {
        var (f, _, content, _) = await SetupAsync();
        using var _ = f;
        var id = await NewPostAsync(content, "New season", "new-season");
        var forward = DateTime.UtcNow.AddDays(3);
        await PublishAsync(content, id, date: BlogRules.DateInput(forward));
        var editor = await content.GetStringAsync(Address(id));
        Assert.Contains("it becomes visible on the site on", editor);
        Assert.Contains("Scheduled ·", editor);
        Assert.DoesNotContain("href=\"/blog/new-season\" target=\"_blank\"", editor);      // "View on site" only while it is on the site

        Assert.False(Visible(f, "new-season"));
        Assert.False(InList(f, "new-season"));
        Assert.False(OnMap(f, "new-season"));
        var panel = await content.GetStringAsync("/admin/blog");
        Assert.Equal(1, Chips(panel)["Scheduled"]);
        Assert.Equal(0, Chips(panel)["Published"]);
        Assert.Contains("Scheduled · ", panel);
        Assert.Contains("<code>/blog/new-season</code>", panel);                 // not on the site: no link

        Assert.Equal(HttpStatusCode.Redirect,
            (await InfoSaveAsync(content, id, ("PublicationDate", BlogRules.DateInput(DateTime.UtcNow.AddDays(-2))))).StatusCode);
        Assert.True(Visible(f, "new-season"));
        Assert.True(InList(f, "new-season"));
        Assert.Equal(1, Chips(await content.GetStringAsync("/admin/blog"))["Published"]);

        // Invalid dates.
        foreach (var (input, message) in new[]
                 {
                     (BlogRules.DateInput(DateTime.UtcNow.AddDays(800)), "The publication date can be at most two years ahead."),
                     ("1999-12-31T10:00", "The publication date cannot be before the year 2000."),
                     ("yesterday", "The publication date could not be read"),
                 })
        {
            var r = await InfoSaveAsync(content, id, ("PublicationDate", input));
            Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
            Assert.Contains(message, WebUtility.HtmlDecode(await r.Content.ReadAsStringAsync()));
        }
    }

    [Fact]
    public async Task Moving_the_date_of_a_published_post_forward_says_scheduled_and_author_and_summary_become_plain_text()
    {
        var (f, _, content, _) = await SetupAsync();
        using var _ = f;
        var id = await NewPostAsync(content, "Date attempt", "date-attempt");
        await PublishAsync(content, id);
        Assert.True(Visible(f, "date-attempt"));

        var forward = DateTime.UtcNow.AddDays(3);
        var r = await InfoSaveAsync(content, id, ("PublicationDate", BlogRules.DateInput(forward)),
            ("Author", "  Jane\u0007   Doe "), ("Summary", "First line\r\n\r\n\r\nSecond line\u0001"));
        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
        var editor = await content.GetStringAsync(Address(id));
        Assert.Contains($"Post details saved. The publication date is in the future: the post stays off the site until {BlogRules.TimeText(Post(f, id).PublicationDate!.Value)} (scheduled publication).",
            WebUtility.HtmlDecode(editor));
        Assert.False(Visible(f, "date-attempt"));
        var s = Post(f, id);
        Assert.Equal(("Jane Doe", "First line\n\nSecond line"), (s.Author, s.Summary));

        Assert.Equal(HttpStatusCode.Redirect,
            (await InfoSaveAsync(content, id, ("PublicationDate", BlogRules.DateInput(DateTime.UtcNow.AddHours(-1))))).StatusCode);
        Assert.Contains("Post details saved. It is visible on the site right away.", await content.GetStringAsync(Address(id)));
        Assert.True(Visible(f, "date-attempt"));
    }

    [Fact]
    public async Task Changing_the_address_redirects_the_old_address_in_one_step_without_chains()
    {
        var (f, _, content, storefront) = await SetupAsync();
        using var _ = f;
        var id = await NewPostAsync(content, "Address attempt", "first-address");
        await PublishAsync(content, id);
        Assert.Equal(HttpStatusCode.Redirect, (await InfoSaveAsync(content, id, ("Slug", "second-address"))).StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, (await InfoSaveAsync(content, id, ("Slug", "last-address"))).StatusCode);

        foreach (var old in new[] { "/blog/first-address", "/blog/second-address" })
        {
            var r = await storefront.GetAsync(old);
            Assert.Equal(HttpStatusCode.MovedPermanently, r.StatusCode);
            Assert.Equal("/blog/last-address", r.Headers.Location!.OriginalString);
        }
        Assert.True(Visible(f, "last-address"));
        Assert.False(Visible(f, "first-address"));
        using var db = f.Db();
        var rows = db.Redirects.AsNoTracking().Where(x => x.OldPath.StartsWith("/blog/")).ToList();
        Assert.Equal(2, rows.Count);
        Assert.All(rows, x => Assert.Equal((RedirectSource.SlugChange, "/blog/last-address", true), (x.Source, x.NewPath, x.Active)));

        // The address of another post or page cannot be used.
        var second = await NewPostAsync(content, "Second", "second-post");
        var red = await InfoSaveAsync(content, second, ("Slug", "last-address"));
        Assert.Equal(HttpStatusCode.BadRequest, red.StatusCode);
        Assert.Contains("The address \"last-address\" is already used by another blog post or page.", WebUtility.HtmlDecode(await red.Content.ReadAsStringAsync()));
    }

    [Fact]
    public async Task The_summary_cover_and_date_of_a_published_post_cannot_be_emptied()
    {
        var (f, _, content, _) = await SetupAsync();
        using var _ = f;
        var id = await NewPostAsync(content, "Maintenance suggestions", "maintenance-suggestions");
        await PublishAsync(content, id, summary: "Caring for the fabric.");
        var before = Post(f, id);
        foreach (var (field, message) in new[]
                 {
                     ("Summary", "The summary of a published post cannot be emptied."),
                     ("CoverImage", "The cover image of a published post cannot be emptied."),
                     ("PublicationDate", "The publication date of a published post cannot be emptied; choose a date."),
                 })
        {
            var r = await InfoSaveAsync(content, id, (field, ""), ("Title", "Must not change"));
            Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
            Assert.Contains(message, WebUtility.HtmlDecode(await r.Content.ReadAsStringAsync()));
        }
        var after = Post(f, id);
        Assert.Equal((before.Title, before.Summary, before.CoverImage, before.PublicationDate, before.UpdateDate),
            (after.Title, after.Summary, after.CoverImage, after.PublicationDate, after.UpdateDate));

        // Limits and an invalid cover.
        foreach (var (field, value, message) in new[]
                 {
                     ("Summary", new string('x', 301), "The summary can have at most 300 characters."),
                     ("Author", new string('y', 81), "The author name can have at most 80 characters."),
                     ("CoverImage", "https://example.com/cover.jpg", "The cover image must be an image inside the site"),
                 })
        {
            var r = await InfoSaveAsync(content, id, (field, value));
            Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
            Assert.Contains(message, WebUtility.HtmlDecode(await r.Content.ReadAsStringAsync()));
        }
    }

    [Fact]
    public async Task A_deactivated_post_returns_404_and_leaves_the_list_and_feed_and_returns_when_reactivated()
    {
        var (f, _, content, _) = await SetupAsync();
        using var _ = f;
        var id = await NewPostAsync(content, "Inactive attempt", "inactive-attempt");
        await PublishAsync(content, id);
        Assert.True(OnMap(f, "inactive-attempt"));

        async Task<HttpResponseMessage> StatusAsync(bool active) =>
            await Panel.SendAsync(content, "/admin/blog", [new("Version", Post(f, id).UpdateDate.Ticks.ToString(CultureInfo.InvariantCulture))],
                $"/admin/blog?handler=Status&pageId={id}&active={(active ? "true" : "false")}");

        Assert.Equal(HttpStatusCode.Redirect, (await StatusAsync(false)).StatusCode);
        Assert.False(Post(f, id).Active);
        Assert.False(Visible(f, "inactive-attempt"));
        Assert.False(InList(f, "inactive-attempt"));
        Assert.False(OnMap(f, "inactive-attempt"));
        var panel = await content.GetStringAsync("/admin/blog");
        Assert.Equal(1, Chips(panel)["Inactive"]);
        Assert.Contains("The post was deactivated: it now returns 404 on the site.", panel);

        // A redirect was added from the panel on the address while it was inactive: it is closed when the post is reactivated (so it does not take precedence over the post).
        using (var db = f.Db())
        {
            db.Redirects.Add(new Redirect { OldPath = "/blog/inactive-attempt", NewPath = "/products", Source = RedirectSource.Manual });
            db.SaveChanges();
        }
        Assert.Equal(HttpStatusCode.Redirect, (await StatusAsync(true)).StatusCode);
        Assert.True(Post(f, id).Active);
        using (var db = f.Db()) Assert.False(db.Redirects.Single(x => x.OldPath == "/blog/inactive-attempt").Active);
        Assert.True(Visible(f, "inactive-attempt"));
        Assert.True(InList(f, "inactive-attempt"));

        // A page that is not a blog post cannot be deactivated from this screen.
        int home;
        using (var db = f.Db()) home = db.Pages.Single(x => x.Key == "home").Id;
        var red = await Panel.SendAsync(content, "/admin/blog", [new("Version", "0")], $"/admin/blog?handler=Status&pageId={home}&active=false");
        Assert.Equal(HttpStatusCode.NotFound, red.StatusCode);
    }

    [Fact]
    public async Task Related_products_are_rendered_at_the_end_of_the_post_and_a_product_not_on_the_storefront_is_skipped()
    {
        var (f, _, content, _) = await SetupAsync();
        using var _ = f;
        var products = f.Services.GetRequiredService<Catalog>().Products.Take(2).ToList();
        Assert.Equal(2, products.Count);
        var (visible, inactive) = (products[0], products[1]);
        using (var db = f.Db())
        {
            db.Products.Single(x => x.Id == inactive.Id).Active = false;
            db.SaveChanges();
            BlogHelper.PostAdd(db, "related-attempt", "Related attempt", DateTime.UtcNow.AddHours(-1), contentHtml: "<p>" + Text + "</p>",
                relatedBefore: true, relatedProducts: [visible.Id, inactive.Id]);
        }
        var post = Content(f).BlogText("related-attempt");
        Assert.NotNull(post);
        var related = post.Sections.Single(b => b["type"]!.GetValue<string>() == "related_products");
        Assert.Equal(new[] { visible.Id, inactive.Id }.Select(i => i.ToString(CultureInfo.InvariantCulture)).Order(),
            related["fields"]!["products"]!.AsArray().Select(x => x!.ToString()).Order());                               // the post keeps both products
        Assert.DoesNotContain(f.Services.GetRequiredService<Catalog>().Products, u => u.Id == inactive.Id);                // the inactive product is not in the storefront catalog, so it is not rendered
        Assert.Contains(f.Services.GetRequiredService<Catalog>().Products, u => u.Id == visible.Id);

        // The Related products section cannot be used on a free page.
        var r = await Panel.SendAsync(content, "/admin/pages",
            [new("New.Type", "free"), new("New.Title", "Free"), new("New.Slug", "free-attempt"), new("New.Template", "empty")],
            "/admin/pages?handler=New");
        var pageId = int.Parse(Regex.Match(Panel.Path(r)!, @"/admin/page/(\d+)").Groups[1].Value, CultureInfo.InvariantCulture);
        var fields = Fields(await content.GetStringAsync(Address(pageId)));
        fields.Add(new("Order", "related1"));
        fields.Add(new("b:related1:type", "related_products"));
        fields.Add(new("b:related1:l:products", "1"));
        fields.Add(new("b:related1:a:products", visible.Id.ToString(CultureInfo.InvariantCulture)));
        r = await SendAsync(content, pageId, "Draft", fields);
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        Assert.Contains("A Related products section cannot be used on this page type.", WebUtility.HtmlDecode(await r.Content.ReadAsStringAsync()));
    }

    [Fact]
    public async Task Preview_renders_a_blog_post_with_the_post_layout_and_noindex()
    {
        var (f, _, content, _) = await SetupAsync();
        using var _ = f;
        int id;
        using (var db = f.Db()) id = BlogHelper.PostAdd(db, "preview-text", "Preview text", null, author: "John Smith", published: false);
        var r = await content.GetAsync($"/admin/preview/page/{id}?handler=Storefront");
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.Equal("noindex, nofollow", r.Headers.GetValues("X-Robots-Tag").Single());
        var html = await r.Content.ReadAsStringAsync();
        Assert.Contains("Preview text", html);
        Assert.Matches("<meta name=\"robots\" content=\"noindex", html);
        Assert.DoesNotContain("application/ld+json", html);

        var anonymous = await f.Client().GetAsync($"/admin/preview/page/{id}?handler=Storefront");
        Assert.Equal(HttpStatusCode.Redirect, anonymous.StatusCode);
    }

    // --- List: filters, search, pagination ----------------------------------------------------------------------------------------

    [Fact]
    public async Task Status_filters_search_and_pagination()
    {
        var (f, _, content, _) = await SetupAsync();
        using var _ = f;
        var now = DateTime.UtcNow;
        using (var db = f.Db())
        {
            for (var i = 0; i < 30; i++) BlogHelper.PostAdd(db, $"published-{i}", $"Published post {i}", now.AddDays(-i - 1));
            for (var i = 0; i < 5; i++)
            {
                var id = BlogHelper.PostAdd(db, $"drafted-{i}", $"Post with draft {i}", now.AddDays(-40 - i));
                var s = db.Pages.Single(x => x.Id == id);
                s.DraftVersionId = s.PublishedVersionId;
                db.SaveChanges();
            }
            for (var i = 0; i < 10; i++) BlogHelper.PostAdd(db, $"scheduled-{i}", $"Scheduled post {i}", now.AddDays(i + 1));
            for (var i = 0; i < 10; i++) BlogHelper.PostAdd(db, $"draft-{i}", i == 0 ? "Ergonomics draft" : $"Draft post {i}", null, published: false);
            for (var i = 0; i < 5; i++) BlogHelper.PostAdd(db, $"inactive-{i}", $"Inactive post {i}", now.AddDays(-50 - i), active: false);
        }

        var html = await content.GetStringAsync("/admin/blog");
        var chips = Chips(html);
        Assert.Equal((60, 35, 10, 10, 5, 5),
            (chips["All"], chips["Published"], chips["Scheduled"], chips["Not published"], chips["Has draft"], chips["Inactive"]));
        Assert.Equal(50, RowCount(html));
        // Unpublished posts first, then by publication date, newest first (the furthest scheduled post comes first).
        var titles = Regex.Matches(html, "<td data-label=\"Post\"><a class=\"p-link\" href=\"/admin/page/\\d+\"><b>([^<]+)</b>").Select(m => m.Groups[1].Value).ToList();
        Assert.All(titles.Take(10), b => Assert.Matches("^(Draft post \\d|Ergonomics draft)$", b));
        Assert.Equal("Scheduled post 9", titles[10]);
        Assert.Equal("Published post 0", titles[20]);
        var second = await content.GetStringAsync("/admin/blog?page=2");
        Assert.Equal(10, RowCount(second));
        Assert.Contains("51–60 / 60", second);

        Assert.Equal(10, RowCount(await content.GetStringAsync("/admin/blog?status=scheduled")));
        Assert.Equal(5, RowCount(await content.GetStringAsync("/admin/blog?status=inactive")));
        Assert.Equal(5, RowCount(await content.GetStringAsync("/admin/blog?status=change")));
        Assert.Equal(35, RowCount(await content.GetStringAsync("/admin/blog?status=published")));
        var search = await content.GetStringAsync("/admin/blog?q=ergonomics");
        Assert.Equal(1, RowCount(search));
        Assert.Equal(1, Chips(search)["All"]);
        Assert.Equal(5, RowCount(await content.GetStringAsync("/admin/blog?q=inactive-")));      // also searches the address
        var empty = await content.GetStringAsync("/admin/blog?q=no-such-post");
        Assert.Contains("No posts match this filter.", empty);
    }

    [Fact]
    public void Blog_screen_and_guide_articles_have_no_long_dashes()
    {
        var root = Path.Combine(RepoRoot.Root(), "src", "CommerceBackend.Web");
        foreach (var path in new[] { Path.Combine(root, "Pages", "Admin", "Blog.cshtml"), Path.Combine(root, "Guide", "blog.md"), Path.Combine(root, "Guide", "blog-post.md") })
            Assert.DoesNotMatch("[—–]", File.ReadAllText(path));
    }

    // --- Permissions ----------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Sales_role_cannot_open_the_blog_screen_and_a_post_without_a_token_is_rejected()
    {
        var (f, _, content, _) = await SetupAsync();
        using var _ = f;
        await Panel.StaffAddAsync(f, "order@example.com", Panel.Password, AppRoles.Order);
        var order = await Panel.LogInAsync(f, "order@example.com");
        Assert.Equal(HttpStatusCode.Forbidden, (await order.GetAsync("/admin/blog")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await order.PostAsync("/admin/blog?handler=New",
            new FormUrlEncodedContent([new("New.Title", "Unauthorized")]))).StatusCode);

        var previous = PageCount(f);
        var tokenless = await content.PostAsync("/admin/blog?handler=New", new FormUrlEncodedContent([new("New.Title", "Tokenless")]));
        Assert.Equal(HttpStatusCode.BadRequest, tokenless.StatusCode);
        Assert.Equal(previous, PageCount(f));
    }
}
