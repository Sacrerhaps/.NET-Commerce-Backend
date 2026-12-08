using System.Globalization;
using System.Text;
using CommerceBackend.Web.Infrastructure;
using CommerceBackend.Web.Infrastructure.Content;
using CommerceBackend.Web.Infrastructure.Panel;
using CommerceBackend.Web.Shared;
using CommerceBackend.Web.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CommerceBackend.Web.Pages.Admin;

/// <summary>New redirect form.</summary>
public sealed class NewRedirectInput
{
    public string? OldPath { get; set; }
    public string? NewPath { get; set; }
    public int Code { get; set; } = 301;
    public string? Not { get; set; }
}

/// <summary>Row editing form (an approved mapping row requires a justification, Admin only).</summary>
public sealed class RedirectEditInput
{
    public string? NewPath { get; set; }
    public int Code { get; set; } = 301;
    public bool Active { get; set; }
    public string? Not { get; set; }
    public string? Justification { get; set; }
}

/// <summary>List row (old and new address in normalized form, source and version).</summary>
public sealed record RedirectRow(int Id, string OldPath, string OldQuery, string NewPath, int Code, RedirectSource Source, bool Active,
    string? Not, DateTime Update, long Version)
{
    public bool Approved => RedirectRules.IsApproved(Source);
    public string Old => OldQuery.Length > 0 ? OldPath + "?" + OldQuery : OldPath;
}

/// <summary>404 list row.</summary>
public sealed record NotFoundRow(int Id, string Path, int Number, DateTime FirstSeen, DateTime LastSeen, string? LastSource, bool Ignore, bool RedirectVar);

/// <summary>Preview and result of a CSV upload.</summary>
public sealed class CsvDump
{
    public string Mod { get; init; } = "address";
    public int Row { get; set; }
    public int Toadd { get; set; }
    public int ToUpdate { get; set; }
    public int Unchanged { get; set; }
    public int Written { get; set; }
    public List<string> Issues { get; } = [];
    public List<string> Warnings { get; } = [];
    /// <summary>Whether the Apply button is enabled: rejected rows in an address CSV are not written and accepted ones are; if the mapping has a problem nothing is written.</summary>
    public bool Applicable { get; set; }
}

/// <summary>
/// Redirects and 404 addresses. Tabs: list (filter, search, add, edit, test), 404
/// addresses (the most frequent 404s of the last 30 days; the "Redirect" button fills the form) and CSV upload (with preview).
///   - Add: the path is normalized; an external domain, an old address that shadows a live page, loops and chains are rejected; "Test"
///     shows the status code of the target. A record bumps the redirect version and takes effect immediately.
///   - Approved mapping (source Live scan, Wayback, Search Console; the 301 publication day is locked): changing or deactivating it
///     needs Admin and a justification (a Content user is rejected even on a direct POST).
///   - Rows are never deleted, only made inactive. Everything goes through SaveChanges.
/// </summary>
[Guide("redirects")]
public sealed class RedirectsModel(CommerceDb db, StorefrontContent content, Catalog catalog, SiteAddress site, TimeProvider clock) : PanelPageModel(db)
{
    static readonly CultureInfo Tr = CultureInfo.GetCultureInfo("tr-TR");
    static readonly int[] Codes = [301, 302, 307, 308];
    const int MaxCsvSize = 2 * 1024 * 1024;
    const int DisplayedIssue = 40;

    [BindProperty(SupportsGet = true, Name = "tab")] public string? Tab { get; set; }
    [BindProperty(SupportsGet = true, Name = "search")] public string? Search { get; set; }
    [BindProperty(SupportsGet = true, Name = "source")] public string? SourceFilter { get; set; }
    [BindProperty(SupportsGet = true, Name = "status")] public string? StatusFilter { get; set; }
    [BindProperty(SupportsGet = true), FromQuery(Name = "page")] public int PageNo { get; set; } = 1;
    /// <summary>Old address coming from the "Redirect" button (fills the form).</summary>
    [BindProperty(SupportsGet = true, Name = "old")] public string? OldOnFill { get; set; }

    [BindProperty] public NewRedirectInput New { get; set; } = new();
    [BindProperty] public RedirectEditInput Edit { get; set; } = new();
    [BindProperty] public IFormFile? UploadedFile { get; set; }
    [BindProperty] public string? CsvMode { get; set; }
    [BindProperty] public string? CsvText { get; set; }

