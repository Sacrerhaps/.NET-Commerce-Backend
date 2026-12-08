using System.Collections.Frozen;
using System.Globalization;
using System.Net.Mail;
using System.Text.RegularExpressions;
using CommerceBackend.Web.Shared;

namespace CommerceBackend.Web.Infrastructure.Content;

/// <summary>Setting value type; validation and storage format depend on it (SettingSchema.Validate).</summary>
public enum SettingType
{
    /// <summary>Single-line text.</summary>
    Text,
    /// <summary>Multi-line plain text.</summary>
    LongText,
    /// <summary>Amount in TL, VAT included. Entered as "1.234,56" (Turkish format) and stored as "1234.56" in invariant culture.</summary>
    Amount,
    /// <summary>Whole number.</summary>
    Number,
    /// <summary>"true" / "false".</summary>
    YesNo,
    Email,
    /// <summary>Comma-separated e-mail addresses.</summary>
    EmailList,
    /// <summary>10 to 15 digits. Stored as typed; reduced to digits for links (SettingReader.PhoneDigits).</summary>
    Phone,
    /// <summary>Site-relative path ("/contact/") or http(s) address.</summary>
    Url,
    /// <summary>IBAN with mod-97 check; stored upper case without spaces.</summary>
    Iban,
    /// <summary>
    /// Site ownership verification code (Search Console, Bing, Yandex, Meta, Ahrefs): letters, digits and "-", "_", ".", "=", "+", "/" only.
    /// If a whole meta tag is pasted, its content value is extracted.
    /// </summary>
    ValidationCode,
    /// <summary>Google Analytics 4 measurement id: "G-" followed by 6 to 15 letters or digits; stored upper case.</summary>
    MeasurementId,
}

/// <summary>Setting group: one card on the Settings page. Role is the panel permission needed to see and edit it (PanelPermission).</summary>
public sealed record SettingGroup(string Key, string Label, string Role, string Description);

/// <summary>
/// Definition of one setting. The value lives in the Setting table; its meaning lives here. Empty describes what the storefront
/// does when the field is left empty; it is required for every field and shown in the form as an "If left empty" note.
/// </summary>
public sealed record SettingDefinition(string Key, string Group, string Label, SettingType Tip, string Help, string Empty)
{
    /// <summary>Cannot be saved empty.</summary>
    public bool Required { get; init; }
    /// <summary>Lower limit for amounts and numbers (inclusive).</summary>
    public decimal? Min { get; init; }
    /// <summary>Upper limit for amounts and numbers (inclusive).</summary>
    public decimal? Max { get; init; }
    /// <summary>Zero and negative amounts are rejected (for example free shipping threshold: leave empty to mean "none").</summary>
    public bool LargeFromZero { get; init; }
    /// <summary>Maximum text length (the type default when not set).</summary>
    public int? MaxLength { get; init; }
    /// <summary>Can be used as a {Key} placeholder in texts (page sections, legal texts).</summary>
    public bool PlaceHolder { get; init; }
    /// <summary>Sends an e-mail to all admins when changed (IBAN). Queueing the e-mail is done by the Settings page.</summary>
    public bool OnChangeNotify { get; init; }

    /// <summary>Default length limit for the type.</summary>
    public int Limit => MaxLength ?? Tip switch
    {
        SettingType.LongText => 4000,
        SettingType.EmailList => 1000,
        SettingType.Url => 512,
        _ => 300,
    };
}

/// <summary>Validation result: Value is the normalized value to store; a non-null Error blocks saving; Warning does not block.</summary>
public sealed record SettingValidation(string Value, string? Error, string? Warning = null)
{
    public bool Valid => Error is null;
}

