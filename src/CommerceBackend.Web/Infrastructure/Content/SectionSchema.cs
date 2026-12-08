using System.Collections.Frozen;
using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Unicode;
using CommerceBackend.Web.Shared;
using CommerceBackend.Web.Data;

namespace CommerceBackend.Web.Infrastructure.Content;

/// <summary>Type of a section field; server validation and the panel form follow it.</summary>
public enum FieldType
{
    /// <summary>Single-line plain text; placeholders allowed.</summary>
    Text,
    /// <summary>Multi-line plain text; placeholders allowed.</summary>
    LongText,
    /// <summary>Rich text; passes through HtmlCleaner (same allowed markup as a product description).</summary>
    RichText,
    /// <summary>A path inside the site or an http(s) address.</summary>
    Url,
    /// <summary>An image path inside the site (/img/… or /media/… from the media library).</summary>
    Image,
    /// <summary>A downloadable PDF (/media/document/…), uploaded from the panel (DocumentStore).</summary>
    Document,
    /// <summary>Number (with as many decimals as Decimal says).</summary>
    Number,
    YesNo,
    /// <summary>One of the options (Options).</summary>
    Selection,
    /// <summary>Category id.</summary>
    Category,
    /// <summary>Category ids, sorted.</summary>
    Categories,
    /// <summary>Product ids, sorted.</summary>
    Products,
    /// <summary>Key of a shared section page (SitePage.Key, Type = Shared).</summary>
    SharedPage,
    /// <summary>A list of rows; every row is validated with RowFields.</summary>
    Rows,
}

public sealed record Option(string Value, string Label);

/// <summary>
/// Definition of a section field. Empty: what happens on the storefront when the field is left empty (shown in the panel form as
/// "If left empty: …"). Condition: the field is required only while a sibling field has one of the given values ("*": while the sibling has any value).
/// </summary>
public sealed record FieldDefinition(string Key, string Label, FieldType Tip)
{
    public bool Required { get; init; }
    /// <summary>Maximum characters of a text.</summary>
    public int? MaxLength { get; init; }
    /// <summary>Lower limit of a number (inclusive).</summary>
    public decimal? Min { get; init; }
    public decimal? Max { get; init; }
    /// <summary>Decimal places of a number (0 = whole number).</summary>
    public int Decimal { get; init; }
    /// <summary>Minimum and maximum item count for lists and rows.</summary>
    public int? MinItems { get; init; }
    public int? MaxItems { get; init; }
    public string Help { get; init; } = "";
    public string Empty { get; init; } = "";
    public IReadOnlyList<Option> Options { get; init; } = [];
    public IReadOnlyList<FieldDefinition> RowFields { get; init; } = [];
    public string? ConditionField { get; init; }
    public IReadOnlyList<string> ConditionValues { get; init; } = [];
    /// <summary>Width (MediaPath.WebpWidths) written for an image picked from the media library; the storefront width when empty.</summary>
    public int? ImageWidth { get; init; }
    /// <summary>Start value of this field in a newly added section (Number, Selection and YesNo ("true")). When empty: the minimum for Number, the first option for Selection, no for YesNo.</summary>
    public string? Start { get; init; }

    /// <summary>Default length limit of the text types.</summary>
    public int Limit => MaxLength ?? Tip switch
    {
        FieldType.LongText => 2000,
        FieldType.RichText => CommerceDb.LongText,
        FieldType.Url or FieldType.Image or FieldType.Document => CommerceDb.PathLength,
        _ => 200,
    };
}

/// <summary>Settings of the View tab: choices only, no free values.</summary>
public enum ViewSetting { Background, Gap, Width, Alignment }

/// <summary>A view option; Class is added to the root element of the section on the storefront. The first option is the default and adds no class.</summary>
public sealed record ViewOption(string Value, string Label, string Class);

/// <summary>
/// A section type. Partial: "Pages/Shared/Sections/_{Key}.cshtml" in the storefront. When the schema changes, SchemaVersion goes
/// up and a Converters[old] entry is added (it works on the fields and leaves unknown fields alone).
/// Anchor (Anchor): written as the id of the root element of the first section of this type on a page (storefront scripts use it).
/// </summary>
public sealed record SectionType(string Key, string Label, string Description)
{
    public required IReadOnlySet<PageType> AllowedPages { get; init; }
    public required IReadOnlyList<FieldDefinition> Fields { get; init; }
    public IReadOnlyList<ViewSetting> View { get; init; } = [];
    public int SchemaVersion { get; init; } = 1;
    public IReadOnlyDictionary<int, Action<JsonObject>> Converters { get; init; } = new Dictionary<int, Action<JsonObject>>();
    public int? MaxPerPage { get; init; }
    public string? Anchor { get; init; }
    /// <summary>Live summary in the header of a panel section list row (for example "3 slides · 6.2 seconds").</summary>
    public Func<JsonObject, string>? Summary { get; init; }
}

