using CommerceBackend.Web.Shared;
using CommerceBackend.Web.Pages.Admin.Products;
using CommerceBackend.Web.Data;

namespace CommerceBackend.Tests;

/// <summary>
/// Server-free helpers of the product screens: description cleaner (HtmlCleaner), panel amount reading (AmountText),
/// low price audit (PriceAudit), automatic SEO values (ProductSeo), publication check list and stock summary.
/// </summary>
public class ProductHelpersTests
{
    // --- HtmlCleaner ----------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("<p>Walnut <strong>veneer</strong> and <em>leather</em>.</p>", "<p>Walnut <strong>veneer</strong> and <em>leather</em>.</p>")]
    [InlineData("<h2>Dimensions</h2><ul><li>240 cm</li></ul><ol><li>one</li></ol>", "<h2>Dimensions</h2><ul><li>240 cm</li></ul><ol><li>one</li></ol>")]
    [InlineData("<p>a<br>b</p>", "<p>a<br>b</p>")]
    [InlineData("<div>row</div><div>second</div>", "<p>row</p><p>second</p>")]
    [InlineData("<h1>Title</h1><h4>Alt</h4>", "<h2>Title</h2><h3>Alt</h3>")]
    [InlineData("<p><span style=\"color:red\" class=\"x\">color</span> <font face=\"x\">post</font></p>", "<p>color post</p>")]
    [InlineData("<p onclick=\"x()\" style=\"a:b\">click</p>", "<p>click</p>")]
    [InlineData("<p>a<script>alert(1)</script><style>p{}</style><iframe src=\"//x\">i</iframe>b</p>", "<p>ab</p>")]
    [InlineData("<p><a href=\"https://example.com/x\" target=\"_blank\" onmouseover=\"x()\">link</a></p>", "<p><a href=\"https://example.com/x\">link</a></p>")]
    [InlineData("<p><a href=\"/products/desks\">inner</a></p>", "<p><a href=\"/products/desks\">inner</a></p>")]
    [InlineData("<p><a href=\"mailto:info@example.com\">mail</a></p>", "<p><a href=\"mailto:info@example.com\">mail</a></p>")]
    [InlineData("<p><a href=\"javascript:alert(1)\">bad</a></p>", "<p><a>bad</a></p>")]
    [InlineData("<p><a href=\"data:text/html,x\">bad</a></p>", "<p><a>bad</a></p>")]
    [InlineData("<p><img src=x onerror=alert(1)>text</p>", "<p>text</p>")]
    [InlineData("<p>before</p><p>&nbsp;</p><p></p><p><br></p>", "<p>before</p>")]
    // Top-level text and inline formatting are wrapped in a paragraph (plain text typed into the editor when JS is off).
    [InlineData("plain text", "<p>plain text</p>")]
    [InlineData("<b><i>Walnut</i></b>", "<p><b><i>Walnut</i></b></p>")]
    [InlineData("<b>a</b> b<br>c<h2>Title</h2> \n d <a href=\"/x\">e</a><ul><li>f</li></ul>", "<p><b>a</b> b<br>c</p><h2>Title</h2><p> \n d <a href=\"/x\">e</a></p><ul><li>f</li></ul>")]
    public void Html_cleaner_keeps_only_allowed_structure(string input, string expected)
    {
        Assert.Equal(expected, HtmlCleaner.Clear(input));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("<p> </p><p>&nbsp;</p>")]
    [InlineData("<script>alert(1)</script>")]
    [InlineData("<div><br></div>")]
    public void Cleaner_returns_null_when_there_is_no_readable_text(string? input)
    {
        Assert.Null(HtmlCleaner.Clear(input));
    }

    [Fact]
    public void Cleaning_twice_gives_the_same_result_and_word_count_ignores_tags()
    {
        const string input = "<div>Walnut <b>veneer</b> &amp; <i>leather</i></div><h1>Dimension</h1><ul><li>240 × 100 cm</li></ul>";
        var one = HtmlCleaner.Clear(input);
        Assert.Equal(one, HtmlCleaner.Clear(one));
        Assert.Equal("Walnut veneer & leather Dimension 240 × 100 cm", HtmlCleaner.PlainText(one));
        Assert.Equal(7, HtmlCleaner.WordCount(one)); // "&" and "×" do not count as words
        Assert.Equal(0, HtmlCleaner.WordCount(null));
    }

    // --- AmountText ---------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("1.234,56", "1234.56")]
    [InlineData("1234,56", "1234.56")]
    [InlineData("1234.56", "1234.56")]
    [InlineData("1,234.56", "1234.56")]
    [InlineData("1.234", "1234")]
    [InlineData("1.234.567", "1234567")]
    [InlineData("12.5", "12.5")]
    [InlineData("520000", "520000")]
    [InlineData("₺ 1 234,56", "1234.56")]
    [InlineData("1.234,56 TL", "1234.56")]
    [InlineData("%10", "10")]
    [InlineData("8,5", "8.5")]
    public void Amount_text_is_read_independent_of_server_culture(string text, string expected)
    {
        Assert.True(AmountText.TryRead(text, out var d));
        Assert.Equal(decimal.Parse(expected, System.Globalization.CultureInfo.InvariantCulture), d);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("twelve thousand")]
    [InlineData("1,2,3")]
    [InlineData("1.2.3")]
    [InlineData("1,234.5,6")]
    [InlineData("12a")]
    public void Unreadable_amount_is_rejected(string? text)
    {
        Assert.False(AmountText.TryRead(text, out _));
    }

