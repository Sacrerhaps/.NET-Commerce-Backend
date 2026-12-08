using CommerceBackend.Web.Shared;
using CommerceBackend.Web.Data;

namespace CommerceBackend.Web.Models;

/// <summary>Read-only product summary shown on the storefront. Catalog builds it from the database entity.</summary>
public sealed record ProductCard
{
    public required int Id { get; init; }
    public required string Slug { get; init; }
    public required string Name { get; init; }
    public string? Marka { get; init; }
    /// <summary>Name and slug of the primary category (breadcrumb, canonical path).</summary>
    public required string Category { get; init; }
    public required string CategorySlug { get; init; }
    /// <summary>All categories the product appears in.</summary>
    public IReadOnlyList<string> CategorySlugs { get; init; } = [];
    /// <summary>Category slug to the product's order within that category (ProductCategory.Order, set by dragging in the panel).</summary>
    public IReadOnlyDictionary<string, int> CategoryOrders { get; init; } = new Dictionary<string, int>();
    /// <summary>VAT-included price of the default variant.</summary>
    public required decimal Price { get; init; }
    /// <summary>
    /// Lowest VAT-included price among active variants (the "from" price on a model card). Catalog fills it;
    /// if not set it is the default variant's price.
    /// </summary>
    public decimal LowestPrice { get => lowestPrice ?? Price; init => lowestPrice = value; }
    decimal? lowestPrice;
    public decimal VatRate { get; init; }
    public string Sku { get; init; } = "";
    /// <summary>Product code (manufacturer code, else the default variant's stock code), without the variant suffix ("-C").</summary>
    public string ProductCode { get; init; } = "";
    /// <summary>Manufacturer code, or null.</summary>
    public string? ManufacturerCode { get; init; }
    public IReadOnlyList<string> Images { get; init; } = [];
    /// <summary>Alt text of the images, in the same order as Images (Catalog.ImageAltText).</summary>
    public IReadOnlyList<string> AltTexts { get; init; } = [];
    /// <summary>1200 px JPEG of the cover for sharing (OG) and feeds if it comes from the media library, else empty.</summary>
    public string? ShareImage { get; init; }
    /// <summary>480 px WebP of the cover if it comes from the media library (model picker, card preview), else empty.</summary>
    public string? SmallCover { get; init; }
    public IReadOnlyList<string> Dimensions { get; init; } = [];
    /// <summary>Options when several enabled variants have no dimensions and differ by name (variant order), else empty.</summary>
    public IReadOnlyList<StorefrontOption> Options { get; init; } = [];
    public string Short { get; init; } = "";
    /// <summary>Description written in the panel (rich text, passed through HtmlCleaner before display). May be empty.</summary>
    public string? Description { get; init; }
    /// <summary>Values from the SEO tab; when empty, ProductSeo uses its automatic value.</summary>
    public string? MetaTitle { get; init; }
    public string? MetaDescription { get; init; }
    public SalesType SalesType { get; init; }
    public StockStatus StockStatus { get; init; }
    public int? DeadlineDay { get; init; }
    /// <summary>True when the product is made to order and has no withdrawal right (Product.WithdrawalException).</summary>
    public bool WithdrawalException { get; init; }
    public bool Temporary { get; init; }
    /// <summary>Selectable colors: only active colors of active swatch groups.</summary>
    public IReadOnlyList<StorefrontColorGroup> ColorGroups { get; init; } = [];
    /// <summary>Latest update of the product or its active variants (UTC).</summary>
    public DateTime Update { get; init; }

    public string Cover => Images.Count > 0 ? Images[0] : "/img/place-holder.svg";

    /// <summary>Small cover: the 480 px version if present, else the cover itself.</summary>
    public string Small => SmallCover ?? Cover;

    /// <summary>The name with its trailing product code removed (card title); the name itself if it does not end with the code.</summary>
    public string CodelessName => ManufacturerCodes.NameTrailingCodeAt(Name, ProductCode);

    /// <summary>Alt text of the cover (the product name if there is no image).</summary>
    public string CoverAlt => AltTexts.Count > 0 ? AltTexts[0] : Name;
}
