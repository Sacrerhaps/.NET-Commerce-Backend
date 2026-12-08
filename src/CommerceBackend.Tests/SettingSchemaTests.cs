using CommerceBackend.Tests.Infrastructure;
using CommerceBackend.Web.Infrastructure;
using CommerceBackend.Web.Infrastructure.Content;
using CommerceBackend.Web.Shared;
using CommerceBackend.Web.Data;
using Microsoft.Extensions.Logging.Abstractions;

namespace CommerceBackend.Tests;

/// <summary>
/// Setting schema: the type, validation, help, empty behavior and role of every field are in code, and the schema is consistent within itself.
/// </summary>
public class SettingSchemaTests
{
    static SettingValidation Validate(string key, string? input) => SettingSchema.Validate(SettingSchema.Definition(key), input);

    [Fact]
    public void Kep_address_is_a_placeholder_and_validated_as_an_e_mail()
    {
        var t = SettingSchema.Definition("KepAddress");
        Assert.True(t.PlaceHolder);
        Assert.Equal(SettingType.Email, t.Tip);
        Assert.Equal("contact", t.Group);
        Assert.Contains("KepAddress", (IEnumerable<string>)PlaceHolders.Names);
        Assert.True(Validate("KepAddress", "example@hs01.kep.tr").Valid);
        Assert.False(Validate("KepAddress", "not a kep address").Valid);
    }

    [Fact]
    public void Product_warranty_cannot_go_below_2_years_and_parts_warranty_cannot_be_shorter_than_product_warranty()
    {
        Assert.Equal(2, SettingSchema.MinimumProductWarrantyYear);
        Assert.False(Validate("ProductWarrantyYear", "1").Valid);
        Assert.True(Validate("ProductWarrantyYear", "2").Valid);
        Assert.False(Validate("PartWarrantyYear", "1").Valid);
        Assert.True(Validate("PartWarrantyYear", "5").Valid);

        Assert.Equal("The parts warranty cannot be shorter than the product warranty.",
            SettingSchema.CrossAudit(new Dictionary<string, string> { ["ProductWarrantyYear"] = "5", ["PartWarrantyYear"] = "3" })["PartWarrantyYear"]);
        Assert.Empty(SettingSchema.CrossAudit(new Dictionary<string, string> { ["ProductWarrantyYear"] = "2", ["PartWarrantyYear"] = "5" }));
        Assert.Empty(SettingSchema.CrossAudit(new Dictionary<string, string> { ["ProductWarrantyYear"] = "3", ["PartWarrantyYear"] = "3" }));
        Assert.Empty(SettingSchema.CrossAudit(new Dictionary<string, string> { ["ProductWarrantyYear"] = "3", ["PartWarrantyYear"] = "" }));   // not compared when one is empty
        Assert.Empty(SettingSchema.CrossAudit(new Dictionary<string, string> { ["ShippingFee"] = "1000" }));
    }

    [Fact]
    public void Every_setting_has_a_label_help_and_empty_behavior_and_a_valid_group()
    {
        var groups = SettingSchema.Groups.Select(g => g.Key).ToHashSet();
        Assert.Equal(SettingSchema.All.Count, SettingSchema.All.Select(t => t.Key).Distinct().Count());
        foreach (var t in SettingSchema.All)
        {
            Assert.True(groups.Contains(t.Group), $"{t.Key}: no such group ({t.Group})");
            Assert.False(string.IsNullOrWhiteSpace(t.Label), $"{t.Key}: label");
            Assert.False(string.IsNullOrWhiteSpace(t.Help), $"{t.Key}: help");
            Assert.False(string.IsNullOrWhiteSpace(t.Empty), $"{t.Key}: empty behavior must be written");
        }
        foreach (var g in SettingSchema.Groups)
        {
            Assert.Contains(g.Role, new[] { PanelPermission.Content, PanelPermission.Admin });
            Assert.Contains(SettingSchema.All, t => t.Group == g.Key); // no empty group
        }
    }

    [Fact]
    public void Roles_commerce_payment_and_notification_are_admin_contact_social_seo_texts_are_content()
    {
        string Role(string group) => SettingSchema.Group(group).Role;
        foreach (var g in new[] { "notification", "commerce", "payment", "validation" }) Assert.Equal(PanelPermission.Admin, Role(g));
        foreach (var g in new[] { "contact", "social", "seo", "texts" }) Assert.Equal(PanelPermission.Content, Role(g));
        Assert.Equal("payment", SettingSchema.Definition("Iban").Group);
        Assert.True(SettingSchema.Definition("Iban").OnChangeNotify);
        Assert.Single(SettingSchema.All, t => t.OnChangeNotify);
    }

