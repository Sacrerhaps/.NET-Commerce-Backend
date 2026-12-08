using CommerceBackend.Web.Data;
using Microsoft.EntityFrameworkCore;

namespace CommerceBackend.Web.Infrastructure.Content;

/// <summary>
/// Queueing of outgoing e-mail. Only QUEUEING happens here: sending, retrying and logging are in EmailSender (a background job;
/// SMTP is never called inside a request). The row is written in the SaveChanges of the operation that causes it (no separate SaveChanges):
/// if the operation is rolled back the e-mail is not queued, and if it is saved the e-mail is not lost.
/// </summary>
public static class OutgoingEmail
{
    /// <summary>
    /// Adds a row for the recipient (one row per recipient when there are several). If replyAddress is given it becomes the Reply-To
    /// of the e-mail (for a request notification, the address of the person who sent the request).
    /// </summary>
    public static EmailQueue Enqueue(CommerceDb db, string recipient, string subject, string body, string type, string? relatedEntity = null,
        string? replyAddress = null)
    {
        var row = new EmailQueue
        {
            Recipient = recipient.Trim(),
            Subject = subject.Trim(),
            Body = body,
            Type = type,
            RelatedEntity = relatedEntity,
            ReplyAddress = string.IsNullOrWhiteSpace(replyAddress) ? null : replyAddress.Trim(),
            Status = EmailStatus.Pending,
            Time = DateTime.UtcNow,
        };
        db.EmailQueue.Add(row);
        return row;
    }

    /// <summary>
    /// Clears personal data in the e-mail rows of the given records (when a request is deleted or its retention period ends).
    /// Subject and body are replaced by a note and the reply address is emptied. Rows not yet sent will not be sent. If placeHolderRecipient
    /// is given, the recipient address of the selected rows is replaced with it (in rows sent to the customer the recipient is the person themselves).
    /// The caller saves (SaveChanges).
    /// </summary>
    public static async Task PersonalDataClearAsync(CommerceDb db, IReadOnlyCollection<string> relatedAssets, string reason,
        CancellationToken ct = default, string? placeHolderRecipient = null, Func<EmailQueue, bool>? recipientToBeDeleted = null)
    {
        if (relatedAssets.Count == 0) return;
        var keys = relatedAssets.ToList();
        foreach (var e in await db.EmailQueue.Where(x => x.RelatedEntity != null && keys.Contains(x.RelatedEntity)).ToListAsync(ct))
        {
            e.Subject = $"{e.RelatedEntity!.Replace(":", " #", StringComparison.Ordinal)} ({reason})";
            e.Body = $"The content of this e-mail was deleted because it contained personal data ({reason}).";
            e.ReplyAddress = null;
            if (placeHolderRecipient is not null && (recipientToBeDeleted?.Invoke(e) ?? true)) e.Recipient = placeHolderRecipient;
            if (e.Status is EmailStatus.Pending or EmailStatus.Failed)
            {
                e.Status = EmailStatus.SendFailed;
                e.LastError = $"Not sent: {reason}.";
                e.NextAttempt = null;
            }
        }
    }
}

/// <summary>
/// The queue is not a sending archive: finished rows (Sent, SendFailed) are deleted completely after <see cref="RetentionDay"/> days.
/// The period is counted from the time of sending, or for rows that cannot be sent from the time they were queued. Pending rows and rows
/// that will be retried are not touched. Runs once a day together with RequestRetention.
/// </summary>
public static class EmailRetention
{
    public const int RetentionDay = 30;
    const int Batch = 200;

    /// <summary>Deletes rows past the period; returns the number of deleted rows.</summary>
    public static async Task<int> RunAsync(IDbContextFactory<CommerceDb> factory, DateTime now, CancellationToken ct = default)
    {
        var limit = now.AddDays(-RetentionDay);
        var total = 0;
        while (true)
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            var rows = await db.EmailQueue
                .Where(x => (x.Status == EmailStatus.Sent || x.Status == EmailStatus.SendFailed) && (x.SendingTime ?? x.Time) < limit)
                .OrderBy(x => x.Id).Take(Batch).ToListAsync(ct);
            if (rows.Count == 0) return total;
            db.EmailQueue.RemoveRange(rows);
            await db.SaveChangesAsync(ct);
            total += rows.Count;
        }
    }
}
