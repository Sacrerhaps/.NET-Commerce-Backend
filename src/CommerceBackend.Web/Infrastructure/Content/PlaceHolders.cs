using System.Collections.Frozen;
using System.Text.RegularExpressions;

namespace CommerceBackend.Web.Infrastructure.Content;

/// <summary>Result of placeholder resolution. Missing: the text has a placeholder with an empty value (the text is not shown).</summary>
public readonly record struct ResolutionResult(string? Text, bool Missing);

/// <summary>
/// Placeholders in texts: numbers that can change are not typed into texts. A name such as "{ShippingFee}" is replaced with the value of the
/// setting marked PlaceHolder in SettingSchema; {DeliveryDuration} is built from the two delivery settings. Rules:
///   - A text with an empty placeholder is not shown (no half sentences); in a section row the whole row is hidden.
///   - Unknown names are rejected when saving (Unknowns); on the storefront they stay as written.
///   - The value itself is not scanned again (single level).
/// Legal texts and e-mail templates use the same resolution.
/// </summary>
public static partial class PlaceHolders
{
    /// <summary>Name built from the two delivery time settings.</summary>
    public const string DeliveryDuration = "DeliveryDuration";

    /// <summary>Only in the cookie banner text: where the cookie policy link goes (the banner draws the link).</summary>
    public const string CookiePolicy = "CookiePolicy";

    [GeneratedRegex(@"\{([A-Za-z][A-Za-z0-9]*)\}")]
    private static partial Regex Pattern();

    // Number followed by a currency symbol or percent, or the reverse (for example "30.000₺", "%10", "₺ 1.250"; Turkish formats).
    [GeneratedRegex(@"\d[\d.,]*\s*(₺|TL\b|%)|(₺|%)\s*\d", RegexOptions.IgnoreCase)]
    private static partial Regex Amount();

    /// <summary>All names that can be used in texts.</summary>
    public static readonly FrozenSet<string> Names = SettingSchema.All.Where(t => t.PlaceHolder).Select(t => t.Key)
        .Append(DeliveryDuration).ToFrozenSet(StringComparer.Ordinal);

    /// <summary>Placeholder names in the text (in order, without duplicates).</summary>
    public static IEnumerable<string> Passed(string? text) =>
        string.IsNullOrEmpty(text) ? [] : Pattern().Matches(text).Select(m => m.Groups[1].Value).Distinct(StringComparer.Ordinal);

    /// <summary>Names in the text that are not recognized (an error when saving).</summary>
    public static IEnumerable<string> Unknowns(string? text, IReadOnlyCollection<string>? allowedCustom = null) =>
        Passed(text).Where(a => !Names.Contains(a) && (allowedCustom is null || !allowedCustom.Contains(a)));

    /// <summary>Warning text if the text has a number written with ₺ or %; it does not block saving.</summary>
    public static string? AmountWarning(string? text) =>
        text is not null && Amount().IsMatch(Pattern().Replace(text, ""))
            ? "The text contains a number with ₺ or %. Use a placeholder for amounts that can change, for example {FreeShippingThreshold}; the text then updates itself when the amount changes."
            : null;

    /// <summary>
    /// Replaces placeholders with their values. If value(name) returns empty or null, Missing is set and Text becomes null. Unknown names
    /// stay as written. Empty text: Text null, Missing false.
    /// </summary>
    public static ResolutionResult Resolve(string? text, Func<string, string?> value)
    {
        if (string.IsNullOrWhiteSpace(text)) return new(null, false);
        if (text.IndexOf('{', StringComparison.Ordinal) < 0) return new(text, false);
        var missing = false;
        var result = Pattern().Replace(text, m =>
        {
            var name = m.Groups[1].Value;
            if (!Names.Contains(name)) return m.Value;
            var d = value(name);
            if (string.IsNullOrWhiteSpace(d)) { missing = true; return ""; }
            return d;
        });
        return missing ? new(null, true) : new(result, false);
    }
}
