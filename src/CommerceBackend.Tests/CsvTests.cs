using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.RegularExpressions;
using CommerceBackend.Tests.Infrastructure;
using CommerceBackend.Web.Shared;
using CommerceBackend.Web.Pages.Admin.Products;
using CommerceBackend.Web.Data;
using Microsoft.EntityFrameworkCore;

namespace CommerceBackend.Tests;

/// <summary>
/// Price and stock CSV: semicolon, BOM and Turkish decimal comma are read; if any row is unmatched, duplicated or invalid,
/// no row is written and an error report is offered; exporting and importing untouched produces zero changes; import is a
/// single database operation.
/// Seed: 10 temporary products, one variant each, empty stock code (matched by variant id).
/// </summary>
public partial class CsvTests
{
    static readonly byte[] Bom = [0xEF, 0xBB, 0xBF];

    static async Task<HttpClient> ContentAsync(CommerceFactory f)
    {
        await Panel.StaffAddAsync(f, "content@example.com", Panel.Password, AppRoles.Content);
        return await Panel.LogInAsync(f, "content@example.com");
    }

    static async Task<byte[]> DownloadAsync(HttpClient c, string query = "")
    {
        var r = await c.GetAsync("/admin/products/csv?handler=Download" + query);
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.Equal("text/csv", r.Content.Headers.ContentType?.MediaType);
        Assert.Matches("^commerce-variants-\\d{8}-\\d{4}\\.csv$", r.Content.Headers.ContentDisposition?.FileNameStar ?? r.Content.Headers.ContentDisposition?.FileName?.Trim('"'));
        return await r.Content.ReadAsByteArrayAsync();
    }

    static async Task<(HttpResponseMessage R, string Html)> PreviewAsync(HttpClient c, byte[] file, string name = "prices.csv")
    {
        var startup = await c.GetStringAsync("/admin/products/csv");
        using var form = new MultipartFormDataContent();
        form.Add(new StringContent(Panel.Token(startup)), "__RequestVerificationToken");
        var content = new ByteArrayContent(file);
        content.Headers.ContentType = new MediaTypeHeaderValue("text/csv");
        form.Add(content, "UploadedFile", name);
        var r = await c.PostAsync("/admin/products/csv?handler=Preview", form);
        return (r, await r.Content.ReadAsStringAsync());
    }

    [GeneratedRegex("name=\"(Upload|FileName|Fingerprint)\" value=\"([^\"]*)\"")]
    private static partial Regex HiddenField();

    static Dictionary<string, string> Hidden(string html) =>
        HiddenField().Matches(html).GroupBy(m => m.Groups[1].Value).ToDictionary(g => g.Key, g => WebUtility.HtmlDecode(g.First().Groups[2].Value));

    /// <summary>Submits the import form of the preview (hidden file content and fingerprint).</summary>
    static Task<HttpResponseMessage> ApplyAsync(HttpClient c, string preview, bool lowPrice = false)
    {
        var g = Hidden(preview);
        var fields = new List<KeyValuePair<string, string>>
        {
            new("__RequestVerificationToken", Panel.Token(preview)),
            new("Upload", g["Upload"]),
            new("FileName", g["FileName"]),
            new("Fingerprint", g.GetValueOrDefault("Fingerprint", "")),
        };
        if (lowPrice) fields.Add(new("LowPriceConfirmation", "true"));
        return c.PostAsync("/admin/products/csv", new FormUrlEncodedContent(fields));
    }

    static string Text(byte[] file)
    {
        Assert.Equal(Bom, file[..3]);
        return Encoding.UTF8.GetString(file, 3, file.Length - 3);
    }

    static byte[] UploadedFile(string text) => [.. Bom, .. Encoding.UTF8.GetBytes(text)];

