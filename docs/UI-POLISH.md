# UI polish: sign-in, header, scanning, messages, loading and dates (app 0.17.0)

Owner request, Dec 19, 2026. An incremental change: same palette (docs/SPRINT-08c.md), same screens and rules, no
database migration, no new package, no receipt or BIR change.

## What changed

| Area | Behaviour | Where |
|---|---|---|
| Version | One source: `ApplicationDisplayVersion` in `UniversalPOS.App.csproj`. `IAppEnvironment.DisplayVersion` gives X.Y.Z (Windows' 4th part dropped); start, sign-in, lock, sidebar and Home all read it. Bump only the csproj. | `Services/Ui/MauiUiServices.cs` |
| Sign-in / lock | Card layout, version badge, errors under the PIN box, spinner button, skeleton while names load. | `Pages/SignInPage.xaml`, `Pages/LockPage.xaml` |
| Sign-in and lock look (Dec 25, every device Dec 29) | One page each for all devices. `Controls/SignInFrame.cs` holds the look and fits it to the window: wide (from 840, wider than high) puts the logo beside the form, upright puts it over the card, low upright leaves it out. The pages give only the form. Parts: `LogoBadge`, `PinKeys`, `CurvedBand`, `PillEntry`, `SignIn…` styles. | `Pages/SignInPage.xaml`, `Pages/LockPage.xaml` |
| Auto sign-in | After the user stops typing for the set pause, one attempt through the same `SignInHandler` (lockout, audit and hashing unchanged). Starts only at the minimum PIN length (password: 10). Enter and the button still work; one attempt at a time; a PIN shorter than 6 is refused without using an attempt. Pause: Security settings › "Sign in by itself", this device only (Preferences `signin.auto_delay_ms`; Off / 1 / 1.5 / 2 s, default 1.5 s), saved only after the settings save passes its permission check. | `ViewModels/AutoSubmit.cs`, `SignInViewModel`, `LockViewModel` |
| Into Home | Sign-in loads store, role and menu rights first and keeps "Signing in…" on show until Home stands. No fade between them: it left a plain window while Home was loading (docs/SPRINT-46.md). | `AppChrome.IsFresh`, `ChromeLayout`, `CommandRunner.ReadAsync` |
| Header clock | One app-wide timer that wakes at each minute; branch time zone (`branches.time_zone`, default Asia/Manila), device zone if unknown. Full date from 1000 dp, time only from 600 dp, inside the profile menu on phones. | `AppChrome.StartClock` |
| Profile menu | Initials button (name from 1360 dp). Menu: name, role(s) at this store, store, date/time, PIN, password and fingerprint, Lock screen, Sign out (asks first; `SignInHandler.SignOutAsync`, then Sign in with a fresh back stack). | `ChromeLayout.BuildProfileMenu`, `Application/Identity/CurrentUserProfile.cs` |
| Scanning | The barcode icon is the one scan button (Sell, Price check, product barcode boxes, PO add item). Camera on Android devices with one; elsewhere a hint toast. Hardware scanners type into the box as before. One camera screen at a time; it closes on Back, Cancel, the first code, or when the app goes to the background. | `PageViewModel.ScanWithCameraAsync`, `Services/CameraScanner.cs` |
| Messages | `INotifier`: toasts (success, info, warning, error; icon + colour + words; 4 s, 7 s for warnings/errors; same text not repeated; close button; screen-reader announcement) and confirm dialogs. Field mistakes stay next to the field. Technical details are logged by `CommandRunner`, never shown. | `Services/Ui/Notifier.cs`, `Controls/ToastHost.cs` |
| Loading | `LoadingButton` (spinner, disabled while its work runs). A thin moving strip under the top bar while the screen's command runs (hidden under 300 ms), and "taking longer than usual" after 5 s (`PageViewModel.IsSlow`). No invented percentages: backup keeps its real progress bar. | `Controls/LoadingButton.cs`, `Controls/BusyStrip.cs` |
| Dates | `DateField` opens the calendar instead of typing YYYY-MM-DD: expenses, PO expected date (optional, clearable), reports from/to and month, BIR PTU/accreditation/discount dates. It writes the same text the screens already check. | `Controls/DateField.cs` |
| PO add item | Suggestions by name, SKU or barcode as you type (250 ms pause, no busy lock); exact barcode first. Enter or a scan picks an exact barcode at once; a half-typed barcode never picks an item by itself. | `PurchaseOrderViewModel`, `StockPickerViewModel.SuggestAsync` |
| Focus | Every text box turns light blue while focused (visible keyboard focus). | `Styles.xaml` |

## Design notes

- Hardware scans are **not** de-duplicated by time: scanning the same item twice on purpose adds 2. Duplicate camera
  reads cannot happen because the camera closes on the first code and only one camera screen can be open.
- Toasts appear in the `ToastHost` of the screen on show (the app frame has one; sign-in and lock add their own).
  With no host, errors and warnings fall back to a dialog.
- Success toasts only after the Application command returned (the save is in the database). Receipt printing stays
  separate from the sale: a printer failure shows "Print again" and never undoes the sale.
- Reduced motion: Android animator scale 0 ("Remove animations"), Windows "Animation effects" off.

## Test on the PC and a phone (not run in the cloud: MAUI screens need a device)

1. Sign in: tap a name, type the PIN and stop. It signs in after about 1.5 s; Home opens with the clock and initials.
2. Type a wrong PIN and stop: the error shows under the box, the box clears, typing again hides the error. Repeat
   until lockout: the lockout message is the same as before.
3. Security settings › Sign in by itself › Off › Save. Sign out: now only Enter or Sign in signs in.
4. Profile menu: name, role and store are right; *PIN, password and fingerprint* opens; Lock shows the lock screen (auto unlock works);
   Sign out asks first, then Back does not return to a signed-in screen.
5. Header time matches the clock; change the PC's time zone: the header still shows store (Manila) time.
6. Sell on a phone: tap the barcode icon, deny camera permission: a warning toast; allow it: the scan adds the item
   once. On Windows the barcode icon shows a hint; the USB scanner still adds items.
7. Expenses, PO, Reports, BIR registration: the date boxes open a calendar; the PO date can be cleared.
8. New purchase order › type 2+ letters of an item: suggestions appear; scan or type a full barcode + Enter: the item
   is chosen. Barcode icon on a phone opens the camera.
9. Save a product, record an expense, hold a cart: one toast each.
10. Phone width (~411 dp) and Z108 portrait: sign-in card, header and profile menu fit.
11. Turn animations off (Android Developer options › Animator scale off; Windows › Accessibility › Animation effects
    off): no fades, everything still appears.

## Not done (known limits)

- Skeleton rows (`controls:SkeletonList`, shown only while a list's first load takes over 300 ms) are on Products, Stock,
  Sales, Customers, Suppliers, Purchase orders and Reports. Other lists show the loading strip.
- Action results ("saved", "voided", "PIN changed", stock posted…) are toasts on every screen. These stay inline on
  purpose because the user needs them after the toast is gone: empty-list notes, search counts, saved-file paths,
  backup results, shift close and Z-reading summaries, and e-wallet "Give ₱…" amounts.
- Confirm dialogs use the system dialog (accessible on both platforms) rather than a custom-styled modal.
- No automated UI tests exist for the MAUI app; the cloud check compiles the app's C# and XAML, and CI builds Android
  and Windows.