/// <summary>
/// Schema of the site settings: key, group, label, type, validation, help text, empty behavior, role.
/// It lives in code and is the single source: the Settings page, the storefront (SettingReader) and placeholders
/// ({CompanyLegalName}, {ShippingFee}, ...) all read it. Initial values are not in code; they come from the first-install seed
/// (Data/Seed/content-seed.json). To add a setting, add a row here (group, type, help, empty behavior) and, if needed, an
/// initial value to the seed. Readers pass the key to SettingReader.Text/Amount/Number; reading a key missing from the schema
/// throws so that typos are caught. Credentials (SMTP, API keys) are not here; they live in environment variables.
/// </summary>
public static class SettingSchema
{
    public static readonly IReadOnlyList<SettingGroup> Groups =
    [
        new("contact", "Contact and legal details", PanelPermission.Content,
            "The contact lines under the footer logo (address, phone, e-mail, work hours), the placeholders in legal texts and the structured data for search engines all read from here, so write name, address and phone the same way everywhere."),
        new("social", "Social media", PanelPermission.Content,
            "Filled-in accounts are also added to the structured data for search engines (sameAs)."),
        new("seo", "SEO and sharing", PanelPermission.Content,
            "Browser tab, search result and share card; footer info strip and cookie banner."),
        new("texts", "Site texts", PanelPermission.Content,
            "Fixed texts in the footer, category pages and the blog page."),
        new("notification", "Notification recipients", PanelPermission.Admin,
            "Recipients of the notifications the site sends; several addresses can be entered, separated by commas."),
        new("commerce", "Commerce", PanelPermission.Admin,
            "Shipping, quote and delivery rules. Use placeholders instead of numbers in texts: {ShippingFee}, {FreeShippingThreshold}, {DeliveryDuration}."),
        new("payment", "Payment", PanelPermission.Admin,
            "Bank transfer details. Changing the IBAN sends an e-mail to all admins."),
        new("validation", "Site verification codes", PanelPermission.Admin,
            "Search Console, Bing, Yandex, Meta and Ahrefs \"this site is mine\" codes, written as tags into the head of the home page. " +
            "Whoever supplies the code owns the site (including page removal requests in Search Console): enter only codes from the company's own account and delete codes from accounts that are no longer used."),
        new("measurement", "Visit measurement", PanelPermission.Admin,
            "Google Analytics 4. The code loads only if the visitor accepts it in the cookie banner; no request goes to Google from visitors who decline or do not decide. " +
            "Panel pages are not measured. If the identifier changes, also update the analytics cookie section of the cookie policy."),
    ];

    const string Invisible = "Not shown on the site.";

