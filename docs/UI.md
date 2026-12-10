# Var Manager: desktop UI

How the desktop app looks and behaves. Scope is in `SPEC.md`; build order is in `BACKLOG.md`.

## Mockups

Layout and behaviour reference. They show structure, not exact pixels: the theme file decides the final look (dark only since U2-1; the light mockup is out of date for colours). Package and creator names are made up, and thumbnails are placeholders.

| Screen | Image |
| --- | --- |
| Library, grid, light (one selected) | [ui/01-library-grid-light.png](ui/01-library-grid-light.png) |
| Library, grid, dark | [ui/02-library-grid-dark.png](ui/02-library-grid-dark.png) |
| Library, list, three selected | [ui/03-library-list-multiselect.png](ui/03-library-list-multiselect.png) |
| Pending changes, VaM running | [ui/04-pending-vam-running.png](ui/04-pending-vam-running.png) |
| Inbox, re-upload selected | [ui/05-inbox-reupload.png](ui/05-inbox-reupload.png) |
| Inbox, three selected, one action for all | [ui/06-inbox-multiselect.png](ui/06-inbox-multiselect.png) |

Where a mockup and this text disagree, this text wins.

## Window layout

A sidebar on the left, the content in the middle, a detail pane on the right, and a status bar at the bottom.

```
+-------------+-----------------------------------------+------------------+
| Library     | [search............] [filters v] [▦|≡]  | Creator.Package  |
| Looks       |  ── size ──●──────                      | v12 · 240 MB     |
| Inbox (3)   | +------+ +------+ +------+ +------+     | [thumbnail]      |
| Archive     | |      | |      | |      | |      |     | ★★★★☆  ♥         |
| Cleanup     | |      | |      | |      | |      |     | Archive: both    |
| Report      | |Sirap | |Acid  | |...   | |...   |     | Deps: 2 missing  |
| Pending (5) | |Anna ●| |Look  | |      | |      |     | Used by: 0       |
| Log         | |★★★★ ♥| |      | |      | |      |     | Tags: blonde     |
|             | +------+ +------+ +------+ +------+     | Contents …       |
| Settings    |                                         | [Archive][Restore]|
+-------------+-----------------------------------------+------------------+
| Scanned 16:52  [Refresh] │ 6,214 pkgs · 412 GB │ archive 8,903 · 790 GB │
| 3 selected · 1.2 GB      │ ● VaM is running — file actions blocked     │
+--------------------------------------------------------------------------+
```

### Sidebar sections

