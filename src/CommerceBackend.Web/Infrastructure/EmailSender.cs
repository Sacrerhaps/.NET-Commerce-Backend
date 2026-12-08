using System.Net;
using System.Net.Mail;
using System.Net.Mime;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.RegularExpressions;
using System.Text.Unicode;
using CommerceBackend.Web.Infrastructure.Content;
using CommerceBackend.Web.Shared;
using CommerceBackend.Web.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace CommerceBackend.Web.Infrastructure;

// Outgoing e-mail: OutgoingEmail.Enqueue writes to the queue and this background job does the sending; SMTP is not called inside a request.
// Credentials are not in the panel or the database; they are environment variables, and the panel only shows "defined / not defined".
// Configuration (environment variables; a double underscore is the configuration separator):
//   Email__Smtp__Server     SMTP server. Use the mail server of your hosting provider so that personal data does not leave the country.
//   Email__Smtp__Port       Default 587.
//   Email__Smtp__Ssl        Default true: STARTTLS on 587. Direct TLS (465) is not supported; if the server does not offer 587, set false with 25.
//   Email__Smtp__User, Email__Smtp__Password   SMTP credentials.
//   Email__Sender         Sender address, for example notifications@example.com (SPF/DKIM must be defined for that domain).
//   Email__SenderName       Sender name; the site name if empty (Settings, SEO and sharing, Site name).
//   Email__TofolderWrite       If set, SMTP is not used and e-mails are written as .eml files to this folder (trial site; takes precedence over SMTP).
//   Email__MaxAttempts      Default 3; retried at growing intervals (2, 10 minutes), then "send-failed".
//   Email__IntervalSecond     How often the queue is checked, default 30.
//   Email__AutomaticSending if false the job does not run (tests call OneTypeAsync themselves).
// If not defined (no server and sender or folder, or the sender address is invalid) nothing is sent; rows wait
// in the queue and requests stay in the panel. A syntax error in the sender address is a configuration error: rows are not marked "send-failed";
// once it is fixed and the application restarts, the waiting ones go out.

/// <summary>"Email" section. See the description at the top of the file.</summary>
public sealed class EmailSettings
{
    public SmtpSettings Smtp { get; set; } = new();
    public string? Sender { get; set; }
    public string? SenderName { get; set; }
    public string? WriteToFolder { get; set; }
    public int MaxAttempts { get; set; } = 3;
    public int IntervalSecond { get; set; } = 30;
    public bool AutomaticSending { get; set; } = true;
}

public sealed class SmtpSettings
{
    public string? Server { get; set; }
    public int Port { get; set; } = 587;
    public bool Ssl { get; set; } = true;
    public string? User { get; set; }
    public string? Password { get; set; }
}

/// <summary>
/// Read-only status shown in the panel: not the credentials themselves, only whether it is defined and by which route. If not defined, the reason
/// is in <see cref="Justification"/> (empty if a setting is missing, written if the sender address is broken).
/// </summary>
public sealed record EmailSendingStatus(bool Defined, string Method, string? Justification = null)
{
    public const string Smtp = "SMTP";
    public const string Folder = "Write to folder (trial)";
    public const string None = "Not defined";
    public const string InvalidSender = "Email:Sender is not a valid e-mail address (it must be ASCII, in the form name@domain.com)";

    public static EmailSendingStatus Read(EmailSettings a)
    {
        if (PlainText.SingleRow(a.Sender) is { } sender && !(SettingSchema.EmailValid(sender) && EmailMessage.AddressWritable(sender)))
            return new(false, None, InvalidSender);
        if (!string.IsNullOrWhiteSpace(a.WriteToFolder)) return new(true, Folder);
        if (!string.IsNullOrWhiteSpace(a.Smtp.Server) && !string.IsNullOrWhiteSpace(a.Sender)) return new(true, Smtp);
        return new(false, None);
    }
}

/// <summary>The layer that carries the e-mail (tests put a fake in its place).</summary>
public interface IEmailTransport
{
    Task SendAsync(MailMessage message, CancellationToken ct);
}

/// <summary>SMTP (STARTTLS) with System.Net.Mail, or .eml files in the Email:WriteToFolder folder.</summary>
public sealed class SmtpTransport(IOptions<EmailSettings> option, IHostEnvironment environment) : IEmailTransport
{
    public async Task SendAsync(MailMessage message, CancellationToken ct)
    {
        var a = option.Value;
        using var client = new SmtpClient();
        if (OperationsSetup.FolderResolve(a.WriteToFolder, environment.ContentRootPath) is { } folder)
        {
            Directory.CreateDirectory(folder);
            client.DeliveryMethod = SmtpDeliveryMethod.SpecifiedPickupDirectory;
            client.PickupDirectoryLocation = folder;
        }
        else
        {
            client.Host = a.Smtp.Server!.Trim();
            client.Port = a.Smtp.Port;
            client.EnableSsl = a.Smtp.Ssl;
            client.Timeout = 30_000;
            if (!string.IsNullOrEmpty(a.Smtp.User))
                client.Credentials = new NetworkCredential(a.Smtp.User, a.Smtp.Password);
        }
        await client.SendMailAsync(message, ct);
    }
}

