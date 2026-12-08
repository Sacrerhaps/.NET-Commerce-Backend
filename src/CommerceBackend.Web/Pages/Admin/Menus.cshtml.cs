using System.Globalization;
using CommerceBackend.Web.Infrastructure;
using CommerceBackend.Web.Infrastructure.Content;
using CommerceBackend.Web.Infrastructure.Panel;
using CommerceBackend.Web.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using PageEntity = CommerceBackend.Web.Data.SitePage;

namespace CommerceBackend.Web.Pages.Admin;

/// <summary>One row of the menu item form. Code: the row code written to the form ("i{id}" for a saved row, "n…" for a new one). Level 1 or 2.</summary>
public sealed record MenuItemRow(string Code, int? Id, int Level, string Label, MenuTargetType TargetType, int? Category, int? SitePage, int? Product,
    string? ProductName, int? Legal, string? Url, int? Quantity, bool Active, bool NewTab, string? Warning, string? Error);

public sealed record MenuCard(MenuPosition Position, string Name, string Description, bool TitleVar, string? Title, long Version,
    IReadOnlyList<MenuItemRow> Items, string? Error);

/// <summary>Option lists used when rendering rows.</summary>
public sealed record MenuContext(IReadOnlyList<CategoryOption> Categories, IReadOnlyList<(int Id, string Name)> Pages);

public sealed record MenuItemFormModel(MenuPosition Position, MenuItemRow Item, MenuContext Context);

/// <summary>
/// Menus: main menu, mobile menu, 3 footer columns and the legal link strip. Each position is a card with its own form and its own
/// "Save" button (concurrency check against the version of the position).
/// Item: label, target type (category, page, product, legal text, address, "automatic from categories", blog list), target, new tab, active.
/// At most two levels: a "Level 2" item sits under the level 1 item before it; a third level is rejected. A "Group title" has no
/// link: it exists only in the main and mobile menus, only at the top level, and opens its children (a panel with images in the main
/// menu, an expandable list in the mobile menu); it is not rendered when it has no visible child. An item whose target is inactive
/// (or missing from the storefront) is hidden on the storefront and shows a warning on its row. An item removed from the menu is deleted.
/// </summary>
[Guide("menus")]
public sealed class MenusModel(CommerceDb db, StorefrontContent content) : PanelPageModel(db)
{
    public const int MaxItems = 40;

    public static readonly IReadOnlyList<(MenuPosition Position, string Name, string Description, bool TitleVar)> Locations =
    [
        (MenuPosition.Parent, "Main menu", "Links at the top of the site (wide screens). Second level items become a dropdown panel; category items show the category image on the card.", false),
        (MenuPosition.Mobile, "Mobile menu", "The menu that opens from the left on a phone. Group headers become expandable lists; other second level items appear indented under the item above.", false),
        (MenuPosition.Footer1, "Footer: column 1", "The first of the link columns at the bottom of the page.", true),
        (MenuPosition.Footer2, "Footer: column 2", "The second link column in the footer.", true),
        (MenuPosition.Footer3, "Footer: column 3", "The third link column in the footer.", true),
        (MenuPosition.Legal, "Legal link strip", "Legal links written side by side in the thin strip at the very bottom of the footer.", false),
    ];

    public IReadOnlyList<MenuCard> Cards { get; private set; } = [];
    public MenuContext Context { get; private set; } = new([], []);
    public IReadOnlyList<(LegalTextType Type, string Name)> LegalTypes { get; } = LegalTextInfo.All.Select(b => (b.Type, b.Name)).ToList();

    /// <summary>Keeps what was submitted for the position when the screen is shown again after an error.</summary>
    MenuPosition? sentPosition;
    List<MenuItemRow>? sentItems;
    string? sentTitle;
    string? cardError;

    public async Task<IActionResult> OnGetAsync()
    {
        await UploadAsync();
        return Page();
    }

