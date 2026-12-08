using System.Net;
using System.Text.RegularExpressions;
using CommerceBackend.Tests.Infrastructure;
using CommerceBackend.Web.Data;
using CommerceBackend.Web.Infrastructure.Content;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using CommerceBackend.Web.Infrastructure.Panel;

namespace CommerceBackend.Tests;

/// <summary>
/// Settings page: grouped form, field-by-field validation, writing only what changed, role separation (direct POST included),
/// IBAN protection (confirmation, e-mail queue to admins, cannot-be-undone warning), share image selection.
/// </summary>
public class SettingsPanelTests
{
    const string ValidIban = "TR33 0006 1005 1978 6457 8413 26";
    const string OtherIban = "GB82 WEST 1234 5698 7654 32";

    /// <summary>The form fields of a group on the page, ready to submit (hidden fields, versions, existing values).</summary>
    static List<KeyValuePair<string, string>> Fields(string html, string group)
    {
        var start = html.IndexOf($"id=\"g-{group}\"", StringComparison.Ordinal);
        Assert.True(start >= 0, $"No {group} group on the page");
        var formStart = html.IndexOf("<form", start, StringComparison.Ordinal);
        var formLast = html.IndexOf("</form>", formStart, StringComparison.Ordinal);
        var form = html[formStart..formLast];
        var list = new List<KeyValuePair<string, string>>();
        foreach (Match m in Regex.Matches(form, "<input[^>]*>"))
        {
            var name = Ozn(m.Value, "name");
            if (name is null || name == "__RequestVerificationToken") continue;
            list.Add(new(name, WebUtility.HtmlDecode(Ozn(m.Value, "value") ?? "")));
        }
        foreach (Match m in Regex.Matches(form, "<textarea[^>]*name=\"([^\"]+)\"[^>]*>(.*?)</textarea>", RegexOptions.Singleline))
            list.Add(new(m.Groups[1].Value, WebUtility.HtmlDecode(m.Groups[2].Value).TrimStart('\n', '\r')));
        return list;
    }

    static string? Ozn(string label, string name) => Regex.Match(label, $@"\b{name}=""([^""]*)""") is { Success: true } m ? m.Groups[1].Value : null;

    static List<KeyValuePair<string, string>> Change(List<KeyValuePair<string, string>> fields, params (string Key, string Value)[] change)
    {
        foreach (var (key, value) in change)
        {
            var name = $"Form.Value[{key}]";
            var i = fields.FindIndex(x => x.Key == name);
            Assert.True(i >= 0, $"No {name} in the form");
            fields[i] = new(name, value);
        }
        return fields;
    }

    static async Task<HttpResponseMessage> Send(HttpClient c, string group, params (string Key, string Value)[] change)
    {
        var page = await c.GetStringAsync("/admin/settings");
        return await SendAsync(c, Change(Fields(page, group), change));
    }

    static Task<HttpResponseMessage> SendAsync(HttpClient c, List<KeyValuePair<string, string>> fields) =>
        Panel.SendAsync(c, "/admin/settings", fields, "/admin/settings?handler=Save");

    /// <summary>The setting as the storefront reads it (read cache): verifies "visible on the site immediately" after a save.</summary>
    static string? StorefrontSetting(CommerceFactory f, string key) =>
        f.Services.GetRequiredService<SettingReader>().Text(key);

    static string? Setting(CommerceFactory f, string key)
    {
        using var db = f.Db();
        return db.Settings.AsNoTracking().SingleOrDefault(x => x.Key == key)?.Value;
    }

    /// <summary>Version stamps of the setting rows: they advance on a written row, and a new row is added to the list.</summary>
    static Dictionary<string, DateTime> Stamps(CommerceFactory f)
    {
        using var db = f.Db();
        return db.Settings.AsNoTracking().ToDictionary(x => x.Key, x => x.UpdateDate);
    }

