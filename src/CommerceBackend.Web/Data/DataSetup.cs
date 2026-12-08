using System.Globalization;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;

namespace CommerceBackend.Web.Data;

// Configuration (appsettings / environment variables):
//   ConnectionStrings:Commerce      connection string (in production only as an environment variable: ConnectionStrings__Commerce)
//   Database:Provider               Sqlite (local/test) | SqlServer (production candidate)
//   Database:AutomaticSetup         when true, pending migrations are applied at startup (Migrate), plus the development seed if empty
//                                  and the initial content (ContentSeed) if missing.
//                                  In Production the site does not start when this is true.
//   Database:StartupTimeTimeoutSeconds  maximum duration of the startup migration check (default 20). When exceeded a warning is logged and
//                                  startup continues, so a SQL Server retry does not exceed IIS's 120-second startup limit.
// In production the schema changes only through a migration SQL script (dotnet ef migrations script --idempotent); the application never changes it itself.
// Migration sets are separate per provider: Data/Migrations/{Sqlite,SqlServer} (ProviderMigrations).
public static class DataSetup
{
    public static IServiceCollection AddCommerceData(this IServiceCollection services)
    {
        services.AddSingleton<CatalogVersion>();
        services.AddSingleton<CatalogChangeInterceptor>();
        services.AddSingleton<SettingVersion>();
        services.AddSingleton<ContentVersion>();
        services.AddSingleton<StorefrontChangeInterceptor>();
        // Configuration is not read here but on first use, so tests can change the connection string afterwards.
        services.AddDbContextFactory<CommerceDb>((sp, o) =>
        {
            var config = sp.GetRequiredService<IConfiguration>();
            var root = sp.GetRequiredService<IHostEnvironment>().ContentRootPath;
            ProviderSelect(o, config["Database:Provider"], config.GetConnectionString("Commerce"), root);
            o.AddInterceptors(sp.GetRequiredService<CatalogChangeInterceptor>(), sp.GetRequiredService<StorefrontChangeInterceptor>());
        });
        return services;
    }

    internal static void ProviderSelect(DbContextOptionsBuilder o, string? provider, string? connection, string? contentRoot)
    {
        if (string.IsNullOrWhiteSpace(connection))
            throw new InvalidOperationException("ConnectionStrings:Commerce is not defined.");

        switch (provider ?? "Sqlite")
        {
            case "Sqlite":
                o.UseSqlite(SqlitePathResolve(connection, contentRoot));
                break;
            case "SqlServer":
                o.UseSqlServer(connection, x => x.EnableRetryOnFailure());
                break;
            default:
                throw new InvalidOperationException($"Unknown database provider: {provider}");
        }
    }

    /// <summary>A relative SQLite file path is resolved against the content root, not the working directory.</summary>
    static string SqlitePathResolve(string connection, string? contentRoot)
    {
        var b = new SqliteConnectionStringBuilder(connection);
        var source = b.DataSource;
        if (contentRoot is null || b.Mode == SqliteOpenMode.Memory || source.StartsWith("file:", StringComparison.Ordinal)
            || source == ":memory:" || Path.IsPathRooted(source))
            return connection;
        b.DataSource = Path.Combine(contentRoot, source);
        Directory.CreateDirectory(Path.GetDirectoryName(b.DataSource)!);
        return b.ToString();
    }

