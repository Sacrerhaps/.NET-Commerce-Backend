using System.Net;
using CommerceBackend.Tests.Infrastructure;
using CommerceBackend.Web.Infrastructure;
using CommerceBackend.Web.Data;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Serilog;
using Serilog.Core;
using Serilog.Events;

namespace CommerceBackend.Tests;

public class HealthTests(CommerceFactory f) : IClassFixture<CommerceFactory>
{
    [Fact]
    public async Task Health_returns_200_Healthy_without_caching_while_the_database_is_up()
    {
        var r = await f.Client().GetAsync("/health");
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.Equal("Healthy", await r.Content.ReadAsStringAsync());
        Assert.Equal("text/plain", r.Content.Headers.ContentType?.MediaType);
        Assert.True(r.Headers.CacheControl?.NoStore);
    }

    [Fact]
    public void Scoped_CommerceDb_resolves()
    {
        // The health check takes the context from the scope; the factory must provide it too.
        using var scope = f.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CommerceDb>();
        Assert.True(db.Database.CanConnect());
    }
}

public class HealthErrorTest
{
    [Fact]
    public async Task Health_returns_503_Unhealthy_without_leaking_details_when_the_database_is_missing()
    {
        using var k = new TemporaryFolder();
        var path = k.Alt("nonexistent", "commerce.db");
        using var f = new CommerceFactory { Environment = "Test", Settings = new()
        {
            ["ConnectionStrings:Commerce"] = $"Data Source={path};Mode=ReadOnly",
            ["Database:AutomaticSetup"] = "false",
        } };

        var r = await f.Client().GetAsync("/health");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, r.StatusCode);
        Assert.Equal("Unhealthy", await r.Content.ReadAsStringAsync());
    }
}

public sealed class MediaFixture : IDisposable
{
    public TemporaryFolder Root { get; } = new();
    public CommerceFactory Site { get; }

    public MediaFixture()
    {
        var media = Root.Alt("media");
        Directory.CreateDirectory(Path.Combine(media, "product"));
        File.WriteAllBytes(Path.Combine(media, "product", "desk.webp"), [1, 2, 3]);
        File.WriteAllBytes(Path.Combine(media, "catalog.pdf"), [4, 5]);
        File.WriteAllText(Path.Combine(media, "web.config"), "<hidden/>");
        File.WriteAllText(Path.Combine(media, "setup.exe"), "MZ");
        File.WriteAllText(Path.Combine(media, "Code.cs"), "class A {}");
        File.WriteAllText(Path.Combine(media, "drawing.svg"), "<svg onload='alert(1)'/>");
        File.WriteAllBytes(Path.Combine(media, ".hidden.png"), [7]);
        // A file of the same type OUTSIDE the media folder: only the folder limit protects it.
        File.WriteAllBytes(Root.Alt("outside.png"), [9, 9, 9]);

        Site = new CommerceFactory { Environment = "Test", Settings = new() { ["Media:Folder"] = media } };
    }

    public void Dispose()
    {
        Site.Dispose();
        Root.Dispose();
    }
}

public class MediaTests(MediaFixture m) : IClassFixture<MediaFixture>
{
    [Fact]
    public async Task Image_in_the_media_folder_is_served_with_long_caching()
    {
        var r = await m.Site.Client().GetAsync("/media/product/desk.webp");
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.Equal([1, 2, 3], await r.Content.ReadAsByteArrayAsync());
        Assert.Equal("image/webp", r.Content.Headers.ContentType?.MediaType);
        Assert.Equal(TimeSpan.FromDays(365), r.Headers.CacheControl?.MaxAge);
        Assert.True(r.Headers.CacheControl?.Public);
    }

    [Fact]
    public async Task Pdf_is_served()
    {
        var r = await m.Site.Client().GetAsync("/media/catalog.pdf");
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.Equal("application/pdf", r.Content.Headers.ContentType?.MediaType);
    }

    [Theory]
    [InlineData("/media/web.config")]
    [InlineData("/media/setup.exe")]
    [InlineData("/media/Code.cs")]
    [InlineData("/media/drawing.svg")]
    [InlineData("/media/.hidden.png")]
    public async Task Files_other_than_images_and_pdf_are_not_served(string path)
    {
        var r = await m.Site.Client().GetAsync(path);
        Assert.Equal(HttpStatusCode.NotFound, r.StatusCode);
    }

    [Theory]
    [InlineData("/media/../outside.png")]
    [InlineData("/media/product/../../outside.png")]
    [InlineData("/media/..%2fdisarida.png")]
    [InlineData("/media/..\\outside.png")]
    public async Task Paths_cannot_escape_the_media_folder(string path)
    {
        // HttpClient normalizes "../" (and %2e%2e) before sending, so the raw path is given to TestServer directly.
        var c = await m.Site.Server.SendAsync(x =>
        {
            x.Request.Method = "GET";
            x.Request.Path = path;
        });
        Assert.Equal(404, c.Response.StatusCode);
    }
}

