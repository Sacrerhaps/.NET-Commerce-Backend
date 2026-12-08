using System.Globalization;
using System.Text.RegularExpressions;

namespace CommerceBackend.Web.Models;

/// <summary>
/// A variant chosen by name on a product page when it has no dimensions (for example "Fabric, net or faux leather" / "Genuine
/// leather"). Each option has its own VAT-included price. The first one is the default (variant order).
/// </summary>
public sealed record StorefrontOption(string Name, decimal Price);

public static class OptionView
{
    static readonly CultureInfo Tr = CultureInfo.GetCultureInfo("tr-TR");
    static readonly HashSet<string> UpholsteryWords = new(["fabric", "mesh", "leather"], StringComparer.Ordinal);

    /// <summary>Picker title: "Upholstery" if every option name contains an upholstery material word, else "Option".
    /// Matching is by whole word.</summary>
    public static string Title(IReadOnlyList<StorefrontOption> options) =>
        options.Count > 0 && options.All(s => Words(s.Name).Any(UpholsteryWords.Contains)) ? "Upholstery" : "Option";

    static IEnumerable<string> Words(string name) =>
        Regex.Matches(name.ToLower(Tr), @"\p{L}+").Select(m => m.Value);
}
