using System.Globalization;
using System.Text.RegularExpressions;
using CommerceBackend.Web.Infrastructure;

namespace CommerceBackend.Web.Models;

/// <summary>
/// One group of swatches and its samples. Catalog includes only ACTIVE colors of ACTIVE groups. Colors without a sample
/// (no image, no hex) are still listed: the code and name are information for whoever reads the swatch card.
/// </summary>
public sealed record StorefrontSwatchGroup(int Id, string Name, IReadOnlyList<StorefrontSwatchColor> Colors)
{
    /// <summary>
    /// Series headings of the group. If color names look like "Series No" ("York 14312"), consecutive colors of the same series
    /// are grouped under one title. With fewer than two series, or names not in that form, a single untitled list (Title null) is returned.
    /// </summary>
    public IReadOnlyList<StorefrontSwatchSeries> Series()
    {
        var series = Colors.Select(r => StorefrontSwatchColor.SeriesName(r.Name)).ToList();
        var separate = series.OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).Count();
        if (separate < 2 || series.Any(s => s is null)) return [new StorefrontSwatchSeries(null, Colors)];

        var sets = new List<(string Title, List<StorefrontSwatchColor> Colors)>();
        for (var i = 0; i < Colors.Count; i++)
        {
            if (sets.Count > 0 && string.Equals(sets[^1].Title, series[i], StringComparison.OrdinalIgnoreCase))
                sets[^1].Colors.Add(Colors[i]);
            else
                sets.Add((series[i]!, [Colors[i]]));
        }
        return sets.Select(k => new StorefrontSwatchSeries(k.Title, k.Colors)).ToList();
    }
}

public sealed record StorefrontSwatchSeries(string? Title, IReadOnlyList<StorefrontSwatchColor> Colors);

/// <summary>
/// A swatch sample. Image: site path of the sample image (validated) or null. Hex: validated #RRGGBB or null.
/// Code: the manufacturer's swatch code (may be empty).
/// </summary>
public sealed partial record StorefrontSwatchColor(int Id, string Name, string? Code, string? Image, string? Hex)
{
    /// <summary>
    /// Path of the enlarged view: the largest WebP size the media pipeline produces ("...-480.webp" to "...-1920.webp"; images are
    /// not upscaled, so a narrow sample serves the file at its own width). A path outside the pipeline (for example /img/...) is returned as is; null if no image.
    /// </summary>
    public string? LargeImage => Image is null ? null : LinePath().Replace(Image, "$1-" + MediaPath.WebpWidths[^1].ToString(CultureInfo.InvariantCulture) + ".webp");

    /// <summary>Code to print under the sample: null if it equals the name (ignoring case) or is empty.</summary>
    public string? VisibleCode => Code is { Length: > 0 } k && !Same(k, Name) ? k : null;

    /// <summary>Equality ignoring case and Turkish dotted/dotless I ("VİRA 04" = "Vira 04" = "VIRA 04").</summary>
    static bool Same(string a, string b) =>
        string.Equals(a.Replace('İ', 'I').Replace('ı', 'I'), b.Replace('İ', 'I').Replace('ı', 'I'), StringComparison.OrdinalIgnoreCase);

    /// <summary>"York 14312" gives "York" (the part before the trailing number); null if not in that form.</summary>
    public static string? SeriesName(string name)
    {
        var m = SeriesPattern().Match(name.Trim());
        return m.Success ? m.Groups[1].Value : null;
    }

    [GeneratedRegex(@"^(\S.*?)\s+\d+$", RegexOptions.CultureInvariant)]
    private static partial Regex SeriesPattern();

    [GeneratedRegex(@"^(/media/.+)-\d+\.webp$", RegexOptions.CultureInvariant)]
    private static partial Regex LinePath();
}
