using System.Globalization;
using System.Text.RegularExpressions;
using CommerceBackend.Web.Infrastructure;
using CommerceBackend.Web.Infrastructure.Panel;
using CommerceBackend.Web.Shared;
using CommerceBackend.Web.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CommerceBackend.Web.Pages.Admin.Products;

/// <summary>
/// Product edit, Basic tab: name, address (slug), brand, manufacturer code, descriptions, sales type, shipping class,
/// withdrawal exception, warranty, bundle flag and categories. Also the publication check, "Publish" and "Unpublish"
/// (with a redirect target for the old address). A change that would make a published product fail the check is rejected;
/// unpublish the product first.
/// </summary>
[Guide("product-basic")]
public sealed partial class BasicModel(CommerceDb db) : ProductTabModel(db)
{
    public override ProductTab Tab => ProductTab.Basic;

    /// <summary>
    /// Form fields. Texts may be empty (an empty address is generated from the name); required fields are checked in
    /// ApplyAsync with their own messages instead of the generic model binding error.
    /// </summary>
    public sealed class Input
    {
        public string? Name { get; set; }
        public string? Slug { get; set; }
        public string? Marka { get; set; }
        public string? ManufacturerCode { get; set; }
        public string? ShortDescription { get; set; }
        public string? Description { get; set; }
        public SalesType SalesType { get; set; }
        public ShippingClass ShippingClass { get; set; }
        public bool WithdrawalException { get; set; }
        public string? ExceptionJustification { get; set; }
        public int WarrantyDurationMonth { get; set; } = 24;
        public bool IsBundle { get; set; }
        public List<int> Categories { get; set; } = [];
        public int? PrimaryCategory { get; set; }

        public static Input Setup(Product u) => new()
        {
            Name = u.Name,
            Slug = u.Slug,
            Marka = u.Marka,
            ManufacturerCode = u.ManufacturerCode,
            ShortDescription = u.ShortDescription,
            Description = u.Description,
            SalesType = u.SalesType,
            ShippingClass = u.ShippingClass,
            WithdrawalException = u.WithdrawalException,
            ExceptionJustification = u.ExceptionJustification,
            WarrantyDurationMonth = u.WarrantyDurationMonth,
            IsBundle = u.IsBundle,
            Categories = u.Categories.Select(k => k.CategoryId).ToList(),
            PrimaryCategory = u.Categories.FirstOrDefault(k => k.Primary)?.CategoryId,
        };
    }

    [BindProperty] public Input Form { get; set; } = new();

    /// <summary>Redirect target when unpublishing: "category:{id}", "products" or "address" (see TargetAddress).</summary>
    [BindProperty] public string? Target { get; set; }
    [BindProperty] public string? TargetAddress { get; set; }

    public IReadOnlyList<ProductListModel.CategoryOption> AllCategories { get; private set; } = [];
    public PublicationCheckResult Check { get; private set; } = new([]);
    /// <summary>Category targets in the unpublish dialog (the product's active categories, primary first).</summary>
    public IReadOnlyList<(int Id, string Name, string Slug, bool Primary)> TargetCategories { get; private set; } = [];
    /// <summary>Where the address of an inactive product redirects to (enabled manual redirect), or null.</summary>
    public string? InactiveRedirect { get; private set; }
    /// <summary>Warning when the text seems to contain a price or percentage (numbers come from one place only).</summary>
    public string? DigitWarning { get; private set; }

    public async Task<IActionResult> OnGetAsync()
    {
        if (!await ProductTitleUploadAsync()) return NotFound();
        var u = (await PublicationCheck.UploadAsync(Db, Id, tracking: false))!;
        Form = Input.Setup(u);
        Version = VersionValue(u);
        await ViewUploadAsync(u);
        return Page();
    }

