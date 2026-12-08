using System.Data.Common;
using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using CommerceBackend.Web.Data;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace CommerceBackend.Tests.Infrastructure;

/// <summary>Helpers for the bulk operation and CSV screen tests: reading the page and sending forms.</summary>
static partial class BulkPage
{
    [GeneratedRegex("name=\"Fingerprint\" value=\"([0-9a-f]+)\"")]
    private static partial Regex FingerprintPattern();

    [GeneratedRegex("<form\\b[^>]*class=\"p-bulk-apply\"[^>]*>", RegexOptions.Singleline)]
    private static partial Regex ApplyForm();

    [GeneratedRegex("action=\"([^\"]*)\"")]
    private static partial Regex Action();

    [GeneratedRegex("<tr data-product=\"(\\d+)\">.*?<span class=\"p-old\">(.*?)</span>.*?data-new>(.*?)</span>", RegexOptions.Singleline)]
    private static partial Regex RowPattern();

    public static string Fingerprint(string html) =>
        FingerprintPattern().Match(html) is { Success: true } m ? m.Groups[1].Value : throw new InvalidOperationException("No apply form (Fingerprint) on the page.");

    public static bool ApplicationVar(string html) => ApplyForm().IsMatch(html);

    /// <summary>The label of the apply form (to check attributes such as data-confirmation-write).</summary>
    public static string ApplicationLabel(string html) => ApplyForm().Match(html).Value;

    /// <summary>Rows of the preview table: product, old, new (visible text).</summary>
    public static List<(int ProductId, string Old, string New)> Rows(string html) =>
        RowPattern().Matches(html).Select(m => (int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture),
            WebUtility.HtmlDecode(m.Groups[2].Value), WebUtility.HtmlDecode(m.Groups[3].Value))).ToList();

    public static async Task<(HttpResponseMessage R, string Html)> OpenAsync(HttpClient c, string address)
    {
        var r = await c.GetAsync(address);
        return (r, await r.Content.ReadAsStringAsync());
    }

    /// <summary>Sends the apply form on the preview page (with the form's address, token and fingerprint).</summary>
    public static Task<HttpResponseMessage> ApplyAsync(HttpClient c, string preview, string? confirmation = null, bool lowPrice = false, string? fingerprint = null)
    {
        var label = ApplyForm().Match(preview);
        Assert.True(label.Success, "No apply form in the preview.");
        var address = WebUtility.HtmlDecode(Action().Match(label.Value).Groups[1].Value);
        var fields = new List<KeyValuePair<string, string>>
        {
            new("__RequestVerificationToken", Panel.Token(preview)),
            new("Fingerprint", fingerprint ?? Fingerprint(preview)),
        };
        if (confirmation is not null) fields.Add(new("Confirmation", confirmation));
        if (lowPrice) fields.Add(new("LowPriceConfirmation", "true"));
        return c.PostAsync(address, new FormUrlEncodedContent(fields));
    }

    public static string Address(string selection, string operation) => $"/admin/bulk?{selection}&{operation}";

    public static string Selected(params int[] ids) => "scope=selected&" + string.Join("&", ids.Select(i => "id=" + i.ToString(CultureInfo.InvariantCulture)));
}

/// <summary>Counts started and committed database transactions (to check "ends in a single database transaction").</summary>
sealed class OperationCounter : DbTransactionInterceptor
{
    public int Starting;
    public int Confirmed;

    public override DbTransaction TransactionStarted(DbConnection connection, TransactionEndEventData eventData, DbTransaction result)
    {
        Interlocked.Increment(ref Starting);
        return result;
    }

    public override ValueTask<DbTransaction> TransactionStartedAsync(DbConnection connection, TransactionEndEventData eventData, DbTransaction result,
        CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref Starting);
        return ValueTask.FromResult(result);
    }

    public override void TransactionCommitted(DbTransaction transaction, TransactionEndEventData eventData) => Interlocked.Increment(ref Confirmed);

    public override Task TransactionCommittedAsync(DbTransaction transaction, TransactionEndEventData eventData, CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref Confirmed);
        return Task.CompletedTask;
    }
}

/// <summary>
/// In-memory SQLite without a server for volume tests (with a transaction counter attached). Upload: data close to the import seed
/// (2042 products, 7745 variants, 13 categories); product i "Volume Product {i}", variant stock code "S{i}-{j}", price 1000 + i + j.
/// </summary>
sealed class VolumeDb : IDisposable, IDbContextFactory<CommerceDb>
{
    readonly SqliteConnection connection = new("Data Source=:memory:");
    readonly DbContextOptions<CommerceDb> option;
    public OperationCounter Operations { get; } = new();

    public VolumeDb()
    {
        connection.Open();
        option = new DbContextOptionsBuilder<CommerceDb>().UseSqlite(connection).AddInterceptors(Operations).Options;
        using var db = New();
        db.Database.Migrate();
    }

    public CommerceDb New() => new(option);

    public CommerceDb CreateDbContext() => New();

    public void Upload(int product, int variant)
    {
        using var _ = OperationPerformer.System("volume-test");
        using var db = New();
        var categories = Enumerable.Range(1, 13).Select(i => new Category { Slug = $"category-{i}", Name = $"Category {i}", Order = i }).ToList();
        db.Categories.AddRange(categories);
        db.SaveChanges();
        var most = variant - product * 3;
        for (var part = 0; part < product; part += 250)
        {
            using var d = New();
            for (var i = part; i < Math.Min(product, part + 250); i++)
            {
                var u = new Product { Slug = $"volume-product-{i:D4}", Name = $"Volume Product {i}", ManufacturerCode = $"HCM {i}", Active = i % 5 != 0 };
                u.Categories.Add(new ProductCategory { CategoryId = categories[i % 13].Id, Primary = true });
                u.Images.Add(new ProductImage { Path = $"/img/h{i}.webp" });
                for (var j = 0; j < (i < most ? 4 : 3); j++)
                    u.Variants.Add(new ProductVariant { Name = $"V{j}", StockCode = $"S{i}-{j}", GrossPrice = 1000 + i + j, VatRate = 10, Order = j });
                d.Products.Add(u);
            }
            d.SaveChanges();
        }
    }

    public void Dispose() => connection.Dispose();
}
