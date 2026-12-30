# Sprint 34: full screen on Sell

Asked for by the owner on Dec 29, 2026, with a picture of the old screen and the new one: on a phone-size screen the sale took half of Sell and left room
for two products. App only (0.39.0): no migration, no server update, no new package. Change class: **minor** (no receipt, total, tax or numbering changes).

> The view choices under *More* were changed in docs/SPRINT-41.md.

## The screen (page narrower than 900 units: phones, the Z108, small windows on a PC)

1. **Categories**, sideways scrolling.
2. **Scan box**, with *More*: size of the cards, Drawer, Held carts, Sales, E-wallet & bills.
3. **Products**, two in a row. *View 2 × 3* or *View 2 × 2* sets how many rows fill the screen; the device remembers it. Pages from 720 units wide get
   more columns, and tall ones more rows, so that cards are never huge.
4. **Cart bar**: number of items, the last item added, the running total. A tap opens the sale.

The sale then has the screen: the items with − and +, discount, customer, SC/PWD, **Wholesale** (all items at wholesale prices),
Hold, Clear, the total and **Pay**. *Items* or the arrow goes back to the products. The scan box stays above the open sale, so a scan is never lost. The boxes for one item are
closed when the sale opens, except for an item sold by weight that was added last, because its kilos or pesos come next.

## Payment and the finished sale (every screen size, Sell and Carinderia)

- **Ways to pay**: one row of equal buttons: Cash, GCash, Maya, Card, Other. *Other* asks: bank transfer, installment (Computers & gadgets) or other. Methods the
  owner added stay in front, and *Charge to account* shows when a customer is chosen. The fast order screen has the same buttons.
- **Sale complete** is a small message over the next sale instead of a screen of its own. It closes after 1.5 seconds, by a tap, or by the first scan, and
  stays when the receipt could not be printed. *Last change* stays on the empty sale until the next item.
  Its moving check mark is `tm_success.json` from the owner's icon pack, unchanged: 1.2 seconds, played once per sale. Nothing waits for it. With animations
  turned off on the device it stands still, and if the file cannot be read the still shield icon shows.
- The receipt still prints by itself after the payment. **Print receipt** tries again after a printer error; otherwise it prints a second copy, which is marked
  REPRINT, needs the right to reprint (or a manager) and is audited, as COMPLIANCE-PH.md asks.
- The fast order screen keeps its own last screen, because the order number is called out from it.

## The menu

The four places at the bottom are hidden on the three tills (`AppChrome.IsFullScreen`); the arrow in the top bar goes back instead (`IGoesBack`), and the
Back key of Android does the same. From 900 units the products and the sale stay side by side.

## Code

`TillPage.xaml.cs` moves and changes the same views for narrow screens and records how to undo it, because a window on a PC can be made wide again.

## Test

1. Phone or Z108: Sell, tap three products. The bar counts them and adds up. Scan one: it counts too.
2. More, *View 2 × 3*: it becomes 2 × 2. Close and open Sell: it is still 2 × 2.
3. Tap the bar, change a quantity, Pay, +100, Complete sale. The receipt prints, *Sale complete* closes by itself, and the bar shows the last change.
   Do it again and tap *Print receipt*: the copy says REPRINT. Switch the printer off and sell: the message stays with the reason.
4. An item by kilo: add it, tap the bar, type the pesos.
5. With items in the sale, tap the arrow until it asks to hold or clear.
6. PC: make the window narrow and wide again with items in the sale.
