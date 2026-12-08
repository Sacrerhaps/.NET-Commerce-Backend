using Microsoft.AspNetCore.StaticFiles;
using Microsoft.Extensions.FileProviders;

namespace CommerceBackend.Web.Infrastructure;

/// <summary>
/// Product images live OUTSIDE the application folder: if they stayed in wwwroot, every publish would delete the photos.
/// If Media:Folder is set and the folder exists they are served under /media; if the setting is missing nothing happens
/// (in development, /img/product placeholders come from wwwroot).
/// Only images and PDFs are served, unknown types return 404. Cache is 1 year: when an image changes, its file name must change too.
/// </summary>
public static class Media
{
    public const string Path = "/media";
    const string Cache = "public, max-age=31536000";

    // No SVG on purpose: a script can be embedded in it, and serving it from our own origin would be an XSS hole.
    static readonly Dictionary<string, string> Types = new(StringComparer.OrdinalIgnoreCase)
    {
        [".jpg"] = "image/jpeg",
        [".jpeg"] = "image/jpeg",
        [".png"] = "image/png",
        [".webp"] = "image/webp",
        [".avif"] = "image/avif",
        [".gif"] = "image/gif",
        [".pdf"] = "application/pdf",
    };

    /// <summary>Called in the request pipeline after StatusCodePages and before UseRouting.</summary>
    public static WebApplication UseCommerceMedia(this WebApplication app)
    {
        var root = app.Environment.ContentRootPath;
        var folder = OperationsSetup.FolderResolve(app.Configuration["Media:Folder"], root);
        if (folder is null) return app;

        // In development the folder is created automatically (so uploads from the panel can be tried). Not in production: a missing folder means a wrong setting or an
        // unmounted disk, and images must not be written somewhere else.
        if (!Directory.Exists(folder) && app.Environment.IsDevelopment())
            Directory.CreateDirectory(folder);
        if (!Directory.Exists(folder))
        {
            app.Logger.LogWarning("Media:Folder not found ({Folder}); /media is not being served, product images will return 404.", folder);
            return app;
        }
        if (app.Environment.IsProduction() && OperationsSetup.ApplicationInside(folder, root))
            app.Logger.LogWarning("Media:Folder is inside the application folder ({Folder}); published photos may be deleted.", folder);

        app.UseStaticFiles(new StaticFileOptions
        {
            RequestPath = Path,
            // PhysicalFileProvider does not leave the root ('..'); it also does not serve files starting with a dot or hidden files.
            FileProvider = new PhysicalFileProvider(folder),
            ContentTypeProvider = new FileExtensionContentTypeProvider(Types),
            ServeUnknownFileTypes = false,
            OnPrepareResponse = c =>
            {
                c.Context.Response.Headers.CacheControl = Cache;
                c.Context.Response.Headers.XContentTypeOptions = "nosniff";
            },
        });
        return app;
    }
}