    /// <summary>Product search (target picker): name, manufacturer code or address.</summary>
    public async Task<IActionResult> OnGetProductAsync(string? q)
    {
        var query = Db.Products.AsNoTracking().Where(x => x.Active);
        if (!string.IsNullOrWhiteSpace(q))
        {
            var pattern = "%" + q.Trim().Replace("%", "", StringComparison.Ordinal).Replace("_", "", StringComparison.Ordinal) + "%";
            query = query.Where(x => EF.Functions.Like(x.Name, pattern) || (x.ManufacturerCode != null && EF.Functions.Like(x.ManufacturerCode, pattern)) || EF.Functions.Like(x.Slug, pattern));
        }
        var rows = await query.OrderBy(x => x.Name).Take(30).Select(x => new { x.Id, x.Name, x.ManufacturerCode }).ToListAsync();
        return new JsonResult(rows.Select(x => new { id = x.Id, name = x.Name, code = x.ManufacturerCode }));
    }

    public async Task<IActionResult> OnPostSaveAsync(string? position)
    {
        // The position name is read from the route (the MVC enum binder silently falls back to the default for an unknown value).
        if (!Enum.TryParse<MenuPosition>(position, ignoreCase: false, out var positionType) || !Enum.IsDefined(positionType)) return NotFound();
        var kon = positionType;
        var name = Locations.First(k => k.Position == kon).Name;
        return await OperationAsync(async () =>
            {
                cardError = null;
                sentPosition = kon;
                var (items, title) = Read(kon);
                sentItems = items.ToList();
                sentTitle = title;

                var menu = await Db.Menus.Include(x => x.Items).SingleOrDefaultAsync(x => x.Position == kon);
                if (menu is null) { menu = new Menu { Position = kon }; Db.Menus.Add(menu); }
                else VersionAudit(menu);

                var audited = await AuditAsync(kon, items);
                sentItems = audited.Items;
                if (audited.Error is { } error) { cardError = error; Error = error; return null; }

                if (Locations.First(k => k.Position == kon).TitleVar) menu.Title = string.IsNullOrWhiteSpace(title) ? null : title.Trim();
                var existing = menu.Items.ToDictionary(o => o.Id);
                var seen = new HashSet<int>();
                MenuItem? parent = null;
                var orderParent = 0;
                var orderAlt = 0;
                foreach (var g in audited.Items)
                {
                    MenuItem item;
                    if (g.Id is { } id && existing.TryGetValue(id, out var m)) { item = m; seen.Add(id); }
                    else { item = new MenuItem { Label = g.Label }; menu.Items.Add(item); }
                    if (g.Level == 1) { parent = item; item.Parent = null; item.Order = ++orderParent; orderAlt = 0; }
                    else { item.Parent = parent; item.Order = ++orderAlt; }
                    item.Label = g.Label;
                    item.TargetType = g.TargetType;
                    item.TargetId = g.TargetType switch
                    {
                        MenuTargetType.Category => g.Category,
                        MenuTargetType.SitePage => g.SitePage,
                        MenuTargetType.Product => g.Product,
                        MenuTargetType.LegalText => g.Legal,
                        _ => null,
                    };
                    item.Url = g.TargetType == MenuTargetType.Url ? g.Url : null;
                    item.Quantity = g.TargetType == MenuTargetType.CategoriesAutomatic ? g.Quantity : null;
                    item.Active = g.Active;
                    item.NewTab = g.NewTab;
                }
                foreach (var deleted in existing.Values.Where(o => !seen.Contains(o.Id))) Db.MenuItems.Remove(deleted);

                var changed = Db.ChangeTracker.Entries<MenuItem>().Any(e => e.State != EntityState.Unchanged)
                              || Db.Entry(menu).State == EntityState.Added
                              || Db.Entry(menu).Properties.Any(p => p.IsModified && p.Metadata.Name != nameof(ITimeStamped.UpdateDate));
                if (!changed) return "No changes; nothing was saved.";
                await Db.SaveChangesAsync();
                return $"{name} saved. It is visible on the site right away.";
            },
            againShow: async () => { await UploadAsync(); return Page(); },
            after: () => LocalRedirect("/admin/menus#m-" + kon));
    }