    public async Task<IActionResult> OnPostAsync()
    {
        if (!await ProductTitleUploadAsync()) return NotFound();
        return await OperationAsync(async () =>
        {
            var u = (await PublicationCheck.UploadAsync(Db, Id))!;
            VersionAudit(u);
            var before = PublicationCheck.Audit(u);
            var oldSlug = u.Slug;
            if (!await ApplyAsync(u)) return null;
            if (u.Active && PublicationCheck.NewBlocks(before, PublicationCheck.Audit(u)) is { Count: > 0 } blocks)
            {
                Error = "This change would make the published product fail the publication check: " + string.Join("; ", blocks.Select(e => e.Text)) +
                       ". Unpublish the product first or fix what is missing.";
                return null;
            }
            // An inactive product's new address must redirect to the chosen target too (otherwise it would return 404).
            if (!u.Active && u.Slug != oldSlug && await ProductPublish.InactiveAddressMoveAsync(Db, oldSlug, u.Slug) is { } moveError)
            {
                Error = moveError;
                return null;
            }
            await Db.SaveChangesAsync();
            if (u.Slug == oldSlug) return "Product saved.";
            return u.Active
                ? $"Product saved. The old address (/product/{oldSlug}) now redirects permanently to the new address."
                : $"Product saved. The product is inactive: the new address (/product/{u.Slug}) redirects to the chosen target, like the old address.";
        }, () => AgainShowAsync(formKeep: true));
    }

    public async Task<IActionResult> OnPostPublishTakeAsync()
    {
        if (!await ProductTitleUploadAsync()) return NotFound();
        return await OperationAsync(async () =>
        {
            var u = (await PublicationCheck.UploadAsync(Db, Id))!;
            VersionAudit(u);
            if (u.Active && !u.Temporary)
            {
                Error = "Product already published.";
                return null;
            }
            var k = PublicationCheck.Audit(u);
            if (!k.Ready)
            {
                Error = "Could not publish. Missing: " + string.Join("; ", k.Blocks.Select(m => m.Text)) + ".";
                return null;
            }
            var wasInactive = !u.Active;
            await ProductPublish.PublishTakeAsync(Db, u);
            await Db.SaveChangesAsync();
            return wasInactive ? "Product published; the redirect written while it was inactive is now off." : "Product published.";
        }, () => AgainShowAsync(formKeep: false));
    }

    public async Task<IActionResult> OnPostInactiveTakeAsync()
    {
        if (!await ProductTitleUploadAsync()) return NotFound();
        return await OperationAsync(async () =>
        {
            var u = await Db.Products.Include(x => x.Categories).ThenInclude(k => k.Category).SingleAsync(x => x.Id == Id);
            VersionAudit(u);
            if (!u.Active)
            {
                Error = "Product already inactive.";
                return null;
            }
            var target = TargetPath(u);
            if (target is null) return null;
            if (await ProductPublish.InactiveTakeAsync(Db, u, target) is { } error)
            {
                Error = error;
                return null;
            }
            await Db.SaveChangesAsync();
            return $"Product unpublished. {ProductPublish.ProductPath(u.Slug)} now redirects to {target}; the redirect turns off by itself when the product is published again.";
        }, () => AgainShowAsync(formKeep: false));
    }

    string? TargetPath(Product u)
    {
        var h = Target?.Trim() ?? "";
        if (h == "products") return "/products";
        if (h == "address")
        {
            if (ProductPublish.TargetError(TargetAddress, u.Slug) is { } error)
            {
                Error = error;
                return null;
            }
            return TargetAddress!.Trim();
        }
        if (h.StartsWith("category:", StringComparison.Ordinal)
            && int.TryParse(h["category:".Length..], NumberStyles.None, CultureInfo.InvariantCulture, out var kid)
            && u.Categories.FirstOrDefault(k => k.CategoryId == kid)?.Category is { } kat)
        {
            if (!kat.Active)
            {
                Error = $"Category \"{kat.Name}\" is inactive and its page does not open. Choose another target.";
                return null;
            }
            return "/products/" + kat.Slug;
        }
        Error = "Choose where the address should redirect to.";
        return null;
    }

