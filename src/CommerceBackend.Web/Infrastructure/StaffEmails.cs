using System.Collections.Frozen;
using CommerceBackend.Web.Data;
using Microsoft.EntityFrameworkCore;

namespace CommerceBackend.Web.Infrastructure;

/// <summary>
/// Staff e-mails: type names, the body rule for types carrying a single-use link, and the frequency limit. The body is plain text,
/// links are absolute (SiteAddress.Absolute).
/// </summary>
public static class StaffEmails
{
    public const string StaffInvite = "staff-invite";
    /// <summary>The staff "forgot password" link; the "account-" prefix counts in the frequency limit.</summary>
    public const string PanelPassword = "account-panel-password";

    /// <summary>Types that carry a single-use link: the body is deleted after sending (or after failing to send).</summary>
    public static readonly FrozenSet<string> HiddenLinkedTypes = new[] { StaffInvite, PanelPassword }.ToFrozenSet(StringComparer.Ordinal);

    public const string HiddenBody = "This e-mail contained a single-use link; the content was deleted after it was sent.";

    /// <summary>No second account e-mail goes to the same address within this time.</summary>
    public static readonly TimeSpan ShortestInterval = TimeSpan.FromMinutes(2);

    /// <summary>At most this many account e-mails go to the same address in 24 hours.</summary>
    public const int DailyLimit = 5;

    public static string TypeName(string type) => type switch
    {
        StaffInvite => "Panel password setup",
        PanelPassword => "Panel password reset",
        _ => type,
    };

    /// <summary>
    /// Can another account e-mail go to this address now: no if one went in the last 2 minutes, or 5 or more went in the last 24 hours.
    /// The caller skips the e-mail silently and gives the screen the same answer (so the form cannot be used to flood an address with e-mail).
    /// </summary>
    public static async Task<bool> SendableAsync(CommerceDb db, string recipient, DateTime now, CancellationToken ct = default)
    {
        var address = recipient.Trim().ToLowerInvariant();
        var times = await db.EmailQueue.AsNoTracking()
            .Where(x => x.Recipient.ToLower() == address && x.Type.StartsWith("account-") && x.Time > now.AddDays(-1))
            .Select(x => x.Time).ToListAsync(ct);
        // Rows added to the queue in the same operation and not yet saved are counted too.
        times.AddRange(db.ChangeTracker.Entries<EmailQueue>().Where(e => e.State == EntityState.Added).Select(e => e.Entity)
            .Where(x => x.Recipient.Trim().ToLowerInvariant() == address && x.Type.StartsWith("account-", StringComparison.Ordinal)).Select(x => x.Time));
        return times.Count < DailyLimit && !times.Any(z => z > now - ShortestInterval);
    }
}
