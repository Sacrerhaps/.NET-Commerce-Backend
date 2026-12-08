using System.Globalization;
using System.Text;

namespace CommerceBackend.Web.Shared;

/// <summary>
/// Generates a URL part: "Manager Chair IŞIK" becomes "manager-chair-isik".
/// Turkish letters are mapped explicitly, independent of culture (in tr-TR "I".ToLower() gives "ı"; in Invariant "İ" stays dotted).
/// </summary>
public static class SlugManufacturer
{
    public static string Generate(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";

        var matched = new StringBuilder(text.Length);
        foreach (var ch in text)
            matched.Append(ch switch
            {
                'ı' or 'I' or 'İ' => 'i',
                'ğ' or 'Ğ' => 'g',
                'ü' or 'Ü' => 'u',
                'ş' or 'Ş' => 's',
                'ö' or 'Ö' => 'o',
                'ç' or 'Ç' => 'c',
                _ => ch,
            });

        // Remaining accents (é, â, î...) are decomposed and dropped.
        var discrete = matched.ToString().Normalize(NormalizationForm.FormD);
        var result = new StringBuilder(discrete.Length);
        var dashPending = false;
        foreach (var ch in discrete)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(ch) == UnicodeCategory.NonSpacingMark) continue;
            var c = char.ToLowerInvariant(ch);
            if (char.IsAsciiLetterOrDigit(c))
            {
                if (dashPending && result.Length > 0) result.Append('-');
                result.Append(c);
                dashPending = false;
            }
            else dashPending = true;
        }
        return result.ToString();
    }

    /// <summary>Appends -2, -3... on collision. isTaken tells whether a candidate slug is already in use.</summary>
    public static string Unique(string baseValue, Func<string, bool> isVar)
    {
        if (string.IsNullOrEmpty(baseValue)) throw new ArgumentException("Slug cannot be empty.", nameof(baseValue));
        if (!isVar(baseValue)) return baseValue;
        for (var i = 2; ; i++)
        {
            var candidate = $"{baseValue}-{i}";
            if (!isVar(candidate)) return candidate;
        }
    }
}
