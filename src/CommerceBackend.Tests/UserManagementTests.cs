using System.Net;
using CommerceBackend.Tests.Infrastructure;
using CommerceBackend.Web.Infrastructure;
using CommerceBackend.Web.Data;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace CommerceBackend.Tests;

/// <summary>Users page, single-use password setup link, last admin rule, first admin (console).</summary>
public class UserManagementTests
{
    const string Admin = "admin@example.com";

    static async Task<(CommerceFactory F, HttpClient Admin, int AdminId)> SetupAsync()
    {
        var f = Panel.Factory();
        var id = await Panel.StaffAddAsync(f, Admin, Panel.Password, AppRoles.Admin);
        return (f, await Panel.LogInAsync(f, Admin), id);
    }

    static Task<HttpResponseMessage> OperationAsync(HttpClient c, string handler, int id, params KeyValuePair<string, string>[] fields) =>
        Panel.SendAsync(c, "/admin/users", fields, $"/admin/users?handler={handler}&id={id}");

    static Task<HttpResponseMessage> PasswordSetAsync(HttpClient c, string connection, string password, string? repeat = null) =>
        Panel.SendAsync(c, connection, [new("Form.Password", password), new("Form.Repeat", repeat ?? password)]);

    [Fact]
    public async Task A_new_staff_member_sets_a_password_with_the_single_use_link_and_signs_in()
    {
        var (f, admin, _) = await SetupAsync();
        using var _f = f;

        var r = await Panel.SendAsync(admin, "/admin/users",
        [
            new("New.NameSurname", "Alice Example"), new("New.Email", "alice@example.com"),
            new("New.AppRoles", AppRoles.Content), new("New.AppRoles", "Fabricated"),
        ], "/admin/users?handler=Add");
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        var html = await r.Content.ReadAsStringAsync();
        Assert.Contains("Alice Example was added", html);
        var connection = Panel.Connection(html);

        int id;
        using (var db = f.Db())
        {
            var k = db.Users.Single(x => x.Email == "alice@example.com");
            id = k.Id;
            Assert.Null(k.PasswordHash);             // nobody entered a password
            Assert.Equal(new[] { AppRoles.Content }, (await StaffOperations.RolesAsync(db))[id]); // the fabricated role was ignored
            // The token itself is not in the database, only its hash.
            var record = db.UserTokens.Single(x => x.UserId == id).Value!;
            Assert.DoesNotContain(connection[(connection.IndexOf('.') + 1)..], record);
        }

        var alice = Panel.Client(f);
        var form = await alice.GetAsync(connection);
        Assert.Equal(HttpStatusCode.OK, form.StatusCode);
        Assert.Contains("Alice Example", await form.Content.ReadAsStringAsync());

        var setValue = await PasswordSetAsync(alice, connection, "blue sea and a long path 7");
        Assert.Equal(HttpStatusCode.Redirect, setValue.StatusCode);
        Assert.Equal("/admin/login?determined=true", Panel.Path(setValue));
        await Panel.LogInAsync(f, "alice@example.com", "blue sea and a long path 7");

        // Single use: the same link cannot be opened or submitted again; the leftover in the table is deleted too.
        var repeat = await alice.GetAsync(connection);
        Assert.Equal(HttpStatusCode.BadRequest, repeat.StatusCode);
        Assert.Contains("This link is invalid", await repeat.Content.ReadAsStringAsync());
        var token = Panel.Token(await (await alice.GetAsync("/admin/login?x=1")).Content.ReadAsStringAsync());
        var second = await alice.PostAsync(connection, new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["Form.Password"] = "another long sentence 99", ["Form.Repeat"] = "another long sentence 99", ["__RequestVerificationToken"] = token,
        }));
        Assert.Equal(HttpStatusCode.BadRequest, second.StatusCode);
        using (var db = f.Db())
        {
            Assert.False(db.UserTokens.Any(x => x.UserId == id));
            Assert.Contains(db.EmailQueue.ToList(), x => x.Type == StaffEmails.StaffInvite && x.RelatedEntity == $"Staff:{id}");
        }
    }

    [Fact]
    public async Task The_link_expires_after_24_hours()
    {
        var clock = new FakeClock(DateTimeOffset.UtcNow);
        using var main = Panel.Factory();
        using var f = main.WithWebHostBuilder(b => b.ConfigureTestServices(s => s.AddSingleton<TimeProvider>(clock)));
        var id = await Panel.StaffAddAsync(f, "new@example.com", password: null);

        string connection;
        using (var scope = f.Services.CreateScope())
        {
            var m = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
            connection = await StaffOperations.ConnectionGenerateAsync(m, (await m.FindByIdAsync(id.ToString()))!);
        }
        var c = Panel.Client(f);
        clock.Forward(TimeSpan.FromHours(23));
        Assert.Equal(HttpStatusCode.OK, (await c.GetAsync(connection)).StatusCode);
        clock.Forward(TimeSpan.FromHours(1.01));
        Assert.Equal(HttpStatusCode.BadRequest, (await c.GetAsync(connection)).StatusCode);
    }

    [Fact]
    public async Task A_new_link_invalidates_the_previous_one_and_a_broken_link_is_rejected()
    {
        var (f, admin, _) = await SetupAsync();
        using var _f = f;
        var id = await Panel.StaffAddAsync(f, "new@example.com", password: null);

        var first = Panel.Connection(await (await OperationAsync(admin, "Connection", id)).Content.ReadAsStringAsync());
        var second = Panel.Connection(await (await OperationAsync(admin, "Connection", id)).Content.ReadAsStringAsync());
        Assert.NotEqual(first, second);

        var c = Panel.Client(f);
        Assert.Equal(HttpStatusCode.BadRequest, (await c.GetAsync(first)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await c.GetAsync(second)).StatusCode);
        foreach (var broken in new[] { "/admin/password-set", "/admin/password-set?token=abc", $"/admin/password-set?token={id}.",
                                      $"/admin/password-set?token={id}.wrongtoken", $"/admin/password-set?token={id + 99}.{second[(second.IndexOf('.') + 1)..]}" })
            Assert.Equal(HttpStatusCode.BadRequest, (await c.GetAsync(broken)).StatusCode);
    }

    [Theory]
    [InlineData("too short", "at least 12 characters")]
    [InlineData("123456789012", "too common")]
    [InlineData("password1234", "too common")]
    [InlineData("aaaaaaaaaaaaaaa", "too common")]
    [InlineData("abcdefghijklm", "too common")]
    [InlineData("Commerce2026Office!", "too common")]
    [InlineData("yeniperso_longpassword", "too common")] // contains the email's user name
    public async Task A_password_that_breaks_the_rules_is_rejected_and_the_link_stays_valid(string password, string error)
    {
        using var f = Panel.Factory();
        var id = await Panel.StaffAddAsync(f, "yeniperso@example.com", password: null);
        string connection;
        using (var scope = f.Services.CreateScope())
        {
            var m = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
            connection = await StaffOperations.ConnectionGenerateAsync(m, (await m.FindByIdAsync(id.ToString()))!);
        }
        var c = Panel.Client(f);
        var r = await PasswordSetAsync(c, connection, password);
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        Assert.Contains(error, await r.Content.ReadAsStringAsync());
        Assert.Null((await Panel.UserAsync(f, id)).PasswordHash);

        var different = await PasswordSetAsync(c, connection, "a long and correct sentence 1", "a long and correct sentence 2");
        Assert.Contains("The two passwords do not match", await different.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.Redirect, (await PasswordSetAsync(c, connection, "a long and correct sentence 1")).StatusCode);
    }

    [Fact]
    public async Task A_person_cannot_deactivate_themselves_or_remove_their_own_admin_role()
    {
        var (f, admin, adminId) = await SetupAsync();
        using var _f = f;

        var own = await OperationAsync(admin, "Inactive", adminId);
        Assert.Equal(HttpStatusCode.BadRequest, own.StatusCode);
        Assert.Contains("You cannot deactivate your own account", await own.Content.ReadAsStringAsync());
        var role = await OperationAsync(admin, "Roles", adminId, KeyValuePair.Create("roles", AppRoles.Content));
        Assert.Equal(HttpStatusCode.BadRequest, role.StatusCode);
        Assert.Contains("You cannot remove your own Admin role", await role.Content.ReadAsStringAsync());

        var k = await Panel.UserAsync(f, adminId);
        Assert.True(k.Active);
        using var db = f.Db();
        Assert.Contains(AppRoles.Admin, (await StaffOperations.RolesAsync(db))[adminId]);
    }

    [Fact]
    public async Task With_two_admins_one_can_deactivate_the_other_and_change_roles()
    {
        var (f, admin, _) = await SetupAsync();
        using var _f = f;
        var second = await Panel.StaffAddAsync(f, "second@example.com", Panel.Password, AppRoles.Admin);
        var third = await Panel.StaffAddAsync(f, "third@example.com", Panel.Password, AppRoles.Admin);

        Assert.Equal(HttpStatusCode.Redirect, (await OperationAsync(admin, "Inactive", second)).StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, (await OperationAsync(admin, "Roles", third, KeyValuePair.Create("roles", AppRoles.Content))).StatusCode);
        Assert.False((await Panel.UserAsync(f, second)).Active);
        using var db = f.Db();
        Assert.Equal(new[] { AppRoles.Content }, (await StaffOperations.RolesAsync(db))[third]);
    }

    /// <summary>
    /// Last active admin rule. Through the UI the person performing the operation is already an active admin, so this branch only runs in a race
    /// (the performer's account became inactive in the meantime); it is tested by calling the page model directly.
    /// </summary>
    [Fact]
    public async Task The_last_active_admin_cannot_be_deactivated_or_lose_the_admin_role()
    {
        using var f = Panel.Factory();
        var performer = await Panel.StaffAddAsync(f, "performer@example.com", Panel.Password, AppRoles.Admin);
        var last = await Panel.StaffAddAsync(f, "last@example.com", Panel.Password, AppRoles.Admin);
        var inactiveAdmin = await Panel.StaffAddAsync(f, "old@example.com", Panel.Password, AppRoles.Admin);
        using (var db = f.Db())
        {
            foreach (var k in db.Users.Where(x => x.Id == performer || x.Id == inactiveAdmin)) k.Active = false; // an inactive admin does not count
            db.SaveChanges();
        }

        using var scope = f.Services.CreateScope();
        var sp = scope.ServiceProvider;
        var m = sp.GetRequiredService<UserManager<User>>();
        Assert.Equal(1, await StaffOperations.ActiveAdminCountAsync(m));
        Assert.True(await StaffOperations.LastActiveAdminIsAsync(m, (await m.FindByIdAsync(last.ToString()))!));
        Assert.False(await StaffOperations.LastActiveAdminIsAsync(m, (await m.FindByIdAsync(performer.ToString()))!));

        var page = new CommerceBackend.Web.Pages.Admin.UsersModel(m, sp.GetRequiredService<CommerceDb>(), sp.GetRequiredService<SiteAddress>(),
            sp.GetRequiredService<OperationOrder>(), TimeProvider.System)
        {
            PageContext = new Microsoft.AspNetCore.Mvc.RazorPages.PageContext
            {
                HttpContext = new Microsoft.AspNetCore.Http.DefaultHttpContext
                {
                    RequestServices = sp,
                    User = await sp.GetRequiredService<SignInManager<User>>().CreateUserPrincipalAsync((await m.FindByIdAsync(performer.ToString()))!),
                },
            },
        };
        await page.OnPostInactiveAsync(last);
        Assert.Contains("The last active admin cannot be deactivated", page.Error);
        await page.OnPostRolesAsync(last, [AppRoles.Content]);
        Assert.Contains("The Admin role of the last active admin cannot be removed", page.Error);

        var lastState = await Panel.UserAsync(f, last);
        Assert.True(lastState.Active);
        using var db2 = f.Db();
        Assert.Contains(AppRoles.Admin, (await StaffOperations.RolesAsync(db2))[last]);
    }

    [Fact]
    public async Task A_role_change_takes_effect_on_the_next_request()
    {
        var (f, admin, _) = await SetupAsync();
        using var _f = f;
        var id = await Panel.StaffAddAsync(f, "content@example.com", Panel.Password, AppRoles.Content);
        var content = await Panel.LogInAsync(f, "content@example.com");
        Assert.Equal(HttpStatusCode.OK, (await content.GetAsync("/admin/products")).StatusCode);

        Assert.Equal(HttpStatusCode.Redirect, (await OperationAsync(admin, "Roles", id, KeyValuePair.Create("roles", AppRoles.Order))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await content.GetAsync("/admin/products")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await content.GetAsync("/admin/requests")).StatusCode);
    }

    [Fact]
    public async Task A_link_is_not_generated_for_an_inactive_account_and_its_old_link_is_dead()
    {
        var (f, admin, _) = await SetupAsync();
        using var _f = f;
        var id = await Panel.StaffAddAsync(f, "new@example.com", password: null);
        var connection = Panel.Connection(await (await OperationAsync(admin, "Connection", id)).Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.Redirect, (await OperationAsync(admin, "Inactive", id)).StatusCode);

        Assert.Equal(HttpStatusCode.BadRequest, (await Panel.Client(f).GetAsync(connection)).StatusCode);
        var r = await OperationAsync(admin, "Connection", id);
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        Assert.Contains("A link cannot be generated for an inactive account", await r.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task The_same_email_cannot_be_added_twice()
    {
        var (f, admin, _) = await SetupAsync();
        using var _f = f;
        var r = await Panel.SendAsync(admin, "/admin/users",
            [new("New.NameSurname", "Copy"), new("New.Email", "ADMIN@example.com")], "/admin/users?handler=Add");
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        Assert.Contains("is already taken", await r.Content.ReadAsStringAsync());
        var empty = await Panel.SendAsync(admin, "/admin/users",
            [new("New.NameSurname", ""), new("New.Email", "invalid")], "/admin/users?handler=Add");
        Assert.Equal(HttpStatusCode.BadRequest, empty.StatusCode);
    }

    /// <summary>
    /// Same setup as CommerceBackend.Seed admin-add: console without DI, NO DataProtection key. The link it produces must work on the site.
    /// </summary>
    [Fact]
    public async Task The_first_admin_from_the_console_produces_a_link_valid_on_the_site_and_recovery_works()
    {
        using var f = Panel.Factory();
        var connection = f.Services.GetRequiredService<Microsoft.Extensions.Configuration.IConfiguration>().GetConnectionString("Commerce")!;

        async Task<StaffOperations.AdminResult> FromConsoleAsync(string email, string name)
        {
            var s = new ServiceCollection();
            s.AddLogging();
            s.AddDbContext<CommerceDb>(o => o.UseSqlite(connection));
            s.AddCommerceIdentityCore();
            await using var sp = (ServiceProvider)new DefaultServiceProviderFactory().CreateServiceProvider(s);
            await using var scope = sp.CreateAsyncScope();
            var (result, errors) = await StaffOperations.AdminPrepareAsync(
                scope.ServiceProvider.GetRequiredService<UserManager<User>>(), email, name);
            Assert.Empty(errors);
            return result!;
        }

        var first = await FromConsoleAsync("owner@example.com", "Owner Example");
        Assert.True(first.New);
        Assert.StartsWith("/admin/password-set?token=", first.ConnectionPath);
        var c = Panel.Client(f);
        Assert.Equal(HttpStatusCode.Redirect, (await PasswordSetAsync(c, first.ConnectionPath, "red apple on the branch 1")).StatusCode);
        var owner = await Panel.LogInAsync(f, "owner@example.com", "red apple on the branch 1");
        Assert.Equal(HttpStatusCode.OK, (await owner.GetAsync("/admin/users")).StatusCode);

        // Recovery: run again while the account is locked and inactive; it becomes active, unlocked, with a new link.
        using (var db = f.Db())
        {
            var k = db.Users.Single(x => x.Email == "owner@example.com");
            k.Active = false;
            k.LockoutEnd = DateTimeOffset.UtcNow.AddMinutes(10);
            db.SaveChanges();
        }
        var recovery = await FromConsoleAsync("owner@example.com", "Owner Example");
        Assert.False(recovery.New);
        var k2 = await Panel.UserAsync(f, recovery.User.Id);
        Assert.True(k2.Active);
        Assert.Null(k2.LockoutEnd);
        Assert.Equal(HttpStatusCode.OK, (await Panel.Client(f).GetAsync(recovery.ConnectionPath)).StatusCode);

        using var db2 = f.Db();
        Assert.Equal(new[] { AppRoles.Admin }, (await StaffOperations.RolesAsync(db2))[k2.Id]); // was already an admin: the role does not change
    }
}
