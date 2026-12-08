using System.Net;
using System.Text.Json.Nodes;
using CommerceBackend.Tests.Infrastructure;
using CommerceBackend.Web;
using CommerceBackend.Web.Infrastructure.Content;
using CommerceBackend.Web.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using PageEntity = CommerceBackend.Web.Data.SitePage; // CommerceBackend.Tests.SitePage (the HTML helper of the SEO tests) would shadow the name

namespace CommerceBackend.Tests;

/// <summary>Shared composition of the site content tests: an in-memory database, seeded content, the readers and a manually advanced clock.</summary>
sealed class ContentComposition : IDisposable
{
    public TestDb Db { get; } = new();
    public ManualClock Clock { get; } = new();
    public ConfiguredFactory Factory { get; }
    public SettingReader Setting { get; }
    public Catalog Catalog { get; }
    public StorefrontContent Content { get; }

    public ContentComposition(bool seed = true)
    {
        Factory = new ConfiguredFactory(Db);
        if (seed)
        {
            using var db = Db.New();
            ContentSeed.UploadAsync(db).GetAwaiter().GetResult();
        }
        Setting = new SettingReader(Factory, Db.SettingVersion, Clock, NullLogger<SettingReader>.Instance);
        Catalog = new Catalog(Factory, Db.Version, Clock, NullLogger<Catalog>.Instance);
        Content = new StorefrontContent(Factory, Db.ContentVersion, Db.Version, Setting, Catalog, Clock, NullLogger<StorefrontContent>.Instance);
    }

    public int CategoryId(string slug)
    {
        using var db = Db.New();
        return db.Categories.Single(x => x.Slug == slug).Id;
    }

    public void Dispose() => Db.Dispose();
}

/// <summary>Content schema: a single migration (for both providers), tables, uniqueness, append-only tables, who/when stamps.</summary>
public class SiteContentSchemaTests
{
    static DbContextOptions<CommerceDb> Sqlite() => new DbContextOptionsBuilder<CommerceDb>().UseSqlite("Data Source=:memory:").Options;

    static DbContextOptions<CommerceDb> SqlServer() =>
        new DbContextOptionsBuilder<CommerceDb>().UseSqlServer("Server=.;Database=Commerce;Trusted_Connection=True;TrustServerCertificate=True").Options;

    [Fact]
    public void Both_providers_have_a_single_migration_that_matches_the_model()
    {
        foreach (var option in new[] { Sqlite(), SqlServer() })
        {
            using var db = new CommerceDb(option);
            var migrations = db.Database.GetMigrations().ToList();
            Assert.Single(migrations);
            Assert.EndsWith("_InitialCreate", migrations[0]);
            Assert.False(db.Database.HasPendingModelChanges(), "The model changed but there is no migration (generate a new migration for both providers).");
        }
    }

    [Fact]
    public void All_content_tables_exist_and_are_readable_after_migration()
    {
        using var t = new TestDb();
        using var db = t.New();
        Assert.Equal(0, db.Pages.Count());
        Assert.Equal(0, db.PageVersions.Count());
        Assert.Equal(0, db.Menus.Count());
        Assert.Equal(0, db.MenuItems.Count());
        Assert.Equal(0, db.LegalTextDrafts.Count());
        Assert.Equal(0, db.NotFoundAddresses.Count());
        Assert.Equal(0, db.EmailQueue.Count());
        var tables = db.Model.GetEntityTypes().Select(e => e.GetTableName()).ToHashSet();
        foreach (var name in new[] { "Pages", "PageVersions", "Menus", "MenuItems", "LegalTextDrafts", "NotFoundAddresses", "EmailQueue", "Settings" })
            Assert.Contains(name, tables);
    }