/// <summary>An issue found while validating a save; SectionId and Field (for a row: "slides[2].image") are used to point at the form.</summary>
public sealed record SectionIssue(string? SectionId, string? Field, string Message);

/// <summary>Validation result: Sections is the normalized list to save; nothing is saved when Errors is not empty.</summary>
public sealed record SectionValidationResult(JsonArray Sections, IReadOnlyList<SectionIssue> Errors, IReadOnlyList<SectionIssue> Warnings)
{
    public bool Valid => Errors.Count == 0;
    public string Json => SectionSchema.Write(Sections);
}

/// <summary>Identity and key checks during validation (does the category, product or shared page exist). Skipped when not provided.</summary>
public interface IContentReferences
{
    bool CategoryVar(int id);
    bool ProductVar(int id);
    bool SharedPageVar(string key);
}

/// <summary>
/// Schema and server-side validation of page sections. Section JSON (PageVersion.SectionsJson):
///   [{ "id": "cover", "type": "cover_slide", "version": 1, "hidden": false,
///      "fields": { "transitionDuration": 6.2, "slides": [ { "image": "/img/…", … } ] },
///      "view": { "background": "open", "gap": "normal" } }]
/// Rules:
///   - Fields, row fields, view keys and section keys that are not in the schema are PRESERVED (a save must not delete unknown
///     fields); an unrecognized section type is stored as it is and not rendered on the storefront.
///   - A save is validated on the server: type, required, limit, allowed page type, maximum per page, URL and image path, unknown
///     placeholders. Rich text goes through HtmlCleaner (script, on* and javascript: are removed).
///   - A section written with an old version is converted when read and when saved (Convert).
/// Section types are in SectionTypes.cs; see the notes there to add a new type.
/// </summary>
public sealed class SectionSchema
{
    /// <summary>Format version of the section list (PageVersion.SchemaVersion); the version of each section type is stored inside the section.</summary>
    public const int FormatVersion = 1;

    /// <summary>The schema built from the site section types.</summary>
    public static SectionSchema Site { get; } = new(SectionTypes.All);

    public static readonly IReadOnlyDictionary<ViewSetting, IReadOnlyList<ViewOption>> ViewOptions =
        new Dictionary<ViewSetting, IReadOnlyList<ViewOption>>
        {
            [ViewSetting.Background] = [new("open", "Open", ""), new("mint", "Mint", "k-background--mint"), new("dark", "Dark", "k-background--dark")],
            [ViewSetting.Gap] = [new("normal", "Normal", ""), new("narrow", "Narrow", "k-gap--narrow"), new("wide", "Wide", "k-gap--wide")],
            [ViewSetting.Width] = [new("normal", "Normal", ""), new("narrow", "Narrow", "k-width--narrow"), new("full", "Full", "k-width--full")],
            [ViewSetting.Alignment] = [new("left", "Left", ""), new("middle", "Center", "k-alignment--middle"), new("right", "Right", "k-alignment--right")],
        };

    /// <summary>Name of a view setting in the JSON ("background", "gap", …).</summary>
    public static string ViewName(ViewSetting a) => a.ToString().ToLowerInvariant();

    static readonly string[] ImageExtensions = [".jpg", ".jpeg", ".png", ".webp", ".avif", ".gif", ".svg"];

    internal static readonly JsonSerializerOptions JsonOptions = new()
    {
        Encoder = JavaScriptEncoder.Create(UnicodeRanges.All),
        WriteIndented = false,
    };

    readonly FrozenDictionary<string, SectionType> types;

    public SectionSchema(IEnumerable<SectionType> types)
    {
        this.types = types.ToFrozenDictionary(t => t.Key, StringComparer.Ordinal);
    }

    public IReadOnlyCollection<SectionType> Types => types.Values;

    public SectionType? Find(string? type) => type is null ? null : types.GetValueOrDefault(type);

    /// <summary>Parses JSON text into a section array; an empty array for empty text. Broken JSON throws.</summary>
    public static JsonArray Parse(string? json) =>
        string.IsNullOrWhiteSpace(json) ? [] : JsonNode.Parse(json) as JsonArray ?? throw new JsonException("The section list must be a JSON array.");

    public static string Write(JsonNode node) => node.ToJsonString(JsonOptions);

