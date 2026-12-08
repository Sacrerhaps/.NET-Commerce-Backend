using System.Globalization;
using System.Text;
using CommerceBackend.Web.Shared;
using CommerceBackend.Web.Data;
using Microsoft.EntityFrameworkCore;

namespace CommerceBackend.Web.Pages.Admin.Products;

/// <summary>One cell that will change on import: file row, variant, field, old and new value.</summary>
public sealed record CsvChange(int Row, int VariantId, int ProductId, string Product, string Variant, string Field, string Old, string New);

/// <summary>A problem that blocks the import. Row 0 means the file itself (encoding, header).</summary>
public sealed record CsvError(int Row, string? Key, string Issue);

/// <summary>Import preview. If Errors is not empty, no row is written.</summary>
public sealed class CsvPlan
{
    public int ReadRow { get; init; }
    public int MatchingRow { get; init; }
    public int ChangedVariant { get; init; }
    public int ChangedProduct { get; init; }
    public required IReadOnlyList<CsvChange> Changes { get; init; }
    public required IReadOnlyList<CsvError> Errors { get; init; }
    public required IReadOnlyList<string> IgnoredColumns { get; init; }
    public required IReadOnlyList<string> LowPrices { get; init; }
    /// <summary>Fingerprint of the pending changes (same mechanism as BulkOperation: ChangeFingerprint); empty if there are errors.</summary>
    public string Fingerprint { get; init; } = "";

    public bool Faulty => Errors.Count > 0;
    public bool Empty => Changes.Count == 0;
}

/// <summary>
/// CSV export and import of variants. Format (Turkish Excel compatible): semicolon separator, UTF-8 BOM, CRLF line ends,
/// decimal comma ("1234,56"; "1.234,56" is also accepted when reading). Columns: VariantId; ManufacturerCode; StockCode;
/// ProductName; VariantName; GrossPrice; VatRate; StockCount; StockStatus; DeadlineDay; Active. VariantId is in the file
/// to match variants that have no stock code.
/// Import:
///   - Rows match by stock code, or by variant id when the stock code is empty. If both are filled they must point to the same variant.
///   - Only GrossPrice, VatRate, StockCount, StockStatus, DeadlineDay and Active are written (columns missing from the file
///     are left alone). Name and code columns are informational.
///   - If any row is unmatched, duplicated (two rows for one variant), unreadable, or would make a published product fail
///     the publication check, no row is written and an error report can be downloaded.
///   - A file exported and uploaded untouched produces zero changes (values are written in the form they are read).
/// </summary>
public static class ProductCsv
{
    public const char Separator = ';';
    public const int MaxRows = 20_000;

    public static readonly string[] Columns =
        ["VariantId", "ManufacturerCode", "StockCode", "ProductName", "VariantName", "GrossPrice", "VatRate", "StockCount", "StockStatus", "DeadlineDay", "Active"];

    /// <summary>Writable columns (by normalized name).</summary>
    static readonly string[] Writable = ["grossprice", "vatrate", "stockcount", "stockstatus", "deadlineday", "active"];
    /// <summary>Informational columns: read but never written.</summary>
    static readonly string[] Info = ["manufacturercode", "productname", "variantname"];

    static readonly CultureInfo Tr = CultureInfo.GetCultureInfo("tr-TR");
    static readonly UTF8Encoding Utf8Bom = new(encoderShouldEmitUTF8Identifier: true);
    static readonly UTF8Encoding Utf8Strict = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    static ProductCsv() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    // ---- Export ----