    public static readonly IReadOnlyList<SettingDefinition> All =
    [
        // Contact and legal details (Content)
        new("CompanyLegalName", "contact", "Company legal name", SettingType.Text,
            "Official legal name. Written into legal texts ({CompanyLegalName}) and the structured data for search engines; not shown in the footer or on the contact page.",
            "Sentences in legal texts that use the legal name are not shown.") { PlaceHolder = true },
        new("Phone", "contact", "Phone", SettingType.Phone,
            "The number customers call, for example +90 212 555 01 00. Shown under the footer logo (tap to call) and in the structured data for search engines.",
            "The phone number is not shown anywhere.") { PlaceHolder = true },
        new("WhatsApp", "contact", "WhatsApp number", SettingType.Phone,
            "The WhatsApp button at the bottom right and the \"Request a quote\" button on product pages write to this number. Include the country code: +90 212 555 01 00.",
            "Cannot be saved empty: the WhatsApp button and quote requests are linked to this number.") { Required = true },
        new("Email", "contact", "E-mail", SettingType.Email,
            "The address customers write to. Shown under the footer logo (tap to open the mail app) and in legal texts ({Email}).",
            "The e-mail address is not shown anywhere.") { PlaceHolder = true },
        new("KepAddress", "contact", "KEP address", SettingType.Email,
            "Registered electronic mail (KEP, a Turkish legal e-mail system) address. Written into the seller details of legal texts and the withdrawal notice instructions ({KepAddress}).",
            "The KEP address is not shown in legal texts.") { PlaceHolder = true },
        new("Address", "contact", "Address", SettingType.LongText,
            "Showroom or head office address; several lines are allowed. Shown in the line under the footer logo (line breaks become spaces) and in legal texts ({Address}).",
            "The address is not shown; sentences in legal texts that use the address are not shown.") { PlaceHolder = true, MaxLength = 500 },
        new("MersisNo", "contact", "MERSIS number", SettingType.Text,
            "The seller's MERSIS number (16 digits, a Turkish company registry number). Written into the seller details of the pre-information form and the distance sales contract ({MersisNo}).",
            "The MERSIS number is not shown in legal texts.") { PlaceHolder = true, MaxLength = 20 },
        new("TaxOffice", "contact", "Tax office", SettingType.Text,
            "The tax office the seller is registered with. Written into the seller details of legal texts ({TaxOffice}).",
            "The tax office is not shown in legal texts.") { PlaceHolder = true, MaxLength = 80 },
        new("TaxNo", "contact", "Tax number", SettingType.Text,
            "Tax identification number (10 digits). Written into the seller details of legal texts ({TaxNo}).",
            "The tax number is not shown in legal texts.") { PlaceHolder = true, MaxLength = 20 },
        new("WorkHours", "contact", "Work hours", SettingType.Text,
            "Shown in the line under the footer logo. For example \"Mon to Fri 09.00-18.00, Sat 10.00-16.00\".", Invisible),
        new("MapLink", "contact", "Map / directions link", SettingType.Url,
            "Google Maps share link.", "The directions link is not shown."),

        // Social media (Content): 8 ready platforms + 2 free fields
        new("Instagram", "social", "Instagram", SettingType.Url, "Full address of the account, for example https://www.instagram.com/example", Social),
        new("Facebook", "social", "Facebook", SettingType.Url, "Full address of the page.", Social),
        new("Linkedin", "social", "LinkedIn", SettingType.Url, "Full address of the company page.", Social),
        new("X", "social", "X (Twitter)", SettingType.Url, "Full address of the account.", Social),
        new("Youtube", "social", "YouTube", SettingType.Url, "Full address of the channel.", Social),
        new("Pinterest", "social", "Pinterest", SettingType.Url, "Full address of the account.", Social),
        new("Tiktok", "social", "TikTok", SettingType.Url, "Full address of the account.", Social),
        new("Houzz", "social", "Houzz", SettingType.Url, "Full address of the profile.", Social),
        new("Free1Name", "social", "Custom account 1: name", SettingType.Text, "Name of a platform that is not in the list.", "Custom account 1 is not shown.") { MaxLength = 40 },
        new("Free1Url", "social", "Custom account 1: address", SettingType.Url, "Full address of that account.", "Custom account 1 is not shown."),
        new("Free2Name", "social", "Custom account 2: name", SettingType.Text, "Name of a platform that is not in the list.", "Custom account 2 is not shown.") { MaxLength = 40 },
        new("Free2Url", "social", "Custom account 2: address", SettingType.Url, "Full address of that account.", "Custom account 2 is not shown."),

        // SEO and sharing (Content)
        new("SiteName", "seo", "Site name", SettingType.Text,
            "Shown at the end of the tab title (\"Product · Site name\"), in the logo alt text, the share card and the structured data for search engines.",
            "Cannot be saved empty.") { Required = true, MaxLength = 80 },
        new("SiteTitle", "seo", "Home title", SettingType.Text,
            "Tab and search result title of the home page; also used on pages that have no title of their own. Keep it under 60 characters.",
            "Cannot be saved empty.") { Required = true, MaxLength = 120 },
        new("SiteDescription", "seo", "Home description", SettingType.LongText,
            "Description shown in search results; also used on pages that have no description of their own. About 160 characters.",
            "Cannot be saved empty.") { Required = true, MaxLength = 320 },
        new("ShareImage", "seo", "Default share image", SettingType.Url,
            "Image shown when a link is shared (about 1200x630); used on pages that have no image of their own.",
            "Cannot be saved empty.") { Required = true },
        new("FooterStripLeft", "seo", "Footer info strip note", SettingType.Text,
            "Left side of the thin strip at the very bottom of the page (for example a group company note). A word written entirely in capital Latin letters (a brand) stays as written.",
            "The left side of the strip stays empty; if both sides are empty and there is no legal link, the strip is not drawn.") { MaxLength = 120 },
        new("CookieBannerText", "seo", "Cookie banner text", SettingType.LongText,
            "Band shown on the first visit. A link to the cookie policy replaces {CookiePolicy} wherever you write it.",
            "Cannot be saved empty: the cookie banner is a legal notice.") { Required = true, MaxLength = 600 },

        // Site texts (Content)
        new("FooterIntro", "texts", "Footer intro text", SettingType.LongText,
            "Not shown in the footer: the left column of the footer only has the logo. The text is stored but not shown anywhere on the site.",
            "No effect: the text is not shown anyway.") { MaxLength = 400 },
        new("FooterVatNote", "texts", "Footer VAT note", SettingType.Text,
            "Not shown in the footer (it was removed together with the intro text). The note is stored but not shown anywhere on the site.",
            "No effect: the note is not shown anyway.") { MaxLength = 120 },
        new("FooterContactTitle", "texts", "Footer contact title", SettingType.Text,
            "Title of the contact box on the right of the footer.", "The title is not shown.") { MaxLength = 80 },
        new("FooterContactText", "texts", "Footer contact text", SettingType.LongText,
            "Short text in the contact box.", "The text is not shown.") { MaxLength = 400 },
        new("FooterContactButton", "texts", "Footer contact button", SettingType.Text,
            "Button text.", "The button is not shown.") { MaxLength = 40 },
        new("FooterContactLink", "texts", "Footer contact button address", SettingType.Url,
            "The page the button goes to, for example /contact/.", "The button is not shown."),
        new("FooterStripRight", "texts", "Footer info strip right note", SettingType.Text,
            "Right side of the thin strip at the very bottom.", "The right side of the strip stays empty; if both sides are empty and there is no legal link, the strip is not drawn.") { MaxLength = 120 },
        new("CategoryTitlePrice", "texts", "Category list title (price order)", SettingType.Text,
            "Title of the product list on a category page; a category whose order was not set in the panel is sorted by price.",
            "The list title is not shown.") { MaxLength = 80 },
        new("CategoryTitleManual", "texts", "Category list title (manual order)", SettingType.Text,
            "Title of the list for a category whose product order was set on the Categories page.",
            "The list title is not shown.") { MaxLength = 80 },
        new("BlogEntry", "texts", "Blog page intro sentence", SettingType.LongText,
            "Shown under the heading on the blog page (/blog); it is also the search engine description and the RSS feed description.",
            "The intro sentence is not shown; the site description is used as the search engine description.") { MaxLength = 300 },

        // Notification recipients (Admin)
        new("QuoteNotificationEmail", "notification", "Quote and contact request recipients", SettingType.EmailList,
            "Requests coming from the forms on the site (they also stay in the panel).",
            "No e-mail is sent for requests; they are visible in the panel."),
        new("SystemWarningEmail", "notification", "System warning recipients", SettingType.EmailList,
            "Critical system warnings, at most once a day.", "Warnings are only visible in the panel."),

        // Commerce (Admin)
        new("ShippingFee", "commerce", "Shipping fee", SettingType.Amount,
            "A single shipping fee per order, VAT included. Use {ShippingFee} in texts.",
            "No shipping fee is set: texts that use {ShippingFee} are not shown.") { PlaceHolder = true, Min = 0 },
        new("FreeShippingThreshold", "commerce", "Free shipping threshold", SettingType.Amount,
            "Shipping is free above this amount. Use {FreeShippingThreshold} in texts (for example \"Free shipping over {FreeShippingThreshold}\").",
            "No free shipping: rows that use {FreeShippingThreshold} (for example \"Free shipping\" in the trust band) are not shown.")
            { PlaceHolder = true, LargeFromZero = true },
        new("DefaultVatRate", "commerce", "Default VAT rate (%)", SettingType.Number,
            "Suggested rate in the new product form (and for the product's first variant), for example 10. If the product already has variants, the new variant suggests their rate. It is only a suggestion: it can be changed in the form and does not touch saved prices.",
            "The most used rate in the catalog is suggested (10% if the catalog is empty).") { Min = 0, Max = 100 },
        new("QuoteValidityDay", "commerce", "Quote validity (days)", SettingType.Number,
            "The validity end date of an incoming request is set this many days ahead.", "No validity date is written to the request.")
            { Min = 1, Max = 365 },
        new("DeliveryDurationEnLateDay", "commerce", "Delivery time: longest (days)", SettingType.Number,
            "Use {DeliveryDuration} (\"at most 30 days, 10 business days on average\") or {DeliveryDurationEnLateDay} in texts.",
            "The longest time is not written in {DeliveryDuration}; if both are empty, texts that use {DeliveryDuration} are not shown.")
            { PlaceHolder = true, Min = 1, Max = 365 },
        new("DeliveryDurationAverageIsDay", "commerce", "Delivery time: average (business days)", SettingType.Number,
            "The second half of the {DeliveryDuration} placeholder.", "The average time is not written in {DeliveryDuration}.")
            { PlaceHolder = true, Min = 1, Max = 365 },
        new("ProductWarrantyYear", "commerce", "Product warranty (years)", SettingType.Number,
            "The single source for the warranty period: the trust band ({ProductWarrantyYear}) and the Warranty row on product pages (the Warranty text below) read this number. " +
            "Change only this to change the period. The legal minimum is 2 years.",
            "The trust band row and the Warranty row for the product warranty are not shown.")
            { PlaceHolder = true, Min = MinimumProductWarrantyYear, Max = 50 },
        new("PartWarrantyYear", "commerce", "Parts warranty (years)", SettingType.Number,
            "Parts warranty period ({PartWarrantyYear}); the trust band and the Warranty text read this number. It cannot be shorter than the product warranty.",
            "The trust band row and the Warranty row for the parts warranty are not shown.")
            { PlaceHolder = true, Min = MinimumProductWarrantyYear, Max = 50 },
        new("DefaultWarrantyText", "commerce", "Warranty text", SettingType.Text,
            "The Warranty row in the technical information section of product pages. Do not type the periods by hand, use placeholders: " +
            "\"{ProductWarrantyYear} years product / {PartWarrantyYear} years parts\".",
            "The Warranty row is not shown on product pages.") { MaxLength = 120 },

        // Payment (Admin)
        new("BankName", "payment", "Bank name", SettingType.Text, "Shown in the transfer details ({BankName}).",
            "The bank name is not written in the transfer details.") { PlaceHolder = true, MaxLength = 120 },
        new("AccountOwner", "payment", "Account owner", SettingType.Text, "Full legal name of the account owner ({AccountOwner}).",
            "The account owner is not written in the transfer details.") { PlaceHolder = true, MaxLength = 200 },
        new("Iban", "payment", "IBAN", SettingType.Iban,
            "IBAN for bank transfers ({Iban}). It is checked before saving; changing it sends an e-mail to all admins.",
            "Bank transfer is not offered as a payment option.") { PlaceHolder = true, OnChangeNotify = true },

        // Site verification codes (Admin); meta names are in ValidationLabels
        new("GoogleValidation", "validation", "Google Search Console", SettingType.ValidationCode,
            "The code from Search Console > Add property > URL prefix > HTML tag method. You can paste the whole tag; only the content value is stored.",
            Unvalidated) { MaxLength = 200 },
        new("BingValidation", "validation", "Bing Webmaster Tools", SettingType.ValidationCode,
            "The code from Bing Webmaster Tools > Add site > HTML meta tag method (msvalidate.01).", Unvalidated) { MaxLength = 200 },
        new("YandexValidation", "validation", "Yandex Webmaster", SettingType.ValidationCode,
            "The code from Yandex Webmaster > Add site > meta tag method.", Unvalidated) { MaxLength = 200 },
        new("MetaValidation", "validation", "Meta (Facebook) domain verification", SettingType.ValidationCode,
            "The code from Meta Business Settings > Brand safety > Domains > meta tag method (facebook-domain-verification).",
            Unvalidated) { MaxLength = 200 },
        new("AhrefsValidation", "validation", "Ahrefs", SettingType.ValidationCode,
            "The code from Ahrefs > Project > Verify ownership > HTML tag method (ahrefs-site-verification).", Unvalidated) { MaxLength = 200 },

        // Visit measurement (Admin)
        new(MeasurementIdKey, "measurement", "Google Analytics 4 measurement id", SettingType.MeasurementId,
            "The measurement id of the web data stream in Analytics > Admin > Data streams, for example G-ABC123DEF4.",
            "Visit measurement is off: the site has no Google Analytics code.") { MaxLength = 20 },
    ];

