using System.Globalization;
using CommerceBackend.Web.Shared;

namespace CommerceBackend.Web.Pages.Admin;

/// <summary>
/// Reads an amount from a panel form (color price difference, bundle part price effect) in Turkish notation: "1.500,50", "1500,5", "-250",
/// "+250 ₺". A dot is only a thousands separator ("1.500" = 1500); ambiguous input such as "1500.50" is rejected.
/// The result is rounded to cents with MoneyMath.
/// </summary>
public static class AmountReader
{
    static readonly CultureInfo Tr = CultureInfo.GetCultureInfo("tr-TR");

    /// <summary>Empty input gives 0. Returns false with an error message if it cannot be read.</summary>
    public static bool Read(string? text, out decimal amount, out string? error)
    {
        amount = 0;
        error = null;
        var s = (text ?? "").Replace("₺", "", StringComparison.Ordinal).Replace("TL", "", StringComparison.OrdinalIgnoreCase)
            .Replace(" ", "", StringComparison.Ordinal).Replace(" ", "", StringComparison.Ordinal).Trim();
        if (s.Length == 0) return true;

        var marker = 1m;
        if (s[0] is '+' or '-' or '−')
        {
            if (s[0] != '+') marker = -1m;
            s = s[1..];
        }
        var comma = s.IndexOf(',', StringComparison.Ordinal);
        var full = comma < 0 ? s : s[..comma];
        var fraction = comma < 0 ? "" : s[(comma + 1)..];
        if (full.Length == 0 || !full.Replace(".", "", StringComparison.Ordinal).All(char.IsAsciiDigit) || !fraction.All(char.IsAsciiDigit) || fraction.Length > 2)
        {
            error = $"\"{text}\" could not be read as an amount. Example: 1.500,50 or -250.";
            return false;
        }
        // Thousands separator: first group 1 to 3 digits, the rest exactly 3 ("1.500.000"); anything else is ambiguous.
        var parts = full.Split('.');
        if (parts.Length > 1 && (parts[0].Length is < 1 or > 3 || parts.Skip(1).Any(p => p.Length != 3)))
        {
            error = $"\"{text}\" is ambiguous: write cents with a comma (1500,50) and use the dot only for thousands (1.500).";
            return false;
        }
        if (string.Concat(parts).TrimStart('0').Length > 12)
        {
            error = $"\"{text}\" is too large an amount.";
            return false;
        }
        amount = marker * MoneyMath.Round(decimal.Parse(string.Concat(parts) + (fraction.Length > 0 ? "," + fraction : ""), NumberStyles.AllowDecimalPoint, Tr));
        return true;
    }

    /// <summary>Form display: "1.500,50"; empty (not "0") for zero.</summary>
    public static string Write(decimal amount) => amount.ToString("#,##0.##", Tr);
}
