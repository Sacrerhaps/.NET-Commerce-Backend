using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace CommerceBackend.Web.Shared;

/// <summary>
/// Single format for the manufacturer code (Product.ManufacturerCode): "kiva-01", "Kiva 01", "KİVA  01" become "KIVA 01"; "RTX10" becomes "RTX 10".
/// The database layer applies this on every save; catalog lookups and panel search use the same function. External tools that
/// import price lists must apply the same rules to match products by this field.
///
/// Rules, in order:
///   1. Compatibility decomposition (NFKD): full-width letters and digits flatten ("ＮＷ" to "NW"), accented letters
///      split into letter plus mark ("Ş" to "S" + cedilla, "İ" to "I" + dot).
///   2. Combining marks and invisible format characters (zero-width space, soft hyphen, BOM, direction marks) are dropped.
///   3. Separators (any whitespace, hyphen, en dash, em dash, minus) become a single space; leading and trailing ones are dropped.
///   4. Upper-cased culture-independently; dotless "ı" becomes "I". Dots and slashes are meaningful and kept ("NW 01/A", "NW.01").
///   5. If the whole code is "letters + digits (+ at most one letter)" with nothing between, a space is inserted: "RTX10" becomes
///      "RTX 10", "SLDP100A" becomes "SLDP 100A". Codes are of the form "SERIES NN", but some price lists print them joined.
/// An empty code, or one made only of separators, returns null (no manufacturer code).
/// Step 5 runs AFTER the folding above (running it earlier would make "RTX10a" or a code with invisible characters change on a
/// second pass). The rule is applied again on every save, so applying it twice must give the same result.
/// </summary>
public static partial class ManufacturerCodes
{
    public static string? Normalize(string? code)
    {
        if (string.IsNullOrWhiteSpace(code)) return null;

        var sb = new StringBuilder(code.Length);
        var separatorPending = false;
        foreach (var r in Parse(code).EnumerateRunes())
        {
            if (Invisible(r)) continue;
            if (Separator(r))
            {
                separatorPending = sb.Length > 0;
                continue;
            }
            if (separatorPending)
            {
                sb.Append(' ');
                separatorPending = false;
            }
            // Dotless ı has no decomposition and ToUpperInvariant does not map it to "I", so it needs an explicit rule.
            sb.Append((r.Value == 'ı' ? new Rune('I') : Rune.ToUpperInvariant(r)).ToString());
        }
        if (sb.Length == 0) return null;

        var folded = sb.ToString();
        var m = AdjacentCode().Match(folded);
        return m.Success ? $"{m.Groups["letter"].Value} {m.Groups["digit"].Value}" : folded;
    }

    /// <summary>
    /// Removes the product's own code from the end of its name: ("Fjord Manager Chair FJORD 01", "FJORD 01") gives
    /// "Fjord Manager Chair". The trailing word group must equal the code after normalization ("Fjord 01", "FJORD-01" and "FJORD01"
    /// are the same code); separators before it ("-", ",") are dropped too. If the name does not end with the code, the code is
    /// empty, or the name is only the code, the name is returned unchanged.
    /// </summary>
    public static string NameTrailingCodeAt(string name, string? code)
    {
        var target = Normalize(code);
        if (target is null) return name;
        var s = name.TrimEnd();
        for (var i = s.Length - 1; i > 0; i--)
        {
            if (!char.IsWhiteSpace(s[i - 1]) || char.IsWhiteSpace(s[i])) continue;           // i is not the start of a word
            if (Normalize(s[i..]) != target) continue;
            var head = s[..i].TrimEnd().TrimEnd('-', '–', '—', ',', '·', '|', '/').TrimEnd();
            return head.Length > 0 ? head : name;
        }
        return name;
    }

    static string Parse(string code)
    {
        try
        {
            return code.Normalize(NormalizationForm.FormKD);
        }
        catch (ArgumentException)
        {
            // Lone surrogates and U+FFFE make Normalize throw; they stay visible as U+FFFD.
            var sb = new StringBuilder(code.Length);
            var remaining = code.AsSpan();
            while (!remaining.IsEmpty)
            {
                var status = Rune.DecodeFromUtf16(remaining, out var r, out var read);
                sb.Append((status == OperationStatus.Done && r.Value != 0xFFFE ? r : Rune.ReplacementChar).ToString());
                remaining = remaining[read..];
            }
            return sb.ToString().Normalize(NormalizationForm.FormKD);
        }
    }

    static bool Invisible(Rune r) =>
        Rune.GetUnicodeCategory(r) is UnicodeCategory.NonSpacingMark or UnicodeCategory.EnclosingMark or UnicodeCategory.Format;

    static bool Separator(Rune r) => Rune.IsWhiteSpace(r) || r.Value is '-' or '‐' or '‑' or '‒' or '–' or '—' or '−';

    [GeneratedRegex(@"^(?<letter>\p{L}+)(?<digit>\d+\p{Lu}?)\z", RegexOptions.CultureInvariant)]
    private static partial Regex AdjacentCode();
}
