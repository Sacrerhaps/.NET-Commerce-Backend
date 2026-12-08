---
key: product-bundle
title: Product: bundle parts
section: Products
synonyms: bundle, part, set, executive bundle, optional part, price effect
---
The parts of a bundle product are edited on this tab. To add parts, the product must be marked as "Bundle" on its Basic tab.

- **Add a part:** search by product name, manufacturer code or stock code, then press "Add as part". A new part starts with quantity 1 as a default part. Its price effect is filled in with the part's own price; adjust it to match the bundle price.
- **Products that cannot be added:** the bundle itself, products that are already parts, and products that would create a loop (a bundle that contains this bundle among its own parts). The search result shows the reason.
- **Quantity:** 1 to 999.
- **Default part:** a checked part is included in the bundle price; if the customer removes it, the price drops by price effect × quantity. An unchecked part is optional; if the customer adds it, price effect × quantity is added.
- **Price effect:** per part, VAT included, cannot be negative (for example 90.000 or 1.250,50).
- **Order:** drag or use ↑ ↓.
- **Remove:** check the part and save.

**Price preview** is calculated from the saved values. "Sum of parts" is the total of the default parts, "Bundle price" is the storefront price of the bundle (its default variant), and "Difference" is the gap between the two. If the difference exceeds 1, a warning appears: when a customer removes a part, the price will be wrong. If the sum of the parts is larger than the bundle price, a separate note says that removing all default parts would make the price negative.

If a part is an inactive product, a warning appears: remove the part or publish the product again.