    static async Task<(CommerceFactory F, HttpClient Admin, HttpClient Content)> SetupAsync(Dictionary<string, string?>? extra = null)
    {
        var f = Panel.Factory();
        foreach (var (k, v) in extra ?? []) f.Settings[k] = v;
        await Panel.StaffAddAsync(f, "admin@example.com", Panel.Password, AppRoles.Admin);
        await Panel.StaffAddAsync(f, "content@example.com", Panel.Password, AppRoles.Content);
        return (f, await Panel.LogInAsync(f, "admin@example.com"), await Panel.LogInAsync(f, "content@example.com"));
    }

    // --- Descriptions ------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Page_and_guide_say_the_contact_line_appears_in_the_footer_under_the_logo()
    {
        var (f, admin, _) = await SetupAsync();
        using var _ = f;
        var html = await admin.GetStringAsync("/admin/settings");
        Assert.Contains("The contact lines under the footer logo (address, phone, e-mail, work hours)", html, StringComparison.Ordinal);
        Assert.DoesNotContain("Legal details are not shown in the footer.", html, StringComparison.Ordinal);
        Assert.Contains("contact lines and social icons in the footer", html, StringComparison.Ordinal);
        Assert.DoesNotContain("(footer, Contact, search engine card)", html, StringComparison.Ordinal);
        Assert.DoesNotContain("Footer, Contact page and search engine card", html, StringComparison.Ordinal);

        var guide = File.ReadAllText(Path.Combine(RepoRoot.Root(), "src", "CommerceBackend.Web", "Guide", "settings.md"));
        Assert.Contains("shown as a single line under the footer logo", guide, StringComparison.Ordinal);
        Assert.DoesNotContain("legal details are not written in the footer", guide, StringComparison.Ordinal);
        Assert.DoesNotContain("shown as legal details on the contact page", guide, StringComparison.Ordinal);
        Assert.DoesNotContain("shown as legal details in the footer", guide, StringComparison.Ordinal);
        Assert.DoesNotContain("**Site texts:** the footer intro text", guide, StringComparison.Ordinal);
        Assert.Contains("intro text and VAT note fields are kept in the panel but not shown on the site", guide, StringComparison.Ordinal);
    }

