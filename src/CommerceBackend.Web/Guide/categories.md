---
key: categories
title: Categories
section: Categories and swatch
synonyms: category, tree, sorting, parent category, subcategory, cover, intro text, guide text, address, slug, product order, inactive
---
The category tree is on the left and the selected category is on the right. Click a category name in the tree to edit it.

**Tree: order and parent category.** Drag a category by its handle (⋮⋮) or use the ↑ ↓ buttons to move it among its siblings. The → button moves the category under the one above it, and ← moves it up one level. Subcategories move along with it. Dragging the handle to the right works like →, and dragging to the left works like ←. With the handle focused, the arrow keys do the same. Changes are saved only when you press "Save order"; if you leave the page before that, nothing changes.

- A category cannot be moved under its own subcategory (a loop). The screen does not allow it and saving rejects it.
- If someone else changed a category after you opened the page, the order is not saved. Reload the page and edit again.
- The order in the tree is the order used in the panel and for a product's secondary categories. Menu order is changed on the Menus page.

**Category form.**

- Name: the category title and the name in the category strip. It cannot be empty.
- Address (slug): the storefront address /products/address. If left empty it is generated from the name, with Turkish letters transliterated. If you change it, the old address redirects permanently (301) to the new one, and redirects that pointed to the old address are moved to the new one. The address of an inactive category cannot be changed.
- Parent category: the list does not include the category itself or its subcategories. If left empty, the category becomes a root category.
- Intro text: short text right under the heading on the category page (plain text). If left empty, nothing is shown there.
- Guide text below the list: guide text under the product list (selection tips, dimension and care information). It is written in the same editor as the product description: bold, italic, headings, lists and links are available, and only these formats are kept on save. If left empty, nothing is shown below the list.
- Meta title and meta description: shown in search results and the browser tab. If left empty, the category name is used for the title, and the category name and product count are used for the description.
- If you type a price or percentage into a text (₺1.500, %10), a warning appears after saving: such numbers should come from products and settings.

**Cover image.** Choose an image from the media library with "Choose cover from media" (uploads are done on the Media page). The cover you pick is stored and shown on the Media page under "used in".

**Product order in this category.** The storefront category page lists products in this order. If no order was set, products are sorted by price, highest first. A product added to this category from the panel goes to the end of the order. A product with no order set (for example one added by a price list tool) appears at the top; move it from here. Inactive products are in the list too, but they are not shown on the storefront.

**Deactivating.** A category is never deleted, only deactivated. The confirmation window shows the number of products in the category and how many have it as their primary category. A product whose primary category is inactive counts as not ready to publish, and it is not listed on the storefront unless it has another active category. When deactivating, choose where the category address should redirect (all products, the parent category, or nowhere). If the parent category has no products on the storefront its page does not open, so choose all products in that case. The redirect closes automatically when the category is activated again.

Every save is a single operation: either everything is written or nothing is.
