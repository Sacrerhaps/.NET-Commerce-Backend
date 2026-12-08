using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using CommerceBackend.Web.Data;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CommerceBackend.Tests.Infrastructure;

/// <summary>Panel tests: adding staff, the form token, sign-in.</summary>
public static partial class Panel
{
    /// <summary>A test password that follows the rules (12+ characters, not common, does not contain the email or the site name).</summary>
    public const string Password = "a long and correct sentence 42";

    /// <summary>A factory with the panel open. High login limit: so that existing tests with many sign-ins do not hit 429.</summary>
    public static CommerceFactory Factory(int loginLimit = 1000) => new()
    {
        Settings =
        {
            ["Panel:Open"] = "true",
            ["Panel:LoginMinuteLimit"] = loginLimit.ToString(CultureInfo.InvariantCulture),
        },
    };

    /// <summary>
    /// Panel open, with a FILE-based SQLite factory (concurrency tests: shared in-memory cache works with table locks,
    /// and does not show the race of separate connections as in production). Pooling is off: the file is released when the factory closes.
    /// </summary>
    public static CommerceFactory FileFactory(TemporaryFolder folder, int loginLimit = 1000) => new()
    {
        Settings =
        {
            ["Panel:Open"] = "true",
            ["Panel:LoginMinuteLimit"] = loginLimit.ToString(CultureInfo.InvariantCulture),
            ["ConnectionStrings:Commerce"] = $"Data Source={folder.Alt("commerce.db")};Pooling=False",
        },
    };

    /// <summary>A separate context to the factory's database (also for factories derived with WithWebHostBuilder).</summary>
    public static CommerceDb Db(WebApplicationFactory<Program> f) =>
        f.Services.GetRequiredService<IDbContextFactory<CommerceDb>>().CreateDbContext();

    /// <summary>A sign-in POST with a form token obtained earlier (for concurrent submissions: the initial GET is made separately).</summary>
    public static Task<HttpResponseMessage> LoginPostAsync(HttpClient c, string token, string email, string password) =>
        c.PostAsync("/admin/login", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["Form.Email"] = email, ["Form.Password"] = password, ["__RequestVerificationToken"] = token,
        }));

    /// <summary>A client that does not follow redirects and keeps cookies.</summary>
    public static HttpClient Client(WebApplicationFactory<Program> f, string? address = null) => f.CreateClient(new WebApplicationFactoryClientOptions
    {
        AllowAutoRedirect = false,
        BaseAddress = new Uri(address ?? "http://localhost"),
    });

    /// <summary>Adds a staff account (passwordless if password is null) and returns its id.</summary>
    public static async Task<int> StaffAddAsync(WebApplicationFactory<Program> f, string email, string? password = Password, params string[] roles)
    {
        using var scope = f.Services.CreateScope();
        var m = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
        var k = new User { UserName = email, Email = email, NameSurname = "Test " + email.Split('@')[0] };
        var r = password is null ? await m.CreateAsync(k) : await m.CreateAsync(k, password);
        Assert.True(r.Succeeded, string.Join(" ", r.Errors.Select(e => e.Description)));
        if (roles.Length > 0) Assert.True((await m.AddToRolesAsync(k, roles)).Succeeded);
        return k.Id;
    }

    public static async Task<User> UserAsync(WebApplicationFactory<Program> f, int id)
    {
        using var scope = f.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CommerceDb>();
        return await db.Users.AsNoTracking().SingleAsync(x => x.Id == id);
    }

    [GeneratedRegex("name=\"__RequestVerificationToken\" type=\"hidden\" value=\"([^\"]+)\"")]
    private static partial Regex TokenPattern();

    public static string Token(string html) =>
        TokenPattern().Match(html) is { Success: true } m ? m.Groups[1].Value : throw new InvalidOperationException("No form token on the page.");

    /// <summary>Opens a page that carries a form, gets the token, and sends it with the fields (to the same address if no target is given).</summary>
    public static async Task<HttpResponseMessage> SendAsync(HttpClient c, string page, IEnumerable<KeyValuePair<string, string>> fields, string? target = null)
    {
        var startup = await c.GetAsync(page);
        var html = await startup.Content.ReadAsStringAsync();
        var form = fields.Append(new("__RequestVerificationToken", Token(html))).ToList();
        return await c.PostAsync(target ?? page, new FormUrlEncodedContent(form));
    }

    public static Task<HttpResponseMessage> LoginTryAsync(HttpClient c, string email, string password, string page = "/admin/login") =>
        SendAsync(c, page, [new("Form.Email", email), new("Form.Password", password)]);

    /// <summary>A signed-in client.</summary>
    public static async Task<HttpClient> LogInAsync(WebApplicationFactory<Program> f, string email, string password = Password, string? address = null)
    {
        var c = Client(f, address);
        var r = await LoginTryAsync(c, email, password);
        Assert.True(r.StatusCode == HttpStatusCode.Redirect, $"Login failed ({email}): {(int)r.StatusCode}");
        return c;
    }

    /// <summary>Path and query of the Location header (absolute or relative).</summary>
    public static string? Path(HttpResponseMessage r) =>
        r.Headers.Location is not { } u ? null : u.IsAbsoluteUri ? u.PathAndQuery : u.OriginalString;

    /// <summary>Path and query of the password setup link in the response (/admin/password-set?token=...).</summary>
    public static string Connection(string html)
    {
        var m = Regex.Match(html, "https?://[^/\"]+(/admin/password-set\\?token=[0-9]+\\.[A-Za-z0-9_-]+)");
        Assert.True(m.Success, "No password setup link on the page.");
        return m.Groups[1].Value;
    }
}

/// <summary>A clock that can be moved forward (link expiry tests).</summary>
public sealed class FakeClock(DateTimeOffset start) : TimeProvider
{
    DateTimeOffset now = start;
    public override DateTimeOffset GetUtcNow() => now;
    public void Forward(TimeSpan duration) => now += duration;
}
