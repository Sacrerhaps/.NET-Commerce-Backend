using CommerceBackend.Tests.Infrastructure;
using CommerceBackend.Web.Infrastructure;
using CommerceBackend.Web.Data;

namespace CommerceBackend.Tests;

public class RedirectKeyTests
{
    [Theory]
    [InlineData("?b=2&a=1", "a=1&b=2")]
    [InlineData("?Category=Chair&utm_source=fb&page=2", "category=chair&page=2")]
    [InlineData("q=office+chair", "q=office%20chair")]
    [InlineData("?q=office%20chair", "q=office%20chair")]
    [InlineData("?q=%C3%B6&gclid=x#section", "q=%C3%B6")]
    [InlineData("?Q=PEARL", "q=pearl")]
    [InlineData("?a=1&a=1", "a=1")]
    [InlineData("?flag", "flag=")]
    [InlineData("?&&=x", "")]
    [InlineData("?utm_source=x&fbclid=y", "")]
    [InlineData("", "")]
    [InlineData(null, "")]
    public void Query_string_is_normalized(string? input, string expected) =>
        Assert.Equal(expected, RedirectKey.Query(input));

    [Theory]
    [InlineData("https://www.example.com/U/Ada-01/?B=2&a=1#x", "/u/ada-01", "a=1&b=2")]
    [InlineData("/k/Ofis%20Koltuklar%C4%B1", "/k/ofis koltukları", "")]   // Turkish-locale input (dotless ı)
    [InlineData("/search?", "/search", "")]
    public void Address_is_split_into_path_and_query(string address, string path, string query) =>
        Assert.Equal((path, query), RedirectKey.Separate(address));

    [Theory]
    [InlineData("/products", true)]
    [InlineData("/products?q=chair", true)]
    [InlineData("/product/c%C3%A7", true)]
    [InlineData("products", false)]
    [InlineData("//other-site.com/x", false)]
    [InlineData("/\\other-site.com", false)]
    [InlineData("https://other-site.com/", false)]
    [InlineData("/product/çay", false)]   // Turkish-locale input: a non-ASCII letter is not valid in a target
    [InlineData("/office chair", false)]
    [InlineData("", false)]
    public void Target_is_only_an_ascii_path_inside_the_site(string target, bool valid) =>
        Assert.Equal(valid, RedirectKey.IsTargetValid(target));
}

public class RedirectInTransferTests
{
    const string Title = "old_path,new_path,code,source\n";

    static (List<RedirectInTransferer.Record> Valid, List<(int Row, string Reason)> Rejected) Parse(string csv) =>
        RedirectInTransferer.Parse(new StringReader(csv));

    [Fact]
    public void Rows_are_normalized_and_defaults_are_applied()
    {
        var (valid, rejected) = Parse("﻿" + Title + """
            https://www.example.com/U/Ada-01/,/product/ada-01,,live-crawl
            /k/Ofis%20Koltuklar%C4%B1,/products/armchairs,301,Wayback
            "/search?q=Chair&utm_source=x",/products?q=chair,302,gsc

            "/old,commaseparated",/new
            """);

        Assert.Empty(rejected);
        Assert.Equal(4, valid.Count);
        Assert.Equal(new RedirectInTransferer.Record(2, "/u/ada-01", "", "/product/ada-01", 301, RedirectSource.LiveScan), valid[0]);
        Assert.Equal(("/k/ofis koltukları", RedirectSource.Wayback), (valid[1].OldPath, valid[1].Source));
        Assert.Equal(("/search", "q=chair", 302, RedirectSource.SearchConsole), (valid[2].OldPath, valid[2].OldQuery, valid[2].Code, valid[2].Source));
        Assert.Equal(("/old,commaseparated", 6, RedirectSource.Manual), (valid[3].OldPath, valid[3].Row, valid[3].Source));
    }

    [Theory]
    [InlineData("/a,https://other-site.com/x", "site path")]
    [InlineData("/a,//other-site.com", "site path")]
    [InlineData("/a,products", "site path")]
    [InlineData("/a,/product/çay", "site path")]
    [InlineData("/Own/,/own", "itself")]
    [InlineData("/s,/s?x=1", "itself")]
    [InlineData("/s?x=1,/s?X=1&utm_source=y", "itself")]
    [InlineData("/a,/b,404", "code")]
    [InlineData("/a,/b,abc", "code")]
    [InlineData("/a,/b,301,fabricated", "source")]
    [InlineData(",/b", "old_path is empty")]
    [InlineData("/,/products", "home page")]
    [InlineData("https://www.example.com/,/products", "home page")]
    [InlineData("\"/a,/b", "quote")]
    [InlineData("/a", "column")]
    [InlineData("/a,/b,301,Manual,most", "column")]
    public void Faulty_row_is_rejected_with_a_reason(string row, string reason)
    {
        var (valid, rejected) = Parse(Title + row);
        Assert.Empty(valid);
        var r = Assert.Single(rejected);
        Assert.Equal(2, r.Row);
        Assert.Contains(reason, r.Reason);
    }

    [Theory]
    [InlineData("/s?x=1,/s")]          // a record specific to a query, same path without a query: not a loop
    [InlineData("/?page=2,/products")] // an old address of the home page with a query
    public void Row_that_looks_like_itself_but_is_not_a_loop_is_accepted(string row) =>
        Assert.Single(Parse(Title + row).Valid);

    [Fact]
    public void Repeated_old_address_in_the_file_is_rejected()
    {
        var (valid, rejected) = Parse(Title + "/a,/b\n/A/,/c\n");
        Assert.Equal("/b", Assert.Single(valid).NewPath);
        Assert.Equal((3, "the same old address is also in row 2"), Assert.Single(rejected));
    }

    [Fact]
    public void Wrong_header_rejects_the_file()
    {
        Assert.Throws<FormatException>(() => Parse("old,new\n/a,/b\n"));
        Assert.Throws<FormatException>(() => Parse(""));
    }

    [Fact]
    public void Upload_is_idempotent_changed_rows_are_updated_inactive_rows_are_reactivated()
    {
        using var t = new TestDb();
        var csv = Title + "/u/ada-01,/product/ada-01,,live-crawl\n/u/ada-02,/product/ada-02\nbroken,row,999\n";

        using (var db = t.New())
        {
            var o = RedirectInTransferer.Upload(db, new StringReader(csv));
            Assert.Equal((2, 0, 0, 1), (o.Added, o.Updated, o.Unchanged, o.Rejected.Count));
        }
        using (var db = t.New())
        {
            var o = RedirectInTransferer.Upload(db, new StringReader(csv));
            Assert.Equal((0, 0, 2, 1), (o.Added, o.Updated, o.Unchanged, o.Rejected.Count));
        }

        using (var db = t.New())
        {
            db.Redirects.Single(x => x.OldPath == "/u/ada-02").Active = false;
            db.SaveChanges();
        }
        using (var db = t.New())
        {
            var o = RedirectInTransferer.Upload(db, new StringReader(Title + "/U/Ada-01/,/product/ada-01-new,302,live-crawl\n/u/ada-02,/product/ada-02\n"));
            Assert.Equal((0, 2, 0), (o.Added, o.Updated, o.Unchanged));
        }

        using var last = t.New();
        var rows = last.Redirects.OrderBy(x => x.OldPath).ToList();
        Assert.Equal(2, rows.Count);
        Assert.Equal(("/u/ada-01", "", "/product/ada-01-new", 302, RedirectSource.LiveScan),
            (rows[0].OldPath, rows[0].OldQuery, rows[0].NewPath, rows[0].Code, rows[0].Source));
        Assert.True(rows[1].Active);
    }
}
