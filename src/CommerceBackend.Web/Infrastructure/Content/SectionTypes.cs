using System.Globalization;
using System.Text.Json.Nodes;
using CommerceBackend.Web.Data;

namespace CommerceBackend.Web.Infrastructure.Content;

/// <summary>
/// The section types of the site. Home page types: cover_slide, category_banner, product_storefront, reference_banner, shared
/// (embeds a shared section page). Fixed and free page types: page_entry, text, image_text, gallery, features, faq, cta,
/// downloads, contact_box, form, contact_card, gap. Blog posts use text, image_text, gallery, features, faq, cta, gap and shared;
/// related_products is only for blog posts.
/// To add a type:
///   1. Add a SectionType here (fields: type, required, limit, help, empty behavior; allowed page types; view settings).
///   2. Add Pages/Shared/Sections/_{key}.cshtml in the storefront: the model is StorefrontSection; read fields with
///      StorefrontSection.Text/Rows and add @Model.Classes to the root element. The empty behavior must match the Empty text in the schema.
///   3. If the schema changes, raise SchemaVersion and add a converter from the old version to Converters; unknown fields are left alone.
///   4. Add tests to SectionSchemaTests and update the page edit guide.
/// </summary>
public static class SectionTypes
{
    static readonly IReadOnlySet<PageType> PageInside = new HashSet<PageType> { PageType.Home, PageType.Fixed, PageType.Free };
    static readonly IReadOnlySet<PageType> AltPage = new HashSet<PageType> { PageType.Fixed, PageType.Free };
    static readonly IReadOnlySet<PageType> EveryPlace = new HashSet<PageType> { PageType.Home, PageType.Fixed, PageType.Free, PageType.Shared };
    static readonly IReadOnlySet<PageType> EveryPlaceAndPost = new HashSet<PageType> { PageType.Home, PageType.Fixed, PageType.Free, PageType.Shared, PageType.Blog };
    static readonly IReadOnlySet<PageType> PageInsideAndPost = new HashSet<PageType> { PageType.Home, PageType.Fixed, PageType.Free, PageType.Blog };
    static readonly IReadOnlySet<PageType> OnlyPost = new HashSet<PageType> { PageType.Blog };

    static readonly CultureInfo Tr = CultureInfo.GetCultureInfo("tr-TR");

    public const string CoverSlide = "cover_slide";
    public const string CategoryBanner = "category_banner";
    public const string ProductStorefront = "product_storefront";
    public const string ReferenceBanner = "reference_banner";
    public const string Shared = "shared";
    public const string PageEntry = "page_entry";
    public const string Text = "text";
    public const string ImageText = "image_text";
    public const string Gallery = "gallery";
    public const string Features = "features";
    public const string Faq = "faq";
    public const string Cta = "cta";
    public const string Downloads = "downloads";
    public const string ContactBox = "contact_box";
    public const string Form = "form";
    public const string ContactCard = "contact_card";
    public const string Gap = "gap";
    public const string RelatedProducts = "related_products";

    /// <summary>Placeholder of the cover search box when the field is left empty.</summary>
    public const string CoverSearchPlacePlaceholder = "Search for a product, category or code";

    /// <summary>Title of the priority group in the category banner when left empty.</summary>
    public const string PriorityCategoryTitle = "Priority categories";

    /// <summary>Title of the remaining categories in the category banner when left empty.</summary>
    public const string AllCategoryTitle = "All categories";

    /// <summary>Title of the "Related products" section when left empty.</summary>
    public const string RelatedProductsTitle = "Related products";

