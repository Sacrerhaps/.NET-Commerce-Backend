using System.Text.Json.Nodes;
using CommerceBackend.Web.Infrastructure.Content;

namespace CommerceBackend.Web.Pages.Admin;

/// <summary>Data for rendering the form and the list item of one section. A null Type means the section is not recognized (stored as it is).</summary>
public sealed record SectionFormModel(SectionType? Type, string Id, JsonObject Section, bool Hidden, SectionContext Context);

/// <summary>Form of one section field. Path: the path in the form name; ErrorPath: the path of a validation error (for rows "list[i].field").</summary>
public sealed record FieldFormModel(string SectionId, FieldDefinition Field, string Path, string ErrorPath, JsonNode? Value, SectionContext Context);

/// <summary>One row of a list field. Order: the saved order (-1 in the template); Code: the row code written to the form.</summary>
public sealed record RowFormModel(string SectionId, FieldDefinition List, string ListPath, string Code, JsonObject Row, int Order, SectionContext Context);
