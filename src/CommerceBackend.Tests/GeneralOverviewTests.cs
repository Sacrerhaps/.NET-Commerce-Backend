using CommerceBackend.Tests.Infrastructure;
using CommerceBackend.Web.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CommerceBackend.Tests;

/// <summary>The panel start screen shows no sample data; requests are visible only to a permitted role.</summary>
public sealed class GeneralOverviewTests
{
    static async Task RequestAddAsync(CommerceFactory f, string name)
    {
        using var scope = f.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CommerceDb>();
        db.Requests.Add(new Request { Type = RequestType.Contact, Status = RequestStatus.New, Name = name, Message = "Test", CreationDate = DateTime.UtcNow });
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task Dashboard_shows_the_real_request_instead_of_sample_data()
    {
        using var f = Panel.Factory();
        await Panel.StaffAddAsync(f, "admin@example.com", Panel.Password, AppRoles.Admin);
        await RequestAddAsync(f, "Real Customer");
        var client = await Panel.LogInAsync(f, "admin@example.com");

        var html = await client.GetStringAsync("/admin");

        Assert.Contains("Real Customer", html);
        Assert.Matches("(?i)\\b1\\b[^<]*request", html);
        foreach (var example in new[] { "Atlas Logistics", "1,284,600", "#C-1042", "John K.", "sample data" })
            Assert.DoesNotContain(example, html, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Content_role_does_not_see_requests_on_the_dashboard()
    {
        using var f = Panel.Factory();
        await Panel.StaffAddAsync(f, "content@example.com", Panel.Password, AppRoles.Content);
        await RequestAddAsync(f, "Hidden Customer");
        var client = await Panel.LogInAsync(f, "content@example.com");

        var html = await client.GetStringAsync("/admin");

        Assert.DoesNotContain("Hidden Customer", html);
        Assert.DoesNotContain("Last requests", html);
        Assert.Contains("Published product", html);
    }
}