| Section | Content | Arrives in |
| --- | --- | --- |
| Library | every package, grid or list | D3 |
| Looks | the library filtered to look packages, with preset and physics badges | D6 |
| Assets | a tile per installed hair or clothing item, with its own thumbnail and a label: Hair, Clothing, or Hair (bundled) / Clothing (bundled) for an item bundled in a look; search by name, creator, package or tag; Hair / Clothing, Female / Male, sort by name, creator or most used, and items bundled in looks only when asked for. The detail pane shows the item, its package and tags, the packages and your own files that use it, and Archive package | D15 |
| Inbox (n) | new files in the inbox folder, classified, as a list or as tiles with thumbnails (D14-4), each with an action dropdown in the list; re-uploads open a comparison in the detail pane (size, date, hash) with Keep both / switch / Skip; with several files selected the detail pane sets one action for all of them | D5 |
| Archive | archive status and archive actions | D4 |
| Cleanup | unused, old versions, duplicates; **Sort whole library into folders** (D16-1) at the top | D9, D16 |
| Report | library totals, largest packages, missing dependencies | D10 |
| Missing dependencies | every missing dependency, most-needed first; the detail pane lists the packages that need it | D3 |
| Package Builder | under Var Management (D17-2): the saved package projects (name and "Not built yet" or "Last built as version N"), **New project** and **Delete project…** (asks, then sends the project file to the Recycle Bin). The open project: creator and package name, checked against VaM's rules as you type (no dots, none of the characters VaM or Windows refuse), with "Builds as Creator.Package.N.var" and a warning when another project builds the same Creator.Package; the licence from VaM's own list with a line on what it allows; description, credits, instructions and promotional link. **Files**: a tree of the VaM folder's Custom and Saves with checkboxes, each folder read only when opened; a search box that lists matching files and folders instead (first 500). A ticked folder is kept as a folder, so files added to it later are in; unticking something inside it leaves that out; a folder holding something ticked shows half-ticked, and a click on it includes all of it. Ticking a scene, look or preset offers the local files it uses (hair and clothing items with their .vab, .vaj, thumbnail and the textures they name, morphs with their .vmb, textures, audio, thumbnails), each ticked, with **Add N files** and **Skip**. **In this project** lists the included folders, files and left-out parts, each with a remove button, and the count of files the package holds now (and any that are missing). Picker changes save at once, typed fields a moment after the last keystroke (and when another project opens or the app closes); building is D17-4 | D17-2 |
| Security scan (n) | under Tools: every package whose plugin code the security scan flagged, possible malware first, with a "Show" choice (security warnings, one level, or every package with plugin code) and search on package, file or reason. A note at the top, always shown, says a clean result doesn't prove a package is safe. The detail pane lists every flag with its file, line, reason and the matching line, the package's code files, and Show in Library. **Strip flagged code** (U1-5) in the detail pane stages one package; **Strip flagged code from N installed packages** next to the summary stages every listed installed package with a warning as one Pending group. Each removes the flagged files, any .cslist that names them, and the other parts of those lists that no kept list names; the original is archived first and the file keeps its name. The Pending entry warns with the scenes that may stop working and the presets that load the plugin (in the package, in other installed packages that depend on it, and in your own files), and its dry-run lists every file with what uses it. Afterwards the package shows as **Stripped**, its detail pane lists the removed plugin files, and **Restore original** puts the archive original back. A Refresh then shows it as clean plugins or no plugins. Enabling a version whose code strip ended when it was disabled warns that the original comes back with its flagged code, and a version with flagged code again (that one, or a newer one) gets the Library's offer to strip it the same way, together with any stripped dependencies in one repack. The count is installed packages with a warning | U1-4, U1-5 |
| Duplicate morphs | under Tools (D18-2): a note on what the screen finds and how the original pack is chosen; a **Show** choice: same name in several packages (morph, figure, copies, byte-identical or how many contents, how many copies preload, original pack), same shape under other names, or preload at startup (packages ranked by the morphs they load at every startup, with their preload flag on, off or not set, morph count, size and how many of their morphs VaM also lists from another package); search on morph and package names; **Check again**. Shown, the screen checks the installed packages with a progress bar and **Cancel**, and again after a Refresh. The detail pane lists every copy (package, path, size, original or identical copy, preload) with Show in Library, and **Send identical copies to de-bloat** for the group; **Send identical copies in N packages to de-bloat** next to the summary sends every group. Both stage through the de-bloat flow (D12) and Pending; originals are never sent | D18-2 |
| Health check | under Tools (D18-5): a note on what the check gathers; the summary (problems, groups, how many can be fixed here, how many ignored) with the date of the last run under it; **Run health check** / **Run again** with progress and **Cancel**, and **Show ignored** once something is ignored. One card per problem type (missing dependencies, unreadable packages, duplicates, old versions, security warnings, can be de-bloated, duplicate morphs, preload morphs, packages with notes) with its count, total size where it matters, **Fix all** and **Ignore all**. Each line: title, detail, size, **Open** (Library), **Fix** where the owning feature has one (it stages that feature's own fix in Pending), and **Ignore** / **Stop ignoring**. Clicking a line shows it in the detail pane with its packages and what its fix does. After a Refresh or Apply the screen says the list may be out of date | D18-5 |
| Texture Studio | under Texture Studio: a look picker and a body set picker (favorites first), and the tabs Body swap, Cleanup, Brows and Convert, each with its route (the DAZ files it needs), the files that go in, what stops the job, the job.json it builds (Save job.json) and the review sheet of that job's last run. Running jobs is T9-4 | T9-1 |
| Pending (n) | the pending changes queue | D3 |
| Log | the action log; above it the earlier Applies, newest first, each with a preview of its undo and **Undo this Apply**, and **Undo last Apply** in the page header (D18-1, U2-2) | D0 |
| Settings | folders and preferences, pinned to the bottom of the sidebar | D0 |

**Page header** (U2-2): every screen opens with a header: a small accent label naming the sidebar area it sits in (Var Management, Texture Studio, Tools, or Var Manager for Pending, Log and Settings), the screen's title, one line on what the screen is for (trimmed on a narrow window; hovering shows all of it), and on the right the screen's main buttons and the detail pane toggle. The toggle uses a light fill when on (`SubtleToggleButton`), so only the main button is orange. The Library has **Refresh** and **Open Inbox**, Looks **Refresh**, Health check **Run health check** / **Run again**, Pending **Clear queue**, **Dry-run** and **Apply**, and Log **Undo last Apply** and **Reload**; the other screens keep their buttons where they were. When the window is too narrow for the title and the buttons side by side, the buttons go under the text. One control draws it for every screen (`Shell/PageHeader.cs`, style `PageHeader` in `Themes/Shell.xaml`); each section gives its description, and the buttons are templates keyed `HeaderActions.<section key>` in `Shell/HeaderActions.xaml`, merged by `MainWindow.xaml`.

The counts in brackets are badges; they are hidden when zero. Sections whose bucket isn't built yet don't appear, except the planned features the sidebar lists greyed out (U1-3, below).

The sidebar groups the sections into areas (U1-1): **Var Management** (Looks, Library, Assets, Inbox, Cleanup, Report, Missing dependencies, Package Builder), **Texture Studio**, **Morph Studio** and **Tools**, with Pending, Log and Settings pinned to the bottom. Each group header collapses or expands its group; the collapsed groups are remembered in `settings.json`. A collapsed group that holds the open section shows a small accent dot on its header. Where each section goes is decided in one place (`SidebarLayout`); a section it doesn't list joins the first group.

Planned features that aren't built yet are listed in their group, greyed out, in their place in the menu (U1-3): Convert to DAZ under Texture Studio (the Texture Studio screen itself shipped in T9-1, one entry whose tabs are Body swap, Cleanup, Brows and Convert); Import to VaM and Export to DAZ under Morph Studio; Strip dependencies, Bulk strip, De-bloat and Extract under Tools (Security scan shipped in U1-4, Duplicate morphs in D18-2, Health check in D18-5; Package Builder under Var Management shipped in D17-2). A planned entry uses the theme's disabled text color, can't be clicked, selected or reached with Tab, and its tooltip says **Planned · <phase>** (Phase 2, Phase 3 or Additions), with a second line where the feature already works elsewhere (for example "Works today from Missing dependencies."). The list lives in one data file, `src/VarManager.App/Shell/PlannedMenu.json` (id, title, group, phase, backlog item, icon, enabled). When a feature ships, its section is registered under the same key and its `enabled` flag is set to true; while the flag is false, a section with that key stays out of the menu. A group with neither a section nor a planned entry is hidden.

Under Looks, the sidebar lists the quick location filters as sub-entries (U1-2): **Installed**, **Kept** (only while anything is in the Keep folder), **Archived** and **All**, each with its count: how many looks that filter lists with no search or other filter (one per package; hidden looks left out unless "Show hidden looks" is ticked). Choosing one opens Looks with that filter, the same one the toolbar button sets, and the toolbar shows it pressed. While Looks is open, the sub-entry matching its filter is highlighted (accent text and a short accent bar), whether the filter was chosen there or in the toolbar; a mix set in the Filters dropdown highlights none. While another section is open, none is highlighted.

### Detail pane

**Layout (U2-4).** For one package (Library, Looks), one item (Assets) or one file (Inbox), the pane has a header, the actions, then three tabs, and scrolls as a whole:

- **Header:** a large preview (smaller when the pane is short, so the tabs show sooner) with an **enlarge** button (top right of the picture; it shows the preview over the whole window, sharper once the full image has loaded, closed by a click, its close button or Esc; with no preview open, Esc does what it did before, such as clearing the selection), the title, "by creator" and the type badge (U2-3), a line in Cascadia Mono with the version and size, and the **health line**: green "All dependencies resolved", or amber with what is wrong ("2 dependencies missing", "Unreadable: …", "Installed more than once", "Security: Suspicious"). The line words what the pane already knows, the way the health check does: the dependency links and the health check's per-package problems (U2-2). Only an installed package's missing dependencies are amber (one only in the archive, inbox or Keep folder counts, as VaM can't see it), and one marked Ignore on the Health check screen doesn't count ("1 missing dependency, marked Ignore", green; the Dependencies tab still lists it). An archived, kept or inbox package gets a grey line instead: "2 dependencies not installed". Assets has no health line (an item has no dependencies); Inbox checks the file's dependencies against what is installed, archived and kept now, and says when a dependency is in the inbox too, to import with it.
- **Actions** under the header, whichever tab is open: Library and Looks: Copy name, Show in Explorer, Archive, Delete, Restore, Keep, Move back; Assets: Archive package; Inbox: the file's action.
- **Overview:** package id, version, size, license, location, the security scan's verdict once scanned, modified date, archive status, look verdict, type with Sort into folders and Set type, the file path, rating and favorite, the note, tags, collections, presets (looks), other versions and the description. Assets: kind, location, package, tags. Inbox: the file's class and note, the same fields, and the comparison with same-name copies.
- **Dependencies (n),** n being the direct dependencies: what the package depends on (each installed, elsewhere or missing, clickable), what is missing further down, the strip record and Strip dependencies, and what uses it (used-by, D18-6, with Select all and the archived-and-kept switch). Assets calls it **Used by (n)**: the packages and your own files that use the item.
- **Contents:** the contents summary and, for an installed look, the bundled content with De-bloat. Assets: the item's file and what else its package holds. Inbox: the contents and the description.

The tab last chosen is remembered (settings.json, under the UI state) and shared by every screen, so the next package opens on the same tab. With several packages or files selected the pane keeps its summary view, without tabs.

What each part holds: the pane shows the selected package: thumbnail, full name, version, size, location(s), favorite and rating, its note (D16-2: a text box with **Save note** (Ctrl+Enter) and **Clear**, saved at once, and "Only for vN" to keep the note to that version), archive status, dependencies (each marked installed or missing, clickable), used-by (clickable), tags, collections, a contents summary, and action buttons. For an installed look it also lists its presets (D14-3) and its bundled content (D14-7), in folders by what it is (R1-5): Hair, Clothing, Morphs (by morph folder, such as female_genitalia), Skin (Diffuse, Specular, Gloss, Normal, Detail, Decal, Other: the slot the look's scenes and presets use, else a guess from the file name) and Presets (by type), each folder with a count and closed until clicked. For each bundled item, whether an identical original is installed (or, when it isn't, archived, R1-4: Open original goes to the archived package so it can be restored), and who made it (from a hair or clothing item's .vam, else a guess from its folder, D15-4). A morph or texture with no original installed has **Extract to VaM** (R1-6), which stages copying its files to the same path in the VaM folder; the item says what was staged. Right-clicking a folder (Skin, Gloss, Morphs, female_genitalia, ...) offers **Extract to VaM** for every morph and texture in it at once (R1-9); they are staged as one group on the Pending screen, files already in the VaM folder are skipped, and the folder opens to say how many were staged and skipped. Below the location it shows the package's type (D16-1: detected, or your choice with the detected one beside it), where Sort into folders would put it (or that it is sorted already, or what is in the way), a **Sort into folders** button and a **Set type** menu. With several packages selected, it shows the count, the total size and the actions that apply to all of them. The pane can be collapsed; its width is remembered.

### Status bar

Left to right:

- **Scan:** last scan time and a Refresh button. During a scan: progress (files done / total) and Cancel.
- **Library totals:** package count and size of AddonPackages and of the archive.
- **Selection:** count and total size of the selected packages, hidden when nothing is selected.
- **VaM indicator:** shown in red while VaM.exe is running, with the text "file actions blocked". It is a process check every few seconds, not file watching.

## Library view

- **Summary cards** (U2-2), under the page header: **Total packages**, **Library size**, **Healthy** and **Needs review**, each with an icon, the number in Cascadia Mono and a short caption. Four in a row, two per row on a narrow window.
  - They count what the location filter lists (Installed, Archived, All, or a mix chosen under Filters; kept looks only while they're shown), before search and the other filters, one per package, or one per file while "Show every version" is on. Library size is the size of the packages listed. They are counted again after every Refresh and when the location filter changes.
  - **Needs review** counts packages with a problem the health check (D18-5) finds per package: a missing dependency, an unreadable file, a second installed copy of the same full name, or plugin code the security scan flagged. Problems marked **Ignore** on the Health check screen don't count. The card counts the listed rows, so a broken archive copy of a package that is installed and readable is on the Health check screen but not on the card. A flagged tile or row says why in its tooltip ("Needs review: Duplicates"), and a package installed twice has a **Duplicate** badge, as the other reasons already have theirs. Old versions, de-bloat and notes are suggestions rather than problems, and duplicate and preload morphs need the morph check, so they stay on the Health check screen. **Healthy** is the rest.
  - Clicking **Needs review** or **Healthy** filters the list (a removable chip too, and Clear filters clears it); clicking it again, or clicking **Total packages**, clears that filter. The card whose filter is on has an accent edge; Total packages has it while no card filter is on. Library size only shows a number.
  - **Status dropdown** (U2-5), next to the search box: All statuses, Healthy, Needs review. It is the cards' filter by another way in: choosing here marks the card, clicking a card changes the choice here, and both share the chip and Clear filters. It combines with search and every other filter.
  - Looks has no cards and no status dropdown.
- **Grid and list modes,** switched with a toggle. The grid is the default. The chosen mode is remembered per section.
- **One tile per package** (Creator.Package): its newest installed version, else its newest, with a "N versions" badge. The detail pane lists the other versions; clicking one shows every version and selects it. Filters → "Show every version" lists every file; remembered per section. Favorites, ratings and tags belong to the package, so all its versions share them.
- **Grid tiles** show the thumbnail, the package name with "creator · v3" under it (trimmed), the type badge and the location (U2-3), status badges, favorite and rating, and a note icon when the package has a note (D16-2); hovering the icon or the tile shows the note. The selected tile has an accent border.
  - **Type badge** (U2-3): a small colour-coded label with the package's type, the one Sort into folders uses (D16-1, with the Looks verdict and Set type): look, texture, scene, clothing (hair too), morph, preset (an "Other" package that ships an appearance preset) or other (plugins too). The text is the type's own word ("Hair", "Plugin"). **Location** in its colour: installed green, archived grey, kept light blue, inbox amber. On Library and Looks tiles the location line shows only for installed packages; the picture's Archived, Kept or Inbox badge covers the rest. The same badge and location show on the Looks, Inbox and Assets tiles and in the lists.
  - Badges, as small icons in a corner: missing dependencies (red), no preset (looks only: neither a shipped preset nor one the plugin generated), preset created (green, looks the plugin made a preset for), can be de-bloated (amber, with the number of bundled items whose original is installed; switched off per look in its detail pane), security warning (U1-4: amber "Suspicious" or red "Possible malware", its tooltip giving the main reason), archive status (not archived / differs). Archived packages (not installed) stay in the grid, greyed out, with an "Archived" badge (R1-2).
  - Packages without a thumbnail show a placeholder with the creator's initials.
- **Tile size:** a slider above the grid scales tiles continuously. The size is remembered.
- **List mode:** a sortable table: a small thumbnail with the package name and "creator · v3" under it (U2-3; the header sorts by package, its "Creator" part by creator), the type badge, version, size, location (in its colour), dependency status, archive status, security (U1-4; sorting puts possible malware first), favorite, rating and note (an icon and the note's first line; hovering shows all of it). The selected rows have a light fill and an accent bar on the left. Column widths and sort order are remembered. The Inbox list has the same name cell and type badge.
- **Search** filters as you type, on creator and package name and the text of notes (D16-2). Filters → **Has note** lists only packages with a note. Filters → **Security** lists one security scan result, or every package with a security warning (U1-4). **Filters** sit in a dropdown next to the search box. Active filters show as removable chips. Below the search box, **Installed**, **Archived** and **All** switch the location in one click (R1-7) in both Library and Looks; the Filters dropdown keeps the full choice, Inbox included. A mix set there presses none of the three. Once anything is in the Keep folder, **Kept** shows only the kept looks (R1-13); everywhere else they stay hidden until "Keep folder" is ticked under Filters. All doesn't include them. In Looks, **Hide** in the right-click menu leaves a look out of the list (R1-15); "Show hidden looks" under Filters lists them again, greyed out with a "Hidden" badge, and the same menu item then says **Unhide**.
- **Selection:** checkboxes plus the usual Windows keys. The same rules apply in every list and grid (Library, Looks, Inbox, Archive, Cleanup).
  - List mode: a checkbox column on the left. The header checkbox selects everything that matches the current search and filters, and shows as partly checked when some are selected.
  - Grid mode: a checkbox in the top-right corner of each tile. It appears on hover and on selected tiles, and on every tile once two or more are selected.
  - Clicking a checkbox toggles that item and keeps the rest of the selection. Clicking elsewhere on a row or tile selects only that item. Ctrl+click, Shift+click and Ctrl+A work as in Explorer; Esc clears.
  - While anything is selected, the toolbar shows "N selected" and a Clear selection button.
  - Right-click opens a context menu with the actions that apply to the whole selection. **Add note…** / **Edit note…** opens a note editor above the list for the selection (Save note, Clear, Cancel or Esc); **Clear note** removes the notes (D16-2). **Strip flagged code** (U1-5) stages removing the flagged plugin files from the installed packages in the selection that have a security warning, as on the Security screen. **Sort into folders** (D16-1) stages moving the selected installed packages to `AddonPackages\<Type>\<Creator>\` and the archived ones to `<archive>\<Creator>\`; **Sort folder … into folders** does the same for every package in the folder chosen in the folder view; **Set type** reclassifies the selection (saved at once in `user.json`; the files move on the next sort).
- **Search toolbar** (U2-5): search, the status dropdown, Filters and Folders wrap to a second line on a narrow window, so the tile size and the grid/list toggle stay in view.
- **Shortcuts:** Ctrl+K or Ctrl+F focuses search (U2-5: on every screen with a search box: Library, Looks, Assets, Missing dependencies, Security, Duplicate morphs and the Package Builder's file search; each box shows "Ctrl+K" at its right end), F5 runs Refresh, Space toggles favorite, 1–5 set the rating, 0 clears it.

## Notices (toasts)

U2-5: what a screen's last action did ("Staged …", "Applied: …", an error) shows as a small **toast at the bottom right** of the content and detail pane, above the status bar (it never covers the status bar). One notice per screen; the toast shows the open screen's. While anything is staged the toast has **Apply** (R1-17) and **Open Pending**; a notice can also carry its own button (**Open Settings** after a drop with no Inbox folder). Close (×) dismisses it.

- A plain notice hides itself after 6 seconds; hovering the toast holds it, and it hides 1.5 seconds after the mouse leaves.
- A notice with a button, or one its screen marks as an error (a red edge instead of the accent edge), stays until closed. The wording alone never makes a notice an error.
- Library's "new versions of stripped packages" suggestion (D11-3) and the Pending screen's undo line stay where they are: they are prompts with their own actions, not notices.

## Dropping files on the window

U2-5: drag .var files from Explorer onto the window to put them in the Inbox folder. The drop **stages** a verified copy per file in Pending (hard rule 4: nothing touches the disk before Apply); it doesn't copy at once. The Inbox opens with the staged notice and its Apply button; after Apply the files are in the inbox folder and go through the normal Inbox flow. Nothing is installed directly, and the dropped files stay where they are.

- Only `.var` files are taken. Other files are named in the notice as ignored; a drop of only other files says so and stages nothing.
- A dropped folder gives the `.var` files directly inside it, not its subfolders; a folder without any is named as ignored.
- A name the inbox already holds is skipped with a message, never overwritten; so is a file already in the inbox folder or already staged to go there. Two dropped files with one name: the first is taken.
- With no Inbox folder set (or one Settings reports a problem with), the notice asks for one, with **Open Settings**, which opens Settings with the Inbox folder box focused.
- The inbox can't be inside AddonPackages (Settings refuses it), so the copy isn't blocked while VaM runs, unless the dropped file itself is in AddonPackages.
- Each drop is its own group on the Pending screen, named with its time. A drop while an Apply runs is refused: wait until it finishes, then drop again.
- Files dragged straight out of 7-Zip or WinRAR are temp files the tool removes after the drag; they are skipped at Apply. Extract them first.

## Inbox: actions for several files

- Every row has its own action dropdown, preset to the suggested action.
- With two or more files selected, the detail pane shows "N files selected", the total size, the current mix of actions, and **Set action for all N**: Import, Archive only, Delete or Skip. Picking one sets the dropdown of every selected row.
- Keep both is offered there only when every selected file is a re-upload.
- Two buttons send work to Pending: **Add N selected to Pending** in the detail pane, and **Add all to Pending** in the header. Files set to Skip stay in the inbox.

## Pending changes queue

Every file action goes through the queue. Nothing touches the disk until you press Apply.

1. **Stage.** Action buttons and menus add entries to the queue instead of acting right away: "Archive", "Restore", "Delete" and so on. "Archive" takes a package out of AddonPackages into the archive; "Restore" puts it back (R1-2). The Pending badge counts the entries. You can keep browsing and staging across sections.
2. **Review.** The Pending screen lists the entries grouped by action: package, from → to, size. For each entry it shows warnings, for example "needed by 3 enabled packages" or "no archive copy, goes to the Recycle Bin". You can remove entries one by one or clear the queue.
3. **Dry-run.** A button runs the whole queue as a dry-run and shows exactly which files would be copied, moved or deleted, and the total space freed or used.
4. **Apply.** Blocked while VaM is running, unless you override with an explicit confirmation. It runs the entries in order with a progress bar and Cancel, and then shows a result per entry: done, skipped or failed with the reason. Everything is written to the action log.
   **Apply from the notice** (R1-17): the line a screen shows after staging ("Staged 1 to keep: apply it on the Pending screen") has an **Apply** button ("Apply 3" when more is queued) next to Open Pending, on Library, Looks, Assets, Inbox, Cleanup, Report, Missing dependencies, Duplicate morphs, Health check and (U2-5) Security and Log. It runs this same Apply on the whole queue, blocked the same way while VaM is running, and puts the result in the notice. Dry-run, the override and the per-entry results stay on the Pending screen.

5. **Undo** (D18-1). After an Apply, **Undo this Apply** under its results stages what reverses it as one new group, "Undo Apply of <date time>", with the same dry run and Apply. The Log screen offers the same for every earlier Apply. Moves are moved back, packages deleted against the archive are copied back from it, copies out of the archive are deleted against it, and repacked packages get their archive original back. The archive is never changed and nothing is overwritten. A file that changed since the Apply (size, date or SHA-256) is skipped and listed, with the rest of its entry. The Recycle Bin and copies into the archive can't be undone and are listed as such. Tags, notes and overrides are never touched. A step that would take a package out of AddonPackages other than back to To be deleted or Keep (an inbox import or switch) is never reversed, and holds back its whole entry. Log lines from 0.9.7 and earlier carry no Apply id: they are grouped by time, and the Log screen says "Older log: grouped by time; this may include more than one Apply. Remove entries on Pending if needed." Older lines that belong to a change of several steps (a path taken away and filled again, as in an inbox switch) are listed as not reversible.

Rules:

- The queue is saved in `VarManagerData\pending.json`, so it survives a restart.
- On Apply, each entry is checked against the disk first. If the file changed or disappeared since staging, that entry is flagged and skipped, never applied blindly.
- Entries that conflict are flagged at staging time, for example disabling a package that another entry restores.
- Non-destructive actions that only change Var Manager's own data (tags, favorites, ratings, notes, look overrides) apply right away and don't go through the queue.

## Look and feel

- Dark only, whatever the Windows setting (U2-1). WPF's built-in Fluent theme is the base, forced to dark (`ThemeMode="Dark"`). No third-party theme or control libraries.
  - If the compiler flags `ThemeMode` as experimental (warning WPF0001), suppress that warning for the App project only.
  - If the Fluent theme hurts virtualization or scrolling performance in the grid, report it in the PR instead of working around it silently.
- One theme file, `src/VarManager.App/Themes/Theme.xaml`, holds every colour, font, text size, corner radius and spacing step. `Themes/Shell.xaml` merges it, and App.xaml merges Shell.xaml.
  - Palette: window #111315, sidebar #15171A, panels and cards #181A1D, raised surfaces (menus, tooltips) #1F2226, lines #2B2E32, strong control borders #6B6F76; text #F1F0EF, muted #AEB0B5, subtle #8C8F95, disabled #6B6E74; one accent #FA9257 with #111315 text on it; healthy green #5DC27E, needs-review amber #F2C14E, problem red #FF8A80, neutral badges #9EA3AB. Body text is at least 4.5:1 on every background (muted 8:1 on panels); the accent and the status colours are above 7:1.
  - The theme file also sets Fluent's own brush keys (text, backgrounds, strokes, accent, status), so built-in controls follow the palette. Every accent brush is built from `AccentColor`, so changing that one value changes the accent everywhere.
  - Fonts: Segoe UI Variable for text; Cascadia Mono for sizes, versions and counts (list columns, the detail pane's version line, the sidebar counts, the Report numbers).
- Screens, dialogs, code-behind and view models never write a colour: they use the theme's keys (`ThemeTests` fails on a hex or named colour anywhere else). The only exceptions are the overlays Texture Studio draws on a texture (spot outlines, mask layers, split line, light handle, labels), which keep their own colours so they show on any skin; texture images and review sheets keep their own pixels.
- The type badges and location colours (U2-3) are theme keys too: `Type<Kind>Brush` and `Type<Kind>SoftBrush` for look, texture, scene, clothing, morph, preset and other, and `LocationInstalledBrush`, `LocationArchiveBrush`, `LocationKeepBrush`, `LocationInboxBrush`; list row sizes are `ListRowHeight`, `ListThumbSize` and `SelectionBarWidth`.
- The page header and the summary cards (U2-2) take their sizes from the theme too (`TextSizePageTitle`, `PageHeaderMargin`, `PageHeaderMinTextWidth`, `SummaryCard*`); the cards' icon squares use the status colours at 16% (`AccentSoftBrush`, `NeutralSoftBrush`, `HealthySoftBrush`, `NeedsReviewSoftBrush`).
- The toast and the search shortcut hint (U2-5) use `Toast*` and `ShortcutHint*` keys; the search boxes' width and room for the hint are `SearchBoxWidth` and `SearchBoxPadding`, the status dropdown's `StatusFilterWidth`.
- The red for missing dependencies and the VaM indicator, and the amber for warnings, are defined once (`DangerText`, `WarningText` in Shell.xaml), from the theme's status colours.
- Native Windows message boxes and folder pickers are drawn by Windows and follow its own setting.
- Long-running work (scan, Apply, de-bloat analysis) never blocks the window. It shows progress in the status bar or on the Pending screen.

## Remembered UI state

Stored in `settings.json`: window size, position and maximized state; the last section; the collapsed sidebar groups; view mode per section; tile size; list column widths and sort order; detail pane width and whether it's collapsed; the detail pane's last chosen tab (U2-4).
