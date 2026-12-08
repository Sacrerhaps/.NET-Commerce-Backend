using System.Globalization;
using CommerceBackend.Web.Shared;
using CommerceBackend.Web.Data;
using Microsoft.AspNetCore.Mvc.ViewFeatures;

namespace CommerceBackend.Web.Infrastructure.Content;

/// <summary>
/// Rules for blog posts (PageType.Blog): address, publication block, publication date input, reading time, list and share
/// images, storefront meta data. A post is a page: the content lives in sections, the list data (publication date, summary,
/// cover, author) lives on the page row. The panel and the storefront share these rules.
/// </summary>
public static class BlogRules
{
    public const string ListPath = "/blog";
    public const string RssPath = "/blog/rss.xml";
    /// <summary>Posts per page in the blog list (12 fills the last row of a 3, 2 or 1 column grid).</summary>
    public const int PageLength = 12;
    public const int SummaryMaxLength = 300;
    public const int AuthorMaxLength = 80;
    /// <summary>The publication date can be at most this many days ahead.</summary>
    public const int MaxDaysAhead = 730;
    /// <summary>Number of "Other posts" cards below a post.</summary>
    public const int OtherPostCount = 3;
    /// <summary>Number of newest posts in the RSS feed.</summary>
    public const int RssCount = 20;
    const int WordsPerMinute = 200;

