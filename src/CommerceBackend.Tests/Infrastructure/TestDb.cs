using CommerceBackend.Web.Data;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace CommerceBackend.Tests.Infrastructure;

/// <summary>In-memory SQLite without a web server, for data layer tests only.</summary>
public sealed class TestDb : IDisposable
{
    readonly SqliteConnection connection = new("Data Source=:memory:");
    public CatalogVersion Version { get; } = new();
    public SettingVersion SettingVersion { get; } = new();
    public ContentVersion ContentVersion { get; } = new();
    readonly DbContextOptions<CommerceDb> option;

    public TestDb()
    {
        connection.Open();
        option = new DbContextOptionsBuilder<CommerceDb>()
            .UseSqlite(connection)
            
            .AddInterceptors(new CatalogChangeInterceptor(Version), new StorefrontChangeInterceptor(SettingVersion, ContentVersion))
            .Options;
        using var db = New();
        db.Database.Migrate();
    }

    public CommerceDb New() => new(option);

    /// <summary>Adds an example product with a single variant and a single category, and returns its id.</summary>
    public int ProductAdd(string slug = "example-desk", decimal price = 11_000m, string categorySlug = "desks")
    {
        using var db = New();
        var kat = db.Categories.FirstOrDefault(k => k.Slug == categorySlug) ?? new Category { Slug = categorySlug, Name = categorySlug };
        var u = new Product { Slug = slug, Name = slug };
        u.Categories.Add(new ProductCategory { Category = kat, Primary = true });
        u.Variants.Add(new ProductVariant { Name = "Standard", GrossPrice = price, VatRate = 10m });
        db.Products.Add(u);
        db.SaveChanges();
        return u.Id;
    }

    public void Dispose() => connection.Dispose();
}
