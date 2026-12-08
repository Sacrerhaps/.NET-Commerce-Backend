using CommerceBackend.Web.Infrastructure;
using CommerceBackend.Web.Infrastructure.Content;
using CommerceBackend.Web.Infrastructure.Panel;
using CommerceBackend.Web.Shared;
using CommerceBackend.Web.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CommerceBackend.Web.Pages.Admin.Products;

/// <summary>
/// Product edit, SEO tab: meta title and meta description, a character counter and a search result preview. For an empty
/// field the automatic value (ProductSeo: "name · category"; the first sentence of the short description) is shown faded and
/// the storefront renders it with the same function, so staff do not have to fill it in. The address (slug) is on the Basic tab.
/// </summary>
[Guide("product-seo")]
public sealed class SeoModel(CommerceDb db, SiteAddress site, SettingReader setting) : ProductTabModel(db)
{
    public override ProductTab Tab => ProductTab.Seo;

    public const int TitleLimit = CommerceDb.DefaultLength;
    public const int DescriptionLimit = 512;

    [BindProperty] public string? MetaTitle { get; set; }
    [BindProperty] public string? MetaDescription { get; set; }

    public string AutomaticTitle { get; private set; } = "";
    public string AutomaticDescription { get; private set; } = "";
    /// <summary>Full address shown in the preview (canonical root + /product/{slug}).</summary>
    public string Address { get; private set; } = "";

    public async Task<IActionResult> OnGetAsync()
    {
        if (!await ProductTitleUploadAsync()) return NotFound();
        var u = await Db.Products.AsNoTracking().SingleAsync(x => x.Id == Id);
        MetaTitle = u.MetaTitle;
        MetaDescription = u.MetaDescription;
        Version = VersionValue(u);
        await AutomaticUploadAsync();
        return Page();
    }

    public async Task<IActionResult> OnPostAsync()
    {
        if (!await ProductTitleUploadAsync()) return NotFound();
        return await OperationAsync(async () =>
        {
            var u = await Db.Products.SingleAsync(x => x.Id == Id);
            VersionAudit(u);
            var title = string.IsNullOrWhiteSpace(MetaTitle) ? null : MetaTitle.Trim();
            var description = string.IsNullOrWhiteSpace(MetaDescription) ? null : MetaDescription.Trim();
            if (title is { Length: > TitleLimit }) { Error = $"Meta title can be at most {TitleLimit} characters."; return null; }
            if (description is { Length: > DescriptionLimit }) { Error = $"Meta description can be at most {DescriptionLimit} characters."; return null; }
            u.MetaTitle = title;
            u.MetaDescription = description;
            await Db.SaveChangesAsync();
            return "SEO info saved.";
        }, async () =>
        {
            await ProductTitleUploadAsync();
            await AutomaticUploadAsync();
            return Page();
        });
    }

    /// <summary>Site name (site setting): the final suffix of the page title and the end of the automatic description, same as the storefront.</summary>
    public string? SiteName => setting.Text("SiteName");

    /// <summary>Values the storefront will render in place of an empty field (same function and same default variant as the storefront).</summary>
    async Task AutomaticUploadAsync()
    {
        var o = await Db.Products.AsNoTracking().Where(x => x.Id == Id).Select(x => new
        {
            x.Name,
            x.Slug,
            x.ShortDescription,
            x.SalesType,
            Category = x.Categories.Where(k => k.Primary).Select(k => k.Category.Name).FirstOrDefault(),
            Price = x.Variants.Where(v => v.Active).OrderBy(v => v.Order).ThenBy(v => v.Id).Select(v => (decimal?)v.GrossPrice).FirstOrDefault(),
        }).SingleAsync();
        AutomaticTitle = ProductSeo.AutomaticTitle(o.Name, o.Category, SiteName);
        AutomaticDescription = ProductSeo.AutomaticDescription(o.Name, o.ShortDescription, o.SalesType, o.Price, SiteName);
        Address = site.Absolute("/product/" + o.Slug);
    }
}
