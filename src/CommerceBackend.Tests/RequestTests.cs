using System.Net;
using System.Net.Mail;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using CommerceBackend.Tests.Infrastructure;
using CommerceBackend.Web.Infrastructure;
using CommerceBackend.Web.Infrastructure.Content;
using CommerceBackend.Web.Shared;
using CommerceBackend.Web.Pages;
using CommerceBackend.Web.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using static CommerceBackend.Tests.Infrastructure.EditorForm;

namespace CommerceBackend.Tests;

/// <summary>
/// Incoming requests from the site forms and the outgoing e-mail queue: POST /request validation, robot protection
/// (trap field, start stamp, IP limit, form token), recording the request and queueing the notification e-mail, scripted (JSON) and
/// scriptless (POST-redirect-GET) submission, header injection, the queue sender (waiting without SMTP, retries, writing to a folder),
/// the data protection retention period and the Incoming requests panel page.
/// </summary>
public class RequestTests
{
    const string Recipient = "notifications@example.com";

    // --- Validation and cleanup (pure rules) -------------------------------------------------------------------------------------

    static RequestInput Input(string type = "contact", string? name = "Jane Doe", string? phone = "+90 212 555 01 00", string? email = "jane@example.com",
        string? company = null, string? product = null, string? message = "Hello") => new(type, name, phone, email, company, product, message);

    [Fact]
    public void Validation_checks_required_fields_contact_details_and_limits()
    {
        var (data, errors) = RequestValidator.Validate(Input());
        Assert.Empty(errors);
        Assert.Equal(RequestType.Contact, data!.Type);

        Assert.Equal("Enter your name.", RequestValidator.Validate(Input(name: "  ")).Errors["name"]);
        Assert.Contains("phone number or an e-mail address", RequestValidator.Validate(Input(phone: null, email: " ")).Errors["phone"], StringComparison.Ordinal);
        Assert.True(RequestValidator.Validate(Input(phone: null)).Errors.Count == 0);              // an e-mail alone is enough
        Assert.True(RequestValidator.Validate(Input(email: null)).Errors.Count == 0);           // a phone alone is enough
        Assert.True(RequestValidator.Validate(Input(phone: "12345")).Errors.ContainsKey("phone"));     // fewer than 7 digits
        Assert.True(RequestValidator.Validate(Input(phone: "0212 ABC 01 00")).Errors.ContainsKey("phone"));
        Assert.True(RequestValidator.Validate(Input(email: "jane@example")).Errors.ContainsKey("email"));
        Assert.Equal("Enter your message.", RequestValidator.Validate(Input(message: "\n \n")).Errors["message"]);
        Assert.True(RequestValidator.Validate(Input(name: new string('a', RequestLimits.Name + 1))).Errors.ContainsKey("name"));
        Assert.True(RequestValidator.Validate(Input(message: new string('m', RequestLimits.Message + 1))).Errors.ContainsKey("message"));
        Assert.True(RequestValidator.Validate(Input(type: "whatsapp")).Errors.ContainsKey(""));     // unrecognized form

        // Quote: products and quantity are required, the message is not; in the contact form the company and product fields are ignored.
        Assert.Equal("Enter the products you want and the quantity.", RequestValidator.Validate(Input(type: "quote", message: null)).Errors["product"]);
        var (quote, _) = RequestValidator.Validate(Input(type: "quote", company: " Example  Co. ", product: "12 chair\r\n4 desk", message: null));
        Assert.Equal(("Example Co.", "12 chair\n4 desk"), (quote!.Company, quote.Products));
        var (contact, _) = RequestValidator.Validate(Input(company: "Hidden", product: "x"));
        Assert.Null(contact!.Company);
        Assert.Null(contact.Products);
    }

    [Fact]
    public void Single_line_cleanup_drops_line_breaks_and_invisible_characters_multi_line_keeps_paragraphs()
    {
        Assert.Equal("Ali Bcc: bad@example.com", PlainText.SingleRow("Ali\r\nBcc: bad@example.com"));
        Assert.Equal("Ali Veli", PlainText.SingleRow(" Ali \t\u0000 Veli "));
        Assert.Equal("evil.com", PlainText.SingleRow("\u202Eevil.com\u200B"));                     // direction-changing and zero-width characters
        Assert.Null(PlainText.SingleRow(" \r\n "));
        Assert.Equal("one\n\ntwo\nthree", PlainText.ManyRow("one  \r\n\r\n\r\n\r\ntwo\rthree\u0007"));
    }

    [Fact]
    public void E_mail_message_reduces_the_subject_to_one_line_validates_the_reply_address_and_encodes_the_html_version()
    {
        var a = new EmailSettings { Sender = "notifications@example.com", Smtp = { Server = "smtp.example.com" } };
        var row = new EmailQueue
        {
            Recipient = Recipient, Subject = "New request\r\nBcc: bad@example.com", Body = "Name: <b>Ali</b>\n\nMessage:\nhello & goodbye", Type = "trial",
            ReplyAddress = "ali@example.com",
        };
        using (var m = EmailMessage.Create(row, a, "Example Furniture Co."))
        {
            Assert.Equal("New request Bcc: bad@example.com", m.Subject);
            Assert.Empty(m.Bcc);
            Assert.Equal(Recipient, Assert.Single(m.To).Address);
            Assert.Equal("ali@example.com", Assert.Single(m.ReplyToList).Address);
            Assert.Equal("Example Furniture Co.", m.From!.DisplayName);
            Assert.False(m.IsBodyHtml);
            var html = new StreamReader(Assert.Single(m.AlternateViews).ContentStream).ReadToEnd();
            Assert.Contains("<b>Name:</b> &lt;b&gt;Ali&lt;/b&gt;", html);
            Assert.Contains("hello &amp; goodbye", html);
        }

        row.ReplyAddress = "ali@example.com\r\nBcc: bad@example.com";                                 // an invalid reply address is skipped
        using (var m = EmailMessage.Create(row, a, null)) Assert.Empty(m.ReplyToList);

        row.Recipient = "nobody";
        Assert.Throws<EmailMessage.InvalidAddress>(() => EmailMessage.Create(row, a, null));
        Assert.NotNull(PageAddresses.SlugError("request"));                                        // /request is the post endpoint and cannot be the address of a free page
    }

