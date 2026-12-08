using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using CommerceBackend.Tests.Infrastructure;
using CommerceBackend.Web.Infrastructure.Content;
using CommerceBackend.Web.Data;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using CommerceBackend.Web.Infrastructure.Panel;
using static CommerceBackend.Tests.Infrastructure.EditorForm;

namespace CommerceBackend.Tests;

/// <summary>
/// Legal texts: publishing adds a new row (update and delete are rejected in the data layer), a future effective date (the storefront
/// shows the old version until then), row difference, placeholders, permission, concurrency.
/// </summary>
public class LegalTextPanelTests
{
    static async Task<(CommerceFactory F, HttpClient Admin, HttpClient Storefront)> SetupAsync()
    {
        var f = Panel.Factory();
        await Panel.StaffAddAsync(f, "admin@example.com", Panel.Password, AppRoles.Admin);
        return (f, await Panel.LogInAsync(f, "admin@example.com"), f.Client());
    }

    const string SitePage = "/admin/legal";

    static StorefrontContent Storefront(CommerceFactory f) => f.Services.GetRequiredService<StorefrontContent>();

    static async Task<List<KeyValuePair<string, string>>> FormAsync(HttpClient c, string type) =>
        Fields(await c.GetStringAsync($"{SitePage}?type={type}"), "legal-form");

    static Task<HttpResponseMessage> PostAsync(HttpClient c, string type, string operatorValue, List<KeyValuePair<string, string>> fields) =>
        Panel.SendAsync(c, $"{SitePage}?type={type}", fields, $"{SitePage}?handler={operatorValue}&type={type}");

    static async Task NewVersionAsync(HttpClient c, string type)
    {
        var r = await Panel.SendAsync(c, $"{SitePage}?type={type}", [], $"{SitePage}?handler=NewVersion&type={type}");
        Assert.True(r.StatusCode == HttpStatusCode.Redirect, $"The new version could not be opened: {(int)r.StatusCode}");
    }

    static void SettingWrite(CommerceFactory f, params (string Key, string Value)[] settings)
    {
        using var db = f.Db();
        foreach (var (a, d) in settings)
        {
            var row = db.Settings.SingleOrDefault(x => x.Key == a);
            if (row is null) db.Settings.Add(new Setting { Key = a, Value = d });
            else row.Value = d;
        }
        db.SaveChanges();
    }

    static List<LegalText> Versions(CommerceFactory f, LegalTextType type)
    {
        using var db = f.Db();
        return db.LegalTexts.AsNoTracking().Where(x => x.Type == type).OrderBy(x => x.Version).ToList();
    }

    /// <summary>Opens the first version, fills it in and publishes it.</summary>
    static async Task<HttpResponseMessage> PublishAsync(HttpClient c, string type, string title, string content, string? effective = null)
    {
        var fields = await FormAsync(c, type);
        Change(fields, "Form.Title", title);
        Change(fields, "Form.Content", content);
        if (effective is not null) Change(fields, "Form.Effective", effective);
        return await PostAsync(c, type, "Publish", fields);
    }

