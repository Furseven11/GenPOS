# Sprint 22: "Forgot your password?" on the owner portal

Asked for by the owner on Dec 28, 2026. Portal only: no migration, no new package, no app update. Change class: **minor**.

## 1. What it does

1. The sign-in page has *Forgot your password?*. The owner types the email they sign in with.
2. If it has an account, an email with a link arrives. The link works **once, for 60 minutes**.
3. The owner chooses a new password (at least 12 characters), then signs in with it **and the authenticator code**, as before.
4. A second email says that the password was changed.

A lost phone is not solved by this, on purpose: someone who can read the owner's email must not get in with that alone. Use
*Send a sign-in reset* on the provider portal, or `tm-admin.sh portal-user reset`.

## 2. Rules

- The page says the same, equally fast, for every address. The account is looked up after the page has answered.
- 3 emails an hour and 6 a day per address, counted together with sign-up emails; 80 a day in all (the mailbox allows 100).
  30 forms per 5 minutes per internet address. The robot check is asked when Turnstile is on.
- The link is an ASP.NET Core Identity token tied to the account's security stamp. A changed password ends every link at once,
  so nothing is stored in the database.
- A changed password lifts the lock after 5 wrong tries. Other open sessions end at their next check, within 30 minutes.
- An owner who never finished first setup, on an address that was never proved, gets no link (it may be a stranger's address). The provider
  sends that owner a new link.
- In the audit log: `portal.password_link_sent`, `portal.password_link_refused`, `portal.password_changed`.
- Needs the mailbox (`SMTP_USER`, `SMTP_PASSWORD`). Without it the page says to write to possupport@.

## 3. Test

On the live portal (owner, Dec 28: portal work skips Beta while only testers use it).

| # | Do | Expected |
|---|---|---|
| 1 | Sign-in page, *Forgot your password?*, type your email | "Check your email" |
| 2 | Open the email (look in Spam too) and its link | "Choose a new password" with your email on it |
| 3 | Type a new password twice, *Save the new password* | The sign-in page says it is saved; a second email arrives |
| 4 | Sign in with the new password | The authenticator code is asked, then the portal opens |
| 5 | Open the link from the email again | "This link doesn't work" |
| 6 | *Forgot your password?* with an address that has no account | The same "Check your email" page, and no email |

## 4. Tests in the repository

`PortalPasswordResetTests`: the whole way with the code still asked, same page for unknown addresses, limits, links that ended, were used or
belong to another owner, unproved addresses, and a server without a mailbox.
