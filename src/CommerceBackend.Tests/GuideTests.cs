using System.Net;
using System.Reflection;
using System.Text.RegularExpressions;
using CommerceBackend.Tests.Infrastructure;
using CommerceBackend.Web.Infrastructure.Panel;
using Microsoft.Extensions.DependencyInjection;

namespace CommerceBackend.Tests;

/// <summary>
/// The in-panel guide: every panel page is linked to an existing article (a page without a link fails the test), articles live in the repository
/// and are embedded in the assembly; the panel layout has a Guide button at the bottom right, a menu button below 820 px and a confirmation dialog.
/// </summary>
public class GuideTests(PanelSessions o) : IClassFixture<PanelSessions>
{
    [Fact]
    public async Task Every_panel_page_is_linked_to_an_existing_guide_article()
    {
        var warehouse = o.F.Services.GetRequiredService<GuideStore>();
        var c = o.Client["admin"];
        foreach (var (page, template) in PermissionMatrixTests.PagePath)
        {
            var r = await c.GetAsync(o.Path(template));
            if (r.StatusCode == HttpStatusCode.Redirect) r = await c.GetAsync(Panel.Path(r));
            Assert.True(r.StatusCode == HttpStatusCode.OK, $"{page}: {(int)r.StatusCode}");
            var html = await r.Content.ReadAsStringAsync();
            var m = Regex.Match(html, "data-guide=\"([^\"]*)\"");
            Assert.True(m.Success, $"{page}: no Guide button");
            var item = warehouse.Find(m.Groups[1].Value);
            Assert.True(item is not null, $"{page}: no guide article ('{m.Groups[1].Value}')");
            Assert.Contains(item.Title, html); // the article comes with the page, the button opens it
            Assert.DoesNotContain("This screen has no guide article", html);
        }
    }

    [Fact]
    public void Every_panel_page_model_has_a_guide_attribute_linked_to_an_existing_article()
    {
        var warehouse = new GuideStore();
        var models = typeof(PanelPageModel).Assembly.GetTypes()
            .Where(t => !t.IsAbstract && typeof(PanelPageModel).IsAssignableFrom(t)).ToList();
        Assert.True(models.Count >= 16, $"{models.Count} panel models");
        foreach (var t in models)
        {
            var key = t.GetCustomAttribute<GuideAttribute>()?.Key;
            Assert.True(key is not null, $"{t.Name}: no [Guide]");
            Assert.True(warehouse.Find(key) is not null, $"{t.Name}: '{key}' no article");
        }
    }

    [Fact]
    public void Every_guide_file_in_the_repository_is_embedded_and_valid()
    {
        var files = Directory.GetFiles(Path.Combine(RepoRoot.Root(), "src", "CommerceBackend.Web", "Guide"), "*.md");
        var warehouse = new GuideStore();
        Assert.Equal(files.Length, warehouse.All.Count);
        foreach (var d in files)
        {
            var m = warehouse.Find(Path.GetFileNameWithoutExtension(d));
            Assert.True(m is not null, $"{Path.GetFileName(d)}: key must equal the file name");
            Assert.NotEmpty(m.Title);
            Assert.NotEmpty(m.Section);
            Assert.NotEmpty(m.Html);
        }
    }

    [Fact]
    public void The_article_format_is_checked_and_HTML_is_encoded()
    {
        Assert.Throws<InvalidOperationException>(() => GuideStore.Parse("a.md", "key: x\n"));
        Assert.Throws<InvalidOperationException>(() => GuideStore.Parse("a.md", "---\ntitle: X\nsection: Y\n---\ntext"));
        Assert.Throws<InvalidOperationException>(() => GuideStore.Parse("a.md", "---\nkey: x\ntitle: X\nsection: Y\n---\n"));
        Assert.Throws<InvalidOperationException>(() => new GuideStore(
        [
            ("a.md", "---\nkey: x\ntitle: X\nsection: Y\n---\none"),
            ("b.md", "---\nkey: x\ntitle: Z\nsection: Y\n---\ntwo"),
        ]));

        var m = GuideStore.Parse("a.md", "---\nkey: x\ntitle: Title\nsection: Products\nsynonyms: a, b ,c\n---\n" +
                                              "First **bold** <script>alert(1)</script>\nline\n\n- one\n- two");
        Assert.Equal(new[] { "a", "b", "c" }, m.Synonyms);
        Assert.Equal("<p>First <strong>bold</strong> &lt;script&gt;alert(1)&lt;/script&gt; line</p><ul><li>one</li><li>two</li></ul>", m.Html);
    }

    [Fact]
    public async Task The_panel_layout_has_a_menu_button_a_guide_button_a_confirmation_dialog_and_local_scripts()
    {
        var html = await o.Client["content"].GetStringAsync("/admin/products");
        Assert.Contains("class=\"p-icon p-menu-btn\" type=\"button\" aria-controls=\"p-side\" aria-expanded=\"false\"", html);
        Assert.Contains("<aside class=\"p-side\" id=\"p-side\"", html);
        Assert.Contains("data-guide-open", html);
        Assert.Contains("<dialog class=\"p-dialog\" id=\"p-confirmation\"", html);
        Assert.Matches("<script src=\"/js/panel[.?][^\"]*\" defer>", html);
        Assert.Matches("<script src=\"/js/panel-sort[.?][^\"]*\" defer>", html);
        Assert.DoesNotContain("onclick=", html); // scripts are in a local file, not inline

        var anonymous = o.Client["anonymous"];
        foreach (var file in new[] { "/js/panel.js", "/js/panel-sort.js", "/css/panel.css" })
            Assert.Equal(HttpStatusCode.OK, (await anonymous.GetAsync(file)).StatusCode);
    }

    [Fact]
    public void Panel_scripts_are_local_and_library_free_and_sorting_works_with_keyboard_and_buttons()
    {
        var root = Path.Combine(RepoRoot.Root(), "src", "CommerceBackend.Web", "wwwroot");
        var panel = File.ReadAllText(Path.Combine(root, "js", "panel.js"));
        var sort = File.ReadAllText(Path.Combine(root, "js", "panel-sort.js"));
        var css = File.ReadAllText(Path.Combine(root, "css", "panel.css"));
        foreach (var js in new[] { panel, sort })
        {
            Assert.DoesNotMatch("https?://", js);
            Assert.DoesNotContain("import ", js);
        }
        // Sorting: handle (mouse/finger), up/down buttons, arrow keys, screen reader announcement.
        foreach (var part in new[] { "data-sort-handle", "data-sort-up", "data-sort-down", "ArrowUp", "ArrowDown", "pointerdown", "aria-live", "sort:changed" })
            Assert.Contains(part, sort);
        // Below 820 px: the menu button is visible, the side menu opens from the left, tables turn into cards, and the handle does not scroll on touch.
        Assert.Contains(".p-menu-btn{display:grid}", css);
        Assert.Contains("body.p-menu-open .p-side{transform:none}", css);
        Assert.Contains(".p-table td[data-label]::before", css);
        Assert.Contains("touch-action:none", css);
    }
}
