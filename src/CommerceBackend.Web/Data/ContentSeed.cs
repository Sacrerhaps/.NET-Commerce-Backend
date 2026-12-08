using System.Text.Json.Nodes;
using CommerceBackend.Web.Infrastructure.Content;
using Microsoft.EntityFrameworkCore;

namespace CommerceBackend.Web.Data;

/// <summary>
/// First-install content: the texts, images, section order, menus and settings of the initial site are written to the database once;
/// after that they change only from the panel. There are no defaults in code at run time: in a database without
/// the seed the storefront does not show this content (/health "content" becomes Unhealthy).
/// A menu item names its category by slug ("category"); the id is specific to the installation, so it is resolved at write time, and an item whose category does not exist
/// in the database is not written, nor is a group left empty by that. Category fields in SitePage sections also take a slug (a single category
/// or a slug list): a slug in a list that is not found is skipped, and a section whose single category is not found is not written (CategorySlugsResolve).
/// Source: Data/Seed/content-seed.json (embedded in the build). Fixed pages (about, contact, delivery-and-damage,
/// showroom): their routes are in code, their content here; pages whose content is not written yet start as a draft with "published": false. Writing is "add if missing": a key that
/// already has a setting, a page or a menu position that already exists is not written again (a value changed or cleared in the panel is not overwritten);
/// an item added to the seed in a new version is added on the first run. For a setting removed from the seed (removedSettings) the reverse applies: a setting
/// still holding its old seed value in the database is emptied (the row stays; an empty value means "none" on the storefront); one changed in the panel is not touched.
/// Everything is written in a single database transaction.
/// The seed goes through the same validation as the panel (SettingSchema, SectionSchema); if it fails nothing is written.
/// Callers: startup (Database:AutomaticSetup, local and test), in production `CommerceBackend.Seed content-seed`.
/// </summary>
public static class ContentSeed
{
    const string Source = "Data/Seed/content-seed.json";

    /// <summary>Number of settings, pages and menus written, and of cleared settings (removed from the seed and still holding the old value).</summary>
    public sealed record Result(int Setting, int SitePage, int Menu, int Cleared = 0)
    {
        public bool Empty => Setting + SitePage + Menu + Cleared == 0;
    }

    sealed record SeedPage(string Key, PageType Type, string Title, string? Slug, bool Published, JsonArray Sections);

    sealed record SeedMenu(MenuPosition Position, string? Title, IReadOnlyList<SeedMenuItem> Items);

    /// <summary>
    /// A menu item in the seed. A category item names its category by slug; Children is the second level (only at the root; a group title
    /// and a parent item linked to a page can carry child items).
    /// </summary>
    public sealed record SeedMenuItem(string Label, MenuTargetType Target, string? Url, string? Category, int? Quantity, int? TargetId,
        IReadOnlyList<SeedMenuItem> Children);

    sealed record Seed(IReadOnlyDictionary<string, string> Settings, IReadOnlyDictionary<string, string> RemovedSettings,
        IReadOnlyList<SeedPage> Pages, IReadOnlyList<SeedMenu> Menus);