    /// <summary>Changes one cell of one row in an exported file (the row is found by VariantId).</summary>
    static string Change(string text, int variantId, string column, string value)
    {
        var rows = text.Split("\r\n").ToList();
        var title = rows[0].Split(';');
        var i = Array.IndexOf(title, column);
        var no = rows.FindIndex(s => s.StartsWith(variantId.ToString(CultureInfo.InvariantCulture) + ";", StringComparison.Ordinal));
        var cells = rows[no].Split(';');
        cells[i] = value;
        rows[no] = string.Join(';', cells);
        return string.Join("\r\n", rows);
    }

    static Dictionary<int, (decimal Price, decimal Vat, int? Quantity, StockStatus Status, int? Deadline, bool Active)> Variants(CommerceFactory f)
    {
        using var db = f.Db();
        return db.Variants.AsNoTracking().ToDictionary(v => v.Id, v => (v.GrossPrice, v.VatRate, v.StockCount, v.StockStatus, v.DeadlineDay, v.Active));
    }

    /// <summary>Version stamps of the variants: the stamp of every written row advances.</summary>
    static Dictionary<int, DateTime> Stamps(CommerceFactory f)
    {
        using var db = f.Db();
        return db.Variants.AsNoTracking().ToDictionary(v => v.Id, v => v.UpdateDate);
    }

    static int VariantId(CommerceFactory f, string productSlug)
    {
        using var db = f.Db();
        return db.Variants.AsNoTracking().Single(v => v.Product.Slug == productSlug).Id;
    }

    [Fact]
    public async Task Export_uses_semicolon_BOM_Turkish_decimal_and_the_list_filter()
    {
        using var f = Panel.Factory();
        var c = await ContentAsync(f);
        var text = Text(await DownloadAsync(c));
        var rows = text.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal("VariantId;ManufacturerCode;StockCode;ProductName;VariantName;GrossPrice;VatRate;StockCount;StockStatus;DeadlineDay;Active", rows[0]);
        Assert.Equal(11, rows.Length);
        var aster = VariantId(f, "aster-executive-bundle");
        Assert.Contains($"{aster};;;Aster Executive Bundle;Standard;520000,00;10;;Made to order;;Yes", rows);

        // Filter: the same as the product list (search + category).
        var chair = Text(await DownloadAsync(c, "&q=mesh")).Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(4, chair.Length); // title + 3 mesh chair
        var page = await c.GetStringAsync("/admin/products/csv?q=mesh");
        Assert.Contains("Download CSV: 3 products, 3 variants", page);
        Assert.DoesNotContain("Draft", page);
    }

    [Fact]
    public async Task Exporting_and_importing_untouched_produces_zero_changes()
    {
        using var f = Panel.Factory();
        var c = await ContentAsync(f);
        var before = Variants(f);
        var stamps = Stamps(f);
        var file = await DownloadAsync(c);

        var (r, html) = await PreviewAsync(c, file);
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.Contains("No changed cells", html);
        Assert.DoesNotContain("p-bulk-apply", html);

        // Even resubmitting the form cannot write anything.
        r = await c.PostAsync("/admin/products/csv", new FormUrlEncodedContent(
        [
            new("__RequestVerificationToken", Panel.Token(html)), new("Upload", Convert.ToBase64String(file)), new("FileName", "x.csv"), new("Fingerprint", ""),
        ]));
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        Assert.Equal(before, Variants(f));
        Assert.Equal(stamps, Stamps(f)); // the stamps did not advance: nothing was written
    }

