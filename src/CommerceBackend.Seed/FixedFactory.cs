using CommerceBackend.Web.Data;
using Microsoft.EntityFrameworkCore;

namespace CommerceBackend.Seed;

/// <summary>A factory that creates a context from the given options without hosting (for classes that ask for a factory, like SettingReader).</summary>
sealed class FixedFactory(DbContextOptions<CommerceDb> option) : IDbContextFactory<CommerceDb>
{
    public CommerceDb CreateDbContext() => new(option);
}
