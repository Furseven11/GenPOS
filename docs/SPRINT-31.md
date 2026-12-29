# Sprint 31: e-wallet setup on the owner portal

The owner asked on Dec 29, 2026 whether the e-wallet part was already on the portal, and said yes to a page where wallets, billers and service fees are
set once for all counters. Recording cash-in, cash-out, load and bills payments stays on the counter, because the money moves there.
Change class: **minor** (to be confirmed, see COMPLIANCE-PH.md). Needs the server update **and** app 0.38.0. No server migration and no new package.

## The page

*E-wallet & bills, Wallets & fees* (`/ewallet`): the store's wallets with their low-balance warning, the fee of each kind of service (none, by amount or
percent, with an example that follows the typing), how cash-out fees are paid, from which amount the customer's name is asked, and the services and
billers with the wallet they use and the load commission. Owners without the module don't see it.

Everything shows as plain lists in straight columns. A double click or double tap on a line (or Enter on its name) opens a pop-up with only that line's boxes (`/ewallet?edit=fee.CashIn`), in the shared
pop-up of docs/SPRINT-32.md. A save sends only that line, and the others stay as they are. *Use on all counters* shares the setup as it is.

## Rules

- **Nothing changes until the owner's first save.** Before it, every counter keeps its own setup. The page starts from the newest setup a counter
  uploaded, plus the wallets and services that only other counters have, or from the standard setup.
- After the first save there is one setup for the business: master record `service_settings`, whose id is the tenant id. Every counter on app 0.38.0 or
  later takes it, and a change on a counter reaches the portal and the other counters.
- The server wins. A counter that changes an older version, never took the shared setup, or runs an older app loses its edit, which is listed under
  *Lost edits*. Two owners saving at once: the second is asked to look again.
- Wallets and services are switched off, never removed, so old entries keep their names. Balances are not part of the setup and stay per counter.
- Fees for one provider only, which the page doesn't show, are kept as they are.
- The server takes the business from the sign-in and checks everything again. Each save is in the audit trail (`service_setup.saved`).

Device migration `S31_ServiceSetup` changes no table. It resets the download position once, so that a counter updated after the first save still gets it.

## Installing

1. The server, after a backup. 2. App 0.38.0 on the counters. 3. The owner opens *Wallets & fees*, checks it and saves once.
The page names the counters that still need the app update. Then bring Beta to the same version.

Owner's test: change the cash-in fee on the portal, sync the counter, and see the new fee under *Cash-in*. Then change a fee on the counter and see it on
the portal.

Tests: `DeviceToCloudTests.ServiceSetup`, `PortalManagementPagesTests.ServiceSetup`, `EServicesDomainTests`.
