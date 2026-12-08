using System.Text;
using System.Text.Encodings.Web;
using System.Text.RegularExpressions;
using System.Text.Unicode;
using Microsoft.AspNetCore.Html;

namespace CommerceBackend.Web.Infrastructure.Content;

/// <summary>Small helpers that format plain text from the panel for the storefront (the output is always encoded HTML).</summary>
public static partial class StorefrontText
{
    /// <summary>Same setting as the Razor encoder (Program.cs): Turkish letters stay as they are, &lt; &gt; &amp; " ' are encoded.</summary>
    static readonly HtmlEncoder Encoder = HtmlEncoder.Create(UnicodeRanges.All);

    /// <summary>Safely writes plain text as HTML (same encoding as the rest of the storefront).</summary>
    public static string Encode(string text) => Encoder.Encode(text);

    [GeneratedRegex(@"\b[A-Z]{2,}\b")]
    private static partial Regex LatinLarge();

    /// <summary>
    /// Wraps a word written in all capital Latin letters (brand, abbreviation) in k-latin, so that places that apply text-transform
    /// uppercase keep it as written instead of applying the Turkish rule ("i" to dotted capital I). The remaining text is HTML encoded.
    /// </summary>
    public static IHtmlContent LatinKeep(string? text)
    {
        if (string.IsNullOrEmpty(text)) return HtmlString.Empty;
        var b = new StringBuilder();
        var last = 0;
        foreach (Match m in LatinLarge().Matches(text))
        {
            b.Append(Encode(text[last..m.Index]));
            b.Append("<span class=\"k-latin\">").Append(Encode(m.Value)).Append("</span>");
            last = m.Index + m.Length;
        }
        b.Append(Encode(text[last..]));
        return new HtmlString(b.ToString());
    }

    /// <summary>
    /// Cookie banner text: a link to the cookie policy replaces {CookiePolicy} (address and name come from the legal text type).
    /// The text is encoded; without the placeholder it is plain text.
    /// </summary>
    public static IHtmlContent CookieText(string? text)
    {
        if (string.IsNullOrEmpty(text)) return HtmlString.Empty;
        var info = LegalTextInfo.Find(Data.LegalTextType.Cookie);
        var connection = $"<a href=\"{Encode(info.Path)}\">{Encode(info.Name)}</a>";
        var parts = text.Split("{" + PlaceHolders.CookiePolicy + "}");
        return new HtmlString(string.Join(connection, parts.Select(Encode)));
    }
}