    [Fact]
    public async Task Turkish_decimal_and_BOM_are_read_and_only_changed_cells_are_written()
    {
        using var f = Panel.Factory();
        var c = await ContentAsync(f);
        var before = Variants(f);
        int aster = VariantId(f, "aster-executive-bundle"), alma = VariantId(f, "alma-upholstered-manager-chair");
        var text = Text(await DownloadAsync(c));
        text = Change(text, aster, "GrossPrice", "\"620.500,50\""); // thousands dot + decimal comma, quoted cell
        text = Change(text, aster, "StockCount", "4");
        text = Change(text, alma, "StockStatus", "SoldOut");
        text = Change(text, alma, "DeadlineDay", "45");

        var (r, html) = await PreviewAsync(c, UploadedFile(text), "july.csv");
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.Contains("Changed cells (4)", html);
        Assert.Contains("₺620.500,50", html);
        Assert.Equal(before, Variants(f)); // the preview writes nothing

        r = await ApplyAsync(c, html);
        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
        Assert.Equal("/admin/products/csv", Panel.Path(r));
        Assert.Contains("CSV imported: 4 cells changed in 2 variants (2 products).", await c.GetStringAsync("/admin/products/csv"));

        var after = Variants(f);
        Assert.Equal(620_500.50m, after[aster].Price);
        Assert.Equal(4, after[aster].Quantity);
        Assert.Equal((StockStatus.SoldOut, (int?)45, true), (after[alma].Status, after[alma].Deadline, after[alma].Active));
        foreach (var (id, v) in before.Where(x => x.Key != aster && x.Key != alma)) Assert.Equal(v, after[id]);
        Assert.Equal(before[aster] with { Price = 620_500.50m, Quantity = 4 }, after[aster]); // the other fields are unchanged
    }

    [Fact]
    public async Task Unmatched_duplicate_or_invalid_rows_block_the_whole_import_and_a_report_is_offered()
    {
        using var f = Panel.Factory();
        var c = await ContentAsync(f);
        var before = Variants(f);
        int aster = VariantId(f, "aster-executive-bundle"), ostra = VariantId(f, "ostra-executive-bundle");
        var text =
            "VariantId;GrossPrice;VatRate\r\n" +
            $"{aster};700000;10\r\n" +       // valid change
            "999999;100;10\r\n" +             // unmatched
            $"{ostra};1.000,00;10\r\n" +
            $"{ostra};2.000,00;10\r\n" +      // duplicate
            $"{aster + 0};abc;10\r\n";        // duplicate and invalid

        var (r, html) = await PreviewAsync(c, UploadedFile(text));
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.Contains("Nothing will be written.", html);
        Assert.Contains("unmatched row", html);
        Assert.Contains("Duplicate row: the same variant is also on row 4.", html);
        Assert.DoesNotContain("p-bulk-apply", html);

        // Nothing is written even if the form is submitted by hand.
        r = await ApplyAsync(c, html);
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        Assert.Equal(before, Variants(f));

        // Error report: same format (BOM, semicolon), with row numbers.
        var g = Hidden(html);
        r = await c.PostAsync("/admin/products/csv?handler=Report", new FormUrlEncodedContent(
        [
            new("__RequestVerificationToken", Panel.Token(html)), new("Upload", g["Upload"]), new("FileName", g["FileName"]),
        ]));
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        var report = Text(await r.Content.ReadAsByteArrayAsync()).Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal("Row;StockCodeOrVariantId;Issue", report[0]);
        Assert.Contains(report, x => x.StartsWith("3;999999;", StringComparison.Ordinal));
        Assert.Contains(report, x => x.StartsWith("5;" + ostra + ";Duplicate row", StringComparison.Ordinal));
        Assert.Contains(report, x => x.StartsWith("6;" + aster + ";", StringComparison.Ordinal));
        Assert.Matches("^prices-error-report-\\d{8}-\\d{4}\\.csv$", r.Content.Headers.ContentDisposition?.FileNameStar ?? "");
    }

