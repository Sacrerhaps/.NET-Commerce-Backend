namespace CommerceBackend.Web.Data;

// Data model rules:
// - Money is always stored VAT-inclusive (ProductVariant.GrossPrice + VatRate); net and VAT are derived via MoneyMath.
// - Dates are UTC. For display they are converted to local time with Shared.Clock.
// - Products are never hard-deleted; set Active=false instead.
// - There are no order, cart or payment tables. Users: Identity.cs.

/// <summary>Creation and update timestamps are filled automatically in CommerceDb.SaveChanges.</summary>
public interface ITimeStamped
{
    DateTime CreationDate { get; set; }
    DateTime UpdateDate { get; set; }
}

/// <summary>When one of these entities changes, the catalog cache used by the storefront is refreshed.</summary>
public interface ICatalogEntity;

public enum SalesType { Sales = 0, QuoteRequest = 1 }

public enum ShippingClass { ShipsByCourier = 0, FreightRequired = 1, OnlyQuote = 2 }

public enum StockStatus { InStock = 0, MadeToOrder = 1, SoldOut = 2 }

public enum RedirectSource { Manual = 0, LiveScan = 1, Wayback = 2, SearchConsole = 3, SlugChange = 4 }

public enum LegalTextType
{
    OnNotice = 0, DistanceContract = 1, DataProtection = 2, Cookie = 3, Refund = 4,
    UsageGuide = 5, WarrantyTerms = 6, DeliveryTerms = 7, MembershipAgreement = 8, Privacy = 9,
    CommercialMessageEmail = 10, CommercialMessageSms = 11, CommercialMessageCall = 12,
}

public sealed class Category : ITimeStamped, ICatalogEntity
{
    public int Id { get; set; }
    public required string Slug { get; set; }
    public required string Name { get; set; }
    public int? ParentId { get; set; }
    public Category? Parent { get; set; }
    /// <summary>Short intro text above the product list.</summary>
    public string? Login { get; set; }
    /// <summary>Guide text below the product list (rich text).</summary>
    public string? Description { get; set; }
    /// <summary>Category cover image (from the media library).</summary>
    public int? CoverMediaId { get; set; }
    public MediaFile? CoverMedia { get; set; }
    public int Order { get; set; }
    public bool Active { get; set; } = true;
    public string? MetaTitle { get; set; }
    public string? MetaDescription { get; set; }
    public DateTime CreationDate { get; set; }
    public DateTime UpdateDate { get; set; }

    public List<ProductCategory> Products { get; set; } = [];
}

public sealed class Product : ITimeStamped, ICatalogEntity
{
    public int Id { get; set; }
    public required string Slug { get; set; }
    public required string Name { get; set; }
    public string? Marka { get; set; }
    /// <summary>
    /// Manufacturer product code, e.g. "KIVA 01". May be empty (products added by hand in the panel); unique when set.
    /// Normalized to a single form on save via Shared.ManufacturerCodes. Price list imports (an external tool) match products by it.
    /// </summary>
    public string? ManufacturerCode { get; set; }
    public string? ShortDescription { get; set; }
    public string? Description { get; set; }

    public SalesType SalesType { get; set; }
    public ShippingClass ShippingClass { get; set; }

    /// <summary>Exempt from the right of withdrawal because the item is made to order. Unrelated to stock status; choosing a swatch color never sets it.</summary>
    public bool WithdrawalException { get; set; }
    public string? ExceptionJustification { get; set; }
    public int WarrantyDurationMonth { get; set; } = 24;

    public bool IsBundle { get; set; }
    public bool Active { get; set; } = true;
    /// <summary>Placeholder product used until the real catalog arrives.</summary>
    public bool Temporary { get; set; }

    public string? MetaTitle { get; set; }
    public string? MetaDescription { get; set; }
    public DateTime CreationDate { get; set; }
    public DateTime UpdateDate { get; set; }

    public List<ProductCategory> Categories { get; set; } = [];
    public List<ProductVariant> Variants { get; set; } = [];
    public List<ProductImage> Images { get; set; } = [];
    public List<ProductColorOption> ColorOptions { get; set; } = [];
    /// <summary>Parts of this product when it is a bundle.</summary>
    public List<BundlePart> Parts { get; set; } = [];
}

