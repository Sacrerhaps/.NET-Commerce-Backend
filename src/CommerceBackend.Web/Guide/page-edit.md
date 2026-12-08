---
key: page-edit
title: Page editor
section: Pages and menus
synonyms: section, catalog, pdf, download, file upload, slide, draft, preview, publish, version, image, gallery, faq, frequently asked questions, shared section, copy, hide, sort
---
The **sections** of the page are on the left and the form of the selected section is on the right. Click a section to open its form. Change the order by dragging the handle or with the up and down arrows (on the handle, the keyboard keys Up, Down, Home and End work). Every section has **Hide** (not shown on the site, not deleted), **Copy** and **Delete** (asks for confirmation). The summary in the list updates as you type.

**Saving has two steps.**
- **Save draft:** adds a new version; **nothing changes on the site.** You can come back to it later without losing your work.
- **Preview:** shows the saved draft (or the published version if there is no draft) with the layout of the site. You can also check the phone width. Preview is for staff only and blocked for search engines. Unsaved changes in the editor are not shown, so save the draft first.
- **Publish:** the form is saved as it is and becomes visible on the site right away. To go back to an earlier version, use **Restore this version**, which creates a new draft, and publish it.

**Versions.** Every saved draft and publication stays as a version; none of them is changed or deleted. The list at the bottom lets you preview a version or use **Restore this version** to create a new draft from its content (the published page stays the same until you publish). A version note, if you wrote one, shows in the list. The "Draft differs from the published version" badge tells you that the saved draft is not the same as the published page.

**If someone else changed the same page.** If another person saves a draft or publishes after you opened the form, your save is rejected and what you typed stays on the screen (you can copy it). Reload the page and enter your changes again.

**Section types**
- **Page intro:** the short sentence under the title and the "Show in search engines" choice. Leave it on No until the page is ready.
- **Text, Image and text, Gallery (with a full screen viewer), Features, Frequently asked questions, Call to action, Gap.**
- **Downloadable files:** PDFs such as a catalog, swatch card or manual. Each row has the file name, an optional short description, a cover image and a page count. Choose the file with **Upload PDF** (at most 100 MB; do not save while an upload is running). The file size is written automatically, and the download and open buttons appear on their own. **When a new catalog arrives,** upload the new PDF in the same row and publish the page; the old file stays in earlier versions and can be restored. Files over 30 MB download slowly on a phone. For the cover, upload the first page of the PDF as an image on the Media screen; without a cover a PDF icon is shown.
- **Contact info:** the legal name, address, phone, email, hours and social accounts come from **Settings** and are not typed here, so they look the same everywhere. The section is hidden when none of them is filled in.
- **Contact form:** the visitor enters a name, phone or email, and a message. The message is saved on the **Incoming requests** screen and emailed to the addresses under Settings, notification recipients (when there is no recipient, it only stays in the panel). Write a note in the description such as "your message is sent to our team by email".
- **Contact card:** a two-sided sliding card on the contact page with a message form and a corporate quote form (both are saved on the Incoming requests screen and emailed to the notification recipients, like the contact form). A button on the dark panel flips the card. When "Overlay panel: title" is empty, the card has only the message form. The address, phone, email and hours are shown in one line in the footer, and come from **Settings**. At most one per page. If JavaScript is off in the visitor's browser, the two forms are shown one under the other.
- **Home sections:** Cover slides, Category banner, Product storefront, Trust and reference banner, Shared section.
- **Cover slides:** the image runs edge to edge; the title, text and button sit under the image, on the side chosen in "Text position" (Left: lower left corner). A product search box sits at the top center: the visitor types a product name, category or code (for example ARCH 03) and can pick a category from the list next to it. Clear the "Search box" check to hide the box; change its faded placeholder text in the "Search box placeholder" field. When the cover is the first section of the home page, the header is transparent over the image at the top of the page. With several slides, the dots are at the bottom edge, level with the button. Slides stop changing while the mouse or keyboard focus is on the text, the search box or the dots, and keep changing when it is over the image; once a visitor clicks a dot, the slides stop changing on their own. On a short screen the text under the title is hidden and the title and button stay.
- **Category banner:** links to categories with round icons (all of them or the ones you choose). The categories you put in "Priority categories" (at most 8) are shown in a separate row at the start, in the order you give; the rest sit below under the "All categories" title (both titles can be changed; with the field empty, the band is a single group). To keep the band on the first screen right after the cover, choose "Narrow" for the gap in View.
- **Trust and reference banner:** at most 4 trust lines (icon, title, second line, optional link) and a scrolling strip of reference logos. A line with a link is clickable as a whole. The band has four columns, two on a tablet.
- **Shared section:** embeds another "Shared section" page here.
- **Related products** is only used in blog posts.

**Every field has an "If left empty" note.** For visible texts, an empty field means that text is not shown on the site. Fields with an asterisk (*) cannot be empty. Do not type numbers that can change; use placeholders: `{FreeShippingThreshold}`, `{ShippingFee}`, `{DeliveryDuration}`, `{Phone}`, `{Email}`, `{Address}`. A text (or card, or question) that contains a placeholder with no value is not shown on the site.

**Images.** "Choose from media" opens the media library; upload new images and set the focus point on the Media screen (the focus point of the selected image is applied wherever it is cropped). For cover slides pick a landscape image at least 1920 px wide. Write the alt text: it is read to visitors who cannot see the image.

**View.** The "View" under each section has choices only: background, vertical gap, width and alignment. You cannot enter free colors or sizes.

**Page details** (title, address, search engine title and description, share image, active) are not part of the draft: they apply on the site **right away** when you save. If the address of a free page changes, the old address redirects to the new one.

**What stays in code.** Small interface labels and accessibility texts are in the code and cannot be changed from the panel; changing them is a developer task. The same goes for the addresses of fixed pages and the design of the site (colors, fonts, section patterns). Category and product page templates are in code too, but the "Product page FAQ" questions are a shared section and are edited here. On every product page, questions prepared from the product's own data (size, options and price, color, product code, stock status) are added in front of them; a question with no data is left out. On a product page the highlighted features come from the short description of the product and the product description from the product form; if both are empty, that section is not shown.