    /// <summary>JSON of the embedded seed file (tests and view comparisons read it too).</summary>
    public static string Text()
    {
        using var stream = typeof(ContentSeed).Assembly.GetManifestResourceStream(Source)
                         ?? throw new InvalidOperationException($"Embedded seed not found: {Source}");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    static Seed Read()
    {
        var root = JsonNode.Parse(Text())!.AsObject();
        var settings = root["settings"]!.AsObject().ToDictionary(p => p.Key, p => p.Value!.GetValue<string>(), StringComparer.Ordinal);
        var removed = (root["removedSettings"] as JsonObject)?.ToDictionary(p => p.Key, p => p.Value!.GetValue<string>(), StringComparer.Ordinal)
                         ?? new Dictionary<string, string>(StringComparer.Ordinal);
        var pages = root["pages"]!.AsArray().Select(d => d!.AsObject()).Select(s => new SeedPage(
            s["key"]!.GetValue<string>(), Enum.Parse<PageType>(s["type"]!.GetValue<string>()), s["title"]!.GetValue<string>(),
            s["slug"]?.GetValue<string>(), s["published"]?.GetValue<bool>() ?? true, s["sections"]!.AsArray())).ToList();
        var menus = root["menus"]!.AsArray().Select(d => d!.AsObject()).Select(m => new SeedMenu(
            Enum.Parse<MenuPosition>(m["position"]!.GetValue<string>()), m["title"]?.GetValue<string>(),
            m["items"]!.AsArray().Select(o => ItemRead(o!.AsObject())).ToList())).ToList();
        return new Seed(settings, removed, pages, menus);
    }

    static SeedMenuItem ItemRead(JsonObject o) => new(
        o["label"]!.GetValue<string>(), Enum.Parse<MenuTargetType>(o["target"]!.GetValue<string>()), o["url"]?.GetValue<string>(),
        o["category"]?.GetValue<string>(), o["quantity"]?.GetValue<int>(), o["targetId"]?.GetValue<int>(),
        (o["children"]?.AsArray() ?? []).Select(a => ItemRead(a!.AsObject())).ToList());

    /// <summary>Item definition of the menu in the seed (empty if none); the tool that rebuilds a menu uses the same definition.</summary>
    public static IReadOnlyList<SeedMenuItem> MenuDefinition(MenuPosition position) =>
        Read().Menus.FirstOrDefault(m => m.Position == position)?.Items ?? [];

    /// <summary>
    /// Converts seed items to menu items (the Parent of the second level is set; order starts at 1 per level): an item whose category is not in
    /// <paramref name="categories"/> (slug to id) is skipped, as is a group left empty by that.
    /// </summary>
    public static List<MenuItem> MenuItems(IReadOnlyList<SeedMenuItem> definition, IReadOnlyDictionary<string, int> categories)
    {
        var result = new List<MenuItem>();
        var order = 0;
        foreach (var t in definition)
        {
            if (MenuItemCreate(t, categories) is not { } parent) continue;
            var children = new List<MenuItem>();
            foreach (var a in t.Children)
            {
                if (MenuItemCreate(a, categories) is not { } alt) continue;
                alt.Parent = parent;
                alt.Order = children.Count + 1;
                children.Add(alt);
            }
            if (t.Target == MenuTargetType.Group && children.Count == 0) continue;
            parent.Order = ++order;
            result.Add(parent);
            result.AddRange(children);
        }
        return result;
    }

    static MenuItem? MenuItemCreate(SeedMenuItem t, IReadOnlyDictionary<string, int> categories)
    {
        var targetId = t.TargetId;
        if (t.Target == MenuTargetType.Category)
        {
            if (t.Category is null || !categories.TryGetValue(t.Category, out var id)) return null;
            targetId = id;
        }
        return new MenuItem { Label = t.Label, TargetType = t.Target, Url = t.Url, TargetId = targetId, Quantity = t.Quantity };
    }

    /// <summary>
    /// The seed's own check: every setting exists in the schema and passes validation, the sections of every page pass SectionSchema
    /// without errors, and shared section references point to shared pages in the seed. Valid if the error list is empty.
    /// </summary>
    public static IReadOnlyList<string> Audit()
    {
        var t = Read();
        var errors = new List<string>();
        foreach (var (key, value) in t.Settings)
        {
            if (SettingSchema.Find(key) is not { } definition) { errors.Add($"Setting is not in the schema: {key}"); continue; }
            if (SettingSchema.Validate(definition, value) is { Error: { } h }) errors.Add($"{key}: {h}");
        }
        foreach (var key in t.RemovedSettings.Keys)
        {
            if (SettingSchema.Find(key) is null) errors.Add($"Removed setting is not in the schema: {key}");
            if (t.Settings.ContainsKey(key)) errors.Add($"Setting is in both the seed and the removed list: {key}");
        }
        var partners = t.Pages.Where(s => s.Type == PageType.Shared).Select(s => s.Key).ToHashSet(StringComparer.Ordinal);
        // During the check, slugs are converted to placeholder ids not tied to an installation; an id written directly in the seed is still an error.
        var placeHolders = new Dictionary<string, int>(StringComparer.Ordinal);
        int? PlaceHolder(string slug) => placeHolders.TryGetValue(slug, out var id) ? id : placeHolders[slug] = 1_000_000 + placeHolders.Count;
        foreach (var s in t.Pages)
        {
            var sections = CategorySlugsResolve(s.Sections, PlaceHolder);
            var d = SectionSchema.Site.Validate(sections, s.Type, new SeedReferences(partners, placeHolders.Values.ToHashSet()));
            errors.AddRange(d.Errors.Select(h => $"{s.Key}/{h.SectionId}/{h.Field}: {h.Message}"));
        }
        foreach (var m in t.Menus.GroupBy(x => x.Position).Where(g => g.Count() > 1))
            errors.Add($"Menu position appears twice: {m.Key}");
        foreach (var m in t.Menus)
            foreach (var o in m.Items.SelectMany(x => x.Children.Prepend(x), (root, item) => (Root: root, Item: item)))
            {
                var name = $"Menu {m.Position}/{o.Item.Label}";
                var alt = !ReferenceEquals(o.Root, o.Item);
                if (o.Item.Label.Trim().Length == 0 && o.Item.Target != MenuTargetType.CategoriesAutomatic) errors.Add($"{name}: label is empty");
                if (o.Item.Target == MenuTargetType.Group && (alt || m.Position is not (MenuPosition.Parent or MenuPosition.Mobile))) errors.Add($"{name}: a group title can only be at the parent level of the parent and mobile menus");
                if (o.Item.Target == MenuTargetType.Url && (o.Item.Url is null || !SettingSchema.AddressValid(o.Item.Url))) errors.Add($"{name}: invalid address");
                if (o.Item.Target == MenuTargetType.Category && string.IsNullOrWhiteSpace(o.Item.Category)) errors.Add($"{name}: no category slug");
                if (alt && o.Item.Children.Count > 0) errors.Add($"{name}: at most two levels");
                if (alt && o.Item.Target == MenuTargetType.CategoriesAutomatic) errors.Add($"{name}: an automatic item cannot be at the second level");
            }
        return errors;
    }

    /// <summary>
    /// In a copy of the sections, converts the slugs in category fields to ids with <paramref name="resolve"/>: an item in a slug list that cannot
    /// be resolved is skipped, and a section whose single category field cannot be resolved is left out of the result. A value already written as an id stays as it is.
    /// </summary>
    internal static JsonArray CategorySlugsResolve(JsonArray sections, Func<string, int?> resolve)
    {
        var result = new JsonArray();
        foreach (var b in sections)
        {
            if (b?.DeepClone() is not JsonObject copy) continue;
            var type = SectionTypes.All.FirstOrDefault(x => x.Key == copy["type"]?.GetValue<string>());
            if (type is not null && copy["fields"] is JsonObject fields && !FieldsResolve(type, fields, resolve)) continue;
            result.Add(copy);
        }
        return result;
    }

    static bool FieldsResolve(SectionType type, JsonObject fields, Func<string, int?> resolve)
    {
        foreach (var a in type.Fields)
        {
            if (a.Tip == FieldType.Category && fields[a.Key] is JsonValue v && v.TryGetValue<string>(out var slug))
            {
                if (resolve(slug) is not { } id) return false;
                fields[a.Key] = id;
            }
            else if (a.Tip == FieldType.Categories && fields[a.Key] is JsonArray list)
            {
                var ids = new JsonArray();
                foreach (var o in list)
                {
                    if (o is JsonValue x && x.TryGetValue<string>(out var s)) { if (resolve(s) is { } id) ids.Add(id); }
                    else ids.Add(o?.DeepClone());
                }
                fields[a.Key] = ids;
            }
        }
        return true;
    }

    sealed class SeedReferences(HashSet<string> partners, HashSet<int> placeHolders) : IContentReferences
    {
        public bool CategoryVar(int id) => placeHolders.Contains(id);
        public bool ProductVar(int id) => false;
        public bool SharedPageVar(string key) => partners.Contains(key);
    }

    /// <summary>
    /// Writes the missing seed items ("add if missing"); returns the counts written. The performer is the caller's OperationPerformer
    /// (for example using (OperationPerformer.System("content-seed"))).
    /// </summary>
    public static async Task<Result> UploadAsync(CommerceDb db, CancellationToken ct = default)
    {
        var t = Read();
        if (Audit() is { Count: > 0 } errors)
            throw new InvalidOperationException("Content seed invalid: " + string.Join("; ", errors));

        var strategy = db.Database.CreateExecutionStrategy();
        return await strategy.ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var operation = await db.Database.BeginTransactionAsync(ct);

            var varExistingSetting = (await db.Settings.AsNoTracking().Select(x => x.Key).ToListAsync(ct)).ToHashSet(StringComparer.Ordinal);
            var setting = 0;
            foreach (var (key, value) in t.Settings)
            {
                if (varExistingSetting.Contains(key)) continue;
                db.Settings.Add(new Setting { Key = key, Value = SettingSchema.Validate(SettingSchema.Definition(key), value).Value });
                setting++;
            }
            await db.SaveChangesAsync(ct);

            // A setting removed from the seed: if it still has the old seed value (nobody changed it) it is emptied; the row stays.
            var cleared = 0;
            if (t.RemovedSettings.Count > 0)
            {
                var keys = t.RemovedSettings.Keys.ToList();
                foreach (var row in await db.Settings.Where(x => keys.Contains(x.Key)).ToListAsync(ct))
                {
                    if (row.Value.Trim() != t.RemovedSettings[row.Key].Trim()) continue;
                    row.Value = "";
                    cleared++;
                }
                await db.SaveChangesAsync(ct);
            }

            var categories = await db.Categories.AsNoTracking().ToDictionaryAsync(x => x.Slug, x => x.Id, StringComparer.Ordinal, ct);
            int? CategoryId(string slug) => categories.TryGetValue(slug, out var id) ? id : null;
            var varExistingPage = (await db.Pages.AsNoTracking().Select(x => x.Key).ToListAsync(ct)).ToHashSet(StringComparer.Ordinal);
            var page = 0;
            foreach (var s in t.Pages)
            {
                if (varExistingPage.Contains(s.Key)) continue;
                var sections = SectionSchema.Site.Validate(CategorySlugsResolve(s.Sections, CategoryId), s.Type).Json;
                // SitePage and version point to each other: first the page, then the version, then the publish pointer (in the same transaction).
                var newValue = new SitePage { Key = s.Key, Type = s.Type, Title = s.Title, Slug = s.Slug };
                db.Pages.Add(newValue);
                await db.SaveChangesAsync(ct);
                var version = new PageVersion { PageId = newValue.Id, SectionsJson = sections, SchemaVersion = SectionSchema.FormatVersion, Not = "First setup" };
                db.PageVersions.Add(version);
                await db.SaveChangesAsync(ct);
                // Unpublished ("published": false): the content waits as a draft (not visible on the site) and is filled in and published from the panel.
                if (s.Published) newValue.PublishedVersionId = version.Id;
                else newValue.DraftVersionId = version.Id;
                await db.SaveChangesAsync(ct);
                page++;
            }

            var varExistingMenu = (await db.Menus.AsNoTracking().Select(x => x.Position).ToListAsync(ct)).ToHashSet();
            var menu = 0;
            foreach (var m in t.Menus)
            {
                if (varExistingMenu.Contains(m.Position)) continue;
                var newValue = new Menu { Position = m.Position, Title = m.Title };
                foreach (var o in MenuItems(m.Items, categories)) newValue.Items.Add(o);
                db.Menus.Add(newValue);
                menu++;
            }
            await db.SaveChangesAsync(ct);

            await operation.CommitAsync(ct);
            return new Result(setting, page, menu, cleared);
        });
    }
}