    /// <summary>All variants of the products matching the filter, ordered by product slug, then variant order.</summary>
    public static async Task<(byte[] Content, int Row)> ExportAsync(CommerceDb db, ProductFilter filter, CancellationToken ct = default)
    {
        var products = filter.Apply(db.Products.AsNoTracking()).Select(u => u.Id);
        var rows = await db.Variants.AsNoTracking()
            .Where(v => products.Contains(v.ProductId))
            .OrderBy(v => v.Product.Slug).ThenBy(v => v.ProductId).ThenBy(v => v.Order).ThenBy(v => v.Id)
            .Select(v => new
            {
                v.Id, v.Product.ManufacturerCode, v.StockCode, ProductName = v.Product.Name, v.Name, v.GrossPrice, v.VatRate, v.StockCount, v.StockStatus,
                v.DeadlineDay, v.Active,
            })
            .ToListAsync(ct);

        var sb = new StringBuilder();
        RowWrite(sb, Columns);
        foreach (var v in rows)
            RowWrite(sb,
            [
                v.Id.ToString(CultureInfo.InvariantCulture), Text(v.ManufacturerCode), Text(v.StockCode), Text(v.ProductName), Text(v.Name),
                Amount(v.GrossPrice), AmountText.Ratio(v.VatRate), v.StockCount?.ToString(CultureInfo.InvariantCulture) ?? "",
                StockLabel(v.StockStatus), v.DeadlineDay?.ToString(CultureInfo.InvariantCulture) ?? "", v.Active ? "Yes" : "No",
            ]);
        return (Utf8Bom.GetPreamble().Concat(Utf8Bom.GetBytes(sb.ToString())).ToArray(), rows.Count);
    }

    public static string FileName(string on, DateTime utc) =>
        $"{on}-{Clock.TurkeyClock(utc).ToString("yyyyMMdd-HHmm", CultureInfo.InvariantCulture)}.csv";

    /// <summary>"1234,56": no thousands separator; Excel reads it as a number and import converts it back to the same value.</summary>
    static string Amount(decimal d) => d.ToString("0.00", Tr);

    /// <summary>Stock status uses its panel label in the file; the enum name is also accepted when reading.</summary>
    static string StockLabel(StockStatus d) => ProductListModel.StockLabel(d);

    /// <summary>
    /// Text cell. A value starting with =, +, -, @ is treated as a formula by Excel (CSV formula injection), so a ' is prefixed.
    /// Name and code columns are never written back, so this causes no difference on import; for stock codes the leading ' is dropped when reading.
    /// </summary>
    static string Text(string? s) => s is { Length: > 0 } && s[0] is '=' or '+' or '-' or '@' or '\t' or '\r' ? "'" + s : s ?? "";

    static void RowWrite(StringBuilder sb, IReadOnlyList<string> cells)
    {
        for (var i = 0; i < cells.Count; i++)
        {
            if (i > 0) sb.Append(Separator);
            var h = cells[i];
            if (h.IndexOfAny([Separator, '"', '\r', '\n']) >= 0) sb.Append('"').Append(h.Replace("\"", "\"\"", StringComparison.Ordinal)).Append('"');
            else sb.Append(h);
        }
        sb.Append("\r\n");
    }

    // ---- Reading ----

    /// <summary>Decodes bytes: UTF-8 with BOM or valid UTF-8, otherwise Turkish Windows (1254; old Excel "CSV").</summary>
    static string? Resolve(byte[] b, out string? error)
    {
        error = null;
        if (b.Length >= 3 && b[0] == 0xEF && b[1] == 0xBB && b[2] == 0xBF)
        {
            try
            {
                return Utf8Strict.GetString(b, 3, b.Length - 3);
            }
            catch (DecoderFallbackException)
            {
                error = "The file is marked as UTF-8 but contains unreadable characters. Save it again as “CSV UTF-8” in Excel.";
                return null;
            }
        }
        if (b.Length >= 2 && ((b[0] == 0xFF && b[1] == 0xFE) || (b[0] == 0xFE && b[1] == 0xFF)))
        {
            error = "The file is UTF-16 (Excel “Unicode text”). Save it as “CSV UTF-8 (comma delimited)” in Excel.";
            return null;
        }
        try
        {
            return Utf8Strict.GetString(b);
        }
        catch (DecoderFallbackException)
        {
            return Encoding.GetEncoding(1254).GetString(b);
        }
    }

