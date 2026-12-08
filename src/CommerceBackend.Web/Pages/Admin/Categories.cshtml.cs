using System.Globalization;
using System.Text.RegularExpressions;
using CommerceBackend.Web.Infrastructure;
using CommerceBackend.Web.Infrastructure.Panel;
using CommerceBackend.Web.Shared;
using CommerceBackend.Web.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CommerceBackend.Web.Pages.Admin;

/// <summary>
/// Categories page. Left: the tree, where order and parent are changed by dragging or with the move buttons, saved as one
/// operation. Right: the selected category's form (name, address, parent, intro text, guide text, meta), cover image, product
/// order within the category (ProductCategory.Order, used by the storefront) and deactivation. Rules: no loops (a category cannot
/// go under its own descendant); a changed address redirects (301) from the old one (CategoryAddress); categories are never
/// deleted, only deactivated, and the dialog shows the number of affected products.
/// </summary>
[Guide("categories")]
public sealed partial class CategoriesModel(CommerceDb db) : PanelPageModel(db)
{
    const int LoginLength = 2000;
    const int MetaDescriptionLength = 512;

    /// <summary>Selected category (without it, only the tree and the "new category" form show).</summary>
    [FromRoute(Name = "id")] public int? Id { get; set; }

    /// <summary>Search text of the cover picker (GET).</summary>
    [BindProperty(SupportsGet = true, Name = "media")] public string? MediaSearch { get; set; }

    public sealed class Input
    {
        public string? Name { get; set; }
        public string? Slug { get; set; }
        public int? ParentId { get; set; }
        public string? Login { get; set; }
        public string? Description { get; set; }
        public string? MetaTitle { get; set; }
        public string? MetaDescription { get; set; }
    }

    public sealed class NewInput
    {
        public string? Name { get; set; }
        public string? Slug { get; set; }
        public int? ParentId { get; set; }
    }

    [BindProperty] public Input Form { get; set; } = new();
    [BindProperty] public NewInput New { get; set; } = new();

    /// <summary>Tree form: category ids in tree order (parent before its subcategories) and the parent of each (empty = root).</summary>
    [BindProperty] public List<int> TreeId { get; set; } = [];
    [BindProperty] public List<string?> TreeParent { get; set; } = [];

    /// <summary>Product order within the category: product ids in the new order.</summary>
    [BindProperty(Name = "Order")] public List<int> ProductOrder { get; set; } = [];

    /// <summary>Cover selection (empty removes the cover).</summary>
    [BindProperty] public int? MediaId { get; set; }

    /// <summary>Where the address goes when deactivating: "products" (default), "parent" or "none".</summary>
    [BindProperty] public string? Target { get; set; }

    public sealed record Row(int Id, string Name, string Slug, int? ParentId, int Order, bool Active, int ProductCount, DateTime Update);

    public sealed record Node(Row K, IReadOnlyList<Node> Children);

    public sealed record ParentOption(int Id, string Label);

    /// <summary>A row of the in-category order list. Price is the storefront price (first active variant); the list is sorted by it when no order is set.</summary>
    public sealed record ProductRow(int ProductId, string Name, string? Code, string? Image, bool Active, bool Temporary, bool Primary, int Order, decimal Price);

    public sealed record Cover(int Id, string Name, string Small, bool InTrash);

    public IReadOnlyList<Node> Roots { get; private set; } = [];
    public int CategoryCount { get; private set; }
    /// <summary>Tree form version: the latest update time of any category (if someone saved in between, saving the order conflicts).</summary>
    public long TreeVersion { get; private set; }
    /// <summary>All categories in tree order, indented (parent picker of the new category form).</summary>
    public IReadOnlyList<ParentOption> AllOptions { get; private set; } = [];