    [Fact]
    public async Task Matches_by_stock_code_and_refuses_id_mismatch_or_a_change_that_fails_a_published_product()
    {
        using var f = Panel.Factory();
        var c = await ContentAsync(f);
        int aster = VariantId(f, "aster-executive-bundle"), ostra = VariantId(f, "ostra-executive-bundle");
        using (OperationPerformer.System("test"))
        using (var db = f.Db())
        {
            db.Variants.Single(x => x.Id == aster).StockCode = "PDM-01";
            db.Variants.Single(x => x.Id == ostra).StockCode = "-MLN";
            db.Products.Single(x => x.Slug == "ostra-executive-bundle").Temporary = false; // published
            db.SaveChanges();
        }
        var before = Variants(f);

        // On export a code starting with "-" gets a ' so it is not treated as a formula; import drops it again.
        var export = Text(await DownloadAsync(c));
        Assert.Contains(";'-MLN;", export);
        var (_, html) = await PreviewAsync(c, UploadedFile(Change(export, ostra, "DeadlineDay", "30")));
        Assert.Contains("Changed cells (1)", html);

        // Match by stock code, without a VariantId column.
        (_, html) = await PreviewAsync(c, UploadedFile("StockCode;GrossPrice\r\nPDM-01;640000\r\n"));
        Assert.Contains("Changed cells (1)", html);

        // An error if the code and the id point to different variants.
        (_, html) = await PreviewAsync(c, UploadedFile($"VariantId;StockCode;GrossPrice\r\n{ostra};PDM-01;640000\r\n"));
        Assert.Contains("point to different variants", html);

        // Making the only variant of a published product inactive fails the publication check: not written.
        (_, html) = await PreviewAsync(c, UploadedFile("StockCode;Active\r\n'-MLN;No\r\nPDM-01;Yes\r\n"));
        Assert.Contains("fail the publication check", html);
        Assert.DoesNotContain("p-bulk-apply", html);
        Assert.Equal(before, Variants(f));
    }

    [Fact]
    public async Task Low_price_is_not_written_without_confirmation_and_is_written_with_it()
    {
        using var f = Panel.Factory();
        var c = await ContentAsync(f);
        int aster;
        using (OperationPerformer.System("test"))
        using (var db = f.Db())
        {
            var u = db.Products.Include(x => x.Variants).Single(x => x.Slug == "aster-executive-bundle");
            u.Variants.Add(new ProductVariant { Name = "Large", GrossPrice = 700_000m, VatRate = 10, Order = 2 });
            u.Variants.Add(new ProductVariant { Name = "Small", GrossPrice = 600_000m, VatRate = 10, Order = 3 });
            db.SaveChanges();
            aster = u.Variants.Single(v => v.Name == "Standard").Id;
        }

        var (_, html) = await PreviewAsync(c, UploadedFile($"VariantId;GrossPrice\r\n{aster};2.024,00\r\n"));
        Assert.Contains("Low price warning", html);
        var r = await ApplyAsync(c, html);
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        Assert.Equal(520_000m, Variants(f)[aster].Price);

        r = await ApplyAsync(c, html, lowPrice: true);
        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
        Assert.Equal(2_024m, Variants(f)[aster].Price);
    }

    [Fact]
    public async Task Nothing_is_written_if_a_variant_changes_after_the_preview()
    {
        using var f = Panel.Factory();
        var c = await ContentAsync(f);
        var aster = VariantId(f, "aster-executive-bundle");
        var (_, html) = await PreviewAsync(c, UploadedFile($"VariantId;GrossPrice\r\n{aster};620000\r\n"));
        using (OperationPerformer.System("other-staff"))
        using (var db = f.Db())
        {
            db.Variants.Single(x => x.Id == aster).GrossPrice = 618_000m;
            db.SaveChanges();
        }
        var r = await ApplyAsync(c, html);
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        Assert.Contains("These variants changed after the preview", await r.Content.ReadAsStringAsync());
        Assert.Equal(618_000m, Variants(f)[aster].Price);
    }