    static readonly CultureInfo Tr = CultureInfo.GetCultureInfo("tr-TR");
    static readonly DateTime Oldest = new(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    /// <summary>Storefront path of a post.</summary>
    public static string Path(string slug) => "/blog/" + slug;

    /// <summary>
    /// Validates a post slug: lowercase letters, digits and dashes. There is no reserved name list because posts live under /blog/.
    /// Returns an error text or null.
    /// </summary>
    public static string? SlugError(string? slug)
    {
        if (string.IsNullOrWhiteSpace(slug)) return "The post address cannot be empty.";
        if (slug.Length > PageAddresses.MaxSlugLength) return $"The post address can have at most {PageAddresses.MaxSlugLength} characters.";
        if (!PageAddresses.SlugFormatValid(slug))
            return "The post address can only contain lowercase letters (a-z), digits and dashes. Do not use spaces or accented letters (for example office-chair-selection).";
        return null;
    }

    /// <summary>A post can be published only with a summary and a cover image. Returns the block text or null.</summary>
    public static string? PublicationBlock(SitePage s)
    {
        var missing = new List<string>(2);
        if (string.IsNullOrWhiteSpace(s.Summary)) missing.Add("summary");
        if (string.IsNullOrWhiteSpace(s.CoverImage)) missing.Add("cover image");
        return missing.Count == 0
            ? null
            : $"The post cannot be published: the post details card is missing the {string.Join(" and ", missing)}. Fill it in and save first.";
    }

    /// <summary>Value for a datetime-local input (Turkey time); empty string when there is no date.</summary>
    public static string DateInput(DateTime? utc) =>
        utc is { } t ? Clock.TurkeyClock(t).ToString("yyyy-MM-dd'T'HH:mm", CultureInfo.InvariantCulture) : "";

    /// <summary>
    /// Converts the publication date from the form (Turkey time) to UTC. Empty input returns null without an error (the first
    /// publication time is used). Past dates are valid (to carry over an old post); the date must be between 2000 and two years ahead.
    /// </summary>
    public static DateTime? DateRead(string? input, DateTime nowUtc, out string? error)
    {
        error = null;
        if (string.IsNullOrWhiteSpace(input)) return null;
        if (!DateTime.TryParse(input.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.None, out var local))
        {
            error = "The publication date could not be read. Pick a date and time, or leave it empty (the first publication time is used).";
            return null;
        }
        var utc = DateTime.SpecifyKind(Clock.Utc(local), DateTimeKind.Utc);
        if (utc > nowUtc.AddDays(MaxDaysAhead)) { error = "The publication date can be at most two years ahead."; return null; }
        if (utc < Oldest) { error = "The publication date cannot be before the year 2000."; return null; }
        return utc;
    }

    /// <summary>Date shown on the storefront, Turkish month names (for example "3 Kasım 2026"), Turkey time.</summary>
    public static string DateText(DateTime utc) => Clock.TurkeyClock(utc).ToString("d MMMM yyyy", Tr);

    /// <summary>Scheduled publication time for panel messages (for example "3 Kasım 2026 09:00"), Turkey time.</summary>
    public static string TimeText(DateTime utc) => Clock.TurkeyClock(utc).ToString("d MMMM yyyy HH:mm", Tr);

    /// <summary>Machine-readable date (time datetime attribute), Turkey time.</summary>
    public static string DateValue(DateTime utc) => Clock.TurkeyClock(utc).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>ISO 8601 UTC, for example "2026-11-03T09:00:00Z".</summary>
    public static string Iso(DateTime utc) =>
        DateTime.SpecifyKind(utc, DateTimeKind.Utc).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

    /// <summary>Last change time of a post: the later of the published version date and the publication date.</summary>
    public static DateTime Update(StorefrontPage y)
    {
        var publication = y.PublicationDate ?? DateTime.MinValue;
        var version = y.Update ?? DateTime.MinValue;
        return version > publication ? version : publication;
    }

    /// <summary>Reading time in minutes (at least 1), counting words of text fields at 200 words per minute.</summary>
    public static int ReadingMinute(IEnumerable<StorefrontSection> sections)
    {
        var word = 0;
        foreach (var b in sections) word += Words(b.Type.Fields, b);
        return Math.Max(1, (int)Math.Ceiling(word / (double)WordsPerMinute));
    }

    static int Words(IReadOnlyList<FieldDefinition> definitions, StorefrontFields fields)
    {
        var total = 0;
        foreach (var a in definitions)
        {
            switch (a.Tip)
            {
                case FieldType.Text or FieldType.LongText or FieldType.RichText:
                    total += HtmlCleaner.WordCount(fields.RawText(a.Key));
                    break;
                case FieldType.Rows:
                    foreach (var row in fields.Rows(a.Key)) total += Words(a.RowFields, row);
                    break;
            }
        }
        return total;
    }

    /// <summary>List card image: 960 px WebP for a media library path, otherwise the path itself.</summary>
    public static string? CardImage(string? cover) =>
        MediaPath.Hash(cover) is { } h ? MediaPath.Webp(h, 960) : string.IsNullOrWhiteSpace(cover) ? null : cover;

    /// <summary>Share (og:image) image: the share image, or the cover when there is none; 1200 px JPEG for a media library path.</summary>
    public static string? SharePath(StorefrontPage y) =>
        JpegPath(y.ShareImage is { Length: > 0 } p ? p : y.CoverImage);

    /// <summary>1200 px JPEG for a media library path (share cards do not always accept WebP), otherwise the path itself.</summary>
    public static string? JpegPath(string? path) =>
        MediaPath.Hash(path) is { } h ? MediaPath.Jpeg(h) : string.IsNullOrWhiteSpace(path) ? null : path;

    /// <summary>Title of the RSS feed: "{Site name} · Blog", or "Blog" when the site name is empty.</summary>
    public static string RssTitle(SettingReader setting) => setting.Text("SiteName") is { } name ? name + " · Blog" : "Blog";

    /// <summary>
    /// Fills the storefront title, description, share image and canonical address of a post. Used by the post page and the panel preview.
    /// </summary>
    public static void MetaApply(ViewDataDictionary vd, StorefrontPage y, SiteAddress site, SettingReader setting)
    {
        if (y.MetaTitle is { Length: > 0 } title) vd["FullTitle"] = title;
        else vd["Title"] = y.Title;
        if ((y.MetaDescription is { Length: > 0 } ? y.MetaDescription : y.Summary) is { Length: > 0 } description) vd["Description"] = description;
        if (SharePath(y) is { } image) vd["Image"] = image;
        vd["OgType"] = "article";
        if (y.Slug is not { Length: > 0 } slug) return;
        vd["Canonical"] = Path(slug);
    }
}

/// <summary>Model of the blog text template (Pages/Shared/_BlogText), shared by the storefront and the panel preview.</summary>
public sealed record BlogTextBody(StorefrontPage Post, IReadOnlyList<StorefrontSection> Sections, DateTime Date);