    /// <summary>
    /// Upgrades a section to the current schema version in place: while version &lt; SchemaVersion, Converters[version] is applied
    /// to the fields. Unrecognized types and newer versions are left alone. Returns true when it converted.
    /// </summary>
    public bool Convert(JsonObject section)
    {
        if (Find(Text(section["type"])) is not { } t) return false;
        var version = FullNumber(section["version"]) ?? 1;
        if (version >= t.SchemaVersion) return false;
        if (section["fields"] is not JsonObject fields) section["fields"] = fields = [];
        for (; version < t.SchemaVersion; version++)
        {
            if (!t.Converters.TryGetValue(version, out var d))
                throw new InvalidOperationException($"{t.Key}: no converter from version {version} to {version + 1}.");
            d(fields);
        }
        section["version"] = t.SchemaVersion;
        return true;
    }

    /// <summary>Validates and normalizes a section list (the input is not touched, a copy is returned).</summary>
    public SectionValidationResult Validate(string? json, PageType pageType, IContentReferences? references = null)
    {
        JsonArray array;
        try { array = Parse(json); }
        catch (JsonException) { return new([], [new(null, null, "The section list could not be read (broken JSON).")], []); }
        return Validate(array, pageType, references);
    }

    public SectionValidationResult Validate(JsonArray input, PageType pageType, IContentReferences? references = null)
    {
        var array = (JsonArray)input.DeepClone();
        var errors = new List<SectionIssue>();
        var warnings = new List<SectionIssue>();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var counter = new Dictionary<string, int>(StringComparer.Ordinal);

        if (pageType == PageType.Shared && array.Count != 1)
            errors.Add(new(null, null, "A shared section page must have exactly one section."));

        for (var i = 0; i < array.Count; i++)
        {
            if (array[i] is not JsonObject b)
            {
                errors.Add(new(null, null, $"Section {i + 1} has a broken format."));
                continue;
            }

            var id = Text(b["id"]);
            if (string.IsNullOrWhiteSpace(id)) b["id"] = id = NewIdentity(ids);
            if (!ids.Add(id)) errors.Add(new(id, null, $"The section id is used twice: {id}."));

            var typeName = Text(b["type"]);
            var type = Find(typeName);
            if (type is null)
            {
                // Unrecognized type (for example from a newer version): kept as it is and not rendered on the storefront.
                warnings.Add(new(id, null, $"The section type \"{typeName}\" is not recognized. It was kept as it is and is not shown on the site."));
                continue;
            }
            if (!type.AllowedPages.Contains(pageType))
                errors.Add(new(id, null, $"A {type.Label} section cannot be used on this page type."));
            counter[type.Key] = counter.GetValueOrDefault(type.Key) + 1;
            if (type.MaxPerPage is { } max && counter[type.Key] == max + 1)
                errors.Add(new(id, null, $"A page can have at most {max} {type.Label} section(s)."));

            var version = FullNumber(b["version"]);
            if (version > type.SchemaVersion)
            {
                errors.Add(new(id, null, $"The {type.Label} section was written with a schema version this site does not know ({version})."));
                continue;
            }
            if (version is null) b["version"] = type.SchemaVersion;
            else Convert(b);

            b["hidden"] = b["hidden"] is JsonValue g && g.TryGetValue<bool>(out var hidden) && hidden;

            if (b["fields"] is not JsonObject fields) b["fields"] = fields = [];
            FieldsValidate(type.Fields, fields, id, "", errors, warnings, references);

            if (b["view"] is not JsonObject view) b["view"] = view = [];
            foreach (var a in type.View)
            {
                var name = ViewName(a);
                var options = ViewOptions[a];
                var value = Text(view[name]);
                if (value is null) view[name] = options[0].Value;
                else if (options.All(s => s.Value != value))
                    errors.Add(new(id, "view." + name, $"View: \"{value}\" is not a valid option."));
            }
        }
        return new(array, errors, warnings);
    }

