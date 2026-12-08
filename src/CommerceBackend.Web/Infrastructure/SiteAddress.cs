using Microsoft.Extensions.Options;

namespace CommerceBackend.Web.Infrastructure;

// Configuration (appsettings / environment variables, e.g. Site__CanonicalAddress):
//   Site:CanonicalAddress       The site's single address, e.g. https://www.example.com. Canonical, og:url, og:image
//                           and host redirects are produced ONLY from here. If empty in Production the site does not start.
//   Site:Indexable    Whether search engines may index the site (default false). Effective only in Production.
//                           When off, all pages are noindex.
//   Site:Hsts               Strict-Transport-Security, 1 year (default false). Turn it on after a single hop is verified in production.
//   Site:TrustedProxies  List of IPs or CIDRs of the reverse proxies in front. If empty, X-Forwarded-* headers are not trusted.
//   Panel:Open              Whether /admin is open (default false); while closed the login page also returns 404. Details: IdentitySetup.
// Site:* is read once at startup; changing it restarts the application. Panel:Open is read on every request.
public sealed class SiteSettings
{
    public string? CanonicalAddress { get; set; }
    public bool Indexable { get; set; }
    public bool Hsts { get; set; }
    public List<string> TrustedProxies { get; set; } = [];
}

/// <summary>
/// The SINGLE place that produces absolute addresses. The address is built only from Site:CanonicalAddress; Request.Host and Request.Scheme are never read.
/// (An older site printed http://127.0.0.1 in canonical and og:image: the typical result of deriving the address from the request.)
/// </summary>
public sealed class SiteAddress
{
    /// <summary>Placeholder for development/test environments where CanonicalAddress is not given. Not used in Production.</summary>
    const string PlaceHolder = "http://localhost/";

    public SiteAddress(IOptions<SiteSettings> option, IHostEnvironment environment)
    {
        var a = option.Value;
        var live = environment.IsProduction();
        if (string.IsNullOrWhiteSpace(a.CanonicalAddress))
        {
            if (live)
                throw new InvalidOperationException(
                    "Site:CanonicalAddress is not defined. In production, set the environment variable: Site__CanonicalAddress=https://www.example.com");
            Root = new Uri(PlaceHolder);
        }
        else Root = Resolve(a.CanonicalAddress);

        HostRedirect = live;
        Indexable = live && a.Indexable;
        Hsts = a.Hsts && !environment.IsDevelopment();
    }

    /// <summary>Canonical root, with a trailing slash: https://www.example.com/</summary>
    public Uri Root { get; }

    /// <summary>Without a trailing slash: https://www.example.com</summary>
    public string Origin => Root.GetLeftPart(UriPartial.Authority);

    /// <summary>Whether a request with a different scheme or host should be redirected to the canonical address (Production only).</summary>
    public bool HostRedirect { get; }

    /// <summary>Production AND Site:Indexable. Otherwise noindex on every response and Disallow: / in robots.txt.</summary>
    public bool Indexable { get; }

    public bool Hsts { get; }

    /// <summary>
    /// Turns a path relative to the site root into an absolute address: "/product/x" becomes "https://www.example.com/product/x".
    /// If a full address is given (e.g. http://127.0.0.1/... written to the database by mistake) only the path is taken; the host is always the canonical one.
    /// </summary>
    public string Absolute(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return Root.AbsoluteUri;
        var y = path.Trim();
        if (Uri.TryCreate(y, UriKind.Absolute, out var full) && (full.Scheme == Uri.UriSchemeHttp || full.Scheme == Uri.UriSchemeHttps))
            y = full.PathAndQuery;
        // So that "//other-site.com/x" is not read as a host: a single leading slash.
        y = "/" + y.TrimStart('/', '\\');
        return new Uri(Root, y).AbsoluteUri;
    }

    static Uri Resolve(string value)
    {
        if (!Uri.TryCreate(value.Trim(), UriKind.Absolute, out var u)
            || (u.Scheme != Uri.UriSchemeHttp && u.Scheme != Uri.UriSchemeHttps)
            || u.AbsolutePath != "/" || u.Query.Length > 0 || u.Fragment.Length > 0 || u.UserInfo.Length > 0)
            throw new InvalidOperationException(
                $"Invalid Site:CanonicalAddress: \"{value}\". It must be only scheme and host, e.g. https://www.example.com");
        return new Uri(u.GetLeftPart(UriPartial.Authority) + "/");
    }
}
