using CommerceBackend.Web.Infrastructure.Content;
using CommerceBackend.Web.Infrastructure.Panel;
using CommerceBackend.Web.Shared;
using CommerceBackend.Web.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CommerceBackend.Web.Pages.Admin.Products;

/// <summary>
/// New product. Required: name, primary category, sales type. The product is saved inactive (Active=false) with a single
/// default variant ("Standard"); images, description and other variants are added on the other tabs, and once the
/// publication check passes "Publish" makes it visible. Manufacturer code is optional: a product without one counts as "added
/// manually" and is outside the price list tool; a filled code must be unique. The address (slug) is generated from the name;
/// if it is taken (another product's address or old address, or an enabled redirect) a suffix is added (-2, -3...).
/// </summary>
[Guide("product-new")]
public sealed class NewProductModel(CommerceDb db, SettingReader setting) : PanelPageModel(db)
{
    /// <summary>Form fields. Texts may be empty (string?); required fields are checked with their own messages when applying.</summary>
    public sealed class Input
    {
        public string? Name { get; set; }
        public int? PrimaryCategory { get; set; }
        public SalesType? SalesType { get; set; }
        public string? ManufacturerCode { get; set; }
        public string? Marka { get; set; }
        public ShippingClass ShippingClass { get; set; }
        public bool IsBundle { get; set; }
        public string? Price { get; set; }
        public string? VatRate { get; set; }
        public StockStatus StockStatus { get; set; } = StockStatus.MadeToOrder;
    }

    [BindProperty] public Input Form { get; set; } = new();

    public IReadOnlyList<ProductListModel.CategoryOption> Categories { get; private set; } = [];

    public async Task<IActionResult> OnGetAsync()
    {
        Categories = await ProductListModel.CategoryOptionsAsync(Db);
        Form.VatRate = AmountText.Ratio(await MostCommonVatAsync(Db, setting));
        return Page();
    }

    public Task<IActionResult> OnPostAsync()
    {
        var newId = 0;
        var name = Form.Name?.Trim() ?? "";
        return OperationAsync(async () =>
        {
            var f = Form;
            if (!ModelState.IsValid)
            {
                Error = "Some fields could not be read; check the values.";
                ModelState.Clear();
                return null;
            }
            if (name.Length == 0) return Reject("Product name is required.");
            if (name.Length > 200) return Reject("Product name can be at most 200 characters.");
            if (f.SalesType is not { } salesType || !Enum.IsDefined(salesType)) return Reject("Choose a sales type.");
            if (!Enum.IsDefined(f.ShippingClass) || !Enum.IsDefined(f.StockStatus)) return Reject("Shipping class or stock status is invalid.");
            if (f.PrimaryCategory is not { } kid || await Db.Categories.SingleOrDefaultAsync(k => k.Id == kid) is not { } category)
                return Reject("Choose a primary category.");

            var code = ManufacturerCodes.Normalize(f.ManufacturerCode);
            if (code is { Length: > CommerceDb.CodeLength }) return Reject("Manufacturer code can be at most 64 characters.");
            if (code is not null && await Db.Products.AnyAsync(x => x.ManufacturerCode == code))
                return Reject($"Manufacturer code “{code}” is already used by another product.");

            var price = 0m;
            if (!string.IsNullOrWhiteSpace(f.Price) && (!AmountText.TryRead(f.Price, out price) || price < 0 || price > 100_000_000m))
                return Reject("The VAT included price could not be read (for example 12.400,00).");
            if (!AmountText.TryRead(f.VatRate, out var vat) || vat < 0 || vat > 100) return Reject("VAT rate must be between 0 and 100.");

            var baseValue = SlugManufacturer.Generate(name);
            if (baseValue.Length == 0) return Reject("Product name must contain at least one letter or digit.");
            if (baseValue.Length > CommerceDb.SlugLength - 4) baseValue = baseValue[..(CommerceDb.SlugLength - 4)].TrimEnd('-');
            var slug = baseValue;
            for (var i = 2; await BasicModel.SlugErrorAsync(Db, slug, null) is not null; i++) slug = $"{baseValue}-{i}";

            var marka = string.IsNullOrWhiteSpace(f.Marka) ? null : f.Marka.Trim();
            var max = await Db.ProductCategories.Where(x => x.CategoryId == kid).MaxAsync(x => (int?)x.Order) ?? 0;
            var u = new Product
            {
                Slug = slug,
                Name = name,
                Marka = marka is { Length: > CommerceDb.DefaultLength } ? marka[..CommerceDb.DefaultLength] : marka,
                ManufacturerCode = code,
                SalesType = salesType,
                ShippingClass = f.ShippingClass,
                IsBundle = f.IsBundle,
                Active = false,
                Temporary = false,
            };
            u.Categories.Add(new ProductCategory { Category = category, Primary = true, Order = max > 0 ? max + 1 : 0 });
            u.Variants.Add(new ProductVariant
            {
                Name = "Standard",
                GrossPrice = MoneyMath.Round(price),
                VatRate = MoneyMath.Round(vat),
                StockStatus = f.StockStatus,
                Order = 1,
            });
            Db.Products.Add(u);
            await Db.SaveChangesAsync();
            newId = u.Id;
            return "Product added as inactive. Add images and a description; once the publication check is complete, “Publish” makes it visible.";
        }, async () =>
        {
            Categories = await ProductListModel.CategoryOptionsAsync(Db);
            return Page();
        }, after: () => Redirect(ProductTabs.Address(newId, ProductTab.Basic)));
    }

    /// <summary>
    /// Suggested VAT rate for the new product and variant forms. First the "Default VAT rate" setting (single source);
    /// if it is empty, the most used rate in the catalog; if the catalog is empty too, 10 percent (the development seed uses
    /// it as well). It is only a suggestion: staff can change it in the form, and existing variants are not touched.
    /// </summary>
    public static async Task<decimal> MostCommonVatAsync(CommerceDb db, SettingReader setting) =>
        setting.Number("DefaultVatRate") is { } ratio
            ? ratio
            : (await db.Variants.AsNoTracking().GroupBy(v => v.VatRate).Select(g => new { Ratio = g.Key, Quantity = g.Count() })
                .OrderByDescending(x => x.Quantity).FirstOrDefaultAsync())?.Ratio ?? 10m;

    string? Reject(string message)
    {
        Error = message;
        return null;
    }
}
