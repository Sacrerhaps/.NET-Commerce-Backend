using System.Globalization;
using CommerceBackend.Tests.Infrastructure;
using CommerceBackend.Web.Shared;
using CommerceBackend.Web.Data;
using Microsoft.EntityFrameworkCore;

namespace CommerceBackend.Tests;

/// <summary>Single format of the manufacturer code (Shared.ManufacturerCodes). External price list tools must use the same rule.</summary>
public class ManufacturerCodeRuleTests
{
    [Theory]
    // Turkish-locale input: dotted/dotless I, S-cedilla, U/O-umlaut
    [InlineData("KIVA 01", "KIVA 01")]
    [InlineData("kiva-01", "KIVA 01")]
    [InlineData("KİVA  01", "KIVA 01")]
    [InlineData("  kıva – 01 ", "KIVA 01")]
    [InlineData("Kiva\t01", "KIVA 01")]
    [InlineData("-KIVA 01-", "KIVA 01")]
    [InlineData("ŞK-10", "SK 10")]
    [InlineData("Üçlü-Öz", "UCLU OZ")]
    [InlineData("Scaffold 1", "SCAFFOLD 1")]
    [InlineData("Café 9", "CAFE 9")]
    [InlineData("NW 01/A", "NW 01/A")]
    [InlineData("NW.01", "NW.01")]
    public void Separators_case_and_accents_fold_to_one_form(string code, string expected) =>
        Assert.Equal(expected, ManufacturerCodes.Normalize(code));

    [Theory]
    [InlineData("RTX10", "RTX 10")]
    [InlineData("rtx10", "RTX 10")]
    [InlineData("rtx10a", "RTX 10A")]
    [InlineData("SLDP100A", "SLDP 100A")]
    [InlineData("KİVA01", "KIVA 01")]
    [InlineData("RTX 10", "RTX 10")]
    [InlineData("RTX10AB", "RTX10AB")]
    [InlineData("10RTM", "10RTM")]
    public void Joined_series_code_is_split(string code, string expected) =>
        Assert.Equal(expected, ManufacturerCodes.Normalize(code));

    [Theory]
    [InlineData("A-3​", "A 3")]
    [InlineData("﻿NW-01", "NW 01")]
    [InlineData("NW­01", "NW 01")]
    [InlineData("‪NW 01‬", "NW 01")]
    [InlineData("ＮＷ-０１", "NW 01")]
    [InlineData("NW 01", "NW 01")]
    public void Invisible_and_full_width_characters_are_folded(string code, string expected) =>
        Assert.Equal(expected, ManufacturerCodes.Normalize(code));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(" - - ")]
    [InlineData("​")]
    [InlineData("­-﻿")]
    public void Empty_code_becomes_null(string? code) => Assert.Null(ManufacturerCodes.Normalize(code));

    [Fact]
    public void Culture_independent()
    {
        var previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("tr-TR");
            Assert.Equal("KIVA 1I", ManufacturerCodes.Normalize("kiva-1i"));
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-US");
            Assert.Equal("KIVA 1I", ManufacturerCodes.Normalize("kiva-1i"));
        }
        finally { CultureInfo.CurrentCulture = previous; }
    }

    /// <summary>The rule is re-applied on every save: if applying it twice differed, the code would change on every save.</summary>
    [Fact]
    public void Applying_twice_gives_the_same_result_for_every_character()
    {
        var unstable = new List<string>();
        for (var c = 0; c <= 0xFFFF; c++)
        {
            foreach (var code in new[] { "A" + (char)c + "1", "RTX1" + (char)c, (char)c + "10" })
            {
                var one = ManufacturerCodes.Normalize(code);
                if (one is not null && ManufacturerCodes.Normalize(one) != one) unstable.Add($"U+{c:X4} ({code})");
            }
        }
        Assert.Empty(unstable);
    }

    /// <summary>Card titles drop the trailing code from the name, but only when it is the product's own code (compared in normalized form).</summary>
    [Theory]
    [InlineData("Fjord Manager Chair FJORD 01", "FJORD 01", "Fjord Manager Chair")]
    [InlineData("Fjord Manager Chair Fjord 01", "FJORD 01", "Fjord Manager Chair")]
    [InlineData("Fjord Manager Chair FJORD-01 ", "FJORD 01", "Fjord Manager Chair")]
    [InlineData("Sedna Üçlü Sofa - SEDNA 03", "SEDNA 03", "Sedna Üçlü Sofa")]
    [InlineData("Lin Wingchair LİN 01", "LIN 01", "Lin Wingchair")]
    [InlineData("Rotam Chair RTX10", "RTX 10", "Rotam Chair")]
    [InlineData("FJORD 01 Manager Chair", "FJORD 01", "FJORD 01 Manager Chair")]       // code is not at the end: left alone
    [InlineData("Arch Guest Chair ARCH 303", "ARCH 03", "Arch Guest Chair ARCH 303")] // a different code at the end
    [InlineData("Fjord Chair 01", "FJORD 01", "Fjord Chair 01")]                           // only the number of the code
    [InlineData("FJORD 01", "FJORD 01", "FJORD 01")]                                         // the name is only the code
    [InlineData("Fjord Chair", null, "Fjord Chair")]
    [InlineData("Fjord Chair", "", "Fjord Chair")]
    public void Trailing_code_is_removed_only_when_it_is_the_products_own(string name, string? code, string expected) =>
        Assert.Equal(expected, ManufacturerCodes.NameTrailingCodeAt(name, code));
}

