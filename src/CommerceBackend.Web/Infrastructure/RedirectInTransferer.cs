using System.Text;
using CommerceBackend.Web.Data;

namespace CommerceBackend.Web.Infrastructure;

/// <summary>Result of one CSV upload.</summary>
public sealed class TransferSummary
{
    public int Added { get; set; }
    public int Updated { get; set; }
    public int Unchanged { get; set; }
    /// <summary>Extra rows mapping to the same address as a CSV row (for example one written by hand as "/U/Ada-01/"); they are made inactive.</summary>
    public int InactiveTaken { get; set; }
    public List<(int Row, string Reason)> Rejected { get; } = [];
}

/// <summary>
/// Loads the 301 map from CSV (CommerceBackend.Seed: redirect-upload; also the panel's Redirects page, CSV upload tab).
/// Format: UTF-8, header row "old_path,new_path,code,source"; a field that contains a comma goes inside double quotes.
///   old_path  old address; may also be a full address. Path and query are normalized with RedirectKey.
///   new_path  site-relative path starting with "/" (may include a query).
///   code      301 if empty; 301, 302, 307, 308.
///   source    Manual if empty; Manual, LiveScan (live-crawl), Wayback, SearchConsole (gsc), SlugChange.
/// Idempotent: if a row with the normalized key exists it is updated (reactivated if inactive, and its key is normalized too),
/// otherwise it is added. Extra rows mapping to the same address are made inactive. Everything is written in a single save.
/// </summary>
public static class RedirectInTransferer
{
    public static readonly string[] Titles = ["old_path", "new_path", "code", "source"];
    static readonly int[] AllowedCodes = [301, 302, 307, 308];

    /// <summary>Rows that passed the check, normalized.</summary>
    public sealed record Record(int Row, string OldPath, string OldQuery, string NewPath, int Code, RedirectSource Source);

    /// <summary>Reads the CSV and checks every row. A wrong header row throws FormatException (wrong file).</summary>
    public static (List<Record> Valid, List<(int Row, string Reason)> Rejected) Parse(TextReader reader)
    {
        var valid = new List<Record>();
        var rejected = new List<(int, string)>();

        var first = reader.ReadLine() ?? throw new FormatException("The uploaded file is empty.");
        var title = Fields(first.TrimStart('﻿'))?.Select(x => x.Trim().ToLowerInvariant());
        if (title is null || !title.SequenceEqual(Titles))
            throw new FormatException($"The first row must be the header: {string.Join(',', Titles)}");

        var seen = new Dictionary<(string, string), int>();
        var no = 1;
        for (var row = reader.ReadLine(); row is not null; row = reader.ReadLine())
        {
            no++;
            if (string.IsNullOrWhiteSpace(row)) continue;
            var reason = Audit(no, row, out var record);
            if (reason is null && seen.TryGetValue((record!.OldPath, record.OldQuery), out var previous))
                reason = $"the same old address is also in row {previous}";
            if (reason is not null) { rejected.Add((no, reason)); continue; }
            seen[(record!.OldPath, record.OldQuery)] = no;
            valid.Add(record);
        }
        return (valid, rejected);
    }

    /// <summary>Checks the CSV and writes it to the database (add or update). Rejected rows are not written.</summary>
    public static TransferSummary Upload(CommerceDb db, TextReader reader)
    {
        var (valid, rejected) = Parse(reader);
        var summary = Apply(db, valid);
        summary.Rejected.AddRange(rejected);
        return summary;
    }

    /// <summary>
    /// Writes the records that passed the check (add or update; safe to run again). The panel CSV upload writes the records that passed its
    /// own extra checks here; the rule set is the same as the console.
    /// </summary>
    public static TransferSummary Apply(CommerceDb db, IReadOnlyList<Record> valid)
    {
        var summary = new TransferSummary();

        // Existing rows are grouped with the SAME key as the cache: a row written to the table by hand as "/U/Ada-01/" also matches "/u/ada-01".
        var existing = db.Redirects.AsEnumerable()
            .GroupBy(x => Key(x.OldPath, x.OldQuery))
            .ToDictionary(g => g.Key, g => g.ToList());
        foreach (var k in valid)
        {
            if (existing.TryGetValue(Key(k.OldPath, k.OldQuery), out var group))
            {
                var y = Select(group, k);
                // Other rows mapping to the same address are made inactive: from now on the target of the address is only this CSV row.
                foreach (var most in group.Where(x => x != y && x.Active))
                {
                    most.Active = false;
                    summary.InactiveTaken++;
                }
                if (y.OldPath == k.OldPath && y.OldQuery == k.OldQuery
                    && y.NewPath == k.NewPath && y.Code == k.Code && y.Source == k.Source && y.Active) { summary.Unchanged++; continue; }
                y.OldPath = k.OldPath;
                y.OldQuery = k.OldQuery;
                y.NewPath = k.NewPath;
                y.Code = k.Code;
                y.Source = k.Source;
                y.Active = true;
                summary.Updated++;
            }
            else
            {
                db.Redirects.Add(new Redirect
                {
                    OldPath = k.OldPath, OldQuery = k.OldQuery, NewPath = k.NewPath, Code = k.Code, Source = k.Source,
                });
                summary.Added++;
            }
        }
        db.SaveChanges();
        return summary;
    }

