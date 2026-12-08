using System.Text.Json.Nodes;
using CommerceBackend.Web.Shared;

namespace CommerceBackend.Web.Infrastructure.Content;

/// <summary>
/// The single way to read section fields on the storefront (partials use it). Placeholders in text fields are resolved
/// (SettingReader); text that contains a placeholder with no value returns null and the section does not render it. Rows: a row
/// with text that has an empty placeholder is removed from the list (no half rows). Fields not in the schema are not read but stay in the JSON.
/// </summary>
public class StorefrontFields(JsonObject fields, SettingReader setting)
{
    protected JsonObject Raw => fields;
    protected SettingReader Setting => setting;

    /// <summary>Trimmed raw text of a field (placeholders not resolved); null when empty.</summary>
    public string? RawText(string field) => SectionSchema.Text(fields[field]) is { } s && !string.IsNullOrWhiteSpace(s) ? s.Trim() : null;

    /// <summary>Text with placeholders resolved; null when empty or when it contains a placeholder with no value.</summary>
    public string? Text(string field) => setting.Resolve(RawText(field)).Text;

    /// <summary>Whether the text is filled but hidden because of a placeholder with no value.</summary>
    public bool MissingPlaceHolder(string field) => setting.Resolve(RawText(field)).Missing;

    /// <summary>
    /// Rich text: cleaned again before output (the data may have been written outside the panel); placeholder values are HTML encoded.
    /// Null when empty.
    /// </summary>
    public string? Html(string field)
    {
        var clean = HtmlCleaner.Clear(RawText(field));
        if (clean is null) return null;
        var c = PlaceHolders.Resolve(clean, name => setting.PlaceHolderValue(name) is { } d ? StorefrontText.Encode(d) : null);
        return c.Text;
    }

    /// <summary>An address or image path (no placeholders); null when empty.</summary>
    public string? Address(string field) => RawText(field);

    public decimal? Number(string field) => SectionSchema.Decimal(fields[field]);

    public int? FullNumber(string field) => SectionSchema.FullNumber(fields[field]);

    public bool YesNo(string field) => fields[field] is JsonValue v && v.TryGetValue<bool>(out var b) && b;

    public string? Selection(string field) => RawText(field);

    /// <summary>List of ids (categories, products) in the given order.</summary>
    public IReadOnlyList<int> Ids(string field) =>
        fields[field] is JsonArray a ? a.Select(SectionSchema.FullNumber).OfType<int>().ToList() : [];

    /// <summary>Rows; a row with text that has an empty placeholder is skipped.</summary>
    public IReadOnlyList<StorefrontFields> Rows(string field)
    {
        if (fields[field] is not JsonArray a) return [];
        var list = new List<StorefrontFields>(a.Count);
        foreach (var d in a)
        {
            if (d is not JsonObject o) continue;
            var row = new StorefrontFields(o, setting);
            if (o.Any(p => SectionSchema.Text(p.Value) is { } s && setting.Resolve(s).Missing)) continue;
            list.Add(row);
        }
        return list;
    }
}

/// <summary>
/// A section to render on the storefront: type, fields, view classes (Classes; empty for the default), anchor (the id of the first
/// section of this type on the page). Partial: Pages/Shared/Sections/_{type}.cshtml, the model is this class.
/// </summary>
public sealed class StorefrontSection(SectionType type, string id, JsonObject fields, string classes, string? anchor, SettingReader setting,
    StorefrontContent content, IReadOnlyDictionary<string, string> focuses) : StorefrontFields(fields, setting)
{
    public SectionType Type => type;
    public string Id => id;
    /// <summary>Classes of the view options with a leading space ("" = default view).</summary>
    public string Classes => classes;
    public string? Anchor => anchor;
    public string Partial => "Sections/_" + type.Key;
    public StorefrontContent Content => content;

    /// <summary>Focus point (object-position) of an image from the media library; null when there is none.</summary>
    public string? Focus(string? image) => image is null ? null : focuses.GetValueOrDefault(image);

    /// <summary>
    /// Whether the page starts with a cover slide: on the home page the header is then transparent over the cover image while the page is at the top
    /// (_Header, ViewData["TransparentHeader"]). If the cover is hidden or is not the first section, the header is always filled.
    /// </summary>
    public static bool CoverStarts(IReadOnlyList<StorefrontSection> sections) =>
        sections.Count > 0 && sections[0].Type.Key == SectionTypes.CoverSlide;
}