/// <summary>
/// MailMessage from a queue row: plain text body plus a simple HTML version of the same text, UTF-8. Every value written to a header (subject, addresses,
/// sender name) is reduced to a single line. An invalid recipient is a permanent error; an invalid reply address, or one that cannot be written to a header
/// (non-ASCII letter in the local part), is only skipped: the address stays in the body and the e-mail goes out.
/// </summary>
public static partial class EmailMessage
{
    /// <summary>The recipient address is too broken to send to (retrying is pointless).</summary>
    public sealed class InvalidAddress(string message) : Exception(message);

    /// <summary>
    /// Can the address be written to a mail header: a plain address (no name or extra text; MailAddress silently drops trailing text) and an ASCII local part
    /// (before the @). Headers are seven-bit; if the local part has a letter such as a Turkish s-cedilla or g-breve, System.Net.Mail cannot encode it and sending
    /// fails with SmtpException (a letter in the domain becomes punycode, that is not a problem).
    /// </summary>
    public static bool AddressWritable(string address) => MailAddress.TryCreate(address, out var m) && m.Address == address && m.User.All(char.IsAscii);

    public static MailMessage Create(EmailQueue row, EmailSettings a, string? siteName)
    {
        var recipient = PlainText.SingleRow(row.Recipient);
        if (recipient is null || !SettingSchema.EmailValid(recipient)) throw new InvalidAddress("The recipient address is invalid.");
        var sender = PlainText.SingleRow(a.Sender) ?? (string.IsNullOrWhiteSpace(a.WriteToFolder) ? null : "notification@localhost");
        if (sender is null || !AddressWritable(sender)
            || !MailAddress.TryCreate(sender, PlainText.SingleRow(a.SenderName) ?? PlainText.SingleRow(siteName), out var fromwhom))
            throw new InvalidAddress("The sender address (Email:Sender) is invalid.");

        var message = new MailMessage
        {
            From = fromwhom,
            Subject = PlainText.Shorten(PlainText.SingleRow(row.Subject) ?? "(no subject)", 200),
            SubjectEncoding = Encoding.UTF8,
            HeadersEncoding = Encoding.UTF8,
            Body = row.Body,
            BodyEncoding = Encoding.UTF8,
            IsBodyHtml = false,
        };
        message.To.Add(new MailAddress(recipient));
        if (PlainText.SingleRow(row.ReplyAddress) is { } reply && SettingSchema.EmailValid(reply) && AddressWritable(reply))
            message.ReplyToList.Add(new MailAddress(reply));
        message.AlternateViews.Add(AlternateView.CreateAlternateViewFromString(Html(row.Body), Encoding.UTF8, MediaTypeNames.Text.Html));
        return message;
    }

    [GeneratedRegex(@"^(?<label>[^:\n]{1,30}):[ ](?<value>.+)$")]
    private static partial Regex LabeledRow();

    [GeneratedRegex(@"^(?<label>[^:\n]{1,30}):$")]
    private static partial Regex SearchTitle();

    /// <summary>HTML encoder: Turkish letters stay as they are (not &amp;#x15F;); &lt; &gt; &amp; " ' are encoded.</summary>
    static readonly HtmlEncoder Encoder = HtmlEncoder.Create(UnicodeRanges.All);

    /// <summary>HTML of the plain text: everything is encoded, in "Label: value" lines the label is bold, paragraphs are kept.</summary>
    public static string Html(string body)
    {
        var k = Encoder;
        var b = new StringBuilder("<!doctype html><html lang=\"tr\"><body style=\"font-family:Arial,Helvetica,sans-serif;font-size:14px;line-height:1.6;color:#1a1a1a\">");
        foreach (var paragraph in body.Replace("\r\n", "\n", StringComparison.Ordinal).Split("\n\n"))
        {
            b.Append("<p style=\"margin:0 0 14px\">");
            var rows = paragraph.Split('\n');
            for (var i = 0; i < rows.Length; i++)
            {
                if (i > 0) b.Append("<br>");
                var s = rows[i];
                if (LabeledRow().Match(s) is { Success: true } m)
                    b.Append("<b>").Append(k.Encode(m.Groups["label"].Value)).Append(":</b> ").Append(k.Encode(m.Groups["value"].Value));
                else if (SearchTitle().IsMatch(s))
                    b.Append("<b>").Append(k.Encode(s)).Append("</b>");
                else
                    b.Append(k.Encode(s));
            }
            b.Append("</p>");
        }
        return b.Append("</body></html>").ToString();
    }
}