    [Fact]
    public void Social_media_has_eight_ready_platforms_and_two_custom_accounts()
    {
        var social = SettingSchema.All.Where(t => t.Group == "social").ToList();
        Assert.Equal(8 + 2 * 2, social.Count);
        Assert.Equal(["Instagram", "Facebook", "Linkedin", "X", "Youtube", "Pinterest", "Tiktok", "Houzz"], social.Take(8).Select(t => t.Key));
        Assert.All(social.Where(t => t.Tip == SettingType.Url), t => Assert.False(t.Required));
    }

    [Theory]
    [InlineData("ShippingFee", "1.250,50", "1250.5")]
    [InlineData("ShippingFee", "1000", "1000")]
    [InlineData("ShippingFee", "0", "0")]
    [InlineData("FreeShippingThreshold", "30.000", "30000")]
    [InlineData("FreeShippingThreshold", "₺ 45.000", "45000")]
    [InlineData("DefaultVatRate", "10", "10")]
    [InlineData("DeliveryDurationEnLateDay", "30", "30")]
    [InlineData("Phone", "0212 555 01 00", "0212 555 01 00")]
    [InlineData("WhatsApp", "+90 212 555 01 00", "+90 212 555 01 00")]
    [InlineData("Email", "info@example.com", "info@example.com")]
    [InlineData("SystemWarningEmail", "a@b.com; c@d.com,a@b.com\nE@F.com", "a@b.com, c@d.com, E@F.com")]
    [InlineData("MapLink", "https://maps.app.goo.gl/abc", "https://maps.app.goo.gl/abc")]
    [InlineData("FooterContactLink", "/contact/", "/contact/")]
    [InlineData("Iban", "tr33 0006 1005 1978 6457 8413 26", "TR330006100519786457841326")]
    public void Valid_input_is_normalized_and_stored(string key, string input, string expected)
    {
        var d = Validate(key, input);
        Assert.True(d.Valid, d.Error);
        Assert.Equal(expected, d.Value);
    }

    [Theory]
    [InlineData("ShippingFee", "abc")]
    [InlineData("ShippingFee", "-5")]
    [InlineData("FreeShippingThreshold", "0")]        // zero threshold does not mean "none": leave it empty
    [InlineData("FreeShippingThreshold", "-100")]
    [InlineData("DefaultVatRate", "101")]
    [InlineData("DefaultVatRate", "on")]
    [InlineData("DeliveryDurationEnLateDay", "0")]
    [InlineData("DeliveryDurationEnLateDay", "1000")]
    [InlineData("Phone", "123")]
    [InlineData("Phone", "0850-abc-1234")]
    [InlineData("Phone", "+90 212 555 01 00 +1")]
    [InlineData("Email", "info@example")]        // no dot in the domain
    [InlineData("Email", "two word@example.com")]
    [InlineData("SystemWarningEmail", "a@b.com, broken")]
    [InlineData("QuoteNotificationEmail", "çağrı@example.com")]   // Turkish-locale input: a Turkish letter before the @ cannot be written to the header, sending would fail
    [InlineData("MapLink", "javascript:alert(1)")]
    [InlineData("MapLink", "//bad.example/path")]
    [InlineData("MapLink", "ftp://x.com/a")]
    [InlineData("Instagram", "instagram.com/example")]
    [InlineData("Iban", "TR33 0006 1005 1978 6457 8413 27")]  // check digits do not match
    [InlineData("Iban", "TR33 0006 1005 1978 6457 8413")]     // too short
    [InlineData("WhatsApp", "")]                              // required
    [InlineData("SiteName", "")]
    [InlineData("Phone", "AAAA")]
    public void Invalid_input_is_rejected(string key, string input)
    {
        var d = Validate(key, input);
        Assert.False(d.Valid, $"{key} = '{input}' was accepted as '{d.Value}'");
        Assert.False(string.IsNullOrWhiteSpace(d.Error));
    }

