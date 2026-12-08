using System.Text;

namespace CommerceBackend.Web.Shared;

/// <summary>
/// IBAN check (ISO 13616, mod-97). The "Payment" group of the Settings page validates with it, so a mistyped IBAN is not
/// sent to customers as transfer details. Spaces and letter case are ignored; a Turkish IBAN has 26 characters.
/// </summary>
public static class Iban
{
    /// <summary>Format without spaces, upper case ("TR33 0006 1005 ..." becomes "TR330006..."); null if invalid.</summary>
    public static string? Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var s = new string(value.Where(c => !char.IsWhiteSpace(c) && c != '-').ToArray()).ToUpperInvariant();
        return Valid(s) ? s : null;
    }

    public static bool Valid(string? value)
    {
        if (value is null) return false;
        var s = new string(value.Where(c => !char.IsWhiteSpace(c)).ToArray()).ToUpperInvariant();
        if (s.Length is < 15 or > 34) return false;
        if (!char.IsAsciiLetterUpper(s[0]) || !char.IsAsciiLetterUpper(s[1]) || !char.IsAsciiDigit(s[2]) || !char.IsAsciiDigit(s[3]))
            return false;
        if (s.StartsWith("TR", StringComparison.Ordinal) && s.Length != 26) return false;
        if (!s.All(c => char.IsAsciiDigit(c) || char.IsAsciiLetterUpper(c))) return false;

        // The first four characters move to the end, letters become numbers (A=10 ... Z=35), the remainder mod 97 must be 1.
        var layout = s[4..] + s[..4];
        var remaining = 0;
        foreach (var c in layout)
        {
            var number = char.IsAsciiDigit(c) ? c - '0' : c - 'A' + 10;
            remaining = number >= 10 ? (remaining * 100 + number) % 97 : (remaining * 10 + number) % 97;
        }
        return remaining == 1;
    }

    /// <summary>Readable form: groups of four ("TR33 0006 1005 1978 6457 8413 26").</summary>
    public static string Grouped(string iban)
    {
        var s = new string(iban.Where(c => !char.IsWhiteSpace(c)).ToArray()).ToUpperInvariant();
        var b = new StringBuilder(s.Length + s.Length / 4);
        for (var i = 0; i < s.Length; i++)
        {
            if (i > 0 && i % 4 == 0) b.Append(' ');
            b.Append(s[i]);
        }
        return b.ToString();
    }
}
