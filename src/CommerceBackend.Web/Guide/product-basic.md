---
key: product-basic
title: Product: basic information
section: Products
synonyms: product name, slug, address, brand, manufacturer code, description, category, publish, unpublish, publication check, redirect
---
This tab edits the name, address (slug), brand, manufacturer code, short description, description, sales type, shipping class, withdrawal exception, warranty duration, bundle flag and categories. **Save** is one operation: either everything is written or nothing.

- **Address (slug):** if you change it, the old address redirects permanently (301) to the new one, so old links keep working. You cannot pick another product's address or old address. If the product is inactive, the new address redirects to the target chosen when it was unpublished; when the product is published again both redirects turn off together.
- **Manufacturer code:** can be empty. When filled it is unique and stored in one normal form ("kiva-01" becomes "KIVA 01"). A price list tool finds the product by this code; if you change it, the next price list run looks for the new code.
- **Description:** the "Product description" section of the product page. Bold, italic, headings (H2, H3), lists and links are available; other formatting (colors, fonts, scripts) is removed on save. If it is empty, the short description is shown.
- **Do not write prices or percentages.** If the text contains a number with ₺, TL or %, a warning appears at the top: prices come from the variant table, and a number written in the text goes stale when they change.
- **Withdrawal exception:** check it only for products made to measure or to order. A justification is required when it is checked.
- **Categories:** the product is listed in every category you check. The **primary** category is used for the breadcrumb and the main list.

**Publication check** (on the right): red items block publishing: a name, an active primary category, at least 1 image, at least 1 active variant, a price above 0 on every active variant of a product for sale, a VAT rate, and a justification when the exception is checked. Orange items are warnings only: a description under 50 words, images without alt text, an empty meta description (generated automatically). A change that would make a published product fail the check is refused (for example moving the primary category to an inactive category); unpublish the product first.

**Publish** makes the product visible on the storefront (a temporary product becomes a real product). **Unpublish** removes it from the storefront and asks "Where should this address go?": the primary category (default), another category, all products, or a site address you type. The product address redirects there with a 301; when the product is published again the redirect turns off by itself. The target must be a page that opens. If you redirect to another product, that product must be visible on the storefront (if it is inactive too, its own redirect is followed). A chain that leads back to this product's own address (A to B, B to A) is refused, because every address in the loop would stop opening (404). A product or category that does not exist, an inactive category, a category that would have no storefront product left after this one, and addresses with Turkish letters are also refused; the reason is shown on screen.

If someone else saved the product after you opened it (on this tab or another), your save is refused. Reload the page and enter your change again.
