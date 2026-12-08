using System.Globalization;
using System.Text;

namespace CommerceBackend.Web.Shared;

/// <summary>
/// Cleans plain text typed by visitors (form fields, e-mail headers). Control characters and invisible format characters are
/// dropped (direction overrides such as U+202E can reverse text and hide an address; zero-width joiners are kept). In single-line
/// fields line breaks become spaces, so a value placed in a header such as subject or reply address cannot open a new header line
/// (header injection).
/// </summary>
public static class PlainText
{
    /// <summary>Single line: line breaks and tabs become spaces, runs of spaces collapse to one, the result is trimmed; null if empty.</summary>
    public static string? SingleRow(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        var b = new StringBuilder(s.Length);
        var gap = false;
        foreach (var ch in s)
        {
            if (InvisibleCharacter(ch)) continue;
            if (char.IsWhiteSpace(ch) || char.IsControl(ch))
            {
                if (!gap && b.Length > 0) b.Append(' ');
                gap = true;
                continue;
            }
            b.Append(ch);
            gap = false;
        }
        var result = b.ToString().TrimEnd();
        return result.Length == 0 ? null : result;
    }

    /// <summary>Multi-line: line endings become \n, other control characters are dropped, trailing spaces are trimmed, consecutive blank lines collapse to one; null if empty.</summary>
    public static string? ManyRow(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        var rows = s.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n')
            .Select(row => new string(row.Where(ch => ch == '\t' || (!char.IsControl(ch) && !InvisibleCharacter(ch))).ToArray()).TrimEnd());
        var b = new StringBuilder(s.Length);
        var empty = 0;
        foreach (var row in rows)
        {
            if (row.Length == 0)
            {
                if (b.Length == 0 || ++empty > 1) continue;
            }
            else empty = 0;
            if (b.Length > 0) b.Append('\n');
            b.Append(row);
        }
        var result = b.ToString().Trim();
        return result.Length == 0 ? null : result;
    }

    /// <summary>Cuts long text to the limit and appends "…".</summary>
    public static string Shorten(string s, int length) => s.Length <= length ? s : s[..(length - 1)] + "…";

    static bool InvisibleCharacter(char ch) =>
        CharUnicodeInfo.GetUnicodeCategory(ch) == UnicodeCategory.Format && ch is not ('\u200C' or '\u200D');
}
