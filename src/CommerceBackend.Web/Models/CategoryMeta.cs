namespace CommerceBackend.Web.Models;

/// <summary>
/// Texts written in the panel for a category page. Empty meta title and description are null (the storefront uses its own
/// defaults). Login is the plain text under the heading; Description is the guide text below the list (rich text, passed
/// through HtmlCleaner before display). Empty values render nothing.
/// </summary>
public sealed record CategoryMeta(string? MetaTitle, string? MetaDescription, string? Login = null, string? Description = null);
