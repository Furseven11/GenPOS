# Sprint 27: no wasted space on the owner portal

Asked for by the owner on Dec 29, 2026, with screenshots of Home and Products: the same name three times, empty margins left and right, and
scrollbars that scroll nothing. Then: keep name, date and time on top, profile and sign-out behind the name, and show which devices are online. Owner portal only: no migration, no new package, no app update. Change class: **minor**.

- **Slim top bar** (52 px): search, date and time, and the owner's name. The clock is the server's time in the business's time zone, so a computer with a
  wrong clock shows it right. The breadcrumb is gone.
- **The name opens a menu**: Profile, Plan and counters, Remembered devices, Sign out.
- **Profile** (`/profile`): change the shown name and the password. A new password needs the present one, wrong tries count toward the sign-in lockout,
  it ends every remembered device, and an email tells the owner. The email address is shown but not changed here.
- **The name once.** The business stands under the owner's name only when it is different. The title of the first page is *Home*.
- **Wider pages**: up to 1760 px instead of 1440. The side menu is 256 px instead of 240, so *Computers & gadgets* fits.
- **Home**: the totals stand right under the sales figure, so a day without sales leaves no empty box. The latest five sales are beside them.
- **Scrollbars**: the hidden heading "Edit" stood 1 px outside every list and caused the bar under it. Lists still scroll where a small screen needs it.
- **Online or offline**: every device has a picture with a dot, green for *Online* and grey for *Offline*, always with the word. An open app syncs every
  2 minutes, so a device comes online within 2 minutes and is offline after 5 minutes of silence. Home and My branches look again every minute; Counters shows
  the time it was made. A device that was silent for 24 hours is still listed under "Needs attention". Before, a counter that was off since yesterday said "Uploading".

What only the owner portal has is in `wwwroot/css/owner-shell.css`; `app.css` is shared with the provider portal, which looks as before.
Tests: `PortalFrameTests`.
