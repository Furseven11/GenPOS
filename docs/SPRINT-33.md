# Sprint 33: short edits in pop-up forms on the owner portal

The owner asked on Dec 29, 2026: "what if every edit or update, just a pop up form?", and found adding a sub-category confusing: sub-categories should be
added inside the category form, and products without a category put in there too. They approved the pictures the same day. Change class: **minor**. No
migration, no package, no app update.

## What the owner sees

- **Pop-up**: category, brand, customer, supplier details, branch, stock correction and low-stock warning. **Own page as before**: product, Receive
  delivery, a supplier's debts and payments.
- **A double click or double tap on a row opens it** (the owner, Dec 29, 2:54 PM: "no edit word"). There is no *Edit* or arrow; a line above each list says
  how. Products and Staff do the same with their pages. On a phone the form comes up from the bottom.
- Saving closes it, the list stays where it was, the saved row is green and a message says what was saved. An error keeps the pop-up open with everything
  typed. Leaving with something typed asks *Leave without saving?*. *Delete…* is in the same pop-up.
- **Category**: the name, its sub-categories (type and *Add*), and *Choose products* for each of them. Only products without a category are listed, with a
  search and *Tick all shown*. One button saves all of it, or nothing. The list shows sub-categories under their category and how many products have none.

## How it works

- Each form keeps its page and address and works there without script (choosing products needs script). `popup.js` fetches that page, shows its marked parts
  in a `<dialog>`, and sends the form with `fetch`, so the server checks and the answers are the same. See DESIGN.md for the marks.
- `PortalGroupsHandler.AddAsync`/`SaveAsync` take `PortalGroupMore` (new sub-categories, products per category). All records go in one transaction. Refused:
  a product that got another category meanwhile, a category that is not this one or its own sub-category, records of another business, more than 20
  sub-categories or 1,000 products. The same form sent twice is saved once. The audit gets `category.products`.
- The picker shows 200 products; with more, it searches on the server (`/categories/new?find=`).

Tests: `PortalManagementPagesTests.Popups`. Every form was tried in Chromium at computer and phone size, not yet on a real phone.
