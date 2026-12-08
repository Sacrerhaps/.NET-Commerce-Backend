using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Razor.TagHelpers;

namespace CommerceBackend.Web.Infrastructure.Panel;

/// <summary>
/// Help text and an "if left empty" note for a panel form field:
///   &lt;input asp-for="Form.MetaTitle" class="p-input"
///          help="Shown as the title in Google results."
///          empty="The product name and category are used."&gt;
/// Writes the two notes right after the field and links them to the field with aria-describedby (a screen reader reads the note with the field).
/// Runs after asp-for: the field's id is ready; if there is none, one is generated.
/// </summary>
[HtmlTargetElement("input", Attributes = HelpName)]
[HtmlTargetElement("input", Attributes = EmptyName)]
[HtmlTargetElement("select", Attributes = HelpName)]
[HtmlTargetElement("select", Attributes = EmptyName)]
[HtmlTargetElement("textarea", Attributes = HelpName)]
[HtmlTargetElement("textarea", Attributes = EmptyName)]
public sealed class FieldHelpTagHelper(HtmlEncoder encoder) : TagHelper
{
    const string HelpName = "help";
    const string EmptyName = "empty";

    public override int Order => 1000;

    [HtmlAttributeName(HelpName)] public string? Help { get; set; }

    /// <summary>What happens if the field is left empty (e.g. "Hidden on the site", "The product name is used").</summary>
    [HtmlAttributeName(EmptyName)] public string? Empty { get; set; }

    public override void Process(TagHelperContext context, TagHelperOutput output)
    {
        var id = output.Attributes["id"]?.Value?.ToString();
        if (string.IsNullOrEmpty(id))
        {
            id = "field-" + context.UniqueId;
            output.Attributes.SetAttribute("id", id);
        }

        var notes = new List<string>();
        if (!string.IsNullOrWhiteSpace(Help))
        {
            notes.Add(id + "-help");
            output.PostElement.AppendHtml($"<p class=\"p-hint\" id=\"{encoder.Encode(id)}-help\">{encoder.Encode(Help)}</p>");
        }
        if (!string.IsNullOrWhiteSpace(Empty))
        {
            notes.Add(id + "-empty");
            output.PostElement.AppendHtml(
                $"<p class=\"p-hint p-hint--empty\" id=\"{encoder.Encode(id)}-empty\"><b>If left empty:</b> {encoder.Encode(Empty)}</p>");
        }
        if (notes.Count == 0) return;

        var existing = output.Attributes["aria-describedby"]?.Value?.ToString();
        output.Attributes.SetAttribute("aria-describedby", string.Join(' ', new[] { existing }.Concat(notes).Where(x => !string.IsNullOrEmpty(x))));
    }
}
