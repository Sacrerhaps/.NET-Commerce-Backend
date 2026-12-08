using System.Globalization;
using CommerceBackend.Web.Infrastructure;
using CommerceBackend.Web.Infrastructure.Content;
using CommerceBackend.Web.Infrastructure.Panel;
using CommerceBackend.Web.Shared;
using CommerceBackend.Web.Data;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace CommerceBackend.Web.Pages.Admin;

/// <summary>
/// Site settings: a grouped form. The meaning, type, validation, help text, empty behavior and role of a setting live in code
/// (SettingSchema); the value is in the Setting table. A save bumps SettingVersion and the storefront shows the new value on the next request.
/// Roles: Content and Admin can open the page; seeing and writing each group needs the group's own role (including direct POSTs:
/// an unauthorized group gets 403 and nothing is written). Credentials are not in the panel; only defined/not defined and test/live
/// are shown. Changing the IBAN queues an e-mail to all active admins.
/// The notification recipients card shows the e-mail sending status (defined / not defined; SMTP credentials are environment variables) and the number of pending
/// or unsendable e-mails in the queue.
/// </summary>
[Guide("settings")]
public sealed class SettingsModel(CommerceDb db, IAuthorizationService permission, IOptions<EmailSettings> email)
    : PanelPageModel(db)
{
    /// <summary>E-mail sending status and queue counts (notification card; read only for roles that see that card).</summary>
    public sealed record EmailSummary(EmailSendingStatus Status, int Pending, int Unsendable);

    static readonly CultureInfo Tr = CultureInfo.GetCultureInfo("tr-TR");

    /// <summary>One setting in the form: definition, displayed value, version when opened (-1 if there is no row), field error if any.</summary>
    public sealed record Field(SettingDefinition Definition, string Value, long Version, string? Error);

    public sealed record Card(SettingGroup Group, IReadOnlyList<Field> Fields);

    /// <summary>
    /// The form of the saved group. Inner input type: making dictionary properties [BindProperty] directly would let the binder
    /// fall back to an "empty prefix" and fill unrelated form fields (token, MediaId) into the dictionary.
    /// </summary>
    public sealed class SettingInput
    {
        /// <summary>Key of the saved group (hidden field).</summary>
        public string? Group { get; set; }

        /// <summary>key to the value in the form. A key missing from the form means "unchanged" (not written, not deleted).</summary>
        public Dictionary<string, string?> Value { get; set; } = [];

        /// <summary>key to the row version when the form was opened (-1 if there is no row; a key missing from the form also counts as -1).</summary>
        public Dictionary<string, long> Versions { get; set; } = [];

    }

    [BindProperty] public SettingInput Form { get; set; } = new();

    /// <summary>Search text of the share image picker.</summary>
    [BindProperty(SupportsGet = true, Name = "media")] public string? MediaSearch { get; set; }

    /// <summary>Selected media file (share image).</summary>
    [BindProperty] public int? MediaId { get; set; }

    public IReadOnlyList<Card> Cards { get; private set; } = [];
    public MediaPicker? SharePicker { get; private set; }
    public EmailSummary? Email { get; private set; }

    /// <summary>On an error screen, what was typed and the versions of only the sent group are preserved.</summary>
    string? sentGroup;
    readonly Dictionary<string, string> fieldErrors = new(StringComparer.Ordinal);
    readonly List<string> warnings = [];

    public async Task<IActionResult> OnGetAsync()
    {
        await UploadAsync();
        return Page();
    }

    async Task UploadAsync()
    {
        // Binding errors (a broken number and so on) must be visible to the user: no silent 400.
        if (Error is null && !ModelState.IsValid)
            Error = "The form could not be read: " + string.Join(" ", ModelState.Values.SelectMany(v => v.Errors).Select(e => e.ErrorMessage).Where(m => m.Length > 0).Distinct());
        var rows = await Db.Settings.AsNoTracking().ToDictionaryAsync(a => a.Key, StringComparer.Ordinal);
        var cards = new List<Card>();
        foreach (var g in SettingSchema.Groups)
        {
            if (!(await permission.AuthorizeAsync(User, g.Role)).Succeeded) continue; // an unauthorized group is neither shown nor written
            var preserved = sentGroup == g.Key;
            var fields = new List<Field>();
            foreach (var t in SettingSchema.All.Where(x => x.Group == g.Key))
            {
                rows.TryGetValue(t.Key, out var row);
                var value = preserved && Form.Value.TryGetValue(t.Key, out var written) ? written ?? "" : Show(t, row?.Value ?? "");
                var version = preserved ? StartupVersion(t.Key) : row is null ? NoneVersion : VersionValue(row);
                fields.Add(new Field(t, value, version, fieldErrors.GetValueOrDefault(t.Key)));
            }
            cards.Add(new Card(g, fields));
        }
        Cards = cards;
        if (Cards.Any(k => k.Group.Key == "notification"))
        {
            var numbers = await Db.EmailQueue.AsNoTracking()
                .Where(x => x.Status == EmailStatus.Pending || x.Status == EmailStatus.Failed || x.Status == EmailStatus.SendFailed)
                .GroupBy(x => x.Status).Select(g => new { g.Key, Quantity = g.Count() }).ToListAsync();
            Email = new EmailSummary(EmailSendingStatus.Read(email.Value),
                numbers.Where(x => x.Key != EmailStatus.SendFailed).Sum(x => x.Quantity),
                numbers.Where(x => x.Key == EmailStatus.SendFailed).Sum(x => x.Quantity));
        }

        if (Cards.Any(k => k.Group.Key == SettingSchema.Definition("ShareImage").Group))
        {
            rows.TryGetValue("ShareImage", out var p);
            SharePicker = new MediaPicker("Select from the media library", "ShareSelect", new Dictionary<string, string>(), p is null ? NoneVersion : VersionValue(p),
                "media", MediaSearch, new Dictionary<string, string>(), await MediaPicker.SearchAsync(Db, MediaSearch));
        }
    }

    /// <summary>Version of a setting that did not exist when the form was opened.</summary>
    const long NoneVersion = -1;

    long StartupVersion(string key) => Form.Versions.TryGetValue(key, out var s) ? s : NoneVersion;

    /// <summary>How a stored value is shown in the form: amounts with Turkish separators, IBAN in groups of four, others as they are.</summary>
    internal static string Show(SettingDefinition t, string stored)
    {
        if (stored.Length == 0) return "";
        return t.Tip switch
        {
            SettingType.Amount when decimal.TryParse(stored, NumberStyles.Number, CultureInfo.InvariantCulture, out var d) =>
                d.ToString(decimal.Truncate(d) == d ? "N0" : "N2", Tr),
            SettingType.Iban => Iban.Grouped(stored),
            _ => stored,
        };
    }

    /// <summary>Saves one group: validates field by field, writes only what changed, queues an e-mail to admins if the IBAN changed.</summary>
    public async Task<IActionResult> OnPostSaveAsync()
    {
        var group = SettingSchema.Groups.FirstOrDefault(g => g.Key == Form.Group);
        if (group is null) return NotFound();
        if (!(await permission.AuthorizeAsync(User, group.Role)).Succeeded) return Forbid();
        sentGroup = group.Key;

        var definitions = SettingSchema.All.Where(t => t.Group == group.Key && Form.Value.ContainsKey(t.Key)).ToList();
        return await OperationAsync(apply: () => SaveAsync(definitions),
            againShow: async () =>
            {
                await UploadAsync();
                return Page();
            },
            after: () => LocalRedirect("/admin/settings#g-" + group.Key));
    }

    async Task<string?> SaveAsync(List<SettingDefinition> definitions)
    {
        fieldErrors.Clear();
        warnings.Clear();
        var newValues = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var t in definitions)
        {
            var d = SettingSchema.Validate(t, Form.Value.GetValueOrDefault(t.Key));
            if (!d.Valid) { fieldErrors[t.Key] = d.Error!; continue; }
            if (d.Warning is not null) warnings.Add($"{t.Label}: {d.Warning}");
            newValues[t.Key] = d.Value;
        }
        foreach (var (key, error) in SettingSchema.CrossAudit(newValues))
            fieldErrors.TryAdd(key, error);
        if (fieldErrors.Count > 0)
        {
            Error = fieldErrors.Count == 1 ? "Not saved: fix one field." : $"Not saved: fix {fieldErrors.Count} fields.";
            return null;
        }

        var keys = newValues.Keys.ToList();
        var rows = await Db.Settings.Where(a => keys.Contains(a.Key)).ToDictionaryAsync(a => a.Key, StringComparer.Ordinal);
        var changed = new List<(SettingDefinition Definition, string Old, string New)>();
        foreach (var t in definitions)
        {
            var newValue = newValues[t.Key];
            rows.TryGetValue(t.Key, out var row);
            var old = row?.Value ?? "";
            if (old == newValue) continue;

            var startup = StartupVersion(t.Key);
            if (row is null)
            {
                Db.Settings.Add(new Setting { Key = t.Key, Value = newValue });
                // The row did not exist when the form was opened and still does not. (If someone else added it, the query above returns the row.)
            }
            else
            {
                // The row did not exist when the form was opened and now exists: someone else added it.
                if (startup < 0) throw new PanelConflict();
                VersionAudit(row, startup);
                row.Value = newValue;
            }
            changed.Add((t, old, newValue));
        }

        if (changed.Count == 0) return "No change; nothing was saved.";

        var notifications = changed.Where(x => x.Definition.OnChangeNotify).ToList();
        // E-mail to admins about the change (IBAN): the "yes" sent by the confirmation dialog is required; the server checks again (without JS nothing is saved).
        if (notifications.Count > 0 && !ConfirmationGiven())
        {
            Error = "Changing the IBAN cannot be undone and sends an e-mail to admins; press \"Confirm\" in the confirmation window (scripts must be enabled in the browser).";
            return null;
        }
        foreach (var b in notifications)
            await IbanNotificationWriteAsync(b.Definition, b.Old, b.New);

        await Db.SaveChangesAsync();

        var message = changed.Count == 1 ? "Setting saved. It is visible on the site immediately." : $"{changed.Count} settings saved. They are visible on the site immediately.";
        if (notifications.Count > 0) message += " An e-mail to admins was queued.";
        if (warnings.Count > 0) message += " Warning: " + string.Join(" ", warnings);
        return message;
    }

    /// <summary>"Payment details changed" e-mail to all active admins (queued; the record is written in the same SaveChanges as the operation).</summary>
    async Task IbanNotificationWriteAsync(SettingDefinition t, string old, string newValue)
    {
        var admins = await (from u in Db.Users
                                 join ur in Db.UserRoles on u.Id equals ur.UserId
                                 join r in Db.Roles on ur.RoleId equals r.Id
                                 where r.Name == AppRoles.Admin && u.Active && u.Email != null
                                 select u.Email!).Distinct().ToListAsync();
        var kim = User.FindFirst(IdentityClaims.Name)?.Value is { Length: > 0 } name ? $"{name} ({OperationPerformer.Valid.Name})" : OperationPerformer.Valid.Name;
        var time = Clock.TurkeyClock(DateTime.UtcNow).ToString("d MMMM yyyy HH:mm", Tr);
        string View(string s) => s.Length == 0 ? "(empty)" : t.Tip == SettingType.Iban ? Iban.Grouped(s) : s;
        var body = $"Hello,\n\n{kim} changed the payment details of the site on {time}: {t.Label}.\n\n" +
                    $"Old value: {View(old)}\nNew value: {View(newValue)}\n\n" +
                    "If you or your team did not make this change, check the accounts on the Users page right away and restore the old value. " +
                    "Customers read the bank transfer details from this value.\n\nThis e-mail was created automatically by the admin panel.";
        foreach (var recipient in admins)
            OutgoingEmail.Enqueue(Db, recipient, $"{t.Label} changed", body, "iban-changed", "Setting:" + t.Key);
    }

    /// <summary>Makes the share image a 1200 px JPEG of the file selected from the media library.</summary>
    public async Task<IActionResult> OnPostShareSelectAsync()
    {
        var definition = SettingSchema.Definition("ShareImage");
        if (!(await permission.AuthorizeAsync(User, SettingSchema.Group(definition.Group).Role)).Succeeded) return Forbid();
        if (MediaId is not { } id) return BadRequest();

        return await OperationAsync(apply: async () =>
            {
                var media = await Db.MediaFiles.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id && !x.Unused);
                if (media is null) { Error = "The selected image is not in the library."; return null; }
                var path = MediaPath.Jpeg(media.Hash);
                var row = await Db.Settings.SingleOrDefaultAsync(a => a.Key == definition.Key);
                if (row is null) Db.Settings.Add(new Setting { Key = definition.Key, Value = path });
                else
                {
                    if (Version is null or < 0) throw new PanelConflict();
                    VersionAudit(row);
                    if (row.Value == path) return "This image is already the share image.";
                    row.Value = path;
                }
                await Db.SaveChangesAsync();
                return "Share image updated. This image is shown when a link is shared.";
            },
            againShow: async () =>
            {
                await UploadAsync();
                return Page();
            },
            after: () => LocalRedirect("/admin/settings#g-" + definition.Group));
    }
}
