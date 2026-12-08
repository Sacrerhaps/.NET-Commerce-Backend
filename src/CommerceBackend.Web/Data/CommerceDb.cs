using CommerceBackend.Web.Shared;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace CommerceBackend.Web.Data;

/// <summary>
/// Single database context: catalog, settings, identity (Identity tables).
/// The Identity model is in CommerceDb.Identity.cs, schema migrations under Data/Migrations/{Sqlite,SqlServer}
/// (ProviderMigrations picks by provider).
/// Concurrency: for ITimeStamped entities UpdateDate is the optimistic concurrency token; a record read from the database and
/// modified throws DbUpdateConcurrencyException if someone else wrote after it was read (panel: PanelPageModel).
/// </summary>
public sealed partial class CommerceDb(DbContextOptions<CommerceDb> options)
    : IdentityDbContext<User, IdentityRole<int>, int>(options)
{
    /// <summary>Every string without an explicit length gets this limit (a string without length cannot have a unique index).</summary>
    public const int DefaultLength = 256;
    public const int SlugLength = 200;
    public const int PathLength = 512;
    public const int LongText = 20_000;
    public const int DocumentText = 200_000;
    /// <summary>Manufacturer code and stock code.</summary>
    public const int CodeLength = 64;

    public DbSet<Category> Categories => Set<Category>();
    public DbSet<Product> Products => Set<Product>();
    public DbSet<ProductCategory> ProductCategories => Set<ProductCategory>();
    public DbSet<ProductVariant> Variants => Set<ProductVariant>();
    public DbSet<ProductImage> Images => Set<ProductImage>();
    public DbSet<ColorGroup> ColorGroups => Set<ColorGroup>();
    public DbSet<Color> Colors => Set<Color>();
    public DbSet<ProductColorOption> ColorOptions => Set<ProductColorOption>();
    public DbSet<BundlePart> BundleParts => Set<BundlePart>();
    public DbSet<ProductSlugHistory> SlugHistory => Set<ProductSlugHistory>();
    public DbSet<Redirect> Redirects => Set<Redirect>();
    public DbSet<Setting> Settings => Set<Setting>();
    public DbSet<LegalText> LegalTexts => Set<LegalText>();
    public DbSet<MediaFile> MediaFiles => Set<MediaFile>();
    // Site content
    public DbSet<SitePage> Pages => Set<SitePage>();
    public DbSet<PageVersion> PageVersions => Set<PageVersion>();
    public DbSet<Menu> Menus => Set<Menu>();
    public DbSet<MenuItem> MenuItems => Set<MenuItem>();
    public DbSet<LegalTextDraft> LegalTextDrafts => Set<LegalTextDraft>();
    public DbSet<NotFoundAddress> NotFoundAddresses => Set<NotFoundAddress>();
    public DbSet<EmailQueue> EmailQueue => Set<EmailQueue>();
    // Incoming requests
    public DbSet<Request> Requests => Set<Request>();

    /// <summary>Was there a storefront-affecting change in the last save? Read by CatalogChangeInterceptor.</summary>
    internal bool CatalogChanged { get; set; }

    /// <summary>The storefront-affecting record is in the user's operation; the version rises once the operation is confirmed (CatalogChangeInterceptor).</summary>
    internal bool CatalogConfirmationPending { get; set; }

    protected override void ConfigureConventions(ModelConfigurationBuilder b)
    {
        b.Properties<decimal>().HavePrecision(18, 2);
        b.Properties<string>().HaveMaxLength(DefaultLength);
        b.Properties<DateTime>().HaveConversion<UtcConverter>();
        b.Properties<DateTime?>().HaveConversion<UtcConverterNull>();
        // Enums are stored as readable text in the database (so a developer looking at the table understands them).
        b.Properties<SalesType>().HaveConversion<string>().HaveMaxLength(32);
        b.Properties<ShippingClass>().HaveConversion<string>().HaveMaxLength(32);
        b.Properties<StockStatus>().HaveConversion<string>().HaveMaxLength(32);
        b.Properties<RedirectSource>().HaveConversion<string>().HaveMaxLength(32);
        b.Properties<LegalTextType>().HaveConversion<string>().HaveMaxLength(32);
        b.Properties<PageType>().HaveConversion<string>().HaveMaxLength(32);
        b.Properties<MenuPosition>().HaveConversion<string>().HaveMaxLength(32);
        b.Properties<MenuTargetType>().HaveConversion<string>().HaveMaxLength(32);
        b.Properties<EmailStatus>().HaveConversion<string>().HaveMaxLength(32);
        b.Properties<RequestType>().HaveConversion<string>().HaveMaxLength(32);
        b.Properties<RequestStatus>().HaveConversion<string>().HaveMaxLength(32);
    }

    /// <summary>The migration set by provider lives in the context itself: the console, tests and dotnet ef (without DI) all see the same set.</summary>
    protected override void OnConfiguring(DbContextOptionsBuilder o) => o.ReplaceService<IMigrationsAssembly, ProviderMigrations>();

    protected override void OnModelCreating(ModelBuilder m)
    {
        base.OnModelCreating(m); // Identity tables
        IdentityModel(m);

        m.Entity<Category>(e =>
        {
            e.Property(x => x.Slug).HasMaxLength(SlugLength);
            e.HasIndex(x => x.Slug).IsUnique();
            e.Property(x => x.Login).HasMaxLength(2000);
            e.Property(x => x.Description).HasMaxLength(LongText);
            e.Property(x => x.MetaDescription).HasMaxLength(512);
            e.HasOne(x => x.Parent).WithMany().HasForeignKey(x => x.ParentId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.CoverMedia).WithMany().HasForeignKey(x => x.CoverMediaId).OnDelete(DeleteBehavior.Restrict);
        });

        m.Entity<Product>(e =>
        {
            e.Property(x => x.Slug).HasMaxLength(SlugLength);
            e.HasIndex(x => x.Slug).IsUnique();
            e.Property(x => x.Name).HasMaxLength(200);
            // May be empty, unique when set. The filter is written explicitly for both providers (SQLite accepts square brackets).
            e.Property(x => x.ManufacturerCode).HasMaxLength(CodeLength);
            e.HasIndex(x => x.ManufacturerCode).IsUnique().HasFilter("[ManufacturerCode] IS NOT NULL");
            e.Property(x => x.ShortDescription).HasMaxLength(1000);
            e.Property(x => x.Description).HasMaxLength(LongText);
            e.Property(x => x.ExceptionJustification).HasMaxLength(1000);
            e.Property(x => x.MetaDescription).HasMaxLength(512);
            e.HasIndex(x => x.Active);
        });

        m.Entity<ProductCategory>(e =>
        {
            e.HasKey(x => new { x.ProductId, x.CategoryId });
            e.HasOne(x => x.Product).WithMany(x => x.Categories).HasForeignKey(x => x.ProductId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.Category).WithMany(x => x.Products).HasForeignKey(x => x.CategoryId).OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(x => new { x.CategoryId, x.Order }); // category page: the category's products, in order
        });

        m.Entity<ProductVariant>(e =>
        {
            e.Property(x => x.VatRate).HasPrecision(5, 2);
            e.Property(x => x.StockCode).HasMaxLength(CodeLength);
            e.HasIndex(x => x.StockCode).IsUnique();
            e.HasOne(x => x.Product).WithMany(x => x.Variants).HasForeignKey(x => x.ProductId).OnDelete(DeleteBehavior.Cascade);
        });

        m.Entity<ProductImage>(e =>
        {
            e.Property(x => x.Path).HasMaxLength(PathLength);
            e.Property(x => x.AltText).HasMaxLength(512);
            e.HasOne(x => x.Product).WithMany(x => x.Images).HasForeignKey(x => x.ProductId).OnDelete(DeleteBehavior.Cascade);
            // Media is not deleted (moved to the trash); a used file's record cannot be removed while an image is linked.
            e.HasOne(x => x.Media).WithMany().HasForeignKey(x => x.MediaId).OnDelete(DeleteBehavior.Restrict);
        });

        m.Entity<MediaFile>(e =>
        {
            e.Property(x => x.Hash).HasMaxLength(64);
            e.HasIndex(x => x.Hash).IsUnique();
            e.Property(x => x.OriginalPath).HasMaxLength(PathLength);
            e.Property(x => x.Type).HasMaxLength(32);
            e.Property(x => x.AltText).HasMaxLength(512);
            e.Property(x => x.Uploader).HasMaxLength(256);
            e.HasIndex(x => x.Unused);
            // Focus 0-1: the panel validates, and the database also rejects it (real number; numeric comparison on both providers).
            e.ToTable(t => t.HasCheckConstraint("CK_MediaFile_Focus",
                "[FocusX] >= 0 AND [FocusX] <= 1 AND [FocusY] >= 0 AND [FocusY] <= 1"));
        });

        m.Entity<Color>(e =>
        {
            e.Property(x => x.SwatchCode).HasMaxLength(CodeLength);
            e.Property(x => x.Code).HasMaxLength(16);
            e.Property(x => x.ImagePath).HasMaxLength(PathLength);
            e.HasOne(x => x.ColorGroup).WithMany(x => x.Colors).HasForeignKey(x => x.ColorGroupId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.Media).WithMany().HasForeignKey(x => x.MediaId).OnDelete(DeleteBehavior.Restrict);
        });

        m.Entity<ProductColorOption>(e =>
        {
            e.HasIndex(x => new { x.ProductId, x.ColorId }).IsUnique();
            e.HasOne(x => x.Product).WithMany(x => x.ColorOptions).HasForeignKey(x => x.ProductId).OnDelete(DeleteBehavior.Cascade);
            // SQL Server does not accept multiple delete paths; swatches are deactivated, not deleted.
            e.HasOne(x => x.ColorGroup).WithMany().HasForeignKey(x => x.ColorGroupId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.Color).WithMany().HasForeignKey(x => x.ColorId).OnDelete(DeleteBehavior.Restrict);
        });

        m.Entity<BundlePart>(e =>
        {
            e.HasIndex(x => new { x.BundleProductId, x.PartProductId }).IsUnique();
            e.HasOne(x => x.BundleProduct).WithMany(x => x.Parts).HasForeignKey(x => x.BundleProductId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.PartProduct).WithMany().HasForeignKey(x => x.PartProductId).OnDelete(DeleteBehavior.Restrict);
        });

        m.Entity<ProductSlugHistory>(e =>
        {
            e.Property(x => x.OldSlug).HasMaxLength(SlugLength);
            e.HasIndex(x => x.OldSlug).IsUnique();
            e.HasOne(x => x.Product).WithMany().HasForeignKey(x => x.ProductId).OnDelete(DeleteBehavior.Cascade);
        });

        m.Entity<Redirect>(e =>
        {
            e.Property(x => x.OldPath).HasMaxLength(PathLength);
            e.Property(x => x.OldQuery).HasMaxLength(DefaultLength);
            e.Property(x => x.NewPath).HasMaxLength(PathLength);
            e.HasIndex(x => new { x.OldPath, x.OldQuery }).IsUnique();
            e.HasIndex(x => x.NewPath); // on slug change, rows that target the old product address are looked up
            e.Property(x => x.Not).HasMaxLength(1000);
        });

        m.Entity<Setting>(e =>
        {
            e.HasKey(x => x.Key);
            e.Property(x => x.Key).HasMaxLength(128);
            e.Property(x => x.Value).HasMaxLength(LongText);
        });

        m.Entity<LegalText>(e =>
        {
            e.Property(x => x.Content).HasMaxLength(DocumentText);
            e.Property(x => x.VersionNote).HasMaxLength(1000);
            e.HasIndex(x => new { x.Type, x.Version }).IsUnique();
        });

        ContentModel(m);
        RequestModel(m);

        // Optimistic concurrency: on update, WHERE UpdateDate = the value read. If someone else wrote after the read,
        // the row is not updated and DbUpdateConcurrencyException is thrown (the panel shows it as "X changed it after you opened it").
        foreach (var t in m.Model.GetEntityTypes().Where(t => typeof(ITimeStamped).IsAssignableFrom(t.ClrType)).ToList())
            m.Entity(t.ClrType).Property(nameof(ITimeStamped.UpdateDate)).IsConcurrencyToken();
    }

    /// <summary>History rows added by RecordBefore that are not yet saved (dropped on retry after a failed save).</summary>
    readonly List<object> automaticRows = [];

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        // With asyncValue=false there is no real waiting inside, the task returns completed; GetResult does not block.
        RecordBeforeAsync(asyncValue: false, CancellationToken.None).GetAwaiter().GetResult();
        var result = base.SaveChanges(acceptAllChangesOnSuccess);
        automaticRows.Clear();
        return result;
    }

    public override async Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        await RecordBeforeAsync(asyncValue: true, cancellationToken);
        var result = await base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
        automaticRows.Clear();
        return result;
    }

    /// <summary>
    /// Time stamps + cent rounding + manufacturer code format + slug history. Not written by hand, so it cannot be forgotten.
    /// </summary>
    async Task RecordBeforeAsync(bool asyncValue, CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        ChangeTracker.DetectChanges();
        PendingAutomaticRowsAt();
        OnlyVersionTouchesDrop();
        OnlyAppendAudit();

        var slugJobs = new List<(Product Product, string? OldSlug)>();
        foreach (var e in ChangeTracker.Entries().ToList())
        {
            if (e.State is not (EntityState.Added or EntityState.Modified)) continue;

            if (e.Entity is ITimeStamped z)
            {
                if (e.State == EntityState.Added)
                {
                    z.CreationDate = now;
                    z.UpdateDate = now;
                }
                else
                {
                    z.UpdateDate = now;
                    e.Property(nameof(ITimeStamped.CreationDate)).IsModified = false;
                }
            }

            if (e.Entity is LegalText h && e.State == EntityState.Added)
                h.CreationDate = now;
            ContentStamps(e, now);
            if (e.Entity is User k && e.State == EntityState.Added)
                k.CreationDate = now;

            // The old value is taken BEFORE rounding: rounding would change the current value and hide a detached update.
            // Read for version-stamped types: on a detached update it sets the version token to the database value, and gives the old slug for Product.
            PropertyValues? old = null;
            if (e.State == EntityState.Modified && e.Entity is ITimeStamped)
                old = await OldValuesAsync(e, asyncValue, ct);
            AmountsRound(e);
            if (e.Entity is Product) ManufacturerCodeNormalize(e);

            if (e.Entity is Product u)
            {
                if (e.State == EntityState.Added)
                    slugJobs.Add((u, null));
                else if (old?[nameof(Product.Slug)] is string oldSlug && oldSlug != u.Slug)
                    slugJobs.Add((u, oldSlug));
            }
        }

        if (slugJobs.Count > 0)
            await SlugHistoryWriteAsync(slugJobs, now, asyncValue, ct);

        CatalogChanged = ChangeTracker.Entries().Any(e =>
            e.Entity is ICatalogEntity && e.State is EntityState.Added or EntityState.Modified or EntityState.Deleted);
    }

    /// <summary>
    /// Panel version audit (PanelPageModel.VersionAudit) marks the record's UpdateDate as modified, so that when a child row
    /// changes the product's version advances too. If nothing else changed in the save, nothing is written; an empty
    /// "Save" must not advance the version and needlessly conflict with other open forms.
    /// </summary>
    void OnlyVersionTouchesDrop()
    {
        var changed = ChangeTracker.Entries().Where(e => e.State is EntityState.Added or EntityState.Modified or EntityState.Deleted).ToList();
        if (changed.Count == 0 || !changed.All(e => e.State == EntityState.Modified && e.Entity is ITimeStamped
                && e.Properties.Where(p => p.IsModified).All(p => p.Metadata.Name == nameof(ITimeStamped.UpdateDate)
                                                               && Equals(p.OriginalValue, p.CurrentValue))))
            return;
        foreach (var e in changed) e.State = EntityState.Unchanged;
    }

    /// <summary>
    /// Values from before the save. On a detached update (Update, Attach + Modified) EF does not know the real old value,
    /// it treats the original as the same as the current; for a property marked modified in such a state the row is read from the database.
    /// Null if the row does not exist.
    /// A detached update does not know the version: the original of the concurrency token (UpdateDate) is also set to the database value,
    /// otherwise every detached update would count as a conflict. The version audit works on records that were read and modified.
    /// </summary>
    static async Task<PropertyValues?> OldValuesAsync(EntityEntry e, bool asyncValue, CancellationToken ct)
    {
        var unknown = e.Properties.Any(p => p.IsModified && Equals(p.OriginalValue, p.CurrentValue));
        if (!unknown) return e.OriginalValues;
        var db = asyncValue ? await e.GetDatabaseValuesAsync(ct) : e.GetDatabaseValues();
        if (db is not null && e.Entity is ITimeStamped)
            e.Property(nameof(ITimeStamped.UpdateDate)).OriginalValue = db[nameof(ITimeStamped.UpdateDate)];
        return db;
    }

    /// <summary>
    /// Amounts in 2-decimal columns (decimal(18,2), VAT rate (5,2)) are rounded before saving: SQL Server already rounds,
    /// SQLite stores as is. This way both databases hold the same value.
    /// </summary>
    static void AmountsRound(EntityEntry e)
    {
        foreach (var m in e.Metadata.GetProperties())
        {
            if (m.GetScale() != 2) continue;
            var p = e.Property(m);
            if (p.CurrentValue is decimal d && MoneyMath.Round(d) != d)
                p.CurrentValue = MoneyMath.Round(d);
        }
    }

    /// <summary>
    /// The manufacturer code is stored in a single form ("kiva-01" becomes "KIVA 01", blank becomes null): so that the unique index catches spelling differences,
    /// and mapping and search find it by the same form.
    /// </summary>
    static void ManufacturerCodeNormalize(EntityEntry e)
    {
        var p = e.Property(nameof(Product.ManufacturerCode));
        var code = ManufacturerCodes.Normalize((string?)p.CurrentValue);
        if (!Equals(code, p.CurrentValue)) p.CurrentValue = code;
    }

    /// <summary>
    /// After a failed save the remaining automatic rows are dropped and recalculated with the current values: no row is written
    /// for a slug that was abandoned in between. Manually added history rows are not touched.
    /// </summary>
    void PendingAutomaticRowsAt()
    {
        foreach (var s in automaticRows)
        {
            var g = Entry(s);
            if (g.State == EntityState.Added) g.State = EntityState.Detached;
        }
        automaticRows.Clear();
    }

    /// <summary>
    /// The old slug of a product whose slug changed goes to history, and the target of old site addresses moves to the new address.
    /// If a product's (added or changed) current slug was previously someone's old slug, that row is dead: the current slug always comes first.
    /// Steps apply to all products in order; even if slugs change in a chain in the same save, the result does not depend on product order.
    /// </summary>
    async Task SlugHistoryWriteAsync(List<(Product Product, string? OldSlug)> jobs, DateTime now, bool asyncValue, CancellationToken ct)
    {
        // Related rows are tracked in a single query (so a bulk import does not query per product); afterwards via Local.
        var slugs = jobs.Select(x => x.Product.Slug).Concat(jobs.Select(x => x.OldSlug).OfType<string>()).Distinct().ToList();
        foreach (var part in slugs.Chunk(500))
        {
            var query = SlugHistory.Where(x => part.Contains(x.OldSlug));
            if (asyncValue) await query.LoadAsync(ct);
            else query.Load();
        }

        var local = SlugHistory.Local;
        var changed = jobs.Where(x => x.OldSlug is not null).Select(x => (x.Product, OldSlug: x.OldSlug!)).ToList();
        foreach (var (u, oldSlug) in changed)
        {
            var existing = local.FirstOrDefault(x => x.OldSlug == oldSlug);
            if (existing is null)
            {
                var g = new ProductSlugHistory { Product = u, OldSlug = oldSlug, Date = now };
                SlugHistory.Add(g);
                automaticRows.Add(g);
            }
            else
            {
                existing.Product = u;
                existing.Date = now;
            }
        }

        foreach (var (u, _) in jobs)
            foreach (var dead in local.Where(x => x.OldSlug == u.Slug).ToList())
                SlugHistory.Remove(dead);

        if (changed.Count > 0)
            await RedirectsMoveAsync(changed, now, asyncValue, ct);
    }

    /// <summary>
    /// Records outgoing from an old site address to "/product/{old}" redirect directly to the new address (query string preserved);
    /// otherwise a visitor would go in two steps (old address, old product address, new product address).
    /// The redirect cache change is seen via RedirectChangeInterceptor.
    /// </summary>
    async Task RedirectsMoveAsync(List<(Product Product, string OldSlug)> changed, DateTime now, bool asyncValue, CancellationToken ct)
    {
        var tomove = new List<(Redirect Row, string NewPath)>();
        foreach (var (u, oldSlug) in changed)
        {
            var oldPath = "/product/" + oldSlug;
            var oldQueried = oldPath + "?";
            var query = Redirects.Where(x => x.NewPath == oldPath || x.NewPath.StartsWith(oldQueried));
            if (asyncValue) await query.LoadAsync(ct);
            else query.Load();

            foreach (var y in Redirects.Local.Where(x => x.NewPath == oldPath || x.NewPath.StartsWith(oldQueried, StringComparison.Ordinal)))
                tomove.Add((y, "/product/" + u.Slug + y.NewPath[oldPath.Length..]));
        }

        // Everything is written after it is found: a moved row is not caught again by another slug change in the same save.
        foreach (var (y, newPath) in tomove)
        {
            y.NewPath = newPath;
            y.UpdateDate = now;
        }
    }

    /// <summary>On read marks Kind=Utc; on write converts local time to UTC.</summary>
    internal sealed class UtcConverter() : ValueConverter<DateTime, DateTime>(
        d => d.Kind == DateTimeKind.Local ? d.ToUniversalTime() : d,
        d => DateTime.SpecifyKind(d, DateTimeKind.Utc));

    internal sealed class UtcConverterNull() : ValueConverter<DateTime?, DateTime?>(
        d => d.HasValue && d.Value.Kind == DateTimeKind.Local ? d.Value.ToUniversalTime() : d,
        d => d.HasValue ? DateTime.SpecifyKind(d.Value, DateTimeKind.Utc) : d);
}
