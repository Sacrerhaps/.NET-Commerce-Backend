using CommerceBackend.Web.Models;
using CommerceBackend.Web.Shared;
using CommerceBackend.Web.Pages.Admin;
using CommerceBackend.Web.Pages.Admin.Products;

namespace CommerceBackend.Tests;

/// <summary>
/// Server-free rules of the category, swatch and bundle pages: loop detection, amount reading, hex, the storefront color style
/// and agreement of the bundle price preview with MoneyMath.BundlePrice.
/// </summary>
public class CatalogStructureRuleTests
{
    [Fact]
    public void A_loop_in_the_category_tree_is_detected()
    {
        Assert.False(CategoryTree.LoopVar(new Dictionary<int, int?> { [1] = null, [2] = 1, [3] = 2, [4] = 1 }));
        Assert.True(CategoryTree.LoopVar(new Dictionary<int, int?> { [1] = 1 }));                 // under itself
        Assert.True(CategoryTree.LoopVar(new Dictionary<int, int?> { [1] = 3, [2] = 1, [3] = 2 })); // 1 → 3 → 2 → 1
        Assert.True(CategoryTree.LoopVar(new Dictionary<int, int?> { [1] = null, [2] = 3, [3] = 2 }));
        Assert.False(CategoryTree.LoopVar(new Dictionary<int, int?> { [1] = 99 }));               // an unknown parent counts as a root
    }

    [Fact]
    public void Subcategories_include_all_descendants()
    {
        var parent = new Dictionary<int, int?> { [1] = null, [2] = 1, [3] = 2, [4] = 1, [5] = null };
        Assert.Equal([2, 3, 4], CategoryTree.Subs(1, parent).Order());
        Assert.Empty(CategoryTree.Subs(5, parent));
    }

    [Theory]
    [InlineData("", 0)]
    [InlineData("1500", 1500)]
    [InlineData("1.500", 1500)]
    [InlineData("1.500,5", 1500.5)]
    [InlineData("1.234.567,89", 1234567.89)]
    [InlineData("-250", -250)]
    [InlineData("+90.000 ₺", 90000)]
    [InlineData("0,05", 0.05)]
    [InlineData("12 TL", 12)]
    public void Amounts_are_read_in_Turkish_notation(string text, double expected)
    {
        Assert.True(AmountReader.Read(text, out var t, out var error), error);
        Assert.Equal((decimal)expected, t);
    }

    [Theory]
    [InlineData("1500.50")]   // dotted cents: ambiguous
    [InlineData("15.00")]
    [InlineData("1,2,3")]
    [InlineData("abc")]
    [InlineData("1,234")]     // at most two cent digits
    [InlineData("9999999999999")]
    public void Ambiguous_or_malformed_amounts_are_rejected(string text)
    {
        Assert.False(AmountReader.Read(text, out _, out var error));
        Assert.NotNull(error);
    }

    [Theory]
    [InlineData("8b5a2b", "#8B5A2B")]
    [InlineData("#8B5A2B", "#8B5A2B")]
    [InlineData(" #abc ", "#AABBCC")]
    [InlineData("#12345", null)]
    [InlineData("red", null)]
    [InlineData("#GGGGGG", null)]
    public void Hex_is_normalized_to_one_form(string entered, string? expected) => Assert.Equal(expected, SwatchModel.Hex(entered));

    [Fact]
    public void The_storefront_color_style_uses_only_validated_values()
    {
        Assert.Equal("background:#8B5A2B", ColorView.Style(null, "#8B5A2B"));
        Assert.StartsWith("background-image:url('/media/ab/ab12-480.webp')", ColorView.Style("/media/ab/ab12-480.webp", "#8B5A2B"));
        Assert.Null(ColorView.Style(null, null));
        Assert.Null(ColorView.Style("/x');background:url(javascript:1)", null)); // no escaping into the style
        Assert.Null(ColorView.Style("https://other.site/a.jpg", "red;position:fixed"));
    }

    /// <summary>Example: the preview does not calculate differently from MoneyMath.BundlePrice.</summary>
    [Fact]
    public void The_bundle_preview_agrees_with_BundlePrice()
    {
        (bool, int, decimal)[] parts = [(true, 1, 300_000m), (true, 1, 90_000m), (false, 2, 15_000m), (false, 1, 40_000m)];
        var o = BundleRules.Preview(520_000m, parts);

        Assert.Equal(390_000m, o.PartSum);
        Assert.Equal(520_000m, o.BundlePrice);
        Assert.Equal(130_000m, o.Difference);
        Assert.True(o.DifferenceWarning);
        Assert.False(o.GoesNegative);
        // With all defaults removed: BundlePrice itself = bundle - parts.
        Assert.Equal(MoneyMath.BundlePrice(520_000m, parts.Select(p => new PartSelection(p.Item1, false, p.Item2, p.Item3))), o.DefaultsOnExit);
        Assert.Equal(o.BundlePrice - o.PartSum, o.DefaultsOnExit);
        // With all optional parts added.
        Assert.Equal(520_000m + 30_000m + 40_000m, o.TotalWithOptionals);
        // Example: the sidetable is removed and two guest chairs are added.
        Assert.Equal(520_000m - 90_000m + 30_000m, MoneyMath.BundlePrice(520_000m,
        [
            new PartSelection(true, true, 1, 300_000m), new PartSelection(true, false, 1, 90_000m),
            new PartSelection(false, true, 2, 15_000m), new PartSelection(false, false, 1, 40_000m),
        ]));
    }

    [Fact]
    public void The_bundle_preview_accepts_a_difference_of_one_and_reports_going_negative()
    {
        (bool, int, decimal)[] parts = [(true, 2, 100m), (true, 1, 50.25m)];
        Assert.False(BundleRules.Preview(250.25m, parts).DifferenceWarning);
        Assert.False(BundleRules.Preview(251.25m, parts).DifferenceWarning);   // exactly 1: at the limit
        Assert.True(BundleRules.Preview(251.26m, parts).DifferenceWarning);
        Assert.True(BundleRules.Preview(249.24m, parts).DifferenceWarning);
        var minus = BundleRules.Preview(200m, parts);
        Assert.True(minus.GoesNegative);
        Assert.Null(minus.DefaultsOnExit);                               // BundlePrice would go negative
        Assert.Throws<InvalidOperationException>(() => MoneyMath.BundlePrice(200m, parts.Select(p => new PartSelection(true, false, p.Item2, p.Item3))));
        var priceless = BundleRules.Preview(null, parts);
        Assert.Equal(250.25m, priceless.PartSum);
        Assert.Null(priceless.Difference);
    }

    [Fact]
    public void A_bundle_loop_is_also_detected_through_an_indirect_path()
    {
        // 1 to 2 to 3 (2 is a part of 1, 3 is a part of 2)
        var edges = new[] { (1, 2), (2, 3) }.ToLookup(x => x.Item1, x => x.Item2);
        Assert.True(BundleRules.LoopSets(3, 1, edges));  // adding 1 to 3 gives 1, 2, 3, 1
        Assert.True(BundleRules.LoopSets(2, 1, edges));
        Assert.True(BundleRules.LoopSets(4, 4, edges));  // itself
        Assert.False(BundleRules.LoopSets(1, 3, edges)); // already an indirect part; not a loop (the duplicate check is separate)
        Assert.False(BundleRules.LoopSets(4, 1, edges));
    }
}
