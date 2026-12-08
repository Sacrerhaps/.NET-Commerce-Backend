using System.Text.Json.Nodes;
using Microsoft.Extensions.Primitives;

namespace CommerceBackend.Web.Infrastructure.Content;

/// <summary>
/// Form protocol of the page editor. Section forms are rendered from the schema (SectionTypes); this class is the single place
/// that builds both the field names and the section list from a submitted form, so the renderer and the reader use the same rules.
///
/// Field names (":" is the separator; section ids and field keys never contain a colon):
///   Order                         section ids in list order (multiple values)
///   b:{id}:type                   section type (required for a new section; read from the schema for a saved one)
///   b:{id}:hidden                 "1" when the section is hidden
///   b:{id}:a:{field}              field value (row field: b:{id}:a:{list}:{rowCode}:{subField})
///   b:{id}:l:{list}               the list field is present in the form (value "1"); separates "empty list" from "not in the form"
///   b:{id}:r:{list}               row codes in order (multiple values); saved row "r{order}", new row "n…"
///   b:{id}:g:{setting}            view option (background, gap, width, alignment)
///
/// Rules (lesson learned: a form must not delete fields it does not know):
///   - The starting point is a copy of the saved section: fields, row fields and section keys not in the schema stay as they are.
///   - A field that is not in the form is left alone; a field that is in the form but arrives empty is removed (the user cleared it).
///   - An unrecognized section type (from a newer version) is stored as it is and no fields are rendered for it.
///   - Row code "r{i}" is the saved row at index i (when the order changes, unknown fields travel with their row).
/// </summary>
public static class SectionForm
{
    public const string OrderName = "Order";
    public const string SectionCode = "__ID__";
    public const string RowCode = "__K__";

    public static string Name(string sectionId, string fieldPath) => $"b:{sectionId}:a:{fieldPath}";
    public static string ListMarker(string sectionId, string list) => $"b:{sectionId}:l:{list}";
    public static string RowOrder(string sectionId, string list) => $"b:{sectionId}:r:{list}";
    public static string TypeName(string sectionId) => $"b:{sectionId}:type";
    public static string HiddenName(string sectionId) => $"b:{sectionId}:hidden";
    public static string ViewName(string sectionId, ViewSetting a) => $"b:{sectionId}:g:{SectionSchema.ViewName(a)}";

    /// <summary>Sections read from the form. RowCodes maps each row object to its form code (so rows keep their codes when the form is shown again after an error).</summary>
    public sealed record Reading(JsonArray Sections, IReadOnlyDictionary<JsonObject, string> RowCodes);