/// <summary>Many-to-many link between product and category. Every product has exactly one Primary category (breadcrumb and canonical path).</summary>
public sealed class ProductCategory : ICatalogEntity
{
    public int ProductId { get; set; }
    public Product Product { get; set; } = null!;
    public int CategoryId { get; set; }
    public Category Category { get; set; } = null!;
    public bool Primary { get; set; }
    /// <summary>
    /// Product order within the category (smaller first; 0 = not set). Ties fall back to the storefront's general order (by price),
    /// see Catalog.CategoryWithinSort. The product has no order of its own.
    /// </summary>
    public int Order { get; set; }
}

/// <summary>The sellable unit. A product with a single variant still has one default variant; the price lives only here.</summary>
public sealed class ProductVariant : ITimeStamped, ICatalogEntity
{
    public int Id { get; set; }
    public int ProductId { get; set; }
    public Product Product { get; set; } = null!;
    public required string Name { get; set; }
    public string? StockCode { get; set; }
    /// <summary>Dimension text, e.g. "240 × 100 × 75 cm".</summary>
    public string? Dimension { get; set; }

    /// <summary>VAT-inclusive unit sales price.</summary>
    public decimal GrossPrice { get; set; }
    /// <summary>As a percentage, e.g. 10 or 20.</summary>
    public decimal VatRate { get; set; }

    /// <summary>When null, quantity is not tracked (only StockStatus applies).</summary>
    public int? StockCount { get; set; }
    public StockStatus StockStatus { get; set; }
    public int? DeadlineDay { get; set; }
    public bool Active { get; set; } = true;
    public int Order { get; set; }
    public DateTime CreationDate { get; set; }
    public DateTime UpdateDate { get; set; }
}

public sealed class ProductImage : ICatalogEntity
{
    public int Id { get; set; }
    public int ProductId { get; set; }
    public Product Product { get; set; } = null!;
    /// <summary>
    /// Path relative to the site root, e.g. /media/product/x/1.webp. Kept in full even for images linked from media (keeps the storefront and imports consistent).
    /// </summary>
    public required string Path { get; set; }
    /// <summary>File in the media library (focus point and sizes come from it). Null for old path-only images.</summary>
    public int? MediaId { get; set; }
    public MediaFile? Media { get; set; }
    /// <summary>Alt text specific to this product; falls back to the media alt text, then to "{product name} {order}".</summary>
    public string? AltText { get; set; }
    public int Order { get; set; }
}

