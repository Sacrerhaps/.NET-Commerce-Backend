using CommerceBackend.Web.Infrastructure;
using CommerceBackend.Web.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection.Extensions;

// In the CommerceBackend.Web namespace so that Program.cs needs no extra using, only two call lines.
namespace CommerceBackend.Web;

public static class RedirectSetup
{
    public static IServiceCollection AddCommerceRedirect(this IServiceCollection services)
    {
        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<RedirectVersion>();
        services.AddSingleton<RedirectChangeInterceptor>();
        services.AddSingleton<RedirectCache>();
        // The interceptor is added to the context options set up by AddCommerceData: EF applies all option records in order,
        // AddInterceptors does not remove earlier ones, so call order does not matter. The context factory is a singleton, so this setting is too.
        services.ConfigureDbContext<CommerceDb>(
            (sp, o) => o.AddInterceptors(sp.GetRequiredService<RedirectChangeInterceptor>()), ServiceLifetime.Singleton);
        return services;
    }

    /// <summary>Called before static files, UseRouting and status code pages.</summary>
    public static IApplicationBuilder UseCommerceRedirect(this IApplicationBuilder app) =>
        app.UseMiddleware<RedirectSearchLayer>();
}