    // --- Form reading ---------------------------------------------------------------------------------------------------------

    string? Field(MenuPosition position, string code, string name) => Request.Form.TryGetValue($"m:{position}:o:{code}:{name}", out var v) ? v.ToString() : null;

    static int? Number(string? s) => int.TryParse(s?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : null;

    (List<MenuItemRow> Items, string? Title) Read(MenuPosition position)
    {
        var list = new List<MenuItemRow>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var k in Request.Form[$"m:{position}:s"].Select(x => x?.Trim()))
        {
            if (string.IsNullOrEmpty(k) || k.Contains(':') || !seen.Add(k)) continue;
            var type = Enum.TryParse<MenuTargetType>(Field(position, k, "targetType"), out var t) && Enum.IsDefined(t) ? t : MenuTargetType.Url;
            string? Empty(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
            list.Add(new MenuItemRow(k, Number(Field(position, k, "id")), Number(Field(position, k, "level")) ?? 1, Field(position, k, "label")?.Trim() ?? "", type,
                Number(Field(position, k, "category")), Number(Field(position, k, "page")), Number(Field(position, k, "product")), null, Number(Field(position, k, "legal")),
                Empty(Field(position, k, "url")), Number(Field(position, k, "quantity")),
                !Request.Form.TryGetValue($"m:{position}:o:{k}:active", out var a) || a.Contains("1"),
                Request.Form.TryGetValue($"m:{position}:o:{k}:newTab", out var y) && y.Contains("1"), null, null));
        }
        return (list, Request.Form.TryGetValue($"m:{position}:title", out var b) ? b.ToString() : null);
    }

    /// <summary>Checks the rules; errors are written to the rows and to the general card error (nothing is saved).</summary>
    async Task<(List<MenuItemRow> Items, string? Error)> AuditAsync(MenuPosition position, List<MenuItemRow> items)
    {
        var categories = (await Db.Categories.AsNoTracking().Select(x => x.Id).ToListAsync()).ToHashSet();
        var pages = await Db.Pages.AsNoTracking().Where(x => x.Type != PageType.Shared).Select(x => x.Id).ToListAsync();
        var products = (await Db.Products.AsNoTracking().Select(x => x.Id).ToListAsync()).ToHashSet();
        var result = new List<MenuItemRow>(items.Count);
        var faulty = 0;
        MenuItemRow? lastParent = null;

        foreach (var o in items)
        {
            string? error = null;
            var label = o.Label;
            if (o.Level is not (1 or 2)) error = "A menu can have at most two levels (a top item and the items under it).";
            else if (o.Level == 2 && lastParent is null) error = "The first item cannot be a sub-item; there must be a top item before it.";
            else if (o.Level == 2 && lastParent!.TargetType == MenuTargetType.CategoriesAutomatic) error = "Items cannot be placed under an \"Automatic from categories\" item.";
            else if (o.TargetType == MenuTargetType.CategoriesAutomatic && o.Level != 1) error = "\"Automatic from categories\" can only be used at the top level.";
            else if (o.TargetType == MenuTargetType.Group && o.Level != 1) error = "A group title can only be used at the top level.";
            else if (o.TargetType == MenuTargetType.Group && position is not (MenuPosition.Parent or MenuPosition.Mobile)) error = "A group title can only be used in the main menu and the mobile menu.";
            else if (label.Length == 0 && o.TargetType != MenuTargetType.CategoriesAutomatic) error = "The label cannot be empty.";
            else if (label.Length > CommerceDb.ShortText) error = $"The label can have at most {CommerceDb.ShortText} characters.";
            else
            {
                switch (o.TargetType)
                {
                    case MenuTargetType.Category when o.Category is not { } k || !categories.Contains(k): error = "Choose a category."; break;
                    case MenuTargetType.SitePage when o.SitePage is not { } s || !pages.Contains(s): error = "Choose a page."; break;
                    case MenuTargetType.Product when o.Product is not { } u || !products.Contains(u): error = "Choose a product."; break;
                    case MenuTargetType.LegalText when o.Legal is not { } h || !Enum.IsDefined((LegalTextType)h): error = "Choose a legal text."; break;
                    case MenuTargetType.Url when o.Url is null || !SettingSchema.AddressValid(o.Url) || o.Url.Length > CommerceDb.PathLength:
                        error = "The address must be a path inside the site (/products) or a full address starting with https://."; break;
                    case MenuTargetType.CategoriesAutomatic when o.Quantity is { } n && (n < 1 || n > 30): error = "The category count must be between 1 and 30 (all when empty)."; break;
                    case MenuTargetType.CategoriesAutomatic when o.Quantity is null && Request.Form.TryGetValue($"m:{position}:o:{o.Code}:quantity", out var raw) && !string.IsNullOrWhiteSpace(raw):
                        error = "The category count must be a number (all when empty)."; break;
                }
            }
            if (error is not null) faulty++;
            if (o.Level == 1) lastParent = o;
            result.Add(o with { Label = label.Length == 0 && o.TargetType == MenuTargetType.CategoriesAutomatic ? "Categories (automatic)" : label, Error = error });
        }

        string? general = null;
        if (result.Count > MaxItems) general = $"A menu can have at most {MaxItems} items.";
        else if (faulty > 0) general = faulty == 1 ? "Not saved: fix 1 item." : $"Not saved: fix {faulty} items.";
        return (result, general);
    }

    // --- Upload ------------------------------------------------------------------------------------------------------------

    async Task UploadAsync()
    {
        var categories = await Db.Categories.AsNoTracking().OrderBy(x => x.Order).ThenBy(x => x.Name).Select(x => new CategoryOption(x.Id, x.Name, x.Active)).ToListAsync();
        // Blog posts are not in the picker (they would repeat in every item list); link to a single post with the Address target (/blog/...).
        var pages = await Db.Pages.AsNoTracking().Where(x => x.Type != PageType.Shared && x.Type != PageType.Blog).OrderBy(x => x.Title)
            .Select(x => new { x.Id, x.Title, x.Type, x.Slug, x.Key, x.Active, Published = x.PublishedVersionId != null }).ToListAsync();
        Context = new MenuContext(categories, pages.Select(x =>
        {
            var address = StorefrontContent.PageAddress(new StorefrontPage(x.Id, x.Key, x.Type, x.Slug, x.Title, null, null, null, []));
            return (x.Id, $"{x.Title} ({address})" + (!x.Active ? " (inactive)" : !x.Published ? " (not published)" : ""));
        }).ToList());

        var menus = await Db.Menus.AsNoTracking().Include(x => x.Items).ToListAsync();
        var productIds = menus.SelectMany(m => m.Items).Where(o => o.TargetType == MenuTargetType.Product && o.TargetId is not null).Select(o => o.TargetId!.Value)
            .Concat(sentItems?.Where(o => o.Product is not null).Select(o => o.Product!.Value) ?? []).Distinct().ToList();
        var productNames = productIds.Count == 0 ? [] : await Db.Products.AsNoTracking().Where(x => productIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, x => x.Name);

        var cards = new List<MenuCard>();
        foreach (var (position, name, description, titleVar) in Locations)
        {
            var menu = menus.FirstOrDefault(m => m.Position == position);
            var sent = sentPosition == position;
            var version = sent && Version is { } s ? s : menu is null ? 0 : VersionValue(menu);
            IReadOnlyList<MenuItemRow> rows = sent && sentItems is not null
                ? GroupWarnings(sentItems.Select(o => Warn(o with { ProductName = o.Product is { } u ? productNames.GetValueOrDefault(u) : null })).ToList())
                : menu is null ? [] : GroupWarnings(Flatten(menu, productNames));
            cards.Add(new MenuCard(position, name, description, titleVar, sent ? sentTitle : menu?.Title, version, rows, sent ? cardError : null));
        }
        Cards = cards;
    }

    /// <summary>Flattens the menu items into form order: each top item followed by its sub-items.</summary>
    IReadOnlyList<MenuItemRow> Flatten(Menu menu, Dictionary<int, string> productNames)
    {
        var list = new List<MenuItemRow>();
        foreach (var parent in menu.Items.Where(o => o.ParentId is null).OrderBy(o => o.Order).ThenBy(o => o.Id))
        {
            list.Add(Row(parent, 1, productNames));
            foreach (var alt in menu.Items.Where(o => o.ParentId == parent.Id).OrderBy(o => o.Order).ThenBy(o => o.Id))
                list.Add(Row(alt, 2, productNames));
        }
        return list;
    }

    MenuItemRow Row(MenuItem o, int level, Dictionary<int, string> productNames) => Warn(new MenuItemRow("i" + o.Id.ToString(CultureInfo.InvariantCulture), o.Id, level, o.Label, o.TargetType,
        o.TargetType == MenuTargetType.Category ? o.TargetId : null, o.TargetType == MenuTargetType.SitePage ? o.TargetId : null,
        o.TargetType == MenuTargetType.Product ? o.TargetId : null, o.TargetType == MenuTargetType.Product && o.TargetId is { } u ? productNames.GetValueOrDefault(u) : null,
        o.TargetType == MenuTargetType.LegalText ? o.TargetId : null, o.Url, o.Quantity, o.Active, o.NewTab, null, null));

    /// <summary>
    /// When a group header has no visible sub-item on the storefront (all inactive or their targets are not on the storefront), the
    /// group is hidden too; a warning saying so is written on its row.
    /// </summary>
    static IReadOnlyList<MenuItemRow> GroupWarnings(IReadOnlyList<MenuItemRow> rows)
    {
        var result = rows.ToList();
        for (var i = 0; i < result.Count; i++)
        {
            if (result[i] is not { TargetType: MenuTargetType.Group, Level: 1, Warning: null, Error: null }) continue;
            var visible = result.Skip(i + 1).TakeWhile(x => x.Level == 2).Any(x => x is { Active: true, Warning: null });
            if (!visible) result[i] = result[i] with { Warning = "This group has no sub-item visible on the storefront, so the group is not shown." };
        }
        return result;
    }

    /// <summary>Adds a warning to an item whose target is inactive or missing from the storefront (it is hidden there).</summary>
    MenuItemRow Warn(MenuItemRow o)
    {
        if (!o.Active) return o with { Warning = "The item is not active, so it is not shown on the storefront." };
        if (o.TargetType == MenuTargetType.Blog)
            return content.TargetAddress(MenuTargetType.Blog, null, null) is null
                ? o with { Warning = "There is no visible blog post, so this item is not shown on the storefront. It appears automatically when the first post is published." }
                : o;
        var target = o.TargetType switch
        {
            MenuTargetType.Category => o.Category,
            MenuTargetType.SitePage => o.SitePage,
            MenuTargetType.Product => o.Product,
            MenuTargetType.LegalText => o.Legal,
            _ => null,
        };
        if (o.TargetType is MenuTargetType.Url or MenuTargetType.CategoriesAutomatic or MenuTargetType.Group || target is null) return o;
        return content.TargetAddress(o.TargetType, target, o.Url) is null
            ? o with { Warning = o.TargetType switch
            {
                MenuTargetType.Category => "The target category is inactive or has no products on the storefront, so this item is not shown.",
                MenuTargetType.SitePage => "The target page is inactive or not published, so this item is not shown on the storefront.",
                MenuTargetType.Product => "The target product is not on the storefront (inactive or temporary), so this item is not shown.",
                _ => "This legal text has no effective version, so this item is not shown on the storefront.",
            } }
            : o;
    }
}