    /// <summary>
    /// Builds the section list from a submitted form. <paramref name="basic"/> is the sections of the version the form was
    /// opened from (saved sections start as a copy of it). Repeated or empty ids are skipped.
    /// </summary>
    public static Reading Read(IFormCollection form, JsonArray? basic, SectionSchema schema)
    {
        var baseValue = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
        foreach (var d in basic ?? [])
            if (d is JsonObject b && SectionSchema.Text(b["id"]) is { Length: > 0 } id) baseValue[id] = b;

        var rowCodes = new Dictionary<JsonObject, string>(ReferenceEqualityComparer.Instance);
        var result = new JsonArray();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var id in form[OrderName].Select(x => x?.Trim()))
        {
            if (string.IsNullOrEmpty(id) || id.Contains(':') || !seen.Add(id)) continue;
            baseValue.TryGetValue(id, out var old);
            var type = schema.Find(SectionSchema.Text(old?["type"]) ?? Value(form, TypeName(id)));
            if (type is null)
            {
                if (old is not null) result.Add(old.DeepClone()); // unrecognized type: keep as it is
                continue;
            }

            var b = old is null ? new JsonObject { ["id"] = id, ["type"] = type.Key, ["version"] = type.SchemaVersion } : (JsonObject)old.DeepClone();
            schema.Convert(b); // the form renders fields from the current schema, so an old-version section is upgraded first
            b["hidden"] = Value(form, HiddenName(id)) == "1";
            if (b["fields"] is not JsonObject fields) b["fields"] = fields = [];
            FieldsRead(type.Fields, fields, form, id, "", rowCodes);

            if (b["view"] is not JsonObject view) b["view"] = view = [];
            foreach (var a in type.View)
                if (Value(form, ViewName(id, a)) is { Length: > 0 } selection) view[SectionSchema.ViewName(a)] = selection;
            result.Add(b);
        }
        return new Reading(result, rowCodes);
    }

    static string? Value(IFormCollection form, string name) => form.TryGetValue(name, out var v) ? v.ToString() : null;

    static void FieldsRead(IReadOnlyList<FieldDefinition> definitions, JsonObject target, IFormCollection form, string id, string pathPrefix,
        Dictionary<JsonObject, string> rowCodes)
    {
        foreach (var a in definitions)
        {
            var path = pathPrefix + a.Key;
            var name = Name(id, path);
            switch (a.Tip)
            {
                case FieldType.Categories or FieldType.Products:
                {
                    if (!form.ContainsKey(ListMarker(id, path))) break; // not in the form: leave alone
                    var ids = form.TryGetValue(name, out var v) ? v.Select(x => (JsonNode?)JsonValue.Create(x?.Trim())).Where(x => !string.IsNullOrEmpty(x?.GetValue<string>())).ToArray() : [];
                    // An empty list is not added to a saved section that had none (keeps the saved JSON small and "no change" detection correct).
                    if (ids.Length > 0 || target[a.Key] is not null) target[a.Key] = new JsonArray(ids);
                    break;
                }

                case FieldType.Rows:
                {
                    if (!form.ContainsKey(ListMarker(id, path))) break;
                    var old = target[a.Key] as JsonArray;
                    var rows = new JsonArray();
                    var used = new HashSet<string>(StringComparer.Ordinal);
                    foreach (var code in form[RowOrder(id, path)].Select(x => x?.Trim()))
                    {
                        if (string.IsNullOrEmpty(code) || code.Contains(':') || !used.Add(code)) continue;
                        JsonObject row = code.Length > 1 && code[0] == 'r' && int.TryParse(code.AsSpan(1), out var order) && order >= 0
                                           && old is not null && order < old.Count && old[order] is JsonObject registered
                            ? (JsonObject)registered.DeepClone()
                            : [];
                        FieldsRead(a.RowFields, row, form, id, path + ":" + code + ":", rowCodes);
                        rowCodes[row] = code;
                        rows.Add(row);
                    }
                    if (rows.Count > 0 || old is not null) target[a.Key] = rows;
                    break;
                }

                case FieldType.YesNo:
                    if (form.TryGetValue(name, out var e)) target[a.Key] = e.Contains("1") || e.Contains("true");
                    break;

                default:
                {
                    if (!form.TryGetValue(name, out StringValues v)) break;
                    var text = v.ToString().Replace("\r\n", "\n", StringComparison.Ordinal);
                    if (text.Trim().Length == 0) target.Remove(a.Key);
                    else target[a.Key] = text;
                    break;
                }
            }
        }
    }

    /// <summary>
    /// A newly added section: empty fields, empty lists, the first option for selections, the start value for numbers (or the
    /// minimum), the start value for yes/no, the default option for view settings. Required fields stay empty; validation asks for them on save.
    /// </summary>
    public static JsonObject Default(SectionType type, string id)
    {
        var fields = new JsonObject();
        foreach (var a in type.Fields)
        {
            switch (a.Tip)
            {
                case FieldType.Selection when a.Options.Count > 0:
                    fields[a.Key] = a.Start ?? a.Options[0].Value;
                    break;
                case FieldType.Number:
                    if (a.Start is not null) fields[a.Key] = a.Start;
                    else if (a.Min is { } least) fields[a.Key] = least.ToString(System.Globalization.CultureInfo.InvariantCulture);
                    break;
                case FieldType.Rows or FieldType.Categories or FieldType.Products:
                    fields[a.Key] = new JsonArray();
                    break;
                case FieldType.YesNo when a.Start == "true":
                    fields[a.Key] = true;
                    break;
            }
        }
        var view = new JsonObject();
        foreach (var g in type.View) view[SectionSchema.ViewName(g)] = SectionSchema.ViewOptions[g][0].Value;
        return new JsonObject
        {
            ["id"] = id, ["type"] = type.Key, ["version"] = type.SchemaVersion, ["hidden"] = false, ["fields"] = fields, ["view"] = view,
        };
    }

    /// <summary>Sections of a saved version (copies converted to the current schema version); an empty list for empty or broken JSON.</summary>
    public static JsonArray Upload(string? json)
    {
        var result = new JsonArray();
        try
        {
            foreach (var d in SectionSchema.Parse(json))
                if (d is JsonObject b)
                {
                    var copy = (JsonObject)b.DeepClone();
                    SectionSchema.Site.Convert(copy);
                    result.Add(copy);
                }
        }
        catch (System.Text.Json.JsonException) { /* broken version: empty list */ }
        return result;
    }

    /// <summary>New section id ("b" + 8 hex digits).</summary>
    public static string NewIdentity() => "b" + Guid.NewGuid().ToString("N")[..8];

    /// <summary>Live summary shown in the panel list (for example "3 slides · 6.2 seconds"); the type label when there is no summary or the data is broken.</summary>
    public static string Summary(SectionType type, JsonObject fields)
    {
        try { return type.Summary?.Invoke(fields) ?? type.Label; }
        catch (Exception) { return type.Label; }
    }
}
