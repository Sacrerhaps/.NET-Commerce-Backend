using System.Net;
using CommerceBackend.Tests.Infrastructure;
using CommerceBackend.Web.Infrastructure;
using CommerceBackend.Web.Data;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace CommerceBackend.Tests;

/// <summary>
/// Concurrency and cost checks for sign-in: lockout under concurrent sign-ins, equal verification cost, IPv6 attempt limit,
/// two admins deactivating each other at the same time. Concurrent requests really run in parallel on file-based SQLite.
/// </summary>
public class IdentityConcurrencyTests
{
    const string Target = "target@example.com";

    // Case 1: 19 wrong + 1 correct password at the same time. Before the fix: 16 requests returned 500 and the counter stayed 0.
    [Fact]
    public async Task Twenty_concurrent_sign_ins_to_one_account_give_no_500_the_account_locks_and_at_most_one_succeeds()
    {
        using var folder = new TemporaryFolder();
        using var f = Panel.FileFactory(folder);
        var id = await Panel.StaffAddAsync(f, Target, Panel.Password, AppRoles.Content);

        // Every client gets its own form token beforehand; the POSTs are sent together.
        var ready = new List<(HttpClient C, string Token, string Password)>();
        for (var i = 0; i < 20; i++)
        {
            var c = Panel.Client(f);
            ready.Add((c, Panel.Token(await c.GetStringAsync("/admin/login")), i == 10 ? Panel.Password : "wrong password but long enough " + i));
        }
        var replies = await Task.WhenAll(ready.Select(h => Task.Run(() => Panel.LoginPostAsync(h.C, h.Token, Target, h.Password))));

        var codes = replies.Select(r => r.StatusCode).ToList();
        Assert.All(codes, k => Assert.True(k is HttpStatusCode.OK or HttpStatusCode.Redirect, $"Unexpected response: {(int)k}"));

        // If the correct password was processed before the lock it passes, and the 5 wrong attempts after it lock the account again; if it came after the 5 failures it is rejected too.
        Assert.InRange(codes.Count(k => k == HttpStatusCode.Redirect), 0, 1);

        var k = await Panel.UserAsync(f, id);
        Assert.True(k.LockoutEnd > DateTimeOffset.UtcNow, "The account should be locked.");
        // The order record is deleted when nothing is pending (a flood of unknown emails does not grow memory).
        Assert.Equal(0, f.Services.GetRequiredService<OperationOrder>().RecordCount);
    }

    // Root cause of case 1, deterministic: another party changes the record while the password is being verified (stamp conflict).
    // Before: the counter could not be written, the changed record stayed tracked, and the next write tried to write it again and returned 500.
    [Fact]
    public async Task If_the_record_changes_during_sign_in_it_is_read_fresh_and_retried_with_no_500_and_the_attempt_is_counted()
    {
        var counter = new CountingSummarizer();
        using var main = Panel.Factory();
        using var f = main.WithWebHostBuilder(b => b.ConfigureTestServices(s => s.AddSingleton<IPasswordHasher<User>>(counter)));
        var id = await Panel.StaffAddAsync(f, Target, Panel.Password, AppRoles.Content);

        counter.SearchOperation = () =>
        {
            using var db = Panel.Db(f);
            db.Users.Single(x => x.Id == id).ConcurrencyStamp = Guid.NewGuid().ToString();
            db.SaveChanges();
        };
        var r = await Panel.LoginTryAsync(Panel.Client(f), Target, "wrong password but long");
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.Equal(1, (await Panel.UserAsync(f, id)).AccessFailedCount);

        // With the correct password too: on a conflict it is read again, the sign-in succeeds and the counter is reset.
        counter.SearchOperation = () =>
        {
            using var db = Panel.Db(f);
            db.Users.Single(x => x.Id == id).ConcurrencyStamp = Guid.NewGuid().ToString();
            db.SaveChanges();
        };
        Assert.Equal(HttpStatusCode.Redirect, (await Panel.LoginTryAsync(Panel.Client(f), Target, Panel.Password)).StatusCode);
        var k = await Panel.UserAsync(f, id);
        Assert.Equal(0, k.AccessFailedCount);
        Assert.NotNull(k.LastLogin);
    }