    [Theory]
    [InlineData("520000", "520.000,00")]
    [InlineData("0.5", "0,50")]
    [InlineData("1234567.891", "1.234.567,89")]
    public void Writing_then_reading_an_amount_gives_the_same_value(string value, string post)
    {
        var d = decimal.Parse(value, System.Globalization.CultureInfo.InvariantCulture);
        Assert.Equal(post, AmountText.Write(d));
        Assert.True(AmountText.TryRead(AmountText.Write(d), out var back));
        Assert.Equal(MoneyMath.Round(d), back);
        Assert.Equal("8,5", AmountText.Ratio(8.5m));
        Assert.Equal("10", AmountText.Ratio(10m));
    }

    // --- PriceAudit ------------------------------------------------------------------------------------------------

    [Fact]
    public void Price_below_half_the_median_warns_only_for_the_audited_variant()
    {
        // A module of a ₺66.088 bundle could be sold for ₺2.024.
        var actives = new List<(string, decimal)> { ("Bundle", 66_088m), ("Desk", 40_000m), ("Module", 2_024m), ("Cabinet", 30_000m) };
        var d = Assert.Single(PriceAudit.Find(actives, [2]));
        Assert.Equal(("Module", 2_024m, 40_000m), (d.Variant, d.Price, d.Median));
        Assert.Empty(PriceAudit.Find(actives, [0, 1, 3]));            // an unchanged low variant is not warned about
        Assert.Empty(PriceAudit.Find([("Single", 10m)], [0]));             // no other variant to compare with
        Assert.Empty(PriceAudit.Find([("A", 100m), ("B", 50m)], [1])); // exactly half is not a warning
        Assert.Single(PriceAudit.Find([("A", 100m), ("B", 49.99m)], [1, 1]));
        Assert.Equal(15m, PriceAudit.Median([10m, 20m]));
        Assert.Equal(20m, PriceAudit.Median([30m, 10m, 20m]));
        Assert.Throws<ArgumentException>(() => PriceAudit.Median([]));
    }

    // --- ProductSeo ------------------------------------------------------------------------------------------------------

    /// <summary>Site name setting value; ProductSeo receives it from the caller.</summary>
    const string Site = "Example Furniture";

    [Fact]
    public void Automatic_title_drops_the_category_when_the_site_suffix_exceeds_60_characters()
    {
        Assert.Equal("Ostra Desk · Desks", ProductSeo.AutomaticTitle("Ostra Desk", "Desks", Site));
        Assert.Equal("Arch Meeting Chair ARCH 75", ProductSeo.AutomaticTitle("Arch Meeting Chair ARCH 75", "Meeting Chairs", Site));
        Assert.Equal("Arch Meeting Chair ARCH 75 · Meeting Chairs", ProductSeo.AutomaticTitle("Arch Meeting Chair ARCH 75", "Meeting Chairs"));
        Assert.Equal("Custom", ProductSeo.Title("Custom", "Arch Meeting Chair ARCH 75", "Meeting Chairs", Site));    // a manual title is used as is
    }

    [Fact]
    public void Automatic_description_starts_with_the_name_keeps_abbreviations_and_ends_with_a_quote_or_price_sentence_if_it_fits()
    {
        Assert.Equal("Arya: MDF body, chrome leg. Request a quote for price and delivery info.",
            ProductSeo.AutomaticDescription("Arya", "MDF body, chrome leg.", SalesType.QuoteRequest, null, Site));
        Assert.Equal("Arya: 3D configured arm. Request a quote for price and delivery info.",
            ProductSeo.AutomaticDescription("Arya", "3D configured arm", SalesType.Sales, null, Site));                     // a sales product without a price gets the quote sentence
        var longValue = ProductSeo.AutomaticDescription("Arya Guest Chair ARYA 12",
            "Wooden " + string.Join(" ", Enumerable.Repeat("long feature", 14)) + ".", SalesType.Sales, 10m, Site);
        Assert.True(longValue.Length <= ProductSeo.DescriptionSuggested, longValue);
        Assert.StartsWith("Arya Guest Chair ARYA 12: wooden long", longValue);
        Assert.DoesNotContain("Price and delivery", longValue);                                                         // a closing sentence that does not fit is omitted
    }

