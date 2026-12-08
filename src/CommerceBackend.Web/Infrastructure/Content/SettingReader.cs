using System.Collections.Frozen;
using System.Globalization;
using CommerceBackend.Web.Data;
using Microsoft.EntityFrameworkCore;

namespace CommerceBackend.Web.Infrastructure.Content;

/// <summary>
/// The single place that reads site settings: the storefront (title, footer, WhatsApp, cookie banner, structured data),
/// page sections and legal text placeholders all read here. Values are kept in memory; saving a setting bumps SettingVersion and
/// the storefront shows the new value on the next request. If the database cannot be read, the last good values are used
/// (LastKnownGoodCache). An empty value returns null; what happens then is the "empty behavior" in the schema, there are no default values here.
/// Asking for a key that is not in the schema throws (SettingSchema.Definition) so that typos are caught in tests.
/// </summary>
public sealed class SettingReader
{
    static readonly CultureInfo Tr = CultureInfo.GetCultureInfo("tr-TR");

    readonly LastKnownGoodCache<FrozenDictionary<string, string>> cache;

    public SettingReader(IDbContextFactory<CommerceDb> factory, SettingVersion version, TimeProvider clock, ILogger<SettingReader> log)
    {
        cache = new("Site settings", () => version.Value, () =>
        {
            using var db = factory.CreateDbContext();
            return db.Settings.AsNoTracking().Select(x => new { x.Key, x.Value }).ToList()
                .ToFrozenDictionary(x => x.Key, x => x.Value, StringComparer.Ordinal);
        }, FrozenDictionary<string, string>.Empty, clock, log);
    }

    /// <summary>Whether the last read succeeded (/health).</summary>
    public bool Sound => cache.Sound;

    /// <summary>Expires the cache immediately (when a write from another process is known).</summary>
    public void Refresh() => cache.Refresh();

    /// <summary>Stored raw value (trimmed); null if empty.</summary>
    public string? Raw(string key)
    {
        SettingSchema.Definition(key);
        return cache.Data.TryGetValue(key, out var d) && !string.IsNullOrWhiteSpace(d) ? d.Trim() : null;
    }

    /// <summary>Text value; null if empty. Does not resolve placeholders (see Resolve).</summary>
    public string? Text(string key) => Raw(key);

    public decimal? Amount(string key) =>
        Raw(key) is { } d && decimal.TryParse(d, NumberStyles.Number, CultureInfo.InvariantCulture, out var t) ? t : null;

    public int? Number(string key) =>
        Raw(key) is { } d && int.TryParse(d, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : null;

    /// <summary>Yes/no; null if empty.</summary>
    public bool? YesNo(string key) => Raw(key) is { } d ? d == "true" : null;

    /// <summary>E-mail list (comma-separated); empty list if empty.</summary>
    public IReadOnlyList<string> List(string key) =>
        Raw(key)?.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries) ?? [];

    /// <summary>The digits of the phone number for links (wa.me, tel:), for example "902125550100"; null if empty or invalid.</summary>
    public string? PhoneDigits(string key) => SettingSchema.PhoneDigits(Raw(key));

    /// <summary>
    /// Filled-in social accounts (name, address) in schema order: the 8 built-in platforms and the custom accounts that have both
    /// name and address. The footer and the Organization structured data (sameAs) read the same list.
    /// </summary>
    public IReadOnlyList<(string Name, string Address)> SocialAccounts()
    {
        var list = new List<(string, string)>();
        foreach (var t in SettingSchema.All.Where(t => t.Group == "social" && t.Key is not (SettingSchema.Free1Name or SettingSchema.Free1Url or SettingSchema.Free2Name or SettingSchema.Free2Url)))
            if (Text(t.Key) is { } address) list.Add((t.Label, address));
        foreach (var (nameKey, urlKey) in new[] { (SettingSchema.Free1Name, SettingSchema.Free1Url), (SettingSchema.Free2Name, SettingSchema.Free2Url) })
            if (Text(nameKey) is { } name && Text(urlKey) is { } url) list.Add((name, url));
        return list;
    }

    /// <summary>
    /// The value a placeholder is replaced with; null if empty. Amounts are written short ("30.000₺", "1.250,50₺" when there are cents),
    /// the IBAN is grouped in fours, and {DeliveryDuration} becomes "at most 30 days, 10 business days on average".
    /// </summary>
    public string? PlaceHolderValue(string name)
    {
        if (name == PlaceHolders.DeliveryDuration)
        {
            var latest = Number("DeliveryDurationEnLateDay");
            var average = Number("DeliveryDurationAverageIsDay");
            if (latest is null && average is null) return null;
            var parts = new List<string>(2);
            if (latest is { } g) parts.Add($"at most {g} days");
            if (average is { } o) parts.Add($"{o} business days on average");
            return string.Join(", ", parts);
        }
        var t = SettingSchema.Find(name);
        if (t is null || !t.PlaceHolder) return null;
        return t.Tip switch
        {
            SettingType.Amount => Amount(name) is { } d ? ShortAmount(d) : null,
            SettingType.Iban => Raw(name) is { } i ? Shared.Iban.Grouped(i) : null,
            _ => Raw(name),
        };
    }

    /// <summary>Resolves the placeholders in a text (PlaceHolders.Resolve); Missing is set if a placeholder has an empty value.</summary>
    public ResolutionResult Resolve(string? text) => PlaceHolders.Resolve(text, PlaceHolderValue);

    /// <summary>Resolves a text; null if empty or a placeholder is missing (the text is not shown).</summary>
    public string? ResolvedText(string? text) => Resolve(text).Text;

    /// <summary>Amount in a placeholder, short: "30.000₺", with cents "1.250,50₺" (Turkish format).</summary>
    public static string ShortAmount(decimal d) =>
        d.ToString(decimal.Truncate(d) == d ? "N0" : "N2", Tr) + "₺";
}