    /// <summary>Setting key of the Google Analytics 4 measurement id (_Measurement.cshtml).</summary>
    public const string MeasurementIdKey = "Ga4MeasurementId";

    const string Unvalidated = "The tag is not written; that tool cannot verify the site with this method (if it was verified earlier, ownership may be dropped at the next check).";

    /// <summary>Verification setting to the name of the meta tag on the home page (_Seo.cshtml).</summary>
    public static readonly IReadOnlyList<(string Key, string MetaName)> ValidationLabels =
    [
        ("GoogleValidation", "google-site-verification"),
        ("BingValidation", "msvalidate.01"),
        ("YandexValidation", "yandex-verification"),
        ("MetaValidation", "facebook-domain-verification"),
        ("AhrefsValidation", "ahrefs-site-verification"),
    ];

    const string Social = "The account is not shown anywhere; it is not added to the structured data for search engines.";

    /// <summary>Legal minimum warranty period for new goods sold to consumers (Turkish warranty certificate regulation).</summary>
    public const int MinimumProductWarrantyYear = 2;

    public const string Free1Name = "Free1Name";
    public const string Free1Url = "Free1Url";
    public const string Free2Name = "Free2Name";
    public const string Free2Url = "Free2Url";

    static readonly FrozenDictionary<string, SettingDefinition> withkey = All.ToFrozenDictionary(x => x.Key, StringComparer.Ordinal);