/// <summary>Product.ManufacturerCode: may be empty; if set it is unique and folded to the single format on save.</summary>
public class ManufacturerCodeDataTests
{
    static int Add(TestDb t, string slug, string? code)
    {
        using var db = t.New();
        var u = new Product { Slug = slug, Name = slug, ManufacturerCode = code };
        db.Products.Add(u);
        db.SaveChanges();
        return u.Id;
    }

    [Fact]
    public void Save_folds_to_one_form_and_blank_code_becomes_null()
    {
        using var t = new TestDb();
        var a = Add(t, "kiva", " kiva-01 ");
        var b = Add(t, "blank", "   ");
        var c = Add(t, "none", null);

        using var db = t.New();
        Assert.Equal("KIVA 01", db.Products.Single(x => x.Id == a).ManufacturerCode);
        Assert.Null(db.Products.Single(x => x.Id == b).ManufacturerCode);
        Assert.Null(db.Products.Single(x => x.Id == c).ManufacturerCode);
    }

    [Fact]
    public void Many_products_may_have_no_code_but_a_set_code_cannot_repeat_even_with_different_spelling()
    {
        using var t = new TestDb();
        Add(t, "none-1", null);
        Add(t, "none-2", null);
        Add(t, "none-3", "");
        Add(t, "kiva", "KIVA 01");

        Assert.Throws<DbUpdateException>(() => Add(t, "kiva-copy", "kiva-01"));
        using var db = t.New();
        Assert.Equal(4, db.Products.Count());
    }

    [Fact]
    public void Spelling_only_change_keeps_the_code_and_real_change_is_saved_in_one_form()
    {
        using var t = new TestDb();
        var id = Add(t, "kiva", "KIVA 01");
        using (var db = t.New())
        {
            db.Products.Single(x => x.Id == id).ManufacturerCode = "kiva-01";
            db.SaveChanges();
        }
        using (var db = t.New())
        {
            Assert.Equal("KIVA 01", db.Products.Single(x => x.Id == id).ManufacturerCode);
            db.Products.Single(x => x.Id == id).ManufacturerCode = "kiva 02";
            db.SaveChanges();
        }

        using var last = t.New();
        Assert.Equal("KIVA 02", last.Products.Single(x => x.Id == id).ManufacturerCode);
    }

    [Fact]
    public void Filtered_unique_index_exists_in_sql_server_and_sqlite_schemas()
    {
        static string Script(DbContextOptions<CommerceDb> o)
        {
            using var db = new CommerceDb(o);
            return db.Database.GenerateCreateScript();
        }

        var sqlServer = Script(new DbContextOptionsBuilder<CommerceDb>().UseSqlServer("Server=.;Database=Commerce;Trusted_Connection=True").Options);
        Assert.Contains("[ManufacturerCode] nvarchar(64) NULL", sqlServer);
        Assert.Contains("CREATE UNIQUE INDEX [IX_Products_ManufacturerCode] ON [Products] ([ManufacturerCode]) WHERE [ManufacturerCode] IS NOT NULL;", sqlServer);

        var sqlite = Script(new DbContextOptionsBuilder<CommerceDb>().UseSqlite("Data Source=:memory:").Options);
        Assert.Contains("\"ManufacturerCode\" TEXT NULL", sqlite);
        Assert.Contains("CREATE UNIQUE INDEX \"IX_Products_ManufacturerCode\" ON \"Products\" (\"ManufacturerCode\") WHERE [ManufacturerCode] IS NOT NULL;", sqlite);
    }
}

/// <summary>
/// Price list import is done by a tool outside this repo; the backend only knows the Product.ManufacturerCode field.
/// The tool's tables, source and packages do not belong in this repository.
/// </summary>
public class TransferLimitTests
{
    [Fact]
    public void Model_has_no_tables_belonging_to_an_import_tool()
    {
        using var t = new TestDb();
        using var db = t.New();
        var names = db.Model.GetEntityTypes().Select(x => x.ClrType.Name).ToHashSet();
        foreach (var forbidden in new[] { "CatalogRecord", "CatalogLog", "ApiKey", "FieldLock", "CatalogTypeMapping" })
            Assert.DoesNotContain(forbidden, names);
        Assert.NotNull(db.Model.FindEntityType(typeof(Product))!.FindProperty(nameof(Product.ManufacturerCode)));
    }

    /// <summary>NuGet reads every nuget.config from the project folder up to the root: none may exist in the repo (packages come only from nuget.org).</summary>
    [Fact]
    public void Repo_has_no_extra_package_source()
    {
        var option = new EnumerationOptions { MatchCasing = MatchCasing.CaseInsensitive, RecurseSubdirectories = true, MaxRecursionDepth = 2 };
        var root = RepoRoot.Root();
        var delimiter = Path.DirectorySeparatorChar;
        Assert.DoesNotContain(Directory.EnumerateFiles(root, "nuget.config", option), d => !d.Contains($"{delimiter}bin{delimiter}", StringComparison.Ordinal));
        Assert.DoesNotContain("<packageSource", File.ReadAllText(Path.Combine(root, "src", "Directory.Packages.props")), StringComparison.OrdinalIgnoreCase);
    }
}
