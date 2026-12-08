using System.Collections.Frozen;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace CommerceBackend.Web.Infrastructure.Panel;

/// <summary>A single article of the in-panel guide (the explanation of one screen or one topic).</summary>
public sealed record GuideArticle(string Key, string Title, string Section, IReadOnlyList<string> Synonyms, string Text)
{
    /// <summary>
    /// Safe HTML of the text. Supported syntax (deliberately small): paragraphs separated by empty lines, lines starting with "- "
    /// as list items, **bold**. The text is encoded first; HTML written in the item file does not work as a tag.
    /// </summary>
    public string Html => GuideStore.HtmlGenerate(Text);
}

/// <summary>
/// The in-panel guide: articles live in the same repository in src/CommerceBackend.Web/Guide/*.md files and are
/// embedded in the assembly (no separate file ships with the publish; the guide is updated together with the code). File format:
///   ---
///   key: product-basic
///   title: Product: basic details
///   section: Products
///   synonyms: product name, slug, brand
///   ---
///   Text…
/// Every panel page is tied to an entry with [Guide("key")] (or ViewData["Guide"] in the view); a page with no link or
/// linked to a missing entry fails a test (GuideTests). The search and guide screen come later.
/// </summary>
public sealed partial class GuideStore
{
    const string SourcePrefix = "Guide/";

    readonly FrozenDictionary<string, GuideArticle> articles;

    public GuideStore() : this(EmbeddedFiles()) { }

    internal GuideStore(IEnumerable<(string Name, string Content)> files)
    {
        var d = new Dictionary<string, GuideArticle>(StringComparer.Ordinal);
        foreach (var (name, content) in files)
        {
            var m = Parse(name, content);
            if (!d.TryAdd(m.Key, m))
                throw new InvalidOperationException($"Guide key used twice: {m.Key} ({name})");
        }
        articles = d.ToFrozenDictionary(StringComparer.Ordinal);
    }

    public IReadOnlyCollection<GuideArticle> All => articles.Values;

    public GuideArticle? Find(string? key) => key is null ? null : articles.GetValueOrDefault(key);

    static IEnumerable<(string, string)> EmbeddedFiles()
    {
        var build = typeof(GuideStore).Assembly;
        foreach (var name in build.GetManifestResourceNames().Where(x => x.StartsWith(SourcePrefix, StringComparison.Ordinal)).Order(StringComparer.Ordinal))
        {
            using var stream = build.GetManifestResourceStream(name)!;
            using var reader = new StreamReader(stream, Encoding.UTF8);
            yield return (name, reader.ReadToEnd());
        }
    }

    /// <summary>Front matter ("name: value" rows between ---) + text. A missing key/title/section stops startup.</summary>
    internal static GuideArticle Parse(string name, string content)
    {
        var rows = content.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        if (rows.Length < 3 || rows[0].Trim() != "---")
            throw new InvalidOperationException($"Guide file must start with '---': {name}");
        var info = new Dictionary<string, string>(StringComparer.Ordinal);
        var i = 1;
        for (; i < rows.Length && rows[i].Trim() != "---"; i++)
        {
            var s = rows[i];
            var delimiter = s.IndexOf(':', StringComparison.Ordinal);
            if (delimiter <= 0) throw new InvalidOperationException($"Expected 'name: value' in the guide front matter: {name}: {s}");
            info[s[..delimiter].Trim()] = s[(delimiter + 1)..].Trim();
        }
        if (i >= rows.Length) throw new InvalidOperationException($"Guide front matter must close with '---': {name}");

        string Required(string field) => info.TryGetValue(field, out var v) && v.Length > 0
            ? v
            : throw new InvalidOperationException($"No '{field}' in the guide file: {name}");
        var synonyms = info.GetValueOrDefault("synonyms")?.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries) ?? [];
        var text = string.Join('\n', rows[(i + 1)..]).Trim();
        if (text.Length == 0) throw new InvalidOperationException($"The text of the guide entry is empty: {name}");
        return new GuideArticle(Required("key"), Required("title"), Required("section"), synonyms, text);
    }

    internal static string HtmlGenerate(string text)
    {
        var sb = new StringBuilder();
        foreach (var block in text.Split("\n\n", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var rows = block.Split('\n', StringSplitOptions.TrimEntries);
            if (rows.All(s => s.StartsWith("- ", StringComparison.Ordinal)))
            {
                sb.Append("<ul>");
                foreach (var s in rows) sb.Append("<li>").Append(Row(s[2..])).Append("</li>");
                sb.Append("</ul>");
            }
            else sb.Append("<p>").Append(Row(string.Join(' ', rows))).Append("</p>");
        }
        return sb.ToString();
    }

    static string Row(string s) => Bold().Replace(WebUtility.HtmlEncode(s), "<strong>$1</strong>");

    [GeneratedRegex(@"\*\*(.+?)\*\*")]
    private static partial Regex Bold();
}
