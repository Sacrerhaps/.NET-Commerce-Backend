using CommerceBackend.Web.Data;

namespace CommerceBackend.Web.Infrastructure.Content;

/// <summary>
/// Storefront address and official name of each legal text type (the route lives in code, the text in the panel). The "legal text"
/// target of a menu item and the {CookiePolicy} link in the cookie banner read from here. Addresses end with a slash
/// so they match the paths of existing links.
/// </summary>
public static class LegalTextInfo
{
    public sealed record Info(LegalTextType Type, string Name, string Path);

    public static readonly IReadOnlyList<Info> All =
    [
        new(LegalTextType.OnNotice, "Pre-information form", "/on-notice-form/"),
        new(LegalTextType.DistanceContract, "Distance sales agreement", "/distance-sales-agreement/"),
        new(LegalTextType.Refund, "Cancellation and refund conditions", "/cancel-and-refund-conditions/"),
        new(LegalTextType.MembershipAgreement, "Membership agreement", "/membership-agreement/"),
        new(LegalTextType.Privacy, "Privacy agreement", "/privacy-agreement/"),
        new(LegalTextType.DataProtection, "Personal data protection notice", "/data-protection/"),
        new(LegalTextType.Cookie, "Cookie policy", "/cookie-policy/"),
        new(LegalTextType.UsageGuide, "Usage guide", "/usage-guide/"),
        new(LegalTextType.WarrantyTerms, "Warranty terms", "/warranty-terms/"),
        new(LegalTextType.DeliveryTerms, "Delivery terms", "/delivery-terms/"),
        new(LegalTextType.CommercialMessageEmail, "E-mail message consent text", "/email-message-confirmation/"),
        new(LegalTextType.CommercialMessageSms, "SMS message consent text", "/sms-message-confirmation/"),
        new(LegalTextType.CommercialMessageCall, "Phone call consent text", "/call-confirmation/"),
    ];

    public static Info Find(LegalTextType type) => All.Single(b => b.Type == type);

    /// <summary>The type for a storefront address ("/data-protection" or "/data-protection/"); null if none.</summary>
    public static Info? FindPath(string? path) =>
        path is null ? null : All.FirstOrDefault(b => string.Equals(b.Path.Trim('/'), path.Trim('/'), StringComparison.Ordinal));

    /// <summary>Placeholder names that can be used in a legal text (excluding {CookiePolicy}, which is specific to the cookie banner).</summary>
    public static IReadOnlyList<string> AvailablePlaceHolders { get; } =
        PlaceHolders.Names.Where(a => a != PlaceHolders.CookiePolicy).Order(StringComparer.Ordinal).ToList();
}
