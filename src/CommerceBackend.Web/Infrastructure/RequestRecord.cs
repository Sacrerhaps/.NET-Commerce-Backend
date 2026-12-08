using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using CommerceBackend.Web.Infrastructure.Content;
using CommerceBackend.Web.Shared;
using CommerceBackend.Web.Data;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace CommerceBackend.Web.Infrastructure;

// Incoming requests from the forms on the site: the contact form, the message face of the contact card and the corporate quote face.
// Flow: form POST /request (Pages/Request), robot protection (RequestProtection), validation (RequestValidator), the request and its notification
// e-mail are written in a single database transaction (RequestRecord), then the background EmailSender sends the e-mail.
// Configuration (appsettings / environment variable, for example Request__IpLimit):
//   Request:IpLimit         Submissions per IP (per /64 for IPv6) in 10 minutes (default 5); beyond that 429.
//   Request:MinSeconds       Minimum time between opening and submitting the form (default 3); faster counts as a robot.
//   Request:RetentionDay       Personal fields are emptied after this many days (default 730 = 2 years; the data protection retention period).
//   Request:IpKey       Key of the IP digest. If empty, a random one is made at every start: digests are comparable only during that run.
//   Request:AutomaticRetention  if false the retention job does not run (tests call RequestRetention.RunAsync and EmailRetention.RunAsync themselves).

/// <summary>Raw fields from the form.</summary>
public sealed record RequestInput(string? Type, string? Name, string? Phone, string? Email, string? Company, string? Products, string? Message);

/// <summary>Validated and cleaned request fields.</summary>
public sealed record RequestData(RequestType Type, string Name, string? Phone, string? Email, string? Company, string? Products, string? Message);

/// <summary>
/// Server-side validation (required/maxlength in the browser is only a convenience). Required: name; phone or e-mail (one of them);
/// for a contact the message, for a quote the products and quantity. The error key is the form field name (name, phone, email, company, product, message),
/// a general error is under the empty key.
/// </summary>
public static class RequestValidator
{
    public static RequestType? TypeResolve(string? type) => type?.Trim().ToLowerInvariant() switch
    {
        "contact" => RequestType.Contact,
        "quote" => RequestType.Quote,
        _ => null,
    };

    public static string TypeValue(RequestType type) => type == RequestType.Quote ? "quote" : "contact";

    public static (RequestData? Data, IReadOnlyDictionary<string, string> Errors) Validate(RequestInput g)
    {
        var errors = new Dictionary<string, string>(StringComparer.Ordinal);
        if (TypeResolve(g.Type) is not { } type)
        {
            errors[""] = "The form was not recognized; reload the page and send it again.";
            return (null, errors);
        }

        var name = PlainText.SingleRow(g.Name);
        var phone = PlainText.SingleRow(g.Phone);
        var email = PlainText.SingleRow(g.Email);
        var company = type == RequestType.Quote ? PlainText.SingleRow(g.Company) : null;
        var products = type == RequestType.Quote ? PlainText.ManyRow(g.Products) : null;
        var message = PlainText.ManyRow(g.Message);

        if (name is null) errors["name"] = "Enter your name.";
        else if (name.Length > RequestLimits.Name) errors["name"] = $"Name can be at most {RequestLimits.Name} characters.";

        if (phone is not null && !PhoneValid(phone)) errors["phone"] = "Enter the phone number with digits (for example +90 212 555 01 00).";
        if (email is not null && (email.Length > RequestLimits.Email || !SettingSchema.EmailValid(email)))
            errors["email"] = "Enter a valid e-mail address (for example name@company.com).";
        if (phone is null && email is null) errors["phone"] = "Enter a phone number or an e-mail address so that we can reach you.";

        if (company is { Length: > RequestLimits.Company }) errors["company"] = $"Company name can be at most {RequestLimits.Company} characters.";
        if (type == RequestType.Quote)
        {
            if (products is null) errors["product"] = "Enter the products you want and the quantity.";
            else if (products.Length > RequestLimits.Products) errors["product"] = $"Products and quantity can be at most {RequestLimits.Products} characters.";
        }
        else if (message is null) errors["message"] = "Enter your message.";
        if (message is { Length: > RequestLimits.Message }) errors["message"] = $"Message can be at most {RequestLimits.Message} characters.";

        return errors.Count > 0 ? (null, errors) : (new RequestData(type, name!, phone, email, company, products, message), errors);
    }