    void FieldsValidate(IReadOnlyList<FieldDefinition> definitions, JsonObject kap, string sectionId, string prefix,
        List<SectionIssue> errors, List<SectionIssue> warnings, IContentReferences? references)
    {
        foreach (var a in definitions)
        {
            var path = prefix + a.Key;
            void Error(string m) => errors.Add(new(sectionId, path, $"{a.Label}: {m}"));
            var required = a.Required && ConditionSatisfied(a, kap);
            var d = kap[a.Key];

            switch (a.Tip)
            {
                case FieldType.Text or FieldType.LongText or FieldType.RichText:
                {
                    if (d is not null && Text(d) is null) { Error("must be text."); break; }
                    var s = (Text(d) ?? "").Replace("\r\n", "\n", StringComparison.Ordinal).Trim();
                    if (a.Tip == FieldType.RichText) s = HtmlCleaner.Clear(s) ?? "";
                    if (d is not null || s.Length > 0) kap[a.Key] = s;
                    if (s.Length == 0) { if (required) Error("cannot be empty."); break; }
                    if (a.Tip == FieldType.Text && s.Contains('\n')) Error("must be a single line.");
                    if (s.Length > a.Limit) Error($"can have at most {a.Limit} characters.");
                    var plain = a.Tip == FieldType.RichText ? HtmlCleaner.PlainText(s) : s;
                    var unknown = PlaceHolders.Unknowns(plain).ToList();
                    if (unknown.Count > 0) Error("unknown placeholder " + string.Join(", ", unknown.Select(x => "{" + x + "}")) + ".");
                    if (PlaceHolders.AmountWarning(plain) is { } u) warnings.Add(new(sectionId, path, $"{a.Label}: {u}"));
                    break;
                }

                case FieldType.Url or FieldType.Image or FieldType.Document:
                {
                    if (d is not null && Text(d) is null) { Error("the address must be text."); break; }
                    var s = (Text(d) ?? "").Trim();
                    if (d is not null || s.Length > 0) kap[a.Key] = s;
                    if (s.Length == 0) { if (required) Error("cannot be empty."); break; }
                    if (s.Length > a.Limit) Error($"can have at most {a.Limit} characters.");
                    else if (a.Tip == FieldType.Url && !SettingSchema.AddressValid(s))
                        Error("must be a path inside the site (/products) or an address starting with https://.");
                    else if (a.Tip == FieldType.Image && !ImagePathValid(s))
                        Error("must be an image inside the site (pick it from the media library).");
                    else if (a.Tip == FieldType.Document && !DocumentStore.PathValid(s))
                        Error("must be a PDF uploaded from the panel (use the PDF upload button).");
                    break;
                }

                case FieldType.Number:
                {
                    if (d is null || (Text(d) is { } empty && string.IsNullOrWhiteSpace(empty)))
                    {
                        kap.Remove(a.Key);
                        if (required) Error("cannot be empty.");
                        break;
                    }
                    if (Decimal(d) is not { } n) { Error("must be a number."); break; }
                    n = Math.Round(n, a.Decimal, MidpointRounding.AwayFromZero);
                    if (a.Min is { } least && n < least) Error($"must be at least {least.ToString(CultureInfo.GetCultureInfo("tr-TR"))}.");
                    if (a.Max is { } many && n > many) Error($"can be at most {many.ToString(CultureInfo.GetCultureInfo("tr-TR"))}.");
                    kap[a.Key] = a.Decimal == 0 ? JsonValue.Create((long)n) : JsonValue.Create(n);
                    break;
                }

                case FieldType.YesNo:
                    if (d is null) break;
                    if (d is JsonValue v && v.TryGetValue<bool>(out var e)) kap[a.Key] = e;
                    else if (Text(d) is "true" or "false") kap[a.Key] = Text(d) == "true";
                    else Error("must be yes or no.");
                    break;

                case FieldType.Selection:
                {
                    var s = Text(d);
                    if (string.IsNullOrWhiteSpace(s))
                    {
                        if (required) Error("choose an option.");
                        break;
                    }
                    if (a.Options.All(x => x.Value != s)) Error($"\"{s}\" is not a valid option.");
                    break;
                }

                case FieldType.Category:
                {
                    if (d is null || Text(d) is "") { kap.Remove(a.Key); if (required) Error("choose a category."); break; }
                    if (FullNumber(d) is not { } id || id <= 0) { Error("the category id is invalid."); break; }
                    kap[a.Key] = id;
                    if (references is not null && !references.CategoryVar(id)) Error($"category {id} does not exist.");
                    break;
                }

                case FieldType.Categories or FieldType.Products:
                {
                    if (d is null) { if (required) Error("choose at least one."); break; }
                    if (d is not JsonArray list) { Error("must be a list."); break; }
                    var ids = new List<int>();
                    foreach (var o in list)
                    {
                        if (FullNumber(o) is not { } id || id <= 0) { Error("the list contains an invalid id."); ids.Clear(); break; }
                        if (ids.Contains(id)) continue; // the same selection twice: counted once
                        ids.Add(id);
                    }
                    kap[a.Key] = new JsonArray(ids.Select(x => (JsonNode?)JsonValue.Create(x)).ToArray());
                    ItemCount(a, ids.Count, required, Error);
                    if (references is not null)
                        foreach (var id in ids)
                            if (a.Tip == FieldType.Categories ? !references.CategoryVar(id) : !references.ProductVar(id))
                                Error($"{(a.Tip == FieldType.Categories ? "category" : "product")} {id} does not exist.");
                    break;
                }

                case FieldType.SharedPage:
                {
                    var s = Text(d)?.Trim();
                    if (string.IsNullOrEmpty(s)) { if (required) Error("choose a shared section."); break; }
                    kap[a.Key] = s;
                    if (references is not null && !references.SharedPageVar(s)) Error($"the shared section \"{s}\" does not exist.");
                    break;
                }

                case FieldType.Rows:
                {
                    if (d is null) { if (required) Error("add at least one row."); break; }
                    if (d is not JsonArray rows) { Error("must be a list of rows."); break; }
                    for (var i = 0; i < rows.Count; i++)
                    {
                        if (rows[i] is not JsonObject row) { Error($"row {i + 1} has a broken format."); continue; }
                        FieldsValidate(a.RowFields, row, sectionId, $"{path}[{i}].", errors, warnings, references);
                    }
                    ItemCount(a, rows.Count, required, Error);
                    break;
                }
            }
        }
    }

