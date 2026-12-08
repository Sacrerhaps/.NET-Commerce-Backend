using Microsoft.AspNetCore.Mvc;

namespace CommerceBackend.Web.Infrastructure;

/// <summary>
/// The catalog could not be built and there is no good snapshot (e.g. the database is down while the pool starts cold).
/// In this case product/category pages return 503 + Retry-After, NOT 404 or an empty list:
/// search engines treat a 404 as "product removed" and drop it from the index, while a 503 is treated as temporary and revisited.
/// The body is written directly; so StatusCodePages does not run again and turn it into the "notfound" page.
/// </summary>
public static class TransientFault
{
    public const int AgainTrySecond = 120;

    const string Html = """
        <!doctype html><html lang="en"><head><meta charset="utf-8"><meta name="robots" content="noindex">
        <meta name="viewport" content="width=device-width,initial-scale=1"><title>Short maintenance</title></head>
        <body style="font-family:system-ui,sans-serif;max-width:560px;margin:15vh auto;padding:0 16px">
        <h1>Short maintenance</h1><p>Our products are unavailable right now. Please try again in a few minutes.</p>
        <p><a href="/">Main page</a></p></body></html>
        """;

    /// <summary>For Razor pages.</summary>
    public static IActionResult SitePage(HttpResponse r)
    {
        r.Headers.RetryAfter = AgainTrySecond.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return new ContentResult { StatusCode = StatusCodes.Status503ServiceUnavailable, ContentType = "text/html; charset=utf-8", Content = Html };
    }

    /// <summary>For minimal API endpoints.</summary>
    public static IResult Tip(HttpContext c)
    {
        c.Response.Headers.RetryAfter = AgainTrySecond.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return Results.Text("Temporarily unavailable.", "text/plain; charset=utf-8", statusCode: StatusCodes.Status503ServiceUnavailable);
    }
}