    [Fact]
    public void Empty_value_is_valid_and_empty_when_not_required()
    {
        foreach (var t in SettingSchema.All.Where(t => !t.Required))
        {
            var d = SettingSchema.Validate(t, "  ");
            Assert.True(d.Valid, t.Key);
            Assert.Equal("", d.Value);
        }
        foreach (var t in SettingSchema.All.Where(t => t.Required))
            Assert.False(SettingSchema.Validate(t, null).Valid, t.Key);
    }

    [Fact]
    public void Length_limit_and_single_line_rule()
    {
        Assert.False(Validate("SiteName", new string('a', 81)).Valid);
        Assert.True(Validate("SiteName", new string('a', 80)).Valid);
        Assert.False(Validate("WorkHours", "Monday\nTuesday").Valid);     // single line
        Assert.True(Validate("Address", "1 Example Street\nExample City").Valid);          // long text, several lines
        Assert.False(Validate("Address", new string('a', 501)).Valid);
    }

    [Fact]
    public void Iban_mod97_valid_and_invalid_examples()
    {
        Assert.True(Iban.Valid("TR33 0006 1005 1978 6457 8413 26"));
        Assert.True(Iban.Valid("tr330006100519786457841326"));
        Assert.True(Iban.Valid("GB82 WEST 1234 5698 7654 32"));
        Assert.False(Iban.Valid("TR33 0006 1005 1978 6457 8413 36"));
        Assert.False(Iban.Valid("TR33000610051978645784132"));    // 25 characters
        Assert.False(Iban.Valid("XX"));
        Assert.False(Iban.Valid(null));
        Assert.Equal("TR33 0006 1005 1978 6457 8413 26", Iban.Grouped("TR330006100519786457841326"));
        Assert.Null(Iban.Normalize("TR33 0006 1005 1978 6457 8413 99"));
    }

    [Fact]
    public void A_number_with_TL_or_percent_in_a_text_field_gives_a_warning_and_does_not_block_saving()
    {
        var d = Validate("FooterVatNote", "Prices %10 off");
        Assert.True(d.Valid);
        Assert.Contains("placeholder", d.Warning);
        Assert.NotNull(Validate("FooterIntro", "Shipping 1.000₺").Warning);
        Assert.NotNull(Validate("FooterIntro", "over 30.000 TL").Warning);
        // A text that uses a placeholder gives no warning.
        Assert.Null(Validate("FooterIntro", "Free shipping over {FreeShippingThreshold}").Warning);
        Assert.Null(Validate("FooterIntro", "Selected parts").Warning);
    }

    [Fact]
    public void Unknown_placeholder_is_rejected_cookie_policy_only_in_the_cookie_banner()
    {
        var d = Validate("FooterIntro", "Hello {NoSuch}");
        Assert.False(d.Valid);
        Assert.Contains("{NoSuch}", d.Error);
        Assert.False(Validate("FooterIntro", "See {CookiePolicy}").Valid);
        Assert.True(Validate("CookieBannerText", "Detail: {CookiePolicy}").Valid);
        Assert.True(Validate("FooterIntro", "{CompanyLegalName} {Address} {ShippingFee} {FreeShippingThreshold} {DeliveryDuration}").Valid);
    }

    [Fact]
    public void Custom_social_account_needs_name_and_address_together()
    {
        var onlyUrl = SettingSchema.CrossAudit(new Dictionary<string, string> { ["Free1Name"] = "", ["Free1Url"] = "https://x.com/a" });
        Assert.Contains("Free1Name", onlyUrl.Keys);
        var onlyName = SettingSchema.CrossAudit(new Dictionary<string, string> { ["Free2Name"] = "Behance", ["Free2Url"] = "" });
        Assert.Contains("Free2Url", onlyName.Keys);
        Assert.Empty(SettingSchema.CrossAudit(new Dictionary<string, string> { ["Free1Name"] = "Behance", ["Free1Url"] = "https://behance.net/c" }));
        Assert.Empty(SettingSchema.CrossAudit(new Dictionary<string, string> { ["Instagram"] = "https://instagram.com/c" }));
    }

    [Theory]
    [InlineData("0212 555 01 00", "902125550100")]
    [InlineData("+90 212 555 01 00", "902125550100")]
    [InlineData("0 (212) 555 12 12", "902125551212")]
    [InlineData("0090 212 555 12 12", "902125551212")]
    [InlineData("212 555 12 12", "902125551212")]
    [InlineData("+44 20 7946 0958", "442079460958")]
    public void Phone_digits_are_reduced_with_the_country_code_for_links(string input, string expected) =>
        Assert.Equal(expected, SettingSchema.PhoneDigits(input));