    public static SettingDefinition? Find(string key) => withkey.GetValueOrDefault(key);

    /// <summary>The definition in the schema; throws if missing (a coding error).</summary>
    public static SettingDefinition Definition(string key) =>
        withkey.GetValueOrDefault(key) ?? throw new ArgumentException($"No such key in the setting schema: {key}", nameof(key));

    public static SettingGroup Group(string key) => Groups.Single(g => g.Key == key);

    /// <summary>The groups a user can see and edit (role matrix: the group's policy).</summary>
    public static IEnumerable<SettingGroup> VisibleGroups(Func<string, bool> policyVar) => Groups.Where(g => policyVar(g.Role));

    static readonly CultureInfo Tr = CultureInfo.GetCultureInfo("tr-TR");

    /// <summary>
    /// Validates a value from the form according to its type and converts it to the storage format. Empty input is valid unless required ("").
    /// Text fields containing amounts with a currency symbol or percent produce a warning (use placeholders instead of numbers that can change).
    /// </summary>
    public static SettingValidation Validate(SettingDefinition t, string? input)
    {
        var s = (input ?? "").Trim();
        if (s.Length == 0)
            return t.Required ? new("", $"{t.Label} cannot be empty.") : new("", null);
        if (t.Tip is not (SettingType.Iban or SettingType.YesNo) && s.Length > t.Limit)
            return new(s, $"{t.Label} can be at most {t.Limit} characters.");

        switch (t.Tip)
        {
            case SettingType.Text:
                if (s.Contains('\n') || s.Contains('\r')) return new(s, $"{t.Label} must be a single line.");
                return TextResult(t, s);

            case SettingType.LongText:
                return TextResult(t, s.Replace("\r\n", "\n", StringComparison.Ordinal));

            case SettingType.Amount:
            {
                if (!AmountText.TryRead(s, out var d)) return new(s, $"{t.Label}: the amount could not be read (for example 1.250 or 1.250,50).");
                d = MoneyMath.Round(d);
                if (t.LargeFromZero && d <= 0) return new(s, $"{t.Label} cannot be zero or negative; leave it empty instead.");
                if (d < 0) return new(s, $"{t.Label} cannot be negative.");
                if (t.Min is { } least && d < least) return new(s, $"{t.Label} must be at least {least.ToString("N0", Tr)}.");
                if (t.Max is { } many && d > many) return new(s, $"{t.Label} can be at most {many.ToString("N0", Tr)}.");
                return new(d.ToString("0.##", CultureInfo.InvariantCulture), null);
            }

            case SettingType.Number:
            {
                if (!int.TryParse(s.Replace(".", "", StringComparison.Ordinal), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var n))
                    return new(s, $"{t.Label} must be a whole number.");
                if (t.Min is { } least && n < least) return new(s, $"{t.Label} must be at least {least}.");
                if (t.Max is { } many && n > many) return new(s, $"{t.Label} can be at most {many}.");
                return new(n.ToString(CultureInfo.InvariantCulture), null);
            }

            case SettingType.YesNo:
                return s.ToLowerInvariant() switch
                {
                    "true" or "yes" or "on" or "1" => new("true", null),
                    "false" or "no" or "off" or "0" => new("false", null),
                    _ => new(s, $"{t.Label}: choose yes or no."),
                };

            case SettingType.Email:
                return EmailValid(s) ? new(s, null) : new(s, $"{t.Label}: enter a valid e-mail address.");

            case SettingType.EmailList:
            {
                var addresses = s.Split([',', ';', '\n'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
                // The recipient list is written into the mail header: an address with Turkish letters before the @ cannot be sent to (see EmailMessage.AddressWritable).
                var faulty = addresses.FirstOrDefault(a => !EmailValid(a) || !EmailMessage.AddressWritable(a));
                if (faulty is not null) return new(s, $"{t.Label}: \"{faulty}\" is not a valid e-mail address (Turkish letters are not allowed before the @).");
                return new(string.Join(", ", addresses.Distinct(StringComparer.OrdinalIgnoreCase)), null);
            }

            case SettingType.Phone:
                return PhoneDigits(s) is null
                    ? new(s, $"{t.Label}: the phone number must have 10 to 15 digits (for example 0212 555 01 00 or +90 212 555 01 00).")
                    : new(s, null);

            case SettingType.Url:
                return AddressValid(s) ? new(s, null) : new(s, $"{t.Label}: enter a site path (/contact/) or an address starting with https://.");

            case SettingType.ValidationCode:
                return ValidationCodeRead(s) is { } code
                    ? new(code, null)
                    : new(s, $"{t.Label}: paste the code or the whole meta tag (only letters, digits and - _ . = + / are allowed).");

            case SettingType.MeasurementId:
                return MeasurementIdRead(s) is { } measurement
                    ? new(measurement, null)
                    : new(s, $"{t.Label}: enter a measurement id starting with G- (for example G-ABC123DEF4).");

            case SettingType.Iban:
                return Shared.Iban.Normalize(s) is { } iban
                    ? new(iban, null)
                    : new(s, $"{t.Label}: invalid IBAN (a Turkish IBAN starts with TR and has 26 characters; the check digits do not match).");
        }
        return new(s, null);
    }

    /// <summary>
    /// Cross-field rules (after the single-field checks, using the values to be saved for the group): a custom social account needs
    /// both name and address. Key to error; empty if no rule is broken.
    /// </summary>
    public static IReadOnlyDictionary<string, string> CrossAudit(IReadOnlyDictionary<string, string> values)
    {
        var errors = new Dictionary<string, string>(StringComparer.Ordinal);
        string D(string a) => values.GetValueOrDefault(a) ?? "";
        foreach (var (name, url, no) in new[] { (Free1Name, Free1Url, 1), (Free2Name, Free2Url, 2) })
        {
            if (!values.ContainsKey(name) && !values.ContainsKey(url)) continue;
            if (D(name).Length > 0 && D(url).Length == 0) errors[url] = $"Custom account {no}: if you enter a name, enter the address too.";
            else if (D(url).Length > 0 && D(name).Length == 0) errors[name] = $"Custom account {no}: if you enter an address, enter the name too.";
        }
        // The parts warranty cannot be shorter than the product warranty (when both are in this group and filled in).
        if (int.TryParse(D("ProductWarrantyYear"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var product)
            && int.TryParse(D("PartWarrantyYear"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var part) && part < product)
            errors["PartWarrantyYear"] = "The parts warranty cannot be shorter than the product warranty.";
        return errors;
    }

    static SettingValidation TextResult(SettingDefinition t, string s)
    {
        var unknown = PlaceHolders.Unknowns(s, allowedCustom: t.Key == "CookieBannerText" ? [PlaceHolders.CookiePolicy] : []).ToList();
        if (unknown.Count > 0)
            return new(s, $"{t.Label}: unknown placeholder {string.Join(", ", unknown.Select(b => "{" + b + "}"))}.");
        return new(s, null, PlaceHolders.AmountWarning(s));
    }

    static readonly Regex MetaContent = new("""content\s*=\s*["']([^"']*)["']""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    static readonly Regex CodeCharacters = new("^[A-Za-z0-9_.=+/-]{4,200}$", RegexOptions.CultureInvariant);

    /// <summary>
    /// Verification code: a plain code or a whole &lt;meta ... content="..."&gt; tag. Returns the code to store, or null if invalid.
    /// The character set is kept narrow because the value is written into the head of the home page.
    /// </summary>
    public static string? ValidationCodeRead(string s)
    {
        var t = s.Trim();
        if (t.StartsWith('<'))
        {
            var m = MetaContent.Match(t);
            if (!m.Success) return null;
            t = m.Groups[1].Value.Trim();
        }
        return CodeCharacters.IsMatch(t) ? t : null;
    }

    static readonly Regex MeasurementIdPattern = new("^G-[A-Z0-9]{6,15}$", RegexOptions.CultureInvariant);

    /// <summary>GA4 measurement id (also accepts "g-abc123", converted to upper case); null if invalid. The pattern is narrow because the value is written into a script.</summary>
    public static string? MeasurementIdRead(string s)
    {
        var t = s.Trim().ToUpperInvariant();
        return MeasurementIdPattern.IsMatch(t) ? t : null;
    }

    public static bool EmailValid(string s) =>
        MailAddress.TryCreate(s, out var m) && m.Address == s && m.Host.Contains('.', StringComparison.Ordinal) && !s.Contains(' ', StringComparison.Ordinal);

    /// <summary>Site-relative path ("/x", not starting with "//") or an absolute http(s) address.</summary>
    public static bool AddressValid(string s)
    {
        if (s.Length == 0 || s.Any(char.IsWhiteSpace)) return false;
        if (s.StartsWith('/')) return !s.StartsWith("//", StringComparison.Ordinal) && !s.StartsWith("/\\", StringComparison.Ordinal);
        return Uri.TryCreate(s, UriKind.Absolute, out var u) && (u.Scheme == Uri.UriSchemeHttps || u.Scheme == Uri.UriSchemeHttp) && u.Host.Length > 0;
    }

    /// <summary>
    /// Digits to use in links (wa.me, tel:): "0212 555 01 00" becomes "902125550100", "+90 ..." becomes "90...". Null unless
    /// the number has 10 to 15 digits.
    /// </summary>
    public static string? PhoneDigits(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        var t = s.Trim();
        if (t.Any(c => !(char.IsAsciiDigit(c) || c is ' ' or '+' or '(' or ')' or '-' or '.'))) return null;
        if (t.LastIndexOf('+') > 0) return null; // a plus sign is only allowed at the start, once
        var r = new string(t.Where(char.IsAsciiDigit).ToArray());
        if (!t.StartsWith('+'))
        {
            if (r.StartsWith("00", StringComparison.Ordinal)) r = r[2..];
            else if (r.StartsWith('0') && r.Length == 11) r = "90" + r[1..];
            else if (r.Length == 10) r = "90" + r;
        }
        return r.Length is >= 10 and <= 15 ? r : null;
    }
}