    /// <summary>Only digits, spaces and + ( ) - . /; 7 to 15 digits.</summary>
    public static bool PhoneValid(string phone) =>
        phone.Length <= RequestLimits.Phone && phone.All(c => char.IsAsciiDigit(c) || c is ' ' or '+' or '(' or ')' or '-' or '.' or '/')
        && phone.Count(char.IsAsciiDigit) is >= 7 and <= 15;
}

/// <summary>
/// Robot protection: the start stamp of the form (a time signed with DataProtection; submissions that are too fast are rejected), the per-IP submission
/// limit (sliding 10 minute window, in memory) and a keyed digest of the IP (the raw IP is not stored with the request). The invisible trap field
/// (honeypot) is in the page model.
/// </summary>
public sealed class RequestProtection
{
    public static readonly TimeSpan IpWindow = TimeSpan.FromMinutes(10);
    const int MaxIpRecords = 10_000;

    public enum StampResult { Valid, Broken, ManyFast }

    readonly IDataProtector protector;
    readonly TimeProvider clock;
    readonly byte[] ipKey;
    readonly ConcurrentDictionary<string, Queue<DateTimeOffset>> submissions = new(StringComparer.Ordinal);

    public RequestProtection(IDataProtectionProvider protection, TimeProvider clock, IConfiguration configuration)
    {
        protector = protection.CreateProtector("Commerce.Request.Stamp");
        this.clock = clock;
        IpLimit = Math.Max(1, configuration.GetValue("Request:IpLimit", 5));
        MinDuration = TimeSpan.FromSeconds(Math.Max(0, configuration.GetValue("Request:MinSeconds", 3)));
        ipKey = configuration["Request:IpKey"] is { Length: > 0 } a ? SHA256.HashData(Encoding.UTF8.GetBytes(a)) : RandomNumberGenerator.GetBytes(32);
    }

    public int IpLimit { get; }
    public TimeSpan MinDuration { get; }

    /// <summary>The hidden "stamp" field of the form: the present time, signed.</summary>
    public string Stamp() => Stamp(clock.GetUtcNow());

    public string Stamp(DateTimeOffset an) => protector.Protect(an.UtcTicks.ToString(CultureInfo.InvariantCulture));

    public StampResult StampAudit(string? stamp)
    {
        if (string.IsNullOrWhiteSpace(stamp)) return StampResult.Broken;
        try
        {
            if (!long.TryParse(protector.Unprotect(stamp), NumberStyles.None, CultureInfo.InvariantCulture, out var ticks)) return StampResult.Broken;
            return clock.GetUtcNow().UtcTicks - ticks < MinDuration.Ticks ? StampResult.ManyFast : StampResult.Valid;
        }
        catch (CryptographicException)
        {
            return StampResult.Broken;
        }
    }

    /// <summary>Is one more submission accepted from this key (IdentitySetup.AttemptKey)? If accepted, it is counted.</summary>
    public bool IpPermissionVar(string key)
    {
        var now = clock.GetUtcNow();
        if (submissions.Count > MaxIpRecords) Clear(now);
        var queue = submissions.GetOrAdd(key, _ => new Queue<DateTimeOffset>());
        lock (queue)
        {
            while (queue.Count > 0 && now - queue.Peek() >= IpWindow) queue.Dequeue();
            if (queue.Count >= IpLimit) return false;
            queue.Enqueue(now);
            return true;
        }
    }

    void Clear(DateTimeOffset now)
    {
        foreach (var (key, queue) in submissions)
        {
            bool old;
            lock (queue) old = queue.Count == 0 || now - queue.Last() >= IpWindow;
            if (old) submissions.TryRemove(key, out _);
        }
    }

    /// <summary>Keyed digest of the IP (16 hex characters): requests from the same source match in the panel, the IP itself cannot be read.</summary>
    public string IpSummary(string key) =>
        Convert.ToHexStringLower(HMACSHA256.HashData(ipKey, Encoding.UTF8.GetBytes(key)))[..16];
}