    [Theory]
    [InlineData("")]
    [InlineData("123")]
    [InlineData("0212 555 01 0x")]
    [InlineData("1+2345678901")]
    public void Phone_digits_are_null_when_invalid(string input) => Assert.Null(SettingSchema.PhoneDigits(input));

    [Fact]
    public void Placeholder_names_are_only_the_marked_settings_and_delivery_time()
    {
        Assert.Equal(SettingSchema.All.Where(t => t.PlaceHolder).Select(t => t.Key).Append("DeliveryDuration").Order(), PlaceHolders.Names.Order());
        foreach (var name in new[] { "CompanyLegalName", "Address", "ShippingFee", "FreeShippingThreshold", "DeliveryDuration", "Phone", "Email", "Iban" })
            Assert.Contains(name, (IEnumerable<string>)PlaceHolders.Names);
        Assert.DoesNotContain("SiteName", (IEnumerable<string>)PlaceHolders.Names);
        Assert.Throws<ArgumentException>(() => SettingSchema.Definition("None"));
    }

    [Fact]
    public void Groups_are_filtered_by_role_policy()
    {
        var content = SettingSchema.VisibleGroups(p => p == PanelPermission.Content).Select(g => g.Key);
        Assert.Equal(["contact", "social", "seo", "texts"], content);
        Assert.Equal(SettingSchema.Groups.Count, SettingSchema.VisibleGroups(_ => true).Count());
    }
}

/// <summary>Setting reader: the single source. An empty value is null, placeholders are resolved, and the version counter refreshes it immediately.</summary>
public class SettingReaderTests
{
    sealed class Construct : IDisposable
    {
        public TestDb Db { get; } = new();
        public ManualClock Clock { get; } = new();
        public ConfiguredFactory Factory { get; }
        public SettingReader Reader { get; }

        public Construct()
        {
            Factory = new ConfiguredFactory(Db);
            Reader = new SettingReader(Factory, Db.SettingVersion, Clock, NullLogger<SettingReader>.Instance);
        }

        public void Write(params (string Key, string Value)[] settings)
        {
            using var db = Db.New();
            foreach (var (a, d) in settings)
            {
                var row = db.Settings.SingleOrDefault(x => x.Key == a);
                if (row is null) db.Settings.Add(new Setting { Key = a, Value = d });
                else row.Value = d;
            }
            db.SaveChanges();
        }

        public void Dispose() => Db.Dispose();
    }

    [Fact]
    public void Empty_setting_returns_null_there_is_no_default()
    {
        using var k = new Construct();
        Assert.Null(k.Reader.Text("Phone"));
        Assert.Null(k.Reader.Amount("ShippingFee"));
        Assert.Null(k.Reader.Number("DeliveryDurationEnLateDay"));
        Assert.Null(k.Reader.PlaceHolderValue("Phone"));
        Assert.Empty(k.Reader.List("SystemWarningEmail"));
        k.Write(("Phone", "   "));
        Assert.Null(k.Reader.Text("Phone"));   // whitespace only is empty too
    }

    [Fact]
    public void Key_missing_from_the_schema_throws_so_typos_are_caught()
    {
        using var k = new Construct();
        Assert.Throws<ArgumentException>(() => k.Reader.Text("Phonee"));
    }

    [Fact]
    public void Saving_bumps_the_setting_version_and_the_reader_sees_the_new_value_without_waiting()
    {
        using var k = new Construct();
        Assert.Null(k.Reader.Text("Phone"));
        var previous = k.Db.SettingVersion.Value;
        k.Write(("Phone", "0212 555 01 00"));
        Assert.True(k.Db.SettingVersion.Value > previous);
        Assert.Equal("0212 555 01 00", k.Reader.Text("Phone"));   // the clock did not advance: the version counter refreshed it
        k.Write(("Phone", "0212 555 01 99"));
        Assert.Equal("0212 555 01 99", k.Reader.Text("Phone"));
        Assert.Equal(0, k.Db.ContentVersion.Value);                    // a setting does not move the content version
    }