/// <summary>
/// Sends the queue: Pending rows and Failed rows whose time has come, oldest first, at most <see cref="Batch"/> rows per round; the record is saved after
/// every row (a round cut short does not resend what was already sent). On error: the attempt count grows and the next attempt is after 2 and 10 minutes;
/// when Email:MaxAttempts (3) is reached the row becomes "send-failed" (it can be sent again from the panel). The error is written to the log, the recipient and
/// content are not.
/// </summary>
public sealed class EmailSender(IDbContextFactory<CommerceDb> factory, IEmailTransport transport, IOptions<EmailSettings> option,
    SettingReader setting, TimeProvider clock, ILogger<EmailSender> log) : BackgroundService
{
    public const int Batch = 20;

    public EmailSendingStatus Status => EmailSendingStatus.Read(option.Value);

    /// <summary>Wait after the nth failed attempt: 2, 10, 50 minutes...</summary>
    public static TimeSpan Waiting(int attempt) => TimeSpan.FromMinutes(2 * Math.Pow(5, Math.Max(0, attempt - 1)));

    protected override async Task ExecuteAsync(CancellationToken stopping)
    {
        var a = option.Value;
        if (!a.AutomaticSending) return;
        if (!Status.Defined)
        {
            log.LogWarning("E-mail sending is not defined ({Justification}); e-mails wait in the queue.",
                Status.Justification ?? "none of Email:Smtp:Server with Email:Sender, or Email:WriteToFolder");
            return;
        }
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(Math.Max(5, a.IntervalSecond)), clock);
        try
        {
            do
            {
                try { await OneTypeAsync(stopping); }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    log.LogWarning(ex, "The e-mail queue could not be read; it will be retried in the next round.");
                }
            } while (await timer.WaitForNextTickAsync(stopping));
        }
        catch (OperationCanceledException) { /* closing */ }
    }

    /// <summary>Tries the rows whose time has come once; returns the number sent. If sending is not defined, no row is touched.</summary>
    public async Task<int> OneTypeAsync(CancellationToken ct = default)
    {
        var a = option.Value;
        if (!Status.Defined) return 0;
        await using var db = await factory.CreateDbContextAsync(ct);
        var now = clock.GetUtcNow().UtcDateTime;
        var rows = await db.EmailQueue
            .Where(x => (x.Status == EmailStatus.Pending || x.Status == EmailStatus.Failed) && (x.NextAttempt == null || x.NextAttempt <= now))
            .OrderBy(x => x.Id).Take(Batch).ToListAsync(ct);
        var sent = 0;
        var max = Math.Max(1, a.MaxAttempts);
        foreach (var s in rows)
        {
            s.Attempt++;
            try
            {
                using var message = EmailMessage.Create(s, a, setting.Text("SiteName"));
                await transport.SendAsync(message, ct);
                s.Status = EmailStatus.Sent;
                s.SendingTime = clock.GetUtcNow().UtcDateTime;
                s.LastError = null;
                s.NextAttempt = null;
                sent++;
            }
            catch (EmailMessage.InvalidAddress ex)
            {
                s.Status = EmailStatus.SendFailed;
                s.LastError = ex.Message;
                s.NextAttempt = null;
                log.LogError("E-mail #{Id} cannot be sent: {Error}", s.Id, ex.Message);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                s.LastError = PlainText.Shorten(ex.GetBaseException().Message, 2000);
                if (s.Attempt >= max)
                {
                    s.Status = EmailStatus.SendFailed;
                    s.NextAttempt = null;
                    log.LogError(ex, "E-mail #{Id} also failed on attempt {Attempt}; moved to unsendable.", s.Id, s.Attempt);
                }
                else
                {
                    s.Status = EmailStatus.Failed;
                    s.NextAttempt = now + Waiting(s.Attempt);
                    log.LogWarning(ex, "E-mail #{Id} failed ({Attempt}/{Max}); it will be retried.", s.Id, s.Attempt, max);
                }
            }
            // A single-use link (verification, password reset) is not left in a finished row: no open link should remain in the database or backups.
            if (s.Status is EmailStatus.Sent or EmailStatus.SendFailed && StaffEmails.HiddenLinkedTypes.Contains(s.Type))
                s.Body = StaffEmails.HiddenBody;
            await db.SaveChangesAsync(CancellationToken.None);
        }
        return sent;
    }
}

public static class EmailSetup
{
    public static IServiceCollection AddCommerceEmail(this IServiceCollection services)
    {
        services.AddOptions<EmailSettings>().BindConfiguration("Email");
        services.AddSingleton<IEmailTransport, SmtpTransport>();
        services.AddSingleton<EmailSender>();
        services.AddHostedService(sp => sp.GetRequiredService<EmailSender>());
        return services;
    }
}
