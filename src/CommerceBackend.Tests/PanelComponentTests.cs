using System.Text.Encodings.Web;
using CommerceBackend.Tests.Infrastructure;
using CommerceBackend.Web.Infrastructure.Panel;
using CommerceBackend.Web.Data;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Razor.TagHelpers;

namespace CommerceBackend.Tests;

/// <summary>Panel components: real pagination, filter chip addresses, field help.</summary>
public class PanelComponentTests
{
    [Theory]
    [InlineData(0, 1)]
    [InlineData(1, 1)]
    [InlineData(3, 3)]
    [InlineData(99, 3)]
    public void The_page_number_is_clamped_to_the_range(int requested, int expected)
    {
        var b = new PageInfo(requested, 50, 123);
        Assert.Equal(3, b.PageCount);
        Assert.Equal(expected, b.SitePage);
    }

    [Fact]
    public void Page_range_and_numbers()
    {
        var b = new PageInfo(5, 50, 2042);
        Assert.Equal(41, b.PageCount);
        Assert.Equal((201, 250), (b.First, b.Last));
        Assert.Equal(new int?[] { 1, null, 3, 4, 5, 6, 7, null, 41 }, b.Numbers());
        var empty = new PageInfo(1, 50, 0);
        Assert.Equal((0, 0, 1), (empty.First, empty.Last, empty.PageCount));
        Assert.Equal(new int?[] { 1 }, empty.Numbers());
    }

    [Fact]
    public async Task A_paged_list_pages_in_the_database_and_reaches_the_whole_volume()
    {
        using var t = new TestDb();
        using (var db = t.New())
        {
            for (var i = 0; i < 123; i++) db.Redirects.Add(new Redirect { OldPath = $"/old-{i:000}", NewPath = "/products" });
            db.SaveChanges();
        }
        using var read = t.New();
        var query = read.Redirects.OrderBy(x => x.OldPath).Select(x => x.OldPath);
        var first = await PagedList<string>.CreateAsync(query, 1);
        var last = await PagedList<string>.CreateAsync(query, 3);
        var excessive = await PagedList<string>.CreateAsync(query, 50);
        Assert.Equal((50, 123, "/old-000"), (first.Items.Count, first.Info.Total, first.Items[0]));
        Assert.Equal((23, "/old-122"), (last.Items.Count, last.Items[^1]));
        Assert.Equal(last.Items, excessive.Items); // out of range: the last page
        Assert.Equal(PageInfo.MaxSize, (await PagedList<string>.CreateAsync(query, 1, 10_000)).Info.Size); // size limit
    }

    static HttpRequest Request(string path, string query)
    {
        var c = new DefaultHttpContext();
        c.Request.Path = path;
        c.Request.QueryString = new QueryString(query);
        return c.Request;
    }

    [Fact]
    public void Changing_a_filter_drops_the_page_and_changing_the_page_keeps_the_filter()
    {
        var r = Request("/admin/products", "?category=desks&page=3&q=kiva");
        Assert.Equal("/admin/products?category=desks&q=kiva&status=inactive", ListAddress.Change(r, "status", "inactive"));
        Assert.Equal("/admin/products?q=kiva", ListAddress.Change(r, "category", null));
        Assert.Equal("/admin/products?category=desks&q=kiva&page=5", ListAddress.SitePage(r, 5));
        Assert.Equal("/admin/products?category=desks&q=kiva", ListAddress.SitePage(r, 1));
    }

    [Fact]
    public void A_filter_chip_removes_the_filter_if_selected_and_applies_it_otherwise_and_the_All_chip_is_selected_without_a_parameter()
    {
        var r = Request("/admin/products", "?status=inactive&page=2");
        var all = ListAddress.Chip(r, "status", null, "All", 2042);
        var inactive = ListAddress.Chip(r, "status", "inactive", "Inactive", 12);
        var temporary = ListAddress.Chip(r, "status", "temporary", "Temporary");
        Assert.Equal(new FilterChip("All", "/admin/products", false, 2042), all);
        Assert.Equal(new FilterChip("Inactive", "/admin/products", true, 12), inactive);
        Assert.Equal(new FilterChip("Temporary", "/admin/products?status=temporary", false), temporary);
        Assert.True(ListAddress.Chip(Request("/admin/products", ""), "status", null, "All").Selected);
    }

    static (string Html, string? Describing, string? Id) FieldHelp(string? help, string? empty, string? id = "Form_Name", string? existingDescribing = null)
    {
        var features = new TagHelperAttributeList();
        if (id is not null) features.Add("id", id);
        if (existingDescribing is not null) features.Add("aria-describedby", existingDescribing);
        var output = new TagHelperOutput("input", features, (_, _) => Task.FromResult<TagHelperContent>(new DefaultTagHelperContent()));
        var context = new TagHelperContext("input", new TagHelperAttributeList(), new Dictionary<object, object>(), "u1");
        new FieldHelpTagHelper(HtmlEncoder.Default) { Help = help, Empty = empty }.Process(context, output);
        return (output.PostElement.GetContent(), output.Attributes["aria-describedby"]?.Value?.ToString(), output.Attributes["id"]?.Value?.ToString());
    }

    [Fact]
    public void Field_help_and_the_if_left_empty_note_are_linked_to_the_field()
    {
        var (html, describing, _) = FieldHelp("Shown as the title in Google.", "The product name <and> category are used.");
        Assert.Contains("<p class=\"p-hint\" id=\"Form_Name-help\">", html);
        Assert.Contains("<p class=\"p-hint p-hint--empty\" id=\"Form_Name-empty\"><b>If left empty:</b>", html);
        Assert.Contains("&lt;and&gt;", html); // encoded
        Assert.Equal("Form_Name-help Form_Name-empty", describing);

        var (_, extra, _) = FieldHelp(null, "Hidden on the site.", existingDescribing: "other");
        Assert.Equal("other Form_Name-empty", extra);

        var (anonymous, a2, id) = FieldHelp("Help", null, id: null);
        Assert.Equal("field-u1", id);
        Assert.Equal("field-u1-help", a2);
        Assert.Contains("id=\"field-u1-help\"", anonymous);
    }
}