    // --- Role separation ---------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Content_role_neither_sees_nor_writes_payment_commerce_and_notification_groups_admin_sees_all()
    {
        var (f, admin, content) = await SetupAsync();
        using var _ = f;

        var y = await admin.GetStringAsync("/admin/settings");
        foreach (var g in new[] { "contact", "social", "seo", "texts", "notification", "commerce", "payment" }) Assert.Contains($"id=\"g-{g}\"", y);
        Assert.Contains("Only Admin", y);

        var i = await content.GetStringAsync("/admin/settings");
        foreach (var g in new[] { "contact", "social", "seo", "texts" }) Assert.Contains($"id=\"g-{g}\"", i);
        foreach (var g in new[] { "notification", "commerce", "payment" }) Assert.DoesNotContain($"id=\"g-{g}\"", i);
        // No field, help text or badge of the group is on the page (except the general description in the guide window).
        foreach (var hidden in new[] { "Form.Value[Iban]", "Form.Value[ShippingFee]", "Form.Value[SystemWarningEmail]", "It is checked before saving",
                     "A single shipping fee per order", "Only Admin" })
            Assert.DoesNotContain(hidden, i);

        // Direct POST (sent even though the form cannot be seen): 403, nothing is written.
        var adminPage = await admin.GetStringAsync("/admin/settings");
        foreach (var (group, key, value) in new[] { ("payment", "Iban", ValidIban), ("commerce", "ShippingFee", "5000"), ("notification", "SystemWarningEmail", "x@y.com") })
        {
            var fields = Change(Fields(adminPage, group), (key, value));
            fields.Add(new("Confirmation", "yes"));
            var r = await SendAsync(content, fields);
            Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode);
            Assert.Equal(group == "commerce" ? "1000" : null, Setting(f, key));
        }
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(content, [new("Form.Group", "no-such-group")])).StatusCode);

        // Other handlers such as the share image picker are tied to a group too: Content can write the SEO group but not commerce.
        Assert.Equal(HttpStatusCode.Redirect, (await Send(content, "seo", ("SiteTitle", "New title"))).StatusCode);
        Assert.Equal("New title", Setting(f, "SiteTitle"));
        Assert.Equal(0, f.Db().EmailQueue.Count());
    }

    [Fact]
    public async Task Sales_role_cannot_open_the_settings_page_anonymous_is_redirected_to_login()
    {
        using var f = Panel.Factory();
        await Panel.StaffAddAsync(f, "order@example.com", Panel.Password, AppRoles.Order);
        var order = await Panel.LogInAsync(f, "order@example.com");
        Assert.Equal(HttpStatusCode.Forbidden, (await order.GetAsync("/admin/settings")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await order.PostAsync("/admin/settings?handler=Save", new FormUrlEncodedContent([]))).StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, (await Panel.Client(f).GetAsync("/admin/settings")).StatusCode);
    }

    [Fact]
    public async Task Post_without_token_is_rejected()
    {
        var (f, admin, _) = await SetupAsync();
        using var _ = f;
        var r = await admin.PostAsync("/admin/settings?handler=Save", new FormUrlEncodedContent([new("Form.Group", "contact"), new("Form.Value[Phone]", "0212 555 01 00")]));
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        Assert.Null(Setting(f, "Phone"));
    }

    // --- Saving, reflection on the storefront -------------------------------------------------------------------------------------------

    [Fact]
    public async Task Contact_group_is_saved_visible_on_the_storefront_immediately_only_changed_fields_are_written()
    {
        var (f, _, content) = await SetupAsync();
        using var _ = f;
        Assert.NotEqual("info@example.com", StorefrontSetting(f, "Email"));
        var before = Stamps(f);

        var r = await Send(content, "contact", ("Phone", "0212 555 01 00"), ("Email", "info@example.com"), ("Address", "1 Example Street\nExample City"));
        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
        Assert.Equal("/admin/settings#g-contact", Panel.Path(r));

        Assert.Equal("0212 555 01 00", Setting(f, "Phone"));
        Assert.Equal("info@example.com", Setting(f, "Email"));
        Assert.Equal("1 Example Street\nExample City", Setting(f, "Address"));
        Assert.Null(Setting(f, "CompanyLegalName"));                 // no row is created for an untouched empty field

        var page = await content.GetStringAsync("/admin/settings");                         // the PRG notification shows once
        Assert.Contains("3 settings saved. They are visible on the site immediately.", page);
        Assert.DoesNotContain("3 settings saved", await content.GetStringAsync("/admin/settings"));

        Assert.Equal("info@example.com", StorefrontSetting(f, "Email"));                  // current immediately in the storefront read model
        Assert.Equal("0212 555 01 00", StorefrontSetting(f, "Phone"));

        // Only the changed fields are written: no other new row or row whose stamp advanced.
        var written = Stamps(f).Where(x => !before.TryGetValue(x.Key, out var d) || d != x.Value).Select(x => x.Key).Order(StringComparer.Ordinal);
        Assert.Equal(new[] { "Address", "Email", "Phone" }, written);
    }

    [Fact]
    public async Task Nothing_is_written_when_there_is_no_change()
    {
        var (f, _, content) = await SetupAsync();
        using var _ = f;
        var previous = Stamps(f);
        var r = await Send(content, "contact");
        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
        Assert.Contains("No change", await content.GetStringAsync("/admin/settings"));
        Assert.Equal(previous, Stamps(f));
    }

    [Fact]
    public async Task Invalid_value_writes_nothing_field_error_is_shown_typed_values_are_kept()
    {
        var (f, _, content) = await SetupAsync();
        using var _ = f;
        var r = await Send(content, "contact", ("Phone", "0212 555 01 00"), ("Email", "broken-address"), ("MapLink", "javascript:alert(1)"));
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        var html = await r.Content.ReadAsStringAsync();
        Assert.Contains("Not saved: fix 2 fields.", html);
        Assert.Contains("enter a valid e-mail address", html);
        Assert.Contains("enter a site path (/contact/) or an address starting with https://", html);
        Assert.Contains("value=\"broken-address\"", html);                                     // what was typed is kept
        Assert.Contains("value=\"0212 555 01 00\"", html);
        Assert.Null(Setting(f, "Phone"));                                                    // the valid ones were not written either (all or nothing)
        Assert.Null(Setting(f, "Email"));
    }

    [Fact]
    public async Task Required_field_cannot_be_empty_custom_social_account_needs_name_and_address()
    {
        var (f, _, content) = await SetupAsync();
        using var _ = f;
        var r = await Send(content, "seo", ("SiteName", ""));
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        Assert.Contains("Site name cannot be empty.", await r.Content.ReadAsStringAsync());
        Assert.Equal("Example Furniture Co.", Setting(f, "SiteName"));

        r = await Send(content, "social", ("Free1Url", "https://www.behance.net/example"));
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        Assert.Contains("if you enter an address, enter the name too", await r.Content.ReadAsStringAsync());
        r = await Send(content, "social", ("Free1Url", "https://www.behance.net/example"), ("Free1Name", "Behance"), ("Instagram", "https://www.instagram.com/example"));
        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
        var accounts = f.Services.GetRequiredService<SettingReader>().SocialAccounts();
        Assert.Contains(("Behance", "https://www.behance.net/example"), accounts);
        Assert.Contains(("Instagram", "https://www.instagram.com/example"), accounts);
    }

    [Fact]
    public async Task A_number_with_TL_or_percent_in_a_text_is_saved_but_a_warning_is_shown()
    {
        var (f, _, content) = await SetupAsync();
        using var _ = f;
        var r = await Send(content, "texts", ("FooterVatNote", "Shipping 1.000₺ or %10 discount"));
        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
        Assert.Equal("Shipping 1.000₺ or %10 discount", Setting(f, "FooterVatNote"));
        var page = await content.GetStringAsync("/admin/settings");
        Assert.Contains("Warning: Footer VAT note: The text contains a number with ₺ or %.", page);

        r = await Send(content, "texts", ("FooterVatNote", "Free shipping over {FreeShippingThreshold}"));
        Assert.DoesNotContain("Warning:", await content.GetStringAsync("/admin/settings"));   // a text that uses a placeholder gives no warning
        r = await Send(content, "texts", ("FooterVatNote", "{NoSuch} unknown"));
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        Assert.Contains("unknown placeholder {NoSuch}", await r.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Emptied_field_is_saved_row_is_kept_and_not_shown_on_the_storefront()
    {
        var (f, _, content) = await SetupAsync();
        using var _ = f;
        await Send(content, "contact", ("Phone", "0212 555 01 00"));
        Assert.Equal("0212 555 01 00", StorefrontSetting(f, "Phone"));
        await Send(content, "contact", ("Phone", ""));
        Assert.Equal("", Setting(f, "Phone"));                                               // the row stays, the value is empty
        Assert.True(string.IsNullOrEmpty(StorefrontSetting(f, "Phone")));                    // empty in the storefront read model too
    }

    // --- Concurrency -------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task When_someone_else_changes_the_same_field_after_the_form_opened_the_save_is_rejected_and_typed_text_stays()
    {
        var (f, _, content) = await SetupAsync();
        using var _ = f;
        await Send(content, "contact", ("Phone", "0212 555 01 00"));
        var open = await content.GetStringAsync("/admin/settings");                         // user A opened the form
        using (var db = f.Db())
        {
            db.Settings.Single(x => x.Key == "Phone").Value = "0212 000 00 00";       // user B changed it
            await db.SaveChangesAsync();
        }
        var r = await SendAsync(content, Change(Fields(open, "contact"), ("Phone", "0555 111 22 33")));
        Assert.Equal(HttpStatusCode.Conflict, r.StatusCode);
        var html = await r.Content.ReadAsStringAsync();
        Assert.Contains(PanelPageModel.ConflictMessage, html);
        Assert.Contains("value=\"0555 111 22 33\"", html);                                  // what was typed stays on the screen
        Assert.Equal("0212 000 00 00", Setting(f, "Phone"));
    }

    [Fact]
    public async Task A_row_missing_when_the_form_opened_and_added_later_by_someone_else_is_a_conflict_too()
    {
        var (f, _, content) = await SetupAsync();
        using var _ = f;
        var open = await content.GetStringAsync("/admin/settings");                         // no Phone row
        using (var db = f.Db())
        {
            db.Settings.Add(new Setting { Key = "Phone", Value = "0212 000 00 00" });
            await db.SaveChangesAsync();
        }
        var r = await SendAsync(content, Change(Fields(open, "contact"), ("Phone", "0212 555 01 00")));
        Assert.Equal(HttpStatusCode.Conflict, r.StatusCode);
        Assert.Equal("0212 000 00 00", Setting(f, "Phone"));
    }

    [Fact]
    public async Task A_key_missing_from_the_form_is_neither_changed_nor_deleted()
    {
        var (f, _, content) = await SetupAsync();
        using var _ = f;
        await Send(content, "contact", ("Phone", "0212 555 01 00"), ("Email", "info@example.com"));
        var page = await content.GetStringAsync("/admin/settings");
        var fields = Fields(page, "contact").Where(a => !a.Key.EndsWith("[Email]", StringComparison.Ordinal)).ToList();   // the Email field is not sent
        var r = await SendAsync(content, Change(fields, ("Phone", "0212 000 00 00")));
        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
        Assert.Equal("0212 000 00 00", Setting(f, "Phone"));
        Assert.Equal("info@example.com", Setting(f, "Email"));                              // not treated as "emptied"
    }

    // --- IBAN protection ---------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Invalid_iban_is_rejected_changed_iban_needs_confirmation_and_then_queues_an_e_mail_to_admins()
    {
        var (f, admin, _) = await SetupAsync();
        using var _ = f;
        await Panel.StaffAddAsync(f, "admin2@example.com", Panel.Password, AppRoles.Admin);
        var inactiveId = await Panel.StaffAddAsync(f, "old-admin@example.com", Panel.Password, AppRoles.Admin);
        using (var db = f.Db())
        {
            db.Users.Single(x => x.Id == inactiveId).Active = false;                              // an inactive admin gets no e-mail
            await db.SaveChangesAsync();
        }

        var r = await Send(admin, "payment", ("Iban", "TR33 0006 1005 1978 6457 8413 27"));
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        Assert.Contains("invalid IBAN", await r.Content.ReadAsStringAsync());
        Assert.Null(Setting(f, "Iban"));

        // Without the confirmation window (JS off or a direct POST) the change is not made; the server checks too.
        var page = await admin.GetStringAsync("/admin/settings");
        Assert.Contains("data-confirmation", page[page.IndexOf("id=\"g-payment\"", StringComparison.Ordinal)..]);
        Assert.Single(Regex.Matches(page, "data-back-irreversible"));                           // the warning is only in the payment group
        r = await SendAsync(admin, Change(Fields(page, "payment"), ("Iban", ValidIban)));
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        Assert.Contains("in the confirmation window", await r.Content.ReadAsStringAsync());
        Assert.Null(Setting(f, "Iban"));
        using (var db = f.Db()) Assert.Equal(0, db.EmailQueue.Count());

        // Confirmed save: normalized, and an e-mail goes to the active admins.
        var fields = Change(Fields(page, "payment"), ("Iban", ValidIban));
        fields.Add(new("Confirmation", "yes"));
        r = await SendAsync(admin, fields);
        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
        Assert.Equal("TR330006100519786457841326", Setting(f, "Iban"));
        var notification = await admin.GetStringAsync("/admin/settings");
        Assert.Contains("An e-mail to admins was queued.", notification);

        using (var db = f.Db())
        {
            var emails = db.EmailQueue.AsNoTracking().OrderBy(x => x.Recipient).ToList();
            Assert.Equal(["admin2@example.com", "admin@example.com"], emails.Select(x => x.Recipient));
            Assert.All(emails, e =>
            {
                Assert.Equal("IBAN changed", e.Subject);
                Assert.Equal("iban-changed", e.Type);
                Assert.Equal("Setting:Iban", e.RelatedEntity);
                Assert.Equal(EmailStatus.Pending, e.Status);
                Assert.Contains("New value: TR33 0006 1005 1978 6457 8413 26", e.Body);
                Assert.Contains("Old value: (empty)", e.Body);
                Assert.Contains("admin@example.com", e.Body);                                 // who changed it
            });
        }

        // Saving the same IBAN again does not produce a second e-mail.
        page = await admin.GetStringAsync("/admin/settings");
        fields = Change(Fields(page, "payment"), ("Iban", "tr33 0006 1005 1978 6457 8413 26"));
        fields.Add(new("Confirmation", "yes"));
        r = await SendAsync(admin, fields);
        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
        using (var db = f.Db()) Assert.Equal(2, db.EmailQueue.Count());

        // Another IBAN: the old value is visible in the e-mail.
        page = await admin.GetStringAsync("/admin/settings");
        fields = Change(Fields(page, "payment"), ("Iban", OtherIban));
        fields.Add(new("Confirmation", "yes"));
        Assert.Equal(HttpStatusCode.Redirect, (await SendAsync(admin, fields)).StatusCode);
        using (var db = f.Db())
        {
            Assert.Equal(4, db.EmailQueue.Count());
            Assert.All(db.EmailQueue.Where(x => x.Id > 2), e => Assert.Contains("Old value: TR33 0006 1005 1978 6457 8413 26", e.Body));
        }
    }

    [Fact]
    public async Task Payment_field_other_than_iban_is_saved_without_confirmation_and_no_e_mail()
    {
        var (f, admin, _) = await SetupAsync();
        using var _ = f;
        var r = await Send(admin, "payment", ("BankName", "Example Bank"), ("AccountOwner", "Example Furniture Co."));
        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
        Assert.Equal("Example Bank", Setting(f, "BankName"));
        using var db = f.Db();
        Assert.Equal(0, db.EmailQueue.Count());
    }

    // --- Share image -------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Share_image_is_chosen_from_the_media_library_and_used_as_og_image()
    {
        var (f, _, content) = await SetupAsync();
        using var _ = f;
        var hash = new string('c', 64);
        int mediaId;
        using (var db = f.Db())
        {
            var m = new MediaFile { Hash = hash, OriginalPath = "x.jpg", OriginalName = "share.jpg", Width = 1200, Height = 630, Size = 10, Type = "jpg", Uploader = "t" };
            db.MediaFiles.Add(m);
            await db.SaveChangesAsync();
            mediaId = m.Id;
        }
        var page = await content.GetStringAsync("/admin/settings");
        Assert.Contains("Select from the media library", page);
        Assert.Contains($"name=\"MediaId\" value=\"{mediaId}\"", page);

        var r = await Panel.SendAsync(content, "/admin/settings", [new("MediaId", mediaId.ToString()), new("Version", ParseVersion(page))], "/admin/settings?handler=ShareSelect");
        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
        var path = $"/media/cc/{hash}-1200.jpg";
        Assert.Equal(path, Setting(f, "ShareImage"));
        Assert.Equal(path, StorefrontSetting(f, "ShareImage"));                            // the share (og:image) source in the storefront read model

        // Missing media is rejected; media in the trash cannot be chosen.
        r = await Panel.SendAsync(content, "/admin/settings", [new("MediaId", "99999"), new("Version", ParseVersion(await content.GetStringAsync("/admin/settings")))], "/admin/settings?handler=ShareSelect");
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        Assert.Equal(path, Setting(f, "ShareImage"));
    }

    /// <summary>The version in the share image picker form (hidden "Version").</summary>
    static string ParseVersion(string html)
    {
        var start = html.IndexOf("p-media-select", StringComparison.Ordinal);
        return Regex.Match(html[start..], @"name=""Version"" value=""(-?\d+)""").Groups[1].Value;
    }

    [Fact]
    public async Task Unauthorized_role_cannot_use_the_share_image_handler_either_sales_role_gets_403()
    {
        var (f, _, _) = await SetupAsync();
        using var _ = f;
        await Panel.StaffAddAsync(f, "order@example.com", Panel.Password, AppRoles.Order);
        var order = await Panel.LogInAsync(f, "order@example.com");
        var r = await order.PostAsync("/admin/settings?handler=ShareSelect", new FormUrlEncodedContent([new("MediaId", "1")]));
        Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode);
    }
}
