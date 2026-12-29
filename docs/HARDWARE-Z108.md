# Target device — ZCS Z108 Smart Android POS

Manufacturer: ZCS (Shenzhen). Product page: https://szzcs.com/products/-POS-Terminal/z108-8inch-395-desktopportable-android-pos.html

## Published specs (configurations vary — confirm the owner's unit)

| Item | Spec |
|---|---|
| OS | Android 13, 14 or 15 |
| CPU / memory | Octa-core up to 2.3 GHz; 3 GB + 16 GB, 4 GB + 32 GB or 4 GB + 64 GB |
| Main screen | 8-inch touch, 800 × 1280 (portrait-first) |
| Customer display | 2.6-inch secondary screen (mirror or separate content) |
| Printer | Built-in thermal, **58 mm or 80 mm** (model option), optional black-mark |
| Scanner | Optional barcode scanner or 5 MP camera; hardware **scan button** |
| Connectivity | Wi-Fi, Bluetooth, Ethernet, GPS; 4G optional |
| Ports (published) | USB (Type-C), RJ11, RJ12, RJ45 |
| Ports (**owner's unit, from photo of rear panel**) | RJ45 (Ethernet), **RS232** serial, **2 × USB-A**, **RJ12** (likely cash drawer), one further port at the right end (unlabelled in photo). Label: "Smart POS, Model Z108, DC in 5V ⎓ 2A". Printer paper exit on top. |
| Other options | NFC (14443 A/B, MIFARE, FeliCa), RFID, PSAM/SIM slots |
| Battery | Removable 7.6 V 3600 mAh |

## SDK status

ZCS does not publish a Z108 SDK for download. Its SDK page lists only a Z90/Z91/Z92/Z100 SDK behind a
request form, and the Z108 page says to confirm the SDK package for the specific configuration.
**The owner must obtain from the seller/ZCS:** the Z108 printer + scanner (+ customer display) SDK
(.aar/.jar), its documentation, and the Java/Kotlin demo app.

## Questions to confirm on the owner's unit

1. Printer width: 58 mm or 80 mm? (58 mm ≈ 32 chars/line, 80 mm ≈ 48 chars/line at the standard font.)
2. Scanner: dedicated scan engine or camera only? 1D only or 1D/2D (QR)?
3. Scanner output mode: keyboard input, Android broadcast intent (action name + extra key), or SDK callback only?
4. Is RJ12 the cash-drawer port, and is the drawer opened through the printer SDK? What is the RS232
   port intended for (weighing scale, pole display), and does the SDK expose it?
5. Customer display: standard Android secondary display (Presentation API) or SDK-only?
6. Can any signed APK be sideloaded, or does the terminal require vendor signing / its TMS?
7. Exact Android version and RAM on the unit (design for the 3 GB / 16 GB minimum).

## Integration plan in .NET MAUI

- The ZCS SDK is a Java/Android library. Use **native library interop (slim binding)**: a small Kotlin/Java
  wrapper module (Android Studio) around the ZCS SDK exposing only what we need —
  `init`, `getPrinterStatus`, `printText/printBitmap/printQr/feed/cut`, `openCashDrawer`,
  `startScan/stopScan` + scan callback, `showOnCustomerDisplay`. Bind that wrapper .aar with a
  `.NET for Android` binding project (`UniversalPOS.Hardware.Zcs.Android`) referenced only by the App's
  Android target. Do not bind the whole vendor SDK surface.
- Implement `ZcsReceiptPrinterService : IReceiptPrinterService` and
  `ZcsBarcodeScannerService : IBarcodeScannerService` in `Platforms/Android`.
- Until the SDK arrives, the generic implementations still work on the device:
  - Scanner: `KeyboardWedgeScanner` (if the scanner types into the focused field) and
    `BroadcastIntentScanner` (configurable action/extra), plus `CameraScanner` (ZXing.Net.MAUI) as fallback.
  - Printer: `NoOpPrinter` that renders the receipt to an on-screen preview/PDF for testing.
- The two USB-A ports accept a standard USB HID barcode scanner or keyboard, which `KeyboardWedgeScanner`
  already handles — a usable fallback if the built-in scanner needs the SDK.
- RS232 enables a weighing scale for grocery/wet-market items later (`IScaleService`, Phase 9+); don't build
  it now, but keep the hardware abstractions open for it.
- Select the implementation per device in settings with auto-detection by `Build.Manufacturer/Model`.
- Receipt templates: paper width setting (58/80 mm); render text-first, with bitmap logo and QR.
- Customer display: Android `Presentation` on the secondary display showing current item, total and
  change; hidden when no secondary display is present (Windows, other Android devices). Phase 4.
- Layout: design the cashier screen for 800 × 1280 portrait first, then adapt to landscape tablets and Windows.
  How many units wide the screen is depends on the terminal's display density, which is not confirmed yet: 800 × 1280 at 160 dpi, 600 × 960
  at 213, 533 × 853 at 240, 400 × 640 at 320. Android calls it a tablet at the first two and a phone at the others, so do not choose a
  layout by `OnIdiom` alone. Check new screens at all four. `adb shell wm density` shows the real value. The tills go by
  the width of the page only (`TillPage.Arrange`, docs/SPRINT-34.md).
- Performance: low-RAM device — avoid heavy images, paginate product grids, keep EF queries AsNoTracking.

## Developer setup on the Z108

1. Settings → About device → tap **Build number** 7 times (if it is hidden, ask the seller how to enable
   developer options).
2. Settings → System → Developer options → turn on **USB debugging**.
3. Connect the **USB-C** cable from the box to the PC (the rear USB-A ports are host-only). On the Z108,
   tap **Allow** on "Allow USB debugging?" (tick "Always allow from this computer").
4. `adb devices` should list the terminal as `device`. Visual Studio 2026 then shows it under
   *Android Local Devices*.
5. Test printing and scanning on the real device, never only on the emulator.

## Scanner quick test (no SDK)

Open any screen with a text box, tap into it, press the scan button and scan a barcode. If the digits
appear as typed text, the scanner is in keyboard mode and `KeyboardWedgeScanner` works as-is. If nothing
appears, the scanner sends a broadcast intent or needs the SDK; check the device's scanner settings app
for an output-mode option, or get the intent action/extra names from the seller.

## Results recorded on the owner's unit (fill in during Sprint 01 task 0)

| Check | Result |
|---|---|
| Android version | |
| RAM / storage | |
| Sideload of own APK allowed | |
| Scanner output mode | |
| Printer paper width | |
| Cash drawer on RJ12 | |
| ZCS SDK received | no (requested from seller) |

## External printers (Sprint 08b)

Until the ZCS SDK arrives, the Z108 (and any Android or Windows device) can print to an external ESC/POS thermal
printer: **Network** (LAN or Wi-Fi, raw TCP port 9100) or **Bluetooth** (classic SPP, paired in Android settings).
Barcodes (GS k: EAN-13 / Code 128) and QR codes (GS ( k, model 2) use the printer's own commands. Check on the Z108:
pairing a Bluetooth printer, the "Nearby devices" permission prompt, and a label print.

On **Windows** the app also prints to any ESC/POS printer installed on the PC, such as a USB one (0.33.2): choose *Printer
connected to this PC (USB)* and pick it from the list. It must show in Windows under *Printers & scanners* with a working driver.
The bytes go through the Windows spooler unchanged (`WindowsPcPrinterLink`), so the driver's paper settings are not used.