    /// <summary>
    /// Prepares the database at startup (only with AutomaticSetup) or counts pending migrations; finally writes a single startup summary line.
    /// In Production the site does NOT start with AutomaticSetup=true: in production the schema changes only through a script applied manually after a backup.
    /// </summary>
    public static async Task DataPrepareAsync(this WebApplication app)
    {
        var log = app.Logger;
        var automaticSetup = app.Configuration.GetValue<bool>("Database:AutomaticSetup");
        var provider = app.Configuration["Database:Provider"] ?? "Sqlite";

        if (automaticSetup && app.Environment.IsProduction())
            throw new InvalidOperationException(
                "Database:AutomaticSetup cannot be true in the Production environment: in production the schema changes only through a migration script. " +
                "Set it to false and also check the environment variable Database__AutomaticSetup.");

        var factory = app.Services.GetRequiredService<IDbContextFactory<CommerceDb>>();
        string pending;

        if (automaticSetup)
        {
            await using var db = await factory.CreateDbContextAsync();
            await OldSchemaAuditAsync(db);
            var toapply = (await db.Database.GetPendingMigrationsAsync()).ToList();
            await db.Database.MigrateAsync();
            if (toapply.Count > 0)
                log.LogInformation("Applied migration: {List}", string.Join(", ", toapply));
            if (!await db.Products.AnyAsync())
            {
                using var _ = OperationPerformer.System("development-seed");
                var quantity = await DevelopmentSeed.UploadAsync(db, app.Environment.ContentRootPath, default, app.Configuration.GetValue<int?>("DevelopmentSeed:Limit"));
                log.LogInformation("Development seed loaded: {Quantity} products", quantity);
            }
            // Initial content (settings, home, menus): only missing items are written. In production use CommerceBackend.Seed content-seed.
            using (OperationPerformer.System("content-seed"))
            {
                var content = await ContentSeed.UploadAsync(db);
                if (!content.Empty)
                    log.LogInformation("Content seed written: {Setting} settings, {SitePage} pages, {Menu} menus, {Cleared} settings cleared", content.Setting, content.SitePage, content.Menu, content.Cleared);
            }
            pending = "0 (applied automatically)";
        }
        else
        {
            var duration = app.Configuration.GetValue("Database:StartupTimeTimeoutSeconds", 20);
            using var time = new CancellationTokenSource(TimeSpan.FromSeconds(duration));
            // Task.Run: so the timeout also works with a provider that runs synchronously (SQLite). When time runs out the query is left running in the background.
            var task = Task.Run(async () =>
            {
                await using var db = await factory.CreateDbContextAsync(time.Token);
                return (await db.Database.GetPendingMigrationsAsync(time.Token)).ToList();
            });
            try
            {
                var list = await task.WaitAsync(time.Token);
                pending = list.Count.ToString(CultureInfo.InvariantCulture);
                if (list.Count > 0)
                    log.LogWarning("The database has {Quantity} unapplied migrations: {List}. Generate a script and apply it manually after a backup.",
                        list.Count, string.Join(", ", list));
            }
            catch (OperationCanceledException) when (time.IsCancellationRequested)
            {
                log.LogWarning("The startup migration check did not finish within {Duration} seconds; continuing without waiting. The database may be slow or unreachable.", duration);
                pending = "unknown (timeout)";
            }
            catch (Exception ex)
            {
                log.LogError(ex, "Could not reach the database; the site is starting, and product pages return 503 until the database is back.");
                pending = "unknown (no connection)";
            }
        }

        log.LogInformation("Startup: environment {Environment}, database {Provider}, AutomaticSetup {AutomaticSetup}, pending migration {Pending}",
            app.Environment.EnvironmentName, provider, automaticSetup, pending);
    }

    /// <summary>
    /// A development database created before migrations existed (via EnsureCreated) has no migration history table;
    /// Migrate would try to create the tables again and fail with a confusing error. On a database with tables but no applied
    /// migrations, startup stops with a clear message. An empty (new) database is set up without problems.
    /// </summary>
    internal static async Task OldSchemaAuditAsync(CommerceDb db)
    {
        var builder = db.GetService<IRelationalDatabaseCreator>();
        if (!await builder.ExistsAsync() || !await builder.HasTablesAsync()) return;
        if ((await db.Database.GetAppliedMigrationsAsync()).Any()) return;
        throw new InvalidOperationException(
            "The development database was created before migrations (tables exist, no migration history). The schema is now created only " +
            "through migrations: delete App_Data/commerce-development.db (and the -shm/-wal files if present) and start again.");
    }
}

/// <summary>
/// For dotnet ef. The provider comes from the COMMERCE_PROVIDER environment variable (default SqlServer), no connection is needed. The migration
/// set is chosen by provider (ProviderMigrations); the commands:
///   COMMERCE_PROVIDER=SqlServer dotnet ef migrations script --idempotent -p src/CommerceBackend.Web -o schema.sql
/// </summary>
public sealed class CommerceDbDesignFactory : IDesignTimeDbContextFactory<CommerceDb>
{
    public CommerceDb CreateDbContext(string[] args)
    {
        var o = new DbContextOptionsBuilder<CommerceDb>();
        var provider = Environment.GetEnvironmentVariable("COMMERCE_PROVIDER") ?? "SqlServer";
        var connection = Environment.GetEnvironmentVariable("COMMERCE_CONNECTION")
                       ?? (provider == "Sqlite" ? "Data Source=design.db" : "Server=.;Database=Commerce;Trusted_Connection=True;TrustServerCertificate=True");
        DataSetup.ProviderSelect(o, provider, connection, null);
        return new CommerceDb(o.Options);
    }
}
