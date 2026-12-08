using CommerceBackend.Web.Infrastructure.Panel;
using CommerceBackend.Web.Models;
using CommerceBackend.Web.Shared;
using CommerceBackend.Web.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CommerceBackend.Web.Pages.Admin.Products;

/// <summary>
/// Product edit, Color options tab. A swatch group is linked to the product (its active colors become options),
/// colors can be added or removed one by one, each group has a "required" flag and one "default" color, and each color has a
/// price difference (VAT included, positive or negative). An inactive color cannot be linked as a new option or be the default;
/// if it was linked earlier the row stays but cannot be selected on the storefront. Saving carries the product version
/// (detects concurrent saves from two tabs). Choosing a swatch color is not a withdrawal exception (Product.WithdrawalException is untouched).
/// </summary>
[Guide("product-colors")]
public sealed class ColorsModel(CommerceDb db) : ProductTabModel(db)
{
    public override ProductTab Tab => ProductTab.Colors;

    public sealed class ColorInput
    {
        public int ColorId { get; set; }
        public bool Included { get; set; }
        public string? PriceDifference { get; set; }
    }

    public sealed class GroupInput
    {
        public int GroupId { get; set; }
        public bool Required { get; set; }
        /// <summary>Id of the default color (empty means no default).</summary>
        public int? Default { get; set; }
        public List<ColorInput> Colors { get; set; } = [];
    }

    /// <summary>Form for the linked groups (one "Save" for the whole tab).</summary>
    [BindProperty] public List<GroupInput> Groups { get; set; } = [];

    /// <summary>Group to link or unlink.</summary>
    [BindProperty] public int? GroupId { get; set; }

    public sealed record ColorRow(int ColorId, string Name, string? SwatchCode, string? Style, bool Active, bool Included, bool Default, string PriceDifference,
        bool WasLinked);

    public sealed record GroupCard(int GroupId, string Name, bool Active, bool Required, IReadOnlyList<ColorRow> Colors);

    public sealed record GroupOption(int Id, string Name, int ActiveColor);

    public IReadOnlyList<GroupCard> LinkedGroups { get; private set; } = [];
    public IReadOnlyList<GroupOption> Connectable { get; private set; } = [];
    /// <summary>Lowest active variant price (the floor for a negative price difference); empty if there are no variants.</summary>
    public decimal? LowestPrice { get; private set; }

    bool saveSent;

    public async Task<IActionResult> OnGetAsync()
    {
        if (!await ProductTitleUploadAsync()) return NotFound();
        await UploadAsync();
        Version = Title!.UpdateDate.Ticks; // product version (ProductTitle reads it from the same row)
        return Page();
    }

    async Task UploadAsync()
    {
        var options = await Db.ColorOptions.AsNoTracking().Where(x => x.ProductId == Id).ToListAsync();
        var groupIds = options.Select(x => x.ColorGroupId).Distinct().ToList();
        var groups = await Db.ColorGroups.AsNoTracking().Include(x => x.Colors).ToListAsync();
        var posted = saveSent ? Groups.ToDictionary(x => x.GroupId) : [];

        LinkedGroups = CategoryTree.Sort(groups.Where(g => groupIds.Contains(g.Id)), g => g.Order, g => g.Name, g => g.Id)
            .Select(g =>
            {
                var linked = options.Where(x => x.ColorGroupId == g.Id).ToDictionary(x => x.ColorId);
                var p = posted.GetValueOrDefault(g.Id);
                var sent = p?.Colors.ToDictionary(x => x.ColorId) ?? [];
                var colors = CategoryTree.Sort(g.Colors, r => r.Order, r => r.Name, r => r.Id)
                    // An inactive color is listed only if it is already linked to the product (the linked row is kept; it cannot be linked anew).
                    .Where(r => r.Active || linked.ContainsKey(r.Id))
                    .Select(r =>
                    {
                        var s = linked.GetValueOrDefault(r.Id);
                        var gr = sent.GetValueOrDefault(r.Id);
                        return new ColorRow(r.Id, r.Name, r.SwatchCode, ColorView.Style(r.ImagePath, r.Code), r.Active,
                            Included: gr?.Included ?? s is not null,
                            Default: p is not null ? p.Default == r.Id : s?.Default == true,
                            PriceDifference: gr?.PriceDifference ?? (s is null || s.PriceDifference == 0 ? "" : AmountReader.Write(s.PriceDifference)),
                            WasLinked: s is not null);
                    })
                    .ToList();
                return new GroupCard(g.Id, g.Name, g.Active, p?.Required ?? linked.Values.Any(x => x.Required), colors);
            })
            .ToList();

        Connectable = CategoryTree.Sort(groups.Where(g => g.Active && !groupIds.Contains(g.Id)), g => g.Order, g => g.Name, g => g.Id)
            .Select(g => new GroupOption(g.Id, g.Name, g.Colors.Count(r => r.Active)))
            .ToList();

        LowestPrice = await Db.Variants.AsNoTracking().Where(v => v.ProductId == Id && v.Active).Select(v => (decimal?)v.GrossPrice).MinAsync();
    }