    // --- Storefront: POST /request ------------------------------------------------------------------------------------------------------

    /// <summary>A factory with the panel on; the notification recipient is written (there is no site form: POST /request is tested directly).</summary>
    static Task<CommerceFactory> SetupAsync(string? recipients = Recipient, params (string Key, string Value)[] configuration)
    {
        var f = Panel.Factory();
        foreach (var (k, v) in configuration) f.Settings[k] = v;
        if (recipients is not null) SettingWrite(f, ("QuoteNotificationEmail", recipients));
        return Task.FromResult(f);
    }

    static void SettingWrite(CommerceFactory f, params (string Key, string Value)[] settings)
    {
        using var db = f.Db();
        foreach (var (a, d) in settings)
        {
            var row = db.Settings.SingleOrDefault(x => x.Key == a);
            if (row is null) db.Settings.Add(new Setting { Key = a, Value = d });
            else row.Value = d;
        }
        db.SaveChanges();
    }

    /// <summary>
    /// The set of fields a browser would send: the form token is taken from the login page (there is no site form; the token matches the cookie and is not tied to a path),
    /// the start stamp is made "opened 10 seconds ago". identity: the quote form if k-quote-form, otherwise the contact form.
    /// </summary>
    static async Task<(string Token, List<KeyValuePair<string, string>> Fields)> FormAsync(CommerceFactory f, HttpClient c, string identity = "k-contact-form",
        bool stampOld = true)
    {
        var login = await c.GetStringAsync("/admin/login");
        var stamp = f.Services.GetRequiredService<RequestProtection>().Stamp(stampOld ? DateTimeOffset.UtcNow.AddSeconds(-10) : DateTimeOffset.UtcNow);
        List<KeyValuePair<string, string>> fields =
        [
            new("type", identity == "k-quote-form" ? "quote" : "contact"), new("name", ""), new("phone", ""), new("email", ""), new("company", ""),
            new("product", ""), new("message", ""), new("web", ""), new("stamp", stamp), new("source", identity), new("return", "/contact"),
        ];
        return (Panel.Token(login), fields);
    }

    static List<KeyValuePair<string, string>> Fill(List<KeyValuePair<string, string>> fields, params (string Name, string Value)[] values)
    {
        foreach (var (name, value) in values) Change(fields, name, value);
        return fields;
    }

    static Task<HttpResponseMessage> PostAsync(HttpClient c, IEnumerable<KeyValuePair<string, string>> fields, string? token, bool json = true)
    {
        var body = token is null ? fields : fields.Append(new("__RequestVerificationToken", token));
        var request = new HttpRequestMessage(HttpMethod.Post, "/request") { Content = new FormUrlEncodedContent(body) };
        if (json) request.Headers.Accept.ParseAdd("application/json");
        return c.SendAsync(request);
    }

    static async Task<JsonNode> JsonAsync(HttpResponseMessage r) => JsonNode.Parse(await r.Content.ReadAsStringAsync())!;

    [Fact]
    public async Task Scripted_submission_records_the_request_writes_a_queue_row_for_each_recipient_and_the_reply_address_is_the_requester()
    {
        using var f = await SetupAsync(Recipient + ", sales@example.com");
        var c = f.Client();
        var (token, fields) = await FormAsync(f, c);
        var r = await PostAsync(c, Fill(fields, ("name", "Jane Doe"), ("phone", "+90 212 555 01 00"), ("email", "jane@example.com"), ("message", "Chair dimensions?\nThank you")), token);
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        var j = await JsonAsync(r);
        Assert.True(j["done"]!.GetValue<bool>());
        Assert.Equal(RequestModel.SuccessMessage(RequestType.Contact), j["message"]!.GetValue<string>());

        using var db = f.Db();
        var t = await db.Requests.AsNoTracking().SingleAsync();
        Assert.Equal((RequestType.Contact, RequestStatus.New, "Jane Doe", "+90 212 555 01 00", "jane@example.com", "Chair dimensions?\nThank you", "/contact"),
            (t.Type, t.Status, t.Name, t.Phone, t.Email, t.Message, t.PageAddress));
        Assert.Matches("^[0-9a-f]{16}$", t.IpSummary!);                                               // a keyed digest, not the IP itself

        var emails = await db.EmailQueue.AsNoTracking().OrderBy(x => x.Id).ToListAsync();
        Assert.Equal([Recipient, "sales@example.com"], emails.Select(x => x.Recipient));
        foreach (var e in emails)
        {
            Assert.Equal((EmailStatus.Pending, RequestRecord.NotificationType, "Request:" + t.Id, "jane@example.com"), (e.Status, e.Type, e.RelatedEntity, e.ReplyAddress));
            Assert.Equal($"New contact message #{t.Id}: Jane Doe", e.Subject);
            Assert.Contains("Name: Jane Doe\n", e.Body);
            Assert.Contains("Phone: +90 212 555 01 00\n", e.Body);
            Assert.Contains("\nMessage:\nChair dimensions?\nThank you\n", e.Body);
            Assert.Contains("Sent from page: http://localhost/contact", e.Body);
            Assert.Contains($"Open in the panel: http://localhost/admin/requests/{t.Id}", e.Body);
        }
    }