    [Fact]
    public void Automatic_seo_values_come_from_name_category_and_first_sentence_of_short_description()
    {
        Assert.Equal("Ostra Desk · Desks", ProductSeo.Title(null, " Ostra Desk ", "Desks"));
        Assert.Equal("Ostra Desk", ProductSeo.Title("  ", "Ostra Desk", null));
        Assert.Equal("Custom", ProductSeo.Title(" Custom ", "Ostra Desk", "Desks"));

        Assert.Equal("Ostra: walnut veneer, 2.40 m desk. Price and delivery info on the product page.", ProductSeo.Description(null, "Ostra", "Walnut veneer, 2.40 m desk. Leather chair.", SalesType.Sales, 10m, Site));
        Assert.Equal("Ostra: single sentence. Price and delivery info on the product page.", ProductSeo.Description("", "Ostra", "Single sentence", SalesType.Sales, 10m, Site));
        Assert.Equal("Ostra · ₺1.234,50 (VAT included). Example Furniture.",
            ProductSeo.Description(null, "Ostra", null, SalesType.Sales, 1234.5m, Site));
        Assert.Equal("Ostra · Request a quote for price and delivery info. Example Furniture.",
            ProductSeo.Description(null, "Ostra", "", SalesType.QuoteRequest, 1234.5m, Site));
        Assert.Equal("Written.", ProductSeo.Description(" Written. ", "Ostra", "Short.", SalesType.Sales, 1m, Site));

        var longValue = string.Join(' ', Enumerable.Repeat("word", 40)) + ".";
        var shortValue = ProductSeo.AutomaticDescription("Ostra", longValue, SalesType.Sales, null, Site);
        Assert.True(shortValue.Length <= ProductSeo.DescriptionSuggested);
        Assert.EndsWith("word…", shortValue);
    }

    // --- Publication check list and stock summary --------------------------------------------------------------------------

    static CheckInput Input(SalesType sales = SalesType.Sales, bool withdrawal = false, string? justification = null, bool primary = true,
        bool primaryActive = true, int image = 1, int imageWithoutAltText = 0, IReadOnlyList<CheckVariant>? variants = null,
        int word = 60, bool metaEmpty = false) =>
        new("Ostra Desk", sales, withdrawal, justification, primary, primaryActive, image, imageWithoutAltText,
            variants ?? [new(true, 1000m, 10m)], word, metaEmpty);

    [Fact]
    public void Check_list_separates_blockers_from_warnings()
    {
        Assert.True(PublicationCheck.Audit(Input()).Ready);
        Assert.Empty(PublicationCheck.Audit(Input()).Warnings);

        foreach (var (input, key) in new (CheckInput, string)[]
                 {
                     (Input() with { Name = "  " }, "name"),
                     (Input(primary: false), "category"),
                     (Input(primaryActive: false), "category"),
                     (Input(image: 0), "image"),
                     (Input(variants: [new(false, 1000m, 10m)]), "variant"),
                     (Input(variants: [new(true, 0m, 10m), new(true, 5m, 10m)]), "price"),
                     (Input(variants: [new(true, 10m, 0m)]), "vat"),
                     (Input(withdrawal: true, justification: " "), "withdrawal"),
                 })
        {
            var k = PublicationCheck.Audit(input);
            Assert.False(k.Ready);
            Assert.Equal(key, Assert.Single(k.Blocks).Key);
        }

        // In quote mode a 0 price and an inactive variant's price do not block; warnings do not stop publishing.
        Assert.True(PublicationCheck.Audit(Input(SalesType.QuoteRequest, variants: [new(true, 0m, 10m)])).Ready);
        Assert.True(PublicationCheck.Audit(Input(variants: [new(true, 10m, 10m), new(false, 0m, 0m)])).Ready);
        Assert.True(PublicationCheck.Audit(Input(withdrawal: true, justification: "Made to measure")).Ready);
        var warned = PublicationCheck.Audit(Input(imageWithoutAltText: 1, word: 12, metaEmpty: true));
        Assert.True(warned.Ready);
        Assert.Equal(["description", "alt-text", "meta"], warned.Warnings.Select(m => m.Key));
    }

    [Fact]
    public void New_blockers_only_count_items_that_passed_before()
    {
        var before = PublicationCheck.Audit(Input(image: 0));                      // imported without an image
        Assert.Empty(PublicationCheck.NewBlocks(before, PublicationCheck.Audit(Input(image: 0))));
        var newValue = PublicationCheck.NewBlocks(before, PublicationCheck.Audit(Input(image: 0, primaryActive: false)));
        Assert.Equal("category", Assert.Single(newValue).Key);
    }

    [Fact]
    public void Stock_summary_covers_single_and_mixed_states()
    {
        Assert.Equal("No active variants", ProductListModel.StockSummary([]));
        Assert.Equal("In stock · 7 units", ProductListModel.StockSummary([(StockStatus.InStock, 3, null), (StockStatus.InStock, 4, null)]));
        Assert.Equal("In stock", ProductListModel.StockSummary([(StockStatus.InStock, null, null)]));
        Assert.Equal("Made to order · 21 days", ProductListModel.StockSummary([(StockStatus.MadeToOrder, null, 14), (StockStatus.MadeToOrder, null, 21)]));
        Assert.Equal("2 in stock, 1 made to order",
            ProductListModel.StockSummary([(StockStatus.InStock, 1, null), (StockStatus.MadeToOrder, null, 7), (StockStatus.InStock, null, null)]));
        Assert.Equal("Sold out", ProductListModel.StockSummary([(StockStatus.SoldOut, 0, null)]));
    }
}