    [Fact]
    public void Uniqueness_of_page_key_slug_menu_position_draft_type_and_404_path()
    {
        using var t = new TestDb();
        using (var db = t.New())
        {
            db.Pages.Add(new PageEntity { Key = "about", Type = PageType.Fixed, Title = "About" });
            db.Pages.Add(new PageEntity { Key = "campaign", Type = PageType.Free, Title = "Campaign", Slug = "campaign" });
            db.Pages.Add(new PageEntity { Key = "shared-a", Type = PageType.Shared, Title = "Shared A" });  // empty slug: several empty slugs are allowed
            db.Pages.Add(new PageEntity { Key = "shared-b", Type = PageType.Shared, Title = "Shared B" });
            db.Menus.Add(new Menu { Position = MenuPosition.Parent });
            db.LegalTextDrafts.Add(new LegalTextDraft { Type = LegalTextType.DataProtection, Title = "DATAPROTECTION", Content = "x" });
            db.NotFoundAddresses.Add(new NotFoundAddress { Path = "/old", Number = 1, FirstSeen = DateTime.UtcNow, LastSeen = DateTime.UtcNow });
            db.SaveChanges();
        }
        void Conflicts(Action<CommerceDb> add)
        {
            using var db = t.New();
            add(db);
            Assert.Throws<DbUpdateException>(() => db.SaveChanges());
        }
        Conflicts(db => db.Pages.Add(new PageEntity { Key = "about", Type = PageType.Fixed, Title = "Second" }));
        Conflicts(db => db.Pages.Add(new PageEntity { Key = "other", Type = PageType.Free, Title = "Same slug", Slug = "campaign" }));
        Conflicts(db => db.Menus.Add(new Menu { Position = MenuPosition.Parent }));
        Conflicts(db => db.LegalTextDrafts.Add(new LegalTextDraft { Type = LegalTextType.DataProtection, Title = "Second", Content = "y" }));
        Conflicts(db => db.NotFoundAddresses.Add(new NotFoundAddress { Path = "/old", Number = 1, FirstSeen = DateTime.UtcNow, LastSeen = DateTime.UtcNow }));
    }

    [Fact]
    public void Page_versions_and_legal_texts_are_append_only_and_updates_and_deletes_are_rejected_in_the_data_layer()
    {
        using var t = new TestDb();
        int versionId;
        using (var db = t.New())
        {
            var s = new PageEntity { Key = "about", Type = PageType.Fixed, Title = "About" };
            db.Pages.Add(s);
            db.SaveChanges();
            var v = new PageVersion { PageId = s.Id, SectionsJson = "[]", SchemaVersion = 1 };
            db.PageVersions.Add(v);
            db.LegalTexts.Add(new LegalText { Type = LegalTextType.DataProtection, Version = 1, Title = "DATAPROTECTION", Content = "text", EffectiveDate = DateTime.UtcNow });
            db.SaveChanges();
            versionId = v.Id;
        }
        using (var db = t.New())
        {
            db.PageVersions.Single(x => x.Id == versionId).SectionsJson = "[1]";
            Assert.Throws<InvalidOperationException>(() => db.SaveChanges());
        }
        using (var db = t.New())
        {
            db.PageVersions.Remove(db.PageVersions.Single(x => x.Id == versionId));
            Assert.Throws<InvalidOperationException>(() => db.SaveChanges());
        }
        using (var db = t.New())
        {
            db.LegalTexts.Single().Content = "changed";
            Assert.Throws<InvalidOperationException>(() => db.SaveChanges());
        }
        using (var db = t.New())
        {
            db.LegalTexts.Remove(db.LegalTexts.Single());
            Assert.Throws<InvalidOperationException>(() => db.SaveChanges());
        }
        using var check = t.New();
        Assert.Equal("[]", check.PageVersions.Single().SectionsJson);
        Assert.Equal("text", check.LegalTexts.Single().Content);

        // Adding a new version is allowed (a correction is a new version).
        check.LegalTexts.Add(new LegalText { Type = LegalTextType.DataProtection, Version = 2, Title = "DATAPROTECTION", Content = "new", EffectiveDate = DateTime.UtcNow });
        check.SaveChanges();
        Assert.Equal(2, check.LegalTexts.Count());
    }

    [Fact]
    public void Page_version_performer_and_time_are_filled_from_the_environment_on_save_and_manual_values_are_overwritten()
    {
        using var t = new TestDb();
        using (OperationPerformer.System("test"))
        using (var db = t.New())
        {
            var s = new PageEntity { Key = "about", Type = PageType.Fixed, Title = "About" };
            db.Pages.Add(s);
            db.SaveChanges();
            db.PageVersions.Add(new PageVersion { PageId = s.Id, SectionsJson = "[]", Performer = "someone", Date = new DateTime(2001, 1, 1) });
            db.LegalTextDrafts.Add(new LegalTextDraft { Type = LegalTextType.DataProtection, Title = "k", Content = "i", Performer = "someone" });
            db.SaveChanges();
        }
        using var read = t.New();
        var version = read.PageVersions.Single();
        Assert.Equal("system:test", version.Performer);
        Assert.True((DateTime.UtcNow - version.Date).Duration() < TimeSpan.FromMinutes(1));
        Assert.Equal("system:test", read.LegalTextDrafts.Single().Performer);
    }