    public Row? Selected { get; private set; }
    /// <summary>Current version of the selected category (cover, product order and deactivation forms).</summary>
    public long CategoryVersion { get; private set; }
    /// <summary>
    /// Category form version: the current version on load; if saving the form failed, the submitted version is kept (so a
    /// corrected form does not overwrite what someone else saved in between).
    /// </summary>
    public long FormVersion { get; private set; }
    /// <summary>Possible parents of the selected category (excluding itself and its descendants).</summary>
    public IReadOnlyList<ParentOption> ParentOptions { get; private set; } = [];
    public IReadOnlyList<ProductRow> Products { get; private set; } = [];
    public int PrimaryCount { get; private set; }
    public int ActiveAltCount { get; private set; }
    public string? ParentName { get; private set; }
    public bool ParentActive { get; private set; }
    public Cover? SelectedCover { get; private set; }
    public MediaPicker? CoverPicker { get; private set; }

    /// <summary>Whether the category form sent the POST (its version is preserved on the error screen).</summary>
    bool formSent;

    public async Task<IActionResult> OnGetAsync() => await UploadAsync(formFill: true) ? Page() : NotFound();

    /// <summary>Loads the tree and (if selected) the category screen. On a POST error the form keeps the submitted values.</summary>
    async Task<bool> UploadAsync(bool formFill)
    {
        var rows = await Db.Categories.AsNoTracking()
            .Select(k => new Row(k.Id, k.Name, k.Slug, k.ParentId, k.Order, k.Active, k.Products.Count, k.UpdateDate))
            .ToListAsync();
        CategoryCount = rows.Count;
        TreeVersion = rows.Count == 0 ? 0 : rows.Max(x => x.Update).Ticks;
        var ids = rows.Select(x => x.Id).ToHashSet();
        // A category whose parent is missing is shown at the root (so bad data does not make it vanish from the tree).
        var children = rows.ToLookup(x => x.ParentId is { } u && ids.Contains(u) ? u : (int?)null);
        List<Node> Dal(int? parent) =>
            CategoryTree.Sort(children[parent], x => x.Order, x => x.Name, x => x.Id).Select(x => new Node(x, Dal(x.Id))).ToList();
        Roots = Dal(null);
        AllOptions = Options(Roots, null);

        if (Id is not { } id) return true;
        Selected = rows.SingleOrDefault(x => x.Id == id);
        if (Selected is null) return false;

        var k = await Db.Categories.AsNoTracking().SingleAsync(x => x.Id == id);
        CategoryVersion = VersionValue(k);
        FormVersion = formSent && Version is { } sent ? sent : CategoryVersion;
        if (formFill || !formSent)
            Form = new Input
            {
                Name = k.Name, Slug = k.Slug, ParentId = k.ParentId, Login = k.Login, Description = k.Description,
                MetaTitle = k.MetaTitle, MetaDescription = k.MetaDescription,
            };

        var parentMap = rows.ToDictionary(x => x.Id, x => x.ParentId);
        var forbidden = CategoryTree.Subs(id, parentMap);
        forbidden.Add(id);
        ParentOptions = Options(Roots, forbidden);
        var parent = k.ParentId is { } u2 ? rows.SingleOrDefault(x => x.Id == u2) : null;
        ParentName = parent?.Name;
        ParentActive = parent?.Active == true;
        ActiveAltCount = rows.Count(x => x.ParentId == id && x.Active);

        var products = await Db.ProductCategories.AsNoTracking().Where(x => x.CategoryId == id)
            .Select(x => new ProductRow(x.ProductId, x.Product.Name, x.Product.ManufacturerCode,
                x.Product.Images.OrderBy(g => g.Order).ThenBy(g => g.Id).Select(g => g.Path).FirstOrDefault(),
                x.Product.Active, x.Product.Temporary, x.Primary, x.Order,
                x.Product.Variants.Where(v => v.Active).OrderBy(v => v.Order).ThenBy(v => v.Id).Select(v => (decimal?)v.GrossPrice).FirstOrDefault() ?? 0m))
            .ToListAsync();
        // Same rule as the storefront (Catalog.CategoryWithinSort): the order shown here is the storefront order.
        Products = Catalog.CategoryWithinSort(products, x => x.Order, x => x.Price, x => x.Name, x => x.ProductId).ToList();
        PrimaryCount = products.Count(x => x.Primary);

        if (k.CoverMediaId is { } mid)
            SelectedCover = await Db.MediaFiles.AsNoTracking().Where(x => x.Id == mid)
                .Select(x => new { x.Id, x.OriginalName, x.Hash, x.Unused }).ToListAsync() is [var m]
                ? new Cover(m.Id, m.OriginalName ?? "Media " + m.Id.ToString(CultureInfo.InvariantCulture), MediaPicker.SmallPath(m.Hash), m.Unused)
                : null;
        CoverPicker = new MediaPicker("Choose cover from media", "Cover",
            new Dictionary<string, string> { ["id"] = id.ToString(CultureInfo.InvariantCulture) },
            CategoryVersion, "media", MediaSearch, new Dictionary<string, string>(), await MediaPicker.SearchAsync(Db, MediaSearch));
        return true;
    }

