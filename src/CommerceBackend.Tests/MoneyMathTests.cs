using CommerceBackend.Web.Shared;

namespace CommerceBackend.Tests;

public class MoneyMathTests
{
    [Theory]
    [InlineData("0.125", "0.13")]
    [InlineData("-0.125", "-0.13")]
    [InlineData("2.345", "2.35")]
    [InlineData("2.344", "2.34")]
    public void Rounding_moves_midpoints_away_from_zero(string input, string expected) =>
        Assert.Equal(decimal.Parse(expected, System.Globalization.CultureInfo.InvariantCulture),
                     MoneyMath.Round(decimal.Parse(input, System.Globalization.CultureInfo.InvariantCulture)));

    [Fact]
    public void Net_and_vat_are_derived_from_gross()
    {
        var s = MoneyMath.Row(110m, 1, 10m);
        Assert.Equal(110m, s.Gross);
        Assert.Equal(100m, s.Net);
        Assert.Equal(10m, s.Vat);
    }

    [Fact]
    public void Net_plus_vat_always_equals_gross_even_when_rounding()
    {
        var s = MoneyMath.Row(99.99m, 3, 20m);  // 299,97 / 1,2 = 249,975 → 249,98
        Assert.Equal(299.97m, s.Gross);
        Assert.Equal(249.98m, s.Net);
        Assert.Equal(49.99m, s.Vat);
        Assert.Equal(s.Gross, s.Net + s.Vat);
    }

    [Fact]
    public void Total_equals_sum_of_rows_and_of_their_cents()
    {
        var rows = new[]
        {
            MoneyMath.Row(616_000m, 1, 10m),
            MoneyMath.Row(13_090.45m, 3, 10m),
            MoneyMath.Row(1_000m, 1, 20m),  // separate row with its own VAT rate
        };
        var total = MoneyMath.Sum(rows);

        Assert.Equal(rows.Sum(s => s.Gross), total.Gross);
        Assert.Equal(total.Gross, total.Net + total.Vat);
        Assert.Equal(rows.Sum(s => MoneyMath.Cent(s.Gross)), MoneyMath.Cent(total.Gross));
        Assert.Equal(65_627_135L, MoneyMath.Cent(total.Gross));
    }

    [Fact]
    public void Cent_conversion_rounds_to_integer_cents() => Assert.Equal(123_457L, MoneyMath.Cent(1_234.565m));

    [Fact]
    public void Display_uses_Turkish_number_format() => Assert.Equal("₺1.234,50", MoneyMath.Show(1_234.5m));

    [Fact]
    public void Bundle_price_follows_the_selection()
    {
        var parts = new[]
        {
            new PartSelection(Default: true, Selected: true, Quantity: 1, PriceEffect: 300_000m),   // desk: default, kept
            new PartSelection(Default: true, Selected: false, Quantity: 1, PriceEffect: 90_000m),   // sidetable: default, removed
            new PartSelection(Default: false, Selected: true, Quantity: 2, PriceEffect: 15_000m),   // guest chair: optional, 2 added
            new PartSelection(Default: false, Selected: false, Quantity: 1, PriceEffect: 40_000m),  // library: optional, not added
        };
        Assert.Equal(616_000m - 90_000m + 30_000m, MoneyMath.BundlePrice(616_000m, parts));
    }

    [Fact]
    public void Bundle_price_cannot_go_negative() =>
        Assert.Throws<InvalidOperationException>(() =>
            MoneyMath.BundlePrice(100m, [new PartSelection(true, false, 1, 500m)]));
}
