---
key: pages
title: Pages
section: Pages and menus
synonyms: home, page list, about, contact, shared section, new page, draft, inactive, showroom, delivery and damage
---
The list of pages of the site. **Page content is written as a draft, previewed, then published.** A published page does not change until you publish.

**Page types**
- **Home:** a single page. The cover slides, category banner, product blocks and trust banner are edited here. It cannot be deactivated.
- **Fixed pages:** About, Contact, Delivery and Damage, Showroom. Their addresses are fixed in the code and cannot change; the content comes from the panel. A fixed page that is only a **draft** returns 404 until you publish it. When you publish, set "Show in search engines" to Yes in the "Page intro" section. Contact details on the Contact page come from Settings.
- **Free pages:** pages you create. The address becomes `/address` (for example `/autumn-campaign`). If the address changes, the old address redirects to the new one automatically (301).
- **Shared sections:** pages with a single section and no address of their own. They are embedded in other pages with a "Shared section" section; when you change a shared section once, **every page** that uses it is updated (for example the "Trust and reference banner" on the home page). A shared section that is in use cannot be deactivated. The list shows "used by N page(s)" for it. The page templates also call some shared sections from code, for example the **Product page FAQ**: the questions under every product page come from it, and you edit the questions and answers on that page. Use placeholders instead of numbers in answers; a question that contains a placeholder with no value is hidden on the site (for example `{DeliveryDuration}` while the delivery time setting is empty). To stop a shared section showing, hide the sections of its page.

**Statuses.** *Published:* visible on the site. *Not published:* never published, returns 404. *Has draft:* a saved draft that differs from the published version is waiting. *Inactive:* the page is switched off; the published version stays but the page returns 404 and links to it in menus are hidden. Deactivating is not deleting: "Reactivate" brings it back (if you added a redirect on the address in the meantime, it is closed when the page is reactivated).

**New page.** A new page always opens as a **draft**; no published page changes. You can start from an empty page, an info page, a campaign page or a copy of another page (a copy is written only to the draft of the new page; the source page does not change). A page address uses lowercase letters, digits and dashes. It cannot be the name of a fixed page, a legal text address or an address the site uses itself (products, admin, health…). An address that is the source of an imported redirect is not allowed either.

Blog posts are not in this list; they are on the Blog screen.

This screen does **not delete** pages. If you created a page by mistake, deactivate it.
