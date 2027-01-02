# Sprint 47: the owner's list from testing 0.47.0

Jan 2, 2027. The owner tested app 0.47.0 on a phone (360 wide) and sent six screenshots; all are fixed here at once. Change class: **minor**. App 0.48.0.
No migration, no new package, no change to receipts, totals or tax. The server code is only used by the app's own stock list, so the order of installing doesn't matter.

| # | What the owner saw | Now |
|---|---|---|
| 1 | Tabs of a service too big and uneven; Save and Cancel in *New category* uneven | Two lower rows, both as wide as the screen. Save, Cancel (and Hide it) side by side |
| 2 | "All stock items" takes half of the search row | A filter button; it turns blue while something is filtered |
| 3 | Sideways row of categories in Stock | Checkboxes in the same filter: one or more, none ticked = all. *Show 12 items* closes it, *Clear* takes everything off |
| 4 | Payment: "+50 / 0", "Exac / t", *Complete sale* on two lines | All on one line. *Split: add* is beside *Split equally…*; *Complete sale* and *Back* are the last row |
| 5 | Customer page: buttons of five widths | *Take payment* on its own row, the other four two by two |
| 6 | Google Password Manager opens over ordinary forms | Autofill is off for the whole app (`NoAutofill`), the sign-in page too: staff share the counter and use a PIN or fingerprint |

Utang on the Payment screen stays as it was: it shows after a customer is chosen (owner, Jan 2).

## Every other phone screen

85 screens were drawn at 360 wide with the sample store, and measured: a word broken in two, a label on two lines, a button row with uneven widths, text past the edge.

- Buttons on phones are 48 high with 15 letters (were 56 and 16). The Z108 and PCs keep their size, unless Android calls the Z108 a phone.
- Rows of buttons are an `EvenGrid`. `LeadAlone="True"` gives the main action the first row when they don't all fit.
- Text beside a switch or checkbox wraps. It ran off the screen on 15 screens; on *Edit role* most permissions could not be read to the end. Use a `Grid` with `Auto,*`, never a
  `HorizontalStackLayout`, which gives a label all the width it asks for.
- Shorter labels where two lines were needed: *Import (CSV)*, *New claim*, *Add photo*, *Statement*, *Save* and *Clear* in BIR registration. Screen readers still say the long one.

## Found on the way

*Sale details* and *Self-ordering* each asked for a style or converter that the page did not have. In the drawing tool both pages stopped with an error. Both have it now.

## To try on a real phone

1. Open *Add product* and tap each box: no Google pop-up. Sign in with the username too.
2. Stock: filter on *Low or out* with two categories, close it, and open an item and go back: the filter is still on. Android's Back closes the open filter first.
3. Payment: cash, quick amounts, a split payment, *Complete sale*.
4. Open a sale from *Sales*, and *Self-ordering* in the settings of Fast food & café.
