using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;

namespace CommerceBackend.Web.Data;

// Site content schema: pages and versions, menus, legal text drafts, not-found addresses, e-mail queue.
// Two data layer rules live here:
//   - Append-only tables: LegalText and PageVersion rows are never updated or deleted. The panel already does not do this;
//     the rule also stands in the data layer against wrongly written code (the save is rejected with an exception and nothing is written).
//   - Who/when fields are not written by hand: PageVersion.Performer and Date, LegalText.Performer, LegalTextDraft.Performer
//     are filled on save from the ambient OperationPerformer.
public sealed partial class CommerceDb
{
    /// <summary>Upper limit of short texts such as a menu item label or a page title.</summary>
    public const int ShortText = 200;

    static void ContentModel(ModelBuilder m)
    {
        m.Entity<SitePage>(e =>
        {
            e.Property(x => x.Key).HasMaxLength(64);
            e.HasIndex(x => x.Key).IsUnique();
            e.Property(x => x.Slug).HasMaxLength(SlugLength);
            e.HasIndex(x => x.Slug).IsUnique().HasFilter("[Slug] IS NOT NULL");
            e.Property(x => x.Title).HasMaxLength(ShortText);
            e.Property(x => x.MetaDescription).HasMaxLength(512);
            e.Property(x => x.ShareImage).HasMaxLength(PathLength);
            e.Property(x => x.Summary).HasMaxLength(512);
            e.Property(x => x.CoverImage).HasMaxLength(PathLength);
            e.Property(x => x.Author).HasMaxLength(ShortText);
            e.HasIndex(x => new { x.Type, x.PublicationDate }); // blog list: date order
            // Pointers: a constraint is enough because version rows are not deleted; SQL Server also does not accept multiple delete paths.
            e.HasOne(x => x.PublishedVersion).WithMany().HasForeignKey(x => x.PublishedVersionId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.DraftVersion).WithMany().HasForeignKey(x => x.DraftVersionId).OnDelete(DeleteBehavior.Restrict);
        });

        m.Entity<PageVersion>(e =>
        {
            e.ToTable("PageVersions");
            e.Property(x => x.SectionsJson).HasMaxLength(DocumentText);
            e.Property(x => x.Not).HasMaxLength(500);
            e.Property(x => x.Performer).HasMaxLength(256);
            e.HasOne(x => x.SitePage).WithMany(x => x.Versions).HasForeignKey(x => x.PageId).OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(x => new { x.PageId, x.Date }); // version history
        });

        m.Entity<Menu>(e =>
        {
            e.ToTable("Menus");
            e.HasIndex(x => x.Position).IsUnique();
            e.Property(x => x.Title).HasMaxLength(ShortText);
        });

        m.Entity<MenuItem>(e =>
        {
            e.ToTable("MenuItems");
            e.Property(x => x.Label).HasMaxLength(ShortText);
            e.Property(x => x.Url).HasMaxLength(PathLength);
            e.HasOne(x => x.Menu).WithMany(x => x.Items).HasForeignKey(x => x.MenuId).OnDelete(DeleteBehavior.Cascade);
            // Child items are moved or deleted before the parent item is deleted (panel); SQL Server does not accept a self-referencing cascading delete.
            e.HasOne(x => x.Parent).WithMany().HasForeignKey(x => x.ParentId).OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(x => new { x.MenuId, x.ParentId, x.Order });
        });

        m.Entity<LegalTextDraft>(e =>
        {
            e.ToTable("LegalTextDrafts");
            e.HasIndex(x => x.Type).IsUnique();
            e.Property(x => x.Title).HasMaxLength(ShortText);
            e.Property(x => x.Content).HasMaxLength(DocumentText);
            e.Property(x => x.VersionNote).HasMaxLength(1000);
            e.Property(x => x.Performer).HasMaxLength(256);
        });

        m.Entity<NotFoundAddress>(e =>
        {
            e.ToTable("NotFoundAddresses");
            e.Property(x => x.Path).HasMaxLength(PathLength);
            e.HasIndex(x => x.Path).IsUnique();
            e.Property(x => x.LastSource).HasMaxLength(PathLength);
            e.HasIndex(x => new { x.Ignore, x.LastSeen }); // list of the last 30 days
        });

        m.Entity<EmailQueue>(e =>
        {
            e.ToTable("EmailQueue");
            e.Property(x => x.Recipient).HasMaxLength(256);
            e.Property(x => x.Subject).HasMaxLength(500);
            e.Property(x => x.Body).HasMaxLength(LongText);
            e.Property(x => x.Type).HasMaxLength(64);
            e.Property(x => x.RelatedEntity).HasMaxLength(128);
            e.Property(x => x.ReplyAddress).HasMaxLength(256);
            e.Property(x => x.LastError).HasMaxLength(2000);
            e.HasIndex(x => new { x.Status, x.NextAttempt }); // sender: waiting rows
            e.HasIndex(x => x.Time);
            e.HasIndex(x => x.RelatedEntity); // e-mail status in the request detail, cleanup of rows when a request is deleted
        });
    }

    /// <summary>
    /// Append-only tables: LegalText (published versions; a correction is a new version), PageVersion (version history;
    /// publishing and rollback use the pointer in SitePage), ContractConfirmation and ContactPermissionRecord (proof of the customer's acceptance and consent;
    /// a change is written as a new row). If there is an update or delete, the save is rejected without writing anything.
    /// </summary>
    void OnlyAppendAudit()
    {
        foreach (var e in ChangeTracker.Entries())
        {
            if (e.State is not (EntityState.Modified or EntityState.Deleted)) continue;
            switch (e.Entity)
            {
                case LegalText:
                    throw new InvalidOperationException(
                        "A published legal text cannot be changed or deleted; make a correction as a new version.");
                case PageVersion:
                    throw new InvalidOperationException(
                        "A SitePage version cannot be changed or deleted; a change is added as a new version and publishing moves the pointer.");
            }
        }
    }

    /// <summary>Who/when fields (on insert; on every save for drafts).</summary>
    static void ContentStamps(EntityEntry e, DateTime now)
    {
        // Written through the Feature API: the change is marked immediately.
        var performer = OperationPerformer.Valid.Name;
        switch (e.Entity)
        {
            case PageVersion when e.State == EntityState.Added:
                e.Property(nameof(PageVersion.Date)).CurrentValue = now;
                e.Property(nameof(PageVersion.Performer)).CurrentValue = performer;
                break;
            case LegalText when e.State == EntityState.Added:
                e.Property(nameof(LegalText.Performer)).CurrentValue = performer;
                break;
            case LegalTextDraft when e.State is EntityState.Added or EntityState.Modified:
                if (!Equals(e.Property(nameof(LegalTextDraft.Performer)).CurrentValue, performer))
                    e.Property(nameof(LegalTextDraft.Performer)).CurrentValue = performer;
                break;
        }
    }
}