public class MediaUnconfiguredTest(CommerceFactory f) : IClassFixture<CommerceFactory>
{
    [Fact]
    public async Task Media_returns_404_without_a_media_setting_and_the_site_stays_up()
    {
        Assert.Equal(HttpStatusCode.NotFound, (await f.Client().GetAsync("/media/product/desk.webp")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await f.Client().GetAsync("/health")).StatusCode);
    }
}

public class KeyTests
{
    [Fact]
    public void DataProtection_key_is_written_to_the_configured_folder_and_read_back_on_restart()
    {
        using var k = new TemporaryFolder();
        var folder = k.Alt("keys");
        var setting = new Dictionary<string, string?> { ["Operations:KeyFolder"] = folder };
        string encrypted;

        using (var f = new CommerceFactory { Environment = "Test", Settings = setting })
        {
            Assert.Equal("Commerce", f.Services.GetRequiredService<IOptions<DataProtectionOptions>>().Value.ApplicationDiscriminator);
            encrypted = f.Services.GetRequiredService<IDataProtectionProvider>().CreateProtector("test").Protect("cart-42");
            Assert.NotEmpty(Directory.GetFiles(folder, "key-*.xml"));
        }

        // Pool recycle or redeploy: the new process reads from the same folder and the old cookie still decrypts.
        using (var f = new CommerceFactory { Environment = "Test", Settings = setting })
            Assert.Equal("cart-42", f.Services.GetRequiredService<IDataProtectionProvider>().CreateProtector("test").Unprotect(encrypted));
    }
}

public class StartupTests
{
    [Fact]
    public void Production_does_not_start_when_AutomaticSetup_is_true()
    {
        using var k = new TemporaryFolder();
        using var f = new CommerceFactory { Environment = "Production", Settings = new()
        {
            ["Database:AutomaticSetup"] = "true",
            ["Operations:KeyFolder"] = k.Alt("keys"),
            ["Site:CanonicalAddress"] = "https://www.example.com",
        } };
        var ex = Assert.ThrowsAny<Exception>(() => f.Services);
        Assert.Contains("AutomaticSetup", ex.Message);
    }

    [Fact]
    public void Production_does_not_start_without_a_key_folder()
    {
        using var f = new CommerceFactory { Environment = "Production", Settings = new()
        {
            ["Operations:KeyFolder"] = "",
            ["Site:CanonicalAddress"] = "https://www.example.com",
        } };
        var ex = Assert.ThrowsAny<Exception>(() => f.Services);
        Assert.Contains("Operations:KeyFolder", ex.Message);
    }

    [Fact]
    public async Task Production_starts_with_correct_settings()
    {
        using var k = new TemporaryFolder();
        using var f = new CommerceFactory { Environment = "Production", Settings = new()
        {
            ["Database:AutomaticSetup"] = "false",
            ["Operations:KeyFolder"] = k.Alt("keys"),
            ["Site:CanonicalAddress"] = "https://www.example.com",
        } };
        var r = await f.Client("https://www.example.com").GetAsync("/health");
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
    }
}

public class LoggingTests
{
    [Fact]
    public async Task Startup_summary_is_written_to_the_log_file_when_a_log_folder_is_given()
    {
        using var k = new TemporaryFolder();
        var folder = k.Alt("log");
        using (var f = new CommerceFactory { Environment = "Test", Settings = new() { ["Operations:LogFolder"] = folder } })
            await f.Client().GetAsync("/health");

        var file = Assert.Single(Directory.GetFiles(folder, "commerce-*.log"));
        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        var text = await new StreamReader(stream).ReadToEndAsync();
        Assert.Contains("Startup: environment Test, database Sqlite, AutomaticSetup true, pending migration 0 (", text);
    }

    [Fact]
    public void Logging_LogLevel_levels_pass_through_to_Serilog_unchanged()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Logging:LogLevel:Default"] = "Information",
            ["Logging:LogLevel:Microsoft.EntityFrameworkCore.Database.Command"] = "Warning",
            ["Logging:LogLevel:Commerce.Detail"] = "Debug",
        }).Build();
        var collected = new Collector();
        var lc = new LoggerConfiguration().WriteTo.Sink(collected);
        Logging.LevelsApply(lc, config.GetSection("Logging:LogLevel"));
        using (var log = lc.CreateLogger())
        {
            var ef = log.ForContext(Constants.SourceContextPropertyName, "Microsoft.EntityFrameworkCore.Database.Command");
            ef.Information("SELECT 1");
            ef.Warning("slow query");
            var site = log.ForContext(Constants.SourceContextPropertyName, "CommerceBackend.Web");
            site.Debug("detail");
            site.Information("info");
            log.ForContext(Constants.SourceContextPropertyName, "Commerce.Detail.Alt").Debug("allowed detail");
        }

        Assert.Equal(["slow query", "info", "allowed detail"], collected.Messages);
    }

    sealed class Collector : ILogEventSink
    {
        public List<string> Messages { get; } = [];
        public void Emit(LogEvent e) => Messages.Add(e.MessageTemplate.Text);
    }
}