    // Case 2: unknown email/wrong password took ~40 ms, inactive/locked account ~1 ms. The number of verifications is measured, not the time.
    [Fact]
    public async Task Every_sign_in_attempt_does_one_full_password_verification_including_inactive_locked_and_passwordless_accounts()
    {
        var counter = new CountingSummarizer();
        using var main = Panel.Factory();
        using var f = main.WithWebHostBuilder(b => b.ConfigureTestServices(s => s.AddSingleton<IPasswordHasher<User>>(counter)));
        await Panel.StaffAddAsync(f, "active@example.com", Panel.Password, AppRoles.Content);
        var inactive = await Panel.StaffAddAsync(f, "inactive@example.com");
        var locked = await Panel.StaffAddAsync(f, "locked@example.com");
        await Panel.StaffAddAsync(f, "passwordless@example.com", password: null);
        using (var db = Panel.Db(f))
        {
            db.Users.Single(x => x.Id == inactive).Active = false;
            db.Users.Single(x => x.Id == locked).LockoutEnd = DateTimeOffset.UtcNow.AddMinutes(10);
            db.SaveChanges();
        }

        var statuses = new (string Name, string Email, string Password)[]
        {
            ("unknown email", "nobody@example.com", Panel.Password),
            ("wrong password", "active@example.com", "wrong password but long"),
            ("inactive account", "inactive@example.com", Panel.Password),
            ("locked account", "locked@example.com", Panel.Password),
            ("passwordless account", "passwordless@example.com", Panel.Password),
            ("successful sign-in", "active@example.com", Panel.Password),
        };
        var measurement = new Dictionary<string, int>();
        foreach (var (name, email, password) in statuses)
        {
            var c = Panel.Client(f);
            var token = Panel.Token(await c.GetStringAsync("/admin/login"));
            var before = counter.Validation;
            await Panel.LoginPostAsync(c, token, email, password);
            measurement[name] = counter.Validation - before;
        }
        Assert.Equal(statuses.ToDictionary(d => d.Name, _ => 1), measurement);
    }