    [Fact]
    public async Task Quote_form_is_recorded_with_company_and_products_header_injection_collapses_to_one_line()
    {
        using var f = await SetupAsync();
        var c = f.Client();
        var (token, fields) = await FormAsync(f, c, "k-quote-form");
        Assert.Equal("quote", Take(fields, "type"));
        var r = await PostAsync(c, Fill(fields, ("company", "Example Co."), ("name", "Ali\r\nBcc: bad@example.com"), ("email", "ali@example.com"),
            ("phone", ""), ("product", "12 manager chair"), ("message", "")), token);
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.Equal(RequestModel.SuccessMessage(RequestType.Quote), (await JsonAsync(r))["message"]!.GetValue<string>());

        using var db = f.Db();
        var t = await db.Requests.AsNoTracking().SingleAsync();
        Assert.Equal((RequestType.Quote, "Example Co.", "Ali Bcc: bad@example.com", "12 manager chair", (string?)null, (string?)null),
            (t.Type, t.Company, t.Name, t.Products, t.Message, t.Phone));
        var e = await db.EmailQueue.AsNoTracking().SingleAsync();
        Assert.Equal($"New quote request #{t.Id}: Example Co. (Ali Bcc: bad@example.com)", e.Subject);
        Assert.DoesNotContain('\n', e.Subject);
        Assert.Contains("\nProducts and quantity:\n12 manager chair\n", e.Body);
    }

    [Fact]
    public async Task When_the_recipient_setting_is_empty_the_request_is_still_recorded_and_no_e_mail_is_queued()
    {
        using var f = await SetupAsync(recipients: null);
        var c = f.Client();
        var (token, fields) = await FormAsync(f, c);
        var r = await PostAsync(c, Fill(fields, ("name", "Jane"), ("email", "jane@example.com"), ("message", "Hello")), token);
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        using var db = f.Db();
        Assert.Single(db.Requests);
        Assert.Empty(db.EmailQueue);
    }

    [Fact]
    public async Task Missing_field_returns_400_with_field_errors_and_nothing_is_recorded()
    {
        using var f = await SetupAsync();
        var c = f.Client();
        var (token, fields) = await FormAsync(f, c);
        var r = await PostAsync(c, Fill(fields, ("name", ""), ("phone", ""), ("email", ""), ("message", "Hello")), token);
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        var j = await JsonAsync(r);
        Assert.False(j["done"]!.GetValue<bool>());
        Assert.Equal("Enter your name.", j["fields"]!["name"]!.GetValue<string>());
        Assert.Contains("phone number or an e-mail address", j["fields"]!["phone"]!.GetValue<string>(), StringComparison.Ordinal);
        using var db = f.Db();
        Assert.Empty(db.Requests);
        Assert.Empty(db.EmailQueue);
    }

    [Fact]
    public async Task When_the_trap_field_is_filled_a_success_like_reply_is_given_and_nothing_is_recorded()
    {
        using var f = await SetupAsync();
        var c = f.Client();
        var (token, fields) = await FormAsync(f, c);
        var r = await PostAsync(c, Fill(fields, ("web", "http://spam.example"), ("name", "Robot"), ("email", "r@example.com"), ("message", "spam")), token);
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.True((await JsonAsync(r))["done"]!.GetValue<bool>());
        using var db = f.Db();
        Assert.Empty(db.Requests);
        Assert.Empty(db.EmailQueue);
    }

    [Fact]
    public async Task Too_fast_or_broken_stamp_submission_is_rejected()
    {
        using var f = await SetupAsync();
        var c = f.Client();
        var (token, fields) = await FormAsync(f, c, stampOld: false);                          // the page was opened just now
        var fast = await PostAsync(c, Fill(fields, ("name", "Jane"), ("email", "jane@example.com"), ("message", "Hello")), token);
        Assert.Equal(HttpStatusCode.BadRequest, fast.StatusCode);
        Assert.Contains("too fast", (await JsonAsync(fast))["message"]!.GetValue<string>(), StringComparison.Ordinal);

        var broken = await PostAsync(c, Fill(fields, ("stamp", "fabricated")), token);
        Assert.Equal(HttpStatusCode.BadRequest, broken.StatusCode);
        Assert.Contains("may have expired", (await JsonAsync(broken))["message"]!.GetValue<string>(), StringComparison.Ordinal);
        using var db = f.Db();
        Assert.Empty(db.Requests);
    }

    [Fact]
    public async Task Exceeding_the_per_ip_submission_limit_returns_429()
    {
        using var f = await SetupAsync(Recipient, ("Request:IpLimit", "2"));
        var c = f.Client();
        var (token, fields) = await FormAsync(f, c);
        Fill(fields, ("name", "Jane"), ("email", "jane@example.com"), ("message", "Hello"));
        Assert.Equal(HttpStatusCode.OK, (await PostAsync(c, fields, token)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await PostAsync(c, fields, token)).StatusCode);
        var third = await PostAsync(c, fields, token);
        Assert.Equal(HttpStatusCode.TooManyRequests, third.StatusCode);
        Assert.Equal("600", third.Headers.RetryAfter!.ToString());
        using var db = f.Db();
        Assert.Equal(2, db.Requests.Count());
    }

