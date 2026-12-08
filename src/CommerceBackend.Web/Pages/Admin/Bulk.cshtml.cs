using System.Globalization;
using CommerceBackend.Web.Infrastructure;
using CommerceBackend.Web.Infrastructure.Panel;
using CommerceBackend.Web.Pages.Admin.Products;
using CommerceBackend.Web.Data;
using Microsoft.AspNetCore.Http.Extensions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CommerceBackend.Web.Pages.Admin;

/// <summary>
/// Bulk operation page. Flow: selection (checked rows or everything matching the filter in the product list), operation,
/// preview (GET: old and new values of the first 50 rows, total effect, the 5 largest price changes, skipped products),
/// confirmation (type "CONFIRM" when a change exceeds 25% or 500 products), apply (POST, one database transaction).
/// The preview address carries the selection and the operation in the query string; the apply form posts to the same address.
/// Apply requires the fingerprint of the previewed changes (ChangeFingerprint): if the data changed in between, nothing is
/// saved and the current preview is shown. Calculation and rules are in BulkOperation.
/// </summary>
[Guide("bulk-operation")]
public sealed class BulkModel(CommerceDb db) : PanelPageModel(db)
{
    [BindProperty(SupportsGet = true)] public BulkOperationInput Operation { get; set; } = new();

    /// <summary>Fingerprint of the preview (hidden field of the apply form).</summary>
    [BindProperty] public string? Fingerprint { get; set; }

    /// <summary>Confirmation box required on apply when the median rule flagged low prices.</summary>
    [BindProperty] public bool LowPriceConfirmation { get; set; }

    public BulkSelection Selection { get; private set; } = BulkSelection.Empty;
    public int SelectedCount { get; private set; }
    /// <summary>Names of the first few checked products (selection card).</summary>
    public IReadOnlyList<string> SelectedNames { get; private set; } = [];
    public BulkPlan? Plan { get; private set; }
    public IReadOnlyList<ProductListModel.CategoryOption> Categories { get; private set; } = [];
    public IReadOnlyList<(int Id, string Name, bool Active, int ColorCount)> ColorGroups { get; private set; } = [];

    public async Task<IActionResult> OnGetAsync()
    {
        await ViewUploadAsync();
        if (Selection.Var && !string.IsNullOrEmpty(Operation.Type)) await PreviewAsync();
        return Page();
    }

    public async Task<IActionResult> OnPostAsync()
    {
        Selection = BulkSelection.Read(Request.Query);
        if (!Selection.Var)
        {
            await ViewUploadAsync();
            Error = Selection.Error ?? "First select products in the product list.";
            Response.StatusCode = StatusCodes.Status400BadRequest;
            return Page();
        }

        return await OperationAsync(async () =>
        {
            if (!ModelState.IsValid)
            {
                Error = "A form value could not be read; choose the operation again and preview it.";
                ModelState.Clear();
                return null;
            }
            var (plan, error) = await BulkOperation.ScheduleAsync(Db, Selection, Operation, HttpContext.RequestAborted);
            if (error is not null)
            {
                Error = error;
                return null;
            }
            if (plan!.Empty)
            {
                Error = "Nothing to apply: the selected products are already in the requested state or were skipped by rule.";
                return null;
            }
            if (!string.Equals(plan.Fingerprint, Fingerprint, StringComparison.Ordinal))
            {
                Error = "The selection or these products changed after the preview; nothing was applied. Review the current " +
                       "preview below and apply again.";
                return null;
            }
            if (plan.ConfirmationMustBeTyped && !ConfirmationGiven(BulkOperation.ConfirmationText))
            {
                Error = $"An operation of this size requires typing {BulkOperation.ConfirmationText} in the confirmation box; nothing was applied.";
                return null;
            }
            if (plan.LowPrices.Count > 0 && !LowPriceConfirmation)
            {
                Error = "Some variants would end up below half the median price of the product's other variants; " +
                       "if the prices are correct, tick \"I confirm the low prices\" and apply again.";
                return null;
            }
            await Db.SaveChangesAsync(HttpContext.RequestAborted);
            var tr = CultureInfo.GetCultureInfo("tr-TR");
            var message = $"Bulk operation applied: {plan.AffectedProduct.ToString("N0", tr)} products";
            if (plan.AffectedVariant > 0) message += $", {plan.AffectedVariant.ToString("N0", tr)} variants";
            if (plan.Skipped.Count > 0) message += $"; {plan.Skipped.Count.ToString("N0", tr)} products skipped by rule";
            return message + ".";
        }, async () =>
        {
            await ViewUploadAsync();
            await PreviewAsync();
            return Page();
        }, after: () => Redirect(Selection.Address())); // publish/unpublish writes 301s; the map refreshes itself after the commit
    }

