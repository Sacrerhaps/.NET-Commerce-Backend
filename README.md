# .NET Commerce Backend

[![CI](https://github.com/Sacrerhaps/.NET-Commerce-Backend/actions/workflows/ci.yml/badge.svg)](https://github.com/Sacrerhaps/.NET-Commerce-Backend/actions/workflows/ci.yml)

Runs in production at https://casellaofismobilya.com (storefront; the admin panel is behind login).

An ASP.NET Core 10 backend and admin panel for a small furniture shop. Staff manage the product catalog, content pages, menus, redirects, legal texts, site settings, media and incoming contact requests. A separate storefront reads the published data. This repo has no storefront.

![Admin product list with status, price and stock](docs/images/admin-products.png)

![Bulk price change preview listing old and new prices before anything is written](docs/images/admin-bulk-preview.png)

## Why it exists

The people who run the shop are not developers. They change prices and stock in bulk, edit pages and menus, publish legal texts and answer quote requests. A mistake in any of these shows on the public site.

Most of the code is guard rails for that:

- two people edit the same record: the second save is refused, nothing is overwritten
- a bulk price change shows exactly what it will write, and writes it in one transaction
- a CSV price and stock file is either imported completely or not at all, with a report of the bad rows
- a changed address leaves a 301 behind, and a product cannot be published while it fails the publication check
- pages are stored as validated section JSON with drafts and versions, so a bad save cannot break a page

## Run it

You need the .NET SDK from `global.json`. No database server is needed: development and the tests use SQLite.

```
dotnet restore src/CommerceBackend.slnx
dotnet run --project src/CommerceBackend.Web
```

The site opens at `http://localhost:5240`. In Development the app applies the migrations to `App_Data/commerce-development.db`, loads 20 fictional products with generated placeholder pictures, and writes the starter content (pages, menus, settings) and one placeholder draft for each legal text.

Create the first admin. The command prints a single-use link where you set the password:

```
dotnet run --project src/CommerceBackend.Seed -- admin-add --email you@example.com --name "Your Name" \
  --address http://localhost:5240 --provider Sqlite \
  --connection "Data Source=src/CommerceBackend.Web/App_Data/commerce-development.db"
```

Open `http://localhost:5240/admin`, log in, and use the Guide button at the bottom right of any screen.

Run the tests:

```
dotnet test src/CommerceBackend.slnx
```

The last run had 1058 tests, all passing, in about a minute.

### Production

- `Database:Provider=SqlServer` and `ConnectionStrings:Commerce` (use the environment variable `ConnectionStrings__Commerce`).
- `Database:AutomaticSetup` must stay false. In production the schema changes only through a script: `dotnet ef migrations script --idempotent`.
- `Site:CanonicalAddress` is required. Absolute links and canonical hosts come only from it, never from the request.
- `Operations:KeyFolder` is required and must be outside the application folder (data protection keys).
- The panel is closed until `Panel:Open=true`.
- SMTP and other credentials are environment variables only. The panel shows whether they are defined, never their values.
- `/health` returns 200 or 503 with one word, for an uptime monitor.

## How it works

Projects, under `src/`:

- `CommerceBackend.Web`: the site. Razor Pages under `Pages/Admin`, infrastructure under `Infrastructure`, EF Core model and migrations under `Data`, panel guide articles under `Guide`.
- `CommerceBackend.Seed`: a console tool for admin creation, redirect CSV import, first-install content and the placeholder pictures.
- `CommerceBackend.Tests`: xUnit tests that run the whole site in memory with SQLite.

Parts worth reading:

- Panel pages: `PanelPageModel` is the base class. Every POST runs in one transaction, redirects after success (post, redirect, get) and shows the notice once. Forms carry the record's `UpdateDate`; if it changed in between, the save is refused with a conflict message.
- Roles: `PanelPermission` is the single table of which role may open which page. The menu and the page policies both read it. There are three roles: Admin, Content and Order (shown as Sales); a test walks the whole matrix.
- Login: `LoginAudit` runs a full password check for every attempt, also for unknown accounts, so response time does not reveal which emails exist. Five failures lock the account for 15 minutes. Login posts are rate limited per IP. Password links are single use and last 24 hours.
- Catalog read model: `Services/Catalog.cs` keeps an in-memory snapshot of the active products. It is rebuilt when the catalog version changes and at the latest after five minutes. If the database cannot be read, it keeps serving the last good snapshot and `/health` reports it.
- Bulk operations: The preview and the apply step both compute a fingerprint of the planned changes. If the data changed in between, nothing is written. Large changes ask you to type a confirmation word.
- CSV: Semicolon separated, UTF-8 with BOM, decimal comma, so it opens in Turkish Excel. Exporting and importing the file untouched produces zero changes.
- Redirects: Old addresses are normalized and kept in a cache. Changing a slug writes a 301 from the old address. The panel also lists the most requested addresses that returned 404 in the last 30 days.
- Pages and sections: `SectionSchema` and `SectionTypes` define the section types, their fields and limits. Saves are validated on the server and unknown fields are kept. Each page has a draft and a published pointer into an append-only list of versions. Rich text goes through an HTML sanitizer.
- Legal texts: A published text is never edited. A correction is a new version, which can have a future effective date. Placeholders such as `{CompanyLegalName}` are filled from the settings.
- Media: `MediaPipeline` accepts JPG, PNG and WebP by signature bytes, rejects files over 25 MB or 60 megapixels before decoding, applies EXIF rotation, and writes four WebP sizes and one JPEG under a name derived from the content hash. The original is stored outside the served folder.
- E-mail: Mail is written to a queue table in the same transaction as the record that causes it. A background sender delivers it with retries, over SMTP or into a folder.
- Requests: `POST /request` takes contact and quote forms. It has a hidden trap field, a minimum fill time, a per-IP limit and an antiforgery token. Personal fields are cleared after two years by default.
- Migrations: EF Core migration sets are separate for SQLite and SQL Server (`Data/Migrations`). A test checks that both match the model.
- Preview: The page preview is a plain HTML page that lists the fields of each section. It does not render a real storefront.

Localization that stays Turkish on purpose: slug generation maps Turkish letters, the dotted and dotless I are folded, amounts use a decimal comma and the lira sign with 10 percent VAT as the default rate, the settings include Turkish company identifiers (MERSIS, tax office, KEP address), and the weak-password list has Turkish entries. The panel text is English.

## Compared with .NET Content Backend

I built [.NET Content Backend](https://github.com/Sacrerhaps/.NET-Content-Backend) first, for a small multi-language site, and this one after it, for a shop. Same stack (ASP.NET Core Razor Pages, EF Core, Identity), and the second one was written knowing where the first one stopped.

| | .NET Content Backend | .NET Commerce Backend |
| --- | --- | --- |
| Built | September to November 2026 | October to December 2026 |
| Admin pages | 17 | 29 |
| Tests | 249 | 1,058 |
| Roles | one administrator | three roles from one permission table |
| Page content | fixed layouts, editors fill declared slots | validated sections with drafts and an append-only version list |
| Two people editing one record | last save wins | the second save is refused |
| Bulk changes | none | preview, fingerprint check, one transaction |
| Mail | sent directly over SMTP | queued in the same transaction, sent in the background with retries |
| Database | PostgreSQL | SQL Server |

Both use SQLite for development and tests.

## Limits

- No storefront, cart, checkout, orders, payments or customer accounts. Orders and a payment gateway were left out when this repo was extracted.
- The product read model suits a few thousand products. Beyond that, list and search queries should move into the database.
- The catalog snapshot is per process. With several instances a change can take up to five minutes to show on the others.
- The panel is server rendered with small plain JavaScript files. It has no public API.
- SQLite is for development and tests. SQL Server is the supported production provider; other providers have no migration set.
- Currency is Turkish lira only.