    [Fact]
    public async Task File_level_errors_give_readable_messages()
    {
        using var t = new TestDb();
        t.ProductAdd();
        using var db = t.New();
        async Task<string> Error(byte[] b) => Assert.Single((await ProductCsv.ScheduleAsync(db, b)).Errors).Issue;

        Assert.Contains("semicolon", await Error(UploadedFile("VariantId,GrossPrice\r\n1,100\r\n")));
        Assert.Contains("no StockCode or VariantId column", await Error(UploadedFile("Price;Active\r\n100;Yes\r\n")));
        Assert.Contains("no writable column", await Error(UploadedFile("VariantId;ProductName\r\n1;x\r\n")));
        Assert.Contains("appears twice", await Error(UploadedFile("VariantId;GrossPrice;Gross Price\r\n1;1;1\r\n")));
        Assert.Contains("UTF-16", await Error([0xFF, 0xFE, 0x41, 0x00]));
        Assert.Contains("quote", await Error(UploadedFile("VariantId;GrossPrice\r\n1;\"100\r\n")));
        Assert.Contains("empty", await Error(UploadedFile("\r\n\r\n")));

        // A Turkish Windows (1254) file without a BOM is read too.
        var v = db.Variants.Single();
        System.Text.Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var plan = await ProductCsv.ScheduleAsync(db, Encoding.GetEncoding(1254).GetBytes($"VariantId;StockStatus\r\n{v.Id};SoldOut\r\n"));
        Assert.Empty(plan.Errors);
        Assert.Equal("Sold out", Assert.Single(plan.Changes).New);
        db.ChangeTracker.Clear();
    }

    [Fact]
    public void Parser_reads_quoted_cells_semicolons_and_line_ends()
    {
        var rows = ProductCsv.Parse("a;\"b;c\";\"d \"\"e\"\"\"\r\n\"many\nlines\";;last\n", out var error);
        Assert.Null(error);
        Assert.Equal(2, rows.Count);
        Assert.Equal(new[] { "a", "b;c", "d \"e\"" }, rows[0].Cells);
        Assert.Equal(new[] { "many\nlines", "", "last" }, rows[1].Cells);
        Assert.Equal((1, 2), (rows[0].No, rows[1].No));
        Assert.Equal("grossprice", ProductCsv.Normal(" Gross_Price "));
        Assert.Equal("stockcode", ProductCsv.Normal("STOCK CODE"));
        Assert.Equal("vatrate", ProductCsv.Normal("VAT Rate"));
    }

    [Fact]
    public async Task Volume_of_7745_variants_exported_and_imported_untouched_gives_zero_changes()
    {
        using var t = new VolumeDb();
        t.Upload(2042, 7745);
        using var db = t.New();
        var (content, rowCount) = await ProductCsv.ExportAsync(db, new ProductFilter());
        Assert.Equal(7745, rowCount);
        Assert.True(content.Length < CsvModel.MaxFileSize, $"{content.Length} byte");

        var plan = await ProductCsv.ScheduleAsync(db, content);
        Assert.Empty(plan.Errors);
        Assert.Equal((7745, 7745, 0), (plan.ReadRow, plan.MatchingRow, plan.Changes.Count));
        Assert.False(db.ChangeTracker.HasChanges());

        // Change all VAT rates: 7745 cells, one operation.
        var text = Encoding.UTF8.GetString(content, 3, content.Length - 3).Replace(";10;;In stock;", ";20;;In stock;", StringComparison.Ordinal);
        plan = await ProductCsv.ScheduleAsync(db, UploadedFile(text));
        Assert.Empty(plan.Errors);
        Assert.Equal((7745, 2042), (plan.ChangedVariant, plan.ChangedProduct));
        var starting = t.Operations.Starting;
        await using (var operation = await db.Database.BeginTransactionAsync())
        using (OperationPerformer.System("test"))
        {
            Assert.Equal(plan.Fingerprint, ChangeFingerprintRepeat(db));
            await db.SaveChangesAsync();
            await operation.CommitAsync();
        }
        Assert.Equal(1, t.Operations.Starting - starting);
        using var read = t.New();
        Assert.Equal(7745, read.Variants.Count(v => v.VatRate == 20));
    }

    static string ChangeFingerprintRepeat(CommerceDb db) => CommerceBackend.Web.Pages.Admin.ChangeFingerprint.Calculate(db);
}
