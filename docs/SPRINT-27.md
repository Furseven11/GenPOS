# Sprint 27: no wasted space on the owner portal

Asked for by the owner on Dec 29, 2026, with screenshots of Home and Products: the same name three times, a top bar with little in it, empty margins
left and right, and scrollbars that scroll nothing. Owner portal only: no migration, no new package, no app update. Change class: **minor**.

- **No top bar on computers.** The search is on top of the side menu and the account at its foot. Phones and tablets (960 px and less) keep a slim bar with
  the menu button, the business name and the search.
- **The name once.** The account shows the business, and under it the owner's name only when that is different. The title of the first page is *Home*.
- **Wider pages**: up to 1760 px instead of 1440. The side menu is 256 px instead of 240, so *Computers & gadgets* fits.
- **Home**: the totals stand right under the sales figure, so a day without sales leaves no empty box. The latest five sales are beside them.
- **Scrollbars**: the hidden heading "Edit" stood 1 px outside every list and caused the bar under it. Lists still scroll where a small screen needs it.
- **Counters** say *Online* (heard from in the last 5 minutes), *Offline* with the time of the last sync, or *Not syncing* after 24 hours. Before, a counter
  that was off since yesterday said "Uploading".

What only the owner portal has is in `wwwroot/css/owner-shell.css`; `app.css` is shared with the provider portal, which looks as before.
Tests: `PortalFrameTests`.
