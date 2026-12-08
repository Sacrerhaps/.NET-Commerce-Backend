---
key: csv
title: Price and stock CSV
section: Bulk operation and CSV
synonyms: csv, excel, export, import, price update, stock update, error report, stock code, variant id
---
**Export:** every variant of the products that match the filter downloads as one file (inactive and temporary products included). The search and the category and status filters of the product list work here too. The file opens correctly in Turkish-locale Excel on double click: the separator is a semicolon, the encoding is UTF-8, prices include VAT and use a decimal comma ("12400,00").

Columns: **VariantId**, ManufacturerCode, **StockCode**, ProductName, VariantName, **GrossPrice**, **VatRate**, **StockCount**, **StockStatus**, **DeadlineDay**, **Active**.

- Only these columns are written: GrossPrice, VatRate, StockCount (empty means quantity is not tracked), StockStatus (In stock / Made to order / Sold out), DeadlineDay (empty means no deadline) and Active (Yes / No).
- ManufacturerCode, ProductName and VariantName are informational. Changing them has no effect, and stock codes cannot be changed through CSV.
- If you delete a column from the file, that field is left alone (for example, with only the StockCode and GrossPrice columns, only prices are updated).
- Prices can be written as "12.400,00", "12400,00" or "12400", with at most two decimals.
- Excel can drop leading zeros from stock codes that look like numbers ("00123" becomes "123"). Such rows do not match and show up in the report. Format the stock code column as Text, or open the file through Excel's "Data > From Text" import.
- Files saved as the older Excel "CSV (semicolon delimited)" (Turkish Windows encoding) are also read, but "CSV UTF-8" is recommended.

**Import:** choose the edited file and press **Preview**. Rows are matched by **stock code**, or by **VariantId** when the stock code is empty. If both are filled they must point to the same variant. The preview shows **only changed cells**; rows whose values already match the current data are not written. A file exported from the panel and uploaded untouched produces zero changes.

If any of the following is found, **no row is written**: an unmatched row (no such stock code or id), a duplicate row (two rows for one variant), an unreadable value, a column count that does not match the header, or a change that would make a published product fail the publication check (for example making all its variants inactive, or setting the price of a product for sale to 0). Use **Download error report** in the preview to get a report with row numbers, fix the file and upload it again.

If a changed variant's price is below half the median of the product's other active variants, a warning appears. If the price is correct, check "I confirm the low prices".

The **Import** button writes exactly what the preview shows, in one transaction. If someone changes these variants after the preview, nothing is written and the current preview is shown. An import cannot be undone, so check the preview before importing.