    [Fact]
    public void Page_publish_and_draft_pointers_link_to_versions_and_a_page_with_versions_cannot_be_deleted()
    {
        using var t = new TestDb();
        using var db = t.New();
        var s = new PageEntity { Key = "home", Type = PageType.Home, Title = "Home" };
        db.Pages.Add(s);
        db.SaveChanges();
        var v1 = new PageVersion { PageId = s.Id, SectionsJson = "[]" };
        var v2 = new PageVersion { PageId = s.Id, SectionsJson = "[]", Not = "draft" };
        db.PageVersions.AddRange(v1, v2);
        db.SaveChanges();
        s.PublishedVersionId = v1.Id;
        s.DraftVersionId = v2.Id;
        db.SaveChanges();
        Assert.Equal(v1.Id, t.New().Pages.Single().PublishedVersionId);

        using var deleting = t.New();
        deleting.Pages.Remove(deleting.Pages.Single());
        Assert.ThrowsAny<Exception>(() => deleting.SaveChanges()); // a page cannot be deleted while it has versions
    }

    [Fact]
    public void Email_queue_row_starts_as_pending()
    {
        using var t = new TestDb();
        using (var db = t.New())
        {
            OutgoingEmail.Enqueue(db, " a@b.com ", " Subject ", "Body", "test", "Setting:Iban");
            db.SaveChanges();
        }
        using var read = t.New();
        var e = read.EmailQueue.Single();
        Assert.Equal("a@b.com", e.Recipient);
        Assert.Equal("Subject", e.Subject);
        Assert.Equal(EmailStatus.Pending, e.Status);
        Assert.Equal(0, e.Attempt);
        Assert.Null(e.SendingTime);
    }
}

/// <summary>Setting and content version counters: a save invalidates the storefront cache; the counter does not move if the operation is rolled back.</summary>
public class StorefrontVersionCountersTests
{
    [Fact]
    public void A_setting_write_raises_only_the_setting_counter_and_a_content_write_only_the_content_counter()
    {
        using var t = new TestDb();
        using (var db = t.New())
        {
            db.Settings.Add(new Setting { Key = "Phone", Value = "+90 212 555 01 00" });
            db.SaveChanges();
        }
        Assert.Equal((1, 0), (t.SettingVersion.Value, t.ContentVersion.Value));
        using (var db = t.New())
        {
            db.Pages.Add(new PageEntity { Key = "x", Type = PageType.Fixed, Title = "X" });
            db.SaveChanges();
        }
        Assert.Equal((1, 1), (t.SettingVersion.Value, t.ContentVersion.Value));
        using (var db = t.New())
        {
            db.Menus.Add(new Menu { Position = MenuPosition.Parent });
            db.SaveChanges();
        }
        Assert.Equal((1, 2), (t.SettingVersion.Value, t.ContentVersion.Value));
        using (var db = t.New())
        {
            db.LegalTexts.Add(new LegalText { Type = LegalTextType.Cookie, Version = 1, Title = "Cookie", Content = "m", EffectiveDate = DateTime.UtcNow });
            db.SaveChanges();
        }
        Assert.Equal((1, 3), (t.SettingVersion.Value, t.ContentVersion.Value));
        using (var db = t.New())
        {
            db.Products.Add(new Product { Slug = "u", Name = "U" });   // unrelated write: neither setting nor content
            db.SaveChanges();
        }
        Assert.Equal((1, 3), (t.SettingVersion.Value, t.ContentVersion.Value));
    }

