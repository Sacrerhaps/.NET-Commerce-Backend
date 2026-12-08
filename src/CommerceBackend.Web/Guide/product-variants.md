---
key: product-variants
title: Product: variants and price
section: Products
synonyms: variant, price, stock, deadline, vat, stock code, low price, median, order
---
Every sellable unit is a variant; even a single-size product has one variant ("Standard"). Fields: name, dimension, stock code, **VAT included price**, VAT rate, price excluding VAT (calculated automatically), stock count, stock status, deadline in days and active.

- **The single source of the price** is the variant's VAT included price; product cards and the product page read it. A price can be written as "12.400,00", "12400,00" or "12400". A price change shows on the storefront immediately.
- **Stock count:** if empty, quantity is not tracked and only the stock status (In stock, Made to order, Sold out) applies. For a made-to-order product the deadline in days is shown on the page as "about N days".
- **Stock code** can be empty; when filled it is unique across the whole catalog.
- **Variants are never deleted.** To take a variant off sale, uncheck "Active"; it disappears from the storefront and its history stays.
- **Order:** drag by the handle or use the up and down buttons. The first active variant is the default on the storefront.
- **New variant:** fill in the box at the bottom and press Save; a box left empty is not added.

**Low price warning:** if a changed or new variant price is below half the median of the product's other active variants, the save is refused and a warning is shown. If an accessory or module is added as a variant, an expensive product could be sold cheaply; such parts belong in a separate product or a bundle part. If the price really is correct, check "I confirm the low price" and save again.

Making all variants of a published product inactive, or setting the price of a product for sale to 0, is not saved (the product would fail the publication check); unpublish the product first. Saving is one operation: all variant changes are written together.
