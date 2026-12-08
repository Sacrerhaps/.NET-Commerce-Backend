using System.Net;
using System.Text.RegularExpressions;

namespace CommerceBackend.Tests.Infrastructure;

/// <summary>
/// Reads and changes the fields to post from the HTML of the page editor (and similar panel forms with many fields): it does what a
/// browser would do (checked boxes, selected options, text box content; &lt;template&gt; content is not part of the form).
/// </summary>
public static partial class EditorForm
{
    [GeneratedRegex(@"<template\b[^>]*>(?:(?!<template\b).)*?</template>", RegexOptions.Singleline)]
    private static partial Regex TemplatePattern();

    /// <summary>HTML of the form with the given id, with templates removed.</summary>
    public static string Form(string html, string identity = "page-form")
    {
        var marker = html.IndexOf($"id=\"{identity}\"", StringComparison.Ordinal);
        Assert.True(marker >= 0, $"The page has no {identity} form");
        var start = html.LastIndexOf("<form", marker, StringComparison.Ordinal);
        var last = html.IndexOf("</form>", marker, StringComparison.Ordinal);
        var form = html[start..last];
        while (TemplatePattern().Match(form) is { Success: true } m) form = form.Remove(m.Index, m.Length);
        return form;
    }

    public static string? Attribute(string label, string name) =>
        Regex.Match(label, $@"(?<![\w-]){Regex.Escape(name)}=""([^""]*)""") is { Success: true } m ? WebUtility.HtmlDecode(m.Groups[1].Value) : null;

    /// <summary>The fields the form would post, in page order (fields with the same name repeat).</summary>
    public static List<KeyValuePair<string, string>> Fields(string html, string identity = "page-form")
    {
        var form = Form(html, identity);
        var result = new List<(int Order, KeyValuePair<string, string> Field)>();
        foreach (Match m in Regex.Matches(form, "<input\\b[^>]*>"))
        {
            var name = Attribute(m.Value, "name");
            var type = Attribute(m.Value, "type") ?? "text";
            if (name is null || name == "__RequestVerificationToken" || type is "submit" or "button" or "file" or "image") continue;
            if (Regex.IsMatch(m.Value, @"\sdisabled(\s|=|/|>)")) continue;                       // a disabled field is not posted
            if (type is "checkbox" or "radio" && !Regex.IsMatch(m.Value, @"\schecked(\s|=|/|>)")) continue;
            result.Add((m.Index, new(name, Attribute(m.Value, "value") ?? (type is "checkbox" or "radio" ? "on" : ""))));
        }
        foreach (Match m in Regex.Matches(form, "<textarea\\b([^>]*)>(.*?)</textarea>", RegexOptions.Singleline))
        {
            var name = Attribute(m.Groups[1].Value, "name");
            if (name is null || Regex.IsMatch(m.Groups[1].Value, @"\sdisabled(\s|=|/|>)")) continue;
            result.Add((m.Index, new(name, WebUtility.HtmlDecode(m.Groups[2].Value).TrimStart('\n', '\r'))));
        }
        foreach (Match m in Regex.Matches(form, "<select\\b([^>]*)>(.*?)</select>", RegexOptions.Singleline))
        {
            var name = Attribute(m.Groups[1].Value, "name");
            if (name is null || Regex.IsMatch(m.Groups[1].Value, @"\sdisabled(\s|=|/|>)")) continue;
            var options = Regex.Matches(m.Groups[2].Value, "<option\\b[^>]*>").Select(x => x.Value).ToList();
            var selected = options.FirstOrDefault(o => Regex.IsMatch(o, @"\sselected(\s|=|/|>)")) ?? options.FirstOrDefault();
            if (selected is not null) result.Add((m.Index, new(name, Attribute(selected, "value") ?? "")));
        }
        return result.OrderBy(x => x.Order).Select(x => x.Field).ToList();
    }

    public static string? Take(List<KeyValuePair<string, string>> fields, string name) => fields.Where(x => x.Key == name).Select(x => x.Value).FirstOrDefault();

    public static List<string> All(List<KeyValuePair<string, string>> fields, string name) => fields.Where(x => x.Key == name).Select(x => x.Value).ToList();

    /// <summary>Changes a field (the assertion fails when it is missing, so a field that is not in the form is never added silently).</summary>
    public static List<KeyValuePair<string, string>> Change(List<KeyValuePair<string, string>> fields, string name, string value)
    {
        var i = fields.FindIndex(x => x.Key == name);
        Assert.True(i >= 0, $"The form has no {name} field");
        fields[i] = new(name, value);
        return fields;
    }

    public static List<KeyValuePair<string, string>> Add(List<KeyValuePair<string, string>> fields, string name, string value)
    {
        fields.Add(new(name, value));
        return fields;
    }

    /// <summary>Removes all repeats of the named field (for example to take the fields of a section out of the form).</summary>
    public static List<KeyValuePair<string, string>> Delete(List<KeyValuePair<string, string>> fields, string name)
    {
        fields.RemoveAll(x => x.Key == name);
        return fields;
    }

    /// <summary>Rewrites the "Order" fields with the given ids in order (to reorder, delete or add sections).</summary>
    public static List<KeyValuePair<string, string>> Order(List<KeyValuePair<string, string>> fields, params string[] ids)
    {
        var first = fields.FindIndex(x => x.Key == "Order");
        fields.RemoveAll(x => x.Key == "Order");
        fields.InsertRange(first < 0 ? fields.Count : first, ids.Select(k => new KeyValuePair<string, string>("Order", k)));
        return fields;
    }

    /// <summary>Duplicates all fields of a section (b:{old}:…) under a new id (the "Copy" button in the browser).</summary>
    public static List<KeyValuePair<string, string>> SectionCopy(List<KeyValuePair<string, string>> fields, string old, string newValue)
    {
        var copy = fields.Where(x => x.Key.StartsWith($"b:{old}:", StringComparison.Ordinal))
            .Select(x => new KeyValuePair<string, string>($"b:{newValue}:" + x.Key[$"b:{old}:".Length..], x.Value)).ToList();
        fields.AddRange(copy);
        return fields;
    }

    /// <summary>Editor address of the page with the given id.</summary>
    public static string Address(int pageId) => $"/admin/page/{pageId}";

    public static Task<HttpResponseMessage> SendAsync(HttpClient c, int pageId, string operatorValue, List<KeyValuePair<string, string>> fields) =>
        Panel.SendAsync(c, Address(pageId), fields, $"{Address(pageId)}?handler={operatorValue}");
}
