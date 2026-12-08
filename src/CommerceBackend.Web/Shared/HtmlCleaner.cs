using System.Net;
using System.Text.RegularExpressions;
using AngleSharp.Dom;
using Ganss.Xss;

namespace CommerceBackend.Web.Shared;

/// <summary>
/// Server-side cleaning of rich text fields (product description; category guide text can use it too). The allowed markup is
/// deliberately small: paragraph, line break, bold, italic, H2/H3, bulleted and numbered lists, link. The only attribute kept is the
/// href of a link (http, https, mailto, phone or a path inside the site); style, class, on* events, script, iframe and javascript:
/// addresses are removed. The text of a disallowed tag (span, font, …) stays, the tag goes.
/// Text outside blocks and inline formatting (for example a first line typed into the editor) is wrapped into a paragraph, so the
/// storefront always renders the same paragraph layout.
/// The panel cleans on save and the storefront cleans again before output (the description may be written by a tool outside the panel).
/// Library: HtmlSanitizer (MIT) and its dependency AngleSharp (MIT); the licenses are listed in Directory.Packages.props.
/// Configuration is done in the constructor and only Sanitize is called afterwards (thread safe).
/// </summary>
/// </summary>
public static partial class HtmlCleaner
{
    static readonly string[] AllowedLabels = ["p", "br", "strong", "b", "em", "i", "h2", "h3", "ul", "ol", "li", "a"];

    /// <summary>Tags whose content must not stay even as text (KeepChildNodes would unwrap them too).</summary>
    static readonly HashSet<string> ContentDiscarded = new(StringComparer.OrdinalIgnoreCase)
    {
        "script", "style", "iframe", "object", "embed", "template", "noscript", "svg", "math", "textarea", "select", "button",
    };

    /// <summary>Blocks allowed at the root; other root nodes are wrapped into a paragraph.</summary>
    static readonly HashSet<string> Blocks = new(StringComparer.OrdinalIgnoreCase) { "p", "h2", "h3", "ul", "ol" };

    static readonly HtmlSanitizer Cleaner = Setup();

    static HtmlSanitizer Setup()
    {
        var s = new HtmlSanitizer { KeepChildNodes = true };
        s.AllowedTags.Clear();
        foreach (var e in AllowedLabels) s.AllowedTags.Add(e);
        s.AllowedAttributes.Clear();
        s.AllowedAttributes.Add("href");
        s.AllowedSchemes.Clear();
        foreach (var schema in new[] { "http", "https", "mailto", "phone" }) s.AllowedSchemes.Add(schema);
        s.AllowedCssProperties.Clear();
        s.AllowedAtRules.Clear();
        s.AllowedClasses.Clear();
        s.RemovingTag += (_, e) =>
        {
            if (ContentDiscarded.Contains(e.Tag.LocalName)) e.Tag.TextContent = "";
        };
        s.PostProcessDom += (_, e) => WrapInParagraph(e.Document.Body);
        return s;
    }

    /// <summary>Collects consecutive root text and inline nodes (b, i, a, br, li outside a list, …) into a single paragraph.</summary>
    static void WrapInParagraph(IElement? body)
    {
        if (body?.Owner is not { } document) return;
        IElement? paragraph = null;
        foreach (var d in body.ChildNodes.ToList())
        {
            if (d is IElement e && Blocks.Contains(e.LocalName))
            {
                paragraph = null;
                continue;
            }
            if (paragraph is null)
            {
                if (d is IText t && string.IsNullOrWhiteSpace(t.Data)) continue; // whitespace between blocks
                paragraph = document.CreateElement("p");
                body.InsertBefore(paragraph, d);
            }
            paragraph.AppendChild(d);
        }
    }

    /// <summary>
    /// Cleaned HTML; null when there is no readable text (empty, only whitespace or empty paragraphs). Div lines produced by editors become
    /// paragraphs, H1 becomes H2 and H4 to H6 become H3 (the single H1 of a page is the product name).
    /// </summary>
    public static string? Clear(string? html)
    {
        if (string.IsNullOrWhiteSpace(html)) return null;
        var on = DivStartup().Replace(html, "<p");
        on = DivClosing().Replace(on, "</p>");
        on = H1Startup().Replace(on, "<h2");
        on = H1Closing().Replace(on, "</h2>");
        on = AltTitleStartup().Replace(on, "<h3");
        on = AltTitleClosing().Replace(on, "</h3>");
        var clean = EmptyParagraph().Replace(Cleaner.Sanitize(on), "").Trim();
        return PlainText(clean).Length == 0 ? null : clean;
    }

    /// <summary>Text with tags removed, HTML entities decoded and whitespace collapsed (for word counts and warnings).</summary>
    public static string PlainText(string? html)
    {
        if (string.IsNullOrEmpty(html)) return "";
        var text = WebUtility.HtmlDecode(Label().Replace(html, " "));
        return Gap().Replace(text, " ").Trim();
    }

    /// <summary>Word count of a text (used by the publication check warning about a description shorter than 50 words).</summary>
    public static int WordCount(string? html) =>
        PlainText(html).Split(' ', StringSplitOptions.RemoveEmptyEntries).Count(k => k.Any(char.IsLetterOrDigit));

    [GeneratedRegex(@"<div\b", RegexOptions.IgnoreCase)]
    private static partial Regex DivStartup();

    [GeneratedRegex(@"</div\s*>", RegexOptions.IgnoreCase)]
    private static partial Regex DivClosing();

    [GeneratedRegex(@"<h1\b", RegexOptions.IgnoreCase)]
    private static partial Regex H1Startup();

    [GeneratedRegex(@"</h1\s*>", RegexOptions.IgnoreCase)]
    private static partial Regex H1Closing();

    [GeneratedRegex(@"<h[4-6]\b", RegexOptions.IgnoreCase)]
    private static partial Regex AltTitleStartup();

    [GeneratedRegex(@"</h[4-6]\s*>", RegexOptions.IgnoreCase)]
    private static partial Regex AltTitleClosing();

    [GeneratedRegex(@"<p>(\s|&nbsp;|<br>)*</p>")]
    private static partial Regex EmptyParagraph();

    [GeneratedRegex(@"<[^>]*>")]
    private static partial Regex Label();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Gap();
}