    /// <summary>RFC 4180 style parsing: a quoted cell may contain the separator, line ends and "" (a quote). Row numbers start at 1.</summary>
    internal static List<(int No, List<string> Cells)> Parse(string text, out string? error)
    {
        error = null;
        var rows = new List<(int, List<string>)>();
        var cells = new List<string>();
        var h = new StringBuilder();
        bool quote = false, cellStarted = false;
        int no = 1, start = 1;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (quote)
            {
                if (c == '"')
                {
                    if (i + 1 < text.Length && text[i + 1] == '"')
                    {
                        h.Append('"');
                        i++;
                    }
                    else quote = false;
                }
                else
                {
                    if (c == '\n') no++;
                    h.Append(c);
                }
                continue;
            }
            switch (c)
            {
                case '"' when h.Length == 0 && !cellStarted:
                    quote = true;
                    cellStarted = true;
                    break;
                case Separator:
                    cells.Add(h.ToString());
                    h.Clear();
                    cellStarted = false;
                    break;
                case '\r':
                    break;
                case '\n':
                    cells.Add(h.ToString());
                    h.Clear();
                    cellStarted = false;
                    rows.Add((start, cells));
                    cells = [];
                    no++;
                    start = no;
                    break;
                default:
                    h.Append(c);
                    cellStarted = true;
                    break;
            }
        }
        if (quote)
        {
            error = $"The quote opened on row {start} is never closed.";
            return [];
        }
        if (h.Length > 0 || cells.Count > 0)
        {
            cells.Add(h.ToString());
            rows.Add((start, cells));
        }
        return rows;
    }

    /// <summary>Column and label comparison: Turkish letters, letter case, spaces and punctuation are ignored (Turkish-locale folding).</summary>
    internal static string Normal(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (var c in s.Trim().ToLower(Tr))
        {
            var d = c switch { 'ı' => 'i', 'ş' => 's', 'ğ' => 'g', 'ü' => 'u', 'ö' => 'o', 'ç' => 'c', 'â' => 'a', 'î' => 'i', 'û' => 'u', _ => c };
            if (char.IsAsciiLetterOrDigit(d)) sb.Append(d);
        }
        return sb.ToString();
    }

    static StockStatus? StockRead(string s) => Normal(s) switch
    {
        "instock" => StockStatus.InStock,
        "madetoorder" or "productionenters" or "inproduction" => StockStatus.MadeToOrder,
        "soldout" => StockStatus.SoldOut,
        _ => null,
    };

    static bool? YesNo(string s) => Normal(s) switch
    {
        "yes" or "evet" or "e" or "1" or "true" or "active" or "aktif" => true,   // evet/aktif: Turkish-locale input
        "no" or "hayir" or "h" or "0" or "false" or "inactive" or "pasif" => false,
        _ => null,
    };

    /// <summary>Removes the export's formula guard (') from a stock code.</summary>
    static string StockCodeRead(string s)
    {
        var k = s.Trim();
        return k.Length > 1 && k[0] == '\'' && k[1] is '=' or '+' or '-' or '@' ? k[1..] : k;
    }

    // ---- Import ----

    /// <summary>Values read from a row (null for a column missing from the file: left alone).</summary>
    sealed class Read
    {
        public decimal? Price;
        public decimal? Vat;
        public bool StockCountVar;
        public int? StockCount;
        public StockStatus? StockStatus;
        public bool DeadlineVar;
        public int? Deadline;
        public bool? Active;
    }

    sealed record VariantInfo(int Id, int ProductId, string ProductName, string Name, string? StockCode, decimal GrossPrice, decimal VatRate,
        int? StockCount, StockStatus StockStatus, int? DeadlineDay, bool Active);

    /// <summary>
    /// Reads the file, matches it to variants, applies the changes to the tracked variants in the context and returns the preview.
    /// On errors the context is cleared and nothing changes. It does not save: the caller clears the ChangeTracker for a preview
    /// and calls SaveChanges on apply (one operation) when the fingerprint matches.
    /// </summary>
    public static async Task<CsvPlan> ScheduleAsync(CommerceDb db, byte[] content, CancellationToken ct = default)
    {
        var errors = new List<CsvError>();
        CsvPlan Faulty(string issue, IReadOnlyList<string>? none = null, int read = 0)
        {
            errors.Add(new CsvError(0, null, issue));
            return Result(read, 0, [], none ?? [], [], "");
        }
        CsvPlan Result(int read, int matching, List<CsvChange> changes, IReadOnlyList<string> none, List<string> low, string fingerprint) => new()
        {
            ReadRow = read,
            MatchingRow = matching,
            ChangedVariant = changes.Select(d => d.VariantId).Distinct().Count(),
            ChangedProduct = changes.Select(d => d.ProductId).Distinct().Count(),
            Changes = changes,
            Errors = errors.OrderBy(h => h.Row).ToList(),
            IgnoredColumns = none,
            LowPrices = low,
            Fingerprint = fingerprint,
        };

        var text = Resolve(content, out var codeError);
        if (text is null) return Faulty(codeError!);
        var rows = Parse(text, out var parsingError);
        if (parsingError is not null) return Faulty(parsingError);
        rows = rows.Where(s => s.Cells.Any(h => h.Trim().Length > 0)).ToList();
        if (rows.Count == 0) return Faulty("The file is empty.");

        // Title
        var title = rows[0].Cells.Select(Normal).ToList();
        if (title.Count == 1 && (rows[0].Cells[0].Contains(',') || rows[0].Cells[0].Contains('\t')))
            return Faulty("The separator must be a semicolon (;). Download the file from the panel and edit it in Excel, or save it in Excel " +
                          "as “CSV UTF-8”.");
        var column = new Dictionary<string, int>(StringComparer.Ordinal);
        var noneCounted = new List<string>();
        for (var i = 0; i < title.Count; i++)
        {
            var name = title[i];
            if (name.Length == 0) continue;
            if (column.ContainsKey(name)) return Faulty($"The column “{rows[0].Cells[i].Trim()}” appears twice in the header.");
            if (name is "variantid" or "stockcode" || Writable.Contains(name) || Info.Contains(name)) column[name] = i;
            else noneCounted.Add(rows[0].Cells[i].Trim());
        }
        if (!column.ContainsKey("stockcode") && !column.ContainsKey("variantid"))
            return Faulty("The file has no StockCode or VariantId column, so variants cannot be matched. The first row must contain column names.", noneCounted);
        if (!Writable.Any(column.ContainsKey))
            return Faulty("The file has no writable column (GrossPrice, VatRate, StockCount, StockStatus, DeadlineDay, Active).", noneCounted);
        var data = rows.Skip(1).ToList();
        if (data.Count > MaxRows) return Faulty($"The file can have at most {MaxRows.ToString("N0", Tr)} rows.", noneCounted, data.Count);

        // Variants: a light untracked read for matching and comparison.
        var all = await db.Variants.AsNoTracking()
            .Select(v => new VariantInfo(v.Id, v.ProductId, v.Product.Name, v.Name, v.StockCode, v.GrossPrice, v.VatRate, v.StockCount, v.StockStatus,
                v.DeadlineDay, v.Active))
            .ToListAsync(ct);
        var byId = all.ToDictionary(v => v.Id);
        var byCode = all.Where(v => v.StockCode is { Length: > 0 }).ToDictionary(v => v.StockCode!, StringComparer.Ordinal);

        string Cell(List<string> h, string name) => column.TryGetValue(name, out var i) && i < h.Count ? h[i].Trim() : "";

        var match = new List<(int No, VariantInfo V, Read O, string Key)>();
        var seen = new Dictionary<int, int>(); // variant → first row
        foreach (var (no, h) in data)
        {
            if (h.Count != title.Count)
            {
                errors.Add(new CsvError(no, null, $"The column count does not match the header ({h.Count} instead of {title.Count}). A cell containing a semicolon must be quoted."));
                continue;
            }
            var code = column.ContainsKey("stockcode") ? StockCodeRead(Cell(h, "stockcode")) : "";
            var idText = Cell(h, "variantid");
            int? id = null;
            if (idText.Length > 0)
            {
                if (!int.TryParse(idText, NumberStyles.None, CultureInfo.InvariantCulture, out var x))
                {
                    errors.Add(new CsvError(no, idText, "VariantId could not be read (it must be a whole number)."));
                    continue;
                }
                id = x;
            }
            var key = code.Length > 0 ? code : idText;
            VariantInfo? v;
            if (code.Length > 0)
            {
                if (!byCode.TryGetValue(code, out v))
                {
                    errors.Add(new CsvError(no, code, "No variant has this stock code (unmatched row)."));
                    continue;
                }
                if (id is { } bu && bu != v.Id)
                {
                    errors.Add(new CsvError(no, code, $"The stock code and VariantId point to different variants ({v.Id} ≠ {bu})."));
                    continue;
                }
            }
            else if (id is { } vid)
            {
                if (!byId.TryGetValue(vid, out v))
                {
                    errors.Add(new CsvError(no, idText, "No variant has this id (unmatched row)."));
                    continue;
                }
                if (v.StockCode is { Length: > 0 } && column.ContainsKey("stockcode"))
                {
                    errors.Add(new CsvError(no, idText, $"The variant has the stock code “{v.StockCode}” but it is empty in the file. Stock codes cannot be changed through CSV."));
                    continue;
                }
            }
            else
            {
                errors.Add(new CsvError(no, null, "Both the stock code and VariantId are empty; the row cannot be matched."));
                continue;
            }

            if (seen.TryGetValue(v.Id, out var first))
            {
                errors.Add(new CsvError(no, key, $"Duplicate row: the same variant is also on row {first}."));
                continue;
            }
            seen[v.Id] = no;

            var o = new Read();
            var before = errors.Count;
            void Error(string s) => errors.Add(new CsvError(no, key, s));
            if (column.ContainsKey("grossprice"))
            {
                var s = Cell(h, "grossprice");
                if (!AmountText.TryRead(s, out var f) || f < 0 || f > 100_000_000m) Error($"GrossPrice could not be read: “{s}” (for example 12400,00 or 12.400,00).");
                else if (MoneyMath.Round(f) != f) Error($"GrossPrice allows at most two decimal places: “{s}”.");
                else o.Price = f;
            }
            if (column.ContainsKey("vatrate"))
            {
                var s = Cell(h, "vatrate");
                if (!AmountText.TryRead(s, out var k) || k < 0 || k > 100 || MoneyMath.Round(k) != k) Error($"VatRate must be between 0 and 100: “{s}”.");
                else o.Vat = k;
            }
            if (column.ContainsKey("stockcount"))
            {
                var s = Cell(h, "stockcount");
                o.StockCountVar = true;
                if (s.Length > 0)
                {
                    if (!int.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out var a)) Error($"StockCount must be empty or a whole number of zero or more: “{s}”.");
                    else o.StockCount = a;
                }
            }
            if (column.ContainsKey("stockstatus"))
            {
                var s = Cell(h, "stockstatus");
                if (StockRead(s) is { } d) o.StockStatus = d;
                else Error($"StockStatus must be “In stock”, “Made to order” or “Sold out”: “{s}”.");
            }
            if (column.ContainsKey("deadlineday"))
            {
                var s = Cell(h, "deadlineday");
                o.DeadlineVar = true;
                if (s.Length > 0)
                {
                    if (!int.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out var t) || t > 3650) Error($"DeadlineDay must be empty or between 0 and 3650: “{s}”.");
                    else o.Deadline = t;
                }
            }
            if (column.ContainsKey("active"))
            {
                var s = Cell(h, "active");
                if (YesNo(s) is { } a) o.Active = a;
                else Error($"Active must be “Yes” or “No”: “{s}”.");
            }
            if (errors.Count == before) match.Add((no, v, o, key));
        }

        if (errors.Count > 0) return Result(data.Count, match.Count, [], noneCounted, [], "");

        // Changed cells (only these appear in the preview and are written).
        var changes = new List<CsvChange>();
        var changed = new List<(int No, VariantInfo V, Read O, string Key)>();
        foreach (var x in match)
        {
            var (no, v, o, _) = x;
            var before = changes.Count;
            void Add(string field, string old, string newText) =>
                changes.Add(new CsvChange(no, v.Id, v.ProductId, v.ProductName, v.StockCode is { Length: > 0 } k ? $"{v.Name} ({k})" : v.Name, field, old, newText));
            if (o.Price is { } f && f != v.GrossPrice) Add("Price (VAT included)", MoneyMath.Show(v.GrossPrice), MoneyMath.Show(f));
            if (o.Vat is { } vat && vat != v.VatRate) Add("VAT rate", "%" + AmountText.Ratio(v.VatRate), "%" + AmountText.Ratio(vat));
            if (o.StockCountVar && o.StockCount != v.StockCount) Add("Stock count", v.StockCount?.ToString(Tr) ?? "not tracked", o.StockCount?.ToString(Tr) ?? "not tracked");
            if (o.StockStatus is { } sd && sd != v.StockStatus) Add("Stock status", StockLabel(v.StockStatus), StockLabel(sd));
            if (o.DeadlineVar && o.Deadline != v.DeadlineDay) Add("Deadline (day)", v.DeadlineDay?.ToString(Tr) ?? "—", o.Deadline?.ToString(Tr) ?? "—");
            if (o.Active is { } ak && ak != v.Active) Add("Active", v.Active ? "Yes" : "No", ak ? "Yes" : "No");
            if (changes.Count > before) changed.Add(x);
        }
        if (changed.Count == 0) return Result(data.Count, match.Count, changes, noneCounted, [], ChangeFingerprint.Calculate(db));

        // Changed products are loaded with tracking (with the child rows the publication check needs) and the values are written.
        var productIds = changed.Select(x => x.V.ProductId).Distinct().ToList();
        var products = new Dictionary<int, Product>();
        foreach (var part in productIds.Chunk(500))
            foreach (var u in await db.Products.Where(u => part.Contains(u.Id))
                         .Include(u => u.Categories).ThenInclude(k => k.Category).Include(u => u.Variants).Include(u => u.Images)
                         .AsSplitQuery().ToListAsync(ct))
                products[u.Id] = u;

        var lowPrices = new List<string>();
        foreach (var group in changed.GroupBy(x => x.V.ProductId))
        {
            var u = products[group.Key];
            var before = u.Active ? PublicationCheck.Audit(u) : null;
            var toCheck = new HashSet<ProductVariant>();
            foreach (var (_, info, o, _) in group)
            {
                var v = u.Variants.Single(x => x.Id == info.Id);
                var reactivated = o.Active == true && !v.Active;
                if (o.Price is { } f && f != v.GrossPrice) { v.GrossPrice = f; toCheck.Add(v); }
                if (o.Vat is { } k) v.VatRate = k;
                if (o.StockCountVar) v.StockCount = o.StockCount;
                if (o.StockStatus is { } sd) v.StockStatus = sd;
                if (o.DeadlineVar) v.DeadlineDay = o.Deadline;
                if (o.Active is { } a) v.Active = a;
                if (reactivated) toCheck.Add(v);
            }
            // A product whose child rows changed gets a newer version, so an open edit form cannot overwrite this change.
            u.UpdateDate = DateTime.UtcNow;

            if (before is not null && PublicationCheck.NewBlocks(before, PublicationCheck.Audit(u)) is { Count: > 0 } blocks)
                foreach (var (no, _, _, key) in group)
                    errors.Add(new CsvError(no, key, $"“{u.Name}” is published; this change would make it fail the publication check (" +
                                                         string.Join("; ", blocks.Select(e => e.Text)) + "). Unpublish the product first."));

            var actives = u.Variants.Where(v => v.Active).OrderBy(v => v.Order).ThenBy(v => v.Id).ToList();
            foreach (var d in PriceAudit.Find(actives.Select(v => (v.Name, v.GrossPrice)).ToList(),
                         actives.Select((v, i) => (v, i)).Where(x => toCheck.Contains(x.v)).Select(x => x.i)))
                lowPrices.Add($"{u.Name}: {PriceAudit.Message([d])}");
        }

        if (errors.Count > 0)
        {
            db.ChangeTracker.Clear();
            return Result(data.Count, match.Count, changes, noneCounted, lowPrices, "");
        }
        return Result(data.Count, match.Count, changes, noneCounted, lowPrices, ChangeFingerprint.Calculate(db));
    }

    /// <summary>Error report (same format: semicolon, UTF-8 BOM): Row; Key; Issue.</summary>
    public static byte[] Report(CsvPlan plan)
    {
        var sb = new StringBuilder();
        RowWrite(sb, ["Row", "StockCodeOrVariantId", "Issue"]);
        foreach (var h in plan.Errors)
            RowWrite(sb, [h.Row == 0 ? "file" : h.Row.ToString(CultureInfo.InvariantCulture), Text(h.Key), h.Issue]);
        return Utf8Bom.GetPreamble().Concat(Utf8Bom.GetBytes(sb.ToString())).ToArray();
    }
}
