using System.Text.Json.Nodes;
using CommerceBackend.Web.Infrastructure.Content;
using CommerceBackend.Web.Data;
using PageEntity = CommerceBackend.Web.Data.SitePage;

namespace CommerceBackend.Tests.Infrastructure;

/// <summary>A blog post for tests: the page row, a single version (a text section and optionally related products) and the pointer, without going through the panel.</summary>
public static class BlogHelper
{
    public const string Cover = "/img/hero/hero-office-1.jpg";

    /// <summary>
    /// Adds a post and returns its id. published: the version becomes the published version (otherwise the draft); publication: SitePage.PublicationDate (UTC).
    /// relatedBefore: the "Related products" section sits before the text in the list.
    /// </summary>
    public static int PostAdd(CommerceDb db, string slug, string title, DateTime? publication, string? summary = "Short summary.", string? cover = Cover,
        string? author = null, string contentHtml = "<p>The post text.</p>", bool active = true, bool published = true, bool relatedBefore = false,
        params int[] relatedProducts)
    {
        var page = new PageEntity
        {
            Key = slug, Type = PageType.Blog, Slug = slug, Title = title, Active = active,
            PublicationDate = publication, Summary = summary, CoverImage = cover, Author = author,
        };
        db.Pages.Add(page);
        db.SaveChanges();

        var text = SectionForm.Default(SectionTypes.TextType, "text");
        text["fields"]!["content"] = contentHtml;
        var sections = new JsonArray(text);
        if (relatedProducts.Length > 0)
        {
            var related = SectionForm.Default(SectionTypes.RelatedProductsType, "related");
            related["fields"]!["products"] = new JsonArray(relatedProducts.Select(x => (JsonNode?)JsonValue.Create(x)).ToArray());
            sections.Insert(relatedBefore ? 0 : 1, related);
        }
        var version = new PageVersion { PageId = page.Id, SectionsJson = SectionSchema.Write(sections), SchemaVersion = SectionSchema.FormatVersion, Not = "Test post" };
        db.PageVersions.Add(version);
        db.SaveChanges();
        if (published) page.PublishedVersionId = version.Id;
        else page.DraftVersionId = version.Id;
        db.SaveChanges();
        return page.Id;
    }

    /// <summary>A paragraph with the given number of words (for reading time tests).</summary>
    public static string Words(int quantity) => "<p>" + string.Join(' ', Enumerable.Range(1, quantity).Select(i => "word" + i)) + "</p>";
}
