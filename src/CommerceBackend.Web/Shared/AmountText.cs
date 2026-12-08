using System.Globalization;

namespace CommerceBackend.Web.Shared;

/// <summary>
/// Reads amounts and ratios typed into panel forms. Decimal model binding is not used because it depends on the
/// server culture (on a tr-TR server "1234.56" would mean 123456); the text is parsed here instead.
/// Accepted: "1.234,56", "1234,56", "1234.56", "1.234", "TL 1 234,56", "%10".
/// Rules: with both dot and comma, the last one is the decimal separator. With only a comma, a single comma is decimal.
/// With only dots, every dot followed by exactly 3 digits is a thousands separator ("1.234" = 1234); otherwise a single dot is
/// decimal ("12.5"). The panel writes amounts in Turkish format (Write) and reading it back gives the same value.
/// </summary>
public static class AmountText
{
    static readonly CultureInfo Tr = CultureInfo.GetCultureInfo("tr-TR");

    public static bool TryRead(string? text, out decimal value)
    {
        value = 0;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var s = new string(text.Where(c => !char.IsWhiteSpace(c) && c is not ('₺' or '%' or ' ')).ToArray());
        if (s.StartsWith("TL", StringComparison.OrdinalIgnoreCase)) s = s[2..];
        if (s.EndsWith("TL", StringComparison.OrdinalIgnoreCase)) s = s[..^2];
        if (s.Length == 0) return false;

        var dot = s.LastIndexOf('.');
        var comma = s.LastIndexOf(',');
        string plain;
        if (dot >= 0 && comma >= 0)
        {
            var decimalValue = Math.Max(dot, comma);
            var thousands = decimalValue == dot ? ',' : '.';
            if (s[(decimalValue + 1)..].Any(c => c is '.' or ',')) return false;
            plain = s[..decimalValue].Replace(thousands.ToString(), "", StringComparison.Ordinal) + "." + s[(decimalValue + 1)..];
        }
        else if (comma >= 0)
        {
            if (s.Count(c => c == ',') > 1) return false;
            plain = s.Replace(',', '.');
        }
        else if (dot >= 0)
        {
            var parts = s.Split('.');
            plain = parts.Skip(1).All(p => p.Length == 3) ? string.Concat(parts) : parts.Length == 2 ? s : "";
        }
        else plain = s;

        return plain.Length > 0
               && plain.All(c => char.IsAsciiDigit(c) || c is '.' or '-')
               && decimal.TryParse(plain, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out value);
    }

    /// <summary>Form display: "1.234,56" (two decimals); reading it back gives the same value.</summary>
    public static string Write(decimal value) => value.ToString("N2", Tr);

    /// <summary>Ratio display: "10", "8,5".</summary>
    public static string Ratio(decimal value) => value.ToString("0.##", Tr);
}
