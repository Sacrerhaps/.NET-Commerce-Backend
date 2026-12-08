using System.Text.RegularExpressions;

namespace CommerceBackend.Web.Models;

/// <summary>
/// A swatch group and its colors that can be chosen on a product page. Catalog includes only ACTIVE colors of ACTIVE groups.
/// The storefront shows PriceDifference next to the color name only; it is not added to any total.
/// </summary>
public sealed record StorefrontColorGroup(int Id, string Name, bool Required, IReadOnlyList<StorefrontColor> Colors);

public sealed record StorefrontColor(int Id, string Name, string? SwatchCode, string? Style, bool Default, decimal PriceDifference);

public static partial class ColorView
{
    /// <summary>
    /// CSS for the color dot: the sample image if present, else the hex, else null (empty dot). Stored values enter the
    /// style only after validation: the path must be root-relative with safe characters, the hex must be #RRGGBB.
    /// </summary>
    public static string? Style(string? imagePath, string? hex)
    {
        if (ImagePath(imagePath) is { } g) return $"background-image:url('{g}');background-size:cover;background-position:center";
        if (HexCode(hex) is { } h) return "background:" + h;
        return null;
    }

    /// <summary>The sample image path if it is safe (root-relative, safe characters only), else null.</summary>
    public static string? ImagePath(string? imagePath) => imagePath is { Length: > 0 } g && SafePath().IsMatch(g) ? g : null;

    /// <summary>The hex code if it is exactly #RRGGBB, else null.</summary>
    public static string? HexCode(string? hex) => hex is { Length: > 0 } h && HexPattern().IsMatch(h) ? h : null;

    [GeneratedRegex(@"^/[A-Za-z0-9/_.\-]+$", RegexOptions.CultureInvariant)]
    private static partial Regex SafePath();

    [GeneratedRegex("^#[0-9A-Fa-f]{6}$", RegexOptions.CultureInvariant)]
    private static partial Regex HexPattern();
}
