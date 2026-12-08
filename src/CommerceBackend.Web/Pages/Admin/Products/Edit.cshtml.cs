using CommerceBackend.Web.Infrastructure.Panel;
using CommerceBackend.Web.Data;
using Microsoft.AspNetCore.Mvc;

namespace CommerceBackend.Web.Pages.Admin.Products;

/// <summary>/admin/products/{id}: redirects to the first tab (Basic).</summary>
[Guide("product-basic")]
public sealed class EditModel(CommerceDb db) : ProductTabModel(db)
{
    public override ProductTab Tab => ProductTab.Basic;

    public async Task<IActionResult> OnGetAsync() =>
        await ProductTitleUploadAsync() ? Redirect(ProductTabs.Address(Id, ProductTab.Basic)) : NotFound();
}
