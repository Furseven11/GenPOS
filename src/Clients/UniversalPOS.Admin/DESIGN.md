# TindahanMate portal — design system

The owner's web portal (Sprint 10 Step 2): sales across stores, devices and sync health, plus products, staff and modules.
It is the **same brand as the POS app** (owner's palette, `docs/SPRINT-08c.md`): someone who knows the till should
feel at home. It is a working tool, so the look is calm and dense, not a marketing page: numbers first, colour only
where it means something.

Tokens live in `wwwroot/css/tokens.css`. Pages and components use the variable names, never raw values.

## Colour

Always light (the app is always light too). Colour always comes with text or an icon, never alone.

| Token | Value | Role |
|---|---|---|
| `--tm-primary` | `#155EEF` | Primary buttons, links, active nav item, focus ring, the "this store / this period" series in charts. White text on it is 5.4:1 |
| `--tm-primary-hover` | `#1047B8` | Hover and pressed state of primary |
| `--tm-primary-soft` | `#EFF4FF` | Selected rows, active filter chip background |
| `--tm-teal` | `#0E9384` | Second chart series, reports and stock accents (fills and icons only: 3.8:1 on white) |
| `--tm-teal-text` | `#107569` | Teal used as text (5.6:1) |
| `--tm-attention` | `#F79009` | Only for "needs attention": low stock, parked records, device not synced. Never decoration |
| `--tm-warning-text` | `#B54708` | Warning text on light backgrounds (5.4:1); background `--tm-warning-soft` `#FFFAEB` |
| `--tm-success` | `#12B76A` | Status dots and fills ("synced", "online"); text uses `--tm-success-text` `#027A48` (5.4:1), soft `#ECFDF3` |
| `--tm-error` | `#D92D20` | Errors, blocked device, voids; text 4.8:1; soft `#FEF3F2` |
| `--tm-info` | `#2E90FA` | Info icons only; info text uses `--tm-info-text` `#175CD3`; soft `#EFF8FF` |
| `--tm-bg` | `#F8FAFC` | Page background |
| `--tm-surface` | `#FFFFFF` | Cards, tables, top bar |
| `--tm-surface-soft` | `#F1F5F9` | Table header, hover row, disabled inputs |
| `--tm-border` | `#E4E7EC` | Card and table borders (thin, as in the app) |
| `--tm-border-strong` | `#D0D5DD` | Input borders |
| `--tm-text` | `#101828` | Body text (17.8:1) |
| `--tm-text-2` | `#667085` | Labels, captions, secondary numbers (5.0:1) |
| `--tm-heading` | `#0B1F3A` | Page titles and KPI values |
| `--tm-nav` | `#0B1F3A` | Navy sidebar; nav text `#D0D5DD` (11:1); active item white on a light wash with a `--tm-nav-mark` `#84ADFF` edge and icon |
| `--tm-series-before` | `#C9D1DE` | "The period before" in the sales chart, always behind the blue bar, with a legend and a table view |

**Charts**: at most four series, in this order: primary `#155EEF`, teal `#0E9384`, navy `#0B1F3A`, grey `#98A2B3`.
More stores than four become a table, not more colours. Orange and red are never series colours; they stay status
colours. Money axes start at zero.

## Typography

**Inter** (OFL, served from `wwwroot/fonts`, no font CDN), weights 400 / 500 / 600 / 700. Numbers use
`font-variant-numeric: tabular-nums` so columns of pesos line up.

| Token | Size / line height | Weight | Use |
|---|---|---|---|
| `--tm-text-xs` | 12 / 16 | 500 | Badges, chart axis labels |
| `--tm-text-sm` | 14 / 20 | 400–500 | Table cells, captions, labels, nav |
| `--tm-text-md` | 16 / 24 | 400 | Body text, inputs, buttons |
| `--tm-text-lg` | 18 / 28 | 600 | Card titles |
| `--tm-text-xl` | 24 / 32 | 600 | Page titles |
| `--tm-text-2xl` | 30 / 38 | 700 | KPI values on the dashboard |

Peso amounts are written `₱12,345.00`; dates and times in the owner's time zone (Asia/Manila), "Dec 22, 2026 · 7:12 PM".
Text blocks stay under 72 characters wide.

## Spacing and layout

4-px base scale: `--tm-space-1` 4, `-2` 8, `-3` 12, `-4` 16, `-5` 20, `-6` 24, `-8` 32, `-10` 40, `-12` 48.

- **Shell** (`css/owner-shell.css`): navy sidebar 256 px with the places grouped (one list: `Portal/PortalMenu.cs`) and a count on Set-aside records. It narrows
  to 68 px icons (cookie `tm_menu`). A slim top bar holds the search (Ctrl K), the date and time of the business, and the owner's name with its menu (Profile, Plan
  and counters, Remembered devices, Sign out); the business stands under the name only when it differs. At 960 px and less the menu slides in.
  Content max width 1760 px, padding 24 px (16 px on phones). The provider portal keeps the bar, 240 px and 1440 px.