    [Fact]
    public async Task Submission_without_a_form_token_is_rejected_and_get_is_404()
    {
        using var f = await SetupAsync();
        var c = f.Client();
        var (_, fields) = await FormAsync(f, c);
        var r = await PostAsync(c, Fill(fields, ("name", "Jane"), ("email", "jane@example.com"), ("message", "Hello")), token: null, json: false);
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        Assert.Contains("Request could not be verified", await r.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.NotFound, (await c.GetAsync("/request")).StatusCode);
        using var db = f.Db();
        Assert.Empty(db.Requests);
    }

    [Fact]
    public async Task Scriptless_submission_redirects_to_the_same_page_and_the_success_message_shows_once_in_place_of_the_form()
    {
        using var f = await SetupAsync();
        var c = f.Client();
        var (token, fields) = await FormAsync(f, c, "k-quote-form");
        var r = await PostAsync(c, Fill(fields, ("name", "Jane"), ("phone", "+90 212 555 01 00"), ("product", "4 desk")), token, json: false);
        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
        Assert.Equal("/contact#k-quote-form", Panel.Path(r));

        using var db = f.Db();
        Assert.Single(db.Requests);
    }

    [Fact]
    public async Task On_a_scriptless_error_a_small_error_page_is_rendered_and_the_form_is_not_redrawn()
    {
        using var f = await SetupAsync();
        var c = f.Client();
        var (token, fields) = await FormAsync(f, c);
        var r = await PostAsync(c, Fill(fields, ("name", "Jane <Doe>"), ("phone", "abc"), ("email", ""), ("message", "My message")), token, json: false);
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        var html = await r.Content.ReadAsStringAsync();
        Assert.Contains("<h1>Your message could not be sent</h1>", html);
        Assert.Contains("The form has a missing or faulty field", html, StringComparison.Ordinal);
        Assert.DoesNotContain("<form", html);                                                       // the error page does not redraw the form
        Assert.Contains("<a href=\"/contact\">Go back to the page</a>", html);
        using var db = f.Db();
        Assert.Empty(db.Requests);
    }

    [Fact]
    public void Return_path_is_only_a_site_path()
    {
        Assert.Equal("/contact", RequestModel.SiteWithinPath("/contact?x=1#quote"));
        foreach (var bad in new[] { "https://bad.example/", "//bad.example", "/\\bad", "contact", null, "/a b" })
            Assert.Equal("/", RequestModel.SiteWithinPath(bad));
    }

    // --- Queue sender ---------------------------------------------------------------------------------------------------------

    sealed record OutgoingMessage(string Recipient, string Subject, string? Reply, string Body);

    sealed class FakeTransport : IEmailTransport
    {
        public List<OutgoingMessage> Outgoing { get; } = [];
        public Exception? Error { get; set; }

        public Task SendAsync(MailMessage message, CancellationToken ct)
        {
            if (Error is not null) throw Error;
            Outgoing.Add(new(message.To.Single().Address, message.Subject, message.ReplyToList.SingleOrDefault()?.Address, message.Body));
            return Task.CompletedTask;
        }
    }

    static EmailSender Sender(TestDb t, IEmailTransport transport, EmailSettings settings, TimeProvider clock, ILogger<EmailSender>? log = null)
    {
        var factory = new ConfiguredFactory(t);
        return new EmailSender(factory, transport, Options.Create(settings),
            new SettingReader(factory, t.SettingVersion, clock, NullLogger<SettingReader>.Instance), clock, log ?? NullLogger<EmailSender>.Instance);
    }

    sealed class CollectingLog : ILogger<EmailSender>
    {
        public List<(LogLevel Level, string Message)> Records { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Records.Add((logLevel, formatter(state, exception)));
    }

    static long Enqueue(TestDb t, string recipient = Recipient)
    {
        using var db = t.New();
        var e = OutgoingEmail.Enqueue(db, recipient, "Subject", "Body", "trial", "Request:1", "ali@example.com");
        db.SaveChanges();
        return e.Id;
    }

    [Fact]
    public async Task When_sending_is_not_defined_queued_e_mail_waits_and_no_row_is_touched()
    {
        using var t = new TestDb();
        Enqueue(t);
        var transport = new FakeTransport();
        var g = Sender(t, transport, new EmailSettings(), new ManualClock());
        Assert.False(g.Status.Defined);
        Assert.Equal(EmailSendingStatus.None, g.Status.Method);
        Assert.Equal(0, await g.OneTypeAsync());
        Assert.Empty(transport.Outgoing);
        using var db = t.New();
        var e = db.EmailQueue.Single();
        Assert.Equal((EmailStatus.Pending, 0, (DateTime?)null), (e.Status, e.Attempt, e.NextAttempt));

        // A server without a sender is not defined either; writing to a folder is enough on its own.
        Assert.False(EmailSendingStatus.Read(new EmailSettings { Smtp = { Server = "smtp.example.com" } }).Defined);
        Assert.Equal(EmailSendingStatus.Smtp, EmailSendingStatus.Read(new EmailSettings { Smtp = { Server = "smtp.example.com" }, Sender = "a@example.com" }).Method);
        Assert.Equal(EmailSendingStatus.Folder, EmailSendingStatus.Read(new EmailSettings { WriteToFolder = "/tmp/x", Smtp = { Server = "smtp.example.com" } }).Method);
    }

