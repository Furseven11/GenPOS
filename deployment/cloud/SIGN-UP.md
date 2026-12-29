# Opening owner sign-up (Sprint 11)

Sign-up is **closed** until you do this. Do it only after [STEP-4-INTERNET.md](STEP-4-INTERNET.md) works: the portal opens at
https://pos.fourseventechnology.com and `PORTAL_REQUIRE_HTTPS=true`. Everything here is free.

## Before you open it

1. Have the **terms** (`/terms`) and **privacy notice** (`/privacy`) checked by a lawyer. They are drafts and say so. Send the
   changes; the text and its version are updated in the code (`Components/Pages/Legal`, `PortalLegal.Version`).
2. Upload the current installers and `manifest.json` to `/srv/tindahanmate/updates` (Step 4). New owners download the app from
   their link page; without the files it tells them to write to possupport@.
3. The server must hold no real data under test conditions you haven't finished: do the Step 1 to 3 tests in
   `docs/SPRINT-11.md` first.

## Settings

As `fursevenpos`, edit `/srv/tindahanmate/.env` with `nano`. Never paste these secrets into a chat or screenshot.

| Setting | Where it comes from |
|---|---|
| `SMTP_USER`, `SMTP_PASSWORD` | hPanel › Emails: `possupport@fourseventechnology.com` and its mailbox password. Keep the single quotes |
| `TURNSTILE_SITE_KEY`, `TURNSTILE_SECRET_KEY` | Cloudflare dashboard › Turnstile › Add widget, name TindahanMate, hostname `pos.fourseventechnology.com`, mode Managed |
| `PORTAL_ADMIN_EMAIL` | The address where you want to hear about new accounts and trials that end |
| `PORTAL_GOOGLE_CLIENT_ID`, `PORTAL_GOOGLE_CLIENT_SECRET` | Optional, README "Sign in with Google". For other people's Google accounts set *Audience* to **In production** |
| `SIGNUP_OPEN` | `true` last, when all of the above is filled |

Then run `install.sh` again. If something is missing, `tm-portal` doesn't start and its log names it:
`docker logs tm-portal --tail 20`. Setting `SIGNUP_OPEN=false` and running `install.sh` closes sign-up again; existing accounts
keep working.

Once the Turnstile keys are filled, the robot check is also on the sign-in page.

**Mail limit:** Hostinger lets a trial mailbox send 100 emails a day. The portal stops sign-up emails at 80 a day in all, 3 an hour
and 6 a day per address. If codes don't arrive, look in `docker logs tm-portal` for "Email not sent".

## Try it

1. Open `https://pos.fourseventechnology.com/signup` with an email address that has no account. The code arrives; set up the
   authenticator; the page then shows a link code.
2. Install the app on a **test** device, choose *Start offline*, then *Settings › Cloud account* and type the link code.
3. The portal opens on that business and *Devices* shows **Free trial** and its end date. You get a "new account" email.
4. Sign up again with the same address: the same page shows, and the email says that there is an account already.
5. Repeat step 1 with **Continue with Google**.

## Looking after accounts

Wrap these like the other admin commands (`sudo machinectl shell fursevenpos@ ...`). Every one is written to the audit log.

| Purpose | `tm-admin.sh ...` |
|---|---|
| All accounts: plan, state, end date, devices | `account list` |
| More trial days (an ended trial counts from today) | `account extend --email owner@example.com --days 15` |
| Move to the paid plan, no end date | `account set-plan --business CODE --plan PAID` |
| Paid until a date | `account set-plan --business CODE --plan PAID --days 365` |
| Add a module to one account, also for a time | `account add-module --business CODE --module fastfood --days 30` |
| Take a module away | `account remove-module --business CODE --module fastfood` |
| What modules an account has | `account modules --business CODE` |
| Stop new sales, or allow them again | `account suspend --business CODE`, `account resume --business CODE` |
| What each plan includes | `plan list` |
| Change the trial | `plan set TRIAL --days 45 --devices 2 --features credit` |
| Make another plan | `plan set TWOSTORES --new --name "Two stores" --stores 2 --devices 4 --features all --grace 7` |
| Lost phone (a forgotten password is reset on the sign-in page) | `portal-user reset --email owner@example.com`, only after you are sure it is the owner |

Devices take a change with their next upload (about 2 minutes while online). No command deletes records.
