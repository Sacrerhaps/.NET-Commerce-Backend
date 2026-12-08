using CommerceBackend.Tests.Infrastructure;
using CommerceBackend.Web.Data;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace CommerceBackend.Tests;

/// <summary>Ambient performer information: the "performer" fields (page version, legal text, media) are filled from it.</summary>
public class OperationPerformerTests
{
    /// <summary>Test endpoint that returns the performer seen during the request.</summary>
    sealed class PerformerTip : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            next(app);
            app.Run(async c =>
            {
                if (c.Request.Path != "/admin/test-performer")
                {
                    c.Response.StatusCode = StatusCodes.Status404NotFound;
                    return;
                }
                await c.Response.WriteAsync(OperationPerformer.Valid.Name);
            });
        };
    }

    [Fact]
    public async Task Http_request_performer_is_the_signed_in_staff_user_or_anonymous_without_a_session()
    {
        using var main = Panel.Factory();
        using var f = main.WithWebHostBuilder(b => b.ConfigureTestServices(s => s.AddSingleton<IStartupFilter, PerformerTip>()));
        await Panel.StaffAddAsync(f, "content@example.com", Panel.Password, AppRoles.Content);
        var c = await Panel.LogInAsync(f, "content@example.com");

        Assert.Equal("content@example.com", await c.GetStringAsync("/admin/test-performer"));
        Assert.Equal(OperationPerformer.Anonymous, await Panel.Client(f).GetStringAsync("/admin/test-performer"));
    }

    [Fact]
    public void Console_performer_is_the_command_name_and_reverts_when_the_scope_ends()
    {
        Assert.StartsWith("system:", OperationPerformer.Valid.Name);
        var previous = OperationPerformer.Valid.Name;
        using (OperationPerformer.System("attempt"))
            Assert.Equal("system:attempt", OperationPerformer.Valid.Name);
        Assert.Equal(previous, OperationPerformer.Valid.Name);
    }
}
