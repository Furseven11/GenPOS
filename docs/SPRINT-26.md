# Sprint 26: sign-in page and "Remember this device" on the owner portal

Asked for by the owner on Dec 29, 2026: a livelier sign-in page with the logo moving, messages, a link to the portfolio, and no authenticator
code at every sign-in. Portal only: no migration, no new package, no app update. Change class: **minor**.

## 1. Sign-in page

- The logo is the owner's file, shape for shape (`LiveLogo.razor`; a test compares it with `favicon.svg`). The awnings come down, the goods appear,
  a receipt is printed. Then a new receipt every 10 seconds. *Stop animation* switches it off, and so does the reduced-motion setting of the device.
- The form is on a wide white card that lies over the right edge of the navy panel, with a mail and a key icon in the boxes. The eye shows the password; it is
  hidden again when the form is sent. All password boxes of the owner portal have it.
- In the panel three messages take turns, and the footer links to the portfolio. The words are in
  `Portal/SignInMessages.cs`. The link is <https://fourseventechnology.com/portfolio/>; `PORTAL_PORTFOLIO_URL` in the server's `.env` changes it.

## 2. Remember this device

1. At the code, the owner can tick *Remember this device for 15 days*. It is only ticked beforehand if the owner
   ticked *Remember this device* on the sign-in page. Nothing is remembered before the code is accepted.
2. In that browser the next sign-ins ask only for the email and password, or Google. After 15 days the code is asked once more.
3. *Remembered devices* (account menu, top right) lists them with the last sign-in. *Forget* one, or *Sign out everywhere else* after a loss.

Rules:

- The password is always asked. The cookie alone opens nothing.
- The 15 days (30 until Dec 29) count from the code and are not made longer by use. `PORTAL_REMEMBER_DAYS` changes them (0 = off; at most 90). A shorter time counts at once, also for devices remembered before.
- A new password, a sign-in reset, a new authenticator or a newly linked Google account ends every remembered device at once.
- At most 10 per owner; the one unused the longest goes first.
- Kept with the owner's sign-in data (Identity's `AspNetUserTokens`): hash of the secret, kind of browser ("Chrome on Windows"), dates.
- Clearing the browser's cookies, or a private window, means that the code is asked again.
- Audit log: `portal.device_remembered`, `portal.device_forgotten`, `portal.signed_out_everywhere`, and `portal.signed_in` with "remembered device".
- The provider portal is unchanged: its code is asked every time.

## 3. Test

| # | Do | Expected |
|---|---|---|
| 1 | Open the sign-in page | The logo puts itself together and prints a receipt |
| 2 | *See our portfolio* | The portfolio opens in a new tab |
| 3 | Sign in, tick *Remember this device*, type the code | The portal opens |
| 4 | Sign out, sign in again | Only email and password |
| 5 | Sign in on another phone or browser | The code is asked |
| 6 | Account menu, *Remembered devices*, *Forget*; sign out and in | The code is asked again |

## 4. Tests in the repository

`PortalRememberedDeviceTests` (asked unless ticked, other browsers and owners, changed cookies, 15 days, a shorter setting, new password, forgetting, signing out
elsewhere, switched off) and `SignInPageTests` (logo, portfolio link).