/// <summary>
/// A single file in the media library. Content-addressed: the same file is never stored twice, the existing record is reused;
/// generated sizes are named "{Hash}-{width}.webp". Never deleted from disk by the panel; a file marked Unused
/// is only removed from the library when an Admin moves it to the trash.
/// The upload date is CreationDate.
/// </summary>
public sealed class MediaFile : ITimeStamped, ICatalogEntity
{
    public int Id { get; set; }
    /// <summary>SHA-256 hash of the original file, 64 lowercase hex characters. Unique.</summary>
    public required string Hash { get; set; }
    /// <summary>Path of the original file relative to the media folder; sizes can be regenerated from it.</summary>
    public required string OriginalPath { get; set; }
    /// <summary>Name of the uploaded file (for search and display).</summary>
    public string? OriginalName { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    /// <summary>Size of the original file in bytes.</summary>
    public long Size { get; set; }
    /// <summary>Type of the original: image/jpeg | image/png | image/webp (verified by signature bytes).</summary>
    public required string Type { get; set; }
    /// <summary>Default alt text; a product image can override it with its own.</summary>
    public string? AltText { get; set; }
    /// <summary>Focus point, 0 to 1 (from the left); applied as object-position on the storefront. Defaults to the middle.</summary>
    public double FocusX { get; set; } = 0.5;
    /// <summary>Focus point, 0 to 1 (from the top).</summary>
    public double FocusY { get; set; } = 0.5;
    /// <summary>Uploader (OperationPerformer.Name: staff email or system:&lt;command&gt;).</summary>
    public string? Uploader { get; set; }
    /// <summary>Moved to the trash: hidden in the picker and the library. Files stay on disk.</summary>
    public bool Unused { get; set; }
    public DateTime CreationDate { get; set; }
    public DateTime UpdateDate { get; set; }
}

/// <summary>Swatch group: body finish, top, fabric, metal, glass and so on. Never deleted, only deactivated.</summary>
public sealed class ColorGroup : ITimeStamped, ICatalogEntity
{
    public int Id { get; set; }
    public required string Name { get; set; }
    public int Order { get; set; }
    public bool Active { get; set; } = true;
    public DateTime CreationDate { get; set; }
    public DateTime UpdateDate { get; set; }
    public List<Color> Colors { get; set; } = [];
}

/// <summary>Swatch color. Deactivated instead of deleted when in use; an inactive color cannot be chosen on the storefront.</summary>
public sealed class Color : ITimeStamped, ICatalogEntity
{
    public int Id { get; set; }
    public int ColorGroupId { get; set; }
    public ColorGroup ColorGroup { get; set; } = null!;
    public required string Name { get; set; }
    /// <summary>Manufacturer swatch code, e.g. "K-104". May be empty.</summary>
    public string? SwatchCode { get; set; }
    /// <summary>Hex color (#RRGGBB) or empty; patterned finishes use a sample image (MediaId / ImagePath) instead.</summary>
    public string? Code { get; set; }
    /// <summary>Path of the sample image (the media path if it was picked from media).</summary>
    public string? ImagePath { get; set; }
    /// <summary>Set when the sample image was picked from the media library.</summary>
    public int? MediaId { get; set; }
    public MediaFile? Media { get; set; }
    public int Order { get; set; }
    public bool Active { get; set; } = true;
    public DateTime CreationDate { get; set; }
    public DateTime UpdateDate { get; set; }
}

/// <summary>A color a product can be ordered in. PriceDifference is the price effect of the color, if any (VAT-inclusive, positive or negative).</summary>
public sealed class ProductColorOption : ICatalogEntity
{
    public int Id { get; set; }
    public int ProductId { get; set; }
    public Product Product { get; set; } = null!;
    public int ColorGroupId { get; set; }
    public ColorGroup ColorGroup { get; set; } = null!;
    public int ColorId { get; set; }
    public Color Color { get; set; } = null!;
    public bool Required { get; set; }
    public bool Default { get; set; }
    public decimal PriceDifference { get; set; }
}

/// <summary>
/// A part of a bundle. With Default=true the part is included in the bundle price; if the customer removes it, PriceEffect × Quantity is subtracted.
/// With Default=false it is optional; if added, PriceEffect × Quantity is added. Calculation: Shared.BundlePrice.
/// </summary>
public sealed class BundlePart : ICatalogEntity
{
    public int Id { get; set; }
    public int BundleProductId { get; set; }
    public Product BundleProduct { get; set; } = null!;
    public int PartProductId { get; set; }
    public Product PartProduct { get; set; } = null!;
    public int Quantity { get; set; } = 1;
    public bool Default { get; set; } = true;
    /// <summary>VAT-inclusive price effect per part.</summary>
    public decimal PriceEffect { get; set; }
    public int Order { get; set; }
}

/// <summary>When a slug changes, the old slug is stored here; /product/{old} redirects permanently to the new one.</summary>
public sealed class ProductSlugHistory
{
    public int Id { get; set; }
    public int ProductId { get; set; }
    public Product Product { get; set; } = null!;
    public required string OldSlug { get; set; }
    public DateTime Date { get; set; }
}

/// <summary>Map of old site addresses to their 301 targets. OldPath is stored normalized (Shared.PathNormalize).</summary>
public sealed class Redirect : ITimeStamped
{
    public int Id { get; set; }
    public required string OldPath { get; set; }
    /// <summary>Only for old addresses that differ by query string; otherwise an empty string.</summary>
    public string OldQuery { get; set; } = "";
    public required string NewPath { get; set; }
    public int Code { get; set; } = 301;
    public RedirectSource Source { get; set; }
    public bool Active { get; set; } = true;
    /// <summary>
    /// Note or justification written in the panel (an Admin who changes an approved mapping row must write a justification). Not used on the storefront.
    /// </summary>
    public string? Not { get; set; }
    public DateTime CreationDate { get; set; }
    public DateTime UpdateDate { get; set; }
}

/// <summary>
/// The value of a site setting. The key's meaning, type, validation, help text, empty behavior and role live in code
/// (Infrastructure/Content/SettingSchema.cs); only the value is stored here (single source). Stored as text in the invariant
/// culture (amount "30000.50", yes/no "true"/"false"); the storefront and legal text placeholders read it through SettingReader.
/// An empty value ("") means "not entered"; what happens then is defined by the schema's empty behavior. Rows are never deleted.
/// </summary>
public sealed class Setting : ITimeStamped
{
    public required string Key { get; set; }
    public string Value { get; set; } = "";
    public DateTime CreationDate { get; set; }
    public DateTime UpdateDate { get; set; }
}

/// <summary>
/// A versioned legal text. Old versions are never changed, a new one is added: the table
/// is append-only, updates and deletes are rejected in the data layer (CommerceDb.OnlyAppendAudit). Drafts live in a separate
/// table (LegalTextDraft); "Publish" adds a new row here.
/// </summary>
public sealed class LegalText
{
    public int Id { get; set; }
    public LegalTextType Type { get; set; }
    public int Version { get; set; }
    public required string Title { get; set; }
    public required string Content { get; set; }
    /// <summary>What changed in this version (shown in the version list in the panel).</summary>
    public string? VersionNote { get; set; }
    /// <summary>Effective time (UTC). May be in the future: until then the storefront shows the previous version.</summary>
    public DateTime EffectiveDate { get; set; }
    /// <summary>Publisher (OperationPerformer.Name); filled by the data layer on save.</summary>
    public string Performer { get; set; } = "";
    public DateTime CreationDate { get; set; }
}

// ---------------------------------------------------------------------------------------------------------------------
// Site content: pages, versions, menus, legal text drafts. Blog list info (SitePage.PublicationDate, Summary,
// CoverImage, Author) is stored on the page row.
// ---------------------------------------------------------------------------------------------------------------------

public enum PageType
{
    /// <summary>Single page; route "/".</summary>
    Home = 0,
    /// <summary>Fixed pages such as About and Contact (PageAddresses.FixedKeys): the route is in code, the content in the panel.</summary>
    Fixed = 1,
    /// <summary>"/{slug}"; when the slug changes the old address becomes a 301 redirect.</summary>
    Free = 2,
    /// <summary>A single-section page embedded into other pages through a "shared" section; it has no address of its own.</summary>
    Shared = 3,
    /// <summary>Blog post: "/blog/{slug}". Content is in sections; list info (publication date, summary, cover, author) is on the page row. When the slug changes the old address becomes a 301 redirect.</summary>
    Blog = 4,
}

public enum MenuPosition
{
    Parent = 0, Mobile = 1, Footer1 = 2, Footer2 = 3, Footer3 = 4,
    /// <summary>Legal links in the bottom info strip.</summary>
    Legal = 5,
}

public enum MenuTargetType
{
    /// <summary>Url field: a path within the site ("/products") or an http(s) address.</summary>
    Url = 0,
    /// <summary>TargetId = Category.Id; the item is hidden if the category is inactive or has no products on the storefront.</summary>
    Category = 1,
    /// <summary>TargetId = SitePage.Id; the item is hidden if the page is inactive or has no published version.</summary>
    SitePage = 2,
    /// <summary>TargetId = Product.Id; the item is hidden if the product is not on the storefront.</summary>
    Product = 3,
    /// <summary>TargetId = (int)LegalTextType.</summary>
    LegalText = 4,
    /// <summary>The first Quantity categories of the storefront in order (all if Quantity is empty); one item expands into many links.</summary>
    CategoriesAutomatic = 5,
    /// <summary>
    /// A title without a link (only in the Parent and Mobile menus, only at the top level): a group that opens the items below it. In the parent menu
    /// it becomes a dropdown panel with images, in the mobile menu a collapsible list; it is not rendered if it has no visible child item.
    /// </summary>
    Group = 6,
    /// <summary>Blog post list ("/blog"); the item is hidden if there is no visible post.</summary>
    Blog = 7,
}

public enum EmailStatus
{
    /// <summary>Queued, waiting to be sent.</summary>
    Pending = 0,
    Sent = 1,
    /// <summary>The last attempt failed; it will be retried at NextAttempt.</summary>
    Failed = 2,
    /// <summary>Out of attempts; it can be resent manually from the panel.</summary>
    SendFailed = 3,
}

/// <summary>
/// A page managed from the panel. Content lives in versions: PublishedVersionId is what the storefront shows, DraftVersionId is the
/// version being worked on; both are only pointers. "Publish" moves the pointer (the version row does not change).
/// A SitePage is never deleted, only deactivated. A blog post is also a page (PageType.Blog):
/// its list info (publication date, summary, cover, author) is on the page row like the title and address, and applies as soon as it is saved.
/// </summary>
public sealed class SitePage : ITimeStamped
{
    public int Id { get; set; }
    /// <summary>
    /// The key used in code: "home", the route name for fixed pages ("about"), the name the template calls for a shared section
    /// ("product-faq"). Unique; not editable in the panel.
    /// </summary>
    public required string Key { get; set; }
    public PageType Type { get; set; }
    /// <summary>"/{Slug}" for free pages, "/blog/{Slug}" for blog posts. Unique when set (two types cannot share the same name).</summary>
    public string? Slug { get; set; }
    /// <summary>Page name (panel list; the storefront title of fixed and free pages).</summary>
    public required string Title { get; set; }
    public string? MetaTitle { get; set; }
    public string? MetaDescription { get; set; }
    /// <summary>Share (og:image) image path; falls back to the share image in the site settings.</summary>
    public string? ShareImage { get; set; }
    public int? PublishedVersionId { get; set; }
    public PageVersion? PublishedVersion { get; set; }
    public int? DraftVersionId { get; set; }
    public PageVersion? DraftVersion { get; set; }
    public bool Active { get; set; } = true;
    /// <summary>Blog posts only: the publication time shown on the site and used for ordering (UTC). When empty, the time of first publish is written; if it is in the future, the post stays hidden until then.</summary>
    public DateTime? PublicationDate { get; set; }
    /// <summary>Blog posts only: the short text on the list card; also used as the search engine description when that is empty.</summary>
    public string? Summary { get; set; }
    /// <summary>Blog posts only: cover image path (from the media library); used on the list card and at the top of the post.</summary>
    public string? CoverImage { get; set; }
    /// <summary>Blog posts only: author name; the author row is hidden when empty.</summary>
    public string? Author { get; set; }
    public DateTime CreationDate { get; set; }
    public DateTime UpdateDate { get; set; }

