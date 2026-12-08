using System.Globalization;
using System.Text.RegularExpressions;
using CommerceBackend.Web.Infrastructure.Panel;
using CommerceBackend.Web.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CommerceBackend.Web.Pages.Admin;

/// <summary>
/// Swatch page: swatch groups (Fabric A, Leather...) and their colors. A color has a name, swatch code, hex or sample
/// image (from the media library), order and active flag; the number of products using each color is shown. Groups and colors
/// are never deleted, only deactivated: an inactive color (or a color in an inactive group) cannot be chosen on the storefront,
/// products keep their color settings, and they return when it is activated again. Linking to a product is done on the
/// product's Color options tab (bulk linking: Bulk operation).
/// </summary>
[Guide("swatch")]
public sealed partial class SwatchModel(CommerceDb db) : PanelPageModel(db)
{
    /// <summary>Group being edited (from the query string on GET and POST).</summary>
    [BindProperty(SupportsGet = true, Name = "group")] public int? GroupId { get; set; }
    /// <summary>Color being edited.</summary>
    [BindProperty(SupportsGet = true, Name = "color")] public int? ColorId { get; set; }
    /// <summary>Search text of the sample picker.</summary>
    [BindProperty(SupportsGet = true, Name = "media")] public string? MediaSearch { get; set; }

    public sealed class NameInput
    {
        public string? Name { get; set; }
    }

    public sealed class ColorInput
    {
        public string? Name { get; set; }
        public string? SwatchCode { get; set; }
        public string? Code { get; set; }
    }

    [BindProperty] public NameInput NewGroup { get; set; } = new();
    [BindProperty] public NameInput GroupForm { get; set; } = new();
    [BindProperty] public ColorInput NewColor { get; set; } = new();
    [BindProperty] public ColorInput ColorForm { get; set; } = new();
    /// <summary>New order of the groups (ids).</summary>
    [BindProperty] public List<int> GroupOrder { get; set; } = [];
    /// <summary>New order of the colors of the edited group (ids).</summary>
    [BindProperty] public List<int> ColorOrder { get; set; } = [];
    /// <summary>Sample selection (empty removes the sample image).</summary>
    [BindProperty] public int? MediaId { get; set; }

    public sealed record ColorRow(int Id, int GroupId, string Name, string? SwatchCode, string? Code, string? ImagePath, int? MediaId,
        int Order, bool Active, int ProductCount, long Version);

    public sealed record GroupRow(int Id, string Name, int Order, bool Active, int ProductCount, IReadOnlyList<ColorRow> Colors, long Version);

    public IReadOnlyList<GroupRow> Groups { get; private set; } = [];
    /// <summary>Version of the group order form (latest update time of any group).</summary>
    public long GroupOrderVersion { get; private set; }
    public GroupRow? SelectedGroup { get; private set; }
    public ColorRow? SelectedColor { get; private set; }
    public string? SelectedColorGroup { get; private set; }
    public MediaPicker? SamplePicker { get; private set; }
    /// <summary>On an error screen, the "add color" form is filled in only for the group that caused the error.</summary>
    public int? NewColorGroup { get; private set; }

    /// <summary>Which form was submitted: on an error screen only that form keeps its input and version.</summary>
    string? sent;

    public async Task<IActionResult> OnGetAsync()
    {
        await UploadAsync();
        return Page();
    }