    // Case 3: on IPv6 every address was counted separately; 7 addresses from the same /64 all passed 7/7.
    [Fact]
    public async Task The_sign_in_limit_counts_IPv6_by_its_64_prefix_and_IPv4_by_address()
    {
        using var main = new CommerceFactory { Settings = { ["Panel:Open"] = "true" } }; // default limit: 5
        using var f = main.WithWebHostBuilder(b => b.ConfigureTestServices(s => s.AddSingleton<IStartupFilter, TestIpAssigner>()));
        var c = Panel.Client(f);
        var token = Panel.Token(await c.GetStringAsync("/admin/login"));
        async Task<HttpStatusCode> SendAsync(string ip)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "/admin/login")
            {
                Content = new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["Form.Email"] = "nobody@example.com", ["Form.Password"] = "wrong password but long", ["__RequestVerificationToken"] = token,
                }),
            };
            request.Headers.Add(TestIpAssigner.Title, ip);
            return (await c.SendAsync(request)).StatusCode;
        }

        string[] sameAg = ["2001:db8:1:2::1", "2001:db8:1:2::2", "2001:db8:1:2:ffff::9", "2001:db8:1:2:1234:5678:9abc:def0",
                           "2001:db8:1:2::a", "2001:db8:1:2::b", "2001:db8:1:2:8000::1"];
        var codes = new List<HttpStatusCode>();
        foreach (var ip in sameAg) codes.Add(await SendAsync(ip));
        Assert.Equal([.. Enumerable.Repeat(HttpStatusCode.OK, 5), .. Enumerable.Repeat(HttpStatusCode.TooManyRequests, 2)], codes);
        Assert.Equal(HttpStatusCode.OK, await SendAsync("2001:db8:1:3::1")); // a neighboring /64 is counted separately

        // IPv4 per address; an IPv4 embedded in IPv6 (::ffff:a.b.c.d) is counted as that address, so all IPv4 do not fall into one bucket.
        for (var i = 0; i < 5; i++) Assert.Equal(HttpStatusCode.OK, await SendAsync("198.51.100.7"));
        Assert.Equal(HttpStatusCode.TooManyRequests, await SendAsync("::ffff:198.51.100.7"));
        Assert.Equal(HttpStatusCode.OK, await SendAsync("198.51.100.8"));
        Assert.Equal(HttpStatusCode.OK, await SendAsync("::ffff:198.51.100.9"));
    }

    [Theory]
    [InlineData(null, "unknown")]
    [InlineData("198.51.100.7", "198.51.100.7")]
    [InlineData("::ffff:198.51.100.7", "198.51.100.7")]
    [InlineData("2001:db8:1:2:1234:5678:9abc:def0", "2001:db8:1:2::/64")]
    [InlineData("2001:db8:1:2::1", "2001:db8:1:2::/64")]
    [InlineData("fe80::1%3", "fe80::/64")]
    [InlineData("::1", "::/64")]
    public void The_attempt_key_reduces_IPv6_to_its_64_prefix(string? ip, string expected) =>
        Assert.Equal(expected, IdentitySetup.AttemptKey(ip is null ? null : IPAddress.Parse(ip)));

    // Case 4: when two admins deactivated each other at the same time, zero active admins were left.
    [Fact]
    public async Task If_two_admins_deactivate_each_other_at_the_same_time_one_is_rejected_and_an_active_admin_remains()
    {
        using var folder = new TemporaryFolder();
        var meeting = new CollectingValidator();
        using var main = Panel.FileFactory(folder);
        using var f = main.WithWebHostBuilder(b => b.ConfigureTestServices(s => s.AddSingleton<IUserValidator<User>>(meeting)));
        var a = await Panel.StaffAddAsync(f, "a@example.com", Panel.Password, AppRoles.Admin);
        var b = await Panel.StaffAddAsync(f, "b@example.com", Panel.Password, AppRoles.Admin);
        var ca = await Panel.LogInAsync(f, "a@example.com");
        var cb = await Panel.LogInAsync(f, "b@example.com");
        var ja = Panel.Token(await ca.GetStringAsync("/admin/users"));
        var jb = Panel.Token(await cb.GetStringAsync("/admin/users"));

        static Task<HttpResponseMessage> InactiveAsync(HttpClient c, string token, int id) =>
            c.PostAsync($"/admin/users?handler=Inactive&id={id}",
                new FormUrlEncodedContent(new Dictionary<string, string> { ["__RequestVerificationToken"] = token }));

        meeting.Setup(2);
        var replies = await Task.WhenAll(Task.Run(() => InactiveAsync(ca, ja, b)), Task.Run(() => InactiveAsync(cb, jb, a)));

        Assert.Single(replies, r => r.StatusCode == HttpStatusCode.Redirect);
        var red = Assert.Single(replies, r => r.StatusCode != HttpStatusCode.Redirect);
        Assert.Equal(HttpStatusCode.BadRequest, red.StatusCode);
        Assert.Contains("The last active admin cannot be deactivated", await red.Content.ReadAsStringAsync());
        using (var scope = f.Services.CreateScope())
            Assert.Equal(1, await StaffOperations.ActiveAdminCountAsync(scope.ServiceProvider.GetRequiredService<UserManager<User>>()));
    }

    [Fact]
    public async Task Operation_order_runs_the_same_key_one_at_a_time_does_not_hold_up_a_different_key_and_cleans_up_the_record()
    {
        var order = new OperationOrder();
        var first = await order.TakeAsync("x");
        var second = order.TakeAsync("x");
        Assert.False(second.IsCompleted); // the same key waits
        using (await order.TakeAsync("y")) Assert.Equal(2, order.RecordCount); // a different key does not wait
        first.Dispose();
        // releasing twice does not break the order
        (await second).Dispose();
        Assert.Equal(0, order.RecordCount);
    }
}
