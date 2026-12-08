using CommerceBackend.Tests.Infrastructure;
using CommerceBackend.Web.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace CommerceBackend.Tests;

/// <summary>Identity model: the site, the console and dotnet ef produce the same schema; SQL Server key limits and role seed.</summary>
public class IdentityModelTests
{
    /// <summary>Every context builds its own model (the cache is not shared).</summary>
    sealed class SeparateModel : IModelCacheKeyFactory
    {
        public object Create(DbContext context, bool designTime) => new();
    }

    static string Script(DbContextOptions<CommerceDb> o)
    {
        using var db = new CommerceDb(new DbContextOptionsBuilder<CommerceDb>(o).ReplaceService<IModelCacheKeyFactory, SeparateModel>().Options);
        return db.Database.GenerateCreateScript();
    }

    /// <summary>
    /// The Identity schema version is read from IdentityOptions in DI; the console (CommerceBackend.Seed) and dotnet ef run without DI. If the two build
    /// different models, the migrations and the running site disagree (e.g. the .NET 10 passkey table appears in one and not the other).
    /// </summary>
    [Fact]
    public void The_model_is_the_same_on_the_site_and_in_the_console()
    {
        using var f = new CommerceFactory();
        var site = Script(f.Services.GetRequiredService<DbContextOptions<CommerceDb>>());
        var console = Script(new DbContextOptionsBuilder<CommerceDb>().UseSqlite("Data Source=:memory:").Options);
        Assert.Equal(console, site);
        Assert.Contains("\"AspNetUsers\"", site);
        Assert.DoesNotContain("Passkey", site);
    }

    [Fact]
    public void In_the_SQL_Server_schema_identity_keys_are_short_and_roles_are_seeded()
    {
        var s = Script(new DbContextOptionsBuilder<CommerceDb>().UseSqlServer("Server=.;Database=Commerce;Trusted_Connection=True").Options);
        Assert.Contains("[LoginProvider] nvarchar(128) NOT NULL", s);
        Assert.Contains("[ProviderKey] nvarchar(128) NOT NULL", s);
        Assert.Contains("[Name] nvarchar(128) NOT NULL", s);
        Assert.Contains("[NameSurname] nvarchar(128) NOT NULL", s);
        // A user is always staff: there is no account type column.
        var users = s[s.IndexOf("CREATE TABLE [AspNetUsers]", StringComparison.Ordinal)..];
        users = users[..users.IndexOf(");", StringComparison.Ordinal)];
        Assert.DoesNotContain("[Type]", users);
        foreach (var role in AppRoles.All) Assert.Contains($"N'{role}'", s);
    }

    [Fact]
    public void A_new_user_gets_its_creation_date_stamped_on_save()
    {
        using var t = new TestDb();
        using var db = t.New();
        db.Users.Add(new User { UserName = "a@example.com", Email = "a@example.com", NameSurname = "A", SecurityStamp = "x" });
        db.SaveChanges();
        Assert.NotEqual(default, db.Users.Single().CreationDate);
    }
}