    [Fact]
    public void A_write_inside_a_user_operation_does_not_move_the_counter_before_commit_or_ever_if_rolled_back()
    {
        using var t = new TestDb();
        using (var db = t.New())
        using (var operation = db.Database.BeginTransaction())
        {
            db.Settings.Add(new Setting { Key = "Phone", Value = "1" });
            db.SaveChanges();
            Assert.Equal(0, t.SettingVersion.Value);          // the operation is still running: the storefront must not cache old data under the new version
            operation.Rollback();
        }
        Assert.Equal(0, t.SettingVersion.Value);
        using (var db = t.New())
        using (var operation = db.Database.BeginTransaction())
        {
            db.Settings.Add(new Setting { Key = "Phone", Value = "2" });
            db.SaveChanges();
            operation.Commit();
        }
        Assert.Equal(1, t.SettingVersion.Value);
    }

    [Fact]
    public void A_failed_save_does_not_move_the_counter()
    {
        using var t = new TestDb();
        using (var db = t.New())
        {
            db.Pages.Add(new PageEntity { Key = "x", Type = PageType.Fixed, Title = "X" });
            db.SaveChanges();
        }
        var before = t.ContentVersion.Value;
        using (var db = t.New())
        {
            db.Pages.Add(new PageEntity { Key = "x", Type = PageType.Fixed, Title = "Same key" });
            Assert.Throws<DbUpdateException>(() => db.SaveChanges());
        }
        Assert.Equal(before, t.ContentVersion.Value);
    }
}

/// <summary>The initial storefront content is written to the database on first setup; there is no built-in default content in code.</summary>
public class ContentSeedTests
{
    /// <summary>The seed file itself: the expectations below are derived from it, so a content change in the file does not break the structure checks.</summary>
    static JsonObject SeedFile() => JsonNode.Parse(ContentSeed.Text())!.AsObject();

    static string SeedSetting(string key) => SeedFile()["settings"]![key]!.GetValue<string>();

    [Fact]
    public async Task Initial_storefront_content_is_written_to_an_empty_database()
    {
        using var t = new TestDb();
        using var db = t.New();
        var result = await ContentSeed.UploadAsync(db);
        var seed = SeedFile();
        Assert.False(result.Empty);
        Assert.Equal((seed["pages"]!.AsArray().Count, seed["menus"]!.AsArray().Count), (result.SitePage, result.Menu));
        Assert.True(result.Setting > 0);

        var read = t.New();
        var main = read.Pages.Include(s => s.PublishedVersion).Single(s => s.Key == "home");
        Assert.Equal(PageType.Home, main.Type);
        Assert.NotNull(main.PublishedVersionId);
        Assert.Null(main.DraftVersionId);
        Assert.Equal("First setup", main.PublishedVersion!.Not);
        Assert.Equal(SectionSchema.FormatVersion, main.PublishedVersion.SchemaVersion);
        var sections = SectionSchema.Parse(main.PublishedVersion.SectionsJson);
        var seedHome = seed["pages"]!.AsArray().Select(x => x!.AsObject()).Single(x => x["key"]!.GetValue<string>() == "home");
        // The second product block of the seed needs categories that do not exist in an empty database, so it is not written.
        Assert.Equal(["cover_slide", "category_banner", "product_storefront", "shared"], sections.Select(b => b!["type"]!.GetValue<string>()));
        var slides = sections[0]!["fields"]!["slides"]!.AsArray();
        Assert.Equal(seedHome["sections"]![0]!["fields"]!["slides"]!.AsArray().Count, slides.Count);
        Assert.All(slides, s => Assert.NotNull(s!["placement"]));

        var sharedSeed = seed["pages"]!.AsArray().Select(x => x!.AsObject()).Single(x => x["key"]!.GetValue<string>() == "reference-banner");
        var shared = read.Pages.Include(s => s.PublishedVersion).Single(s => s.Key == "reference-banner");
        Assert.Equal(PageType.Shared, shared.Type);
        var band = SectionSchema.Parse(shared.PublishedVersion!.SectionsJson)[0]!["fields"]!;
        var seedBand = sharedSeed["sections"]![0]!["fields"]!;
        Assert.Equal(seedBand["signals"]!.AsArray().Count, band["signals"]!.AsArray().Count);
        Assert.Equal(seedBand["logos"]!.AsArray().Select(l => l!["name"]!.GetValue<string>()), band["logos"]!.AsArray().Select(l => l!["name"]!.GetValue<string>()));

        Assert.Equal(SeedSetting("WhatsApp"), read.Settings.Single(a => a.Key == "WhatsApp").Value);
        Assert.Equal(SeedSetting("SiteName"), read.Settings.Single(a => a.Key == "SiteName").Value);
        Assert.Equal(seed["menus"]!.AsArray().Count, read.Menus.Count());
    }

