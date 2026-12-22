# TindahanMate portal — design system

The owner's web portal (Sprint 10 Step 2): sales across stores, devices and sync health, read-only at first.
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
| `--tm-nav` | `#0B1F3A` | Navy sidebar; nav text `#D0D5DD` (11:1), active item white on `--tm-primary` |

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

- **Shell**: navy sidebar 240 px (icons + labels; collapses to a top menu button under 960 px), white top bar 56 px
  with page title, store picker, period picker and the signed-in owner. Content max width 1280 px, padding 24 px
  (16 px on phones).
- **Dashboard**: one row of 4 KPI tiles (sales, sales count, voids and returns, gross profit when allowed), then a
  chart card and a "needs attention" card side by side, then tables. On phones everything stacks, KPIs 2 per row.
- Gaps between cards 16 px; inside cards 20 px.

## Shape and depth

Radius (owner asked for little rounding): `--tm-radius-sm` 6 px for buttons, inputs, chips; `--tm-radius-md` 8 px for
cards and tables; `--tm-radius-pill` for status badges only. Cards are flat with a 1 px `--tm-border`; the only shadow
is `--tm-shadow-pop` for menus and dialogs.

## Components

- **Buttons** (height 40, 16 px text, 6 px radius): *primary* (blue fill, white text), *secondary* (white, strong border,
  dark text), *quiet* (text only, primary colour), *danger* (red fill, only for Block device). Hover darkens, focus
  shows a 2 px `--tm-primary` ring with 2 px offset, disabled is `--tm-surface-soft` with `--tm-text-2`.
- **Links**: primary colour, underline on hover.
- **Inputs and selects**: 40 px, strong border, focus ring as buttons; labels above, errors in red text under the field.
- **Cards**: white, border, 8 px radius, title row (18 px semibold + optional action on the right).
- **KPI tile**: caption (14 px, text-2), value (30 px bold, heading colour, tabular), change line (14 px: green "up",
  red "down", always with an arrow icon and the word, never colour alone).
- **Tables**: 14 px cells, 44 px rows, soft header row, numbers right-aligned, hover row soft, no zebra stripes.
- **Status badge**: pill, soft background + text colour + dot: Synced (success), Waiting (warning), Parked or Blocked
  (error), Never synced (grey).
- **Empty state**: one line of text-2 and the next action; no illustrations.
- **Sign-in**: centred 400 px card on `--tm-bg`, logo mark and "TindahanMate POS", email, password, then the
  authenticator-code step.

## Imagery and icons

**Material Symbols Rounded** (Apache-2.0, the app's set), 20 px in tables and nav, 24 px in KPI tiles, served locally.
No photos, illustrations, gradients, glass effects or emoji. The only image is the TindahanMate mark.
