using System.Globalization;
using CommerceBackend.Web.Infrastructure;
using CommerceBackend.Web.Infrastructure.Content;
using CommerceBackend.Web.Infrastructure.Panel;
using CommerceBackend.Web.Shared;
using CommerceBackend.Web.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.EntityFrameworkCore;

namespace CommerceBackend.Web.Pages.Admin.Preview;

/// <summary>
/// Data of the preview page rendered with the storefront layout (Pages/Shared/PreviewStorefront.cshtml). Date: the publication date
/// shown for a blog post (the preview time for a post that is not published yet).
/// </summary>
public sealed record PreviewStorefrontModel(StorefrontPage SitePage, IReadOnlyList<StorefrontSection> Sections, DateTime Date);

/// <summary>A version option in the preview bar.</summary>
public sealed record PreviewVersion(int? Id, string Label, bool Selected);

/// <summary>
/// Page preview: shows how the draft (or the requested version) will look on the site without publishing it. The identity cookie is
/// only sent under /admin, so the preview lives under that path. The outer page uses the panel layout (version picker, device width,
/// back link); the storefront rendering is the "Storefront" handler of the same page and opens inside a frame (iframe): it is
/// rendered through the same section pipeline as a published page, is staff only, carries a noindex meta tag and X-Robots-Tag, and is
/// not cached. An inactive or unpublished page is shown too.
/// </summary>
[Guide("page-edit")]
public sealed class SitePageModel(CommerceDb db, StorefrontContent content, SiteAddress site, TimeProvider clock) : PageModel
{
    [FromRoute(Name = "id")] public int Id { get; set; }

    /// <summary>Id of the requested version; the draft when empty, otherwise the published version.</summary>
    [FromQuery(Name = "version")] public int? VersionId { get; set; }

    public Data.SitePage? Record { get; private set; }
    public string Label { get; private set; } = "";
    public IReadOnlyList<PreviewVersion> Versions { get; private set; } = [];

    public string StorefrontAddress => $"/admin/preview/page/{Id.ToString(CultureInfo.InvariantCulture)}?handler=Storefront"
                                  + (VersionId is { } s ? "&version=" + s.ToString(CultureInfo.InvariantCulture) : "");

    public async Task<IActionResult> OnGetAsync()
    {
        Record = await db.Pages.AsNoTracking().SingleOrDefaultAsync(x => x.Id == Id);
        if (Record is null) return NotFound();
        var target = VersionId ?? Record.DraftVersionId ?? Record.PublishedVersionId;
        if (target is null) return NotFound();
        var tr = CultureInfo.GetCultureInfo("tr-TR");
        var versions = await db.PageVersions.AsNoTracking().Where(x => x.PageId == Id).OrderByDescending(x => x.Id).Take(20)
            .Select(x => new { x.Id, x.Date, x.Performer, x.Not }).ToListAsync();
        if (versions.All(x => x.Id != target)) return NotFound(); // a version of another page, or none
        string Name(int versionId, DateTime date, string performer, string? not)
        {
            var status = versionId == Record.DraftVersionId ? "Draft" : versionId == Record.PublishedVersionId ? "Published version" : "Version #" + versionId.ToString(CultureInfo.InvariantCulture);
            return $"{status} · {Clock.TurkeyClock(date).ToString("d MMM HH:mm", tr)} · {performer}" + (string.IsNullOrWhiteSpace(not) ? "" : " · " + not);
        }
        Versions = versions.Select(x => new PreviewVersion(x.Id, Name(x.Id, x.Date, x.Performer, x.Not), x.Id == target)).ToList();
        Label = Versions.First(x => x.Selected).Label;
        VersionId = target;
        Response.Headers["X-Robots-Tag"] = "noindex, nofollow";
        return Page();
    }

    /// <summary>Content of the frame: the page rendered with the storefront layout.</summary>
    public async Task<IActionResult> OnGetStorefrontAsync()
    {
        var result = await content.PreviewAsync(db, Id, VersionId, HttpContext.RequestAborted);
        if (result is null) return NotFound();
        var (page, _, sections) = result.Value;

        // Title, description and canonical address are computed as on the storefront; search engines are blocked.
        var vd = new ViewDataDictionary<PreviewStorefrontModel>(ViewData,
            new PreviewStorefrontModel(page, sections, page.PublicationDate ?? clock.GetUtcNow().UtcDateTime));
        if (page.Type == PageType.Blog) BlogRules.MetaApply(vd, page, site, content.Setting);
        else PageAddresses.MetaApply(vd, page, sections, site, content.Setting);
        vd["Robots"] = "noindex,nofollow";
        vd["Canonical"] = null;
        vd["BodyClass"] = page.Type == PageType.Home ? "home is-intro" : "k-sub";
        vd["TransparentHeader"] = page.Type == PageType.Home && StorefrontSection.CoverStarts(sections);
        vd["PageKey"] = page.Key;
        Response.Headers["X-Robots-Tag"] = "noindex, nofollow";
        Response.Headers.CacheControl = "no-store";
        return new ViewResult { ViewName = "/Pages/Shared/PreviewStorefront.cshtml", ViewData = vd };
    }
}
