using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace CommerceBackend.Web.Infrastructure.Content;

/// <summary>Site content: setting reader, storefront content and /health "content" check.</summary>
public static class ContentSetup
{
    public static IServiceCollection AddCommerceContent(this IServiceCollection services)
    {
        services.AddSingleton<SettingReader>();
        services.AddSingleton<StorefrontContent>();
        services.AddHealthChecks().AddCheck<ContentCheck>("content");
        return services;
    }
}

/// <summary>
/// /health "content": settings and storefront content were read successfully last time, and the home page is published. On a database
/// without the first-install seed (if `CommerceBackend.Seed content-seed` was forgotten in production) the home page renders empty; this check makes that visible.
/// </summary>
sealed class ContentCheck(SettingReader setting, StorefrontContent content) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        var (sound, home) = await Task.Run(() => (setting.Sound && content.Sound, content.HomePublished), cancellationToken)
            .WaitAsync(cancellationToken);
        if (!sound) return new HealthCheckResult(context.Registration.FailureStatus, "Site content could not be read; the last good content is in use.");
        return home
            ? HealthCheckResult.Healthy()
            : new HealthCheckResult(context.Registration.FailureStatus, "Home page is not published: the first-install content was not written (CommerceBackend.Seed content-seed).");
    }
}
