using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace CommerceBackend.Web.Data;

public sealed partial class CommerceDb
{
    /// <summary>
    /// Commerce settings for the Identity tables. The Identity schema version is deliberately not set (default, no passkey
    /// table): the version is read from IdentityOptions in DI, while the console and dotnet ef run without DI; both must
    /// produce the same model (test: IdentityModelTests).
    /// </summary>
    static void IdentityModel(ModelBuilder m)
    {
        m.Entity<User>(e =>
        {
            e.Property(x => x.NameSurname).HasMaxLength(128);
        });

        // Key columns are 128 so the composite primary key stays under SQL Server's 900-byte limit (the default 256 exceeds it).
        m.Entity<IdentityUserLogin<int>>(e =>
        {
            e.Property(x => x.LoginProvider).HasMaxLength(128);
            e.Property(x => x.ProviderKey).HasMaxLength(128);
        });
        m.Entity<IdentityUserToken<int>>(e =>
        {
            e.Property(x => x.LoginProvider).HasMaxLength(128);
            e.Property(x => x.Name).HasMaxLength(128);
        });

        m.Entity<IdentityRole<int>>().HasData(AppRoles.Seed);
    }
}
