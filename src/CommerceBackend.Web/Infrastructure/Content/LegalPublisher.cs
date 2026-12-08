using System.Globalization;
using CommerceBackend.Web.Shared;
using CommerceBackend.Web.Data;
using Microsoft.EntityFrameworkCore;

namespace CommerceBackend.Web.Infrastructure.Content;

/// <summary>Result of publishing a draft: New (the added version, not yet saved) or Error.</summary>
public sealed record LegalPublicationResult(LegalText? New, string? Error);

/// <summary>Summary of bulk-publishing the drafts that exactly match the files in a folder.</summary>
public sealed record LegalBulkPublicationResult(
    List<LegalTextType> Published,
    List<(LegalTextType Type, string Reason)> Unpublishable,
    bool Written);

/// <summary>
/// Rules for publishing a legal text draft. The panel's "Publish" button and CommerceBackend.Seed legal-draft-upload --publish
/// use the same rules, so both paths reject the same things:
///   - the text cannot be empty, and a text with a placeholder that is empty in Settings is not published;
///   - the effective date of the new version cannot be before the effective date of an earlier scheduled version;
///   - when a type is published for the first time, a redirect on its address is lifted (if an old-site mapping blocks it, publishing is rejected);
///   - the published version is added to LegalText as a NEW ROW and the draft is removed. Saving is up to the caller.
/// </summary>
public static class LegalPublisher
{
    static readonly CultureInfo Tr = CultureInfo.GetCultureInfo("tr-TR");

    /// <summary>Effective time as shown on screen (Turkey clock).</summary>
    public static string Time(DateTime utc) => Clock.TurkeyClock(utc).ToString("d MMMM yyyy HH:mm", Tr);

    /// <summary>Placeholders in the text (and title) that are empty in Settings.</summary>
    public static List<string> Missing(string body, string title, Func<string, string?> placeHolderValue) =>
        PlaceHolders.Passed(HtmlCleaner.PlainText(body) + " " + title)
            .Where(a => PlaceHolders.Names.Contains(a) && a != PlaceHolders.CookiePolicy && placeHolderValue(a) is null).ToList();

    /// <summary>
    /// Turns the draft into a version to publish (effective date defaults to now). If Error is set, nothing was added or removed.
    /// </summary>
    public static async Task<LegalPublicationResult> PublishAsync(
        CommerceDb db, LegalTextDraft draft, DateTime? effective, DateTime now, Func<string, string?> placeHolderValue)
    {
        var info = LegalTextInfo.Find(draft.Type);
        if (HtmlCleaner.PlainText(draft.Content).Length == 0) return new(null, "The text is empty; it cannot be published.");
        var empty = Missing(draft.Content, draft.Title, placeHolderValue);
        if (empty.Count > 0)
            return new(null, "Cannot publish: these placeholders are empty in Settings: " + string.Join(", ", empty.Select(x => "{" + x + "}")) + ". Fill them in on the Settings page first.");

        var versions = await db.LegalTexts.AsNoTracking().Where(x => x.Type == draft.Type).Select(x => new { x.Version, x.EffectiveDate }).ToListAsync();
        var newest = versions.OrderByDescending(x => x.EffectiveDate).FirstOrDefault();
        var effectiveAni = effective ?? now;
        if (newest is not null && newest.EffectiveDate > effectiveAni)
            return new(null, $"Version {newest.Version} takes effect on {Time(newest.EffectiveDate)}; the effective date of the new version must be after it. " +
                             "Wait until that date, or schedule the new version for a later date.");

        // The first version opens the address on the site (it returns 404 until then): a redirect added earlier must not take precedence over the text.
        // If a version is already in effect, the address is already open and a redirect could not have been added, so no check is needed.
        if (!versions.Any(x => x.EffectiveDate <= now) && await PageRedirect.PublishOpenAsync(db, info.Path) is { } directionError)
            return new(null, directionError);

        var newValue = new LegalText
        {
            Type = draft.Type, Version = (versions.Count == 0 ? 0 : versions.Max(x => x.Version)) + 1, Title = draft.Title, Content = draft.Content,
            VersionNote = draft.VersionNote, EffectiveDate = effectiveAni,
        };
        db.LegalTexts.Add(newValue);
        db.LegalTextDrafts.Remove(draft);
        return new(newValue, null);
    }

    /// <summary>
    /// Publishes the existing drafts that exactly match the files in the folder (to show a trial site complete). A draft changed in the panel
    /// is left alone; a text with an empty placeholder is not published and the reason is written. In a dry run (write = false) nothing is added.
    /// </summary>
    public static async Task<LegalBulkPublicationResult> DraftsPublishAsync(
        CommerceDb db, string folder, Func<string, string?> placeHolderValue, DateTime now, bool write)
    {
        var s = new LegalBulkPublicationResult([], [], write);
        if (!write) return s;
        foreach (var info in LegalTextInfo.All)
        {
            var file = Path.Combine(folder, info.Type + ".html");
            if (!File.Exists(file)) continue;
            var body = HtmlCleaner.Clear(File.ReadAllText(file)) ?? "";
            var draft = await db.LegalTextDrafts.SingleOrDefaultAsync(x => x.Type == info.Type);
            if (draft is null) continue;
            if (draft.Content != body) { s.Unpublishable.Add((info.Type, "the draft was changed in the panel and differs from the file")); continue; }
            var result = await PublishAsync(db, draft, null, now, placeHolderValue);
            if (result.Error is { } error) { s.Unpublishable.Add((info.Type, error)); continue; }
            s.Published.Add(info.Type);
        }
        await db.SaveChangesAsync();
        return s;
    }
}
