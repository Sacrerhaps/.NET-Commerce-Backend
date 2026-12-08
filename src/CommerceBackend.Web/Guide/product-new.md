---
key: product-new
title: New product
section: Products
synonyms: add product, new product, added manually, manufacturer code
---
The required fields are **name**, **primary category** and **sales type**. The product is saved **inactive** and is not visible on the storefront. After saving, the Basic tab of the product opens; the publication check on the right shows what is still missing.

- **Address (slug)** is generated from the name ("Manager Chair" becomes /product/manager-chair). If the address is used by another product, is an old address of another product, or is used by a redirect, -2, -3 and so on is added. It can be changed on the Basic tab.
- **Manufacturer code** is optional. A product without one counts as "added manually", and a price list tool does not touch it (you manage its price and status in the panel). A filled code must not belong to another product.
- **First variant:** every product starts with one variant named "Standard"; its price (VAT included), VAT rate and stock status are entered here. If the price is left empty, 0 is saved, and a product for sale cannot be published without a price. The suggested VAT rate is the default VAT rate setting, or the most used rate in the catalog.
- **Sales type:** a "Quote only" product shows no price on the storefront, only a "Request a quote" button. A product that needs **freight** cannot be bought directly and goes through the quote flow.

Products with one or several variants, bundles, quote products and freight products are all rendered with the same product page template; you do not need to do anything special.

Products are never deleted: a product added by mistake simply stays inactive.