    /// <summary>Indented options in tree order; ids in the forbidden set (and their descendants) are skipped.</summary>
    static List<ParentOption> Options(IReadOnlyList<Node> nodes, HashSet<int>? forbidden, int depth = 0)
    {
        var list = new List<ParentOption>();
        foreach (var d in nodes)
        {
            if (forbidden?.Contains(d.K.Id) == true) continue;
            list.Add(new ParentOption(d.K.Id, new string(' ', depth * 2) + (depth > 0 ? "└ " : "") + d.K.Name + (d.K.Active ? "" : " (inactive)")));
            list.AddRange(Options(d.Children, forbidden, depth + 1));
        }
        return list;
    }

    async Task<IActionResult> AgainShowAsync() => await UploadAsync(formFill: false) ? Page() : NotFound();

    /// <summary>
    /// Page to open after an operation. The 301 map version is refreshed automatically when the operation is confirmed
    /// (RedirectChangeInterceptor bumps it).
    /// </summary>
    IActionResult After(object? rota = null) => rota is null ? RedirectToPage() : RedirectToPage(rota);

    // ---------------- Tree: order and parent category ----------------

    public Task<IActionResult> OnPostTreeAsync() => OperationAsync(async () =>
        {
            if (Version is null || TreeId.Count != TreeParent.Count)
            {
                Error = "The tree form is incomplete. Reload the page and try again.";
                return null;
            }
            var all = await Db.Categories.ToListAsync();
            // If a category changed (or was added) after you opened the page, the order is not saved.
            if (all.Count > 0 && all.MaxBy(x => x.UpdateDate) is { } last && last.UpdateDate.Ticks != Version)
                VersionAudit(last);

            var ids = all.ToDictionary(x => x.Id);
            if (TreeId.Count != ids.Count || TreeId.Distinct().Count() != TreeId.Count || TreeId.Any(x => !ids.ContainsKey(x)))
            {
                Error = "The category list changed after you opened the page. Reload the page and try again.";
                return null;
            }

            var newParent = new Dictionary<int, int?>();
            for (var i = 0; i < TreeId.Count; i++)
            {
                int? u = int.TryParse(TreeParent[i], NumberStyles.None, CultureInfo.InvariantCulture, out var x) && x > 0 ? x : null;
                if (u is { } uu && (uu == TreeId[i] || !ids.ContainsKey(uu)))
                {
                    Error = "The tree contains an invalid parent category. Reload the page and try again.";
                    return null;
                }
                newParent[TreeId[i]] = u;
            }
            if (CategoryTree.LoopVar(newParent))
            {
                Error = "A category cannot be moved under its own subcategory.";
                return null;
            }

            // New order per sibling group; if a group's order and members are unchanged, no row is written.
            var groups = TreeId.GroupBy(x => newParent[x]);
            foreach (var g in groups)
            {
                var newValue = g.ToList();
                var present = CategoryTree.Sort(all.Where(x => x.ParentId == g.Key), x => x.Order, x => x.Name, x => x.Id).Select(x => x.Id).ToList();
                if (newValue.SequenceEqual(present)) continue;
                for (var i = 0; i < newValue.Count; i++)
                {
                    var k = ids[newValue[i]];
                    k.ParentId = g.Key;
                    k.Order = i + 1;
                }
            }
            await Db.SaveChangesAsync();
            return "Category tree saved.";
        },
        AgainShowAsync);

