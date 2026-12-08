using CommerceBackend.Web.Shared;

namespace CommerceBackend.Web.Infrastructure;

/// <summary>
/// Search key of the 301 map: (normalized path, normalized query). Everything that writes the table (CSV upload, mapping upload,
/// panel) and the search layer that matches incoming requests use the SAME functions; the mapping rule changes only here.
///
/// Path: <see cref="Paths.Normalize"/> (percent decoded, lower case, no repeated or trailing slashes).
///
/// Query string:
///   1. A leading "?" and anything from "#" are dropped; split on "&amp;", then each part is split on the first "=" into name and value (no "=" means an empty value).
///   2. In names and values "+" counts as a space, percent codes are decoded, edges are trimmed, and text is lower-cased (Turkish dotted capital I included).
///   3. Pairs with an empty name and tracking parameters (utm_*, gclid, fbclid, msclkid, yclid, _ga) are dropped, so an old address
///      arriving through an ad click also matches.
///   4. Pairs are sorted by name, then value (ordinal) and duplicates collapse: "?b=2&amp;a=1" and "?a=1&amp;b=2" are the same.
///   5. Each name and value is percent encoded again (Uri.EscapeDataString) and "name=value" pairs are joined with "&amp;".
///      An empty result is "" (a path-only record).
/// Example: "?Category=Chair&amp;utm_source=fb&amp;page=2" becomes "category=chair&amp;page=2".
/// </summary>
public static class RedirectKey
{
    static readonly HashSet<string> TrackingParameters = new(StringComparer.Ordinal) { "gclid", "fbclid", "msclkid", "yclid", "_ga" };

    public static string Path(string? path) => Paths.Normalize(path);

    public static string Query(string? query)
    {
        if (string.IsNullOrEmpty(query)) return "";
        var raw = query;
        var hash = raw.IndexOf('#');
        if (hash >= 0) raw = raw[..hash];
        raw = raw.TrimStart('?');
        if (raw.Length == 0) return "";

        var pairs = new List<(string Name, string Value)>();
        foreach (var part in raw.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var equal = part.IndexOf('=');
            var name = Resolve(equal < 0 ? part : part[..equal]);
            var value = equal < 0 ? "" : Resolve(part[(equal + 1)..]);
            if (name.Length == 0 || name.StartsWith("utm_", StringComparison.Ordinal) || TrackingParameters.Contains(name)) continue;
            pairs.Add((name, value));
        }

        return string.Join('&', pairs
            .Distinct()
            .OrderBy(c => c.Name, StringComparer.Ordinal).ThenBy(c => c.Value, StringComparer.Ordinal)
            .Select(c => Uri.EscapeDataString(c.Name) + "=" + Uri.EscapeDataString(c.Value)));
    }

    /// <summary>Splits a full address or a "path?query" text into a normalized (path, query) pair.</summary>
    public static (string Path, string Query) Separate(string? address)
    {
        if (string.IsNullOrWhiteSpace(address)) return ("/", "");
        var a = address.Trim();
        var hash = a.IndexOf('#');
        if (hash >= 0) a = a[..hash];
        var question = a.IndexOf('?');
        return question < 0 ? (Path(a), "") : (Path(a[..question]), Query(a[question..]));
    }

    /// <summary>
    /// A redirect target can only be a site-relative path. "//host" and "/\host" go to another site in the browser (open redirect), and a
    /// full address is not accepted either. The Location header must be ASCII: spaces and Turkish letters are written percent encoded
    /// (Kestrel throws on a non-ASCII header value).
    /// </summary>
    public static bool IsTargetValid(string? target) =>
        !string.IsNullOrEmpty(target) && target[0] == '/' && !target.StartsWith("//", StringComparison.Ordinal)
        && !target.StartsWith("/\\", StringComparison.Ordinal) && target.All(c => c > ' ' && c < 127);

    /// <summary>Does the (path, query) record catch a request to this target too? A path-only record catches every query of that path.</summary>
    public static bool Catches(string recordPath, string recordQuery, string targetPath, string targetQuery) =>
        recordPath == targetPath && (recordQuery.Length == 0 || recordQuery == targetQuery);

    static string Resolve(string s)
    {
        s = s.Replace('+', ' ');
        try { s = Uri.UnescapeDataString(s); } catch (UriFormatException) { }
        return s.Trim().Replace('İ', 'i').ToLowerInvariant();
    }
}
