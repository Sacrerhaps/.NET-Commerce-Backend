using System.Globalization;
using CommerceBackend.Web.Infrastructure.Content;
using CommerceBackend.Web.Infrastructure.Panel;
using CommerceBackend.Web.Shared;
using CommerceBackend.Web.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CommerceBackend.Web.Pages.Admin;

/// <summary>Row in the legal text list: the version in effect, the scheduled (future dated) version, and whether a draft exists.</summary>
public sealed record LegalRow(LegalTextType Type, string Name, string Path, LegalVersion? Effective, LegalVersion? Scheduled, bool DraftVar);

/// <summary>Draft form.</summary>
public sealed class LegalDraftInput
{
    public string? Title { get; set; }
    public string? Content { get; set; }
    /// <summary>Planned effective date and time (Turkey time, "yyyy-MM-ddTHH:mm"); empty means the moment of publishing.</summary>
    public string? Effective { get; set; }
}

/// <summary>
/// Legal texts (Admin only): each type has a version in effect, a scheduled version and one draft.
///   - "Edit text" copies the last published text into the draft (an empty draft if there is no text yet); placeholders can be used in the draft.
///   - "Publish" adds a NEW ROW to LegalText (a published version cannot be changed or deleted; the data layer rejects it too) and removes the draft;
///     it cannot be undone, a correction is a new version. The effective date can be in the future: until then the storefront
///     shows the previous version.
///   - A text with a placeholder that is empty in Settings cannot be published; an unknown placeholder cannot be saved.
/// </summary>
[Guide("legal-texts")]
public sealed class LegalModel(CommerceDb db, StorefrontContent content, TimeProvider clock) : PanelPageModel(db)
{
    static readonly CultureInfo Tr = CultureInfo.GetCultureInfo("tr-TR");
    const int MaxDaysAhead = 730;

    [BindProperty(SupportsGet = true, Name = "type")] public string? TypeName { get; set; }

    /// <summary>Version viewed from history (read-only).</summary>

    [BindProperty] public LegalDraftInput Form { get; set; } = new();

    public IReadOnlyList<LegalRow> Rows { get; private set; } = [];
    public LegalTextInfo.Info? Selected { get; private set; }
    public IReadOnlyList<LegalVersion> Versions { get; private set; } = [];
    public LegalVersion? Effective { get; private set; }
    public LegalVersion? Scheduled { get; private set; }
    public LegalTextDraft? Draft { get; private set; }
    public string? PreviewHtml { get; private set; }
    public string? CookieBanner { get; private set; }

    public static string Time(DateTime utc) => LegalPublisher.Time(utc);

    public static string LocalInput(DateTime? utc) => utc is { } t ? Clock.TurkeyClock(t).ToString("yyyy-MM-dd'T'HH:mm", CultureInfo.InvariantCulture) : "";

    public async Task<IActionResult> OnGetAsync()
    {
        if (!await UploadAsync()) return NotFound();
        return Page();
    }

    // --- Prepare a new version, save, publish, delete ---------------------------------------------------------------------------

    LegalTextType? Type => Enum.TryParse<LegalTextType>(TypeName, ignoreCase: false, out var t) && Enum.IsDefined(t) ? t : null;

    public async Task<IActionResult> OnPostNewVersionAsync()
    {
        if (Type is not { } type) return NotFound();
        var info = LegalTextInfo.Find(type);
        return await OperationAsync(async () =>
            {
                if (await Db.LegalTextDrafts.AnyAsync(x => x.Type == type)) { Error = "This text already has a draft; continue it or delete it."; return null; }
                var last = await Db.LegalTexts.AsNoTracking().Where(x => x.Type == type).OrderByDescending(x => x.Version).FirstOrDefaultAsync();
                Db.LegalTextDrafts.Add(new LegalTextDraft
                {
                    Type = type, Title = last?.Title ?? info.Name, Content = last?.Content ?? "", BasicVersion = last?.Version,
                });
                await Db.SaveChangesAsync();
                return last is null
                    ? "A draft of the first version was opened. Write the text and publish it."
                    : "The text was copied to a draft. Make your changes and publish; the site is not affected until it is published.";
            },
            againShow: async () => await UploadAsync() ? Page() : NotFound(),
            after: () => LocalRedirect("/admin/legal?type=" + type));
    }

    public Task<IActionResult> OnPostDraftAsync() => SaveAndPublishAsync(publish: false);

    public Task<IActionResult> OnPostPublishAsync() => SaveAndPublishAsync(publish: true);

