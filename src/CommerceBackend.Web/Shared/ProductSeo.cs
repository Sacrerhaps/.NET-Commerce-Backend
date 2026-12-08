using CommerceBackend.Web.Data;

namespace CommerceBackend.Web.Shared;

/// <summary>
/// Page title and meta description of a product, computed in one place: the storefront prints them and the panel SEO tab uses
/// the same functions to show the automatic value and a search preview. When the field is left empty in the panel:
///   title       "{product name} · {primary category}"; if that exceeds 60 characters with the site name suffix, only "{product name}"
///   description "{product name}: {first sentence of the short description}" (a readable feature sentence if the short description is a
///               technical feature line), plus a price/quote sentence if it fits; with no short description, the name and price
///               (no price for quote products).
/// The site layout appends " · {site name}" to the page title; the preview does too. The site name is a setting and the caller passes it.
/// </summary>
public static class ProductSeo
{
    /// <summary>Approximate lengths Google shows in results without truncating (the panel counter warns against these).</summary>
    public const int TitleSuggested = 60;
    public const int DescriptionSuggested = 160;

    /// <summary>Suffix the site layout appends to the page title.</summary>
    public static string SiteSuffix(string? siteName) => " · " + siteName;

    /// <summary>When siteName is given, the whole page title (with the site suffix) is measured; the category is dropped if it does not fit.</summary>
    public static string AutomaticTitle(string name, string? category, string? siteName = null)
    {
        if (string.IsNullOrWhiteSpace(category)) return name.Trim();
        var full = $"{name.Trim()} · {category.Trim()}";
        var extra = string.IsNullOrWhiteSpace(siteName) ? 0 : SiteSuffix(siteName).Length;
        return full.Length + extra <= TitleSuggested ? full : name.Trim();
    }

    public static string Title(string? metaTitle, string name, string? category, string? siteName = null) =>
        string.IsNullOrWhiteSpace(metaTitle) ? AutomaticTitle(name, category, siteName) : metaTitle.Trim();

    /// <summary>Automatic description. price: VAT included price of the variant the storefront shows (null if none).</summary>
    public static string AutomaticDescription(string name, string? shortDescription, SalesType salesType, decimal? price, string? siteName)
    {
        // An all-caps technical line ("ALUMINIUM LEG / 3D CONFIGURED ARM") should not shout in search results, so it is written as a readable feature sentence.
        var features = ProductFeatures.List(shortDescription);
        var sentence = features.Count > 0 ? ProductFeatures.Sentence(features) : FirstSentence(shortDescription);
        if (sentence is { Length: > 0 })
        {
            // The product name should show in search results; the closing sentence is added only if it fits (price or quote).
            var body = $"{name.Trim()}: {SmallStart(sentence)}";
            if (body[^1] is not ('.' or '!' or '?' or '…')) body += ".";
            var closing = salesType == SalesType.Sales && price is not null
                ? " Price and delivery info on the product page."
                : " Request a quote for price and delivery info.";
            return body.Length + closing.Length <= DescriptionSuggested ? body + closing : Shorten(body, DescriptionSuggested);
        }
        var last = string.IsNullOrWhiteSpace(siteName) ? "" : $" {siteName.Trim()}.";
        return salesType == SalesType.Sales && price is { } f
            ? $"{name.Trim()} · {MoneyMath.Show(f)} (VAT included).{last}"
            : $"{name.Trim()} · Request a quote for price and delivery info.{last}";
    }

    public static string Description(string? metaDescription, string name, string? shortDescription, SalesType salesType, decimal? price, string? siteName) =>
        string.IsNullOrWhiteSpace(metaDescription) ? AutomaticDescription(name, shortDescription, salesType, price, siteName) : metaDescription.Trim();

    static readonly System.Globalization.CultureInfo Tr = System.Globalization.CultureInfo.GetCultureInfo("tr-TR");

    /// <summary>Lower-cases the first letter ("Gray body" becomes "gray body"); leaves it if the first word is an abbreviation or code (MDF, 3D, PL 30).</summary>
    static string SmallStart(string text)
    {
        var m = text.Trim();
        if (m.Length < 2 || !char.IsUpper(m[0]) || !char.IsLower(m[1])) return m;
        return char.ToLower(m[0], Tr) + m[1..];
    }

    /// <summary>First sentence of the text (up to ". ", "! ", "? " or the end of the line); null if empty.</summary>
    public static string? FirstSentence(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var m = text.Trim().Replace('\n', ' ').Replace('\r', ' ');
        for (var i = 0; i < m.Length - 1; i++)
            if (m[i] is '.' or '!' or '?' && char.IsWhiteSpace(m[i + 1]) && !(m[i] == '.' && i > 0 && char.IsAsciiDigit(m[i - 1])))
                return m[..(i + 1)].Trim();
        return m;
    }

    /// <summary>Cuts text over the limit at a word boundary and appends "…".</summary>
    public static string Shorten(string text, int limit)
    {
        if (text.Length <= limit) return text;
        var cut = text.LastIndexOf(' ', limit - 1);
        return (cut > limit / 2 ? text[..cut] : text[..(limit - 1)]).TrimEnd(' ', ',', ';', ':') + "…";
    }
}