    public static readonly SectionType CoverSlideType = new(CoverSlide, "Cover slides",
        "A full-width image with a title at the top of the page; several slides change in turn. A product search box sits at the top center.")
    {
        AllowedPages = PageInside,
        MaxPerPage = 1,
        Anchor = "hero",
        // Version 2 added the search box: on old covers the box starts open.
        SchemaVersion = 2,
        Converters = new Dictionary<int, Action<JsonObject>>
        {
            [1] = a => a["search"] ??= true,
        },
        Fields =
        [
            new("transitionDuration", "Transition duration (second)", FieldType.Number)
            {
                Required = true, Min = 3, Max = 30, Decimal = 1, Start = "6,2",
                Help = "How many seconds each slide stays, for example 6,2.", Empty = "Cannot be saved.",
            },
            new("search", "Search box", FieldType.YesNo)
            {
                Start = "true",
                Help = "A product search box at the top center of the image: it searches by product name, category or code (for example ARCH 03), with an optional category selector next to it.",
                Empty = "When unchecked, the search box is not shown.",
            },
            new("searchPlaceHolder", "Search box placeholder", FieldType.Text)
            {
                MaxLength = 60, Help = "Faded text shown inside the empty box.", Empty = $"\"{CoverSearchPlacePlaceholder}\" is written.",
            },
            new("slides", "Slides", FieldType.Rows)
            {
                Required = true, MaxItems = 6, Help = "Shown in order; the first slide is visible when the page opens.", Empty = "Cannot be saved.",
                RowFields =
                [
                    new("image", "Image", FieldType.Image)
                    {
                        Required = true, Help = "Landscape, at least 1920 px wide. The focus point is chosen on the Media screen.", Empty = "Cannot be saved.",
                    },
                    new("imageAlt", "Image alt text", FieldType.Text)
                    {
                        MaxLength = 160, Help = "A short description for visitors who cannot see the image.", Empty = "The image has no name for screen readers.",
                    },
                    new("placement", "Text position", FieldType.Selection)
                    {
                        Required = true, Options = [new("left", "Left"), new("middle", "Center"), new("right", "Right")],
                        Help = "Which side of the image the title, text and button sit on (Left: lower left corner).", Empty = "Cannot be saved.",
                    },
                    new("parentLabel", "Parent label", FieldType.Text) { MaxLength = 60, Help = "The small line above the title.", Empty = "The parent label line is not shown." },
                    new("altLabel", "Note next to the parent label", FieldType.Text) { MaxLength = 60, Help = "A note separated from the parent label by \"·\".", Empty = "The note is not shown." },
                    new("row1", "Title: line 1", FieldType.Text) { Required = true, MaxLength = 40, Empty = "Cannot be saved." },
                    new("row2", "Title: line 2", FieldType.Text) { MaxLength = 40, Empty = "The line is not shown." },
                    new("row3", "Title: line 3 (highlighted)", FieldType.Text) { MaxLength = 40, Help = "Shown in color and italic.", Empty = "The line is not shown." },
                    new("text", "Text", FieldType.LongText) { MaxLength = 300, Empty = "The text is not shown." },
                    new("buttonText", "Button text", FieldType.Text) { MaxLength = 40, Empty = "The button is not shown." },
                    new("buttonLink", "Button address", FieldType.Url)
                    {
                        Required = true, ConditionField = "buttonText", ConditionValues = ["*"],
                        Help = "A path inside the site (/products) or a full address.", Empty = "Cannot be saved while there is button text.",
                    },
                ],
            },
        ],
        Summary = a => $"{Quantity(a["slides"])} slides · {NumberText(a["transitionDuration"])} seconds",
    };

