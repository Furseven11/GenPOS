# Sprint 43: what a new branch sells

Asked by the owner on Dec 30, 2026: on *Add a branch*, say if it is a store, a carinderia or a computer store. Built on docs/SPRINT-42.md and goes out with it
(app 0.45.0). Change class: **minor**. No migration, no new package, no new database right. No change to receipts, totals or tax.

## What the owner sees

*My branches > Add a branch* asks **What does this branch sell?** with the services the business has: grocery and store selling, carinderia, fast food and café,
computers and gadgets. One or more can be ticked, at least one must be. With only one service in the plan nothing is asked. It can be changed later under *Branches and
modules*. E-wallet and recipes are not asked; they start as before and are switched there.

## Rules

- The branch and its services are saved together, or not at all.
- What was not ticked is off, also a service the business doesn't have yet: when it is bought later, the owner switches it on for this branch.
- **A new counter starts with what the owner ticked.** Before, a counter that was never asked *What does this branch sell?* started as a store only, so one in a
  branch with computers only would have had nothing to sell. The licence now also names what is switched on for the branch (`StoreOn`: rows of
  `platform.store_modules` that are on). An answer given on the counter itself goes first, as before.
- Branches from before have no such rows and stay as they are. A service that was switched off and on again on the portal has one, and counts as chosen.
- Needs app 0.45.0 on the counter. An older app has to be told once, under *App settings > What does this branch sell?*

## Test

1. Add a branch, tick only *Computers and gadgets*. *Branches and modules* shows the other three off.
2. Make a code for its first counter and join with it: the counter has Computers and gadgets, no Store and no Carinderia.

Tests: `PortalManagementPagesTests.Owner_adds_a_branch_as_far_as_the_plan_allows`, `ModuleTests`,
`DeviceToCloudTests.A_branch_added_on_the_portal_gets_its_own_counter_and_its_own_stock`. Not used on a real device yet.