    /// <summary>Applies the form to the product. On a rule violation it sets Error and returns false (nothing is saved).</summary>
    async Task<bool> ApplyAsync(Product u)
    {
        var f = Form;
        if (!ModelState.IsValid)
        {
            Error = "Some fields could not be read: " + string.Join(", ", ModelState.Where(x => x.Value?.Errors.Count > 0)
                .Select(x => FieldLabels.Label(x.Key.Replace("Form.", "", StringComparison.Ordinal)))) + ". Check the values.";
            ModelState.Clear();
            return false;
        }

        var name = f.Name?.Trim() ?? "";
        if (name.Length == 0) return Reject("Product name cannot be empty.");
        if (name.Length > 200) return Reject("Product name can be at most 200 characters.");

        var slug = SlugManufacturer.Generate(string.IsNullOrWhiteSpace(f.Slug) ? name : f.Slug);
        if (slug.Length == 0) return Reject("The address (slug) must contain at least one letter or digit.");
        if (slug.Length > CommerceDb.SlugLength) return Reject("The address can be at most 200 characters.");
        if (slug != u.Slug && await SlugErrorAsync(Db, slug, u.Id) is { } slugError) return Reject(slugError);

        var code = ManufacturerCodes.Normalize(f.ManufacturerCode);
        if (code is { Length: > CommerceDb.CodeLength }) return Reject("Manufacturer code can be at most 64 characters.");
        if (code is not null && code != u.ManufacturerCode && await Db.Products.AnyAsync(x => x.ManufacturerCode == code && x.Id != u.Id))
            return Reject($"Manufacturer code \"{code}\" is already used by another product.");

        var shortValue = Empty(f.ShortDescription);
        if (shortValue is { Length: > 1000 }) return Reject("Short description can be at most 1000 characters.");

        // If the editor was not touched, the incoming text equals the stored one (apart from line endings): do not rewrite it.
        var description = RowEnd(f.Description) == RowEnd(u.Description) ? u.Description : HtmlCleaner.Clear(f.Description);
        if (description is { Length: > CommerceDb.LongText }) return Reject("Description is too long (at most 20,000 characters).");

        if (!Enum.IsDefined(f.SalesType) || !Enum.IsDefined(f.ShippingClass)) return Reject("Sales type or shipping class is invalid.");
        var justification = Empty(f.ExceptionJustification);
        if (f.WithdrawalException && justification is null)
            return Reject("A justification is required when withdrawal exception is checked (for example \"Made to measure\").");
        if (justification is { Length: > 1000 }) return Reject("Exception justification can be at most 1000 characters.");
        if (f.WarrantyDurationMonth is < 0 or > 120) return Reject("Warranty duration must be between 0 and 120 months.");

        var marka = Empty(f.Marka);
        if (marka is { Length: > CommerceDb.DefaultLength }) return Reject("Brand is too long.");

        if (!await CategoriesApplyAsync(u)) return false;

        u.Name = name;
        u.Slug = slug;
        u.Marka = marka;
        u.ManufacturerCode = code;
        u.ShortDescription = shortValue;
        u.Description = description;
        u.SalesType = f.SalesType;
        u.ShippingClass = f.ShippingClass;
        u.WithdrawalException = f.WithdrawalException;
        u.ExceptionJustification = justification;
        u.WarrantyDurationMonth = f.WarrantyDurationMonth;
        u.IsBundle = f.IsBundle;
        return true;
    }