    public static readonly SectionType CategoryBannerType = new(CategoryBanner, "Category banner",
        "Links to categories with round images; optional priority categories sit in a separate row at the start of the band.")
    {
        AllowedPages = PageInside,
        Anchor = "categories",
        View = [ViewSetting.Background, ViewSetting.Gap],
        // Version 2 added the priority categories group (priority, priorityTitle, allTitle). They are optional and the band renders
        // as before when they are empty, so there is nothing to convert in old sections; only the version number moves up.
        SchemaVersion = 2,
        Converters = new Dictionary<int, Action<JsonObject>>
        {
            [1] = _ => { },
        },
        Fields =
        [
            new("parentLabel", "Parent label", FieldType.Text) { MaxLength = 60, Empty = "The parent label is not shown." },
            new("title", "Title", FieldType.Text) { MaxLength = 120, Empty = "The title is not shown." },
            new("source", "Categories", FieldType.Selection)
            {
                Required = true, Options = [new("all", "All categories (in storefront order)"), new("selected", "Categories I choose")],
                Help = "Storefront order: categories that have products. A category with no products, or an inactive one, is never shown.", Empty = "Cannot be saved.",
            },
            new("categories", "Selected categories", FieldType.Categories)
            {
                Required = true, ConditionField = "source", ConditionValues = ["selected"], MaxItems = 30,
                Help = "Shown in the order you give here.", Empty = "Cannot be saved while \"Categories I choose\" is selected.",
            },
            new("priority", "Priority categories", FieldType.Categories)
            {
                MaxItems = 8,
                Help = "Shown in a separate row at the start of the band, in the order you give; a category also in the selection above is shown once. A category with no products, or an inactive one, is not shown.",
                Empty = "No priority row; all categories stay in a single group.",
            },
            new("priorityTitle", "Priority categories title", FieldType.Text)
            {
                MaxLength = 60, Help = "The small title above the priority row.", Empty = $"\"{PriorityCategoryTitle}\" is written.",
            },
            new("allTitle", "Remaining categories title", FieldType.Text)
            {
                MaxLength = 60, Help = "Title of the remaining categories below the priority row; shown only when priority categories are selected.",
                Empty = $"\"{AllCategoryTitle}\" is written.",
            },
        ],
        Summary = a => SectionSchema.Text(a["source"]) == "selected" ? $"{Quantity(a["categories"])} categories" : "All categories",
    };

    public static readonly SectionType ProductStorefrontType = new(ProductStorefront, "Product storefront",
        "Product cards: each of the first categories in its own block, the first products of one category, or hand-picked products.")
    {
        AllowedPages = PageInside,
        Anchor = "products",
        View = [ViewSetting.Background, ViewSetting.Gap],
        Fields =
        [
            new("source", "Where products come from", FieldType.Selection)
            {
                Required = true,
                Options = [new("categories", "First categories, each in its own block"), new("category", "First products of one category"), new("manual", "Products I pick by hand")],
                Help = "Category order is the storefront category order; product order is the order inside the category (Categories screen).", Empty = "Cannot be saved.",
            },
            new("categoryCount", "How many categories", FieldType.Number)
            {
                Required = true, ConditionField = "source", ConditionValues = ["categories"], Min = 1, Max = 6, Start = "3",
                Help = "Each category becomes its own block with its own name.", Empty = "Cannot be saved while \"First categories\" is selected.",
            },
            new("category", "Category", FieldType.Category)
            {
                Required = true, ConditionField = "source", ConditionValues = ["category"], Empty = "Cannot be saved while \"First products of one category\" is selected.",
            },
            new("products", "Products", FieldType.Products)
            {
                Required = true, ConditionField = "source", ConditionValues = ["manual"], MaxItems = 20,
                Help = "Shown in the order you give here; a missing product is skipped on the storefront.", Empty = "Cannot be saved while \"Products I pick by hand\" is selected.",
            },
            new("parentLabel", "Parent label", FieldType.Text)
            {
                MaxLength = 60, Help = "Used with a single block (one category or a manual selection); with the first categories each block carries the category name.",
                Empty = "With a category source the category name is written; with a manual selection the parent label is not shown.",
            },
            new("title", "Title", FieldType.Text)
            {
                MaxLength = 120, Help = "Used with a single block; with the first categories each block carries the category name.",
                Empty = "With a category source the category name is written; with a manual selection the title is not shown.",
            },
            new("productCount", "Products per block", FieldType.Number) { Required = true, Min = 1, Max = 20, Start = "5", Empty = "Cannot be saved." },
            new("allSeeText", "\"See all\" text", FieldType.Text)
            {
                MaxLength = 40, Help = "The button next to the block title; with a category source it goes to the category page.", Empty = "The button is not shown.",
            },
            new("allSeeLink", "\"See all\" address (manual selection)", FieldType.Url)
            {
                Help = "Used only with a manual selection.", Empty = "With a manual selection the button is not shown.",
            },
            new("altButtonText", "Bottom button text", FieldType.Text) { MaxLength = 40, Help = "A centered button below the blocks.", Empty = "The bottom button is not shown." },
            new("altButtonLink", "Bottom button address", FieldType.Url)
            {
                Required = true, ConditionField = "altButtonText", ConditionValues = ["*"], Empty = "Cannot be saved while there is bottom button text.",
            },
        ],
        Summary = a => SectionSchema.Text(a["source"]) switch
        {
            "categories" => $"First {NumberText(a["categoryCount"])} categories · {NumberText(a["productCount"])} products",
            "category" => $"One category · {NumberText(a["productCount"])} products",
            _ => $"{Quantity(a["products"])} selected products",
        },
    };