    async Task UploadAsync()
    {
        var colorUsage = await Db.ColorOptions.AsNoTracking().GroupBy(x => x.ColorId)
            .Select(g => new { g.Key, Quantity = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.Quantity);
        var groupUsage = await Db.ColorOptions.AsNoTracking().Select(x => new { x.ColorGroupId, x.ProductId }).Distinct()
            .GroupBy(x => x.ColorGroupId).Select(g => new { g.Key, Quantity = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.Quantity);
        var colors = await Db.Colors.AsNoTracking().ToListAsync();
        var groups = await Db.ColorGroups.AsNoTracking().ToListAsync();

        Groups = CategoryTree.Sort(groups, x => x.Order, x => x.Name, x => x.Id)
            .Select(g => new GroupRow(g.Id, g.Name, g.Order, g.Active, groupUsage.GetValueOrDefault(g.Id),
                CategoryTree.Sort(colors.Where(r => r.ColorGroupId == g.Id), r => r.Order, r => r.Name, r => r.Id)
                    .Select(r => new ColorRow(r.Id, r.ColorGroupId, r.Name, r.SwatchCode, r.Code, r.ImagePath, r.MediaId, r.Order, r.Active,
                        colorUsage.GetValueOrDefault(r.Id), VersionValue(r)))
                    .ToList(),
                VersionValue(g)))
            .ToList();
        GroupOrderVersion = groups.Count == 0 ? 0 : groups.Max(x => x.UpdateDate).Ticks;

        SelectedGroup = GroupId is { } gid ? Groups.SingleOrDefault(x => x.Id == gid) : null;
        if (SelectedGroup is not null && sent != "group") GroupForm = new NameInput { Name = SelectedGroup.Name };

        SelectedColor = ColorId is { } rid ? Groups.SelectMany(x => x.Colors).SingleOrDefault(x => x.Id == rid) : null;
        if (SelectedColor is { } r0)
        {
            SelectedColorGroup = Groups.Single(x => x.Id == r0.GroupId).Name;
            if (sent != "color") ColorForm = new ColorInput { Name = r0.Name, SwatchCode = r0.SwatchCode, Code = r0.Code };
            var rota = new Dictionary<string, string> { ["color"] = r0.Id.ToString(CultureInfo.InvariantCulture) };
            SamplePicker = new MediaPicker("Medyadan sample image select", "Sample", rota, r0.Version, "media", MediaSearch, rota,
                await MediaPicker.SearchAsync(Db, MediaSearch));
        }
    }

    /// <summary>Hidden "Version" field of a form: the failing form keeps the submitted version, the others carry the current one.</summary>
    public long FormVersion(string form, long present) => sent == form && Version is { } s ? s : present;

    async Task<IActionResult> AgainShowAsync()
    {
        await UploadAsync();
        return Page();
    }

    IActionResult After(int? group = null, int? color = null) => RedirectToPage(new { group = group ?? GroupId, color = color ?? ColorId });

    // ---------------- Groups ----------------

    public Task<IActionResult> OnPostGroupAddAsync()
    {
        sent = "new-group";
        var newId = 0;
        return OperationAsync(async () =>
            {
                var name = await GroupNameAsync(NewGroup.Name, itself: null);
                if (name is null) return null;
                var order = (await Db.ColorGroups.Select(x => (int?)x.Order).MaxAsync() ?? 0) + 1;
                var g = new ColorGroup { Name = name, Order = order, Active = true };
                Db.ColorGroups.Add(g);
                await Db.SaveChangesAsync();
                newId = g.Id;
                return $"Group \"{name}\" was added. Add its colors below.";
            },
            AgainShowAsync,
            after: () => RedirectToPage(new { group = newId }));
    }

    public Task<IActionResult> OnPostGroupSaveAsync()
    {
        sent = "group";
        return OperationAsync(async () =>
            {
                var g = await Db.ColorGroups.Include(x => x.Colors).SingleOrDefaultAsync(x => x.Id == GroupId);
                if (g is null)
                {
                    Error = "Swatch group not found.";
                    return null;
                }
                VersionAudit(g);
                var name = await GroupNameAsync(GroupForm.Name, itself: g.Id);
                if (name is null) return null;
                g.Name = name;

                // Color order: the list in the form must contain all colors of the group.
                if (ColorOrder.Count > 0)
                {
                    var ids = g.Colors.Select(x => x.Id).ToHashSet();
                    if (ColorOrder.Count != ids.Count || ColorOrder.Distinct().Count() != ColorOrder.Count || !ColorOrder.All(ids.Contains))
                    {
                        Error = "The colors of the group changed after you opened the page. Reload the page and try again.";
                        return null;
                    }
                    var present = CategoryTree.Sort(g.Colors, x => x.Order, x => x.Name, x => x.Id).Select(x => x.Id).ToList();
                    if (!present.SequenceEqual(ColorOrder))
                    {
                        var map = g.Colors.ToDictionary(x => x.Id);
                        for (var i = 0; i < ColorOrder.Count; i++) map[ColorOrder[i]].Order = i + 1;
                    }
                }
                await Db.SaveChangesAsync();
                return "Swatch group saved.";
            },
            AgainShowAsync,
            after: () => After());
    }

    public Task<IActionResult> OnPostGroupOrderAsync() => OperationAsync(async () =>
        {
            var groups = await Db.ColorGroups.ToListAsync();
            if (groups.Count > 0 && groups.MaxBy(x => x.UpdateDate) is { } last && last.UpdateDate.Ticks != Version)
                VersionAudit(last);
            var ids = groups.Select(x => x.Id).ToHashSet();
            if (GroupOrder.Count != ids.Count || GroupOrder.Distinct().Count() != GroupOrder.Count || !GroupOrder.All(ids.Contains))
            {
                Error = "The swatch groups changed after you opened the page. Reload the page and try again.";
                return null;
            }
            var present = CategoryTree.Sort(groups, x => x.Order, x => x.Name, x => x.Id).Select(x => x.Id).ToList();
            if (present.SequenceEqual(GroupOrder)) return "The order did not change.";
            var map = groups.ToDictionary(x => x.Id);
            for (var i = 0; i < GroupOrder.Count; i++) map[GroupOrder[i]].Order = i + 1;
            await Db.SaveChangesAsync();
            return "Group order saved.";
        },
        AgainShowAsync,
        after: () => After());

    public Task<IActionResult> OnPostGroupInactiveAsync() => GroupStatusAsync(active: false);

    public Task<IActionResult> OnPostGroupActiveAsync() => GroupStatusAsync(active: true);

    Task<IActionResult> GroupStatusAsync(bool active) => OperationAsync(async () =>
        {
            var g = await Db.ColorGroups.SingleOrDefaultAsync(x => x.Id == GroupId);
            if (g is null)
            {
                Error = "Swatch group not found.";
                return null;
            }
            VersionAudit(g);
            if (g.Active == active)
            {
                Error = active ? "The group is already active." : "The group is already inactive.";
                return null;
            }
            var product = await Db.ColorOptions.Where(x => x.ColorGroupId == g.Id).Select(x => x.ProductId).Distinct().CountAsync();
            if (!active && product > 0 && !ConfirmationGiven())
            {
                Error = $"This group is used by {product} products. Confirm deactivation in the confirmation dialog.";
                return null;
            }
            g.Active = active;
            await Db.SaveChangesAsync();
            return active
                ? $"\"{g.Name}\" is active again; its active colors can be chosen on the storefront."
                : $"\"{g.Name}\" was deactivated; its colors cannot be chosen on the storefront. The color settings of {product} products were kept and return when the group is activated.";
        },
        AgainShowAsync,
        after: () => After());

    // ---------------- Colors ----------------

    public Task<IActionResult> OnPostColorAddAsync()
    {
        sent = "new-color";
        NewColorGroup = GroupId;
        var newId = 0;
        return OperationAsync(async () =>
            {
                var g = await Db.ColorGroups.SingleOrDefaultAsync(x => x.Id == GroupId);
                if (g is null)
                {
                    Error = "Swatch group not found.";
                    return null;
                }
                var r = new Color { Name = "", ColorGroupId = g.Id };
                if (!await ColorApplyAsync(r, NewColor)) return null;
                r.Order = (await Db.Colors.Where(x => x.ColorGroupId == g.Id).Select(x => (int?)x.Order).MaxAsync() ?? 0) + 1;
                r.Active = true;
                Db.Colors.Add(r);
                await Db.SaveChangesAsync();
                newId = r.Id;
                return $"Color \"{r.Name}\" was added to group \"{g.Name}\". Link it to a product from the product's Color options tab.";
            },
            AgainShowAsync,
            after: () => RedirectToPage(new { group = GroupId }));
    }

    public Task<IActionResult> OnPostColorSaveAsync()
    {
        sent = "color";
        return OperationAsync(async () =>
            {
                var r = await Db.Colors.SingleOrDefaultAsync(x => x.Id == ColorId);
                if (r is null)
                {
                    Error = "Color not found.";
                    return null;
                }
                VersionAudit(r);
                if (!await ColorApplyAsync(r, ColorForm)) return null;
                await Db.SaveChangesAsync();
                return "Color saved.";
            },
            AgainShowAsync,
            after: () => After());
    }

    public Task<IActionResult> OnPostColorInactiveAsync() => ColorStatusAsync(active: false);

    public Task<IActionResult> OnPostColorActiveAsync() => ColorStatusAsync(active: true);

    Task<IActionResult> ColorStatusAsync(bool active) => OperationAsync(async () =>
        {
            var r = await Db.Colors.Include(x => x.ColorGroup).SingleOrDefaultAsync(x => x.Id == ColorId);
            if (r is null)
            {
                Error = "Color not found.";
                return null;
            }
            VersionAudit(r);
            if (r.Active == active)
            {
                Error = active ? "The color is already active." : "The color is already inactive.";
                return null;
            }
            var product = await Db.ColorOptions.CountAsync(x => x.ColorId == r.Id);
            if (!active && product > 0 && !ConfirmationGiven())
            {
                Error = $"This color is used by {product} products. Confirm deactivation in the confirmation dialog.";
                return null;
            }
            r.Active = active;
            await Db.SaveChangesAsync();
            if (active)
                return r.ColorGroup.Active
                    ? $"\"{r.Name}\" is active again; {product} products can offer it on the storefront."
                    : $"\"{r.Name}\" was activated; its group (\"{r.ColorGroup.Name}\") is inactive, so it becomes visible on the storefront when the group is activated.";
            return product > 0
                ? $"\"{r.Name}\" was deactivated: {product} products can no longer offer it on the storefront. Product color settings were kept and return when the color is activated."
                : $"\"{r.Name}\" was deactivated.";
        },
        AgainShowAsync,
        after: () => After());

    public Task<IActionResult> OnPostSampleAsync() => OperationAsync(async () =>
        {
            var r = await Db.Colors.SingleOrDefaultAsync(x => x.Id == ColorId);
            if (r is null)
            {
                Error = "Color not found.";
                return null;
            }
            VersionAudit(r);
            if (MediaId is { } mid)
            {
                var m = await Db.MediaFiles.AsNoTracking().Where(x => x.Id == mid && !x.Unused).Select(x => new { x.Id, x.Hash })
                    .SingleOrDefaultAsync();
                if (m is null)
                {
                    Error = "The selected image is not in the media library (it may have been moved to the trash).";
                    return null;
                }
                r.MediaId = m.Id;
                r.ImagePath = MediaPicker.SmallPath(m.Hash);
            }
            else
            {
                r.MediaId = null;
                r.ImagePath = null;
            }
            await Db.SaveChangesAsync();
            return MediaId is null
                ? "Sample image removed" + (r.Code is null ? "; the storefront shows an empty dot, enter a hex code." : "; the storefront shows the hex color.")
                : "Sample image saved; the storefront shows this image in the color dot.";
        },
        AgainShowAsync,
        after: () => After());

    // ---------------- Rules ----------------

    async Task<string?> GroupNameAsync(string? entered, int? itself)
    {
        var name = entered?.Trim();
        if (string.IsNullOrEmpty(name))
        {
            Error = "The group name cannot be empty.";
            return null;
        }
        if (name.Length > CommerceDb.DefaultLength)
        {
            Error = $"The group name can be at most {CommerceDb.DefaultLength} characters.";
            return null;
        }
        var names = await Db.ColorGroups.Where(x => x.Id != itself).Select(x => x.Name).ToListAsync();
        var tr = CultureInfo.GetCultureInfo("tr-TR");
        if (names.Any(x => string.Compare(x.Trim(), name, tr, CompareOptions.IgnoreCase) == 0))
        {
            Error = $"A swatch group named \"{name}\" already exists.";
            return null;
        }
        return name;
    }

    /// <summary>Validates the color form: name required; swatch code unique within the group; hex normalized to #RRGGBB.</summary>
    async Task<bool> ColorApplyAsync(Color r, ColorInput f)
    {
        var name = f.Name?.Trim();
        if (string.IsNullOrEmpty(name))
        {
            Error = "The color name cannot be empty.";
            return false;
        }
        if (name.Length > CommerceDb.DefaultLength)
        {
            Error = $"The color name can be at most {CommerceDb.DefaultLength} characters.";
            return false;
        }
        var code = string.IsNullOrWhiteSpace(f.SwatchCode) ? null : f.SwatchCode.Trim();
        if (code is { Length: > CommerceDb.CodeLength })
        {
            Error = $"The swatch code can be at most {CommerceDb.CodeLength} characters.";
            return false;
        }
        if (code is not null)
        {
            var codes = await Db.Colors.Where(x => x.ColorGroupId == r.ColorGroupId && x.Id != r.Id && x.SwatchCode != null)
                .Select(x => x.SwatchCode!).ToListAsync();
            if (codes.Any(x => string.Equals(x, code, StringComparison.OrdinalIgnoreCase)))
            {
                Error = $"The swatch code \"{code}\" is used by another color in this group.";
                return false;
            }
        }
        string? hex = null;
        if (!string.IsNullOrWhiteSpace(f.Code))
        {
            hex = Hex(f.Code);
            if (hex is null)
            {
                Error = "The color code must be in #RRGGBB form (for example #8B5A2B); it can be left empty.";
                return false;
            }
        }
        r.Name = name;
        r.SwatchCode = code;
        r.Code = hex;
        return true;
    }

    /// <summary>"8b5a2b", "#8B5A2B", "#abc" become "#8B5A2B" / "#AABBCC"; null if invalid.</summary>
    public static string? Hex(string? entered)
    {
        var m = HexPattern().Match(entered?.Trim() ?? "");
        if (!m.Success) return null;
        var h = m.Groups[1].Value.ToUpperInvariant();
        if (h.Length == 3) h = string.Concat(h.Select(c => new string(c, 2)));
        return "#" + h;
    }

    [GeneratedRegex("^#?([0-9A-Fa-f]{6}|[0-9A-Fa-f]{3})$", RegexOptions.CultureInvariant)]
    private static partial Regex HexPattern();

    /// <summary>Style of the color dot in the panel (same rule as the storefront): the sample image, else the hex, else an empty dot.</summary>
    public static string? Style(string? imagePath, string? code) => Models.ColorView.Style(imagePath, code);
}