    async Task<IActionResult> AgainShowAsync()
    {
        if (!await ProductTitleUploadAsync()) return NotFound();
        await UploadAsync();
        return Page();
    }

    // ---------------- Link / unlink group ----------------

    public async Task<IActionResult> OnPostBindAsync()
    {
        if (!await ProductTitleUploadAsync()) return NotFound();
        return await OperationAsync(async () =>
            {
                var u = await Db.Products.Include(x => x.ColorOptions).SingleAsync(x => x.Id == Id);
                VersionAudit(u);
                var g = GroupId is { } gid ? await Db.ColorGroups.Include(x => x.Colors).SingleOrDefaultAsync(x => x.Id == gid) : null;
                if (g is null)
                {
                    Error = "Choose the swatch group to link.";
                    return null;
                }
                if (!g.Active)
                {
                    Error = $"Group \"{g.Name}\" is inactive; an inactive group cannot be linked to a product.";
                    return null;
                }
                if (u.ColorOptions.Any(x => x.ColorGroupId == g.Id))
                {
                    Error = $"Group \"{g.Name}\" is already linked to this product.";
                    return null;
                }
                var actives = g.Colors.Where(r => r.Active).ToList();
                if (actives.Count == 0)
                {
                    Error = $"Group \"{g.Name}\" has no active colors; add colors on the Swatch screen first.";
                    return null;
                }
                foreach (var r in actives)
                    u.ColorOptions.Add(new ProductColorOption { ColorGroupId = g.Id, ColorId = r.Id });
                await Db.SaveChangesAsync();
                return $"{actives.Count} active colors of group \"{g.Name}\" were added to the product as options. Set the default, the required flag and the price differences below.";
            },
            AgainShowAsync);
    }

    public async Task<IActionResult> OnPostRemoveAsync()
    {
        if (!await ProductTitleUploadAsync()) return NotFound();
        return await OperationAsync(async () =>
            {
                var u = await Db.Products.Include(x => x.ColorOptions).SingleAsync(x => x.Id == Id);
                VersionAudit(u);
                var rows = u.ColorOptions.Where(x => x.ColorGroupId == GroupId).ToList();
                if (rows.Count == 0)
                {
                    Error = "This group is not linked to the product.";
                    return null;
                }
                foreach (var s in rows)
                {
                    u.ColorOptions.Remove(s);
                    Db.ColorOptions.Remove(s);
                }
                await Db.SaveChangesAsync();
                return $"{rows.Count} color options of the group were removed from the product.";
            },
            AgainShowAsync);
    }

    // ---------------- Save ----------------

    public async Task<IActionResult> OnPostAsync()
    {
        if (!await ProductTitleUploadAsync()) return NotFound();
        saveSent = true;
        return await OperationAsync(SaveAsync, AgainShowAsync);
    }

