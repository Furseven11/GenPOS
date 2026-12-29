# Sprint 34: full screen on Sell

Asked for by the owner on Dec 29, 2026, with a picture of the old screen and the new one: on a phone-size screen the sale took half of Sell and left room
for two products. App only (0.39.0): no migration, no server update, no new package. Change class: **minor** (no receipt, total, tax or numbering changes).

## The screen (page narrower than 900 units: phones, the Z108, small windows on a PC)

1. **Categories**, sideways scrolling.
2. **Scan box**, with *More*: size of the cards, Drawer, Held carts, Sales, E-wallet & bills, Wholesale all.
3. **Products**, two in a row. *View 2 × 3* or *View 2 × 2* sets how many rows fill the screen; the device remembers it. Pages from 720 units wide get
   more columns, and tall ones more rows, so that cards are never huge.
4. **Cart bar**: number of items, the last item added, the running total. A tap opens the sale.

The sale then has the screen: the items with − and +, discount, customer, SC/PWD, Hold, Clear, the total and **Pay**; after Pay the payment, then the
receipt. *Add items* or the arrow goes back to the products. The scan box stays above the open sale, so a scan is never lost. The boxes for one item are
closed when the sale opens, except for an item sold by weight that was added last, because its kilos or pesos come next.

The four places at the bottom are hidden on the three tills (`AppChrome.IsFullScreen`); the arrow in the top bar goes back instead (`IGoesBack`), and the
Back key of Android does the same. From 900 units the products and the sale stay side by side.

## Code

`TillPage.xaml.cs` moves and changes the same views for narrow screens and records how to undo it, because a window on a PC can be made wide again.

## Test

1. Phone or Z108: Sell, tap three products. The bar counts them and adds up. Scan one: it counts too.
2. More, *View 2 × 3*: it becomes 2 × 2. Close and open Sell: it is still 2 × 2.
3. Tap the bar, change a quantity, Pay, Exact, Complete sale, print. The next sale starts at the products.
4. An item by kilo: add it, tap the bar, type the pesos.
5. With items in the sale, tap the arrow until it asks to hold or clear.
6. PC: make the window narrow and wide again with items in the sale.