    public string ActiveTab => Tab is "404" or "csv" ? Tab : "list";
    public bool Admin => User.IsInRole(AppRoles.Admin);
    public PagedList<RedirectRow>? List { get; private set; }
    public PagedList<NotFoundRow>? UnmatchedUrls { get; private set; }
    public IReadOnlyDictionary<string, int> Numbers { get; private set; } = new Dictionary<string, int>();
    public int NotFound30Day { get; private set; }
    public TargetStatus? TestResult { get; private set; }
    public string? TestLabel { get; private set; }
    public string? TestRuleError { get; private set; }
    public int? TestRowId { get; private set; }
    public CsvDump? Csv { get; private set; }

    public static string Time(DateTime utc) => Clock.TurkeyClock(utc).ToString("d MMM yyyy HH:mm", Tr);

    RedirectRules Rules => new(Db, content, catalog, site);

    /// <summary>List address that keeps the filters and page number (after an operation the user returns to the same list).</summary>
    string ListPath()
    {
        var q = new Microsoft.AspNetCore.Http.Extensions.QueryBuilder();
        if (!string.IsNullOrWhiteSpace(Search)) q.Add("search", Search.Trim());
        if (!string.IsNullOrWhiteSpace(SourceFilter)) q.Add("source", SourceFilter);
        if (!string.IsNullOrWhiteSpace(StatusFilter)) q.Add("status", StatusFilter);
        if (PageNo > 1) q.Add("page", PageNo.ToString(CultureInfo.InvariantCulture));
        return "/admin/redirects" + q.ToQueryString();
    }

    public async Task<IActionResult> OnGetAsync()
    {
        if (!string.IsNullOrWhiteSpace(OldOnFill) && New.OldPath is null) New.OldPath = OldOnFill.Trim();
        await UploadAsync();
        return Page();
    }

    // --- Append -----------------------------------------------------------------------------------------------------------------

    /// <summary>Reads the form and applies the rules (does not write). Returns null and sets Error if there is an error.</summary>
    async Task<(string OldPath, string OldQuery, string NewPath, int Code)?> AuditNewAsync()
    {
        var rules = Rules;
        var oldRaw = New.OldPath?.Trim() ?? "";
        if (oldRaw.Length == 0) { Error = "The old address cannot be empty."; return null; }
        var (oldPath, oldQuery) = RedirectKey.Separate(oldRaw);
        if (oldPath == "/" && oldQuery.Length == 0) { Error = "The home page (/) cannot be redirected."; return null; }
        if (oldPath.Length > CommerceDb.PathLength || oldQuery.Length > CommerceDb.DefaultLength) { Error = "The old address is too long."; return null; }
        var (newPath, targetError) = rules.TargetResolve(New.NewPath);
        if (targetError is not null) { Error = targetError; return null; }
        if (!Codes.Contains(New.Code)) { Error = "The status code must be 301, 302, 307 or 308."; return null; }
        if (New.Not is { Length: > 1000 }) { Error = "The note can be at most 1000 characters."; return null; }
        if (rules.ShadowError(oldPath) is { } shadow) { Error = shadow; return null; }
        if (await rules.ChainErrorAsync(oldPath, oldQuery, newPath!) is { } chain) { Error = chain; return null; }
        var existing = await Db.Redirects.AsNoTracking().FirstOrDefaultAsync(x => x.OldPath == oldPath && x.OldQuery == oldQuery);
        if (existing is not null)
        {
            Error = $"This old address is already registered (#{existing.Id} → {existing.NewPath}, {(existing.Active ? "active" : "inactive")}); edit the row in the list.";
            return null;
        }
        return (oldPath, oldQuery, newPath!, New.Code);
    }

    public async Task<IActionResult> OnPostAddAsync()
    {
        return await OperationAsync(async () =>
            {
                if (await AuditNewAsync() is not { } k) return null;
                var not = string.IsNullOrWhiteSpace(New.Not) ? null : New.Not.Trim();
                Db.Redirects.Add(new Redirect { OldPath = k.OldPath, OldQuery = k.OldQuery, NewPath = k.NewPath, Code = k.Code, Source = RedirectSource.Manual, Active = true, Not = not });
                await Db.SaveChangesAsync();
                var target = await Rules.TargetStatusAsync(k.NewPath);
                return $"{(k.OldQuery.Length > 0 ? k.OldPath + "?" + k.OldQuery : k.OldPath)} → {k.NewPath} ({k.Code}) added and active immediately." +
                       (target.Code == 404 ? " Warning: there is currently no page at the new address (404)." : "");
            },
            againShow: async () => { await UploadAsync(); return Page(); },
            after: () => LocalRedirect("/admin/redirects"));
    }