    async Task<string?> SaveAsync()
    {
        var u = await Db.Products.Include(x => x.ColorOptions).Include(x => x.Variants).SingleAsync(x => x.Id == Id);
        VersionAudit(u);

        var linkedGroups = u.ColorOptions.Select(x => x.ColorGroupId).ToHashSet();
        if (!linkedGroups.SetEquals(Groups.Select(x => x.GroupId)) || Groups.Select(x => x.GroupId).Distinct().Count() != Groups.Count)
        {
            Error = "The product's color groups changed after you opened this page; reload the page and try again.";
            return null;
        }
        var lowest = u.Variants.Where(v => v.Active).Select(v => (decimal?)v.GrossPrice).Min();
        var colors = await Db.Colors.Include(r => r.ColorGroup).Where(r => linkedGroups.Contains(r.ColorGroupId)).ToDictionaryAsync(r => r.Id);

        foreach (var g in Groups)
        {
            var groupName = colors.Values.FirstOrDefault(r => r.ColorGroupId == g.GroupId)?.ColorGroup.Name ?? "Group";
            // Every linked color must be in the form (otherwise the default and required flag would be written partially).
            var sent = g.Colors.Select(x => x.ColorId).ToHashSet();
            if (u.ColorOptions.Any(x => x.ColorGroupId == g.GroupId && !sent.Contains(x.ColorId)) || sent.Count != g.Colors.Count)
            {
                Error = "The product's color options changed after you opened this page; reload the page and try again.";
                return null;
            }
            var included = new List<(Color Color, decimal Difference)>();
            foreach (var rg in g.Colors)
            {
                if (!colors.TryGetValue(rg.ColorId, out var r) || r.ColorGroupId != g.GroupId)
                {
                    Error = "The form contains a color that does not belong to this group; reload the page and try again.";
                    return null;
                }
                var existing = u.ColorOptions.FirstOrDefault(x => x.ColorId == r.Id);
                if (!rg.Included)
                {
                    if (existing is not null)
                    {
                        u.ColorOptions.Remove(existing);
                        Db.ColorOptions.Remove(existing);
                    }
                    continue;
                }
                if (existing is null && (!r.Active || !r.ColorGroup.Active))
                {
                    Error = $"Color \"{r.Name}\" is inactive; an inactive color cannot be linked to a product as an option.";
                    return null;
                }
                if (!AmountReader.Read(rg.PriceDifference, out var difference, out var error))
                {
                    Error = $"{r.Name}: {error}";
                    return null;
                }
                if (lowest is { } ed && ed + difference < 0)
                {
                    Error = $"{r.Name}: the price difference ({MoneyMath.Show(difference)}) would push the product's lowest price ({MoneyMath.Show(ed)}) below zero.";
                    return null;
                }
                included.Add((r, difference));
            }

            if (included.Count == 0)
            {
                Error = $"Group \"{groupName}\" needs at least one selected color. To remove the group from the product, use \"Remove group\".";
                return null;
            }
            if (g.Default is { } v)
            {
                var vr = included.FirstOrDefault(x => x.Color.Id == v).Color;
                if (vr is null)
                {
                    Error = $"The default color of group \"{groupName}\" must be one of the selected colors.";
                    return null;
                }
                if (!vr.Active)
                {
                    Error = $"Color \"{vr.Name}\" is inactive; an inactive color cannot be the default.";
                    return null;
                }
            }

            foreach (var (r, difference) in included)
            {
                var s = u.ColorOptions.FirstOrDefault(x => x.ColorId == r.Id);
                if (s is null)
                {
                    s = new ProductColorOption { ColorGroupId = g.GroupId, ColorId = r.Id };
                    u.ColorOptions.Add(s);
                }
                s.Required = g.Required;
                s.Default = g.Default == r.Id;
                s.PriceDifference = difference;
            }
        }
        await Db.SaveChangesAsync();
        return "Color options saved.";
    }
}
