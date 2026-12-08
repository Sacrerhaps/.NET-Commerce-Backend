using System.Net;
using Microsoft.AspNetCore.Http.Extensions;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.Options;

namespace CommerceBackend.Web.Infrastructure;

/// <summary>Setup of the HTTP hardening layer. Settings: the list at the top of SiteAddress.cs.</summary>
public static class LoginLayers
{
    /// <summary>Site settings, SiteAddress and HSTS duration.</summary>
    public static IServiceCollection AddCommerceSeo(this IServiceCollection services)
    {
        // Settings are read on first use, so tests can change the configuration afterwards.
        services.AddOptions<SiteSettings>().BindConfiguration("Site");
        services.AddSingleton<SiteAddress>();
        services.AddHsts(o => o.MaxAge = TimeSpan.FromDays(365));
        return services;
    }

    /// <summary>
    /// Order: proxy headers → canonical host (single 301) → error page + HSTS → security and noindex headers.
    /// Order: proxy headers, canonical host (single 301), error page + HSTS, security and noindex headers.
    /// BEHIND this come the old address 301 layer, StatusCodePages, static files and Routing.
    /// UseHttpsRedirection is not used: the canonical host redirect does http to https in the same step (no second hop).
    public static IApplicationBuilder UseCommerceLoginLayers(this IApplicationBuilder app)
    {
        var sp = app.ApplicationServices;
        var site = sp.GetRequiredService<SiteAddress>(); // In Production the site stops here at startup if CanonicalAddress is missing.
        var setting = sp.GetRequiredService<IOptions<SiteSettings>>().Value;

        var proxy = ProxyOptions(setting.TrustedProxies);
        if (proxy is not null) app.UseForwardedHeaders(proxy);

        if (site.HostRedirect) app.UseMiddleware<CanonicalHost>();

        if (!sp.GetRequiredService<IWebHostEnvironment>().IsDevelopment()) app.UseExceptionHandler("/Error");
        if (site.Hsts) app.UseHsts();

        app.UseMiddleware<SecurityHeaders>();
        return app;
    }

    /// <summary>
    /// If the list is empty, null: X-Forwarded-* is not processed (trusting everyone would let a visitor fake the scheme and IP).
    /// If set, the default loopback trust is also removed; only those in the list.
    /// </summary>
    internal static ForwardedHeadersOptions? ProxyOptions(IEnumerable<string> list)
    {
        var proxies = list.Where(v => !string.IsNullOrWhiteSpace(v)).Select(v => v.Trim()).ToList();
        if (proxies.Count == 0) return null;

        var o = new ForwardedHeadersOptions { ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto };
        o.KnownProxies.Clear();
        o.KnownIPNetworks.Clear();
        foreach (var v in proxies)
        {
            if (v.Contains('/') && System.Net.IPNetwork.TryParse(v, out var ag)) o.KnownIPNetworks.Add(ag);
            else if (!v.Contains('/') && IPAddress.TryParse(v, out var ip)) o.KnownProxies.Add(ip);
            else throw new InvalidOperationException($"Invalid IP or network in Site:TrustedProxies: \"{v}\"");
        }
        return o;
    }
}

/// <summary>
/// Sends a request whose scheme or host is not canonical to the canonical address in a SINGLE step:
/// http+apex, https+apex, http+www to https://www + same path + same query.
/// GET/HEAD get 301; other methods get 308 (so a POST body is not lost).
/// </summary>
internal sealed class CanonicalHost(RequestDelegate next, SiteAddress site)
{
    public Task InvokeAsync(HttpContext c)
    {
        var r = c.Request;
        if (Canonical(r)) return next(c);

        var reading = HttpMethods.IsGet(r.Method) || HttpMethods.IsHead(r.Method);

        // If the old site address arrives via http/apex, the host change and the 301 map are combined in a single step (no two hops).
        if (reading && c.RequestServices.GetService<RedirectCache>()?.Find(r.Path.ToUriComponent(), r.QueryString.Value) is { } old)
        {
            c.Response.StatusCode = old.Code;
            c.Response.Headers.Location = site.Root.GetLeftPart(UriPartial.Authority) + old.NewPath;
            return Task.CompletedTask;
        }

        c.Response.StatusCode = reading ? StatusCodes.Status301MovedPermanently : StatusCodes.Status308PermanentRedirect;
        c.Response.Headers.Location = UriHelper.BuildAbsolute(site.Root.Scheme, new HostString(site.Root.Authority), r.PathBase, r.Path, r.QueryString);
        return Task.CompletedTask;
    }

    bool Canonical(HttpRequest r) =>
        string.Equals(r.Scheme, site.Root.Scheme, StringComparison.OrdinalIgnoreCase)
        && string.Equals(r.Host.Host, site.Root.Host, StringComparison.OrdinalIgnoreCase)
        && (r.Host.Port ?? (r.IsHttps ? 443 : 80)) == site.Root.Port;
}

/// <summary>
/// Cheap security headers on every response; X-Robots-Tag: noindex if the site is not indexable.
/// No CSP: pages carry inline scripts, and a full CSP would break them.
/// </summary>
internal sealed class SecurityHeaders(RequestDelegate next, SiteAddress site)
{
    public Task InvokeAsync(HttpContext c)
    {
        var h = c.Response.Headers;
        h["X-Content-Type-Options"] = "nosniff";
        h["Referrer-Policy"] = "strict-origin-when-cross-origin";
        h["X-Frame-Options"] = "SAMEORIGIN";
        h["Permissions-Policy"] = "camera=(), microphone=(), geolocation=()";
        if (!site.Indexable) h["X-Robots-Tag"] = "noindex, nofollow";
        return next(c);
    }
}
