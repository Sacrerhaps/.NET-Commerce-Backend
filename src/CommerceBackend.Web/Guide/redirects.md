---
key: redirects
title: Redirects and 404 addresses
section: Pages and menus
synonyms: 301, 404, old address, redirect, unmatched address, csv, mapping, approved mapping, broken link, moved
---
This page controls sending visitors from an old or changed address to a **new address**. It does two jobs: adding redirects, and showing the **addresses visitors could not find** so you can redirect them with one click. A record takes effect on the storefront **immediately**. Rows are never deleted, only made inactive.

**Add redirect.** Enter the old address (a path or a full address; letter case and a trailing `/` do not matter) and the new address. The new address must be inside this site (`/products/manager-chairs`); if you enter our own domain it is converted to a path, and **any other domain is rejected**. Status code 301 means moved permanently (suggested); use 302 or 307 for a temporary redirect. The following are **not accepted**:
- **An old address that shadows a live page:** an address that today is an open product, category, page, legal text or an address of the site itself (for example `/products`) cannot be redirected, because the redirect would take precedence and visitors could never reach the page. Unpublish the page or change its address first.
- **Loops and chains:** if the new address is the old address of another redirect (or other rows redirect to this old address), the visitor takes two steps; redirect straight to the final address.
- A second row for the same old address (edit the existing row).

**Address of a page that is not published yet.** You can add a redirect for the address of a page that is a draft or inactive (for example `/showroom`). When the page is **published or reactivated**, a redirect you wrote for that address (Manual or Address change) is **switched off** automatically (not deleted), so the page does not end up behind a redirect. If an **approved mapping** row (from the old site crawl) exists for that address, publishing is **rejected**: make that row inactive first as an Admin. The same rule applies when the first version of a legal text is published.

**Test.** Shows the status code of the target: if it opens, 200 and what opens; if there is no page, **404**; if it hits another redirect, the code of that redirect. "Test" next to a row checks the target of a registered redirect.

**Approved mapping.** Rows that came from the old site crawl (source Live scan, Wayback or Search Console) and were approved carry the "Approved mapping" tag. They are the 301 lock of the publication day: **changing or deactivating them needs the Admin role and a justification** (the justification is written to the note). A Content user sees these rows in the list but **cannot change them** ("Locked" is shown and the edit form does not open); a direct request is rejected too.

**Unmatched addresses.** The addresses visitors could not find in the last 30 days are listed, most requested first, with the "last source page". The **Redirect** button fills the redirect form with that address. An address that already has a redirect shows "Has redirect". **Ignore** removes an address from the list (it is not deleted; you can put it back from "Ignored"). Search engine bots, crawlers, malware requests such as `.php`, `wp-*`, `.env`, `.git`, images and scripts are **not counted**; each source can add only a limited number of records per minute, and recording does not slow the storefront (it is written in the background and may be a few seconds late). Records older than 30 days are cleaned up.

**CSV upload.** The file has the header `old_path,new_path,code,source` (301 if the code is empty, Manual if the source is empty). The rules are the same as the console command `redirect-upload`; in addition the panel's shadow, chain and permission rules apply. After you choose the file it is **previewed first** (how many rows will be added or updated, and why rows are rejected); nothing is written until you confirm. An upload can be run again, and everything is written in a single transaction.