    [Fact]
    public async Task Failed_sending_is_retried_at_growing_intervals_and_becomes_failed_after_the_third_attempt()
    {
        using var t = new TestDb();
        Enqueue(t);
        var clock = new ManualClock();
        var transport = new FakeTransport { Error = new SmtpException("Server did not respond") };
        var g = Sender(t, transport, new EmailSettings { Smtp = { Server = "smtp.example.com" }, Sender = "notification@example.com" }, clock);

        EmailQueue Row() { using var db = t.New(); return db.EmailQueue.AsNoTracking().Single(); }

        Assert.Equal(0, await g.OneTypeAsync());
        var e = Row();
        Assert.Equal((EmailStatus.Failed, 1, "Server did not respond"), (e.Status, e.Attempt, e.LastError));
        Assert.Equal(clock.GetUtcNow().UtcDateTime + TimeSpan.FromMinutes(2), e.NextAttempt!.Value, TimeSpan.FromSeconds(1));

        await g.OneTypeAsync();                                                                      // the time has not come: not tried
        Assert.Equal(1, Row().Attempt);

        clock.Forward(TimeSpan.FromMinutes(3));
        await g.OneTypeAsync();
        e = Row();
        Assert.Equal((EmailStatus.Failed, 2), (e.Status, e.Attempt));
        Assert.Equal(clock.GetUtcNow().UtcDateTime + TimeSpan.FromMinutes(10), e.NextAttempt!.Value, TimeSpan.FromSeconds(1));

        clock.Forward(TimeSpan.FromMinutes(11));
        await g.OneTypeAsync();
        e = Row();
        Assert.Equal((EmailStatus.SendFailed, 3, (DateTime?)null), (e.Status, e.Attempt, e.NextAttempt));

        clock.Forward(TimeSpan.FromDays(1));
        transport.Error = null;
        Assert.Equal(0, await g.OneTypeAsync());                                                     // an unsendable row is not retried by itself
        Assert.Empty(transport.Outgoing);
    }

    [Fact]
    public async Task Valid_row_is_sent_and_an_invalid_recipient_fails_immediately()
    {
        using var t = new TestDb();
        Enqueue(t);
        Enqueue(t, "nobody");
        var clock = new ManualClock();
        var transport = new FakeTransport();
        var g = Sender(t, transport, new EmailSettings { Smtp = { Server = "smtp.example.com" }, Sender = "notification@example.com" }, clock);
        Assert.Equal(1, await g.OneTypeAsync());
        Assert.Equal(new OutgoingMessage(Recipient, "Subject", "ali@example.com", "Body"), Assert.Single(transport.Outgoing));
        using var db = t.New();
        var rows = db.EmailQueue.AsNoTracking().OrderBy(x => x.Id).ToList();
        Assert.Equal((EmailStatus.Sent, 1), (rows[0].Status, rows[0].Attempt));
        Assert.NotNull(rows[0].SendingTime);
        Assert.Equal((EmailStatus.SendFailed, "The recipient address is invalid."), (rows[1].Status, rows[1].LastError));
    }

    [Fact]
    public async Task A_broken_sender_address_makes_sending_not_defined_rows_are_not_touched_and_the_reason_is_logged()
    {
        // Syntax error (no @), no domain, a letter that does not fit the header, a second address smuggled in with a line break: all are configuration errors.
        // Turkish-locale input: the third value has Turkish letters before the @.
        foreach (var bad in new[] { "notification.example.com", "notification@", "çağrı@example.com", "notification@example.com\r\nBcc: bad@example.com" })
        {
            using var t = new TestDb();
            Enqueue(t);
            Enqueue(t, "second@example.com");
            var transport = new FakeTransport();
            var log = new CollectingLog();
            var g = Sender(t, transport, new EmailSettings { Smtp = { Server = "smtp.example.com" }, Sender = bad }, new ManualClock(), log);
            Assert.False(g.Status.Defined, bad);
            Assert.Equal((EmailSendingStatus.None, EmailSendingStatus.InvalidSender), (g.Status.Method, g.Status.Justification));

            Assert.Equal(0, await g.OneTypeAsync());
            Assert.Empty(transport.Outgoing);
            using (var db = t.New())
                Assert.All(db.EmailQueue.AsNoTracking(), e => Assert.Equal((EmailStatus.Pending, 0, (DateTime?)null, (string?)null), (e.Status, e.Attempt, e.NextAttempt, e.LastError)));

            await g.StartAsync(CancellationToken.None);
            await g.ExecuteTask!;
            var warning = Assert.Single(log.Records);
            Assert.Equal(LogLevel.Warning, warning.Level);
            Assert.Contains("Email:Sender is not a valid e-mail address", warning.Message, StringComparison.Ordinal);
            await g.StopAsync(CancellationToken.None);
        }

        // With writing to a folder, a broken sender counts as not defined too; with a valid sender, sending is defined again.
        var foldered = EmailSendingStatus.Read(new EmailSettings { WriteToFolder = "/tmp/x", Sender = "broken" });
        Assert.False(foldered.Defined);
        Assert.Equal(EmailSendingStatus.InvalidSender, foldered.Justification);
        // A sender with the dot forgotten in the domain is a configuration error too: the server would reject it and rows would fail for nothing.
        Assert.False(EmailSendingStatus.Read(new EmailSettings { Smtp = { Server = "smtp.example.com" }, Sender = "notifications@examplecom" }).Defined);
        var good = EmailSendingStatus.Read(new EmailSettings { Smtp = { Server = "smtp.example.com" }, Sender = "notification@example.com" });
        Assert.Equal((true, EmailSendingStatus.Smtp, (string?)null), (good.Defined, good.Method, good.Justification));
    }