    public static readonly SectionType ReferenceBannerType = new(ReferenceBanner, "Trust and reference banner",
        "Trust lines (shipping, warranty, delivery) and a scrolling strip of reference logos.")
    {
        AllowedPages = EveryPlace,
        View = [ViewSetting.Gap],
        Fields =
        [
            new("signals", "Trust lines", FieldType.Rows)
            {
                MaxItems = 4, Help = "Write a placeholder instead of a number, for example \"Free shipping over {FreeShippingThreshold}\".",
                Empty = "The trust lines are not shown.",
                RowFields =
                [
                    new("icon", "Icon", FieldType.Selection)
                    {
                        Required = true,
                        Options = [new("shipping", "Delivery truck"), new("shield", "Shield (warranty)"), new("lightning", "Lightning (speed)"), new("dealer", "Store")],
                        Empty = "Cannot be saved.",
                    },
                    new("title", "Title", FieldType.Text) { Required = true, MaxLength = 60, Empty = "Cannot be saved." },
                    new("text", "Second line", FieldType.Text)
                    {
                        MaxLength = 120, Empty = "The second line is not shown. If a placeholder in it is empty, the whole line is hidden.",
                    },
                    new("connection", "Link", FieldType.Url)
                    {
                        Help = "The address to open when the line is clicked, for example /contact.",
                        Empty = "The line is shown without a link.",
                    },
                ],
            },
            new("logos", "Reference logos", FieldType.Rows)
            {
                MaxItems = 20, Help = "The strip scrolls continuously; logos are repeated to fill it.", Empty = "The logo strip is not shown.",
                RowFields =
                [
                    new("image", "Logo", FieldType.Image) { Required = true, Help = "A PNG or SVG with a transparent background.", Empty = "Cannot be saved." },
                    new("name", "Company name", FieldType.Text) { Required = true, MaxLength = 80, Help = "Screen readers read this name.", Empty = "Cannot be saved." },
                    new("connection", "Link", FieldType.Url) { Help = "The company website or reference page.", Empty = "The logo is shown without a link." },
                ],
            },
        ],
        Summary = a => $"{Quantity(a["signals"])} trust lines · {Quantity(a["logos"])} logos",
    };

    public static readonly SectionType SharedType = new(Shared, "Shared section",
        "Embeds the section from a shared section page here; when the shared section changes, every page that uses it is updated.")
    {
        AllowedPages = PageInsideAndPost,
        Fields =
        [
            new("page", "Shared section", FieldType.SharedPage)
            {
                Required = true, Help = "One of the pages of type \"Shared section\" on the Pages screen.", Empty = "Cannot be saved.",
            },
        ],
        Summary = a => "Shared: " + (SectionSchema.Text(a["page"]) ?? "—"),
    };

    // --- Sections of fixed and free pages: text, image, gallery, FAQ, call to action, contact --------------------------