    // ---------------- New category ----------------

    public Task<IActionResult> OnPostNewAsync()
    {
        var newId = 0;
        return OperationAsync(async () =>
            {
                var name = New.Name?.Trim();
                if (string.IsNullOrEmpty(name))
                {
                    Error = "Enter a name for the new category.";
                    return null;
                }
                if (name.Length > CommerceDb.DefaultLength)
                {
                    Error = $"The category name can be at most {CommerceDb.DefaultLength} characters.";
                    return null;
                }
                var slug = await SlugAuditAsync(New.Slug, name, itself: null);
                if (slug is null) return null;
                if (New.ParentId is { } u && !await Db.Categories.AnyAsync(x => x.Id == u))
                {
                    Error = "The selected parent category was not found.";
                    return null;
                }
                if (await CategoryAddress.OpenAsync(Db, slug) is { } h)
                {
                    Error = h;
                    return null;
                }
                var k = new Category { Name = name, Slug = slug, ParentId = New.ParentId, Order = await NextOrderAsync(New.ParentId), Active = true };
                Db.Categories.Add(k);
                await Db.SaveChangesAsync();
                newId = k.Id;
                return $"Category \"{name}\" was added. Link products to it from the product's Basic tab; a category with no products is not visible on the storefront.";
            },
            AgainShowAsync,
            after: () => After(new { id = newId }));
    }

    // ---------------- Category form ----------------

    public Task<IActionResult> OnPostSaveAsync()
    {
        formSent = true;
        return OperationAsync(SaveAsync, AgainShowAsync, after: () => After());
    }

    /// <summary>Saves the category form (runs inside OperationAsync).</summary>
    async Task<string?> SaveAsync()
    {
        var k = await Db.Categories.SingleOrDefaultAsync(x => x.Id == Id);
        if (k is null)
        {
            Error = "Category not found.";
            return null;
        }
        VersionAudit(k);

        var name = Form.Name?.Trim();
        if (string.IsNullOrEmpty(name))
        {
            Error = "The category name cannot be empty.";
            return null;
        }
        if (name.Length > CommerceDb.DefaultLength)
        {
            Error = $"The category name can be at most {CommerceDb.DefaultLength} characters.";
            return null;
        }
        var slug = await SlugAuditAsync(Form.Slug, name, itself: k.Id);
        if (slug is null) return null;

        var parents = await Db.Categories.AsNoTracking().ToDictionaryAsync(x => x.Id, x => x.ParentId);
        if (Form.ParentId is { } u && (u == k.Id || !parents.ContainsKey(u)))
        {
            Error = "The selected parent category is invalid.";
            return null;
        }
        parents[k.Id] = Form.ParentId;
        if (CategoryTree.LoopVar(parents))
        {
            Error = "A category cannot be moved under its own subcategory.";
            return null;
        }

        if (Long(Form.Login, LoginLength, "Intro text") || Long(Form.Description, CommerceDb.LongText, "Guide text below the list")
            || Long(Form.MetaTitle, CommerceDb.DefaultLength, "Meta title") || Long(Form.MetaDescription, MetaDescriptionLength, "Meta description"))
            return null;

        var message = "Category saved.";
        if (slug != k.Slug)
        {
            if (!k.Active)
            {
                Error = "The address of an inactive category cannot be changed. Activate the category first.";
                return null;
            }
            if (await CategoryAddress.SlugChangedAsync(Db, k.Slug, slug) is { } h)
            {
                Error = h;
                return null;
            }
            message += $" The old address ({CategoryAddress.Path(k.Slug)}) now redirects permanently to the new one ({CategoryAddress.Path(slug)}).";
        }
        if (k.ParentId != Form.ParentId)
        {
            k.ParentId = Form.ParentId;
            k.Order = await NextOrderAsync(Form.ParentId);
        }
        k.Name = name;
        k.Slug = slug;
        k.Login = Empty(Form.Login);
        // The guide text is rich text (same editor as the product description); it is cleaned to allowed tags on save.
        // Untouched text is cleaned again so it is not counted as "changed" for nothing.
        k.Description = RowEnd(Form.Description) == RowEnd(k.Description) ? k.Description : HtmlCleaner.Clear(Form.Description);
        k.MetaTitle = Empty(Form.MetaTitle);
        k.MetaDescription = Empty(Form.MetaDescription);
        await Db.SaveChangesAsync();
        if (DigitVar(k.Login) || DigitVar(k.Description) || DigitVar(k.MetaDescription))
            message += " Note: the text contains a price or percentage. Numbers that can change should not be typed into text; they come from products and settings.";
        return message;
    }

