namespace CommerceBackend.Web.Infrastructure;

/// <summary>
/// Redirects old site addresses according to the 301 map. GET/HEAD only; form posts (POST) are not redirected.
/// Runs before static files and routing: a record in the map always wins.
/// An address that is not in the map continues untouched (page, static file or 404).
/// </summary>
public sealed class RedirectSearchLayer(RequestDelegate next, RedirectCache cache)
{
    public Task InvokeAsync(HttpContext c)
    {
        var request = c.Request;
        if ((HttpMethods.IsGet(request.Method) || HttpMethods.IsHead(request.Method))
            && cache.Find(request.Path.ToUriComponent(), request.QueryString.Value) is { } h)
        {
            c.Response.StatusCode = h.Code;
            c.Response.Headers.Location = h.NewPath;
            return Task.CompletedTask;
        }
        return next(c);
    }
}
