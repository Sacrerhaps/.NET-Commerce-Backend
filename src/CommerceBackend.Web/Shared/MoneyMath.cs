using System.Globalization;

namespace CommerceBackend.Web.Shared;

/// <summary>
/// The single place for money arithmetic. Amounts are never multiplied or rounded anywhere else.
/// Prices are stored VAT included (gross); net and VAT are derived from the gross per row, then summed.
/// Rounding is always 2 decimals, MidpointRounding.AwayFromZero (0.005 becomes 0.01).
/// </summary>
public static class MoneyMath
{
    static readonly CultureInfo Tr = CultureInfo.GetCultureInfo("tr-TR");

    public static decimal Round(decimal amount) => Math.Round(amount, 2, MidpointRounding.AwayFromZero);

    /// <summary>Amounts of one row: gross total = unit x quantity; net and VAT are derived from that total.</summary>
    public static RowAmount Row(decimal unitGross, int quantity, decimal vatRate)
    {
        if (quantity < 0) throw new ArgumentOutOfRangeException(nameof(quantity));
        if (vatRate < 0) throw new ArgumentOutOfRangeException(nameof(vatRate));
        var gross = Round(unitGross * quantity);
        var net = Round(gross / (1 + vatRate / 100m));
        return new RowAmount(gross, net, gross - net, vatRate);
    }

    /// <summary>Sums rows. The total gross is always the sum of the row gross amounts.</summary>
    public static CartAmount Sum(IEnumerable<RowAmount> rows)
    {
        decimal gross = 0, net = 0, vat = 0;
        foreach (var s in rows) { gross += s.Gross; net += s.Net; vat += s.Vat; }
        return new CartAmount(gross, net, vat);
    }

    /// <summary>Adds a percent to the gross (a negative percent is a discount) and rounds to cents. Used by the bulk price operation.</summary>
    public static decimal PercentAdd(decimal gross, decimal percent) => Round(gross * (100m + percent) / 100m);

    /// <summary>
    /// Percentage discount: subtracts the percent from the gross and rounds to cents (half up).
    /// Client scripts that apply the same rule on cents must give the same amount.
    /// </summary>
    public static decimal Discounted(decimal gross, int percent)
    {
        if (percent is < 0 or > 100) throw new ArgumentOutOfRangeException(nameof(percent));
        return Round(gross * (100 - percent) / 100m);
    }

    /// <summary>Rounds to whole lira (₺1.049,50 becomes ₺1.050,00; half up). Used by the bulk price "round to whole lira" option.</summary>
    public static decimal FullLira(decimal amount) => Math.Round(amount, 0, MidpointRounding.AwayFromZero);

    /// <summary>Amount in cents, for places that need integer cents (₺1.234,56 becomes 123456).</summary>
    public static long Cent(decimal amount) => checked((long)(Round(amount) * 100m));

    /// <summary>Display format: ₺1.234,56</summary>
    public static string Show(decimal amount) => "₺" + amount.ToString("N2", Tr);

    /// <summary>
    /// Bundle price: the default variant price plus the difference of the selection from the default.
    /// Removing a default part subtracts PriceEffect x Quantity; adding an optional part adds it.
    /// </summary>
    public static decimal BundlePrice(decimal baseGross, IEnumerable<PartSelection> parts)
    {
        var total = baseGross;
        foreach (var p in parts)
        {
            if (p.Quantity < 1) throw new ArgumentOutOfRangeException(nameof(parts), "Part quantity must be at least 1.");
            if (p.Default && !p.Selected) total -= p.PriceEffect * p.Quantity;
            else if (!p.Default && p.Selected) total += p.PriceEffect * p.Quantity;
        }
        if (total < 0) throw new InvalidOperationException("Bundle price went negative; check the part price effects.");
        return Round(total);
    }
}

public readonly record struct RowAmount(decimal Gross, decimal Net, decimal Vat, decimal VatRate);

public readonly record struct CartAmount(decimal Gross, decimal Net, decimal Vat);

public readonly record struct PartSelection(bool Default, bool Selected, int Quantity, decimal PriceEffect);
