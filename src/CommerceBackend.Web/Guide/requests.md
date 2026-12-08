---
key: requests
title: Incoming requests
section: Requests
synonyms: contact form, quote form, corporate quote, message, form, customer message, delete request, data protection, notification e-mail, e-mail not sent
---
Everything that arrives from the **contact form** and the **corporate quote form** on the site is kept here. A request is saved here first and then announced by e-mail to the addresses in Settings, Notification recipients, **Quote and contact request recipients**. Even if the e-mail does not go out (no recipient, e-mail sending not defined, or a server error), the request is not lost.

**List.** The newest request is at the top. Requests not marked yet (**New**) are shown in bold, and the badge in the menu is the number of new requests. Use the chips at the top to filter by type (Contact, Corporate quote) and status.

**Detail.** Click the number or the name to open all fields, the page it was sent from and the status of the notification e-mail (sent, will be retried, failed). "Reply by e-mail" opens your mail program with the requester's address; "Call" dials the phone. Replying to the notification e-mail also goes straight to the requester. Only if the part of the address before the "@" has a non-ASCII character such as a Turkish letter, the reply address cannot be added and the e-mail says so in a note; in that case type the address from the "E-mail:" line in the body by hand.

**Status.** Mark a request **Read** when you have read it, and **Replied** after you have answered.

**Deleting.** "Delete request" removes all details of the request from the record on the site and from the copy in the e-mail queue; it **cannot be undone**. The notification e-mail that already reached the recipient's mailbox is not in the site's hands and is not deleted: the recipient must delete it by hand (this step is also needed for a person who asks for their data to be deleted). Use it for a personal data deletion request or an unwanted message.

**Retention period.** After 2 years requests are anonymized automatically: name, phone, e-mail, company, products and message are emptied; only the type, date and page remain for counting. The copy in the e-mail queue is cleaned too; the notification e-mails in the recipients' mailboxes are outside the site and must be deleted by hand. The period is a server setting (Request:RetentionDay); to change it, tell the person who deploys the site.

**Robot protection.** The form has an invisible trap field, a time check against robots that send as soon as the form opens, and a limit of 5 submissions per 10 minutes from the same connection. So very few robot messages reach the list; delete any that do.

**What is in code.** The names of the form fields (Name, Phone, E-mail, Products and quantity, Message) and the thank-you and error messages after sending are in code; the title, description and button texts come from the section on the Pages page.