    [Fact]
    public void Reply_address_is_added_only_if_the_local_part_is_ASCII_a_non_ASCII_address_is_skipped_and_the_e_mail_is_still_made()
    {
        var a = new EmailSettings { Sender = "notifications@example.com", Smtp = { Server = "smtp.example.com" } };
        // Turkish-locale input: Turkish letters in the local part of the address.
        var row = new EmailQueue { Recipient = Recipient, Subject = "Subject", Body = "E-mail: ayşe@company.com", Type = "trial", ReplyAddress = "ayşe@company.com" };
        using (var m = EmailMessage.Create(row, a, null))
        {
            Assert.Empty(m.ReplyToList);
            Assert.Equal(Recipient, Assert.Single(m.To).Address);
            Assert.Contains("ayşe@company.com", m.Body, StringComparison.Ordinal);                  // the address stays in the body
        }

        row.ReplyAddress = "jane@company.com";
        using (var m = EmailMessage.Create(row, a, null)) Assert.Equal("jane@company.com", Assert.Single(m.ReplyToList).Address);
        row.ReplyAddress = "ayşe@çatı.com";                                                      // only a letter in the domain is not a problem (punycode)
        Assert.False(EmailMessage.AddressWritable("ayşe@çatı.com"));                            // but the local part still contains ş
        row.ReplyAddress = "jane@çatı.com";
        using (var m = EmailMessage.Create(row, a, null)) Assert.Single(m.ReplyToList);
        Assert.False(EmailMessage.AddressWritable("nobody"));
    }

