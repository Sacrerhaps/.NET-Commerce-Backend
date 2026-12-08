using CommerceBackend.Web.Data;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace CommerceBackend.Web.Infrastructure;

/// <summary>
/// /health: polled by an external uptime service. Four checks; if any fails it returns 503 "Unhealthy", if all pass 200 "Healthy":
///   database  connection plus a cheap query that touches the schema (fails if the tables are missing, e.g. the schema script was not applied)
///   schema        no unapplied migrations (fails if the code expects a newer schema but the script was not run)
///   catalog     whether the last setup of the storefront catalog succeeded (if not, the site runs with an old or empty catalog)
///   image      whether the native SkiaSharp library loads (if not, images cannot be uploaded from the panel; MediaPipeline.cs)
/// The body is only that single word: no error details, connection string or version leak; the reply is not cached.
/// The error itself goes to the log (HealthCheckService).
/// </summary>
public static class Health
{
    public const string Path = "/health";
    static readonly TimeSpan TimeTimeout = TimeSpan.FromSeconds(10);

    internal static IServiceCollection AddCommerceHealth(this IServiceCollection services)
    {
        // CommerceDb is also resolved as a scoped service thanks to AddDbContextFactory.
        // CanConnect alone is not enough: a connection succeeds even without tables. A query that touches Products also tests the schema.
        services.AddHealthChecks()
            .AddDbContextCheck<CommerceDb>("database", customTestQuery: async (db, ct) =>
            {
                await db.Products.AnyAsync(ct);
                return true;
            })
            .AddCheck<SchemaCheck>("schema")
            .AddCheck<CatalogCheck>("catalog");
        // So that SQL Server's retry strategy does not make the probe wait for minutes.
        services.PostConfigure<HealthCheckServiceOptions>(o =>
        {
            foreach (var r in o.Registrations)
                if (r.Timeout == Timeout.InfiniteTimeSpan) r.Timeout = TimeTimeout;
        });
        return services;
    }

    public static IEndpointConventionBuilder MapCommerceHealth(this IEndpointRouteBuilder app) =>
        app.MapHealthChecks(Path, new HealthCheckOptions
        {
            AllowCachingResponses = false,
            ResponseWriter = (ctx, report) =>
            {
                ctx.Response.ContentType = "text/plain; charset=utf-8";
                ctx.Response.Headers["X-Robots-Tag"] = "noindex";
                return ctx.Response.WriteAsync(report.Status.ToString());
            },
        });
}

/// <summary>Unhealthy if migrations are pending (the count is in the description and goes to the log; not written to the body).</summary>
sealed class SchemaCheck(IDbContextFactory<CommerceDb> factory) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        var pending = (await db.Database.GetPendingMigrationsAsync(cancellationToken)).ToList();
        return pending.Count == 0
            ? HealthCheckResult.Healthy()
            : new HealthCheckResult(context.Registration.FailureStatus, $"{pending.Count} unapplied migrations: {string.Join(", ", pending)}");
    }
}

/// <summary>
/// Unhealthy if the catalog is running on the last good snapshot (setup failed). If the period has expired, this probe
/// triggers the refresh: when the database is back the warning clears without waiting for a visitor. If the refresh hangs, the timeout cuts the probe
/// and the refresh continues in the background.
/// </summary>
sealed class CatalogCheck(Catalog catalog) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        var sound = await Task.Run(() => catalog.Sound, cancellationToken).WaitAsync(cancellationToken);
        return sound
            ? HealthCheckResult.Healthy()
            : new HealthCheckResult(context.Registration.FailureStatus, "The catalog could not be built; the existing snapshot is in use.");
    }
}