    [Fact]
    public async Task Unknown_contact_details_are_not_invented_and_start_empty()
    {
        using var t = new TestDb();
        using var db = t.New();
        await ContentSeed.UploadAsync(db);
        var keys = db.Settings.Select(a => a.Key).ToHashSet();
        foreach (var none in new[] { "Phone", "Email", "Address", "CompanyLegalName", "Iban", "Instagram", "SystemWarningEmail" })
            Assert.DoesNotContain(none, keys);
    }

    [Fact]
    public async Task A_second_run_writes_nothing_and_values_changed_or_emptied_in_the_panel_are_not_overwritten()
    {
        using var t = new TestDb();
        using (var db = t.New()) await ContentSeed.UploadAsync(db);
        using (var db = t.New())
        {
            db.Settings.Single(a => a.Key == "WhatsApp").Value = "+90 212 555 01 00";
            db.Settings.Single(a => a.Key == "FooterVatNote").Value = "";    // emptied on purpose in the panel
            db.SaveChanges();
        }
        using (var db = t.New())
        {
            var result = await ContentSeed.UploadAsync(db);
            Assert.True(result.Empty);
        }
        using var read = t.New();
        Assert.Equal("+90 212 555 01 00", read.Settings.Single(a => a.Key == "WhatsApp").Value);
        Assert.Equal("", read.Settings.Single(a => a.Key == "FooterVatNote").Value);
        Assert.Equal(SeedFile()["pages"]!.AsArray().Count, read.Pages.Count());
    }

    [Fact]
    public async Task A_missing_seed_item_is_added_later_and_an_existing_page_is_not_rewritten()
    {
        using var t = new TestDb();
        using (var db = t.New()) await ContentSeed.UploadAsync(db);
        using (var db = t.New())
        {
            db.Settings.Remove(db.Settings.Single(a => a.Key == "SiteName"));   // missing, as if added in a newer version
            db.SaveChanges();
        }
        using (var db = t.New())
        {
            var result = await ContentSeed.UploadAsync(db);
            Assert.Equal((1, 0, 0), (result.Setting, result.SitePage, result.Menu));
        }
        using var read = t.New();
        Assert.Equal(SeedSetting("SiteName"), read.Settings.Single(a => a.Key == "SiteName").Value);
        Assert.Equal(1, read.PageVersions.Count(s => s.SitePage.Key == "home"));
    }

    [Fact]
    public void The_seed_file_passes_the_schema_and_every_setting_is_in_the_schema()
    {
        Assert.Empty(ContentSeed.Audit());
        var json = JsonNode.Parse(ContentSeed.Text())!;
        foreach (var (key, _) in json["settings"]!.AsObject())
            Assert.NotNull(SettingSchema.Find(key));
    }

    [Fact]
    public async Task A_database_without_the_seed_shows_no_storefront_content_and_there_is_no_runtime_default()
    {
        using var k = new TempSite();
        var client = k.Factory.Client();

        // /health "content" makes this visible (when `CommerceBackend.Seed content-seed` was forgotten in production).
        var health = await client.GetAsync("/health");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, health.StatusCode);
    }

    /// <summary>A site on a file database with the schema set up and only the development products (NO content seed).</summary>
    sealed class TempSite : IDisposable
    {
        readonly TemporaryFolder folder = new();
        public CommerceFactory Factory { get; }

        public TempSite()
        {
            var path = folder.Alt("commerce.db");
            using (var db = new CommerceDb(new DbContextOptionsBuilder<CommerceDb>().UseSqlite($"Data Source={path};Pooling=False").Options))
            {
                db.Database.Migrate();
                DevelopmentSeed.UploadAsync(db, WebRoot(), default, 10).GetAwaiter().GetResult();
            }
            Factory = TestDatabase.Site($"Data Source={path};Pooling=False");
        }

        static string WebRoot() => Path.Combine(RepoRoot.Root(), "src", "CommerceBackend.Web");

        public void Dispose()
        {
            Factory.Dispose();
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            folder.Dispose();
        }
    }
}
