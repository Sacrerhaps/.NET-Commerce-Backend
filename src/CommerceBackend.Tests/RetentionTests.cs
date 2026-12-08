using CommerceBackend.Tests.Infrastructure;
using CommerceBackend.Web.Infrastructure;
using CommerceBackend.Web.Infrastructure.Content;
using CommerceBackend.Web.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace CommerceBackend.Tests;

/// <summary>Retention periods: finished e-mail rows 30 days, file log 7 days.</summary>
public class RetentionTests
{
    static EmailQueue Row(string recipient, EmailStatus status, DateTime time, DateTime? sending = null) => new()
    {
        Recipient = recipient, Subject = "Subject", Body = "Body", Type = "trial", Status = status, Time = time, SendingTime = sending,
    };

    static List<string> Remaining(CommerceFactory f)
    {
        using var db = f.Db();
        return db.EmailQueue.AsNoTracking().OrderBy(x => x.Id).Select(x => x.Recipient).ToList();
    }

    [Fact]
    public async Task Finished_e_mail_is_deleted_after_thirty_days_pending_is_untouched()
    {
        using var f = new CommerceFactory();
        var now = DateTime.UtcNow;
        var old = now.AddDays(-31);
        var newValue = now.AddDays(-29);
        using (var db = f.Db())
        {
            db.EmailQueue.AddRange(
                Row("old-sent@example.com", EmailStatus.Sent, old, old),
                Row("old-send-failed@example.com", EmailStatus.SendFailed, old),
                Row("new-sent@example.com", EmailStatus.Sent, newValue, newValue),
                Row("new-send-failed@example.com", EmailStatus.SendFailed, newValue),
                Row("old-pending@example.com", EmailStatus.Pending, old),
                Row("old-failed@example.com", EmailStatus.Failed, old));
            db.SaveChanges();
        }

        var factory = f.Services.GetRequiredService<IDbContextFactory<CommerceDb>>();
        Assert.Equal(2, await EmailRetention.RunAsync(factory, now));
        Assert.Equal(["new-sent@example.com", "new-send-failed@example.com", "old-pending@example.com", "old-failed@example.com"], Remaining(f));
        Assert.Equal(0, await EmailRetention.RunAsync(factory, now));
    }

    [Fact]
    public async Task Period_counts_from_the_time_of_sending_late_sent_e_mail_stays_thirty_days()
    {
        using var f = new CommerceFactory();
        var now = DateTime.UtcNow;
        using (var db = f.Db())
        {
            db.EmailQueue.Add(Row("late-gone@example.com", EmailStatus.Sent, now.AddDays(-40), now.AddDays(-5)));
            db.SaveChanges();
        }

        Assert.Equal(0, await EmailRetention.RunAsync(f.Services.GetRequiredService<IDbContextFactory<CommerceDb>>(), now));
        Assert.Equal(["late-gone@example.com"], Remaining(f));
    }

    [Fact]
    public async Task Everything_is_deleted_even_when_the_batch_limit_is_exceeded()
    {
        using var f = new CommerceFactory();
        var now = DateTime.UtcNow;
        using (var db = f.Db())
        {
            db.EmailQueue.AddRange(Enumerable.Range(0, 450).Select(i => Row($"{i}@example.com", EmailStatus.Sent, now.AddDays(-60), now.AddDays(-60))));
            db.SaveChanges();
        }

        Assert.Equal(450, await EmailRetention.RunAsync(f.Services.GetRequiredService<IDbContextFactory<CommerceDb>>(), now));
        Assert.Empty(Remaining(f));
    }

    [Fact]
    public async Task Daily_retention_job_cleans_e_mail_rows_too()
    {
        using var f = new CommerceFactory();
        var old = DateTime.UtcNow.AddDays(-31);
        using (var db = f.Db())
        {
            db.EmailQueue.Add(Row("old@example.com", EmailStatus.Sent, old, old));
            db.SaveChanges();
        }

        var task = new RequestRetention(f.Services.GetRequiredService<IDbContextFactory<CommerceDb>>(), new ConfigurationBuilder().Build(),
            TimeProvider.System, NullLogger<RequestRetention>.Instance);
        await task.StartAsync(CancellationToken.None);
        var end = DateTime.UtcNow.AddSeconds(10);
        while (Remaining(f).Count > 0 && DateTime.UtcNow < end) await Task.Delay(50);
        await task.StopAsync(CancellationToken.None);

        Assert.Empty(Remaining(f));
    }

    [Fact]
    public void File_log_is_kept_for_seven_days() => Assert.Equal(TimeSpan.FromDays(7), Logging.Retention);
}