    /// <summary>The search key of the cache (same as RedirectCache.Setup).</summary>
    static (string, string) Key(string path, string query) => (RedirectKey.Path(path), RedirectKey.Query(query));

    /// <summary>
    /// Which of the rows mapping to the same address to update. First one whose key is already as in the CSV, then one that differs only
    /// in letter case (same key in the case-insensitive unique index of SQL Server), then the most recently updated.
    /// This order prevents the unique index from clashing with another row when the key is written normalized.
    /// </summary>
    static Redirect Select(List<Redirect> group, Record k) => group
        .OrderByDescending(x => x.OldPath == k.OldPath && x.OldQuery == k.OldQuery)
        .ThenByDescending(x => string.Equals(x.OldPath, k.OldPath, StringComparison.OrdinalIgnoreCase)
                               && string.Equals(x.OldQuery, k.OldQuery, StringComparison.OrdinalIgnoreCase))
        .ThenByDescending(x => x.UpdateDate)
        .ThenByDescending(x => x.Id)
        .First();

    /// <summary>Checks a row; returns null and the record if there is no problem, otherwise the reason.</summary>
    static string? Audit(int no, string row, out Record? record)
    {
        record = null;
        var a = Fields(row);
        if (a is null) return "unclosed quote";
        if (a.Count < 2 || a.Count > Titles.Length) return $"{a.Count} columns; there must be at least 2 (old_path, new_path) and at most 4";

        var old = a[0].Trim();
        var newValue = a[1].Trim();
        var codeText = a.Count > 2 ? a[2].Trim() : "";
        var sourceText = a.Count > 3 ? a[3].Trim() : "";

        if (old.Length == 0) return "old_path is empty";
        var (path, query) = RedirectKey.Separate(old);
        if (path == "/" && query.Length == 0) return "the home page (/) cannot be redirected";
        if (path.Length > CommerceDb.PathLength) return $"old path exceeds {CommerceDb.PathLength} characters";
        if (query.Length > CommerceDb.DefaultLength) return $"old query exceeds {CommerceDb.DefaultLength} characters";

        if (!RedirectKey.IsTargetValid(newValue))
            return "new_path must be a site path starting with '/' (full addresses, '//', spaces and Turkish letters are not accepted; use percent encoding)";
        if (newValue.Length > CommerceDb.PathLength) return $"new_path exceeds {CommerceDb.PathLength} characters";
        var (targetPath, targetQuery) = RedirectKey.Separate(newValue);
        if (RedirectKey.Catches(path, query, targetPath, targetQuery)) return "redirects to itself (new_path is an address this record catches)";

        var code = 301;
        if (codeText.Length > 0 && (!int.TryParse(codeText, out code) || !AllowedCodes.Contains(code)))
            return $"invalid code: {codeText} (301, 302, 307 or 308)";

        var source = SourceResolve(sourceText);
        if (source is null) return $"source not recognized: {sourceText} ({string.Join(", ", Enum.GetNames<RedirectSource>())})";

        record = new Record(no, path, query, newValue, code, source.Value);
        return null;
    }

    static RedirectSource? SourceResolve(string text)
    {
        var k = new string(text.Where(char.IsLetterOrDigit).ToArray()).Replace('ı', 'i').Replace('İ', 'i').ToLowerInvariant();
        if (k.Length == 0) return RedirectSource.Manual;
        return k switch
        {
            "livecrawl" or "crawl" => RedirectSource.LiveScan,
            "gsc" or "searchconsole" => RedirectSource.SearchConsole,
            _ => Enum.TryParse<RedirectSource>(k, ignoreCase: true, out var e) && Enum.IsDefined(e) ? e : null,
        };
    }

    /// <summary>Splits one CSV line into fields (RFC 4180: quoted fields, "" escape). Null for an unclosed quote.</summary>
    static List<string>? Fields(string row)
    {
        var fields = new List<string>();
        var sb = new StringBuilder();
        var inquote = false;
        for (var i = 0; i < row.Length; i++)
        {
            var c = row[i];
            if (inquote)
            {
                if (c != '"') sb.Append(c);
                else if (i + 1 < row.Length && row[i + 1] == '"') { sb.Append('"'); i++; }
                else inquote = false;
            }
            else if (c == '"') inquote = true;
            else if (c == ',') { fields.Add(sb.ToString()); sb.Clear(); }
            else sb.Append(c);
        }
        if (inquote) return null;
        fields.Add(sb.ToString());
        return fields;
    }
}
