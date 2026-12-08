using System.Globalization;
using CommerceBackend.Web.Infrastructure.Panel;
using CommerceBackend.Web.Data;
using Microsoft.AspNetCore.Http.Extensions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CommerceBackend.Web.Pages.Admin.Products;

/// <summary>
/// Price and stock CSV. Export: the variants matching the product filter (same query names; the list screen links here
/// with its filter). Import: upload a file, preview (changed cells only, plus unmatched, duplicate and invalid rows; an error
/// report can be downloaded), then apply (one database transaction). The file travels from preview to apply in a hidden form
/// field and is read again on apply; if its fingerprint no longer matches the preview (data changed in between), nothing
/// is written. Reading, mapping and rules live in ProductCsv.
/// </summary>
[Guide("csv")]
public sealed class CsvModel(CommerceDb db) : PanelPageModel(db)
{
    /// <summary>
    /// Largest allowed upload. An export of 7745 variants is under 1 MB; the content is carried as base64 in the apply form,
    /// so it must stay under the form value limit (4 MB).
    /// </summary>
    public const long MaxFileSize = 2 * 1024 * 1024;

    [BindProperty] public IFormFile? UploadedFile { get; set; }
    /// <summary>Content of the previewed file (base64); apply and report read it again.</summary>
    [BindProperty] public string? Upload { get; set; }
    [BindProperty] public string? FileName { get; set; }
    [BindProperty] public string? Fingerprint { get; set; }
    [BindProperty] public bool LowPriceConfirmation { get; set; }

    public ProductFilter Filter { get; private set; } = new();
    public int ProductCount { get; private set; }
    public int VariantCount { get; private set; }
    public IReadOnlyList<ProductListModel.CategoryOption> Categories { get; private set; } = [];
    public CsvPlan? Plan { get; private set; }

    public Task OnGetAsync() => ViewUploadAsync();

    /// <summary>CSV file of the variants matching the filter.</summary>
    public async Task<IActionResult> OnGetDownloadAsync()
    {
        var (content, _) = await ProductCsv.ExportAsync(Db, ProductFilter.Read(Request.Query), HttpContext.RequestAborted);
        return File(content, "text/csv; charset=utf-8", ProductCsv.FileName("commerce-variants", DateTime.UtcNow));
    }

    public async Task<IActionResult> OnPostPreviewAsync()
    {
        await ViewUploadAsync();
        if (UploadedFile is null || UploadedFile.Length == 0)
        {
            Error = "Choose a CSV file to preview.";
            Response.StatusCode = StatusCodes.Status400BadRequest;
            return Page();
        }
        if (UploadedFile.Length > MaxFileSize)
        {
            Error = $"The file can be at most {MaxFileSize / 1024 / 1024} MB.";
            Response.StatusCode = StatusCodes.Status400BadRequest;
            return Page();
        }
        using var stream = new MemoryStream();
        await UploadedFile.CopyToAsync(stream, HttpContext.RequestAborted);
        var bytes = stream.ToArray();
        Upload = Convert.ToBase64String(bytes);
        FileName = Name(UploadedFile.FileName);
        await PreviewAsync(bytes);
        return Page();
    }

    /// <summary>Error report (CSV) of the previewed file.</summary>
    public async Task<IActionResult> OnPostReportAsync()
    {
        if (Bytes() is not { } bytes) return BadRequest();
        try
        {
            var plan = await ProductCsv.ScheduleAsync(Db, bytes, HttpContext.RequestAborted);
            var name = Path.GetFileNameWithoutExtension(Name(FileName));
            return File(ProductCsv.Report(plan), "text/csv; charset=utf-8", ProductCsv.FileName((name.Length > 0 ? name : "csv") + "-error-report", DateTime.UtcNow));
        }
        finally
        {
            Db.ChangeTracker.Clear();
        }
    }

    public async Task<IActionResult> OnPostAsync()
    {
        var bytes = Bytes();
        return await OperationAsync(async () =>
        {
            if (bytes is null)
            {
                Error = "The file content could not be read; upload the file again and preview it.";
                return null;
            }
            var plan = await ProductCsv.ScheduleAsync(Db, bytes, HttpContext.RequestAborted);
            if (plan.Faulty)
            {
                Error = "The file has faulty rows; no rows were written. Download the error report and fix them.";
                return null;
            }
            if (plan.Empty)
            {
                Error = "The file has no changed cells; there is nothing to write.";
                return null;
            }
            if (!string.Equals(plan.Fingerprint, Fingerprint, StringComparison.Ordinal))
            {
                Error = "These variants changed after the preview; no rows were written. Check the current preview below " +
                       "and apply again.";
                return null;
            }
            if (plan.LowPrices.Count > 0 && !LowPriceConfirmation)
            {
                Error = "Some variant prices are below half the median of the product's other variants; if the prices are correct, " +
                       "check “I confirm the low prices” and apply again.";
                return null;
            }
            await Db.SaveChangesAsync(HttpContext.RequestAborted);
            var tr = CultureInfo.GetCultureInfo("tr-TR");
            return $"CSV imported: {plan.Changes.Count.ToString("N0", tr)} cells changed in {plan.ChangedVariant.ToString("N0", tr)} variants " +
                   $"({plan.ChangedProduct.ToString("N0", tr)} products).";
        }, async () =>
        {
            await ViewUploadAsync();
            if (bytes is not null) await PreviewAsync(bytes);
            return Page();
        }, after: () => Redirect("/admin/products/csv"));
    }

    async Task PreviewAsync(byte[] bytes)
    {
        try
        {
            Plan = await ProductCsv.ScheduleAsync(Db, bytes, HttpContext.RequestAborted);
        }
        finally
        {
            Db.ChangeTracker.Clear(); // a preview never writes anything
        }
    }

    byte[]? Bytes()
    {
        if (string.IsNullOrEmpty(Upload)) return null;
        try
        {
            return Convert.FromBase64String(Upload);
        }
        catch (FormatException)
        {
            return null;
        }
    }

    /// <summary>File name without any path, at most 100 characters (shown in the preview).</summary>
    static string Name(string? name)
    {
        var s = Path.GetFileName(name ?? "").Trim();
        return s.Length > 100 ? s[..100] : s;
    }

    async Task ViewUploadAsync()
    {
        Filter = ProductFilter.Read(Request.Query);
        Categories = await ProductListModel.CategoryOptionsAsync(Db);
        var products = Filter.Apply(Db.Products.AsNoTracking());
        ProductCount = await products.CountAsync();
        var ids = products.Select(u => u.Id);
        VariantCount = await Db.Variants.AsNoTracking().CountAsync(v => ids.Contains(v.ProductId));
    }

    /// <summary>Export link (keeps the filter).</summary>
    public string DownloadAddress() =>
        "/admin/products/csv" + new QueryBuilder(Filter.Parameters().Prepend(new("handler", "Download"))).ToQueryString();

    public string ListAddress() => "/admin/products" + new QueryBuilder(Filter.Parameters()).ToQueryString();
}