- **Never the same word twice**: no breadcrumb that repeats the menu and the title.
- **Page head**: title and one line on the left; period (segments) and store (menu) on the right: `PeriodStore.razor`.
- **Dashboard**: one lead panel, the net sales figure (48 px) with its chart, and right under it one panel of six totals split by hairlines, not six cards.
  Beside them "Needs attention", the counters and the latest five sales. Then payments and the tables by branch and by counter. No card is stretched to
  match its neighbour.
- **Reports**: a menu on the left by subject (Money, Stock, Accounts, By business); on narrow screens it is a row that scrolls.
  Every business page has the same order: totals, what sold, its own tables, low stock, on hand.
- **Edit pages**: a way back, cards in two columns, and a save bar that stays in view.
- **Phones**: table columns marked `wide` are hidden and their main facts move under the name (`narrow`). Nothing scrolls the page sideways.
- Gaps between cards 20 px; inside cards 20 px (16 px on phones).

## Shape and depth

Radius (owner asked for little rounding): `--tm-radius-sm` 6 px for buttons, inputs, chips; `--tm-radius-md` 8 px for
cards and tables; `--tm-radius-pill` for status badges only. Cards are flat with a 1 px `--tm-border`; the only shadow
is `--tm-shadow-pop` for menus, the quick search and chart tips.

## Components

- **Buttons** (height 40, 14 px text, 6 px radius): *primary* (blue fill, white text), *secondary* (white, strong border,
  dark text), *quiet* (text only, primary colour), *danger* (red fill, only for Block device). Hover darkens, focus
  shows a 2 px `--tm-primary` ring with 2 px offset, disabled is `--tm-surface-soft` with `--tm-text-2`.
- **Links**: primary colour, underline on hover.
- **Inputs and selects**: 40 px, strong border, focus ring as buttons; labels above, errors in red text under the field.
- **Cards**: white, border, 8 px radius, title row (18 px semibold + optional action on the right).
- **Totals panel** (`.kpis`): caption with an icon, value (24 px bold), one line that explains it.
- **Change** (`Delta.razor`): green "12% up", red "8% down", always with arrow and word. Compared with the period before *until the same
  time*, and the line below says so. Hidden when there is nothing to compare with.
- **Sales chart** (`SalesChart.razor`): bars drawn on the server, this period in blue in front of the period before in grey; tip on hover,
  "Show as a table" for every value.
- **Quick search**: pages, reports and actions by English and Tagalog words, products by name, serial numbers. Arrow keys and Enter.
- **Switch** for modules; ticks for lists of choices.
- **Tables**: 14 px cells, 44 px rows, small grey header without fill, first column bold, numbers right-aligned, hover row soft, no zebra stripes.
- **Status badge**: pill, soft background + text colour + dot. Counters (`DeviceState.cs`): Online (success, heard from in 5 minutes), Offline (grey, with the last
  sync), Blocked (error), Never synced (grey). `DeviceMark.razor` is the device's picture with the same colour as a dot; the word always stands beside it.