    [Fact]
    public void Typed_reads_and_placeholder_values()
    {
        using var k = new Construct();
        k.Write(("ShippingFee", "1250.5"), ("FreeShippingThreshold", "30000"), ("Iban", "TR330006100519786457841326"),
            ("DeliveryDurationEnLateDay", "30"), ("DeliveryDurationAverageIsDay", "10"), ("CompanyLegalName", "Example Furniture Co."),
            ("WhatsApp", "+90 212 555 01 00"), ("SystemWarningEmail", "a@b.com, c@d.com"));
        var o = k.Reader;
        Assert.Equal(1250.5m, o.Amount("ShippingFee"));
        Assert.Equal(30, o.Number("DeliveryDurationEnLateDay"));
        Assert.Equal("902125550100", o.PhoneDigits("WhatsApp"));
        Assert.Equal(["a@b.com", "c@d.com"], o.List("SystemWarningEmail"));
        Assert.Equal("1.250,50₺", o.PlaceHolderValue("ShippingFee"));
        Assert.Equal("30.000₺", o.PlaceHolderValue("FreeShippingThreshold"));
        Assert.Equal("TR33 0006 1005 1978 6457 8413 26", o.PlaceHolderValue("Iban"));
        Assert.Equal("at most 30 days, 10 business days on average", o.PlaceHolderValue("DeliveryDuration"));
        Assert.Equal("Example Furniture Co.", o.PlaceHolderValue("CompanyLegalName"));
        Assert.Null(o.PlaceHolderValue("SiteName"));          // not marked as a placeholder
    }

    [Fact]
    public void Delivery_time_uses_the_filled_half_and_is_empty_when_both_are_empty()
    {
        using var k = new Construct();
        Assert.Null(k.Reader.PlaceHolderValue("DeliveryDuration"));
        k.Write(("DeliveryDurationAverageIsDay", "10"));
        Assert.Equal("10 business days on average", k.Reader.PlaceHolderValue("DeliveryDuration"));
        k.Write(("DeliveryDurationEnLateDay", "45"));
        Assert.Equal("at most 45 days, 10 business days on average", k.Reader.PlaceHolderValue("DeliveryDuration"));
    }

    [Fact]
    public void Text_with_an_empty_placeholder_is_never_shown_and_appears_once_filled()
    {
        using var k = new Construct();
        var text = "Free shipping over {FreeShippingThreshold}";
        var empty = k.Reader.Resolve(text);
        Assert.True(empty.Missing);
        Assert.Null(empty.Text);                              // no half sentence
        Assert.Null(k.Reader.ResolvedText(text));
        Assert.Null(k.Reader.ResolvedText(null));
        Assert.Null(k.Reader.ResolvedText("   "));
        k.Write(("FreeShippingThreshold", "45000"));
        Assert.Equal("Free shipping over 45.000₺", k.Reader.ResolvedText(text));
        Assert.Equal("Text without placeholders", k.Reader.ResolvedText("Text without placeholders"));
        Assert.Equal("Unknown {None} stays as written", k.Reader.ResolvedText("Unknown {None} stays as written"));
    }

    [Fact]
    public void Social_accounts_in_order_filled_ones_only_custom_account_with_name_and_address()
    {
        using var k = new Construct();
        Assert.Empty(k.Reader.SocialAccounts());
        k.Write(("Linkedin", "https://linkedin.com/company/c"), ("Instagram", "https://instagram.com/c"),
            ("Free1Name", "Behance"), ("Free1Url", "https://behance.net/c"), ("Free2Name", "Only name"));
        Assert.Equal([("Instagram", "https://instagram.com/c"), ("LinkedIn", "https://linkedin.com/company/c"), ("Behance", "https://behance.net/c")],
            k.Reader.SocialAccounts());
    }

    [Fact]
    public void When_the_database_is_down_last_good_settings_are_used_a_failed_first_read_is_empty_without_exception()
    {
        using var k = new Construct();
        k.Write(("Phone", "0212 555 01 00"));
        Assert.Equal("0212 555 01 00", k.Reader.Text("Phone"));
        Assert.True(k.Reader.Sound);

        k.Factory.Error = true;
        k.Clock.Forward(LastKnownGoodCache<string>.MaxLifetime + TimeSpan.FromSeconds(1));
        Assert.Equal("0212 555 01 00", k.Reader.Text("Phone"));   // the last good value in hand
        Assert.False(k.Reader.Sound);

        using var newValue = new Construct();
        newValue.Factory.Error = true;
        Assert.Null(newValue.Reader.Text("Phone"));                   // no data at all: the site does not go down, the field is empty
        Assert.False(newValue.Reader.Sound);
    }
}
