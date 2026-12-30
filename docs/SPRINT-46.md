# Sprint 46: search box for choosing a category or brand

The owner asked on Dec 30, 2026, with a phone screenshot: a search bar for choosing category and brand, and a category that opens and closes when it has
sub-categories. Change class: **minor**. App 0.47.0 and the owner portal. No migration, no new package. Either can be installed first.

## What the owner sees

*Category* and *Brand* on the product form open their own list instead of the long system one, on the counter and on the portal:

- A **search box** on top. Every word typed is looked for in the whole path, capitals and accents don't matter: "feeds dog" finds Animal feeds › Dog and cat food.
- A category with sub-categories shows closed, in bold with an arrow. A tap opens or closes it. *Just Animal feeds*, the first line inside, chooses the category itself.
- What is chosen now has a check and is in sight. *No category* or *No brand* takes the choice away.
- On a phone the list fills the screen and the keyboard closes first; it comes back when the search box is tapped. On a computer the cursor is in the search box,
  and Enter chooses when one line is left.

The **+** for a new category or brand stays beside the box. The same list is used for *Inside another category* in Categories, and for *Parent category* in the
catalog setup of the app. Brands have no groups, so theirs is one list with the search box.

## Also: App settings without Sign out

The owner, same day: "Sign out button is redundant". *App settings* starts with the business name and one line with the branch and version. *Sign out* is in the menu
of the profile circle (top right), which every screen with the top bar has, on phones, the Z108 and computers.

## How it works

- App: `ChoiceField` (the box) opens `ChoicePage`; the rules are in `ChoiceTree` (Application), which makes the tree from the paths.
- Portal: `PickList.razor` keeps the usual list, hidden, so forms are sent as before; `js/group-pick.js` shows the pop-up. Without scripts the usual list shows.
  The product form's categories now carry their path (`PortalNamed.Path`).
- `SoftKeyboard` closes Android's keyboard before a list opens, also for the short system lists (unit, tax, supplier).

Tests: `ChoiceTreeTests`, `PortalManagementPagesTests.Categories_and_brands_are_chosen_from_a_list_with_a_search_box`. The portal was clicked through in a browser at
computer and phone size; the app's screens were drawn without a device. Not used on a real device yet: look at the keyboard and scrolling there.