    [Fact]
    public async Task A_request_with_a_non_ASCII_local_part_in_the_e_mail_is_not_lost_the_notification_goes_out_and_no_reply_address_is_set()
    {
        using var folder = new TemporaryFolder();
        using var f = await SetupAsync(Recipient, ("Email:WriteToFolder", folder.Alt("outgoing")));
        var c = f.Client();
        var (token, fields) = await FormAsync(f, c);
        // Turkish-locale input: a Turkish letter before the @.
        Assert.Equal(HttpStatusCode.OK, (await PostAsync(c, Fill(fields, ("name", "Jane"), ("email", "ayşe@example.com"), ("message", "Hello")), token)).StatusCode);

        var g = f.Services.GetRequiredService<EmailSender>();
        Assert.Equal(1, await g.OneTypeAsync());                                                     // real transport: does not throw SmtpException
        var eml = await File.ReadAllTextAsync(Assert.Single(Directory.GetFiles(folder.Alt("outgoing"), "*.eml")));
        Assert.Matches(@"(?m)^To: notifications@example\.com\r?$", eml);
        Assert.DoesNotContain("Reply-To:", eml, StringComparison.Ordinal);
        using var db = f.Db();
        var row = db.EmailQueue.AsNoTracking().Single();
        Assert.Equal((EmailStatus.Sent, 1), (row.Status, row.Attempt));
        Assert.Contains("E-mail: ayşe@example.com", row.Body, StringComparison.Ordinal);       // the address only in the body
        Assert.Contains("will not reach them", row.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("goes straight to the requester", row.Body, StringComparison.Ordinal);
        Assert.Equal("ayşe@example.com", Assert.Single(db.Requests.AsNoTracking()).Email);
    }

    [Fact]
    public async Task Folder_option_writes_the_request_e_mail_as_an_eml_file()
    {
        using var folder = new TemporaryFolder();
        using var f = await SetupAsync(Recipient, ("Email:WriteToFolder", folder.Alt("outgoing")));
        var c = f.Client();
        var (token, fields) = await FormAsync(f, c);
        Assert.Equal(HttpStatusCode.OK, (await PostAsync(c, Fill(fields, ("name", "Jane"), ("email", "jane@example.com"), ("message", "Hello")), token)).StatusCode);

        var g = f.Services.GetRequiredService<EmailSender>();
        Assert.Equal(EmailSendingStatus.Folder, g.Status.Method);
        Assert.Equal(1, await g.OneTypeAsync());
        var file = Assert.Single(Directory.GetFiles(folder.Alt("outgoing"), "*.eml"));
        var eml = await File.ReadAllTextAsync(file);
        Assert.Matches(@"(?m)^To: notifications@example\.com\r?$", eml);
        Assert.Matches(@"(?m)^Reply-To: jane@example\.com\r?$", eml);
        Assert.Contains("multipart/alternative", eml);
        Assert.Contains("text/html", eml);
        using var db = f.Db();
        Assert.Equal(EmailStatus.Sent, db.EmailQueue.Single().Status);
    }

    // --- Data protection retention period --------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_request_past_its_retention_period_is_anonymized_and_the_e_mail_copy_is_cleaned()
    {
        using var t = new TestDb();
        int old;
        using (var db = t.New())
        {
            var a = new Request { Type = RequestType.Quote, Name = "Jane Doe", Phone = "02125550100", Email = "jane@example.com", Company = "Example", Products = "4 desk", Message = "x", IpSummary = "abc", PageAddress = "/contact" };
            db.Requests.Add(a);
            db.Requests.Add(new Request { Type = RequestType.Contact, Name = "John Roe", Email = "john@example.com", Message = "y" });
            db.SaveChanges();
            OutgoingEmail.Enqueue(db, Recipient, "New quote request: Jane Doe", "Name: Jane Doe", RequestRecord.NotificationType, RequestRecord.RelatedEntity(a.Id), "jane@example.com");
            db.SaveChanges();
            old = a.Id;
        }
        // Both requests arrived today. After 729 days the period has not ended; after 731 days it has ended for both.
        Assert.Equal(0, await RequestRetention.RunAsync(new ConfiguredFactory(t), 730, DateTime.UtcNow.AddDays(729)));
        var now = DateTime.UtcNow.AddDays(731);
        Assert.Equal(2, await RequestRetention.RunAsync(new ConfiguredFactory(t), 730, now));

        using var read = t.New();
        var x = read.Requests.AsNoTracking().Single(z => z.Id == old);
        Assert.Equal((RequestRetention.AnonymousName, (string?)null, (string?)null, (string?)null, (string?)null, (string?)null, (string?)null),
            (x.Name, x.Phone, x.Email, x.Company, x.Products, x.Message, x.IpSummary));
        Assert.Equal((RequestType.Quote, "/contact"), (x.Type, x.PageAddress));
        Assert.NotNull(x.Anonymization);
        var e = read.EmailQueue.AsNoTracking().Single();
        Assert.DoesNotContain("Jane", e.Subject + e.Body);
        Assert.Null(e.ReplyAddress);
        Assert.Equal(EmailStatus.SendFailed, e.Status);                                          // if it was not sent, it is not sent any more
        Assert.Equal(0, await RequestRetention.RunAsync(new ConfiguredFactory(t), 730, now));          // not emptied a second time
    }

    // --- Panel: Incoming requests --------------------------------------------------------------------------------------------------------

    static int RequestAdd(CommerceFactory f, RequestType type, string name, string? email = "jane@example.com", bool emailRow = true)
    {
        using var db = f.Db();
        var t = new Request { Type = type, Name = name, Phone = "+90 212 555 01 00", Email = email, Company = type == RequestType.Quote ? "Example Co." : null,
            Products = type == RequestType.Quote ? "4 desk" : null, Message = "Hello\nsecond row", PageAddress = "/contact", IpSummary = "0123456789abcdef" };
        db.Requests.Add(t);
        db.SaveChanges();
        if (emailRow)
        {
            OutgoingEmail.Enqueue(db, Recipient, "New request: " + name, "Name: " + name, RequestRecord.NotificationType, RequestRecord.RelatedEntity(t.Id), email);
            db.SaveChanges();
        }
        return t.Id;
    }

    static string Version(string html) => Regex.Match(html, "name=\"Version\" value=\"(\\d+)\"").Groups[1].Value;

    [Fact]
    public async Task Panel_list_highlights_new_ones_type_filter_detail_and_menu_badge()
    {
        using var f = Panel.Factory();
        await Panel.StaffAddAsync(f, "order@example.com", Panel.Password, AppRoles.Order);
        var c = await Panel.LogInAsync(f, "order@example.com");
        var a = RequestAdd(f, RequestType.Contact, "Jane Doe");
        var b = RequestAdd(f, RequestType.Quote, "John Roe");
        using (var db = f.Db()) { db.Requests.Single(x => x.Id == b).Status = RequestStatus.Read; db.SaveChanges(); }

        var html = await c.GetStringAsync("/admin/requests");
        var menu = html[html.IndexOf("<nav class=\"p-nav\">", StringComparison.Ordinal)..html.IndexOf("</nav>", StringComparison.Ordinal)];
        Assert.Matches("href=\"/admin/requests\">.*Incoming requests <span class=\"p-badge\" title=\"New requests\">1</span>", menu);
        Assert.Matches($"<tr class=\"is-new\">\\s*<td data-label=\"No\"><a class=\"p-link\" href=\"/admin/requests/{a}\">#{a}</a>", html);
        Assert.DoesNotMatch($"<tr class=\"is-new\">\\s*<td data-label=\"No\"><a class=\"p-link\" href=\"/admin/requests/{b}\">", html);
        Assert.Contains("John Roe", html);
        Assert.Contains("<a class=\"p-link\" href=\"mailto:jane@example.com\">jane@example.com</a>", html);

        var quote = await c.GetStringAsync("/admin/requests?type=quote");
        Assert.Contains("John Roe", quote);
        Assert.DoesNotContain("Jane Doe", quote[quote.IndexOf("p-request-list", StringComparison.Ordinal)..]);

        var detail = await c.GetStringAsync($"/admin/requests/{b}");
        Assert.Contains($"Request #{b} · Corporate quote", detail);
        Assert.Contains("<dt>Company</dt><dd>Example Co.</dd>", detail);
        Assert.Contains("<dd class=\"p-request__text\">Hello&#xA;second row</dd>", detail);
        Assert.Contains("href=\"mailto:jane@example.com?subject=Your%20quote%20request%20regarding\">Reply by e-mail</a>", detail);
        Assert.Contains("Waiting to be sent", detail);                                          // status of the notification e-mail
        Assert.Equal(HttpStatusCode.NotFound, (await c.GetAsync("/admin/requests/99999")).StatusCode);
    }

    [Fact]
    public async Task Status_changes_and_concurrency_is_checked()
    {
        using var f = Panel.Factory();
        await Panel.StaffAddAsync(f, "order@example.com", Panel.Password, AppRoles.Order);
        var c = await Panel.LogInAsync(f, "order@example.com");
        var id = RequestAdd(f, RequestType.Contact, "Jane Doe");
        var page = $"/admin/requests/{id}";
        var version = Version(await c.GetStringAsync(page));

        var r = await Panel.SendAsync(c, page, [new("Version", version), new("NewStatus", "read")], page + "?handler=Status");
        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
        Assert.Equal(page, Panel.Path(r));
        using (var db = f.Db()) Assert.Equal(RequestStatus.Read, db.Requests.Single().Status);

        // A form sent with the old version is not written.
        var conflict = await Panel.SendAsync(c, page, [new("Version", version), new("NewStatus", "replied")], page + "?handler=Status");
        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
        using (var db = f.Db()) Assert.Equal(RequestStatus.Read, db.Requests.Single().Status);
    }

    [Fact]
    public async Task Deleting_removes_the_request_and_the_e_mail_copy_the_content_role_cannot_delete()
    {
        using var f = Panel.Factory();
        await Panel.StaffAddAsync(f, "order@example.com", Panel.Password, AppRoles.Order);
        await Panel.StaffAddAsync(f, "content@example.com", Panel.Password, AppRoles.Content);
        var c = await Panel.LogInAsync(f, "order@example.com");
        var content = await Panel.LogInAsync(f, "content@example.com");
        var id = RequestAdd(f, RequestType.Quote, "Jane Doe");
        var page = $"/admin/requests/{id}";
        var html = await c.GetStringAsync(page);
        Assert.Contains("data-confirmation data-back-irreversible", html);

        var forbidden = await content.PostAsync(page + "?handler=Delete", new FormUrlEncodedContent([new("Version", Version(html)), new("__RequestVerificationToken", Panel.Token(html))]));
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);

        var r = await Panel.SendAsync(c, page, [new("Version", Version(html))], page + "?handler=Delete");
        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
        Assert.Equal("/admin/requests", Panel.Path(r));
        using var db = f.Db();
        Assert.Empty(db.Requests);
        var e = db.EmailQueue.AsNoTracking().Single();
        Assert.DoesNotContain("Jane", e.Subject + e.Body);
        Assert.Null(e.ReplyAddress);
        var list = await c.GetStringAsync("/admin/requests");
        Assert.Contains("deleted", list);
        // The copy in the e-mail queue is deleted; the e-mail in the recipient's mailbox is not in the site's hands: the panel says so openly.
        Assert.Contains("the copy in the e-mail queue were cleaned", list, StringComparison.Ordinal);
        Assert.Contains("must be deleted by hand", list, StringComparison.Ordinal);
        Assert.DoesNotContain("the copy in the notification e-mail was removed", list, StringComparison.Ordinal);
        Assert.Contains("is not deleted; you must delete it by hand", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Settings_shows_a_broken_sender_address_with_its_reason_next_to_the_not_defined_badge()
    {
        using var f = Panel.Factory();
        f.Settings["Email:Smtp:Server"] = "smtp.example.com";
        f.Settings["Email:Sender"] = "notification.example.com";
        await Panel.StaffAddAsync(f, "admin@example.com", Panel.Password, AppRoles.Admin);
        var c = await Panel.LogInAsync(f, "admin@example.com");
        var html = await c.GetStringAsync("/admin/settings");
        var card = html[html.IndexOf("id=\"g-notification\"", StringComparison.Ordinal)..html.IndexOf("id=\"g-commerce\"", StringComparison.Ordinal)];
        Assert.Contains(">Not defined</span>", card);
        Assert.DoesNotContain(">Defined</span>", card);
        Assert.Contains("Email:Sender is not a valid e-mail address", card, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Settings_shows_the_e_mail_sending_status_and_queue_counts_and_does_not_show_credentials()
    {
        foreach (var (folder, status, method) in new[] { ((string?)null, "Not defined", null), ("/tmp/trial-email", "Defined", EmailSendingStatus.Folder) })
        {
            using var f = Panel.Factory();
            if (folder is not null) f.Settings["Email:WriteToFolder"] = folder;
            f.Settings["Email:Smtp:Password"] = "hidden-password-123";
            await Panel.StaffAddAsync(f, "admin@example.com", Panel.Password, AppRoles.Admin);
            var c = await Panel.LogInAsync(f, "admin@example.com");
            RequestAdd(f, RequestType.Contact, "Jane");
            using (var db = f.Db())
            {
                var e = OutgoingEmail.Enqueue(db, Recipient, "K", "G", "attempt");
                e.Status = EmailStatus.SendFailed;
                db.SaveChanges();
            }
            var html = await c.GetStringAsync("/admin/settings");
            var card = html[html.IndexOf("id=\"g-notification\"", StringComparison.Ordinal)..html.IndexOf("id=\"g-commerce\"", StringComparison.Ordinal)];
            Assert.Contains("E-mail sending", card);
            Assert.Contains($">{status}</span>", card);
            if (method is not null) Assert.Contains($">{method}</span>", card);
            Assert.Contains("Pending in queue: 1", card);
            Assert.Contains("Unsendable: 1", card);
            Assert.DoesNotContain("hidden-password-123", html);
        }
    }
}
