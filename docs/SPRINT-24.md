# Sprint 24: profit of all counters in one place

Asked for by the owner on Dec 28, 2026: one place to monitor the profit of every POS device, from the store, the café and so on. Server only: a new page
*Profit* on the owner portal. No migration, no new package, **no app update**. Change class: **minor**.

## 1. What the numbers mean

| Word | Meaning |
|---|---|
| Income | Sales less returns and VAT, plus load, e-wallet and bills commission. Voided sales are left out |
| Costs | Cost recorded on the sale (average cost at that moment), less that of returns, plus delivery-app commission |
| Gross profit | Income less costs |
| Expenses | What was recorded under Expenses, by the date it was spent; voided ones are left out |
| Profit after expenses | Gross profit less expenses |

- Expenses belong to a branch, not to a business or counter, so *After expenses* is shown for everything, a branch and a day only.
- The commission of load and bills is on no receipt. *Reports › Profit & payments* and the dashboard leave it out, so this page is higher by that amount.
- Damaged, lost and used stock is not taken off, as in every other profit report.

## 2. How a sale is sorted

The rules of the business reports (docs/SPRINT-15.md), but each line counts **once**, so the parts add up to the total:
fast food by its order code, carinderia by its order type, the rest is Store or Computers and gadgets. An item that belongs to both of these counts under Store
here, while its amount is in both business reports. Service fees (`SVCFEE`) and commission are E-wallet & bills. A sale whose items never came is *Not sorted*.
A return counts at the counter that took the item back.

## 3. Sales without a cost

A counter records the average cost it knows. Before app 0.34.0 each counter knew only its own deliveries, so one that sold an item received on another counter
recorded a cost of **zero**, and its profit is too high. It still happens for an item sold before it was ever received, for a menu item without a recipe, and for
items not counted in stock. Updating the app does not correct older sales.

Completed sales are never changed (CLAUDE.md §3). The page shows the amount next to every figure it affects and lists the items with the reason. For stock items it
gives an estimate: quantity times the branch's average cost of today. The estimate is **not** taken off the profit.

Not detectable: a cost that is wrong but not zero, for example a recipe where only some ingredients have a cost, or a counter's own average before 0.34.0.

## 4. Where

`PortalProfitHandler` (Application/Portal/PortalProfitPage.cs), `ProfitDaysAsync` and `ProfitLinesAsync` in `PortalReportQueries`, `Profit.razor`.
*Last month* is a new period, offered on this page only (`PortalPeriod.Usual` is what the others offer).

## 5. Test on the live portal

| # | Do | Expected |
|---|---|---|
| 1 | Open *Profit*, *This month* | Gross profit equals *Reports › Profit & payments* for this month, plus any load and bills commission |
| 2 | Sell one item with a known cost on a counter, reload after a few minutes | Its branch, business and counter each go up by price less VAT less cost |
| 3 | Look for the orange line | It names items sold without a cost; a new sale of an item received with a cost is not added |
| 4 | Pick one branch | Only its counters, with its own expenses |

## 6. Tests in the repository

`PortalProfitTests` (parts add up, other accounts stay out, missing costs, last month across midnight, the real page), `PeriodTests`.
