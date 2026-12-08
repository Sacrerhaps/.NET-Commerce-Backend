namespace CommerceBackend.Web.Shared;

public static class Paths
{
    /// <summary>
    /// Normalizes an address to the form used for redirect lookups: path only, percent codes decoded,
    /// lower case (including Turkish capitals), repeated slashes collapsed, no trailing slash (except "/").
    /// The same function is used when writing the table and when matching incoming requests.
    /// </summary>
    public static string Normalize(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return "/";
        var y = path.Trim();

        // If a full address was given, keep only the path.
        if (Uri.TryCreate(y, UriKind.Absolute, out var full) && (full.Scheme == Uri.UriSchemeHttp || full.Scheme == Uri.UriSchemeHttps))
            y = full.AbsolutePath;

        var cut = y.IndexOfAny(['?', '#']);
        if (cut >= 0) y = y[..cut];

        // A remaining '%' in the decoded path is encoded again so that applying the function twice gives the same result.
        try { y = Uri.UnescapeDataString(y).Replace("%", "%25", StringComparison.Ordinal); } catch (UriFormatException) { }

        y = y.Replace('\\', '/');
        while (y.Contains("//", StringComparison.Ordinal)) y = y.Replace("//", "/", StringComparison.Ordinal);
        if (!y.StartsWith('/')) y = "/" + y;
        if (y.Length > 1) y = y.TrimEnd('/');
        if (y.Length == 0) y = "/";

        return y.Replace('İ', 'i').ToLowerInvariant();
    }
}
