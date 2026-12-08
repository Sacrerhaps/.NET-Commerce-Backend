using CommerceBackend.Web.Infrastructure.Panel;
using CommerceBackend.Web.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CommerceBackend.Web.Pages.Admin.Products;

/// <summary>Product editing tabs. Each tab is a separate Razor Page: /admin/products/{id}/{tab}.</summary>
public enum ProductTab { Basic, Variants, Images, Colors, Bundle, Seo }

/// <summary>Order, address segment and label of the tab bar (single place).</summary>
public static class ProductTabs
{
    public static readonly IReadOnlyList<(ProductTab Tab, string Path, string Label)> All =
    [
        (ProductTab.Basic, "basic", "Basic"),
        (ProductTab.Variants, "variants", "Variants and price"),
        (ProductTab.Images, "images", "Images"),
        (ProductTab.Colors, "colors", "Color options"),
        (ProductTab.Bundle, "bundle", "Bundle parts"),
        (ProductTab.Seo, "seo", "SEO"),
    ];

    public static string Address(int productId, ProductTab tab) =>
        "/admin/products/" + productId.ToString(System.Globalization.CultureInfo.InvariantCulture) + "/" + All.First(x => x.Tab == tab).Path;
}

/// <summary>Product summary shown in the tab bar and the page header.</summary>
public sealed record ProductTitle(int Id, string Name, string Slug, bool Active, bool Temporary, string? ManufacturerCode, DateTime UpdateDate);

/// <summary>
/// Shared base of the product editing tabs: the product id from the route, the title summary and the tab bar (_ProductTabs).
/// Each tab writes its own form on its own page (Basic.cshtml, Variants.cshtml...) and does not touch the shared file.
/// A tab save carries the product version: VersionAudit(product), so concurrent saves from two tabs conflict even when only child rows change.
/// </summary>
public abstract class ProductTabModel(CommerceDb db) : PanelPageModel(db)
{
    /// <summary>Product id from the route (a form field cannot override it).</summary>
    [FromRoute(Name = "id")] public int Id { get; set; }

    public abstract ProductTab Tab { get; }

    /// <summary>Filled by ProductTitleUploadAsync; the page and the tab bar render from it.</summary>
    public ProductTitle? Title { get; private set; }

    /// <summary>Loads the title; returns false if the product does not exist (the page should return NotFound).</summary>
    protected async Task<bool> ProductTitleUploadAsync()
    {
        Title = await Db.Products.AsNoTracking().Where(u => u.Id == Id)
            .Select(u => new ProductTitle(u.Id, u.Name, u.Slug, u.Active, u.Temporary, u.ManufacturerCode, u.UpdateDate))
            .SingleOrDefaultAsync();
        return Title is not null;
    }

    /// <summary>Shared GET for draft tabs: 404 if there is no title.</summary>
    protected async Task<IActionResult> DraftPageAsync() => await ProductTitleUploadAsync() ? Page() : NotFound();
}
