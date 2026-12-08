using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using CommerceBackend.Tests.Infrastructure;
using CommerceBackend.Web.Shared;
using CommerceBackend.Web.Data;
using Microsoft.EntityFrameworkCore;

namespace CommerceBackend.Tests;

/// <summary>
/// Helper that submits the product forms (Basic, Variants, SEO, New) like a browser: it opens the page, reads the form
/// token and the form version (hidden "Version") and posts them with the fields. Fields are built from the stored state;
/// a test overrides only what it changes.
/// </summary>
static partial class ProductForm
{
    public sealed record Startup(string Token, string Version, string Html);

    [GeneratedRegex("name=\"Version\" value=\"(\\d+)\"")]
    private static partial Regex VersionPattern();

    public static async Task<Startup> OpenAsync(HttpClient c, string path)
    {
        var r = await c.GetAsync(path);
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        var html = await r.Content.ReadAsStringAsync();
        var m = VersionPattern().Match(html);
        return new Startup(Panel.Token(html), m.Success ? m.Groups[1].Value : "", html);
    }

    /// <summary>Submits a form that was opened earlier (concurrency tests: opening and sending are separate).</summary>
    public static Task<HttpResponseMessage> PostAsync(HttpClient c, string path, Startup a, IEnumerable<KeyValuePair<string, string>> fields,
        string? handler = null)
    {
        var form = fields.Append(new("__RequestVerificationToken", a.Token)).ToList();
        if (a.Version.Length > 0 && form.All(x => x.Key != "Version")) form.Add(new("Version", a.Version));
        return c.PostAsync(handler is null ? path : $"{path}?handler={handler}", new FormUrlEncodedContent(form));
    }

    public static async Task<HttpResponseMessage> SendAsync(HttpClient c, string path, IEnumerable<KeyValuePair<string, string>> fields,
        string? handler = null) => await PostAsync(c, path, await OpenAsync(c, path), fields, handler);

    public static string Basic(int id) => $"/admin/products/{id}/basic";
    public static string Variant(int id) => $"/admin/products/{id}/variants";

    static string Write(decimal d) => d.ToString("0.##", CultureInfo.InvariantCulture);

    /// <summary>All fields of the Basic form with the stored state of the product; the change callback overrides them.</summary>
    public static List<KeyValuePair<string, string>> BasicFields(CommerceFactory f, int id, Action<Dictionary<string, string>>? change = null,
        IEnumerable<int>? categories = null)
    {
        using var db = f.Db();
        var u = db.Products.AsNoTracking().Include(x => x.Categories).Single(x => x.Id == id);
        var d = new Dictionary<string, string>
        {
            ["Form.Name"] = u.Name,
            ["Form.Slug"] = u.Slug,
            ["Form.Marka"] = u.Marka ?? "",
            ["Form.ManufacturerCode"] = u.ManufacturerCode ?? "",
            ["Form.ShortDescription"] = u.ShortDescription ?? "",
            ["Form.Description"] = u.Description ?? "",
            ["Form.SalesType"] = u.SalesType.ToString(),
            ["Form.ShippingClass"] = u.ShippingClass.ToString(),
            ["Form.WithdrawalException"] = u.WithdrawalException ? "true" : "false",
            ["Form.ExceptionJustification"] = u.ExceptionJustification ?? "",
            ["Form.WarrantyDurationMonth"] = u.WarrantyDurationMonth.ToString(CultureInfo.InvariantCulture),
            ["Form.IsBundle"] = u.IsBundle ? "true" : "false",
            ["Form.PrimaryCategory"] = u.Categories.Single(k => k.Primary).CategoryId.ToString(CultureInfo.InvariantCulture),
        };
        change?.Invoke(d);
        var list = d.ToList();
        foreach (var k in categories ?? u.Categories.Select(k => k.CategoryId))
            list.Add(new("Form.Categories", k.ToString(CultureInfo.InvariantCulture)));
        return list;
    }

    /// <summary>All fields of the Variants form (in stored order); the change callback is called per row, and newValue supplies the new variant.</summary>
    public static List<KeyValuePair<string, string>> VariantFields(CommerceFactory f, int id,
        Action<int, Dictionary<string, string>>? change = null, Dictionary<string, string>? newValue = null, bool lowPriceConfirmation = false)
    {
        using var db = f.Db();
        var vs = db.Variants.AsNoTracking().Where(x => x.ProductId == id).OrderBy(x => x.Order).ThenBy(x => x.Id).ToList();
        var list = new List<KeyValuePair<string, string>>();
        for (var i = 0; i < vs.Count; i++)
        {
            var v = vs[i];
            var d = new Dictionary<string, string>
            {
                ["Id"] = v.Id.ToString(CultureInfo.InvariantCulture),
                ["Name"] = v.Name,
                ["Dimension"] = v.Dimension ?? "",
                ["StockCode"] = v.StockCode ?? "",
                ["Price"] = AmountText.Write(v.GrossPrice),
                ["VatRate"] = Write(v.VatRate),
                ["StockCount"] = v.StockCount?.ToString(CultureInfo.InvariantCulture) ?? "",
                ["StockStatus"] = v.StockStatus.ToString(),
                ["DeadlineDay"] = v.DeadlineDay?.ToString(CultureInfo.InvariantCulture) ?? "",
                ["Active"] = v.Active ? "true" : "false",
            };
            change?.Invoke(i, d);
            list.AddRange(d.Select(x => new KeyValuePair<string, string>($"Variants[{i}].{x.Key}", x.Value)));
            list.Add(new("Order", v.Id.ToString(CultureInfo.InvariantCulture)));
        }
        foreach (var (k, v) in newValue ?? []) list.Add(new($"New.{k}", v));
        if (lowPriceConfirmation) list.Add(new("LowPriceConfirmation", "true"));
        return list;
    }

    /// <summary>Adds the missing image to the database so the product passes the publication check.</summary>
    public static void ImageAdd(CommerceFactory f, int id, string path = "/img/place-holder.svg")
    {
        using var db = f.Db();
        db.Images.Add(new ProductImage { ProductId = id, Path = path, Order = 0 });
        db.SaveChanges();
    }

    /// <summary>Submits the new product form, checks the redirect to the Basic tab and returns the product id.</summary>
    public static async Task<int> NewProductAsync(HttpClient c, Dictionary<string, string> fields)
    {
        var r = await SendAsync(c, "/admin/products/new", fields);
        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
        var m = Regex.Match(Panel.Path(r)!, @"^/admin/products/(\d+)/basic$");
        Assert.True(m.Success, Panel.Path(r));
        return int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
    }
}
