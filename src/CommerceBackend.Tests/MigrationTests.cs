using System.Net;
using CommerceBackend.Tests.Infrastructure;
using CommerceBackend.Web.Data;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CommerceBackend.Tests;

/// <summary>
/// The schema is created only through migrations. There is a separate set per provider (ProviderMigrations): SQLite is applied locally and
/// in tests, a script is generated for SQL Server. Both sets match the model exactly (no pending model changes) and
/// progress with the same names in the same order.
/// </summary>
public class MigrationTests
{
    static CommerceDb SqlServerContext() =>
        new(new DbContextOptionsBuilder<CommerceDb>().UseSqlServer("Server=.;Database=Commerce;Trusted_Connection=True;TrustServerCertificate=True").Options);

    static List<string> Names(IEnumerable<string> ids) => ids.Select(x => x[(x.IndexOf('_') + 1)..]).ToList();

    [Fact]
    public void The_SQLite_schema_is_created_by_migrations_with_no_pending_model_changes()
    {
        using var t = new TestDb(); // TestDb sets up the schema with Migrate
        using var db = t.New();
        Assert.Equal(db.Database.GetMigrations(), db.Database.GetAppliedMigrations());
        Assert.Empty(db.Database.GetPendingMigrations());
        Assert.False(db.Database.HasPendingModelChanges(), "The model changed but there is no SQLite migration: add a new migration to Data/Migrations/Sqlite.");
        Assert.Contains("InitialCreate", Names(db.Database.GetMigrations()));

        // The media schema: the new tables and columns exist and can be written and read.
        db.MediaFiles.Add(new MediaFile { Hash = new string('a', 64), OriginalPath = "original/a.jpg", Type = "image/jpeg", FocusX = 0.3, FocusY = 0.7 });
        db.SaveChanges();
        Assert.Equal(0.3, db.MediaFiles.AsNoTracking().Single().FocusX);
        Assert.False(db.ProductCategories.Any(x => x.Order != 0));
        Assert.False(db.Categories.Any(x => x.Login != null || x.CoverMediaId != null));
        Assert.False(db.Images.Any(x => x.MediaId != null));
    }

    [Fact]
    public void The_SQL_Server_set_progresses_with_the_same_names_and_has_no_pending_model_changes()
    {
        using var sqlite = new TestDb();
        using var s = sqlite.New();
        using var ss = SqlServerContext();
        Assert.Equal(Names(s.Database.GetMigrations()), Names(ss.Database.GetMigrations()));
        Assert.False(ss.Database.HasPendingModelChanges(), "The model changed but there is no SQL Server migration: add a new migration to Data/Migrations/SqlServer.");
        // The sets really are separate: the ids (time stamp) and namespaces differ.
        Assert.Empty(s.Database.GetMigrations().Intersect(ss.Database.GetMigrations()));
    }

    [Fact]
    public void An_idempotent_script_is_generated_for_SQL_Server()
    {
        using var db = SqlServerContext();
        var script = db.GetService<IMigrator>().GenerateScript(options: MigrationsSqlGenerationOptions.Idempotent);
        Assert.Contains("IF NOT EXISTS", script);
        Assert.Contains("CREATE TABLE [MediaFiles]", script);
        Assert.Contains("[ManufacturerCode] IS NOT NULL", script); // filtered unique index
        Assert.Contains("CK_MediaFile_Focus", script);
        Assert.Contains("__EFMigrationsHistory", script);
    }

    [Fact]
    public void An_unknown_provider_reports_that_there_is_no_migration_set()
    {
        var ex = Assert.Throws<InvalidOperationException>(() => ProviderMigrations.NameField("Npgsql.EntityFrameworkCore.PostgreSQL"));
        Assert.Contains("No migration set for this provider", ex.Message);
        Assert.Equal(ProviderMigrations.SqliteNameField, ProviderMigrations.NameField("Microsoft.EntityFrameworkCore.Sqlite"));
        Assert.Equal(ProviderMigrations.SqlServerNameField, ProviderMigrations.NameField("Microsoft.EntityFrameworkCore.SqlServer"));
    }

    [Fact]
    public void On_a_development_database_created_before_migrations_startup_stops_with_a_clear_message()
    {
        using var k = new TemporaryFolder();
        var path = k.Alt("old.db");
        // The old way: EnsureCreated (no migration history table).
        using (var db = new CommerceDb(new DbContextOptionsBuilder<CommerceDb>().UseSqlite($"Data Source={path};Pooling=False").Options))
            db.Database.EnsureCreated();

        using var f = new CommerceFactory { Settings = { ["ConnectionStrings:Commerce"] = $"Data Source={path};Pooling=False" } };
        var ex = Assert.ThrowsAny<Exception>(() => f.Services);
        var message = ex.GetBaseException().Message;
        Assert.Contains("created before migrations", message);
        Assert.Contains("start again", message);
    }

    [Fact]
    public async Task An_empty_file_database_is_set_up_by_migrations_and_seeded_in_automatic_setup()
    {
        using var k = new TemporaryFolder();
        var path = k.Alt("new.db");
        using (var f = new CommerceFactory { Settings = { ["ConnectionStrings:Commerce"] = $"Data Source={path};Pooling=False" } })
        {
            Assert.Equal(HttpStatusCode.OK, (await f.Client().GetAsync("/health")).StatusCode);
            using var db = f.Db();
            Assert.Empty(db.Database.GetPendingMigrations());
            Assert.Equal(10, db.Products.Count());
        }
        SqliteConnection.ClearAllPools();
    }

    [Fact]
    public async Task A_pending_migration_gives_503_in_health_and_a_warning_in_the_startup_log()
    {
        using var k = new TemporaryFolder();
        var path = k.Alt("missing.db");
        var log = k.Alt("log");
        int migrationCount;
        using (var db = new CommerceDb(new DbContextOptionsBuilder<CommerceDb>().UseSqlite($"Data Source={path};Pooling=False").Options))
        {
            migrationCount = db.Database.GetMigrations().Count();
            db.Database.Migrate();
            // As if the script was not applied in production: the code is ahead by all the migrations.
            db.Database.ExecuteSqlRaw("DELETE FROM \"__EFMigrationsHistory\"");
        }

        using (var f = TestDatabase.Site($"Data Source={path};Pooling=False", new() { ["Operations:LogFolder"] = log }))
        {
            var r = await f.Client().GetAsync("/health");
            Assert.Equal(HttpStatusCode.ServiceUnavailable, r.StatusCode);
            Assert.Equal("Unhealthy", await r.Content.ReadAsStringAsync()); // the detail does not leak into the body
        }

        var file = Assert.Single(Directory.GetFiles(log, "commerce-*.log"));
        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        var text = await new StreamReader(stream).ReadToEndAsync();
        Assert.Contains($"{migrationCount} unapplied migrations", text);
        Assert.Contains($"pending migration {migrationCount}", text);
        SqliteConnection.ClearAllPools();
    }
}
