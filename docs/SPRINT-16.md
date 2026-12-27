# Sprint 16: provider portal

The provider (Fourseventechnology.com) manages every client in one place: client 0001, 0002 and so on. The owner asked on Dec 23, 2026 for
the most secure approach, with each client's privacy protected. Server only: no app version, no change to records, totals, numbering or tax.

## 1. Rules

1. **The provider sees service facts, not records.** Plan, modules, end date, limits, stores, devices, uploads, owner's email. Never sales,
   stock, customers or staff.
2. **Records open only when the client's owner allows it.** The provider asks with a reason; the owner answers in *Support access* on their own
   portal. Then: 1 hour, view only, totals, sales, end-of-day and stock. The owner sees every page opened and can stop it at any time. An
   unanswered request ends after 3 days. Customers, staff, expense descriptions and uploads are never part of a visit.
3. **PostgreSQL enforces both.** Login `tm_provider` has no right on any client table, only on its own tables and functions. Login
   `tm_visit` is read-only on some columns of 11 tables, and its security rule needs a running visit of that one business. The website
   can't switch either off.
4. **Not on the internet.** It answers on the server's own 127.0.0.1, opened through SSH with the server's SSH key. Since Dec 27, 2026 (owner's
   request) it can also be opened on the office network and its VPN, encrypted, at `https://192.168.1.78:5443`: only by the devices on the
   owner's list, off until switched on. The password and the authenticator code are asked either way.
5. **The code is asked again** to suspend or resume a client, block a device or reset an owner. A code works once; 5 wrong ones lock the
   sign-in for 15 minutes. A session ends after 30 minutes without use.
6. **The provider never knows a client's password or link.** The only link the provider sees is the first one of a client that has no records
   yet; it stops working once there are records. Every other link is emailed to the owner by the owner portal.
7. **Everything is logged** in the append-only, hash-chained audit log, in the same transaction as the change. Phone numbers and notes stay
   out of the log.

## 2. Trials and Google

- A trial client gets a number like everyone else, a *Trial* label and an end date. Owners who sign up by themselves will show up too, once public
  sign-up opens; it stays closed. 30 days from the first linked device, 1 store, 1 device, one trial per device, as in Sprint 11.
- *Extend* adds days; *Move to a paid plan* changes plan, end date and limits. Records stay.
- Google sign-in is for store owners only and still asks their authenticator code. The client page shows whether Google is linked; a reset
  unlinks it. The provider portal has no Google sign-in.

## 3. How it is built

| Part | What |
|---|---|
| `src/Clients/UniversalPOS.Provider` | The website. Own process, sign-ins, cookies, keys and database logins. Look and two helpers come from the owner portal at build |
| `UniversalPOS.Application/Provider` | `ProviderClientsHandler`: every action and its log line |
| `ProviderFunctions.cs` | One database function per read or change; the only thing `tm_provider` can call |
| Owner portal | `/welcome` (link), `/support-access`, a notice on every page while a request waits or a visit is open, and the mailer |
| Migrations | cloud `S16_ProviderPortal`, portal `S16_OwnerInvites`, provider `S16_Provider…` |
| Server | `tm-provider` on its own network with PostgreSQL only; volume `tm-provider-keys`, in the backup |

Not here on purpose: changing an owner's email or a plan's contents (server commands), making device codes (a code would let the provider
download a client's data; the owner makes it), prices and payments.

## 4. Install and first sign-in

See `deployment/cloud/README.md`, *Provider portal*.

## 5. Test checklist

Use a made-up client, not a real one.

1. On the office PC: open the tunnel, open `http://localhost:5084`, sign in with the temporary password, choose your own, scan the QR code.
2. `http://192.168.1.78:5084` and `https://pos.fourseventechnology.com:5084` must **not** open. `https://192.168.1.78:5443` opens only on a PC on the list (`sudo tm-admin-portal list`).
3. *Clients* shows your own business with a number, plan and devices.
4. *Add a client* with an email of yours, plan Free trial. Copy the link, open it in a private window, choose a password, set up the authenticator.
   The link must not open a second time.
5. On the client's page: extend by 5 days, switch a module on, save a note. Check *Activity log*.
6. *See what they see* on your own business: ask with a reason. Nothing may show yet.
7. On the owner portal: the notice shows on top. *Support access* › *Allow for 1 hour*. The records open on the provider portal.
8. On the owner portal: *Stop now*. Refresh the provider page: closed.
9. *Suspend this client* (Quick actions) on the made-up client: it asks the code. Then *Resume*.
10. *Send a sign-in reset* (Quick actions) to its owner: the email arrives at that address (needs `SMTP_PASSWORD` on the server; without it the page says the link waits).

## 6. Before the first paying client

A written service agreement with each client (RA 10173 IRR, Section 44) and a line on support visits in the privacy notice. To be checked by
the owner's lawyer or data privacy adviser.
