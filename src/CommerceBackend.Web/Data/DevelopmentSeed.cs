using System.Text.Json;
using CommerceBackend.Web.Shared;

namespace CommerceBackend.Web.Data;

/// <summary>
/// Fills an empty database with the fictional catalog in Data/products.json. Used by local development and by the tests.
/// Prices are made up. VAT is assumed to be 10 percent. No manufacturer code is written.
/// </summary>
public static class DevelopmentSeed
{
    sealed record JsonProduct(string Slug, string Name, string Category, decimal Price, string? Sku,
        List<string>? Images, List<string>? Dimensions, string? Short, bool Temporary);

    /// <param name="limit">Only the first N products of the file are written (the tests use 10).</param>
    public static async Task<int> UploadAsync(CommerceDb db, string contentRoot, CancellationToken ct = default, int? limit = null)
    {
        var path = Path.Combine(contentRoot, "Data", "products.json");
        if (!File.Exists(path)) return 0;

        await using var stream = File.OpenRead(path);
        var list = await JsonSerializer.DeserializeAsync<List<JsonProduct>>(stream,
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true }, ct) ?? [];
        if (limit is { } n) list = list.Take(n).ToList();

        var categories = new Dictionary<string, Category>();
        foreach (var j in list)
        {
            if (!categories.TryGetValue(j.Category, out var kat))
            {
                kat = new Category { Slug = SlugManufacturer.Generate(j.Category), Name = j.Category, Order = categories.Count };
                categories[j.Category] = kat;
                db.Categories.Add(kat);
            }

            var product = new Product
            {
                Slug = string.IsNullOrWhiteSpace(j.Slug) ? SlugManufacturer.Generate(j.Name) : j.Slug,
                Name = j.Name,
                ShortDescription = string.IsNullOrWhiteSpace(j.Short) ? null : j.Short,
                Temporary = j.Temporary,
            };
            product.Categories.Add(new ProductCategory { Category = kat, Primary = true });
            product.Variants.Add(new ProductVariant
            {
                Name = "Standard",
                StockCode = string.IsNullOrWhiteSpace(j.Sku) ? null : j.Sku,
                Dimension = j.Dimensions is { Count: > 0 } ? string.Join(" · ", j.Dimensions) : null,
                GrossPrice = j.Price,
                VatRate = 10m,
                StockStatus = StockStatus.MadeToOrder,
            });
            var order = 0;
            foreach (var g in j.Images ?? [])
                product.Images.Add(new ProductImage { Path = g, AltText = j.Name, Order = order++ });
            db.Products.Add(product);
        }

        if (!db.Settings.Any(a => a.Key == "ShippingFee"))
            db.Settings.Add(new Setting { Key = "ShippingFee", Value = "1000" }); // placeholder; the meaning is defined in SettingSchema

        // A full development install also gets one placeholder draft per legal text, so the Legal screen is not empty.
        if (limit is null && !db.LegalTextDrafts.Any() && !db.LegalTexts.Any())
            foreach (var info in Infrastructure.Content.LegalTextInfo.All)
                db.LegalTextDrafts.Add(new LegalTextDraft
                {
                    Type = info.Type, Title = info.Name, VersionNote = "Placeholder",
                    Content = "<p>Placeholder text. Replace it with your own legal text before you publish it.</p>",
                });

        await db.SaveChangesAsync(ct);
        return list.Count;
    }
}