    async Task<bool> CategoriesApplyAsync(Product u)
    {
        var selected = Form.Categories.Distinct().ToList();
        if (Form.PrimaryCategory is not { } primary) return Reject("Choose a primary category (used for the breadcrumb and the main list).");
        if (!selected.Contains(primary)) selected.Add(primary);
        var categories = await Db.Categories.Where(k => selected.Contains(k.Id)).ToDictionaryAsync(k => k.Id);
        if (categories.Count != selected.Count) return Reject("One of the selected categories was not found; reload the page.");

        foreach (var uk in u.Categories.Where(k => !selected.Contains(k.CategoryId)).ToList())
        {
            u.Categories.Remove(uk);
            Db.ProductCategories.Remove(uk);
        }
        foreach (var id in selected.Where(id => u.Categories.All(k => k.CategoryId != id)))
        {
            // Order within the category: appended at the end if the category is sorted manually; stays 0 if all are 0 (sorted by name).
            var max = await Db.ProductCategories.Where(x => x.CategoryId == id).MaxAsync(x => (int?)x.Order) ?? 0;
            u.Categories.Add(new ProductCategory { Product = u, CategoryId = id, Category = categories[id], Order = max > 0 ? max + 1 : 0 });
        }
        foreach (var uk in u.Categories)
            if (uk.Primary != (uk.CategoryId == primary)) uk.Primary = uk.CategoryId == primary;
        return true;
    }

    /// <summary>
    /// Checks that a new address is available: it cannot be another product's address or old address (which redirects there),
    /// or the old path of an enabled redirect (the redirect would shadow the product page). New products use the same rule.
    /// </summary>
    internal static async Task<string?> SlugErrorAsync(CommerceDb db, string slug, int? productId)
    {
        if (await db.Products.AnyAsync(x => x.Slug == slug && x.Id != productId)) return $"The address \"{slug}\" is already used by another product.";
        if (await db.SlugHistory.AnyAsync(x => x.OldSlug == slug && x.ProductId != productId))
            return $"The address \"{slug}\" used to belong to another product and redirects to it; choose another address.";
        var path = ProductPublish.ProductPath(slug);
        if (await db.Redirects.AnyAsync(x => x.OldPath == path && x.OldQuery == "" && x.Active))
            return $"The address {path} is used by an enabled redirect; choose another address.";
        return null;
    }

    bool Reject(string message)
    {
        Error = message;
        return false;
    }

    static string? Empty(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    static string? RowEnd(string? s) => s?.Replace("\r\n", "\n", StringComparison.Ordinal).Trim();

    async Task<IActionResult> AgainShowAsync(bool formKeep)
    {
        await ProductTitleUploadAsync();
        var u = await PublicationCheck.UploadAsync(Db, Id, tracking: false);
        if (u is null) return NotFound();
        if (!formKeep) Form = Input.Setup(u);
        await ViewUploadAsync(u);
        return Page();
    }

    async Task ViewUploadAsync(Product u)
    {
        AllCategories = await ProductListModel.CategoryOptionsAsync(Db);
        Check = PublicationCheck.Audit(u);
        TargetCategories = u.Categories.Where(k => k.Category.Active).OrderByDescending(k => k.Primary).ThenBy(k => k.Category.Order)
            .Select(k => (k.CategoryId, k.Category.Name, k.Category.Slug, k.Primary)).ToList();
        Target ??= TargetCategories.Count > 0 ? "category:" + TargetCategories[0].Id.ToString(CultureInfo.InvariantCulture) : "products";
        if (!u.Active)
        {
            var path = ProductPublish.ProductPath(u.Slug);
            InactiveRedirect = await Db.Redirects.AsNoTracking()
                .Where(x => x.OldPath == path && x.OldQuery == "" && x.Active).Select(x => x.NewPath).FirstOrDefaultAsync();
        }
        var text = $"{u.ShortDescription} {HtmlCleaner.PlainText(u.Description)}";
        if (DigitPattern().IsMatch(text))
            DigitWarning = "The description seems to contain a price or percentage (₺, TL or %). Prices come from the variant table and rates from settings; " +
                           "a number written in the text goes stale when they change. Remove it if possible.";
    }

    [GeneratedRegex(@"₺\s*\d|\d[\d.,]*\s*(₺|TL\b)|%\s*\d|\d\s*%", RegexOptions.IgnoreCase)]
    private static partial Regex DigitPattern();
}