/// <summary>
/// Writes the request and its notification e-mails in a single database transaction. The recipients are Settings, Notification recipients, Quote and contact
/// request recipients (QuoteNotificationEmail); if empty, no e-mail is written and the request stays only in the panel. The reply address of the e-mail is the e-mail of the
/// request owner, so "Reply" goes straight to them. If the address has a non-ASCII letter before the @ (ayşe@company.com) the mail
/// header cannot carry it: no reply address is set, the address stays only in the body and the body says so.
/// </summary>
public sealed class RequestRecord(SettingReader setting, SiteAddress site)
{
    public const string NotificationType = "request-notification";

    public static string RelatedEntity(int requestId) => "Request:" + requestId.ToString(CultureInfo.InvariantCulture);

    public async Task<Request> SaveAsync(CommerceDb db, RequestData v, string? pageAddress, string? ipSummary, CancellationToken ct = default)
    {
        var recipients = setting.List("QuoteNotificationEmail");
        var strategy = db.Database.CreateExecutionStrategy();
        return await strategy.ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var operation = await db.Database.BeginTransactionAsync(ct);
            var t = new Request
            {
                Type = v.Type, Status = RequestStatus.New, Name = v.Name, Phone = v.Phone, Email = v.Email, Company = v.Company,
                Products = v.Products, Message = v.Message, PageAddress = pageAddress, IpSummary = ipSummary,
            };
            db.Requests.Add(t);
            await db.SaveChangesAsync(ct); // the e-mail contains the request number and the panel link
            if (recipients.Count > 0)
            {
                var subject = RequestEmail.Subject(t);
                var body = RequestEmail.Body(t, site);
                foreach (var recipient in recipients)
                    OutgoingEmail.Enqueue(db, recipient, subject, body, NotificationType, RelatedEntity(t.Id), t.Email);
                await db.SaveChangesAsync(ct);
            }
            await operation.CommitAsync(ct);
            return t;
        });
    }

    /// <summary>
    /// Clears personal data in the e-mail rows of the request (when the request is deleted or its retention period ends): the subject and body are replaced
    /// by a note and the reply address is emptied. Rows not yet sent will not be sent. The caller saves (SaveChanges).
    /// </summary>
    public static Task EmailsClearAsync(CommerceDb db, IReadOnlyCollection<int> requestIds, string reason, CancellationToken ct = default) =>
        OutgoingEmail.PersonalDataClearAsync(db, requestIds.Select(RelatedEntity).ToList(), reason, ct);
}

/// <summary>Subject and plain text body of the request notification e-mail (the HTML version is made from it when sending: EmailMessage).</summary>
public static class RequestEmail
{
    static readonly CultureInfo Tr = CultureInfo.GetCultureInfo("tr-TR");

    public static string TypeName(RequestType type) => type == RequestType.Quote ? "Corporate quote" : "Contact";

    public static string Subject(Request t)
    {
        var kim = t.Company is { Length: > 0 } f ? $"{f} ({t.Name})" : t.Name;
        var title = t.Type == RequestType.Quote ? "New quote request" : "New contact message";
        return PlainText.Shorten(PlainText.SingleRow($"{title} #{t.Id}: {kim}") ?? title, 200);
    }

    public static string Body(Request t, SiteAddress site)
    {
        var b = new StringBuilder();
        b.Append(t.Type == RequestType.Quote
            ? "A new request arrived from the corporate quote form on the site.\n\n"
            : "A new message arrived from the contact form on the site.\n\n");
        b.Append("Request no: ").Append(t.Id.ToString(CultureInfo.InvariantCulture)).Append('\n');
        b.Append("Date: ").Append(Clock.TurkeyClock(t.CreationDate).ToString("d MMMM yyyy HH:mm", Tr)).Append('\n');
        b.Append("Type: ").Append(TypeName(t.Type)).Append('\n');
        if (t.Company is { } company) b.Append("Company: ").Append(company).Append('\n');
        b.Append("Name: ").Append(t.Name).Append('\n');
        if (t.Phone is { } phone) b.Append("Phone: ").Append(phone).Append('\n');
        if (t.Email is { } email) b.Append("E-mail: ").Append(email).Append('\n');
        if (t.PageAddress is { } page) b.Append("Sent from page: ").Append(site.Absolute(page)).Append('\n');
        if (t.Products is { } products) b.Append("\nProducts and quantity:\n").Append(products).Append('\n');
        if (t.Message is { } message) b.Append("\nMessage:\n").Append(message).Append('\n');
        b.Append("\nOpen in the panel: ").Append(site.Absolute("/admin/requests/" + t.Id.ToString(CultureInfo.InvariantCulture))).Append('\n');
        b.Append(t.Email switch
        {
            null => "The requester did not give an e-mail address; reply by phone.\n",
            { } e when !EmailMessage.AddressWritable(e) =>
                "The requester's address cannot be written to the mail header (it has a non-ASCII letter), so a reply to this e-mail will not reach them; type the address from the E-mail line above by hand.\n",
            _ => "If you reply to this e-mail, your reply goes straight to the requester.\n",
        });
        b.Append("\nThis e-mail was created automatically from the site form; the request is also recorded in the panel (Incoming requests).");
        return b.ToString();
    }
}