    /// <summary>"Test" (add form): shows the status code of the target; writes nothing.</summary>
    public async Task<IActionResult> OnPostTestAsync()
    {
        var rules = Rules;
        var (newPath, error) = rules.TargetResolve(New.NewPath);
        if (error is not null) { Error = error; Response.StatusCode = StatusCodes.Status400BadRequest; }
        else
        {
            TestLabel = newPath;
            TestResult = await rules.TargetStatusAsync(newPath!);
            if (!string.IsNullOrWhiteSpace(New.OldPath))
            {
                var (ey, parallel) = RedirectKey.Separate(New.OldPath);
                TestRuleError = rules.ShadowError(ey) ?? await rules.ChainErrorAsync(ey, parallel, newPath!);
            }
        }
        await UploadAsync();
        return Page();
    }

    /// <summary>"Test" (row): the status code of the target of a registered redirect.</summary>
    public async Task<IActionResult> OnPostRowTestAsync(int id)
    {
        var s = await Db.Redirects.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id);
        if (s is null) return NotFound();
        TestRowId = id;
        TestLabel = s.NewPath;
        TestResult = await Rules.TargetStatusAsync(s.NewPath, excludingId: id);
        await UploadAsync();
        return Page();
    }

    // --- Edit, deactivate ---------------------------------------------------------------------------------------------------

    public async Task<IActionResult> OnPostEditAsync(int id)
    {
        var previous = await Db.Redirects.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id);
        if (previous is null) return NotFound();
        // Approved mapping (301 publication day is locked): Admin and a justification; an unauthorized direct POST writes nothing.
        if (RedirectRules.IsApproved(previous.Source) && !Admin) return Forbid();
        return await OperationAsync(() => SaveAsync(id, Edit.NewPath, Edit.Code, Edit.Active, Edit.Not, Edit.Justification, notChanged: true),
            againShow: async () => { await UploadAsync(); return Page(); },
            after: () => LocalRedirect(ListPath()));
    }

    /// <summary>Quick deactivate / reactivate (only the active status of the row).</summary>
    public async Task<IActionResult> OnPostStatusAsync(int id, bool active)
    {
        var previous = await Db.Redirects.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id);
        if (previous is null) return NotFound();
        if (RedirectRules.IsApproved(previous.Source) && !Admin) return Forbid();
        return await OperationAsync(() => SaveAsync(id, previous.NewPath, previous.Code, active, previous.Not, Edit.Justification, notChanged: false),
            againShow: async () => { await UploadAsync(); return Page(); },
            after: () => LocalRedirect(ListPath()));
    }

    async Task<string?> SaveAsync(int id, string? newPathInput, int code, bool active, string? not, string? justification, bool notChanged)
    {
        var row = await Db.Redirects.SingleOrDefaultAsync(x => x.Id == id);
        if (row is null) { Error = "Redirect not found."; return null; }
        VersionAudit(row);
        var approved = RedirectRules.IsApproved(row.Source);
        var rules = Rules;
        var (newPath, targetError) = rules.TargetResolve(newPathInput);
        if (targetError is not null) { Error = targetError; return null; }
        if (!Codes.Contains(code)) { Error = "The status code must be 301, 302, 307 or 308."; return null; }
        var newNot = string.IsNullOrWhiteSpace(not) ? null : not.Trim();
        if (newNot is { Length: > 1000 }) { Error = "The note can be at most 1000 characters."; return null; }

        var changed = row.NewPath != newPath || row.Code != code || row.Active != active || (notChanged && row.Not != newNot);
        if (!changed) return "No change; nothing was saved.";
        if (approved)
        {
            justification = justification?.Trim();
            if (justification is null || justification.Length < 10)
            {
                Error = "A justification is required (at least 10 characters) when changing an approved mapping row (from the old site crawl, approved by the user): the 301 publication day is locked.";
                return null;
            }
            var performer = User.FindFirst(IdentityClaims.Name)?.Value is { Length: > 0 } name ? name : OperationPerformer.Valid.Name;
            newNot = $"Justification ({performer}, {Clock.TurkeyClock(clock.GetUtcNow().UtcDateTime).ToString("d MMM yyyy HH:mm", Tr)}): {justification}" + (row.Not is null ? "" : " | previous note: " + row.Not);
            if (newNot.Length > 1000) newNot = newNot[..1000];
        }

        // A row that stays or becomes active: if the target changed or it is reactivated, check shadowing and chains.
        if (active && (row.NewPath != newPath || !row.Active))
        {
            if (rules.ShadowError(row.OldPath) is { } shadow) { Error = shadow; return null; }
            if (await rules.ChainErrorAsync(row.OldPath, row.OldQuery, newPath!, excludingId: id) is { } chain) { Error = chain; return null; }
        }
        row.NewPath = newPath!;
        row.Code = code;
        row.Active = active;
        if (approved || notChanged) row.Not = newNot;
        await Db.SaveChangesAsync();
        return active ? "Redirect saved and active immediately." : "Redirect deactivated; the address no longer redirects (the row was not deleted).";
    }

    // --- Unmatched addresses --------------------------------------------------------------------------------------------------

    public async Task<IActionResult> OnPostIgnoreAsync(int addressId, bool ignore)
    {
        var address = await Db.NotFoundAddresses.SingleOrDefaultAsync(x => x.Id == addressId);
        if (address is null) return NotFound();
        address.Ignore = ignore;
        await Db.SaveChangesAsync();
        return LocalRedirect("/admin/redirects?tab=404");
    }

    // --- CSV ---------------------------------------------------------------------------------------------------------------------------

    public async Task<IActionResult> OnPostCsvPreviewAsync()
    {
        Tab = "csv";
        if (UploadedFile is null || UploadedFile.Length == 0) { Error = "Choose a CSV file."; Response.StatusCode = StatusCodes.Status400BadRequest; }
        else if (UploadedFile.Length > MaxCsvSize) { Error = "The file is too large (at most 2 MB)."; Response.StatusCode = StatusCodes.Status400BadRequest; }
        else
        {
            using var reader = new StreamReader(UploadedFile.OpenReadStream(), Encoding.UTF8);
            CsvText = await reader.ReadToEndAsync();
            await CsvCalculateAsync(write: false);
        }
        await UploadAsync();
        return Page();
    }

    public async Task<IActionResult> OnPostCsvApplyAsync()
    {
        Tab = "csv";
        CsvDump? result = null;
        return await OperationAsync(async () =>
            {
                if (string.IsNullOrWhiteSpace(CsvText)) { Error = "There is no data to upload; choose the file again and preview it."; return null; }
                result = await CsvCalculateAsync(write: true);
                if (Error is not null) return null;
                if (result is null || result.Written == 0 && result.Unchanged == 0) { Error = "There are no valid rows to write."; return null; }
                return $"CSV uploaded: {result.Toadd} added, {result.ToUpdate} updated, {result.Unchanged} unchanged" +
                       (result.Issues.Count > 0 ? $"; {result.Issues.Count} rows rejected (not written)." : ".") + " Redirects are active immediately.";
            },
            againShow: async () => { await UploadAsync(); return Page(); },
            after: () => LocalRedirect("/admin/redirects"));
    }

    /// <summary>
    /// Reads the CSV, applies the rules and (if write) writes it. Address CSV: the same format and rules as the console (RedirectInTransferer) plus
    /// the panel's shadow, chain and permission rules; rejected rows are not written, the rest are.
    /// </summary>
    async Task<CsvDump?> CsvCalculateAsync(bool write)
    {
        var mod = "address";
        var d = new CsvDump { Mod = mod };
        Csv = d;
        try
        {
            await AddressCsvAsync(d, write);
        }
        catch (FormatException ex)
        {
            Error = ex.Message;
            Response.StatusCode = StatusCodes.Status400BadRequest;
        }
        return d;
    }

    async Task AddressCsvAsync(CsvDump d, bool write)
    {
        using var reader = new StringReader(CsvText!);
        var (valid, rejected) = RedirectInTransferer.Parse(reader);
        d.Row = valid.Count + rejected.Count;
        foreach (var (row, reason) in rejected) d.Issues.Add($"Row {row}: {reason}");

        var rules = Rules;
        var existing = (await Db.Redirects.AsNoTracking().ToListAsync())
            .GroupBy(x => (RedirectKey.Path(x.OldPath), RedirectKey.Query(x.OldQuery)))
            .ToDictionary(g => g.Key, g => g.OrderByDescending(x => x.UpdateDate).First());
        var infileOlds = valid.Select(k => (k.OldPath, k.OldQuery)).ToHashSet();
        var accept = new List<RedirectInTransferer.Record>();
        foreach (var k in valid)
        {
            existing.TryGetValue((k.OldPath, k.OldQuery), out var var_);
            string? ret = null;
            if (!Admin && (RedirectRules.IsApproved(k.Source) || (var_ is not null && RedirectRules.IsApproved(var_.Source))))
                ret = "approved mapping row (from the old site crawl): only an Admin can upload or change it";
            else if (rules.ShadowError(k.OldPath) is { } shadow) ret = shadow;
            else if (infileOlds.Contains(RedirectKey.Separate(k.NewPath))) ret = $"chain: the new address ({k.NewPath}) is the old address of another row in this file";
            else if (await rules.ChainErrorAsync(k.OldPath, k.OldQuery, k.NewPath, excludingId: var_?.Id) is { } chain) ret = chain;
            if (ret is not null) { d.Issues.Add($"Row {k.Row}: {ret}"); continue; }
            accept.Add(k);
            if (var_ is null) d.Toadd++;
            else if (var_.NewPath == k.NewPath && var_.Code == k.Code && var_.Source == k.Source && var_.Active) d.Unchanged++;
            else d.ToUpdate++;
        }
        d.Applicable = accept.Count > 0;
        if (write && accept.Count > 0)
        {
            var summary = RedirectInTransferer.Apply(Db, accept);
            d.Written = summary.Added + summary.Updated;
            d.Toadd = summary.Added;
            d.ToUpdate = summary.Updated;
            d.Unchanged = summary.Unchanged;
        }
    }

    // --- Upload ---------------------------------------------------------------------------------------------------------------------

    async Task UploadAsync()
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var all = Db.Redirects.AsNoTracking();
        var approvedSources = new[] { RedirectSource.LiveScan, RedirectSource.Wayback, RedirectSource.SearchConsole };
        Numbers = new Dictionary<string, int>
        {
            ["all"] = await all.CountAsync(),
            ["approved"] = await all.CountAsync(x => approvedSources.Contains(x.Source)),
            ["manual"] = await all.CountAsync(x => x.Source == RedirectSource.Manual),
            ["slug"] = await all.CountAsync(x => x.Source == RedirectSource.SlugChange),
            ["inactive"] = await all.CountAsync(x => !x.Active),
        };
        NotFound30Day = await Db.NotFoundAddresses.AsNoTracking().CountAsync(x => !x.Ignore && x.LastSeen >= now.AddDays(-30));

        if (ActiveTab == "list")
        {
            var q = all;
            q = SourceFilter switch
            {
                "approved" => q.Where(x => approvedSources.Contains(x.Source)),
                "manual" => q.Where(x => x.Source == RedirectSource.Manual),
                "slug" => q.Where(x => x.Source == RedirectSource.SlugChange),
                _ => q,
            };
            q = StatusFilter switch { "inactive" => q.Where(x => !x.Active), "active" => q.Where(x => x.Active), _ => q };
            if (!string.IsNullOrWhiteSpace(Search))
            {
                var pattern = "%" + Search.Trim().Replace("%", "", StringComparison.Ordinal).Replace("_", "", StringComparison.Ordinal) + "%";
                q = q.Where(x => EF.Functions.Like(x.OldPath, pattern) || EF.Functions.Like(x.NewPath, pattern) || EF.Functions.Like(x.OldQuery, pattern));
            }
            var paged = await PagedList<Redirect>.CreateAsync(q.OrderByDescending(x => x.UpdateDate).ThenByDescending(x => x.Id), PageNo);
            List = new PagedList<RedirectRow>
            {
                Info = paged.Info,
                Items = paged.Items.Select(x => new RedirectRow(x.Id, x.OldPath, x.OldQuery, x.NewPath, x.Code, x.Source, x.Active, x.Not, x.UpdateDate, VersionValue(x))).ToList(),
            };
        }
        else if (ActiveTab == "404")
        {
            var ignored = SourceFilter == "ignored";
            var q = Db.NotFoundAddresses.AsNoTracking().Where(x => x.Ignore == ignored && x.LastSeen >= now.AddDays(-30));
            var paged = await PagedList<NotFoundAddress>.CreateAsync(q.OrderByDescending(x => x.Number).ThenByDescending(x => x.LastSeen).ThenBy(x => x.Id), PageNo);
            var paths = paged.Items.Select(x => x.Path).ToList();
            var redirected = (await Db.Redirects.AsNoTracking().Where(x => x.Active && paths.Contains(x.OldPath)).Select(x => x.OldPath).ToListAsync()).ToHashSet(StringComparer.Ordinal);
            UnmatchedUrls = new PagedList<NotFoundRow>
            {
                Info = paged.Info,
                Items = paged.Items.Select(x => new NotFoundRow(x.Id, x.Path, x.Number, x.FirstSeen, x.LastSeen, x.LastSource, x.Ignore, redirected.Contains(x.Path))).ToList(),
            };
        }
    }
}
