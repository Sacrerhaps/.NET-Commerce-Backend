using System.Net;
using CommerceBackend.Tests.Infrastructure;
using CommerceBackend.Web.Pages.Admin;
using CommerceBackend.Web.Data;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace CommerceBackend.Tests;

/// <summary>Sign-in, sign-out, lockout, attempt limit, form token, session cookie, panel gate.</summary>
public class IdentityTests
{
    const string Admin = "admin@example.com";

    [Fact]
    public async Task Successful_sign_in_goes_to_the_panel_and_records_the_last_login()
    {
        using var f = Panel.Factory();
        var id = await Panel.StaffAddAsync(f, Admin, Panel.Password, AppRoles.Admin);
        var c = Panel.Client(f);

        var r = await Panel.LoginTryAsync(c, "  ADMIN@example.com ", Panel.Password); // email is independent of letter case and surrounding whitespace
        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
        Assert.Equal("/admin", r.Headers.Location?.OriginalString);

        var panel = await c.GetAsync("/admin");
        Assert.Equal(HttpStatusCode.OK, panel.StatusCode);
        var html = await panel.Content.ReadAsStringAsync();
        Assert.Contains("Test admin", html);  // the signed-in person's name
        Assert.Contains("Admin", html);        // the role
        Assert.Contains("Sign out", html);

        Assert.NotNull((await Panel.UserAsync(f, id)).LastLogin);
    }

    [Fact]
    public async Task Failed_sign_ins_do_not_reveal_which_piece_of_information_was_wrong()
    {
        using var f = Panel.Factory();
        await Panel.StaffAddAsync(f, Admin, Panel.Password, AppRoles.Admin);
        var inactiveId = await Panel.StaffAddAsync(f, "inactive@example.com");
        await Panel.StaffAddAsync(f, "passwordless@example.com", password: null);
        using (var db = f.Db())
        {
            db.Users.Single(x => x.Id == inactiveId).Active = false;
            db.SaveChanges();
        }

        var c = Panel.Client(f);
        var attempts = new[]
        {
            (Admin, "wrong password but long enough 1"),       // wrong password
            ("nobody@example.com", Panel.Password),              // unknown email
            ("inactive@example.com", Panel.Password),            // inactive account, correct password
            ("passwordless@example.com", Panel.Password),         // password not set yet
        };
        foreach (var (email, password) in attempts)
        {
            var r = await Panel.LoginTryAsync(c, email, password);
            Assert.Equal(HttpStatusCode.OK, r.StatusCode);
            var html = await r.Content.ReadAsStringAsync();
            var warning = System.Text.RegularExpressions.Regex.Matches(html, "<p class=\"p-alert[^\"]*\"[^>]*>([^<]*)</p>");
            Assert.Equal(System.Net.WebUtility.HtmlEncode(LoginModel.SingleTipError), Assert.Single(warning).Groups[1].Value);
            Assert.Equal(HttpStatusCode.Redirect, (await c.GetAsync("/admin")).StatusCode); // not signed in
        }
    }

    [Fact]
    public async Task Five_failed_attempts_lock_the_account_for_15_minutes_even_the_right_password_is_rejected_and_an_admin_unlocks_it()
    {
        using var f = Panel.Factory();
        await Panel.StaffAddAsync(f, Admin, Panel.Password, AppRoles.Admin);
        var id = await Panel.StaffAddAsync(f, "content@example.com", Panel.Password, AppRoles.Content);
        var c = Panel.Client(f);

        for (var i = 0; i < 5; i++)
            Assert.Equal(HttpStatusCode.OK, (await Panel.LoginTryAsync(c, "content@example.com", "wrong password but long enough " + i)).StatusCode);

        var k = await Panel.UserAsync(f, id);
        Assert.NotNull(k.LockoutEnd);
        var remaining = k.LockoutEnd!.Value - DateTimeOffset.UtcNow;
        Assert.InRange(remaining.TotalMinutes, 14, 15.1);

        var r = await Panel.LoginTryAsync(c, "content@example.com", Panel.Password); // correct password, but locked
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.Contains(System.Net.WebUtility.HtmlEncode(LoginModel.SingleTipError), await r.Content.ReadAsStringAsync());

        // An Admin unlocks it, then the correct password works.
        var admin = await Panel.LogInAsync(f, Admin);
        var open = await Panel.SendAsync(admin, "/admin/users", [], $"/admin/users?handler=LockOpen&id={id}");
        Assert.Equal(HttpStatusCode.Redirect, open.StatusCode);
        Assert.Null((await Panel.UserAsync(f, id)).LockoutEnd);
        Assert.Equal(HttpStatusCode.Redirect, (await Panel.LoginTryAsync(Panel.Client(f), "content@example.com", Panel.Password)).StatusCode);
    }

