---
key: bulk-operation
title: Bulk operation
section: Bulk operation and CSV
synonyms: bulk price, increase, decrease, percent, whole lira, stock, lead time, category, primary category, publish, unpublish, sales type, shipping class, swatch, CONFIRM
---
A bulk operation starts from the **product list**. Check rows and press **Bulk operation with selected**, or apply a filter and press **Bulk operation with all N matching products**. With a filter selection the set is counted again at every step, and inactive and draft products are included.

Flow: choose the operation, press **Preview**, review the changes, then press **Apply**. Preview changes nothing. It shows the number of products and variants that will change, the average price change, the 5 largest price changes and the old and new values of the first 50 rows.

- **Price:** a percent or an amount (VAT included), up or down. It is applied to each variant separately and rounded to the cent. You can also round the result to a whole lira (1.049,50 becomes 1.050). Inactive variants are updated too. Variants with price 0 (quote only) are unchanged. If a variant price would fall to 0 or below, the operation is not performed at all.
- **Stock status and lead time:** written to all variants. "Leave unchanged" keeps the field as it is; the lead time can also be cleared.
- **Category:** add, remove or make primary. Add and remove **do not touch the primary category**: a product whose primary category is the selected one is skipped on remove. "Make primary" also adds the category if the product does not have it, and an inactive category cannot be made primary.
- **Publish:** every product goes through the publication check (name, active primary category, at least one image, active variant and price, VAT). A product that fails is skipped and the reason is shown in the preview. A redirect written while the product was inactive is closed automatically.
- **Unpublish:** the product address redirects to the place you choose with a 301: each product's primary category (all products if the category is inactive), all products, or an address on the site that you type. The redirect is closed when the product is published again. A product whose target cannot work is skipped and the reason is shown in the preview. This happens when the redirect would loop (for example a product sent to a product that redirects to it), or when the primary category would be left without a live product (the last product of a category; choose all products for it).
- **Sales type** and **shipping class:** only that field changes. A published product with an active variant priced 0 is not switched to "For sale"; it is skipped.
- **Bind swatch group:** active colors of the group that the product does not have become color options (price difference 0, not default). Existing options are untouched; if the group is already bound to the product, added colors take that group's required setting.

A product already in the requested state counts as "unchanged". Products that cannot be changed by rule appear in the "skipped" list with the reason, and none of their fields change. A bulk operation writes **only the field you chose**; the other fields and the primary category of the product stay as they are.

**Confirmation:** when a change exceeds 25% or more than 500 products are affected, you must type **CONFIRM** to apply. If a changed variant would end up below half the median price of the product's other variants, you must also tick "I confirm the low prices".

**Preview and apply match:** apply writes exactly what the preview showed. If someone changed these products after the preview, or the products matching the filter changed, nothing is written. The current preview is shown and you can review it and apply again.

Apply is one transaction: either everything is written or nothing. A bulk operation cannot be undone, so review the preview before applying. If someone tries to save a product's edit page that was open before a bulk change, they get a conflict warning, so the bulk change is not overwritten unnoticed.