    async Task PreviewAsync()
    {
        if (!ModelState.IsValid)
        {
            Error ??= "A form value could not be read; choose the operation again.";
            return;
        }
        try
        {
            var (plan, error) = await BulkOperation.ScheduleAsync(Db, Selection, Operation, HttpContext.RequestAborted);
            Plan = plan;
            if (error is not null)
            {
                Error ??= error;
                if (HttpMethods.IsGet(Request.Method)) Response.StatusCode = StatusCodes.Status400BadRequest;
            }
        }
        finally
        {
            Db.ChangeTracker.Clear(); // preview never writes
        }
    }

    async Task ViewUploadAsync()
    {
        Selection = BulkSelection.Read(Request.Query);
        if (Selection.Var)
        {
            var q = Selection.Products(Db).AsNoTracking();
            SelectedCount = await q.CountAsync();
            if (!Selection.IsFilter)
                SelectedNames = await q.OrderBy(u => u.Slug).Select(u => u.Name).Take(8).ToListAsync();
        }
        else if (Selection.Error is not null) Error ??= Selection.Error;

        Categories = await ProductListModel.CategoryOptionsAsync(Db);
        ColorGroups = (await Db.ColorGroups.AsNoTracking().OrderBy(g => g.Order).ThenBy(g => g.Name)
                .Select(g => new { g.Id, g.Name, g.Active, Color = g.Colors.Count(r => r.Active) }).ToListAsync())
            .Select(g => (g.Id, g.Name, g.Active, g.Color)).ToList();
    }

    /// <summary>Address the apply form posts to: the preview address (selection and operation in the query string).</summary>
    public string ApplyAddress() =>
        Selection.Address() + (Selection.Var ? "&" : "?") + string.Join("&", Operation.Parameters()
            .Select(p => Uri.EscapeDataString(p.Key) + "=" + Uri.EscapeDataString(p.Value)));

    /// <summary>Product list address for changing the selection (with the same filter for a filter selection).</summary>
    public string ListAddress() =>
        "/admin/products" + (Selection.IsFilter ? new QueryBuilder(Selection.Filter.Parameters()).ToQueryString().ToString() : "");

    /// <summary>Readable description of a filter selection (selection card).</summary>
    public string FilterText()
    {
        var f = Selection.Filter;
        var parts = new List<string>();
        if (f.Q is not null) parts.Add($"search \"{f.Q}\"");
        if (f.Category is { } k) parts.Add("category " + (Categories.FirstOrDefault(x => x.Id == k)?.Label ?? "?"));
        if (f.Status is not null) parts.Add(f.Status switch { "published" => "published", "temporary" => "temporary", _ => "inactive" });
        if (f.Sales is { } s) parts.Add(BulkOperation.SalesLabel(s).ToLower(CultureInfo.GetCultureInfo("tr-TR")));
        if (f.Shipping is { } kg) parts.Add(BulkOperation.ShippingLabel(kg).ToLower(CultureInfo.GetCultureInfo("tr-TR")));
        if (f.Stock is { } st) parts.Add("stock: " + ProductListModel.StockLabel(st).ToLower(CultureInfo.GetCultureInfo("tr-TR")));
        if (f.Imageless) parts.Add("without images");
        if (f.Undescribed) parts.Add("without description");
        if (f.ReadyNot) parts.Add("not ready to publish");
        if (f.Manual) parts.Add("manually added");
        return parts.Count == 0 ? "all products (no filter)" : string.Join(", ", parts);
    }
}