    [Fact]
    public async Task Sign_in_POST_is_limited_to_5_per_minute_per_IP_the_sixth_gets_429()
    {
        var counter = new CountingSummarizer();
        using var main = new CommerceFactory { Settings = { ["Panel:Open"] = "true" } }; // default limit: 5
        using var f = main.WithWebHostBuilder(b => b.ConfigureTestServices(s => s.AddSingleton<IPasswordHasher<User>>(counter)));
        var c = Panel.Client(f);
        var token = Panel.Token(await c.GetStringAsync("/admin/login"));
        HttpResponseMessage Send() => c.PostAsync("/admin/login", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["Form.Email"] = "nobody@example.com", ["Form.Password"] = "wrong password but long", ["__RequestVerificationToken"] = token,
        })).GetAwaiter().GetResult();

        for (var i = 0; i < 5; i++) Assert.Equal(HttpStatusCode.OK, Send().StatusCode);
        var r = Send();
        Assert.Equal((HttpStatusCode)429, r.StatusCode);
        Assert.Equal("60", r.Headers.GetValues("Retry-After").Single());
        Assert.Contains("Too many attempts", await r.Content.ReadAsStringAsync());
        // Opening the form is not limited.
        Assert.Equal(HttpStatusCode.OK, (await c.GetAsync("/admin/login")).StatusCode);
        // A request stopped by the limit never reaches identity verification: every attempt does one full password verification, so 5 attempts are 5 verifications.
        Assert.Equal(5, counter.Validation);
    }

    [Fact]
    public async Task A_POST_without_a_form_token_is_rejected()
    {
        using var f = Panel.Factory();
        await Panel.StaffAddAsync(f, Admin, Panel.Password, AppRoles.Admin);

        // Sign-in: without a token even the correct password does not work.
        var c = Panel.Client(f);
        await c.GetAsync("/admin/login"); // the token cookie exists, the form field does not
        var r = await c.PostAsync("/admin/login", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["Form.Email"] = Admin, ["Form.Password"] = Panel.Password,
        }));
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, (await c.GetAsync("/admin")).StatusCode);

        // While signed in: a logout without a token and adding staff without a token are rejected.
        var admin = await Panel.LogInAsync(f, Admin);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsync("/admin/logout", new FormUrlEncodedContent([]))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync("/admin")).StatusCode);
        var add = await admin.PostAsync("/admin/users?handler=Add", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["New.NameSurname"] = "Leaked Person", ["New.Email"] = "leak@example.com", ["New.AppRoles"] = AppRoles.Admin,
        }));
        Assert.Equal(HttpStatusCode.BadRequest, add.StatusCode);
        using var db = f.Db();
        Assert.False(db.Users.Any(x => x.Email == "leak@example.com"));
    }

    [Fact]
    public async Task Sign_out_ends_the_session()
    {
        using var f = Panel.Factory();
        await Panel.StaffAddAsync(f, Admin, Panel.Password, AppRoles.Admin);
        var c = await Panel.LogInAsync(f, Admin);

        Assert.Equal(HttpStatusCode.Redirect, (await c.GetAsync("/admin/logout")).StatusCode); // GET does not sign out
        Assert.Equal(HttpStatusCode.OK, (await c.GetAsync("/admin")).StatusCode);

        var r = await Panel.SendAsync(c, "/admin", [], "/admin/logout");
        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
        Assert.Equal("/admin/login", r.Headers.Location?.OriginalString);
        Assert.Equal(HttpStatusCode.Redirect, (await c.GetAsync("/admin")).StatusCode);
    }

    [Fact]
    public async Task A_request_without_a_session_goes_to_sign_in_with_a_return_address_and_returns_there_after_sign_in()
    {
        using var f = Panel.Factory();
        await Panel.StaffAddAsync(f, Admin, Panel.Password, AppRoles.Admin);
        var c = Panel.Client(f);

        var r = await c.GetAsync("/admin/products");
        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
        Assert.Equal("/admin/login?returnUrl=%2Fadmin%2Fproducts", Panel.Path(r));

        var login = await Panel.LoginTryAsync(c, Admin, Panel.Password, "/admin/login?returnUrl=%2Fadmin%2Fproducts");
        Assert.Equal("/admin/products", login.Headers.Location?.OriginalString);

        // No return to outside the panel (open redirect).
        var c2 = Panel.Client(f);
        var dis = await Panel.LoginTryAsync(c2, Admin, Panel.Password, "/admin/login?returnUrl=https%3A%2F%2Fevil.example%2F");
        Assert.Equal("/admin", dis.Headers.Location?.OriginalString);
        var c3 = Panel.Client(f);
        var site = await Panel.LoginTryAsync(c3, Admin, Panel.Password, "/admin/login?returnUrl=%2F%2Fevil.example");
        Assert.Equal("/admin", site.Headers.Location?.OriginalString);

        // If a signed-in person opens the sign-in page they go back to the panel.
        Assert.Equal("/admin", (await c3.GetAsync("/admin/login")).Headers.Location?.OriginalString);
    }

    [Theory]
    [InlineData("/ADMIN/Users", "/admin/Users")]
    [InlineData("/Admin", "/admin")]
    [InlineData("/Admin/login?returnUrl=%2Fadmin", "/admin/login?returnUrl=%2Fadmin")]
    public async Task A_differently_spelled_panel_address_redirects_to_the_cookie_path(string path, string expected)
    {
        using var f = Panel.Factory();
        var r = await Panel.Client(f).GetAsync(path);
        Assert.Equal(HttpStatusCode.MovedPermanently, r.StatusCode);
        Assert.Equal(expected, r.Headers.Location?.OriginalString);
    }

    [Theory]
    [InlineData("/admin/login")]
    [InlineData("/admin/password-set?token=1.abc")]
    [InlineData("/admin/users")]
    [InlineData("/admin/logout")]
    public async Task While_the_panel_is_closed_every_page_including_sign_in_returns_404(string path)
    {
        using var f = new CommerceFactory { Settings = { ["Panel:Open"] = "false" } };
        var c = Panel.Client(f);
        var r = await c.GetAsync(path);
        Assert.Equal(HttpStatusCode.NotFound, r.StatusCode);
        Assert.DoesNotContain("Admin", await r.Content.ReadAsStringAsync());
        // POST also returns 404: without the form token or the attempt limit coming into play.
        Assert.Equal(HttpStatusCode.NotFound, (await c.PostAsync(path, new FormUrlEncodedContent([]))).StatusCode);
    }

    [Fact]
    public async Task In_production_the_session_cookie_is_secure_httponly_lax_only_on_the_admin_path_and_session_only()
    {
        const string Root = "https://www.example.com";
        using var f = new CommerceFactory
        {
            Environment = "Production",
            Settings = { ["Site:CanonicalAddress"] = Root, ["Panel:Open"] = "true" },
        };
        await Panel.StaffAddAsync(f, Admin, Panel.Password, AppRoles.Admin);
        var c = Panel.Client(f, Root);

        var login = await c.GetAsync("/admin/login");
        var tokenCookie = login.Headers.GetValues("Set-Cookie").Single(x => x.StartsWith(".AspNetCore.Antiforgery", StringComparison.Ordinal));
        Assert.Contains("secure", tokenCookie, StringComparison.OrdinalIgnoreCase);

        var r = await Panel.LoginTryAsync(c, Admin, Panel.Password);
        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
        var cookie = r.Headers.GetValues("Set-Cookie").Single(x => x.StartsWith("commerce.panel=", StringComparison.Ordinal)).ToLowerInvariant();
        Assert.Contains("secure", cookie);
        Assert.Contains("httponly", cookie);
        Assert.Contains("samesite=lax", cookie);
        Assert.Contains("path=/admin", cookie);
        Assert.DoesNotContain("expires=", cookie); // no remember me: it ends when the browser closes
        Assert.True((await c.GetAsync("/admin")).Headers.CacheControl?.NoStore);

        var option = f.Services.GetRequiredService<Microsoft.Extensions.Options.IOptionsMonitor<Microsoft.AspNetCore.Authentication.Cookies.CookieAuthenticationOptions>>()
            .Get(Microsoft.AspNetCore.Identity.IdentityConstants.ApplicationScheme);
        Assert.Equal(TimeSpan.FromHours(8), option.ExpireTimeSpan);
        Assert.True(option.SlidingExpiration);
    }

    [Fact]
    public async Task The_open_session_of_a_deactivated_staff_member_ends_on_the_next_request()
    {
        using var f = Panel.Factory();
        await Panel.StaffAddAsync(f, Admin, Panel.Password, AppRoles.Admin);
        var id = await Panel.StaffAddAsync(f, "order@example.com", Panel.Password, AppRoles.Order);
        var staff = await Panel.LogInAsync(f, "order@example.com");
        Assert.Equal(HttpStatusCode.OK, (await staff.GetAsync("/admin/requests")).StatusCode);

        var admin = await Panel.LogInAsync(f, Admin);
        var r = await Panel.SendAsync(admin, "/admin/users", [], $"/admin/users?handler=Inactive&id={id}");
        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
        Assert.False((await Panel.UserAsync(f, id)).Active);

        var after = await staff.GetAsync("/admin/requests");
        Assert.Equal(HttpStatusCode.Redirect, after.StatusCode);
        Assert.StartsWith("/admin/login", Panel.Path(after));
        Assert.Equal(HttpStatusCode.OK, (await Panel.LoginTryAsync(Panel.Client(f), "order@example.com", Panel.Password)).StatusCode); // cannot sign in again

        // Once activated again they can sign in.
        await Panel.SendAsync(admin, "/admin/users", [], $"/admin/users?handler=Active&id={id}");
        Assert.True((await Panel.UserAsync(f, id)).Active);
        await Panel.LogInAsync(f, "order@example.com");
    }
}