    public List<PageVersion> Versions { get; set; } = [];
}

/// <summary>
/// One version of a page: the sections as JSON (format in Infrastructure/Content/SectionSchema.cs). Rows are only added, never updated or
/// deleted (the data layer rejects it). "Save draft" adds a new row; "Publish" and "Restore this version" change the pointers
/// on SitePage. Rows remain as history.
/// </summary>
public sealed class PageVersion
{
    public int Id { get; set; }
    public int PageId { get; set; }
    public SitePage SitePage { get; set; } = null!;
    /// <summary>Section list (JSON array). Fields that are not in the schema are stored as they are.</summary>
    public required string SectionsJson { get; set; }
    /// <summary>Section format the version was written in (SectionSchema.FormatVersion); section types carry their own version inside the section.</summary>
    public int SchemaVersion { get; set; }
    /// <summary>Version note ("campaign slide added").</summary>
    public string? Not { get; set; }
    /// <summary>Who saved it (OperationPerformer.Name); filled by the data layer on save.</summary>
    public string Performer { get; set; } = "";
    /// <summary>Time of the record (UTC); filled by the data layer.</summary>
    public DateTime Date { get; set; }
}

/// <summary>A menu: one per position. Items nest at most two levels.</summary>
public sealed class Menu : ITimeStamped
{
    public int Id { get; set; }
    /// <summary>Unique.</summary>
    public MenuPosition Position { get; set; }
    /// <summary>Title of the footer column ("Products"); not used in the parent and mobile menus. The title is hidden when empty.</summary>
    public string? Title { get; set; }
    public DateTime CreationDate { get; set; }
    public DateTime UpdateDate { get; set; }
    public List<MenuItem> Items { get; set; } = [];
}

/// <summary>
/// A menu item (child row, can be deleted). With ParentId set it is second level; a third level
/// is rejected in the panel. An item whose target is inactive is hidden on the storefront.
/// </summary>
public sealed class MenuItem
{
    public int Id { get; set; }
    public int MenuId { get; set; }
    public Menu Menu { get; set; } = null!;
    public int? ParentId { get; set; }
    public MenuItem? Parent { get; set; }
    /// <summary>Visible label. For CategoriesAutomatic items it is shown only in the panel (the links carry the category name).</summary>
    public required string Label { get; set; }
    public MenuTargetType TargetType { get; set; }
    /// <summary>Category, page or product id, or legal text type (depending on MenuTargetType).</summary>
    public int? TargetId { get; set; }
    /// <summary>The address when TargetType = Url.</summary>
    public string? Url { get; set; }
    /// <summary>CategoriesAutomatic: how many categories (all when empty).</summary>
    public int? Quantity { get; set; }
    public int Order { get; set; }
    public bool Active { get; set; } = true;
    public bool NewTab { get; set; }
}

/// <summary>
/// The new version of a legal text being prepared, one draft per type. "Prepare new version" copies the current text
/// here; "Publish" adds a new row to LegalText and deletes the draft.
/// Placeholders are available in the draft ({CompanyLegalName}, {Address}, {ShippingFee}…).
/// </summary>
public sealed class LegalTextDraft : ITimeStamped
{
    public int Id { get; set; }
    /// <summary>Unique: a single draft per type.</summary>
    public LegalTextType Type { get; set; }
    public required string Title { get; set; }
    public required string Content { get; set; }
    public string? VersionNote { get; set; }
    /// <summary>Planned effective time (UTC); the publication time when empty.</summary>
    public DateTime? EffectiveDate { get; set; }
    /// <summary>Number of the current version the draft was copied from (for the difference view); null for a first version.</summary>
    public int? BasicVersion { get; set; }
    /// <summary>Last person to save (OperationPerformer.Name); filled by the data layer on save.</summary>
    public string Performer { get; set; } = "";
    public DateTime CreationDate { get; set; }
    public DateTime UpdateDate { get; set; }
}

/// <summary>
/// A 404 address. The path is stored normalized (RedirectKey.Path) and is unique; when the same address is requested again Number
/// increases. Bot requests such as .php, wp-* and .env are not recorded, and recording is rate-limited per IP. The panel's
/// "Ignore" removes it from the list (the row is not deleted). IPs are not stored; rows are deleted 30 days after LastSeen.
/// </summary>
public sealed class NotFoundAddress
{
    public int Id { get; set; }
    public required string Path { get; set; }
    public int Number { get; set; }
    public DateTime FirstSeen { get; set; }
    public DateTime LastSeen { get; set; }
    /// <summary>Referer of the last request (path and host only; the query string is dropped).</summary>
    public string? LastSource { get; set; }
    public bool Ignore { get; set; }
}

/// <summary>
/// Outgoing email queue. OutgoingEmail.Enqueue writes to it (in the same SaveChanges as the operation that caused it); sending and
/// retrying are done by the background EmailSender. The body is read-only. The one exception is personal data: when a request is deleted or its
/// retention period ends, subject, body and reply address are cleared on that request's rows (RequestRecord). Finished rows are deleted
/// after 30 days (EmailRetention).
/// </summary>
public sealed class EmailQueue
{
    public long Id { get; set; }
    /// <summary>A single recipient (with several recipients each gets a separate row).</summary>
    public required string Recipient { get; set; }
    public required string Subject { get; set; }
    public required string Body { get; set; }
    /// <summary>Type of the email, e.g. "iban-changed", "request-notification".</summary>
    public required string Type { get; set; }
    /// <summary>Related record, e.g. "Setting:Iban" or "Request:42".</summary>
    public string? RelatedEntity { get; set; }
    /// <summary>Reply address (Reply-To): for a request notification, the requester's email, so that "Reply" writes to them.</summary>
    public string? ReplyAddress { get; set; }
    public EmailStatus Status { get; set; }
    public int Attempt { get; set; }
    public string? LastError { get; set; }
    /// <summary>Time it was queued (UTC).</summary>
    public DateTime Time { get; set; }
    public DateTime? NextAttempt { get; set; }
    public DateTime? SendingTime { get; set; }
}

public enum RequestType
{
    /// <summary>Contact form or the message side of the contact card.</summary>
    Contact = 0,
    /// <summary>The corporate quote side of the contact card.</summary>
    Quote = 1,
}

public enum RequestStatus { New = 0, Read = 1, Replied = 2 }

/// <summary>
/// An incoming request from the site's forms. The request is written first; the notification email is queued in the same database
/// transaction (recipient: Settings, Notification recipients, QuoteNotificationEmail; if empty the request stays in the panel only). When the retention period
/// (Request:RetentionDay) ends, personal fields are cleared (RequestRetention).
/// </summary>
public sealed class Request : ITimeStamped
{
    public int Id { get; set; }
    public RequestType Type { get; set; }
    public RequestStatus Status { get; set; }
    public required string Name { get; set; }
    public string? Phone { get; set; }
    public string? Email { get; set; }
    public string? Company { get; set; }
    /// <summary>"Products and quantity" in a quote request (free text).</summary>
    public string? Products { get; set; }
    public string? Message { get; set; }
    /// <summary>Path within the site of the page the form was sent from.</summary>
    public string? PageAddress { get; set; }
    /// <summary>Keyed hash of the sender's IP (RequestProtection.IpSummary); the IP itself is not stored.</summary>
    public string? IpSummary { get; set; }
    /// <summary>Time (UTC) when personal fields were cleared because the retention period ended.</summary>
    public DateTime? Anonymization { get; set; }
    /// <summary>Time the request arrived (UTC).</summary>
    public DateTime CreationDate { get; set; }
    public DateTime UpdateDate { get; set; }
}