    // ---------------- Cover image ----------------

    public Task<IActionResult> OnPostCoverAsync() => OperationAsync(async () =>
        {
            var k = await Db.Categories.SingleOrDefaultAsync(x => x.Id == Id);
            if (k is null)
            {
                Error = "Category not found.";
                return null;
            }
            VersionAudit(k);
            if (MediaId is { } m && !await Db.MediaFiles.AnyAsync(x => x.Id == m && !x.Unused))
            {
                Error = "The selected image is not in the media library (it may have been moved to the trash).";
                return null;
            }
            k.CoverMediaId = MediaId;
            await Db.SaveChangesAsync();
            return MediaId is null
                ? "Cover removed."
                : "Cover image saved.";
        },
        AgainShowAsync);

    // ---------------- Product order within the category ----------------

    public Task<IActionResult> OnPostProductOrderAsync() => OperationAsync(async () =>
        {
            var k = await Db.Categories.SingleOrDefaultAsync(x => x.Id == Id);
            if (k is null)
            {
                Error = "Category not found.";
                return null;
            }
            VersionAudit(k);
            var links = await Db.ProductCategories.Include(x => x.Product).ThenInclude(u => u.Variants).Where(x => x.CategoryId == k.Id).ToListAsync();
            var productIds = links.Select(x => x.ProductId).ToHashSet();
            if (ProductOrder.Count != links.Count || ProductOrder.Distinct().Count() != ProductOrder.Count || !ProductOrder.All(productIds.Contains))
            {
                Error = "The products of this category changed after you opened the page. Reload the page and try again.";
                return null;
            }
            var present = Catalog.CategoryWithinSort(links, x => x.Order, x => StorefrontPrice(x.Product), x => x.Product.Name, x => x.ProductId)
                .Select(x => x.ProductId).ToList();
            if (present.SequenceEqual(ProductOrder)) return "The order did not change.";
            var map = links.ToDictionary(x => x.ProductId);
            for (var i = 0; i < ProductOrder.Count; i++) map[ProductOrder[i]].Order = i + 1;
            await Db.SaveChangesAsync();
            return "Product order saved. The category page lists products in this order.";
        },
        AgainShowAsync);

    // ---------------- Deactivate and activate ----------------

    public Task<IActionResult> OnPostInactiveAsync() => OperationAsync(async () =>
        {
            var k = await Db.Categories.SingleOrDefaultAsync(x => x.Id == Id);
            if (k is null)
            {
                Error = "Category not found.";
                return null;
            }
            VersionAudit(k);
            if (!k.Active)
            {
                Error = "The category is already inactive.";
                return null;
            }
            var productCount = await Db.ProductCategories.CountAsync(x => x.CategoryId == k.Id);
            if (productCount > 0 && !ConfirmationGiven())
            {
                Error = $"This category has {productCount} products. Confirm deactivation in the confirmation dialog.";
                return null;
            }
            string? target;
            switch (Target)
            {
                case "none":
                    target = null;
                    break;
                case "parent":
                    var parent = k.ParentId is { } u ? await Db.Categories.AsNoTracking().SingleOrDefaultAsync(x => x.Id == u) : null;
                    if (parent is not { Active: true })
                    {
                        Error = "There is no parent category, or it is inactive. Redirect the address somewhere else.";
                        return null;
                    }
                    // A category without products has no page (404), so the 301 must not lead to an empty page (same rule as deactivating a product).
                    if (!await Db.Products.AnyAsync(x => x.Active && x.Variants.Any(v => v.Active) && x.Categories.Any(c => c.CategoryId == parent.Id)))
                    {
                        Error = $"Category \"{parent.Name}\" has no products on the storefront, so its page does not open. Redirect the address to all products.";
                        return null;
                    }
                    target = CategoryAddress.Path(parent.Slug);
                    break;
                default:
                    target = "/products";
                    break;
            }
            k.Active = false;
            if (target is not null) await CategoryAddress.InactiveRedirectAsync(Db, k.Slug, target);
            await Db.SaveChangesAsync();
            var address = CategoryAddress.Path(k.Slug);
            return $"\"{k.Name}\" was deactivated." + (target is null
                ? $" The address {address} no longer opens (404)."
                : $" The address {address} redirects to {target}. The redirect closes automatically when the category is activated again.");
        },
        AgainShowAsync,
        after: () => After());