    public static readonly SectionType PageEntryType = new(PageEntry, "Page intro",
        "A short intro sentence under the page title and the search engine visibility of the page. At most one per page.")
    {
        AllowedPages = AltPage,
        MaxPerPage = 1,
        Fields =
        [
            new("text", "Intro sentence", FieldType.LongText)
            {
                MaxLength = 300, Help = "Shown centered right under the page title.", Empty = "The intro sentence is not shown.",
            },
            new("directory", "Show in search engines", FieldType.Selection)
            {
                Required = true, Options = [new("yes", "Yes, show in search results"), new("no", "No, keep it hidden")],
                Help = "Leave this on No until the page is ready.", Empty = "Cannot be saved.",
            },
        ],
        Summary = a => SectionSchema.Text(a["directory"]) == "no" ? "Hidden from search engines" : "Visible to search engines",
    };

    public static readonly SectionType TextType = new(Text, "Text",
        "Parent label, title and formatted text.")
    {
        AllowedPages = EveryPlaceAndPost,
        View = [ViewSetting.Background, ViewSetting.Gap, ViewSetting.Width, ViewSetting.Alignment],
        Fields =
        [
            new("parentLabel", "Parent label", FieldType.Text) { MaxLength = 60, Help = "The small line above the title.", Empty = "The parent label is not shown." },
            new("title", "Title", FieldType.Text) { MaxLength = 120, Empty = "The title is not shown." },
            new("content", "Text", FieldType.RichText)
            {
                Required = true, Help = "Bold, bulleted lists, subheadings and links are available. Write a placeholder instead of a number, for example {FreeShippingThreshold}.",
                Empty = "Cannot be saved.",
            },
        ],
        Summary = a => SectionSchema.Text(a["title"]) is { Length: > 0 } b ? b : "Text without a title",
    };

    public static readonly SectionType ImageTextType = new(ImageText, "Image and text",
        "An image with a title, text and an optional button next to it.")
    {
        AllowedPages = EveryPlaceAndPost,
        View = [ViewSetting.Background, ViewSetting.Gap],
        Fields =
        [
            new("image", "Image", FieldType.Image)
            {
                Required = true, ImageWidth = 1440, Help = "Pick it from the media library. The focus point is chosen on the Media screen.", Empty = "Cannot be saved.",
            },
            new("imageAlt", "Image alt text", FieldType.Text) { MaxLength = 160, Help = "A short description for visitors who cannot see the image.", Empty = "The image has no name for screen readers." },
            new("place", "Image position", FieldType.Selection)
            {
                Required = true, Options = [new("left", "Left"), new("right", "Right")], Help = "On a narrow screen the image is always above the text.", Empty = "Cannot be saved.",
            },
            new("parentLabel", "Parent label", FieldType.Text) { MaxLength = 60, Empty = "The parent label is not shown." },
            new("title", "Title", FieldType.Text) { MaxLength = 120, Empty = "The title is not shown." },
            new("content", "Text", FieldType.RichText) { Empty = "The text is not shown." },
            new("buttonText", "Button text", FieldType.Text) { MaxLength = 40, Empty = "The button is not shown." },
            new("buttonLink", "Button address", FieldType.Url)
            {
                Required = true, ConditionField = "buttonText", ConditionValues = ["*"], Empty = "Button text varken unsavable.",
            },
        ],
        Summary = a => SectionSchema.Text(a["title"]) is { Length: > 0 } b ? b : "Image and text",
    };