    async Task<IActionResult> SaveAndPublishAsync(bool publish)
    {
        if (Type is not { } type) return NotFound();
        var info = LegalTextInfo.Find(type);
        return await OperationAsync(async () =>
            {
                var draft = await Db.LegalTextDrafts.SingleOrDefaultAsync(x => x.Type == type);
                if (draft is null) { Error = "This text has no draft (it may have been deleted); press \"Prepare new version\"."; return null; }
                VersionAudit(draft);

                // Fields
                var title = Form.Title?.Trim() ?? "";
                if (title.Length == 0) { Error = "The title cannot be empty."; return null; }
                if (title.Length > CommerceDb.ShortText) { Error = $"The title can be at most {CommerceDb.ShortText} characters."; return null; }
                var body = HtmlCleaner.Clear(Form.Content) ?? "";
                if (body.Length > CommerceDb.DocumentText) { Error = "The text is too long."; return null; }
                var plainText = HtmlCleaner.PlainText(body) + " " + title;
                var unknown = PlaceHolders.Unknowns(plainText).ToList();
                if (unknown.Count > 0) { Error = "Unknown placeholder: " + string.Join(", ", unknown.Select(x => "{" + x + "}")) + "."; return null; }
                var effective = EffectiveRead(out var effectiveError);
                if (effectiveError is not null) { Error = effectiveError; return null; }

                draft.Title = title;
                draft.Content = body;
                draft.EffectiveDate = effective;

                if (!publish)
                {
                    await Db.SaveChangesAsync();
                    var missing = Missing(body, title);
                    return "Draft saved. It is visible on the storefront only after publishing." +
                           (missing.Count > 0 ? " Warning: these placeholders are empty in Settings: " + string.Join(", ", missing.Select(x => "{" + x + "}")) + "; it cannot be published until they are filled in." : "");
                }

                // Publishing rules (shared with CommerceBackend.Seed legal-draft-upload --publish): LegalPublisher
                var now = clock.GetUtcNow().UtcDateTime;
                var publication = await LegalPublisher.PublishAsync(Db, draft, effective, now, content.Setting.PlaceHolderValue);
                if (publication.Error is { } publicationError) { Error = publicationError; return null; }
                var newValue = publication.New!;
                var effectiveAni = newValue.EffectiveDate;
                await Db.SaveChangesAsync();
                var ne = effectiveAni <= now.AddMinutes(1)
                    ? "It is in effect now; the storefront shows this text immediately."
                    : $"Effective: {Time(effectiveAni)}. Until then the storefront shows the previous version.";
                return $"{info.Name} published. {ne}";
            },
            againShow: async () => await UploadAsync() ? Page() : NotFound(),
            after: () => LocalRedirect("/admin/legal?type=" + type));
    }

    public async Task<IActionResult> OnPostDeleteAsync()
    {
        if (Type is not { } type) return NotFound();
        return await OperationAsync(async () =>
            {
                var draft = await Db.LegalTextDrafts.SingleOrDefaultAsync(x => x.Type == type);
                if (draft is null) return "The draft is already gone.";
                VersionAudit(draft);
                Db.LegalTextDrafts.Remove(draft);
                await Db.SaveChangesAsync();
                return "Draft deleted. Published versions were not affected.";
            },
            againShow: async () => await UploadAsync() ? Page() : NotFound(),
            after: () => LocalRedirect("/admin/legal?type=" + type));
    }

    // --- Helpers ----------------------------------------------------------------------------------------------------------

    /// <summary>Effective date from the form (Turkey time to UTC); null if empty (moment of publishing). Past dates and dates too far ahead are rejected.</summary>
    DateTime? EffectiveRead(out string? error)
    {
        error = null;
        if (string.IsNullOrWhiteSpace(Form.Effective)) return null;
        if (!DateTime.TryParse(Form.Effective.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.None, out var local))
        {
            error = "The effective date could not be read; choose a date and time or leave it empty (it takes effect when published).";
            return null;
        }
        var utc = Clock.Utc(local);
        var now = clock.GetUtcNow().UtcDateTime;
        if (utc < now.AddMinutes(-5)) { error = "The effective date cannot be in the past. If you leave it empty the text takes effect when published."; return null; }
        if (utc > now.AddDays(MaxDaysAhead)) { error = "The effective date can be at most two years ahead."; return null; }
        return utc;
    }

    /// <summary>Placeholders in the text that are empty in Settings.</summary>
    List<string> Missing(string body, string title) => LegalPublisher.Missing(body, title, content.Setting.PlaceHolderValue);

    async Task<bool> UploadAsync()
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var all = await Db.LegalTexts.AsNoTracking().OrderBy(x => x.Type).ThenBy(x => x.Version).ToListAsync();
        var drafts = (await Db.LegalTextDrafts.AsNoTracking().Select(x => x.Type).ToListAsync()).ToHashSet();
        LegalVersion Convert(LegalText x) => new(x.Type, x.Version, x.Title, x.Content, x.VersionNote, x.EffectiveDate, x.Performer);
        Rows = LegalTextInfo.All.Select(b =>
        {
            var s = all.Where(x => x.Type == b.Type).Select(Convert).ToList();
            return new LegalRow(b.Type, b.Name, b.Path,
                s.Where(x => x.EffectiveDate <= now).OrderByDescending(x => x.EffectiveDate).ThenByDescending(x => x.Version).FirstOrDefault(),
                s.Where(x => x.EffectiveDate > now).OrderBy(x => x.EffectiveDate).FirstOrDefault(), drafts.Contains(b.Type));
        }).ToList();

        if (TypeName is null) return true;
        if (Type is not { } type) return false;
        Selected = LegalTextInfo.Find(type);
        Versions = all.Where(x => x.Type == type).OrderByDescending(x => x.Version).Select(Convert).ToList();
        var row = Rows.First(x => x.Type == type);
        Effective = row.Effective;
        Scheduled = row.Scheduled;
        Draft = await Db.LegalTextDrafts.AsNoTracking().SingleOrDefaultAsync(x => x.Type == type);

        var formSent = HttpContext.Request.Method == HttpMethods.Post && Draft is not null;
        if (Draft is not null)
        {
            if (!formSent)
            {
                Version = VersionValue(Draft);
                Form = new LegalDraftInput
                {
                    Title = Draft.Title, Content = Draft.Content, Effective = LocalInput(Draft.EffectiveDate),
                };
            }
            var body = HtmlCleaner.Clear(Form.Content) ?? "";
            PreviewHtml = content.LegalHtml(body, name => $"<mark class=\"p-missing\">[{name}: empty value]</mark>");
        }
        if (type == LegalTextType.Cookie) CookieBanner = content.Setting.Text("CookieBannerText");
        return true;
    }
}