/// <summary>
/// Data protection retention period: personal fields (name, phone, e-mail, company, products, message, IP digest) of requests older than Request:RetentionDay
/// (default 730) are emptied; type, status, date and page address remain for counting. The copy in e-mail rows is cleaned too.
/// Runs once a day; finished e-mail rows are deleted in the same round (EmailRetention).
/// </summary>
public sealed class RequestRetention(IDbContextFactory<CommerceDb> factory, IConfiguration configuration, TimeProvider clock, ILogger<RequestRetention> log)
    : BackgroundService
{
    public const string AnonymousName = "(anonymized)";
    const int Batch = 200;

    public static int RetentionDay(IConfiguration configuration) => Math.Max(1, configuration.GetValue("Request:RetentionDay", 730));

    protected override async Task ExecuteAsync(CancellationToken stopping)
    {
        if (!(configuration.GetValue<bool?>("Request:AutomaticRetention") ?? true)) return;
        using var timer = new PeriodicTimer(TimeSpan.FromHours(24), clock);
        try
        {
            do
            {
                try
                {
                    var n = await RunAsync(factory, RetentionDay(configuration), clock.GetUtcNow().UtcDateTime, stopping);
                    if (n > 0) log.LogInformation("Personal data of {Quantity} requests past their retention period was emptied.", n);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    log.LogWarning(ex, "The request retention job did not complete; it will be retried tomorrow.");
                }
                try
                {
                    var n = await EmailRetention.RunAsync(factory, clock.GetUtcNow().UtcDateTime, stopping);
                    if (n > 0) log.LogInformation("{Quantity} e-mail rows past their retention period were deleted.", n);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    log.LogWarning(ex, "The e-mail retention job did not complete; it will be retried tomorrow.");
                }
            } while (await timer.WaitForNextTickAsync(stopping));
        }
        catch (OperationCanceledException) { /* closing */ }
    }

    /// <summary>Anonymizes requests past the period; returns the number of cleared requests.</summary>
    public static async Task<int> RunAsync(IDbContextFactory<CommerceDb> factory, int day, DateTime now, CancellationToken ct = default)
    {
        var limit = now.AddDays(-day);
        var total = 0;
        while (true)
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            var requests = await db.Requests.Where(x => x.Anonymization == null && x.CreationDate < limit)
                .OrderBy(x => x.Id).Take(Batch).ToListAsync(ct);
            if (requests.Count == 0) return total;
            foreach (var t in requests) Anonymize(t, now);
            await RequestRecord.EmailsClearAsync(db, requests.Select(x => x.Id).ToList(), "retention period ended", ct);
            await db.SaveChangesAsync(ct);
            total += requests.Count;
        }
    }

    public static void Anonymize(Request t, DateTime now)
    {
        t.Name = AnonymousName;
        t.Phone = null;
        t.Email = null;
        t.Company = null;
        t.Products = null;
        t.Message = null;
        t.IpSummary = null;
        t.Anonymization = now;
    }
}

public static class RequestSetup
{
    public static IServiceCollection AddCommerceRequests(this IServiceCollection services)
    {
        services.AddSingleton<RequestProtection>();
        services.AddSingleton<RequestRecord>();
        services.AddHostedService<RequestRetention>();
        return services;
    }
}