    public static readonly SectionType GalleryType = new(Gallery, "Gallery",
        "A grid of images; clicking an image opens it full screen.")
    {
        AllowedPages = EveryPlaceAndPost,
        View = [ViewSetting.Background, ViewSetting.Gap],
        Fields =
        [
            new("title", "Title", FieldType.Text) { MaxLength = 120, Empty = "The title is not shown." },
            new("ratio", "Image ratio", FieldType.Selection)
            {
                Required = true, Options = [new("4-3", "4:3"), new("3-2", "3:2"), new("square", "Square")],
                Help = "Images are cropped to this ratio (the focus point is kept); full screen shows them uncropped.", Empty = "Cannot be saved.",
            },
            new("column", "Column count", FieldType.Number)
            {
                Required = true, Min = 2, Max = 4, Start = "3", Help = "How many images sit side by side on a wide screen. On a phone the column count drops automatically.", Empty = "Cannot be saved.",
            },
            new("images", "Images", FieldType.Rows)
            {
                Required = true, MaxItems = 24, Help = "Shown in the order you give here.", Empty = "Cannot be saved.",
                RowFields =
                [
                    new("image", "Image", FieldType.Image) { Required = true, ImageWidth = 1440, Empty = "Cannot be saved." },
                    new("altText", "Alt text", FieldType.Text) { MaxLength = 160, Help = "Also shown as the caption in full screen.", Empty = "The image has no name for screen readers." },
                ],
            },
        ],
        Summary = a => $"{Quantity(a["images"])} images · {NumberText(a["column"])} columns",
    };

    public static readonly SectionType FeaturesType = new(Features, "Features",
        "Cards with a title and a short text (for example reasons to choose a product).")
    {
        AllowedPages = EveryPlaceAndPost,
        View = [ViewSetting.Background, ViewSetting.Gap],
        Fields =
        [
            new("parentLabel", "Parent label", FieldType.Text) { MaxLength = 60, Empty = "The parent label is not shown." },
            new("title", "Title", FieldType.Text) { MaxLength = 120, Empty = "The title is not shown." },
            new("items", "Cards", FieldType.Rows)
            {
                Required = true, MaxItems = 6, Help = "Write a placeholder instead of a number, for example {FreeShippingThreshold}.", Empty = "Cannot be saved.",
                RowFields =
                [
                    new("title", "Card title", FieldType.Text) { Required = true, MaxLength = 60, Empty = "Cannot be saved." },
                    new("text", "Card text", FieldType.LongText) { MaxLength = 300, Empty = "The card text is not shown. If a placeholder in it is empty, the whole card is hidden." },
                ],
            },
        ],
        Summary = a => $"{Quantity(a["items"])} cards",
    };

    public static readonly SectionType FaqType = new(Faq, "Frequently asked questions",
        "A list of questions and answers.")
    {
        AllowedPages = EveryPlaceAndPost,
        View = [ViewSetting.Background, ViewSetting.Gap, ViewSetting.Width],
        Fields =
        [
            new("title", "Title", FieldType.Text) { MaxLength = 120, Empty = "The title is not shown." },
            new("questions", "Questions", FieldType.Rows)
            {
                Required = true, MaxItems = 30, Help = "Shown in the order you give here. Write a placeholder instead of a number.", Empty = "Cannot be saved.",
                RowFields =
                [
                    new("question", "Question", FieldType.Text) { Required = true, MaxLength = 200, Empty = "Cannot be saved." },
                    new("answer", "Answer", FieldType.LongText) { Required = true, MaxLength = 1500, Empty = "Cannot be saved. If a placeholder in it is empty, the whole question is hidden." },
                ],
            },
        ],
        Summary = a => $"{Quantity(a["questions"])} questions",
    };

    public static readonly SectionType CtaType = new(Cta, "Call to action",
        "A button, optionally in a framed box together with a title and text.")
    {
        AllowedPages = EveryPlaceAndPost,
        View = [ViewSetting.Gap],
        Fields =
        [
            new("title", "Title", FieldType.Text) { MaxLength = 120, Help = "When the title and text are empty, only the button is shown.", Empty = "The title is not shown." },
            new("text", "Text", FieldType.LongText) { MaxLength = 300, Empty = "The text is not shown." },
            new("buttonText", "Button text", FieldType.Text) { Required = true, MaxLength = 40, Empty = "Cannot be saved." },
            new("buttonLink", "Button address", FieldType.Url) { Required = true, Help = "A path inside the site (/products) or a full address.", Empty = "Cannot be saved." },
        ],
        Summary = a => SectionSchema.Text(a["buttonText"]) is { Length: > 0 } y ? "Button: " + y : "Call to action",
    };

