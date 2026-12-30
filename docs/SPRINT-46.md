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

## Also: never a plain white window

Owner's rule: **the system always shows a loading screen while someone waits.** On Dec 30 the Windows app stood plain white for a while. Which of these it was can't be told from the picture; all are fixed:

| Cause | Now |
|---|---|
| Windows shows the window before the app has made its first page. Measured on GitHub's PC before the change: 2.0 to 2.6 seconds plain white at a first start, 0.2 at the next. A slow PC, or one that checks new files after an update, takes longer | `StartCover`: the window comes into sight with the logo and a moving bar already in it; the loading page looks the same and takes over |
| After sign-in, Home was made invisible, to fade in when ready. It read all its numbers on the screen's own thread, so the fade could not start until everything was read. In a store with data that is seconds of white | Home shows at once, with the menu, and the moving line under the top bar while its numbers are read. Reading goes off the screen's thread (`CommandRunner.ReadAsync`) |
| Only one frame got that fade. A second frame made at that moment stayed invisible: a white window until the app was closed | Nothing starts invisible any more |
| Transfer, Reset and Restore signed out, which opened *Sign in* while the database was being replaced under it, and then went to another screen at the same moment | The loading screen comes first and stays until the next screen (`StartupViewModel.ReopenAsync`) |

The **loading screen** has the logo, a bar and what the app is doing: saving a copy of the data, updating the data (step 3 of 7), restoring, putting the old data aside,
joining a branch. Only the update can be counted, so only then the bar fills up; otherwise a piece of it moves.

On GitHub the real Windows app is opened and its window watched (`build/windows/Watch-Start.ps1`): as a new device, a second time, and the Beta app filled with the
sample store up to Home. The pictures are kept with the run, and small ones are in its log.

## How it works

- App: `ChoiceField` (the box) opens `ChoicePage`; the rules are in `ChoiceTree` (Application), which makes the tree from the paths.
- Portal: `PickList.razor` keeps the usual list, hidden, so forms are sent as before; `js/group-pick.js` shows the pop-up. Without scripts the usual list shows.
  The product form's categories now carry their path (`PortalNamed.Path`).
- `SoftKeyboard` closes Android's keyboard before a list opens, also for the short system lists (unit, tax, supplier).

Tests: `ChoiceTreeTests`, `CutOffUpdateTests.The_loading_screen_is_told_what_the_start_is_doing`, `PortalManagementPagesTests.Categories_and_brands_are_chosen_from_a_list_with_a_search_box`. The portal was clicked through in a browser at
computer and phone size; the app's screens were drawn without a device. Not used on a real device yet: look at the keyboard and scrolling there.