    // --- List, permission ----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task List_shows_all_types_has_no_draft_band_only_admin_can_open_it_and_post_without_token_is_rejected()
    {
        var (f, admin, _) = await SetupAsync();
        using var _ = f;
        await Panel.StaffAddAsync(f, "content@example.com", Panel.Password, AppRoles.Content);
        var content = await Panel.LogInAsync(f, "content@example.com");

        var html = await admin.GetStringAsync(SitePage);
        Assert.DoesNotContain("Draft band", html);
        foreach (var b in LegalTextInfo.All) Assert.Contains($"href=\"/admin/legal?type={b.Type}\"", html);
        Assert.Equal(LegalTextInfo.All.Count, Regex.Matches(html, "Not published</span>").Count);       // no text is published in the seed (the content is a legal decision)
        Assert.Contains("Published versions cannot be changed.", html);
        Assert.Contains("with the approval of the site owner and legal counsel", html);                               // cookie banner wording: decision pending

        Assert.Equal(HttpStatusCode.Forbidden, (await content.GetAsync(SitePage)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await content.PostAsync($"{SitePage}?handler=NewVersion&type=DataProtection", new FormUrlEncodedContent([]))).StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, (await Panel.Client(f).GetAsync(SitePage)).StatusCode);
        foreach (var operatorValue in new[] { "NewVersion", "Draft", "Publish", "Delete" })
            Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsync($"{SitePage}?handler={operatorValue}&type=DataProtection", new FormUrlEncodedContent([]))).StatusCode);   // tokenless
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync($"{SitePage}?type=None")).StatusCode);
        Assert.Empty(Versions(f, LegalTextType.DataProtection));
    }

    // --- First version, placeholder, publication -----------------------------------------------------------------------------------------

    [Fact]
    public async Task First_version_opens_as_a_draft_text_with_empty_placeholders_cannot_be_published_once_filled_it_is_published_as_a_new_row()
    {
        var (f, admin, _) = await SetupAsync();
        using var _f = f;
        Assert.Null(Storefront(f).LegalEnabled(LegalTextType.DataProtection));                                // no version in effect

        await NewVersionAsync(admin, "DataProtection");
        var firstHtml = await admin.GetStringAsync($"{SitePage}?type=DataProtection");                        // the PRG notification is visible in this request
        Assert.Contains("A draft of the first version was opened", firstHtml);
        var fields = Fields(firstHtml, "legal-form");
        Assert.Equal("Personal data protection notice", Take(fields, "Form.Title"));                       // the title comes from the type name
        Assert.Equal("", Take(fields, "Form.Content"));
        // While a draft exists, "new version" does not open a second draft.
        var second = await Panel.SendAsync(admin, $"{SitePage}?type=DataProtection", [], $"{SitePage}?handler=NewVersion&type=DataProtection");
        Assert.Equal(HttpStatusCode.BadRequest, second.StatusCode);

        // Empty text, an unknown placeholder and an empty placeholder cannot be published; an unknown one cannot even be saved.
        var r = await PublishAsync(admin, "DataProtection", "Data protection", "");
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        Assert.Contains("The text is empty; it cannot be published.", await r.Content.ReadAsStringAsync());
        r = await PublishAsync(admin, "DataProtection", "Data protection", "<p>Data controller {NoSuchName}.</p>");
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        Assert.Contains("Unknown placeholder: {NoSuchName}.", await r.Content.ReadAsStringAsync());
        r = await PublishAsync(admin, "DataProtection", "Data protection", "<p>Data controller {CompanyLegalName}, address {Address}.</p>");
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        var html = await r.Content.ReadAsStringAsync();
        Assert.Contains("Cannot publish: these placeholders are empty in Settings: {CompanyLegalName}, {Address}.", WebUtility.HtmlDecode(html));
        Assert.Contains("Data controller {CompanyLegalName}", html);                               // what was typed is kept
        Assert.Empty(Versions(f, LegalTextType.DataProtection));

        SettingWrite(f, ("CompanyLegalName", "Example Furniture Co."), ("Address", "1 Example Street, Example City"));
        r = await PublishAsync(admin, "DataProtection", "Personal data protection notice", "<h2>Data controller</h2><p>{CompanyLegalName}, {Address}.</p><ul><li>One</li><li>Two</li></ul><script>alert(1)</script>");
        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);

        var s = Versions(f, LegalTextType.DataProtection).Single();
        Assert.Equal(1, s.Version);
        Assert.StartsWith("admin@example.com", s.Performer);                                    // filled in by the data layer
        Assert.True(s.EffectiveDate <= DateTime.UtcNow.AddMinutes(1));
        Assert.DoesNotContain("script", s.Content, StringComparison.OrdinalIgnoreCase);       // the stored text is clean
        using (var db = f.Db()) Assert.Empty(db.LegalTextDrafts);                      // the draft is gone

        // Version in effect: placeholders resolved, script removed.
        var enabled = Storefront(f).LegalEnabled(LegalTextType.DataProtection);
        Assert.NotNull(enabled);
        Assert.Equal("Personal data protection notice", enabled.Title);
        var v = Storefront(f).LegalHtml(enabled.Content);
        Assert.Contains("Example Furniture Co., 1 Example Street, Example City.", v);
        Assert.DoesNotContain("alert(1)", v);

        // Publication notice.
        var panel = await admin.GetStringAsync($"{SitePage}?type=DataProtection");
        Assert.Contains(" published.", panel);
        Assert.Contains("It is in effect now; the storefront shows this text immediately.", panel);
        Assert.Single(Versions(f, LegalTextType.DataProtection));

        // A published row cannot be changed or deleted (data layer).
        using var d = f.Db();
        var row = d.LegalTexts.Single(x => x.Type == LegalTextType.DataProtection);
        row.Content = "changed";
        Assert.Throws<InvalidOperationException>(() => d.SaveChanges());
        d.ChangeTracker.Clear();
        d.LegalTexts.Remove(d.LegalTexts.Single(x => x.Type == LegalTextType.DataProtection));
        Assert.Throws<InvalidOperationException>(() => d.SaveChanges());
    }

    [Fact]
    public async Task First_publication_switches_off_the_panel_redirect_on_the_address_so_the_text_does_not_stay_behind_a_redirect()
    {
        var (f, admin, storefront) = await SetupAsync();
        using var _ = f;
        SettingWrite(f, ("CompanyLegalName", "Example Furniture Co."));
        using (var db = f.Db())
        {
            // An employee set up a redirect for /data-protection/, which is not published yet (an unpublished address is not shadowed, so it is accepted).
            db.Redirects.Add(new Redirect { OldPath = "/data-protection", NewPath = "/contact", Code = 301, Source = RedirectSource.Manual });
            db.SaveChanges();
        }
        Assert.Equal(HttpStatusCode.MovedPermanently, (await storefront.GetAsync("/data-protection/")).StatusCode);

        await NewVersionAsync(admin, "DataProtection");
        Assert.Equal(HttpStatusCode.Redirect, (await PublishAsync(admin, "DataProtection", "Personal data protection notice", "<p>{CompanyLegalName} is the data controller.</p>")).StatusCode);

        Assert.NotEqual(HttpStatusCode.MovedPermanently, (await storefront.GetAsync("/data-protection/")).StatusCode);   // the redirect no longer takes precedence over the text
        var enabled = Storefront(f).LegalEnabled(LegalTextType.DataProtection);
        Assert.NotNull(enabled);
        Assert.Contains("Example Furniture Co. is the data controller.", Storefront(f).LegalHtml(enabled.Content));
        using var d = f.Db();
        Assert.False(d.Redirects.AsNoTracking().Single(x => x.OldPath == "/data-protection").Active);          // not deleted, switched off
    }

    [Fact]
    public async Task First_publication_is_rejected_when_an_approved_mapping_row_is_active_on_the_legal_address()
    {
        var (f, admin, storefront) = await SetupAsync();
        using var _ = f;
        using (var db = f.Db())
        {
            db.Redirects.Add(new Redirect { OldPath = "/data-protection", NewPath = "/contact", Code = 301, Source = RedirectSource.Wayback });
            db.SaveChanges();
        }
        await NewVersionAsync(admin, "DataProtection");
        var r = await PublishAsync(admin, "DataProtection", "Personal data protection notice", "<p>Text.</p>");
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        Assert.Matches(@"/data-protection.*#\d+", WebUtility.HtmlDecode(await r.Content.ReadAsStringAsync()));
        Assert.Empty(Versions(f, LegalTextType.DataProtection));                                      // no version was written
        using (var db = f.Db()) Assert.NotEmpty(db.LegalTextDrafts);                    // the draft stays, what the user typed is not lost
        Assert.Equal(HttpStatusCode.MovedPermanently, (await storefront.GetAsync("/data-protection/")).StatusCode);
    }

    [Fact]
    public async Task After_publishing_an_emptied_setting_is_written_as_unspecified_a_menu_target_shows_once_a_version_is_in_effect()
    {
        var (f, admin, _) = await SetupAsync();
        using var _f = f;
        SettingWrite(f, ("Address", "1 Example Street"));
        await NewVersionAsync(admin, "Refund");
        Assert.Equal(HttpStatusCode.Redirect, (await PublishAsync(admin, "Refund", "Cancel and Refund", "<p>Address: {Address}</p>")).StatusCode);
        var refund = Storefront(f).LegalEnabled(LegalTextType.Refund)!;
        Assert.Contains("Address: 1 Example Street", Storefront(f).LegalHtml(refund.Content));
        SettingWrite(f, ("Address", ""));
        Assert.Matches(@"Address: \[[^\]]+\]", Storefront(f).LegalHtml(refund.Content));         // a placeholder text is written instead of a half sentence

        // Menu target "Legal text": visible if a version is in effect, hidden if not.
        var menu = Fields(await admin.GetStringAsync("/admin/menus"), "menu-Legal");
        Add(menu, "m:Legal:s", "n1");
        Add(menu, "m:Legal:o:n1:level", "1"); Add(menu, "m:Legal:o:n1:label", "Refund"); Add(menu, "m:Legal:o:n1:targetType", "LegalText");
        Add(menu, "m:Legal:o:n1:legal", ((int)LegalTextType.Refund).ToString()); Add(menu, "m:Legal:o:n1:active", "1");
        Add(menu, "m:Legal:s", "n2");
        Add(menu, "m:Legal:o:n2:level", "1"); Add(menu, "m:Legal:o:n2:label", "Data protection"); Add(menu, "m:Legal:o:n2:targetType", "LegalText");
        Add(menu, "m:Legal:o:n2:legal", ((int)LegalTextType.DataProtection).ToString()); Add(menu, "m:Legal:o:n2:active", "1");
        Assert.Equal(HttpStatusCode.Redirect, (await Panel.SendAsync(admin, "/admin/menus", menu, "/admin/menus?handler=Save&position=Legal")).StatusCode);
        var legal = Storefront(f).Menu(MenuPosition.Legal).Links;
        Assert.Equal(["Refund"], legal.Select(x => x.Label));                                  // the data protection notice has no version in effect: hidden
        Assert.Equal("/cancel-and-refund-conditions/", legal.Single().Address);
    }

    [Fact]
    public async Task With_several_published_versions_the_latest_in_effect_is_active_and_the_panel_says_effective()
    {
        var (f, admin, _) = await SetupAsync();
        using var _f = f;
        SettingWrite(f, ("CompanyLegalName", "Example Furniture Co."));
        await NewVersionAsync(admin, "DataProtection");
        Assert.Equal(HttpStatusCode.Redirect, (await PublishAsync(admin, "DataProtection", "Personal data protection notice", "<p>{CompanyLegalName} first text.</p>")).StatusCode);
        await NewVersionAsync(admin, "DataProtection");
        Assert.Equal(HttpStatusCode.Redirect, (await PublishAsync(admin, "DataProtection", "Personal data protection notice", "<p>{CompanyLegalName} second text.</p>")).StatusCode);
        Assert.Equal([1, 2], Versions(f, LegalTextType.DataProtection).Select(x => x.Version));

        var enabled = Storefront(f).LegalEnabled(LegalTextType.DataProtection)!;
        Assert.Equal(2, enabled.Version);                                                          // the latest version in effect
        Assert.Contains("second text.", Storefront(f).LegalHtml(enabled.Content));

        Assert.Contains("Effective", await admin.GetStringAsync($"{SitePage}?type=DataProtection"));
    }

    // --- New version, difference, future effective date -----------------------------------------------------------------------------------

    [Fact]
    public async Task New_version_copies_the_previous_text_and_shows_the_difference_until_a_future_effective_date_the_storefront_shows_the_old_version()
    {
        var (f, admin, _) = await SetupAsync();
        using var _f = f;
        await NewVersionAsync(admin, "Cookie");
        await PublishAsync(admin, "Cookie", "Cookie Policy", "<p>First row.</p><p>Second row.</p><p>Third row.</p>");
        Assert.Contains("First row.", Storefront(f).LegalEnabled(LegalTextType.Cookie)!.Content);

        await NewVersionAsync(admin, "Cookie");
        var copyHtml = await admin.GetStringAsync($"{SitePage}?type=Cookie");
        Assert.Contains("The text was copied to a draft", copyHtml);
        var fields = Fields(copyHtml, "legal-form");
        Assert.Equal("<p>First row.</p><p>Second row.</p><p>Third row.</p>", Take(fields, "Form.Content"));   // copied
        Change(fields, "Form.Content", "<p>First row.</p><p>Second row changed.</p><p>Third row.</p><p>Fourth row.</p>");
        Assert.Equal(HttpStatusCode.Redirect, (await PostAsync(admin, "Cookie", "Draft", fields)).StatusCode);

        var panel = await admin.GetStringAsync($"{SitePage}?type=Cookie");
        Assert.DoesNotContain("p-difference", panel);
        Assert.DoesNotContain("Fourth", Storefront(f).LegalEnabled(LegalTextType.Cookie)!.Content);   // a draft does not change the text in effect

        // Effective date: a past date and one too far ahead are rejected; a future date is published and the storefront shows the old version.
        fields = await FormAsync(admin, "Cookie");
        string Local(DateTime utc) => CommerceBackend.Web.Shared.Clock.TurkeyClock(utc).ToString("yyyy-MM-dd'T'HH:mm", CultureInfo.InvariantCulture);
        foreach (var (date, message) in new[] { (Local(DateTime.UtcNow.AddDays(-2)), "cannot be in the past"), (Local(DateTime.UtcNow.AddDays(900)), "two years"), ("tomorrow", "could not be read") })
        {
            Change(fields, "Form.Effective", date);
            var r = await PostAsync(admin, "Cookie", "Publish", fields);
            Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
            Assert.Contains(message, await r.Content.ReadAsStringAsync());
        }
        Assert.Single(Versions(f, LegalTextType.Cookie));
        var forward = DateTime.UtcNow.AddDays(10);
        Change(fields, "Form.Effective", Local(forward));
        Assert.Equal(HttpStatusCode.Redirect, (await PostAsync(admin, "Cookie", "Publish", fields)).StatusCode);

        var versions = Versions(f, LegalTextType.Cookie);
        Assert.Equal([1, 2], versions.Select(x => x.Version));
        Assert.True(versions[1].EffectiveDate > DateTime.UtcNow.AddDays(9));
        var v = Storefront(f).LegalEnabled(LegalTextType.Cookie)!;
        Assert.Equal(1, v.Version);                                                             // the old version is still in effect
        Assert.Contains("Second row.", v.Content);
        Assert.DoesNotContain("Fourth", v.Content);
        var list = await admin.GetStringAsync($"{SitePage}?type=Cookie");
        Assert.Contains("Scheduled:", list);
        Assert.Contains("Effective", list);
        Assert.Contains(" published.", list);
        Assert.Contains("Until then the storefront shows the previous version.", list);

        // A new version cannot be published for a date before the scheduled version.
        await NewVersionAsync(admin, "Cookie");
        var a3 = await FormAsync(admin, "Cookie");
        Change(a3, "Form.Content", "<p>Third version.</p>");
        var r3 = await PostAsync(admin, "Cookie", "Publish", a3);
        Assert.Equal(HttpStatusCode.BadRequest, r3.StatusCode);
        Assert.Contains("the effective date of the new version must be after it", await r3.Content.ReadAsStringAsync());

    }

    [Fact]
    public async Task When_the_effective_date_arrives_the_storefront_switches_to_the_new_version_by_itself_without_a_cache_refresh()
    {
        var clock = new ManualClock();
        using var main = Panel.Factory();
        using var f = main.WithWebHostBuilder(b => b.ConfigureTestServices(s => s.AddSingleton<TimeProvider>(clock)));
        await Panel.StaffAddAsync(f, "admin@example.com", Panel.Password, AppRoles.Admin);
        var admin = await Panel.LogInAsync(f, "admin@example.com");
        var storefront = f.Services.GetRequiredService<StorefrontContent>();

        await NewVersionAsync(admin, "DeliveryTerms");
        await PublishAsync(admin, "DeliveryTerms", "Delivery Terms", "<p>Old delivery text.</p>");
        await NewVersionAsync(admin, "DeliveryTerms");
        var effective = CommerceBackend.Web.Shared.Clock.TurkeyClock(clock.GetUtcNow().UtcDateTime.AddMinutes(30)).ToString("yyyy-MM-dd'T'HH:mm", CultureInfo.InvariantCulture);
        Assert.Equal(HttpStatusCode.Redirect, (await PublishAsync(admin, "DeliveryTerms", "Delivery Terms", "<p>New delivery text.</p>", effective)).StatusCode);

        Assert.Contains("Old delivery text.", storefront.LegalEnabled(LegalTextType.DeliveryTerms)!.Content);
        clock.Forward(TimeSpan.FromMinutes(20));
        Assert.Contains("Old delivery text.", storefront.LegalEnabled(LegalTextType.DeliveryTerms)!.Content);
        clock.Forward(TimeSpan.FromMinutes(11));
        var newValue = storefront.LegalEnabled(LegalTextType.DeliveryTerms)!;
        Assert.Contains("New delivery text.", newValue.Content);
        Assert.DoesNotContain("Old delivery text.", newValue.Content);
    }

    // --- Draft: save, delete, conflict --------------------------------------------------------------------------------------------

    [Fact]
    public async Task Draft_is_saved_and_deleted_and_two_people_changing_the_same_draft_get_a_conflict_screen()
    {
        var (f, admin, _) = await SetupAsync();
        using var _ = f;
        await Panel.StaffAddAsync(f, "admin2@example.com", Panel.Password, AppRoles.Admin);
        var second = await Panel.LogInAsync(f, "admin2@example.com");
        await NewVersionAsync(admin, "MembershipAgreement");

        var a1 = await FormAsync(admin, "MembershipAgreement");
        var a2 = await FormAsync(second, "MembershipAgreement");
        Change(a1, "Form.Content", "<p>First text.</p>");
        Assert.Equal(HttpStatusCode.Redirect, (await PostAsync(admin, "MembershipAgreement", "Draft", a1)).StatusCode);
        Assert.Contains("Draft saved", await admin.GetStringAsync($"{SitePage}?type=MembershipAgreement"));
        using (var db = f.Db())
        {
            Assert.Equal("<p>First text.</p>", db.LegalTextDrafts.Single().Content);
            Assert.Empty(db.LegalTexts);                                                // a draft is not a publication
        }

        Change(a2, "Form.Content", "<p>Second text.</p>");
        var r = await PostAsync(second, "MembershipAgreement", "Draft", a2);
        Assert.Equal(HttpStatusCode.Conflict, r.StatusCode);
        var html = await r.Content.ReadAsStringAsync();
        Assert.Contains(PanelPageModel.ConflictMessage, html);
        Assert.Contains("Second text.", html);                                           // what was typed stays on the screen

        // Delete: published versions are not affected.
        var page = await admin.GetStringAsync($"{SitePage}?type=MembershipAgreement");
        var version = Take(Fields(page, "legal-form"), "Version")!;
        var deleteValue = await Panel.SendAsync(admin, $"{SitePage}?type=MembershipAgreement", [new("Version", version)], $"{SitePage}?handler=Delete&type=MembershipAgreement");
        Assert.Equal(HttpStatusCode.Redirect, deleteValue.StatusCode);
        using (var db = f.Db()) Assert.Empty(db.LegalTextDrafts);
        Assert.Contains("Draft deleted. Published versions were not affected.", await admin.GetStringAsync($"{SitePage}?type=MembershipAgreement"));
    }

    // --- Cookie banner ------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Cookie_page_shows_the_banner_text_and_the_legal_approval_note_and_leaves_the_banner_alone()
    {
        var (f, admin, _) = await SetupAsync();
        using var _f = f;
        string? band;
        using (var db = f.Db()) band = db.Settings.Single(x => x.Key == "CookieBannerText").Value;
        var html = await admin.GetStringAsync($"{SitePage}?type=Cookie");
        Assert.Contains("only if you give consent", html);                                     // the current wording is shown as it is
        Assert.Contains("with the approval of the site owner and legal counsel", html);
        Assert.Contains("/admin/settings#g-seo", html);
        using (var db = f.Db()) Assert.Equal(band, db.Settings.Single(x => x.Key == "CookieBannerText").Value);   // the page does not change the text by itself
        // No cookie card on the data protection page.
        Assert.DoesNotContain("<h2>Cookie banner</h2>", await admin.GetStringAsync($"{SitePage}?type=DataProtection"));
    }
}