    public static readonly SectionType DownloadsType = new(Downloads, "Downloadable files",
        "PDFs such as a catalog, swatch card or manual: cover, name, short text, file size and a download button. Files are uploaded here.")
    {
        AllowedPages = EveryPlace,
        View = [ViewSetting.Background, ViewSetting.Gap],
        Fields =
        [
            new("title", "Title", FieldType.Text) { MaxLength = 120, Empty = "The title is not shown." },
            new("files", "Files", FieldType.Rows)
            {
                Required = true, MaxItems = 12, Help = "Shown in the order you give here.", Empty = "Cannot be saved.",
                RowFields =
                [
                    new("name", "File name", FieldType.Text) { Required = true, MaxLength = 80, Help = "For example Office Chairs and Sofas 2026.", Empty = "Cannot be saved." },
                    new("text", "Short description", FieldType.LongText) { MaxLength = 240, Empty = "The description is not shown." },
                    new("file", "PDF", FieldType.Document)
                    {
                        Required = true, Help = "When a new catalog arrives, upload the new PDF and publish the page; the old file stays in earlier versions.", Empty = "Cannot be saved.",
                    },
                    new("cover", "Cover image", FieldType.Image)
                    {
                        ImageWidth = 960, Help = "The cover page of the PDF; upload it to the Media screen first.", Empty = "A PDF icon is shown instead of the cover.",
                    },
                    new("page", "Page count", FieldType.Number) { Min = 1, Max = 2000, Help = "The file size is written automatically.", Empty = "The page count is not shown." },
                ],
            },
        ],
        Summary = a => $"{Quantity(a["files"])} files",
    };

    public static readonly SectionType ContactBoxType = new(ContactBox, "Contact info",
        "Company legal name, address, phone, email, working hours, directions and social accounts. The details come from the Settings screen and are not typed here.")
    {
        AllowedPages = EveryPlace,
        View = [ViewSetting.Background, ViewSetting.Gap],
        Fields =
        [
            new("title", "Title", FieldType.Text)
            {
                MaxLength = 120, Help = "The values are changed on the Settings contact and legal details screen and look the same everywhere on the site.",
                Empty = "The title is not shown. If no contact details are filled in under Settings, this section is not shown.",
            },
        ],
        Summary = _ => "Settings: contact and legal details",
    };

    public static readonly SectionType FormType = new(Form, "Contact form",
        "The visitor enters a name, phone or email, and a message. The message is saved on the Incoming requests screen and emailed to the addresses under Settings, notification recipients.")
    {
        AllowedPages = EveryPlace,
        View = [ViewSetting.Background, ViewSetting.Gap],
        Fields =
        [
            new("title", "Title", FieldType.Text) { MaxLength = 120, Empty = "The title is not shown." },
            new("description", "Description", FieldType.LongText) { MaxLength = 300, Empty = "The description is not shown." },
            new("buttonText", "Send button text", FieldType.Text) { Required = true, MaxLength = 40, Empty = "Cannot be saved." },
        ],
        Summary = a => SectionSchema.Text(a["title"]) is { Length: > 0 } b ? b : "Contact form",
    };

