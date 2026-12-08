---
key: legal-texts
title: Legal texts
section: Pages and menus
synonyms: data protection, cookie policy, distance sales agreement, pre-information, refund, warranty, delivery terms, membership agreement, effective date
---
This page keeps the versions of the contract and policy texts (14 types: pre-information form, distance sales agreement, cancellation and refund, membership agreement, privacy agreement, personal data protection notice, cookie policy, usage guide, warranty terms, delivery terms, e-mail message consent text, SMS message consent text, phone call consent text, dealer agreement). **Only Admin** can open it. Each text is published at its own address on the storefront (for example `/data-protection/`); a text with no version in effect returns 404. A menu link added with the "Legal text" target is hidden in that case. **A link added with the "URL" target is not hidden**, and it goes to a 404 until the text is published. When the first version of a text is published, a redirect you wrote for that address is switched off; if an approved mapping row exists, publishing is rejected (see the Redirects guide).

**How to publish a text.**
1. On the text's page press **"Edit text"**: the published text is copied into a **draft** (if there is no text yet, "Write text" opens an empty draft). Each text has a single draft.
2. Change the text. Do **not type details that can change by hand** (company details, address, shipping fee). Use placeholders: `{CompanyLegalName}`, `{Address}`, `{Phone}`, `{Email}`, `{ShippingFee}`, `{FreeShippingThreshold}`, `{DeliveryDuration}`, `{BankName}`, `{AccountOwner}`, `{Iban}`. On the storefront they are replaced with the current value in Settings. A draft with an unknown placeholder cannot be saved.
3. **Preview** shows how the text will look on the storefront.
4. If you want, choose an **effective date and time**. It can be in the future: until then the site keeps showing the **previous text**, and the new text takes over by itself when the date arrives. If you leave it empty the text takes effect when published. A past date is not allowed, and neither is a date earlier than an already scheduled version.
5. **Publish**: the text is published and the draft is removed.

**What you cannot undo.** A published text **cannot be changed or deleted**. If there is a mistake, edit the text again and publish a new version.

**Publishing rules.** A text cannot be published if it is empty or if a placeholder in it has an empty value in Settings (for example `{Address}` not filled in); the page tells you which one is missing. If a setting is emptied after publishing, the storefront writes "[not specified]" in its place, so there are no half sentences.

**Cookie banner.** The short banner text is in **Settings, SEO and sharing**. The banner's cookie policy link goes to the cookie policy address on this page (until the cookie policy is published the link returns 404). The banner does not count browsing as consent; optional cookies load only after "Accept". The wording is changed with the approval of the site owner and legal counsel; this page does not change it by itself.

**The content of the texts** is a legal and business decision. This page does not write text, it only manages publishing. The privacy agreement is a separate type (address `/privacy-agreement/`); the personal data protection notice and the cookie policy are separate texts.
