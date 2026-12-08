using System.Text.Encodings.Web;
using System.Text.Unicode;
using CommerceBackend.Web;
using CommerceBackend.Web.Infrastructure;
using CommerceBackend.Web.Infrastructure.Content;
using CommerceBackend.Web.Infrastructure.Panel;
using CommerceBackend.Web.Data;
using Microsoft.Extensions.WebEncoders;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddRazorPages();
// Non-ASCII letters are written as they are instead of being encoded as &#x131; and so on; encoding of < > & " ' stays the same.
builder.Services.Configure<WebEncoderOptions>(o => o.TextEncoderSettings = new TextEncoderSettings(UnicodeRanges.All));
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddCommerceData();
builder.Services.AddCommerceOperations();
builder.Services.AddSingleton<Catalog>();
builder.Services.AddCommerceContent(); // site content: settings, page sections, menus (last sound content), /health "content"
builder.Services.AddCommerceSeo(); // canonical address (SiteAddress), proxy headers, security headers
builder.Services.AddCommerceRedirect();
builder.Services.AddCommerceNotFoundAddresses(); // panel > Redirects > Unmatched addresses: 404 log (in the background, does not slow the storefront)
builder.Services.AddCommerceIdentity(); // panel: Identity, session cookie, roles, login attempt limit, Panel:Open gate
builder.Services.AddSingleton<GuideStore>(); // panel within guide: Guide/*.md (derlemeye embedded)
builder.Services.AddCommerceMediaPipeline(); // panel image upload: WebP/JPEG sizes with SkiaSharp, /health "image"
builder.Services.AddCommerceEmail(); // background sender of the outgoing email queue (SMTP or a drop folder)
builder.Services.AddCommerceRequests(); // site forms → POST /request: robot protection, request record, notification e-mail, DATAPROTECTION retention duration

var app = builder.Build();

// Proxy headers, canonical host (single 301; no UseHttpsRedirection), error page + HSTS, security/noindex headers.
app.UseCommerceLoginLayers();
app.UseCommerceRedirect(); // old site addresses get a 301
app.UseCommerceNotFoundAddresses(); // counts addresses that end in 404 (outside the status code pages)
app.UseStatusCodePagesWithReExecute("/NotFound");
app.UseCommerceMedia();
app.UseRouting();
app.UseCommercePanel(); // Panel:Open gate → login attempt limit → session → operation performer (log)
app.UseAuthorization();
app.MapStaticAssets();
app.MapRazorPages().WithStaticAssets();
app.MapCommerceHealth(); // /health

await app.DataPrepareAsync();
app.Run();

/// <summary>Entry point visible to integration tests (WebApplicationFactory).</summary>
public partial class Program;