    public Task<IActionResult> OnPostActiveAsync() => OperationAsync(async () =>
        {
            var k = await Db.Categories.SingleOrDefaultAsync(x => x.Id == Id);
            if (k is null)
            {
                Error = "Category not found.";
                return null;
            }
            VersionAudit(k);
            if (k.Active)
            {
                Error = "The category is already active.";
                return null;
            }
            if (await CategoryAddress.OpenAsync(Db, k.Slug) is { } h)
            {
                Error = h;
                return null;
            }
            k.Active = true;
            await Db.SaveChangesAsync();
            return $"\"{k.Name}\" is active again; its address ({CategoryAddress.Path(k.Slug)}) is open.";
        },
        AgainShowAsync,
        after: () => After());

    // ---------------- helpers ----------------

    /// <summary>Address: generated from the name if not entered (Turkish letters are transliterated); sets Error if empty, too long or already used.</summary>
    async Task<string?> SlugAuditAsync(string? entered, string name, int? itself)
    {
        var slug = SlugManufacturer.Generate(string.IsNullOrWhiteSpace(entered) ? name : entered);
        if (slug.Length == 0)
        {
            Error = "The address cannot be empty: it must contain a letter or digit.";
            return null;
        }
        if (slug.Length > CommerceDb.SlugLength)
        {
            Error = $"The address can be at most {CommerceDb.SlugLength} characters.";
            return null;
        }
        if (await Db.Categories.AnyAsync(x => x.Slug == slug && x.Id != itself))
        {
            Error = $"The address \"{slug}\" is used by another category.";
            return null;
        }
        return slug;
    }

    /// <summary>Puts the category after its siblings: largest order + 1.</summary>
    async Task<int> NextOrderAsync(int? parent) =>
        (await Db.Categories.Where(x => x.ParentId == parent).Select(x => (int?)x.Order).MaxAsync() ?? 0) + 1;

    bool Long(string? text, int limit, string field)
    {
        if (text is null || text.Trim().Length <= limit) return false;
        Error = $"{field} can be at most {limit.ToString("N0", CultureInfo.InvariantCulture)} characters.";
        return true;
    }

    static string? Empty(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    /// <summary>The product's storefront price: that of the first active variant (the card price in Catalog); 0 if none.</summary>
    static decimal StorefrontPrice(Product u) =>
        u.Variants.Where(v => v.Active).OrderBy(v => v.Order).ThenBy(v => v.Id).Select(v => v.GrossPrice).FirstOrDefault();

    static string? RowEnd(string? s) => s?.Replace("\r\n", "\n", StringComparison.Ordinal).Trim();

    /// <summary>True if the text contains a price or percentage that can change ("₺1.500", "1500 TL", "%10").</summary>
    static bool DigitVar(string? s) => s is not null && DigitPattern().IsMatch(s);

    [GeneratedRegex(@"₺\s*\d|\d[\d.,]*\s*(₺|TL\b|%)|%\s*\d", RegexOptions.CultureInvariant)]
    private static partial Regex DigitPattern();
}
