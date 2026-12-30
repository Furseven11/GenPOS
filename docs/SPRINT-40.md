# Sprint 40: settings of each counter on the owner portal

The last of the four portal tasks of Dec 29, 2026. The owner sees and changes the settings of every counter on the portal. App **0.43.0 (54)** and server, built on
docs/SPRINT-39.md. Change class: **minor**. No migration in either database, no new package, no new database right.

## What the owner sees

- **Branches, Counter settings**: all counters with printer, lock, shift and discount limit. A double click (double tap) opens one counter; a double click on a line
  there opens the pop-up with that setting ready to type in.
- **Settings in the menu of Carinderia, Fast food & café and Computers & gadgets**: only what belongs to that service, for all counters of the branches that have it.
  The Store has none of its own.
- *Same for these counters* in the pop-up saves the same part for more counters. Not for the printer.
- *Settings* is also a button on Counters and on the page of one counter.

| Part | Settings |
|---|---|
| Sign-in and lock | Sign-in screen, sign in by itself, lock time, wrong PINs, shortest new PIN, how long an approval lasts |
| Shift and cash drawer | Shift needed, shared drawer, expected cash hidden, usual starting cash, short or over limit |
| Receipt printer | Network printer (address, port) or none, paper width, drawer on a cash sale |
| Discount and receipt | Largest discount without a manager, last line of the receipt |
| Carinderia | New orders start as, kitchen tickets, tips |
| Fast food & café | When an order is late, kitchen ticket by itself |
| Computers & gadgets | Days of a quotation and a reservation, salesperson, rule about deposits |

## Rules

- Nothing changes on any counter until the owner saves something. Each counter sends its own settings after the update to 0.43.0; before that the portal names it.
- A Bluetooth or USB printer is chosen on the counter itself. The portal shows it and can change its paper and drawer. Changed to another kind of printer on the
  portal, only the counter can go back to Bluetooth or USB.
- One part is one unit. When the owner and an offline counter changed different parts, both stay. When both changed the same part, the owner's stands. A change
  that arrives too late is listed under *Lost edits* (also when the counter could keep it and sent it again).
- An offline counter shows *Waiting for the counter* until it has been in contact.
- Who may do it: the owner on the portal; on the counter whoever may change settings, as before. Both are logged (portal audit log, *Logs* of the counter).
- Only on the counter: payment methods, service charge, delivery channels, add-ons, kitchen stations, menu board, BIR registration. Per branch or business
  elsewhere: the last-piece check, wallets and fees (docs/SPRINT-31.md).

## How it works

One master record of the kind `counter_settings` per counter, with the counter's id. Before each upload the counter compares its settings with the last ones it shared
(`sync.counter_settings` in its app settings) and sends them when different (`device.counter_settings`). The server takes the id from the device that sent it and sends
the record to that counter only. The portal saves with the version it showed, so an old page is refused.

`CounterVersion` in the record is the counter's last upload that is in it. With it the counter knows what the owner had on the screen: an upload that came too late
is not in it, so its own change is kept and sent again, above the version the server lifts to. `CounterSettings.Take` (Domain) does the merge part by part. The printer
and the sign-in pause are in the app's Preferences (`ICounterHardwareSettings`); the rest are the versioned settings the counter always had.

To add a setting: a property in its part in `CounterSettings.cs`, `CurrentAsync` in `CounterSettingsSync`, a row in `CounterSettingWords`, a box in
`CounterSettingsPopup.razor`.

## Installing and testing

Server first, then the app on every counter. Then:

1. Open the app and wait two minutes. *Counter settings* shows the counter with the settings it has.
2. Change *Lock when not used* to 2 minutes on the portal. The counter locks after 2 minutes.
3. Change *Usual starting cash* on the counter. After the next sync the portal shows it.
4. Turn the counter's internet off, change something on the portal (*Waiting for the counter*), turn it on again.

Tests: `CounterSettingsTests`, `DeviceToCloudTests.CounterSettings`, `PortalManagementPagesTests.CounterSettings`. Not used on a real device yet.