- **Empty state**: one line of text-2 and the next action; no illustrations.
- **Sign-in** (`AuthLayout.razor`, its own `css/sign-in.css`; owner's pick, Dec 29): the same look as the app's sign-in. Light above and navy below a wide
  curve, one blue card (at most 920 px, radius 28) with the logo in a white ring on a darker blue circle, and the form beside it: white pill boxes (48 px) with an icon
  and a placeholder (the name is in `aria-label`), the eye on every password box (`ShowPassword.razor`), a navy button. Behind the card the portal's own
  screens at half strength (`SignInBackdrop.razor`, sample figures only). Under it four strengths of the POS with icons for navy; words in
  `Portal/SignInMessages.cs`. The portfolio is a plain link in the last line. Phones: the logo over the card, strengths without their text. Terms and
  privacy read on white. The provider portal does not use this look.
- **Motion** belongs to the sign-in page only. The logo opens like a shop (awnings, goods, receipt) once, then prints a new receipt every 10 seconds.
  Only its own shapes move, and at rest it equals the file. Behind the card the bars grow a little and the latest sales roll by. The pause button and
  the system's reduced-motion setting switch it all off.

### Pop-up forms (Sprint 33)

Short forms open over their list; long work (a product's page, Receive delivery, a supplier's debts and payments) keeps its page. Every form still has its own
page, and works there without script. To make a form a pop-up:

- Rows have no *Edit* word: `data-row="{id}"` on the row opens its `.row-link` with a double click or double tap, also when that is a page. One click does
  nothing; Enter and screen readers follow the link. `<RowHint />` above the list says so. `data-under` holds the parent's id.
- Link: `data-popup-link` on the name and the *Add* button.
- Page: `<PopupHead Title Size>` (none 480 px, `mid` 560, `wide` 760) and `data-popup-part` on what goes in; `data-tab` makes tabs.
- Buttons in `.form-foot`: Cancel (`data-popup-cancel`), then Save; *Delete…* is `.popup-only .popup-delete`. The words after saving are `data-popup-done`.
- A form with steps: `data-step` sections and `js/steps.js` (Add product, docs/SPRINT-44.md). 560 px wide; with many boxes 980 px and three columns. One
  column on a phone. Without script it is one page.
- A long list to choose from: `<PickList>`, a box that opens a pop-up with a search box and groups (docs/SPRINT-46.md). Give it paths, "Animal feeds › Hog feeds".
- A list with a new name: `<GroupPick>`, a select with a **+** that asks the name in a small pop-up (`js/group-pick.js`).
- `.popup-only` and `.page-only` show something in one of the two. On a phone the pop-up is a sheet from the bottom with 48 px buttons.

`js/popup.js` does this. Its dialogs carry `data-page`; those standing in a page already (`data-popup="id"`, Sprint 32) belong to `portal.js`.

## Script and security

The Content-Security-Policy allows no inline styles or scripts: widths in bars are SVG attributes, helpers live in `wwwroot/js/portal.js`.
Pages, filters and menus work without script. The dashboard refreshes every 2 minutes while in use and stops 30 minutes after the last
click or key, so a portal left open still signs itself out.

## Imagery and icons

**The owner's icon set** (Dec 26, `wwwroot/icons`, names in `Portal/IconSet.cs`, the same files as in the POS app), shown with
`<Icon Name="sell" />`: 20 px navy and orange on light places, `Look="dark"` on navy and blue, `Look="tile"` (36 px, its own blue
block) inside a `.tile`. Used exactly as drawn, never redrawn or recoloured. **Material Symbols Rounded** (Apache-2.0) only for plain
signs the set lacks: arrows, close, menu, download, clock, phone, computer, POS device, block.
No photos, illustrations, gradients, glass effects or emoji. The only image is the TindahanMate mark: the owner's logo
file `wwwroot/favicon.svg`, used as it is (never redrawn or recoloured), 36 px beside the product name.

## Form tables (Sprint 23)

`table table--form` for lines with input boxes. Give each cell a `data-label`: on phones the row becomes a stacked block and shows it. `<tbody data-grow="100">`
adds an empty line when the last one is used (box names end in `.number`). `data-next` on a box: Enter, which a barcode scanner sends, goes to the next box.
Numbers are read with `FormNumbers`. A form that adds something carries a hidden `id` made with the page, so sending it twice adds it once.
