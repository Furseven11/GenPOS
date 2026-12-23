# Sprint 17: the 12 things of an admin page

On Dec 23, 2026 the owner gave a short video as the reference for the provider portal: "Your app needs a second app, build these 12 things
into it". It lists functions, not a look. Server only: no app version, no change to records, totals, numbering or tax.

## 1. The list

| # | In the video | In the provider portal |
|---|---|---|
| 1 | Users | *Clients* (Sprint 16) |
| 2 | The day they signed up | **New:** *Joined* in the list |
| 3 | Their last login | **New:** *Last sign-in* in the list, the newest of the client's own sign-ins to the owner portal |
| 4 | What plan they're on | *Plan* with its end date |
| 5 | Search | Name, number, email, business code, **new:** owner's name and mobile number |
| 6 | See what they see | *Quick actions*. View only, and only after the client's owner allows it for 1 hour (Sprint 16 §1). Not loosened |
| 7 | Password reset | *Quick actions*. Emailed to the owner only |
| 8 | Refund | **Left out.** The system records no payments from clients, so there is nothing to refund |
| 9 | Block | *Quick actions* (client) and *Block* on a device |
| 10 | Errors and who hit them | **New:** *Problems* |
| 11 | An off switch | **New:** *Features*, for all clients. One client's modules are on their own page |
| 12 | A log of every change | *Activity log*, now with icons |

Only the provider can open it: through SSH, password and authenticator code (Sprint 16).

## 2. Problems

- Set-aside uploads, devices without an upload for 24 hours, pages of the owner portal and requests from devices that failed, links that wait
  more than 15 minutes to be emailed, locked sign-ins. Failed pages and requests show for 30 days and are deleted after 90.
- **No client data.** The text of an error can hold a value out of a record. For uploads the database turns it into one of five fixed words
  before the portal gets it. For failed pages only the route as written in the code and the kind of error are stored, one row a day per
  client, page and kind.
- Not known here: errors inside the app on a device. The app keeps those in its own crash log.

## 3. The off switch

- For when a feature breaks. Recipes, e-wallet/load/bills, utang, suppliers, product import and central management. The authenticator code is
  asked for each change, and it is logged.
- Devices take it with their next licence (their next contact with the cloud). A device without internet keeps the feature until then.
- What a client bought and each store's own switches are not touched, so switching it on again brings everything back as it was.
- Store, carinderia, fast food and computers can't be switched off for everyone; the database refuses it too. A client who has only that
  one could not sell.

## 4. How it is built

`platform.stopped_features` and `platform.server_errors`, both written only through functions (`platform.log_error`,
`provider.set_feature_stopped`). `AccountInfo.Includes` = bought and not stopped; the licence sends a stopped feature in its existing `Off`
list, so apps from Sprint 12 on understand it. `ServerErrors.cs` is shared by the Cloud API and the owner portal. New functions for `tm_provider`:
`client_contacts`, `problem_list`, `stopped_features`, `set_feature_stopped`.

## 5. Test checklist

Install as in `deployment/cloud/README.md` (this branch holds Sprint 16 too), then on the provider portal:

1. *Clients*: *Joined* and *Last sign-in* are right for your own business. Click *Last sign-in*: the newest is on top.
2. Search a client by mobile number.
3. A client's page: the three *Quick actions* open the right page.
4. *Problems*: turn a test device's internet off for a day; it shows as *A device stopped uploading*.
5. *Features*: turn *Recipes and ingredients* off. It asks your code. The owner portal's *Stores and modules* says *Paused by your provider*, and after
   an upload its screens are gone on a test device.
6. Turn it on again. After the next upload everything is back.
7. *Activity log* shows both changes.
