using System.Collections.Frozen;
using System.Text.RegularExpressions;
using CommerceBackend.Web.Data;
using Microsoft.AspNetCore.Mvc.ViewFeatures;

namespace CommerceBackend.Web.Infrastructure.Content;

/// <summary>
/// Address rules for pages: fixed pages have their route in code, a free page gets "/{slug}". A free page address cannot
/// collide with a route in code or a static folder.
/// </summary>
public static partial class PageAddresses
{
    /// <summary>Route names of the fixed pages (SitePage.Key).</summary>
    public static readonly IReadOnlyList<string> FixedKeys = ["about", "contact", "delivery-and-damage", "showroom"];

    public const int MaxSlugLength = 64;

    /// <summary>Single-segment paths defined in code (pages, file types, placeholders); a free page cannot use one of them.</summary>
    static readonly FrozenSet<string> Reserved = new[]
    {
        "products", "product", "admin", "health", "cart", "account", "payment", "order", "orders", "login", "logout", "notfound", "error",
        "media", "img", "css", "js", "fonts", "lib", "robots.txt", "sitemap.xml", "llms.txt", "favicon.ico", "api", "category", "categories",
        "en", "fr", "de", "ru", "tr", "blog", "search", "search", "swatch", "request", "dealer-ol",
    }.ToFrozenSet(StringComparer.Ordinal);

    [GeneratedRegex("^[a-z0-9]+(-[a-z0-9]+)*$")]
    private static partial Regex SlugPattern();

    /// <summary>Address format: lowercase letters (a-z), digits and single dashes, no dash at the start or end (blog post addresses use it too).</summary>
    public static bool SlugFormatValid(string s) => SlugPattern().IsMatch(s);

    /// <summary>Suggests an address from a title: lowercase, Turkish letters are transliterated, spaces become dashes.</summary>
    public static string SlugOner(string? title) => Shared.SlugManufacturer.Generate(title ?? "");

    /// <summary>
    /// Validates a free page address: lowercase letters, digits and dashes; it cannot be a fixed page name, a legal text address,
    /// a route in code or a static folder name. Returns an error text or null.
    /// </summary>
    public static string? SlugError(string? slug, IEnumerable<string>? staticNames = null)
    {
        if (string.IsNullOrWhiteSpace(slug)) return "The page address cannot be empty.";
        if (slug.Length > MaxSlugLength) return $"The page address can have at most {MaxSlugLength} characters.";
        if (!SlugFormatValid(slug)) return "The page address can only contain lowercase letters (a-z), digits and dashes. Do not use spaces or accented letters (for example autumn-campaign).";
        if (FixedKeys.Contains(slug, StringComparer.Ordinal)) return $"\"{slug}\" is the address of a fixed page. Choose a different address.";
        if (LegalTextInfo.All.Any(b => b.Path.Trim('/') == slug)) return $"\"{slug}\" is the address of a legal text. Choose a different address.";
        if (Reserved.Contains(slug) || (staticNames?.Contains(slug, StringComparer.OrdinalIgnoreCase) ?? false))
            return $"\"{slug}\" is an address the site uses itself. Choose a different address.";
        return null;
    }

    /// <summary>Folder and file names at the root of wwwroot (to detect conflicts with static addresses).</summary>
    public static IReadOnlyList<string> StaticNames(IWebHostEnvironment environment) =>
        environment.WebRootFileProvider.GetDirectoryContents("").Select(x => x.Name).ToList();

    /// <summary>Fills the page title, description, share image, canonical address and robots value for a page (fixed, free and preview pages).</summary>
    public static void MetaApply(ViewDataDictionary vd, StorefrontPage page, IReadOnlyList<StorefrontSection> sections, SiteAddress site, SettingReader setting)
    {
        var login = sections.FirstOrDefault(b => b.Type.Key == SectionTypes.PageEntry)?.Text("text");
        if (page.MetaTitle is { Length: > 0 } title) vd["FullTitle"] = title;
        else if (page.Type != PageType.Home) vd["Title"] = page.Title; // the home page title comes from the site setting
        if (page.MetaDescription is { Length: > 0 } description) vd["Description"] = description;
        else if (login is not null && page.InIndex) vd["Description"] = login; // the intro sentence of a ready page becomes the description; a "coming soon" page keeps the site description
        if (page.ShareImage is { Length: > 0 } image) vd["Image"] = image;
        if (StorefrontContent.PageAddress(page) is { } address)
        {
            vd["Canonical"] = address;
        }
        if (!page.InIndex) vd["Robots"] = "noindex,follow";
    }
}

/// <summary>Model of the fixed and free page template (Pages/Shared/_PageBody).</summary>
public sealed record PageBodyModel(StorefrontPage SitePage, IReadOnlyList<StorefrontSection> Sections)
{
    /// <summary>Intro sentence under the title (page intro section); null when missing or empty.</summary>
    public string? Login => Sections.FirstOrDefault(b => b.Type.Key == SectionTypes.PageEntry)?.Text("text");
}