    static void ItemCount(FieldDefinition a, int quantity, bool required, Action<string> error)
    {
        if (required && quantity == 0) error("add at least one item.");
        else if (a.MinItems is { } least && quantity > 0 && quantity < least) error($"must have at least {least} items.");
        if (a.MaxItems is { } many && quantity > many) error($"can have at most {many} items.");
    }

    /// <summary>Conditional field: required applies only when the sibling field has a listed value (or any value for "*").</summary>
    static bool ConditionSatisfied(FieldDefinition a, JsonObject kap)
    {
        if (a.ConditionField is null) return true;
        var sibling = Text(kap[a.ConditionField])?.Trim();
        return a.ConditionValues.Contains("*") ? !string.IsNullOrEmpty(sibling) : sibling is not null && a.ConditionValues.Contains(sibling);
    }

    /// <summary>An image path inside the site: starts with "/" (not "//"), has an image extension, no query string and no scheme.</summary>
    public static bool ImagePathValid(string s) =>
        s.StartsWith('/') && !s.StartsWith("//", StringComparison.Ordinal) && !s.Contains('\\') && !s.Contains("..", StringComparison.Ordinal)
        && !s.Any(char.IsWhiteSpace) && s.IndexOfAny(['?', '#', '"', '\'', '<', '>', '(', ')']) < 0
        && ImageExtensions.Any(u => s.EndsWith(u, StringComparison.OrdinalIgnoreCase));

    /// <summary>Storefront CSS classes of the view options (with a leading space; an empty string for defaults).</summary>
    public static string Classes(SectionType type, JsonObject? view)
    {
        var classes = new List<string>();
        foreach (var a in type.View)
        {
            var value = Text(view?[ViewName(a)]);
            if (ViewOptions[a].FirstOrDefault(s => s.Value == value) is { Class.Length: > 0 } s) classes.Add(s.Class);
        }
        return classes.Count == 0 ? "" : " " + string.Join(' ', classes);
    }

    static string NewIdentity(HashSet<string> used)
    {
        string id;
        do id = "b" + Guid.NewGuid().ToString("N")[..8]; while (used.Contains(id));
        return id;
    }

    internal static string? Text(JsonNode? d) =>
        d is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    /// <summary>Whole number: a JSON number (whatever CLR type it was built with) or text containing a number; a decimal is not a whole number.</summary>
    internal static int? FullNumber(JsonNode? d)
    {
        if (d is not JsonValue v) return null;
        switch (v.GetValueKind())
        {
            case JsonValueKind.Number:
                return decimal.TryParse(v.ToJsonString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var m)
                       && decimal.Truncate(m) == m && m is >= int.MinValue and <= int.MaxValue ? (int)m : null;
            case JsonValueKind.String:
                return v.TryGetValue<string>(out var s) && int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var p) ? p : null;
            default:
                return null;
        }
    }

    /// <summary>Decimal number: a JSON number or number text in Turkish or English notation ("6,2", "6.2").</summary>
    internal static decimal? Decimal(JsonNode? d)
    {
        if (d is not JsonValue v) return null;
        switch (v.GetValueKind())
        {
            case JsonValueKind.Number:
                return decimal.TryParse(v.ToJsonString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var m) ? m : null;
            case JsonValueKind.String:
                return v.TryGetValue<string>(out var s) && AmountText.TryRead(s, out var t) ? t : null;
            default:
                return null;
        }
    }
}