    public static readonly SectionType ContactCardType = new(ContactCard, "Contact card",
        "A two-sided sliding card: a message form and a corporate quote form (both are saved on the Incoming requests screen and emailed to the notification recipients). Below the card, the address, phone, email and working hours from Settings are shown in one line.")
    {
        AllowedPages = AltPage,
        MaxPerPage = 1,
        View = [ViewSetting.Gap],
        Fields =
        [
            new("title", "Message form: title", FieldType.Text) { MaxLength = 120, Empty = "The title is not shown." },
            new("description", "Message form: description", FieldType.LongText)
            {
                MaxLength = 400, Help = "Shown in small print under the title; put the data processing note here too.", Empty = "The description is not shown.",
            },
            new("buttonText", "Message form: send button text", FieldType.Text)
            {
                Required = true, MaxLength = 40, Help = "A sent message is saved on the Incoming requests screen; the email recipients are on the Settings notification recipients screen.", Empty = "Cannot be saved.",
            },
            new("quoteTitle", "Overlay panel: title", FieldType.Text)
            {
                MaxLength = 120, Help = "A call shown in the dark panel on the right of the card (for example bulk orders or a corporate quote). When empty, the quote side and the panel are not drawn.",
                Empty = "The corporate quote side and the overlay panel are not shown; the card has only the message form.",
            },
            new("quoteText", "Overlay panel: text", FieldType.LongText) { MaxLength = 300, Empty = "The text is not shown." },
            new("quoteButton", "Overlay panel: quote button text", FieldType.Text)
            {
                Required = true, ConditionField = "quoteTitle", ConditionValues = ["*"], MaxLength = 40,
                Help = "Clicking it slides the card and opens the corporate quote form.", Empty = "Cannot be saved while the overlay panel has a title.",
            },
            new("quoteFormTitle", "Quote form: title", FieldType.Text) { MaxLength = 120, Empty = "The title is not shown; the tab text on a phone becomes \"Request a quote\"." },
            new("quoteFormDescription", "Quote form: description", FieldType.LongText) { MaxLength = 400, Empty = "The description is not shown." },
            new("quoteButtonText", "Quote form: send button text", FieldType.Text)
            {
                Required = true, ConditionField = "quoteTitle", ConditionValues = ["*"], MaxLength = 40, Empty = "Cannot be saved while the overlay panel has a title.",
            },
            new("backTitle", "Back panel: title", FieldType.Text)
            {
                MaxLength = 120, Help = "The panel shown on the left when the card has slid to the quote side.", Empty = "The title is not shown.",
            },
            new("backText", "Back panel: text", FieldType.LongText) { MaxLength = 300, Empty = "The text is not shown." },
            new("backButton", "Back panel: button text", FieldType.Text)
            {
                Required = true, ConditionField = "quoteTitle", ConditionValues = ["*"], MaxLength = 40,
                Help = "Clicking it slides the card back to the message form.", Empty = "Cannot be saved while the overlay panel has a title.",
            },
        ],
        Summary = a => SectionSchema.Text(a["quoteTitle"]) is { Length: > 0 } ? "Message form and corporate quote" : "Message form",
    };

    public static readonly SectionType GapType = new(Gap, "Gap",
        "An empty strip between two sections.")
    {
        AllowedPages = EveryPlaceAndPost,
        View = [ViewSetting.Gap],
        Fields = [],
        Summary = _ => "Empty strip",
    };

    // --- Blog post section --------------------------------------------------------------------------------------------------

    public static readonly SectionType RelatedProductsType = new(RelatedProducts, "Related products",
        "Cards of the products a post mentions. Wherever it sits in the list, it is shown at the end of the post.")
    {
        AllowedPages = OnlyPost,
        MaxPerPage = 1,
        Fields =
        [
            new("title", "Title", FieldType.Text) { MaxLength = 80, Empty = $"\"{RelatedProductsTitle}\" is written." },
            new("products", "Products", FieldType.Products)
            {
                Required = true, MaxItems = 8,
                Help = "Shown in the order you give here; a missing (inactive or temporary) product is skipped on the storefront.",
                Empty = "Cannot be saved.",
            },
        ],
        Summary = a => $"{Quantity(a["products"])} products",
    };

    public static readonly IReadOnlyList<SectionType> All =
    [
        CoverSlideType, CategoryBannerType, ProductStorefrontType, ReferenceBannerType, SharedType,
        PageEntryType, TextType, ImageTextType, GalleryType, FeaturesType, FaqType, CtaType, DownloadsType, ContactBoxType, FormType, ContactCardType, GapType,
        RelatedProductsType,
    ];

    static int Quantity(JsonNode? d) => d is JsonArray a ? a.Count : 0;

    static string NumberText(JsonNode? d) => SectionSchema.Decimal(d) is { } n ? n.ToString("0.#", Tr) : "—";
}
