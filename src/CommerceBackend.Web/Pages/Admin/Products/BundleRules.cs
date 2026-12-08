using CommerceBackend.Web.Shared;

namespace CommerceBackend.Web.Pages.Admin.Products;

/// <summary>
/// Bundle price preview. All amounts come from the single calculation used by the storefront, MoneyMath.BundlePrice:
///   - Sum of parts (X): sum of PriceEffect x Quantity of the default parts (as if all were added to an empty base);
///   - Bundle price (Y): price of the bundle's default variant (the storefront price);
///   - Difference (Z = Y - X): a warning if it exceeds 1 (currency unit);
///   - With all defaults removed, BundlePrice(Y, ...) = Y - X; if X &gt; Y the price would go negative and the calculation is rejected.
/// </summary>
public sealed record BundlePreview(decimal? BundlePrice, decimal PartSum, decimal? Difference, decimal? TotalWithOptionals, decimal? DefaultsOnExit)
{
    public const decimal Tolerance = 1m;

    public bool DifferenceWarning => Difference is { } f && Math.Abs(f) > Tolerance;

    /// <summary>True if removing all default parts would make the price negative (BundlePrice raises an error).</summary>
    public bool GoesNegative => BundlePrice is { } t && PartSum > t;
}

public static class BundleRules
{
    /// <summary>Preview. A null bundlePrice means the bundle has no active variant (only the part sum is shown).</summary>
    public static BundlePreview Preview(decimal? bundlePrice, IReadOnlyCollection<(bool Default, int Quantity, decimal PriceEffect)> parts)
    {
        // BundlePrice rejects quantity < 1; saving enforces 1-999, so for a damaged old row the preview counts 1.
        var list = parts.Select(p => (p.Default, Quantity: Math.Max(1, p.Quantity), p.PriceEffect)).ToList();
        var total = MoneyMath.BundlePrice(0m, list.Where(p => p.Default)
            .Select(p => new PartSelection(Default: false, Selected: true, p.Quantity, p.PriceEffect)));
        if (bundlePrice is not { } t) return new BundlePreview(null, total, null, null, null);

        var withoptionals = MoneyMath.BundlePrice(t, list.Select(p => new PartSelection(p.Default, Selected: true, p.Quantity, p.PriceEffect)));
        decimal? onexit = total > t
            ? null
            : MoneyMath.BundlePrice(t, list.Select(p => new PartSelection(p.Default, Selected: false, p.Quantity, p.PriceEffect)));
        return new BundlePreview(t, total, t - total, withoptionals, onexit);
    }

    /// <summary>
    /// Given the bundle-to-part edges, true if adding partId to bundleId would create a loop: the part is the bundle itself,
    /// or the bundle can be reached from the part through its own parts.
    /// </summary>
    public static bool LoopSets(int bundleId, int partId, ILookup<int, int> parts)
    {
        if (bundleId == partId) return true;
        var seen = new HashSet<int> { partId };
        var queue = new Queue<int>([partId]);
        while (queue.TryDequeue(out var k))
            foreach (var c in parts[k])
            {
                if (c == bundleId) return true;
                if (seen.Add(c)) queue.Enqueue(c);
            }
        return false;
    }
}
