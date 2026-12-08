using System.Net;
using CommerceBackend.Tests.Infrastructure;
using CommerceBackend.Web.Infrastructure;
using CommerceBackend.Web.Data;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;

namespace CommerceBackend.Tests;

/// <summary>Panel forgot password: a single kind of reply, a link only to active staff, rate and attempt limits, a new password through the link.</summary>
public class PanelForgotPasswordTests
{
    const string SitePage = "/admin/forgot-password";
    const string Admin = "admin@example.com";
    const string NewPassword = "new panel password one two three";

    static Task<HttpResponseMessage> RequestAsync(HttpClient c, string email) => Panel.SendAsync(c, SitePage, [new("Email", email)]);

    static int EmailCount(Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> f)
    {
        using var db = Panel.Db(f);
        return db.EmailQueue.Count(x => x.Type == StaffEmails.PanelPassword);
    }

    [Fact]
    public async Task The_sign_in_page_has_a_link_and_the_page_opens_without_signing_in()
    {
        using var f = Panel.Factory();
        var c = Panel.Client(f);
        Assert.Contains("href=\"/admin/forgot-password\"", await c.GetStringAsync("/admin/login"));
        var r = await c.GetAsync(SitePage);
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.Contains("Send link", await r.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Registered_staff_get_a_link_sign_in_with_the_new_password_and_the_old_one_stops_working()
    {
        using var f = Panel.Factory();
        await Panel.StaffAddAsync(f, Admin, Panel.Password, AppRoles.Admin);
        var c = Panel.Client(f);

        var r = await RequestAsync(c, "  ADMIN@example.com "); // independent of letter case and surrounding whitespace
        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
        Assert.Equal(SitePage, Panel.Path(r));
        Assert.Contains("we sent a password setup link", await c.GetStringAsync(SitePage));

        var e = await MailBox.LastEmailAsync(f, Admin, StaffEmails.PanelPassword);
        Assert.NotNull(e);
        Assert.Contains("24 hours", e!.Body);
        var connection = MailBox.Connection(e.Body, "/admin/password-set");

        // Requesting a link does not change the password: the old password works until the link is used.
        Assert.Equal(HttpStatusCode.Redirect, (await Panel.LoginTryAsync(Panel.Client(f), Admin, Panel.Password)).StatusCode);

        var setValue = await Panel.SendAsync(c, connection, [new("Form.Password", NewPassword), new("Form.Repeat", NewPassword)]);
        Assert.Equal(HttpStatusCode.Redirect, setValue.StatusCode);
        Assert.Equal("/admin/login?determined=true", Panel.Path(setValue));

        Assert.Equal(HttpStatusCode.Redirect, (await Panel.LoginTryAsync(Panel.Client(f), Admin, NewPassword)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Panel.LoginTryAsync(Panel.Client(f), Admin, Panel.Password)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await c.GetAsync(connection)).StatusCode); // single use
    }

    [Fact]
    public async Task An_unknown_or_inactive_address_gets_the_same_reply_and_no_email_is_sent()
    {
        using var f = Panel.Factory();
        var inactiveId = await Panel.StaffAddAsync(f, "inactive@example.com");
        using (var db = f.Db())
        {
            db.Users.Single(x => x.Id == inactiveId).Active = false;
            db.SaveChanges();
        }

        var c = Panel.Client(f);
        foreach (var address in new[] { "nobody@example.com", "inactive@example.com" })
        {
            var r = await RequestAsync(c, address);
            Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
            Assert.Equal(SitePage, Panel.Path(r));
            Assert.Contains("we sent a password setup link", await c.GetStringAsync(SitePage));
        }
        using (var db = f.Db())
            Assert.Empty(db.EmailQueue.ToList());
    }

    [Fact]
    public async Task No_second_email_goes_to_the_same_address_within_two_minutes()
    {
        using var f = Panel.Factory();
        await Panel.StaffAddAsync(f, Admin, Panel.Password, AppRoles.Admin);
        var c = Panel.Client(f);

        Assert.Equal(HttpStatusCode.Redirect, (await RequestAsync(c, Admin)).StatusCode);
        await c.GetStringAsync(SitePage); // the "we sent" screen is shown once, then the form comes back
        Assert.Equal(HttpStatusCode.Redirect, (await RequestAsync(c, Admin)).StatusCode);
        Assert.Equal(1, EmailCount(f));
    }

    [Fact]
    public async Task An_invalid_address_gives_400_and_a_warning()
    {
        using var f = Panel.Factory();
        var r = await RequestAsync(Panel.Client(f), "address-not");
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        Assert.Contains("Enter a valid email address.", await r.Content.ReadAsStringAsync());
        Assert.Equal(0, EmailCount(f));
    }

    [Fact]
    public async Task POST_is_limited_to_5_per_minute_per_IP_the_sixth_gets_429()
    {
        using var f = new CommerceFactory { Settings = { ["Panel:Open"] = "true" } }; // default limit: 5
        var c = Panel.Client(f);
        var token = Panel.Token(await c.GetStringAsync(SitePage));
        HttpResponseMessage Send() => c.PostAsync(SitePage, new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["Email"] = "nobody@example.com", ["__RequestVerificationToken"] = token,
        })).GetAwaiter().GetResult();

        for (var i = 0; i < 5; i++) Assert.Equal(HttpStatusCode.Redirect, Send().StatusCode);
        Assert.Equal((HttpStatusCode)429, Send().StatusCode);
    }

    [Fact]
    public async Task While_the_panel_is_closed_it_returns_404()
    {
        using var f = new CommerceFactory { Settings = { ["Panel:Open"] = "false" } };
        var c = Panel.Client(f);
        Assert.Equal(HttpStatusCode.NotFound, (await c.GetAsync(SitePage)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await c.PostAsync(SitePage, new FormUrlEncodedContent([]))).StatusCode);
    }

    [Fact]
    public async Task Staff_with_an_open_session_are_redirected_to_the_panel()
    {
        using var f = Panel.Factory();
        await Panel.StaffAddAsync(f, Admin, Panel.Password, AppRoles.Admin);
        var c = await Panel.LogInAsync(f, Admin);
        var r = await c.GetAsync(SitePage);
        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
        Assert.Equal("/admin", Panel.Path(r));
    }
}
