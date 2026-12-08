using CommerceBackend.Web.Infrastructure;
using CommerceBackend.Web.Data;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace CommerceBackend.Tests.Infrastructure;

/// <summary>Starts the site with its own in-memory SQLite database and the development seed.</summary>
public sealed class CommerceFactory : WebApplicationFactory<Program>
{
    readonly string connection = $"Data Source=commerce-test-{Guid.NewGuid():N};Mode=Memory;Cache=Shared";
    readonly SqliteConnection holder;

    public CommerceFactory()
    {
        // The in-memory database is dropped when the last connection closes; keep one connection open for the whole test.
        holder = new SqliteConnection(connection);
        holder.Open();
    }

    /// <summary>Environment name. The server is built on first use, so it is given in the object initializer: new CommerceFactory { Environment = "Production" }.</summary>
    public string Environment { get; init; } = "Test";

    /// <summary>Extra configuration (e.g. ["Site:CanonicalAddress"] = "https://..."); overrides the defaults.</summary>
    public Dictionary<string, string?> Settings { get; init; } = [];

    string? keyFolder;

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment(Environment);
        var settings = new Dictionary<string, string?>
        {
            ["ConnectionStrings:Commerce"] = connection,
            ["Database:Provider"] = "Sqlite",
            ["Database:AutomaticSetup"] = "true",
            ["DevelopmentSeed:Limit"] = "10",
            // Background writing of the 404 log is off: tests call NotFoundAddressRecord.EmptyAsync themselves (so there is no random lock on the shared in-memory database).
            ["Operations:NotFoundAutomaticWriting"] = "false",
            // The email sender and request retention tasks are off too: tests call EmailSender.OneTypeAsync and RequestRetention.RunAsync themselves.
            ["Email:AutomaticSending"] = "false",
            ["Request:AutomaticRetention"] = "false",
        };
        if (Environment == "Production")
        {
            // AutomaticSetup is forbidden in production and a key folder is required: the factory sets up the schema and seed itself,
            // keys go to a temporary folder deleted at the end of the test. Tests can override these defaults with Settings.
            keyFolder = Path.Combine(Path.GetTempPath(), "commerce-test-keys-" + Guid.NewGuid().ToString("N"));
            settings["Database:AutomaticSetup"] = "false";
            settings["Operations:KeyFolder"] = keyFolder;
            Seed();
        }
        foreach (var (k, v) in Settings) settings[k] = v;
        builder.ConfigureAppConfiguration((_, c) => c.AddInMemoryCollection(settings));
    }

    void Seed()
    {
        using var db = new CommerceDb(new DbContextOptionsBuilder<CommerceDb>().UseSqlite(connection).Options);
        db.Database.Migrate();
        if (!db.Products.Any()) DevelopmentSeed.UploadAsync(db, WebRoot(), default, 10).GetAwaiter().GetResult();
        ContentSeed.UploadAsync(db).GetAwaiter().GetResult(); // what CommerceBackend.Seed content-seed does in production
    }

    /// <summary>The src/CommerceBackend.Web folder (for Data/products.json).</summary>
    static string WebRoot()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "CommerceBackend.Web", "CommerceBackend.Web.csproj")))
                return Path.Combine(d.FullName, "CommerceBackend.Web");
        throw new DirectoryNotFoundException("CommerceBackend.Web project folder not found.");
    }

    /// <summary>A client that does not follow redirects. If address is given, requests go with that scheme and host (e.g. https://www.…).</summary>
    public HttpClient Client(string? address = null) => CreateClient(new WebApplicationFactoryClientOptions
    {
        AllowAutoRedirect = false,
        BaseAddress = new Uri(address ?? "http://localhost"),
    });

    public CommerceDb Db() => Services.GetRequiredService<IDbContextFactory<CommerceDb>>().CreateDbContext();

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing)
        {
            holder.Dispose();
            if (keyFolder is not null)
                try { Directory.Delete(keyFolder, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }
}
