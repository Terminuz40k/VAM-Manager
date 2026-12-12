# Var Manager backlog (Jira project VM)

Desktop app first. Work the buckets in order; items inside a bucket are listed in build order. Items added later keep their own number, so follow the list order, not the numbers. UI details are in docs/UI.md. Each item is meant to be about a day of work or less: split it if it grows. Items marked **verify in VaM** need the user to test in VaM; stop and ask.

## Milestones

| Milestone | Buckets | Outcome |
| --- | --- | --- |
| **M1** Usable library tool | D0, D1, D2, D3, D4, D5 | Index, grid and list browser, pending changes queue, archive and inbox. After M1 the app already replaces manual file shuffling. |
| **M2** Curation and cleanup | D6, D7, D8, D9, D10 | Looks section, tags, enable/disable, unused/old/duplicate cleanup, report. |
| **M3** Package editing | D11, D12 | Strip dependencies and de-bloat. Highest risk: these modify .var files. |
| **M4** Plugin bridge | D13 | Desktop side of the shared folder, so the plugin phase can start. |
| **M5** VaM plugin | P | Character workspace in VaM. Not detailed yet; break down when M4 is done. |

## M1: Usable library tool

### D0: Foundation

Repo, settings and the safety primitives every later bucket uses.

#### D0-1 Solution skeleton and CI

Create the solution layout from CLAUDE.md (App, Core, Core/Shared, Tests, Fixtures). Add .editorconfig, nullable enabled except Shared, a GitHub Actions workflow on windows-latest, and self-contained single-file publish.

Acceptance criteria:
- [x] `dotnet build` and `dotnet test` pass locally and in CI
- [x] CI publishes one self-contained VarManager.exe as a build artifact
- [x] The app and Core projects reference no NuGet packages; only the test project references xUnit
- [x] Empty WPF window starts
- [x] Core/Shared builds with nullable disabled

#### D0-6 App shell and theme

Main window per docs/UI.md: sidebar navigation, content area, collapsible detail pane, status bar placeholder. Built-in Fluent theme following Windows light/dark. Own MVVM base classes (ObservableObject, RelayCommand) and simple section navigation. Window size, position and last section remembered.

Acceptance criteria:
- [x] Sidebar shows only sections that exist so far (Log, Settings)
- [x] Switching Windows between light and dark mode restyles the app
- [x] No third-party UI libraries

#### D0-2 Settings

Settings for VaM root folder, archive root and inbox folder, stored in `VarManagerData\settings.json` next to the exe. AddonPackages, Saves and Custom are derived from the VaM root. Includes the shared data-file helper: schemaVersion, atomic save with .bak, fallback on corrupt files.

Acceptance criteria:
- [x] Settings screen with folder pickers
- [x] Data-file helper: corrupt file falls back to .bak; unit tests for save, load and migration
- [x] Invalid or missing folders show a clear error and block scanning
- [x] Settings survive restart
- [x] Only the VaM folder is required to scan; archive and inbox are optional, but one that is set must be valid (D0-2a)

#### D0-3 File operations service with safety rules

One IFileOps service that every file change goes through: copy with hash verify, move, delete to Recycle Bin, atomic replace, dry-run mode, VaM.exe running check.

Acceptance criteria:
- [x] Dry-run performs no file changes and returns the planned operations
- [x] Atomic replace leaves the original intact if the write fails
- [x] Running VaM.exe is detected and blocks AddonPackages operations unless overridden
- [x] Unit tests against temp folders

#### D0-4 Action log

Append-only action log in `actions.jsonl`, one JSON object per line: action, source, destination, SHA-256, timestamp, result. A simple log view in the app.

Acceptance criteria:
- [x] Every IFileOps call writes one entry, including dry-runs (marked as such)
- [x] Log view lists entries newest first and filters by action

#### D0-7 Pending changes queue (core)

The queue every file action goes through (docs/UI.md): entries staged by features, saved to `pending.json`, dry-run of the whole queue, and Apply that re-checks each entry against the disk before running it through IFileOps. Conflicting entries are flagged at staging.

Acceptance criteria:
- [x] The queue survives a restart
- [x] An entry whose file changed or vanished since staging is skipped and reported, never applied
- [x] Apply is blocked while VaM.exe runs unless explicitly overridden
- [x] Unit tests for stage, dry-run, apply, skip and conflict

#### D0-5 Fixture generator

Test helper that builds synthetic .var zips: meta.json (valid, BOM, trailing commas, broken), scenes with N Person atoms, appearance presets, hair/clothing/morph/texture files, SELF: and cross-package references.

Acceptance criteria:
- [x] Generates a 10,000-package fixture library in under a minute
- [x] Used by the tests in D1

### D1: Reading .var files

Turn a .var file into structured data, tolerating real-world mess.

#### D1-1 Package name parsing (Shared)

Parse `Creator.Package.Version.var` into creator, package, version. Case-insensitive identity, original case preserved.

Acceptance criteria:
- [x] Valid names parse; invalid names are reported, not thrown
- [x] Plugin-compatible: no System.IO, conservative C#

#### D1-2 Dependency reference parsing and resolution (Shared)

Parse references `Creator.Package.12`, `.latest`, `.minN`. Resolve a reference against the set of available versions.

Acceptance criteria:
- [x] Exact, latest and minN resolve correctly, including when nothing satisfies them
- [x] Table-driven unit tests

#### D1-3 Open a .var and read meta.json leniently

Open the zip, list entries, read meta.json tolerating BOM, trailing commas, comments and string-typed numbers. Flatten nested dependencies.

Acceptance criteria:
- [x] Broken zip or meta.json marks the package `unreadable` with a reason; the scan continues
- [x] Direct and transitive dependencies are both available

#### D1-4 Content summary

From the entries and scene JSON: count scenes, Person atoms per scene, appearance presets, assets by type (hair, clothing, morphs, textures), and total size.

Acceptance criteria:
- [x] Person atoms are detected by atom type in scene JSON
- [x] Large scenes parse without loading the whole package into memory

#### D1-5 Hashing with cache

SHA-256 of whole files, computed lazily and cached by path + size + mtime.

Acceptance criteria:
- [x] A second request for an unchanged file does not re-hash
- [x] Changing the file invalidates the cache

### D2: Index

A fast, incremental file-based index of all three locations.

#### D2-1 Index file format and persistence

`index.json`: one record per physical .var file with location, name, size, mtime, hash, meta.json summary, dependencies and contents summary. Loaded fully into memory at start, with in-memory lookups by full name and by package id. Saved through the data-file helper.

Acceptance criteria:
- [x] 10,000-record index loads in under 2 seconds (target)
- [x] A missing or corrupt index triggers a full rescan instead of an error
- [x] The format is documented in docs/storage.md

#### D2-2 Scanner for AddonPackages, archive and inbox

Walk the three locations (AddonPackages recursively), record each .var with its location type, parse with D1.

Acceptance criteria:
- [x] Fixture library of 10,000 packages indexes completely
- [x] Files that are not .var are ignored

#### D2-3 Incremental refresh

Skip unchanged files by path + size + mtime; remove files that vanished; re-parse changed ones.

Acceptance criteria:
- [x] Refresh with no changes on 10,000 packages: under 10 seconds (target)
- [x] Added, changed and deleted files are all reflected

#### D2-4 Scan on start and Refresh button

Run a refresh on app start and on the status bar's Refresh button (and F5). Progress and Cancel in the status bar, last scan time when idle. The UI stays responsive. No background watching.

Acceptance criteria:
- [x] Progress shows files done / total
- [x] Cancel stops within a second and leaves the index consistent

#### D2-5 Dependency graph queries

Queries for missing dependencies per package, used-by, and transitive dependencies, against enabled packages in AddonPackages.

Acceptance criteria:
- [x] Unit tests on a fixture graph with chains, cycles and missing nodes

#### D2-6 Status bar

Library totals (count and size of AddonPackages and of the archive), selection count and size, and a red VaM-running indicator from a process check every few seconds.

Acceptance criteria:
- [x] Totals match the index after every refresh
- [x] The VaM indicator appears within 5 seconds of VaM starting and disappears after it closes

### D3: Library browser

The Library section: grid and list over the index, the detail pane and the Pending screen.

#### D3-1 Library list mode

Virtualized, sortable table: checkbox column, creator, package, version, size, location(s), dependency status. Selection per docs/UI.md: checkboxes (header = select all matching), click, Ctrl, Shift, Ctrl+A, Esc; "N selected" and Clear selection in the toolbar; context menu. Column widths and sort order remembered. Build the selection model as a reusable component; every later list uses it.

Acceptance criteria:
- [x] Scrolls smoothly with 10,000 rows
- [x] Sortable by every column
- [x] Clicking a checkbox keeps the rest of the selection; clicking a row selects only that row
- [x] Header checkbox selects only what matches the current search and filters

#### D3-5 Thumbnail extraction and cache

Extract the preset .jpg, or the scene .jpg when there is none, into `thumbs\`, keyed by package and entry. Placeholder with the creator's initials when there is no image.

Acceptance criteria:
- [x] Thumbnails are extracted lazily as tiles come into view, off the UI thread
- [x] The cache is invalidated when the package changes

#### D3-6 Grid mode, view toggle and tile size

Virtualized thumbnail grid (WPF built-in virtualization, no third-party panel). Tiles show the thumbnail, creator and name, status badges, favorite and rating slots, and a selection checkbox (shown on hover, on selected tiles, and on all tiles once two or more are selected). Grid/list toggle, grid by default, remembered per section. Tile size slider, remembered.

Acceptance criteria:
- [x] Smooth scrolling through 10,000 tiles at the smallest size
- [x] Selection is kept when switching between grid and list

#### D3-2 Search and filters

Search as you type on creator and package name (Ctrl+F). Filter dropdown: location, missing dependencies, unreadable. Active filters as removable chips.

Acceptance criteria:
- [x] Search updates as you type without freezing

#### D3-3 Detail pane

Right-hand pane per docs/UI.md: metadata, dependencies with installed/missing status, used-by, contents summary, action buttons. With several packages selected: count, total size and the shared actions.

Acceptance criteria:
- [x] Clicking a dependency or a used-by entry navigates to it
- [x] Pane width and collapsed state are remembered

#### D3-7 Pending changes screen

Sidebar entry `Pending (n)` and its screen over the D0-7 queue: entries grouped by action with warnings, remove and clear, Dry-run, Apply with progress and Cancel, and a result per entry.

Acceptance criteria:
- [x] Badge count matches the queue
- [x] Apply results are shown per entry and written to the action log

#### D3-4 Missing dependency report

Library-wide list of missing dependencies, sorted by how many packages need each one.

Acceptance criteria:
- [x] Shows which packages need each missing dependency

#### D3-8 Folder view

A Flat / Folders toggle in the Library toolbar, remembered. Flat lists everything, subfolders included. Folders shows a tree of the AddonPackages subfolders beside the grid or list, each with its package count; selecting a folder shows the packages in it (and, with "Include subfolders", below it). Search and filters apply inside the selected folder.

Acceptance criteria:
- [x] Switching between flat and folders keeps search, filters and selection
- [x] The tree mirrors the AddonPackages subfolders, with counts, and stays fast with 10,000 packages

### D4: Archive

Track and maintain the creator-sorted archive.

#### D4-1 Archive status

Per package: installed only, archived only, both, both but different (hash mismatch). Files under `_reuploads` are indexed as archived re-uploads of their package, not as duplicates. Shown as a column and a filter.

Acceptance criteria:
- [x] Hash comparison runs only for packages present in both places
- [x] "Both but different" is resolved when the installed file matches the main archive copy or any re-upload

#### D4-2 Archive packages

Stage installed packages for archiving in the pending queue; on Apply, copy them to `<archive>/<Creator>/`, matching an existing creator folder case-insensitively or creating it, and verify the hash after copying. Single and bulk.

Acceptance criteria:
- [x] Never overwrites an existing archive file
- [x] A different file with the same name is reported as a conflict, not copied

#### D4-3 Restore from archive

Stage a copy from the archive into AddonPackages in the pending queue. Used by the missing dependency report's restore action.

Acceptance criteria:
- [x] Restore from the missing dependency report fills the gap and updates the index

### D5: Inbox

Process new downloads with confirmation.

#### D5-1 Classify inbox files

Each file: duplicate (same name + hash already present anywhere, including `_reuploads`), re-upload (same name, different hash), older version, newer version, or new.

Acceptance criteria:
- [x] Unit tests for every class
- [x] A file identical to an archived re-upload counts as a duplicate

#### D5-2 Inbox review screen

Inbox section with badge count: list with class and an action dropdown per file, preset to the suggested action. With several files selected, the detail pane sets one action for all of them (Keep both only when all are re-uploads). Add selected or all to the pending queue; Skip stays in the inbox.

Acceptance criteria:
- [x] Nothing runs until applied from the Pending screen
- [x] Setting an action for a multi-selection updates every selected row

#### D5-3 Execute inbox actions

Queue entry types for the inbox: Import = archive + copy to AddonPackages; Archive only; Delete = Recycle Bin; Keep both (re-upload) = archive to `<Creator>\_reuploads\<yyyy-MM-dd>\`, optionally also replacing the installed file. Applied through the pending queue and logged. After Apply, show missing dependencies of newly imported packages.

Acceptance criteria:
- [x] Inbox file is removed only after the archive copy verifies
- [x] A re-upload never overwrites an archive file; the re-upload detail pane compares size, date and hash
- [x] Each action appears in the action log

## M2: Curation and cleanup

### D6: Looks

Know which packages are looks and give them their own section.

#### D6-1 Look heuristic and overrides (Shared)

A package is a look if it has appearance presets, or scenes with Person atoms and little else. Manual overrides stored in `user.json` win on every rescan.

Acceptance criteria:
- [x] The rule is documented in code comments and tested on fixtures
- [x] Overrides survive a full rescan

#### D6-2 Looks section and badges

Sidebar section Looks: the library view filtered to looks, with a preset badge (shipped / none). Context menu: mark as look / not a look (override).

Acceptance criteria:
- [x] Override takes effect immediately and survives a rescan

### D7: Tags and collections

Curate the library. Stored in `user.json`, keyed by Creator.Package so it survives updates.

#### D7-1 Favorites and ratings

Favorite toggle and a 1–5 rating per package, shown on grid tiles, in list mode and in the detail pane. Shortcuts: Space toggles favorite, 1–5 set the rating, 0 clears it. Applied immediately, not through the pending queue.

Acceptance criteria:
- [x] Kept when a new version of the package is indexed
- [x] Filterable

#### D7-2 Tags

Free tags, many per package, with autocomplete and a tag filter.

Acceptance criteria:
- [x] Rename and delete a tag across all packages

#### D7-3 Collections

Named collections of packages, with add/remove from list and grid.

Acceptance criteria:
- [x] A package can be in several collections
- [x] Collection filter

### D8: Enable/disable

Control what VaM loads, safely, using the archive.

#### D8-1 Disable and enable

Disable and Enable as pending-queue entries. Disable: make sure an identical archive copy exists (archive first if not), then delete from AddonPackages. Enable: copy back from the archive.

Acceptance criteria:
- [x] Disable never deletes without a hash-verified archive copy
- [x] Enable restores to the original subfolder

#### D8-2 Bulk by creator, tag or collection

Stage disable or enable for whole groups.

Acceptance criteria:
- [x] The Pending screen shows count and total size per group

#### D8-3 Dependency warnings

Warn, on the queue entry, when a package being disabled is needed by an enabled package. D9-1 adds your own scenes to this check.

Acceptance criteria:
- [x] The warning names the dependent packages

### D9: Cleanup: unused, old versions, duplicates

Find what can leave AddonPackages.

#### D9-1 Scan your own content

Scan loose scene and preset JSON in Saves and Custom (outside .vars) for package references; those packages count as used.

Acceptance criteria:
- [x] References with exact, latest and minN versions are all recognized

#### D9-2 Unused packages

Packages that aren't looks and that nothing enabled, and none of your own content, depends on.

Acceptance criteria:
- [x] List with size and reason

#### D9-3 Old versions

Lower versions of a package where nothing pins that exact version.

Acceptance criteria:
- [x] A version pinned by an exact reference is never listed

#### D9-4 Duplicates

The same Creator.Package.Version present more than once in AddonPackages.

Acceptance criteria:
- [x] Shows every path of each duplicate
- [x] Keeps the copy in the deepest folder; a tie at the deepest level waits for you to pick, and any other copy can be kept instead

#### D9-5 Cleanup section and actions

Cleanup section with the three lists; stage bulk disable (unused, old) or removal of extras (duplicates) in the pending queue.

Acceptance criteria:
- [x] Goes through D8 and IFileOps rules; all actions logged

#### D9-6 Remove the Unused list

User feedback (2026-12-12): the Unused list (D9-2) flagged every package that isn't a look and that nothing uses, so it always hit scripts, assets, skin packs and so on. It is gone, with its code; D9-2 is superseded.

Acceptance criteria:
- [x] The Cleanup screen shows only Old versions and Duplicates, and opens on Old versions
- [x] Old versions and Duplicates work as before
- [x] Cleanup entries already waiting in Pending still apply (the group is only a label; the entries are ordinary Archive entries)

### D10: Library report

One screen with the numbers.

#### D10-1 Report screen

Count and size of AddonPackages and of the archive, looks versus other, largest packages, missing dependencies with restore-from-archive.

Acceptance criteria:
- [x] Numbers match the index
- [x] Restore uses D4-3

## M3: Package editing

### D11: Strip dependencies

Remove unwanted dependencies from meta.json.

#### D11-0 Verify in VaM: ignore option — **verify in VaM**

The user checks whether the Package Manager has a per-package option to ignore missing-dependency errors that also clears the startup error report. If yes, implement setting it instead of D11-2 repacking.

Acceptance criteria:
- [x] Decision recorded in docs/SPEC.md (no such option: strip from meta.json; strip choices recorded in SPEC §7)

#### D11-1 Repack primitive

Replace one entry in a .var: write to temp, verify that the zip opens and meta.json parses, atomic replace. Requires an archive copy of the original first.

Acceptance criteria:
- [x] Byte-identical for all other entries
- [x] Fails safely on a locked file

#### D11-2 Strip UI

Tick dependencies in the detail pane, preview the new meta.json, and stage the strip in the pending queue.

Acceptance criteria:
- [x] After the strip, a rescan no longer reports those dependencies as missing
- [x] Any top-level dependency can be ticked; missing ones are highlighted and ticked by default; nested ones go with their parent
- [x] Settings: *Keep plugin dependencies* (on by default) and *When a stripped dependency is used* (warn if it affects the character · warn · block · say nothing)
- [x] The file keeps its name; the original is archived before the first strip

#### D11-3 Strip log, redo and restore

Log of strips per package; when a new version arrives, offer to redo the strip; restore the original from the archive.

Acceptance criteria:
- [x] Redo applies the same removals to the new version
- [x] Restore returns the archive original
- [x] The detail pane shows what was stripped and when
- [x] Archive status shows **Stripped** instead of "different"
- [x] Restore replaces the stripped file (no copy left in the Recycle Bin) and marks the log entry restored

#### D11-4 Bulk strip

Strip one dependency from many packages at once, for example one missing dependency shared by 40 looks. Builds on D11-2 and D11-3.

Acceptance criteria:
- [x] Choose a dependency, see every package that has it, stage the strip for all of them as one group (Missing dependencies → Strip from N packages)

### D12: De-bloat looks

Repoint bundled copies of other creators' assets to the originals.

#### D12-1 Asset item grouping

Group files into items: hair and clothing (.vam + .vab + .vaj + their textures), morphs (.vmi + .vmb), textures.

Acceptance criteria:
- [x] Fixture tests for each item type

#### D12-2 Match against installed packages

Hash each item's files and find byte-identical copies in other installed packages. Classify each item as matched, modified or unmatched.

Acceptance criteria:
- [x] An item counts as matched only if all its files match
- [x] Matching ignores paths

#### D12-3 Reference rewrite

For matched items, replace every occurrence of the old SELF: path in all JSON entries of the package with `Creator.Package.Version:/path`, and add the dependency to meta.json.

Acceptance criteria:
- [x] Global replace covers storable IDs and morph UIDs
- [x] No partial-path collisions (one path being a prefix of another)

#### D12-4 Apply and report

Stage the de-bloat in the pending queue; on Apply, delete the bundled files, repack (D11-1), verify, log, and report space saved per look and in total. Restore from the archive.

Acceptance criteria:
- [x] Dry-run shows exactly what would change

#### D12-5 Verify in VaM: de-bloated looks — **verify in VaM**

The user loads 5 de-bloated looks in VaM and compares them with the originals: hair, colors, clothing, morphs, textures.

Acceptance criteria:
- [x] All 5 load identically, or the differences are logged as bugs (checked on 3 looks, user decision: all 3 loaded identically)

### D14: Follow-ups from use

Found while using the app. Each is its own item.

#### D14-1 One tile per package

The Library and Looks showed one tile per file, so five versions of a package were five tiles, and favoriting one marked all five (favorites, ratings and tags belong to the package). Now each package (Creator.Package) is one tile, and a filter brings back one per file (user decision).

Acceptance criteria:
- [x] One row or tile per package: its newest installed version, else its newest. Filters and search pick from the versions that match, so with only Archive ticked a package shows as its archive copy
- [x] A "N versions" badge on the tile and a Versions column in the list
- [x] The detail pane lists the other versions with location and size; clicking one shows every version and selects it, so per-version actions work on it
- [x] Filters → "Show every version" brings back one row per file; remembered per section
- [x] Favorites, ratings and tags stay per package (user decision)
- [x] Typing in search over 10,000 packages stays under 100 ms per keystroke

#### D14-2 Archive check progress ends on the right count

Files are hashed in parallel during the archive check, and their progress reports could arrive out of order, so the status could end on "1 of 2"; a test failed now and then in CI.

Acceptance criteria:
- [x] Progress reports count up in order and the last one says all done

#### D14-3 Presets in the detail pane

User request: a look's detail pane says what presets it has, shipped in the package and generated by the plugin (P4).

Acceptance criteria:
- [x] For a look, a "Presets · 1 shipped, 2 generated" section under Location; "Presets · none" says the plugin can make one
- [x] Each generated preset is listed by file name; clicking one shows it in Explorer; the folder is named below the list
- [x] Packages that aren't looks show no Presets section

#### D14-4 Inbox tile view

User request: the Inbox can show its files as tiles with thumbnails, like the Library.

Acceptance criteria:
- [x] Grid and List buttons in the Inbox header; the choice is remembered; the list stays the default
- [x] A tile shows the thumbnail (or initials), the class and a Queued badge, creator, package and version, and the chosen action
- [x] Tiles select like the Library (click, Ctrl, Shift, Ctrl+A, Esc, checkbox); the selection carries over to the list and drives the detail pane
- [x] The detail pane for one file shows its thumbnail

#### D14-5 Preset created badge

User request: next to the grey "No preset" tile badge, a green "Preset created" badge shows on looks the plugin has made a preset for.

Acceptance criteria:
- [x] A look with a generated preset shows a green "Preset created" badge on its tile, in the Library and in Looks
- [x] It shows whether or not the package also ships a preset; "No preset" and "Preset created" never show together

#### D14-6 Readable repack results on the Pending screen

User request: the Dry-run and Apply results cut long text off, and a de-bloat listed every removed file on one line.

Acceptance criteria:
- [x] Entry titles and step lines on the Pending screen wrap instead of being cut off
- [x] A de-bloat or strip result lists each removed file, repointed entry and added or stripped dependency on its own line, under a heading
- [x] The action log keeps its one-line message

#### D14-7 Bundled content in the detail pane

User request: see a look's bloat without opening the .var and guessing which release it comes from.

Acceptance criteria:
- [x] An installed look's detail pane has a "Bundled content" section, worked out off the UI thread when the pane opens
- [x] Each bundled hair, clothing item, morph and texture is listed with its kind and size, and one of: original installed (with Open original), differs from the installed original, or no original installed with a guess at its creator from its folder
- [x] Items made by the look's own creator are counted under one expander, not listed as missing
- [x] A De-bloat button when anything can be de-bloated

#### D14-8 Bloat badge and filter in Looks

User request: find looks that can be de-bloated without opening each one, and switch the badge off for looks whose bundled content can't be helped.

Acceptance criteria:
- [x] On start and after Refresh, a background check finds every installed look that bundles items with an identical original installed; zip listings and hashes are cached in assethashes.json, so only the first check is slow
- [x] Those looks get a tile badge with the count, and Filters has "Can be de-bloated"
- [x] The badge can be switched off per look in its Bundled content section, kept in user.json; the filter leaves those looks out too

#### D14-9 Hub search for bundled items

User request: for a bundled item whose original isn't installed, a quick way to look for it instead of guessing.

Acceptance criteria:
- [x] Items with no original installed have a "Search the Hub" button that opens the browser on a VaM Hub search for the guessed creator and item name

Removed in R1-4 (user decision): the Hub lists packages, not the files in them, so the search never found anything.

### D15: Assets

Hair and clothing as items of their own, not only as parts of packages (docs/SPEC.md, "Assets"). Morphs and textures stay out: a library has tens of thousands of them, and nothing names them the way a .vam names a hair or clothing item.

#### D15-1 Hair and clothing items in the index

Each hair and clothing item a package contains, with what its .vam says (display name, creator, tags, type), and the items each package's scenes and presets use. Read in the same pass that counts scenes, so a refresh costs no extra file opens.

Acceptance criteria:
- [x] index.json lists each package's hair and clothing items with their .vam's displayName, creatorName, tags and itemType; a broken or bare .vam still lists the item by its file name
- [x] index.json lists the items each package's scenes and presets (appearance, hair, clothing; legacy Saves/Person) use, as written: Creator.Package.Version:/…, SELF:/… or a plain path
- [x] Installed packages scanned by an older version are read again once, keeping their cached hash; archive and inbox records are left as they are
- [x] A large scene is still streamed, not loaded whole

#### D15-2 Asset catalog and usage

Every hair and clothing item in the installed packages (the newest installed version of each package), and which installed packages use it. A use resolves like VaM does: an exact version, .latest or .minN to the installed package, SELF:/ to the package itself.

Acceptance criteria:
- [x] Each item lists the installed packages whose scenes or presets use it; uses through exact, .latest and .minN references, and SELF:/ uses, are found
- [x] A use of an item in another version of its package counts for that item (same path)
- [x] Items nothing installed uses are marked unused (a package using its own items, like a hair pack's demo scene, doesn't count)

#### D15-3 Assets section

A sidebar section after Looks with a tile per hair or clothing item, as the Looks section shows looks.

Acceptance criteria:
- [x] Tiles with the item's thumbnail (its .jpg), name, creator and how many looks use it; Hair, Clothing or both; Female or Male; search by name, creator, package or tag; "Unused only"
- [x] Sort by name, creator or uses
- [x] The detail pane shows the item, its package (Show in Library), its tags, and the packages that use it (each opens in the Library)

#### D15-4 Bundled items name their real creator

User request (D14-7 follow-up): the Bundled section guessed creators from folders. A bundled hair or clothing item's own .vam names its creator and item.

Acceptance criteria:
- [x] The Bundled section shows a bundled hair or clothing item's display name and the creator its .vam gives; the folder guess stays for morphs, textures and items whose .vam names none
- [x] Hub search uses those names
- [x] An item whose .vam names the look's own creator counts as the look's own

#### D15-5 Your own scenes count as uses

"Unused" in Assets should mean unused: your own scenes and presets (loose files in Saves and Custom) use items too.

Acceptance criteria:
- [x] The own-content scan keeps the packaged hair and clothing items each of your files uses; files cached by an older version are read again once
- [x] Those files count as uses in Assets ("Used by N" counts packages and your files); the detail pane lists them, each shown in Explorer on click

#### D15-6 Disable from Assets

Act on what Assets finds: take an item's package out of AddonPackages through the usual Disable (archive first, pending queue).

Acceptance criteria:
- [x] The detail pane has "Disable package", staged like Disable in the Library, with the usual warnings when other packages or your own scenes need it
- [x] "Disable packages with nothing used" stages, as one Pending group, every asset package (not a look) whose items are all unused and that no installed package depends on

## M4: Plugin bridge

### D13: Plugin bridge (desktop side)

The shared folder contract.

#### D13-1 Export index for the plugin

Write the index (looks only plus dependency status), tags and overrides to `<VaM>/Saves/PluginData/VarManager/` as versioned JSON. Document the format in docs/bridge.md.

Acceptance criteria:
- [x] Written on every refresh
- [x] Schema version field present

#### D13-2 Import the plugin's action queue

Read queued actions from the plugin (strip, de-bloat, restore from archive, tag changes) and show them for confirmation.

Acceptance criteria:
- [x] Processed entries are marked done, never re-run

## M5: VaM plugin

### P: VaM plugin

Broken down after M4 (docs/SPEC.md, "VaM plugin"). Pure logic goes in `VarManager.Core/Shared` with unit tests; anything that touches VaM's UI or scene needs the user in VaM. Items marked **verify in VaM** are done only after that check.

#### P1 Plugin skeleton and index reader

Session plugin that reads the exported index.

- [x] `BridgeIndexReader` (Shared, C# 7.3) reads exactly what `BridgeExporter` writes — contract test
- [x] Forgiving like VaM: strings for numbers and booleans, comments, trailing commas, BOM; a bad or newer index gives a reason instead of a crash
- [x] The plugin and Shared sources compile against VaM API stubs at C# 7.3 / netstandard2.0 (`tests/VarManager.Plugin.Compile`)
- [x] `tools/build-plugin.ps1` assembles the plugin folder and `VarManager.cslist`
- [x] **verify in VaM**: loads as a Session plugin and shows the look count and list

#### P1-2 Compile against your VaM

The compile check builds against stand-ins for VaM's API, so a call to a VaM method that doesn't exist only fails in VaM. `tools/check-plugin.ps1 -Vam <folder>` builds the same sources against the VaM installed on the machine; it only reads VaM's .dll files.

Acceptance criteria:
- [x] Fails with the compiler error when the plugin calls a VaM method that doesn't exist
- [x] Passes on the current plugin; nothing in the VaM folder is written

#### P2-1 Look filters and search (Shared)

Search by creator and name; filters: tags, favorites, collections, no preset, missing dependencies, modified physics (once P5 exports it). Pure logic over `PluginIndex`.

Acceptance criteria:
- [x] Every filter and search combination is unit-tested
- [x] Sort: favorites first, then rating, then name (and by name, rating or size on request; the index has no date to sort by)

#### P2-2 Look browser UI — **verify in VaM**

Thumbnail grid using the preset `.jpg`, or the scene `.jpg` when there is no preset. Tile: creator · package · version; preset badge (shipped / generated / none); dependency badge (OK / N missing). Search box and filter toggles from P2-1. Paged, so 2,000 looks stay fast.

Acceptance criteria:
- [x] Unit-tested parts: which image a tile uses, badge texts, paging (`LookTile`)
- [x] Favorite, rating and tag controls for the selected look write to the queue (P2-3)
- [x] **verify in VaM**: the grid shows thumbnails and scrolls smoothly with your library

#### P2-3 Favorite and tag from VaM

Favorite, rate or tag a look in the plugin; the change goes to the desktop app through the queue (D13-2).

Acceptance criteria:
- [x] The queue file the plugin writes is read by `BridgeQueue` (contract test)
- [x] The look shows the change at once, before the desktop app applies it (`PluginQueue.ShowPending`; the buttons come with the grid, P2-2)

#### P2-4 New packages notice

Packages added to AddonPackages since the index was exported show as a count, with a notice to press Refresh in Var Manager.

Acceptance criteria:
- [x] Count compares the installed package list VaM reports with the index (`NewPackages`; the index now lists `installedPackages`, docs/bridge.md)
- [x] **verify in VaM**: copy a package into AddonPackages without pressing Refresh; the plugin says 1 new package

#### P2-5 One look per package

Found in use: the plugin listed every version of a look. Each package (Creator.Package) shows once, as its newest installed version, or its newest version when none is installed. Favorites, ratings and tags already belong to the package (user decision).

Acceptance criteria:
- [x] `LookFilter` lists each package once, newest installed version first, else the newest; the counts in the status line are per package
- [x] A shortened list ends with "… and N more" instead of a bare "…"
- [x] **verify in VaM**: a look with several versions shows once

#### P3-1 Apply a look — **verify in VaM**

Apply a look's appearance preset to the selected Person atom, or add it as a new Person atom.

Acceptance criteria:
- [x] Works for a shipped preset and for a generated one (P4): the picker lists both (`LookPresets`), shipped first
- [x] Applies to the selected Person, or the scene's only Person; "Add as a new Person" adds one and applies it
- [x] **verify in VaM**: hair, clothing, morphs and skin load as with VaM's own preset menu

#### P3-2 Open the original scene — **verify in VaM**

Acceptance criteria:
- [x] With several scenes, you pick which one (Scene picker under the selected look; `LookPresets.Scenes`)
- [x] **verify in VaM**: Open scene loads it, and the Var Manager session plugin stays

#### P4-1 Preset transform (Shared)

Turn a Person atom from a scene JSON into an appearance preset (`.vap`), and its breast and glute physics into physics presets. `SELF:/` becomes `<Creator>.<Package>.<Version>:/`. Name `<Scene>_<AtomName>`, folder `Custom/Atom/Person/Appearance/<Creator>/<Package>/`. Which storables count as appearance is an explicit list; anything else is reported, not guessed.

Acceptance criteria:
- [x] Controllers, bones, triggers, animation, plugins and preset-manager storables are left out
- [x] Hair and clothing items keep their sim and material storables
- [x] Physics storables go to Breast and Glute physics presets. Breast or glute physics the look changes from the defaults also go into the appearance preset; physics at their defaults stay out of it (user decision)
- [x] Output parses with the plugin's JSON reader and with System.Text.Json

#### P4-2 Generate presets per look — **verify in VaM**

A picker lists the Person atoms in the look's scenes; ticked ones are written with P4-1, with the scene's `.jpg` as thumbnail. Looks that have a preset are skipped unless forced.

Acceptance criteria:
- [x] The picker lists every Person atom in the look's scenes, plus "Every Person"; files go to Custom/Atom/Person/{Appearance,BreastPhysics,GlutePhysics}/Creator/Package as Preset_Scene_Atom (`PresetGeneration`)
- [x] Looks that ship a preset, or already have that generated one, are skipped unless "Even if the look has a preset" is ticked
- [x] **verify in VaM**: generated presets load like VaM's own, on 10–20 looks, physics included (docs/SPEC.md, "Verify during build")

#### P4-3 Bulk generation and review — **verify in VaM**

One pass over every look without a preset: extract every Person atom, then a review list to delete the ones you don't want.

Acceptance criteria:
- [x] Progress, cancel, and a summary of what was written (`PresetGeneration.Progress` / `Summary`; one look per frame, Cancel stops after the current look)
- [x] Review list of everything generated this session; deleting one removes its appearance preset, thumbnail and physics presets
- [x] **verify in VaM**: a run over your library finishes without stalling VaM, and Cancel stops it

#### P4-4 Generated presets count as presets

Found while checking P4-2 in VaM: after the plugin made a preset for a look, the desktop app still showed it as "No preset".

Acceptance criteria:
- [x] Desktop: a look with a `.vap` in Custom/Atom/Person/Appearance/Creator/Package (the folder P4-2 writes to) shows "Generated" in the Preset column and loses the "No preset" badge; it sorts between none and shipped (`GeneratedPresets`, from the own-content scan, so after the next Refresh)
- [x] Plugin: "No preset only" and the "have no appearance preset" count leave out looks with a generated preset
- [x] **check**: generate a preset in VaM, press Refresh in Var Manager, and the look no longer shows "No preset"

#### P5-1 Physics diff (Shared)

Compare a look's breast and glute physics values with defaults: parameter · default · the look's value. Scenes leave out defaults; presets write every value, so both are compared value by value.

Acceptance criteria:
- [x] Unit-tested on scene-style (sparse) and preset-style (full) storables
- [x] VaM-style string numbers compare by value ("0.50" equals "0.5")

#### P5-2 Defaults and diff view — **verify in VaM**

Read the defaults from a live Person atom; show the diff per look and a "N changed" badge.

Acceptance criteria:
- [x] Defaults read from a Person atom's parameters (each parameter's own default) and kept in `Saves/PluginData/VarManager/physics-defaults.json` (`PhysicsDefaults`)
- [x] The selected look shows its physics per Person atom in its scenes, with a badge per area and one line per change; its tile then shows "Physics: N changed"
- [x] **verify in VaM**: defaults match a fresh Person atom

#### P6-1 Dependencies per look

Installed or missing, from the index.

Acceptance criteria:
- [x] Shown in the look's detail, with what the archive holds (`LookDependencies`): installed, missing but in the archive, or missing and not in the archive; ones needed by a dependency are marked

#### P6-2 Queue for the desktop app

"Fetch missing" (restore from archive), "Strip" and "De-bloat" queue the look for the desktop app (D13-2).

Acceptance criteria:
- [x] The queue entries are the ones `BridgeQueue` accepts (contract test), and the desktop app now accepts `strip` requests (D11-2)
- [x] Buttons on the selected look: Fetch missing from archive, Strip missing dependencies (only the ones it lists itself), De-bloat

#### P6-3 Hub downloader — **verify in VaM**

Hand the dependencies the archive doesn't have to VaM's Hub downloader; if a plugin can't, show the list to copy.

Acceptance criteria:
- [x] Download missing from the Hub hands the missing dependencies the archive lacks to `HubDownloader.DownloadPackages` (exact versions as they are, minimums as latest; `HubList`); the same list fills a field to copy
- [x] **verify in VaM**: whether the downloader can be opened with a list (docs/SPEC.md, "Verify during build")

#### P7-1 Assets in the plugin index

The installed hair and clothing items (the Assets catalog, D15) go to the plugin with the index, so it can offer them in VaM.

Acceptance criteria:
- [x] index.json lists every installed hair and clothing item: the id VaM wears it by, package, path, name, creator, kind, gender, tags, uses and whether a look bundles it (docs/bridge.md); written with every export, also when your own scenes change
- [x] `BridgeIndexReader` reads them (contract test); an index from an older desktop app reads as "no assets listed", not an error

#### P7-2 Asset filters and search (Shared)

Search by name, creator, package or tag; hair, clothing or both; female or male; unused only; looks' bundled items only on request. Sort by name, creator or uses. Pure logic over `PluginIndex`.

Acceptance criteria:
- [x] Every filter, search and sort is unit-tested (`AssetFilter`)
- [x] Tile texts: name, creator, kind and gender, "Used by N" or "Unused"; paging as in the look browser

#### P7-3 Wear an asset from VaM — **verify in VaM**

An Assets panel in the plugin, next to the looks: the filtered items, and Put on / Take off for the selected Person, the way VaM's own hair and clothing menus do.

Acceptance criteria:
- [x] Put on and Take off call VaM's `SetActiveHairItem` / `SetActiveClothingItem` with the item's id on the selected Person, or the scene's only Person (`VarManagerPluginAssets`, its own tab in the plugin); the details say whether that Person wears it
- [x] A female item on a male Person (or the reverse) is refused with a message instead of doing nothing (`AssetFilter.WearProblem`)
- [ ] **verify in VaM**: putting on a hair and a clothing item from a package works, Take off removes it, and the scene saves and reloads with them. *Closed without this check (user decision, 2026-12-06): the user doesn't use the asset panel. Its "Unused" label was replaced in R1-11.*

## Releases

### R0-9 Version 0.9: version number and safe upgrades

The first version for everyday use. From here on every version meets an existing library, settings and data (CLAUDE.md, "Compatibility with existing users").

Acceptance criteria:
- [x] The app has a version number (0.9.0, `Directory.Build.props`), shown in the title bar
- [x] Before a different version uses an existing data folder, the files that can't be rebuilt are copied to `VarManagerData\backups\` (`UpgradeBackup`); a new folder or the same version copies nothing
- [x] The data files as 0.9 writes them are saved in `tests/Fixtures/Data/0.9`, and `CompatibilityTests` checks that this build loads them without losing anything
- [x] CLAUDE.md has the compatibility rules; the README says how to update

### R1 Keep each package in one place (user decision, 2026-12-06)

Using 0.9 showed that Import kept every package twice (in the archive and in AddonPackages), that "Archive" and "Disable" read as the same thing, and that there was no safe way to get rid of a package. From here on a package is in one place: AddonPackages while it is installed, the archive when it isn't. Nothing is ever deleted straight from AddonPackages: a package leaves it for the archive or for a "To be deleted" folder that only the user empties. Archive copies made by 0.9 stay where they are.

#### R1-1 Import moves into AddonPackages only

Acceptance criteria:
- [x] Import moves the inbox file into the top of AddonPackages; no archive copy is made, and no archive folder is needed for it
- [x] Archive only moves the inbox file to the archive; Keep both moves the re-upload to `_reuploads\<date>\`; neither overwrites anything
- [x] Keep both and switch archives the installed file the way Disable does (deleted against an identical archive copy, moved there when the archive has none, or kept in `_reuploads` when the archive has a different file under its name), then moves the re-upload into its place; nothing goes to the Recycle Bin
- [x] Newly imported packages still show their missing dependencies after Apply

#### R1-2 One Archive action, archived packages greyed out

Acceptance criteria:
- [x] "Disable" is renamed "Archive": it takes the package out of AddonPackages into the archive (deleted against an identical archive copy, or moved there). The copy-only Archive button is gone
- [x] "Enable" is renamed "Restore": it puts an archived package back in the AddonPackages subfolder it came from (the top for one never archived here). The separate Restore button is gone
- [x] Bulk actions (creator, tag, collection) and the Assets "Disable" buttons follow the new names
- [x] Archived packages stay in Looks and Library, greyed out with an "Archived" badge
- [x] Stored data keeps its meaning: the `disabled` records in `user.json` and the action log names are unchanged (CLAUDE.md, compatibility)

#### R1-3 Delete to a To be deleted folder

Acceptance criteria:
- [x] Settings has a "To be deleted" folder; it defaults to empty, and Delete asks for it until it is chosen
- [x] Delete moves an installed package from AddonPackages to that folder, staged in the pending queue with the usual warnings (who still needs it); a name already there gets a `(2)` suffix, nothing is overwritten
- [x] Removing duplicates moves the extras there instead of the Recycle Bin when they have no identical archive copy
- [x] Nothing in the app deletes a file from AddonPackages except against an identical archive copy (or a stripped file against its logged original, D11-3); CLAUDE.md's hard rules say so
- [x] Packages that are only in the archive can't be deleted from the app (the archive is append-only)

#### R1-4 Bundled content finds originals in the archive

Using 0.9 showed that "Search the Hub" for a bundled item never finds anything: the Hub lists packages, not the files inside them. The user chose to check the archive first.

Acceptance criteria:
- [x] A bundled item from another creator with no original installed is compared with the archived packages too (not looks), by content as de-bloat does
- [x] When one holds an identical copy, the item says "Original in your archive: Creator.Package.N", and Open original goes to that package in the Library, where Restore puts it back
- [x] The header counts those items ("2 in your archive")
- [x] The "Search the Hub" button (D14-9) is removed for all items (user decision)
- [x] De-bloat still only repoints to installed originals; the archive check only runs when something isn't installed

#### R1-5 Bundled content in folders

User request: the bundled content list gets long; show it like a folder structure, by what it is.

Acceptance criteria:
- [x] Bundled content is shown in folders with counts, closed until clicked: Hair, Clothing, Morphs, Skin, Presets
- [x] Hair and Clothing split into Female and Male when both occur; Morphs split by their folder (female, female_genitalia, male, ...)
- [x] Skin splits into Diffuse, Specular, Gloss, Normal, Detail, Decal and Other, by the slot the look's scenes and presets put each texture in, else by its file name (faceD, Torso_Normal, Lips Decal)
- [x] Presets (.vap under Custom/Atom/Person, older .json under Saves/Person) are listed by type (Appearance, Pose, Skin, ...)
- [x] Each item keeps its status (de-bloatable, differs, in your archive, made for this look) and Open original

#### R1-6 Extract bundled morphs and textures

User request: take a morph or skin texture out of a look before archiving it, so other characters can use it. A morph is a .vmi and a .vmb, and goes to the same folder as in the package, for example Custom\Atom\Person\Morphs\female_genitalia.

Acceptance criteria:
- [x] A bundled morph or texture with no original installed has Extract to VaM in the folder view; hair and clothing aren't offered
- [x] Extract stages a pending change that writes the morph's .vmi and .vmb (or the texture) to the same path under the VaM folder on Apply
- [x] The package is only read; a file already in the VaM folder is never overwritten (refused when staging, and again on Apply); nothing is written into the archive or outside the VaM folder
- [x] Each written file is checked against the package by SHA-256 and gets an action log entry; dry run writes nothing
- [x] A staged extract survives a restart (stored additively in pending.json)

#### R1-7 Quick location filters in Looks and Library

User request: switching between AddonPackages and the archive through the Filters dropdown is cumbersome; add presets to swap between them.

Acceptance criteria:
- [x] Library and Looks have Installed, Archived and All buttons below the search box
- [x] Installed shows only AddonPackages, Archived only the archive, All every location; the pressed one shows which is active
- [x] They set the same remembered location filter as the Filters dropdown; a mix set there presses none, and pressing the active one again changes nothing

#### R1-8 Version 0.9.1

R1-1 to R1-7 as a build for everyday use.

Acceptance criteria:
- [x] Version 0.9.1 in `Directory.Build.props`; a 0.9 data folder is backed up on first start
- [x] The data files as 0.9.1 writes them (To be deleted folder, Archive, Delete and Extract entries, an Extract log entry) are saved in `tests/Fixtures/Data/0.9.1`, and `Compatibility091Tests` loads them; the 0.9 tests still pass
- [x] The single-file exe is built

#### R1-9 Extract a whole folder of bundled content

User request: a look can carry 13 skin maps; extracting them one at a time is slow. Right-click a folder to extract everything in it.

Acceptance criteria:
- [x] Right-clicking a bundled folder that holds morphs or textures offers Extract to VaM; folders with none (Hair, Clothing, Presets) offer no menu
- [x] It stages every morph and texture below that folder (Skin: all maps; Gloss: only the gloss maps; Morphs: every morph folder), one entry each, grouped on the Pending screen as "Extract <folder> from <package>"
- [x] Items whose files are already in the VaM folder or already queued are skipped and counted; nothing is overwritten
- [x] The folder opens and says how many were staged and skipped

#### R1-10 Version 0.9.2

R1-9 as a build for everyday use.

Acceptance criteria:
- [x] Version 0.9.2 in `Directory.Build.props`; a 0.9 or 0.9.1 data folder is backed up on first start
- [x] The data files as 0.9.2 writes them are saved in `tests/Fixtures/Data/0.9.2` and loaded by `Compatibility092Tests`; the 0.9 and 0.9.1 tests still pass
- [x] The single-file exe is built

#### R1-11 Asset labels instead of "Unused"

User request (from the P7-3 check): "Unused" only counts scenes and presets found in packages and your own files, so every item bundled in a character package showed as unused. Drop it and label each tile with what it is.

Acceptance criteria:
- [x] Asset tiles (desktop and plugin) carry a label: "Hair" or "Clothing", and "Hair (bundled)" or "Clothing (bundled)" for an item bundled in a look, in a different colour on the desktop
- [x] "Used by N" / "Unused" is gone from the tiles; the "Unused only" filter (desktop and plugin) and "Archive packages with nothing used" are removed
- [x] Sort by most used and the detail pane's "Used by" lists stay
- [x] The plugin compiles against VaM

#### R1-12 Version 0.9.3

R1-11 as a build for everyday use.

Acceptance criteria:
- [x] Version 0.9.3 in `Directory.Build.props`; a data folder from an earlier version is backed up on first start
- [x] The data files as 0.9.3 writes them are saved in `tests/Fixtures/Data/0.9.3` and loaded by `Compatibility093Tests`; the 0.9, 0.9.1 and 0.9.2 tests still pass
- [x] The single-file exe is built

#### R1-13 Keep folder

User request: with thousands of looks to sort, park the ones to keep in a Keep folder so they clutter neither AddonPackages nor the Looks list; when sorting is done they go back to AddonPackages (user decision: a real folder, not a mark on archived looks).

Acceptance criteria:
- [x] An optional Keep folder in Settings; it must be separate from AddonPackages, the archive, the inbox and the To be deleted folder
- [x] Refresh scans it recursively as its own location, stored in the index as "keep"; a package in it shows as "Kept" (its row prefers the kept file over its archive copy)
- [x] Library and Looks hide kept packages that aren't installed until asked for: a **Kept** preset (shown once anything is kept) lists only them, and "Keep folder" under Filters adds them to the other locations; All doesn't include them
- [x] Opening a kept package from elsewhere (a dependency link) shows kept packages; missing dependencies found only in the Keep folder say "In Keep folder"

#### R1-14 Keep and move back

The actions for R1-13.

Acceptance criteria:
- [x] **Keep** on an installed look stages moving it to the Keep folder; when the archive has no identical copy, the entry copies it there first, so nothing is only in the Keep folder
- [x] Keep on an archived look stages a copy from the archive to the Keep folder
- [x] **Move back** on a kept look stages moving it into AddonPackages; **Move all kept back** stages every kept look as one Pending group
- [x] Nothing is overwritten: a name already at the destination is skipped and reported
- [x] Works on a selection of looks, in Library and Looks
- [x] The Pending screen shows Keep and To be deleted paths short ("Keep\...", "To be deleted\...")

#### R1-15 Hide looks

User request: hide specific looks from the Looks list, such as VaM's built-in looks or looks that are only there as dependencies of others.

Acceptance criteria:
- [x] **Hide** on a look (or a selection) marks it hidden; the mark is stored in `user.json` with tags and ratings and changes no files
- [x] Hidden looks are left out of the Looks list; a "Show hidden looks" switch (under Filters) lists them, greyed out and marked "Hidden", with **Unhide**
- [x] The Library still lists them

#### R1-16 Version 0.9.4

R1-11 to R1-15 as a build for everyday use.

Acceptance criteria:
- [x] Version 0.9.4 in `Directory.Build.props`; a data folder from an earlier version is backed up on first start
- [x] The data files as 0.9.4 writes them, with a Keep folder, the Kept and hidden switches, a hidden look and Keep and Move back entries, are saved in `tests/Fixtures/Data/0.9.4` and loaded by `Compatibility094Tests`; the 0.9 to 0.9.3 tests still pass
- [x] The single-file exe is built

#### R1-17 Apply from the notice

User request: after staging, the screen says "Staged … apply it on the Pending screen"; apply from there instead of going to the Pending screen every time.

Acceptance criteria:
- [x] The notice on Library, Looks, Assets, Inbox, Cleanup, Report and Missing dependencies has an **Apply** button while anything is staged ("Apply 3" when the queue holds 3)
- [x] It runs the Pending screen's Apply on the whole queue: blocked while VaM is running (the notice says so; the override stays on the Pending screen), the rescan afterwards, the action log
- [x] The notice then says how it went, and points to the Pending screen when something didn't run

#### R1-18 Version 0.9.5

R1-17 as a build for everyday use.

Acceptance criteria:
- [x] Version 0.9.5 in `Directory.Build.props`; a data folder from an earlier version is backed up on first start
- [x] The data files as 0.9.5 writes them are saved in `tests/Fixtures/Data/0.9.5` and loaded by `Compatibility095Tests` (the 0.9.4 checks); the 0.9 to 0.9.4 tests still pass
- [x] The single-file exe is built

#### R1-19 Version 0.9.6

Everything merged since 0.9.5 as a build for everyday use (user request, 2026-12-08), including the DAZ files folder and Rescan DAZ files in Settings.

Acceptance criteria:
- [x] Version 0.9.6 in `Directory.Build.props`; a data folder from an earlier version is backed up on first start
- [x] The data files as 0.9.6 writes them are saved in `tests/Fixtures/Data/0.9.6` and loaded by `Compatibility096Tests` (the 0.9.4 checks); the 0.9 to 0.9.5 tests still pass
- [x] The single-file exe is built

#### R1-20 Version 0.9.7

Everything merged since 0.9.6 as a build for everyday use (user request, 2026-12-08): package notes (D16-2), the security scan (U1-4), the app menu (U1-1 to U1-3) and the Texture Studio work merged so far.

Acceptance criteria:
- [x] Version 0.9.7 in `Directory.Build.props`; a data folder from an earlier version is backed up on first start
- [x] The data files as 0.9.7 writes them are saved in `tests/Fixtures/Data/0.9.7` and loaded by `Compatibility097Tests` (the 0.9.6 checks plus package notes); the 0.9 to 0.9.6 tests still pass
- [x] The single-file exe is built

#### R1-21 Test suite memory

The full test suite used up to 31 GB of RAM in one Textures test process, and parallel agents' runs together more than that (user request, 2026-12-09). Make a full run fit in a few GB, without weakening any test.

Acceptance criteria:
- [x] Test classes that load the real samples or build large (2048 and up) images are in one `Large images` collection that runs one class at a time, after the parallel classes; small procedural classes stay parallel
- [x] Static test caches (UV maps, masks, detections, scenes) are released when their class finishes (`ClassCache`, `CacheDictionary`, `ReleaseAfterClass`), followed by a compacting collection
- [x] The Textures test project runs with non-concurrent GC and GC conserve-memory, so garbage from the large images doesn't pile up
- [x] A default `dotnet test` of the Textures project, with the samples, peaks under 8 GB (measured 4.7 GB), with the same tests passing and the same review-only tests skipped; Core and App stay under 0.5 GB
- [x] CLAUDE.md says parallel agents run only filtered tests, one full run at a time, and close their test processes

#### R1-22 Version 0.9.8

A build for the user to test before more is built (user request, 2026-12-09): the Texture Studio screen (T9-1), undo the last Apply (D18-1), sort into folders (D16-1), normal-map blemish detection (T7-2), neck-seam detail leveling (T6-2), the bump-speck fix (T11-6a) and the test memory fix (R1-21).

Acceptance criteria:
- [x] Version 0.9.8 in `Directory.Build.props`; a data folder from an earlier version is backed up on first start
- [x] The data files as 0.9.8 writes them are saved in `tests/Fixtures/Data/0.9.8` and loaded by `Compatibility098Tests` (the 0.9.7 checks plus a sort type override); the 0.9 to 0.9.7 tests still pass
- [x] The single-file exe is built

#### R1-23 Version 0.9.9

A build for the user to test what was merged since 0.9.8: the DAZ files card in Texture Studio (T9-1a), Generate and the job history (T9-4), duplicate morphs and the startup load report (D18-2), pubic hair detection (T7-3) and the dependents list and count (D18-6).

Acceptance criteria:
- [x] Version 0.9.9 in `Directory.Build.props`; a data folder from an earlier version is backed up on first start
- [x] The data files as 0.9.9 writes them are saved in `tests/Fixtures/Data/0.9.9` and loaded by `Compatibility099Tests` (the 0.9.8 checks plus the Texture Studio job history and used-by including stored packages); the 0.9 to 0.9.8 tests still pass
- [x] The single-file exe is built

#### R1-24 Version 0.9.10

A build for the user to test what was merged since 0.9.9: Body swap with tone match and neck seam in either direction and loose map files (T9-5, T9-6), the Cleanup mask view, brushes, mirror and painted masks (T9-2, T9-2b), the material switch (T6-3), the fingernail fix (T11-7), Texture Studio previews (T9-3), the optional plugin mesh dump (T2-5), the backup of your own data (D18-4), the library health check (D18-5) and Package Builder projects (D17-2).

Acceptance criteria:
- [x] Version 0.9.10 in `Directory.Build.props`; a data folder from an earlier version is backed up on first start, now with package projects and painted Cleanup masks
- [x] The data files as 0.9.10 writes them are saved in `tests/Fixtures/Data/0.9.10` and loaded by `Compatibility0910Tests` (the 0.9.9 checks plus the backup settings, a material choice, the health check, Cleanup choices with spots and masks, and a package project); the 0.9 to 0.9.9 tests still pass
- [x] The single-file exe and the plugin folder are built

#### R1-25 Version 0.9.11

A build for the user to test the UI refresh merged since 0.9.10: the dark theme (U2-1), page headers and summary cards (U2-2), rows, tiles and status badges (U2-3), the detail pane tabs (U2-4), and the status filter, Ctrl+K, drag-and-drop into the Inbox and pop-up notices (U2-5).

Acceptance criteria:
- [x] Version 0.9.11 in `Directory.Build.props`; a data folder from an earlier version is backed up on first start
- [x] The data files as 0.9.11 writes them are saved in `tests/Fixtures/Data/0.9.11` and loaded by `Compatibility0911Tests` (the 0.9.10 checks plus the detail pane's last tab); the 0.9 to 0.9.10 tests still pass
- [x] The single-file exe and the plugin folder are built

#### R1-26 Version 0.9.12

A build for the user to test what was merged since 0.9.11: the Brows tab steps (T9-7), the pubic hair cleanup that fills only the hair and keeps the labia (T7-6), the Convert tab's picker and Convert all for several images per map, and converting a face texture alone (T11-10), and the Package Builder's reference options and fixes (D17-3).

Acceptance criteria:
- [x] Version 0.9.12 in `Directory.Build.props`; a data folder from an earlier version is backed up on first start
- [x] The data files as 0.9.12 writes them are saved in `tests/Fixtures/Data/0.9.12` and loaded by `Compatibility0912Tests` (the 0.9.11 checks plus a package project's reference options and fixes); the 0.9 to 0.9.11 tests still pass
- [x] The single-file exe and the plugin folder are built

#### R1-27 Version 0.9.13

A build for the user to test what was merged since 0.9.12: turning preload morphs off and on per package (D18-3), the Package Builder's Build button, change detection and loose-file cleanup (D17-4), the colour options for washed-out skins (T5-6), the calmer Cleanup tab with Reset, the details pane list and the sensitivity slider (T7-7), and the fixes for the Inbox's Open folder and drag and drop (U2-6), duplicate morphs across versions of one package (D18-7) and security false alarms on using directives (U1-6).

Acceptance criteria:
- [x] Version 0.9.13 in `Directory.Build.props`; a data folder from an earlier version is backed up on first start
- [x] The data files as 0.9.13 writes them are saved in `tests/Fixtures/Data/0.9.13` and loaded by `Compatibility0913Tests` (the 0.9.12 checks plus a package project's build records with a trimmed one, the Cleanup tab's sensitivity, a switched-off mask and a removed spot, and a preload-morphs strip record); the 0.9 to 0.9.12 tests still pass
- [x] The single-file exe and the plugin folder are built

#### R1-28 Version 0.9.14

A build for the user to test what was merged since 0.9.13: the new Texture Studio layout (U3), the Skin Builder with its preview (T13-2 to T13-6), converting a whole set (T11-13b) with shared maps and clearer file names (T11-10), the genitals tile (T11-8), Cleanup on the genital map (T7-8), the nipple and genital colours (T5-6), package rebuilds after a cleanup (D17-6) and the calmer Duplicate morphs list (D18-7).

Acceptance criteria:
- [x] Version 0.9.14 in `Directory.Build.props`; a data folder from an earlier version is backed up on first start
- [x] The data files as 0.9.14 writes them are saved in `tests/Fixtures/Data/0.9.14` and loaded by `Compatibility0914Tests` (the 0.9.13 checks plus the Skin Builder's tray, preset and slider profiles, the genitals donors, the nipple and genital colour, and a build that left a file out); the 0.9 to 0.9.13 tests still pass
- [x] The single-file exe and the plugin folder are built

## Additions (user requests, 2026-12-08)

Buckets added after Phase 1 shipped (U2 added 2026-12-09, U3 2026-12-12). They don't block Phase 2. Order and timing:

| Bucket | Jira epic | When |
| --- | --- | --- |
| U1 App menu and package security | VM-200 | Any time. U1-1, U1-2, U1-3 one after another (same menu); U1-4 alongside them; U1-5 after U1-4 |
| D16 Library sorting and notes | VM-213 | Any time |
| D17 Package Builder | VM-216 | After Phase 2, or alongside it when an agent is free |
| D18 Library health and safety | VM-222 | Any time. D18-3 after D18-2; D18-5 after U1-4 and D18-2 |
| U2 UI refresh from the Figma concept | VM-236 | Any time. U2-1 first, then one screen at a time |
| U3 Texture Studio layout | VM-294 | U3-1 any time; U3-2 after U3-1 and the open Texture Studio tab PRs (T7-8, T11-10); U3-3 after U3-2 |

Not planned (user decision, 2026-12-08): profiles that switch sets of packages in and out of AddonPackages. They need either a lot of file moving or folder links, and the user has tried links and doesn't want them.

### U1: App menu and package security

#### U1-1 Regroup the sidebar menu

The app now covers more than .var handling. Group the sidebar into four top-level areas, with shared screens at the bottom:

- **Var Management:** Looks, Library, Assets, Inbox, Cleanup, Report, Package Builder (D17)
- **Texture Studio:** Body swap, Skin cleanup, Brows, Convert, Convert to DAZ (Phase 3)
- **Morph Studio** (Phase 3): Import to VaM, Export to DAZ
- **Tools:** Security scan, Strip dependencies, Bulk strip, De-bloat, Extract, Health check (D18-5)
- **Bottom of the bar:** Pending, Log, Settings

Note: T9-1 plans Texture Studio as one screen with tabs; listing its parts in the menu changes that slightly. Each menu entry may open the matching tab.

Acceptance criteria:
- [x] Every existing screen is reachable from the new menu
- [x] Groups can be collapsed, and the collapsed state is remembered
- [x] The last open section is still remembered across restarts

#### U1-2 Quick filters under Looks in the menu

The Looks entry in the sidebar gets sub-entries for the quick location filters (R1-7): Installed, Kept, Archived, All. After U1-1.

Acceptance criteria:
- [x] Each sub-entry opens Looks with the matching filter, and the toolbar shows the same filter as selected
- [x] Each sub-entry shows its count
- [x] Choosing a filter in the toolbar highlights the matching sub-entry

#### U1-3 Greyed-out menu items for planned features

Show every planned but unbuilt feature in the menu, greyed out. The list of planned items lives in one data file, not spread through code. After U1-1.

Acceptance criteria:
- [x] Planned items are greyed out and can't be opened
- [x] Hovering a planned item shows "Planned" and its phase
- [x] When a feature ships, enabling it is a one-line change in the data file

#### U1-4 Security scan of .var packages

Scan packages for plugin code (`.cs`, `.cslist`, `.dll`) and sort each package the way community tools do: no plugins, clean plugins, suspicious, possible malware. Flag code that contacts the internet, opens links or files outside VaM, or is hidden or encoded, without the user asking. A warning badge on tiles, a filter, and a Security screen under Tools.

Out of scope: removing creator watermarks or buyer IDs used to trace leaked paid content.

Rules live in `src/VarManager.Core/Security/SecurityRules.json`, each with a plain-words reason; raising its `version` re-checks only the code of every package once. The results stay in each package's index record (`security`), so U1-5 can strip the listed code files.

Acceptance criteria:
- [x] Every flag names the file, the line and the reason in plain words
- [x] Results are cached in the index and re-checked only when a package changes
- [x] Scanning 10,000 packages adds under a minute to a full scan (target)
- [x] The screen states that a clean result doesn't prove a package is safe
- [x] Unit tests on fixture packages for each category

#### U1-5 Strip flagged code from packages

Remove flagged plugin files from a package with the repack primitive (D11-1), staged through Pending, single or bulk. After U1-4.

Acceptance criteria:
- [x] Dry-run lists every file that would be removed and the scenes or presets that reference it
- [x] The original is archived first and can be restored
- [x] A warning names scenes that may stop working without the removed plugin
- [x] A rescan shows the package as clean or without plugins

Built (U1-5): Security screen (one package or every listed one) and the Library's right-click menu. Removed: the flagged files, every .cslist naming one, and the other parts of those lists that no kept list names. Uses are looked for in the package, in installed packages that depend on it, and in your own files. Logged in the strip log (`codeFiles` on the strip record), so the package shows as Stripped, Restore original works, and the D11-3 delete-against-original rule applies. Enable warns when it brings flagged code back, and the D11-3 redo offer includes the code strip. Uses in other packages are searched only in installed packages that declare this one as a dependency in meta.json.

#### U1-6 Security scan: a namespace import alone isn't flagged

User report (2026-12-10): a plugin package was flagged "possible malware: changes the Windows registry" because of an unused `using Microsoft.Win32;` at the top of its script (IDEs add these unasked); nothing in its code touches the registry.

Acceptance criteria:
- [x] A registry or native-code import alone gives no flag (test)
- [x] Code using an imported namespace, an alias or `using static` is still flagged, and rules that rely on the import (file access, network, reflection) still see it (test)
- [x] The reported package scans clean (checked once against the user's file, not committed)
- [ ] User checks in the app

As built (U1-6): a rule can set `"ignoreImports": true` in `SecurityRules.json`; `SecurityScanner` then matches it against the code view with lines that only import a namespace (`using A.B;`, `global using A.B;`) blanked. Only `registry` and `native-code` set it, because they catch every real use by other patterns; file access, network, reflection and the other rules still see imports (review finding). An alias (`using R = Microsoft.Win32.Registry;`) and `using static` are never blanked. Rules version 3 → 4, so every package with plugin code is checked again at the next scan.

### D16: Library sorting and notes

#### D16-1 Sort packages into folders by type and creator

An on-demand cleanup action that moves packages into a fixed folder structure:

- **AddonPackages:** `<Type>\<Creator>\`, for example a hair package by Theuf goes to `AddonPackages\Hair\Theuf\`
- **Archive:** `<Creator>\` (already the D4-2 rule; this sorts files that are not there yet, and leaves `_reuploads` as it is)

User decision: sorting only runs when the user starts it. The AddonPackages root is where the user handles new files, so nothing else sorts automatically: Inbox Import still puts new packages in the root, and Restore, Enable and Move back keep their current placement.

Type comes from what the app already detects: Looks, Hair, Clothing, Morphs, Textures, Scenes, Plugins, Other. A package holding several types gets one by a documented priority rule. The user can reclassify any package from the detail pane or context menu, singly or for a selection; the choice is stored in `user.json` keyed by `Creator.Package` (like the look override). Creator folders match existing ones case-insensitively. VaM scans AddonPackages recursively and references don't include folders, so moving doesn't break references.

Acceptance criteria:
- [x] Started only by the user: for a selection, a folder, or the whole library
- [x] Staged through Pending, with a dry run listing every move as from → to; blocked while VaM runs
- [x] Never overwrites: a same-named file at the destination is reported as a conflict
- [x] Reclassify changes the type shown in the app at once; the files move only on the next sort
- [x] The detail pane shows the detected type, any override, and where a sort would put the package
- [x] The type list and priority rule are a data file, unit-tested on fixtures
- [x] Tags, favorites, ratings and notes stay attached after the move

Built (D16-1): the types and their priority are in `src/VarManager.Core/Sorting/PackageTypes.json`: a package gets the first type whose facts hold, in the order Looks, Scenes, Plugins, Hair, Clothing, Morphs, Textures, Other (a look bundles everything else; a scene often bundles plugins and assets; hair and clothing often bring their own morphs and textures). Looks uses the Looks verdict with the user's look choice; Plugins uses the security scan's code files. Started from the Library's right-click menu (**Sort into folders** for the selection, **Sort folder … into folders** for the folder chosen in the folder view), the detail pane, and Cleanup (**Sort whole library into folders**). Each move is one `Sort` entry with a `move` step, grouped on the Pending screen by what was sorted. Type and creator folders that exist are used whatever their case. A selection sorts the file each row shows (the installed one, else the archive copy); the whole library sorts every installed and archived file. Left where they are: re-uploads in `_reuploads`, archive copies a strip log points at (a stripped package is deleted against that path, D11-3), files in the inbox or the Keep folder, and files whose name isn't `Creator.Package.Version.var`. **Set type** stores the choice as `sortType` (a type id) per package in `user.json`, left out when there is none, so no schema change; an id this version doesn't know is kept but not used. The file safety layer now lets a `.var` be renamed into another folder of the same archive (same drive, same file name, never into or out of `_reuploads`); every other move in the archive stays blocked. Undo (D18-1) moves a sort back the same way: inside AddonPackages, or inside the archive under the same rules, so the archive keeps one copy. Going back to 0.9.7 ignores `sortType` and keeps it when it saves; 0.9.6 and older drop it when they save `user.json`.

#### D16-2 Notes on packages

A free-text note per package ("skin normal map missing, otherwise fine"). Stored in `user.json` keyed by `Creator.Package`, applied immediately rather than through Pending. A note can optionally apply to one version only.

Acceptance criteria:
- [x] Add, edit and clear a note from the detail pane and the context menu
- [x] Tiles and list rows show a note icon; hovering shows the note
- [x] A "Has note" filter, and search also matches note text
- [x] Notes survive rescans, new versions, archiving and moves
- [x] Notes are included in the plugin export and shown in the plugin's look detail (additive bridge field)

Built (D16-2): `note` (every version) and `versionNotes` (by version number) per package in `user.json`, both left out when empty, so no schema change. A version's own note shows instead of the shared one; saving without "Only for vN" makes it the shared note again. The context menu's **Add note…** / **Edit note…** opens a note editor above the list for the whole selection; **Clear note** clears the note that shows on each selected package. The plugin index gets `note` per look; the plugin shows it in the look detail and its search matches it. A note typed in the pane or the list editor is saved when you move to another package (Esc cancels). From this version on, `user.json` keeps fields it doesn't know (written by a newer version) when it saves. Going back to 0.9.6 or older loses notes; `backups\` keeps a copy.

### D17: Package Builder

A replacement for VaM's built-in Package Builder: build .var packages from files in Custom and Saves, kept as saved package projects so updating is a rebuild. Known risk: reference rewriting is where VaM's own builder has had bugs (VaM 1.22 fixed trigger references), so D17-1 sets the rules from real packages first.

#### D17-1 Map how VaM's Package Builder writes packages

Unpack packages the user built with VaM's Package Builder and compare them with their source files in Custom and Saves. Record in `docs/SPEC.md` how VaM rewrites references (local paths to `SELF:/`, other packages, triggers, `hair:`/`clothing:`/`toggle:` styles), which meta.json fields it writes and how, how versions are numbered, and what it leaves in AddonPackagesBuilder. Ask the user which of their packages to use.

Acceptance criteria:
- [x] Every reference form found in the samples is listed with before and after examples
- [x] meta.json fields and their allowed values (licence types) documented
- [x] The comparison packages are kept as local test inputs outside git (they may hold third-party content)

As built (D17-1): the mapping is `docs/SPEC.md` section 12 (Package Builder: how VaM writes packages), with invented examples only. It covers the reference rewrite rules with before and after examples, every `meta.json` field and value (licence types read from VaM 1.22's own builder strings), version numbering, the zip format, what VaM leaves in `AddonPackagesBuilder` and open questions. Sources: six packages the user built with VaM's Package Builder, their prep folders, the sources still in Custom, and the builder's code in VaM's managed assembly (read only; VaM was not run and nothing in the VaM folder was changed). The six packages stay on the user's machine in `test vars/builder samples/` at the repo root, which is git-ignored (`.gitignore`). The diff test (D17-3, used again in D17-4) reads them from `VM_TEST_VARS` (default `<repo>\test vars`, sub-folder `builder samples`) and skips cleanly when they're absent. Most of the samples' original sources are gone. The test therefore unpacks each sample into a scratch folder and rebuilds it (VaM's rewrite is idempotent). It gives the rewriter a stub catalogue of the referenced packages, built from the sample's own `meta.json` dependencies (id, version, whether it has scripts, licence), and compares parsed references, dependency keys and `meta.json` fields (SPEC 12). The decisions on D17-1's open questions are recorded in SPEC 12 for D17-3.

#### D17-2 Package projects, metadata form and file picker

A Package Builder screen. A package project is saved in `VarManagerData` (creator, package name, metadata, included files and folders), so it can be reopened later. Metadata: creator, package name, licence dropdown, description, credits, instructions, promotional link, with names checked against VaM's rules. File picker: a tree of Custom and Saves with checkboxes and search; adding a scene, look or preset offers the local files it uses, from the existing own-content and asset scans.

Acceptance criteria:
- [x] Projects survive a restart and list their last build version
- [x] Including a folder includes files added to it later
- [x] Adding a scene offers its local files, each of which can be unticked

As built (D17-2): **Var Management › Package Builder**. Each project is `VarManagerData\PackageProjects\<id>.json` (schema 1, saved as it changes with the usual temp file, atomic replace and `.bak`; a corrupt file falls back to its `.bak` and is kept aside; one with no readable copy is reported and left alone; fields from a newer version are kept), and joins the D18-4 backup. Paths are relative to the VaM folder. A ticked folder is stored as a folder and read again whenever the project is resolved (`Core/Builder/ProjectFiles.cs`), so files added later are in; unticking inside it stores an exclusion; a file or folder ticked inside a left-out folder counts on its own. Names use VaM's rules from `PackageName` plus the characters Windows refuses in file names. The licence list (FC, CC BY, CC BY-SA, CC BY-ND, CC BY-NC, CC BY-NC-SA, CC BY-NC-ND, PC, PC EA, Questionable) was read from VaM 1.20's own Package Builder strings; VaM's secondary licence for PC EA (a licence that takes over after a date) isn't offered yet, for D17-4 to decide with D17-1. The offer of local files (`Core/Builder/LocalFiles.cs`) reads the scene, look or preset's JSON string values and keeps those that name an existing file under Custom or Saves, in the path forms the app already sorts out (`TexturePaths`: VaM-relative, or relative to the file's folder; package references and `SELF:/` are skipped); found hair, clothing, presets and `.vaj` files are read in turn, so a hair or clothing item brings its `.vab`, `.vaj`, thumbnail and the textures its settings name (not the other items in its folder), a morph its `.vmb`, and files their thumbnails. `..` in a path is resolved and a path that ends up outside Custom or Saves is never offered or included. The own-content scan (D9-1) only keeps package references, not local paths, so the offer reads the file itself when it is ticked. A click on a half-ticked folder includes all of it. An offer is dropped when its scene is unticked first or a later tick replaces it. Typed fields save 0.6 s after the last keystroke, when another project opens and when the app closes; the form warns when another project builds the same Creator.Package. Delete sends a project to the Recycle Bin after asking (its `.bak` first). The upgrade backup (R0-9) now also copies `PackageProjects\*.json*` and `CleanupMasks\*.png` into the same sub-folders (review of D17-2). Nothing is built and nothing in Custom or Saves is changed (D17-3, D17-4).

#### D17-3 Reference rewriting and dependency check

Before a build, rewrite references in the included JSON following the D17-1 rules: local paths to included files become `SELF:/`, references to other packages become dependencies. Shown as a check list before building. Pure logic, unit-tested. After D17-1.

Acceptance criteria:
- [x] Rebuilding the D17-1 sample packages gives the same references as VaM's builder (diff test)
- [x] Each dependency shows installed or missing, with its version reference
- [x] A reference to a local file that isn't included is a warning naming the file and the scene that uses it, with "Add it" as a fix
- [x] Trigger and `hair:`/`clothing:`/`toggle:` references are covered by tests

As built (D17-3): the rewrite is `Core/Builder/BuildRewriter.cs`, pure logic following SPEC 12 and its decisions for D17-3 (see SPEC 12, "As built (D17-3)"). `Core/Builder/BuildChecker.cs` runs it on a project from disk, using the installed packages from the index. The Package Builder's files card has a second tab, **Check before building**. It holds the two version options (saved with the project; VaM's defaults Latest and Exact), a **Check** button, and two lists. **Dependencies** shows each key as it would be written, with Installed, Missing or Other version and the version reference in words. **References** shows problems first: missing files and paths outside the VaM folder. Warnings follow: a local file left out, named with the files that use it, with **Add it**, which adds it with its companions; and a case or slash mismatch, with **Fix**, which makes the build write the real path without changing the source file. A stored fix shows as fixed, with **Undo fix**. The check runs off the UI thread, and a failure shows as an error notice. A library refresh, including the one after Apply, marks a shown check as out of date. Nothing is written to Custom, Saves or AddonPackages. The diff test matches VaM on all six samples (references, dependency keys and reference issues). It shows that local references become `SELF:/` and that the rewrite is idempotent. The samples' package references are already in their final form, so the Latest, Minimum and Exact transforms are covered by the version-grid unit tests instead. The empty "offer" box that D17-2's Files card always showed (a ContentControl applies its template even when the offer is null) is now hidden when there is no offer. Not done here: the check doesn't yet warn about PC or Questionable licences of dependencies (D17-4, with the build).

#### D17-4 Build, update and clean up

Build `Creator.Package.N.var` with the next version: written to a temp folder, checked that the zip opens and meta.json parses, then placed in AddonPackages through Pending. No AddonPackagesBuilder copy is left behind. Reopening a project shows which included files changed since the last build and rebuilds as the next version. After a build, offer to archive the loose originals in Custom and Saves through Pending, so VaM doesn't see the content twice.

Acceptance criteria:
- [x] Never overwrites an existing package version
- [x] The build is logged, with the file list and the meta.json written
- [x] Changed-file detection uses size, date and hash
- [x] Cleanup archives only files that are inside the built package

As built (D17-4): the Package card has a **Build** button and the files card a third tab, **Build** (SPEC 12, "As built (D17-4)"; UI.md). The next version is one above every version of the package found in the index, AddonPackages, the archive (with `_reuploads`), Keep, the inbox, To be deleted, the staging folder, Pending and the project's own builds. Build runs the check again; broken references, missing packages and unreadable files stop it until **Build anyway** (they go into meta.json, as VaM does), and VaM's licence warnings show without stopping it. The package is written to `VarManagerData\BuilderStaging` (new row in the CLAUDE.md data table), verified (it opens, meta.json parses and names the package, every file has the SHA-256 written) and only then kept, never over an existing file; Pending gets one **Build package** entry that moves it into the top of AddonPackages, refused when that file exists or is queued, and the move itself never overwrites. Nothing goes to `AddonPackagesBuilder`. Apply logs the move in `actions.jsonl`; the project keeps a build record (additive field `builds`; older projects load with none, tested): the package's SHA-256 and size, the meta.json text, the issues and warnings, and every file with its size, date and SHA-256 at build time and the SHA-256 of its packaged copy. Reopening a project lists the files changed, added or removed since the last build: size first, the same size and date count as unchanged, and the same size with another date is hashed. Once the build is in AddonPackages, **Clean up loose originals…** lists the package's files found loose in Custom and Saves, each compared by SHA-256 with its copy inside the installed package; only identical files are archived by default, rewritten scenes and presets (unchanged since the build) only when ticked, and a companion of a file that stays loose stays too. Loose-file archiving is new (decision): files move through Pending to `<archive>\<Creator>\_loose\<Creator.Package.N>\` at their VaM-relative paths, never deleted and never over a file in the archive (an identical copy already there stands in for the move). The diff test now also builds each of the six D17-1 samples from its own content list with the real writer and matches VaM on files, JSON values, dependency keys and meta.json fields. Not done: PC EA (needs an end date and a secondary licence; Build says so) and a preloadMorphs option.

After review (D17-4): **VaM closed for loose files.** Apply and FileOps now also need VaM closed when a step takes away or changes a file in the VaM folder's Custom or Saves (a move, delete, recycle or repack there), not only for AddonPackages; a copy or a new file written there (Texture Studio's looks) still isn't blocked. `QueueLocations` and `FileOpsLocations` gained an optional `VamRoot` (Phase 1 integration point). **Cleanup keeps what stays needs.** A loose file a kept loose scene, preset or item of the same build names by plain path stays loose too (repeated until nothing more stays), shown as "Kept: a loose file that stays uses it"; so by default a rewritten scene keeps its textures. The card says that other loose scenes outside the package that use these files aren't checked. Each cleanup step carries the loose file's SHA-256 (`expectedSha256`), so Apply skips a file changed after the comparison. Undo (D18-1) brings archived loose files back by copying them from the archive (tested). **Installed** now means the same size and SHA-256 as built; the hash recorded at build time is remembered for the AddonPackages path, so the move doesn't cost a second hash, and any other file is hashed once per size and date (off the UI thread). **Not installed:** a last build that is neither in AddonPackages nor in Pending shows "(not installed)" in the project list and the editor, and "changed since the last build" compares with the newest build that is installed or waiting in Pending (the last one when none is). **Build history:** only the newest three builds keep their file list, meta.json and messages; older ones keep version, date, file name, size and SHA-256 (`trimmed: true`, left out when false; additive). A slower earlier "look for changes" no longer overwrites a newer one. `programVersion` is now `1.22.0.8`, what VaM 1.22's builder wrote in the user's newest samples (four samples say `1.20.77.9`, two `1.22.0.8`); the sample test also compares each dependency's nested tree and `customOptions`, and logs each sample's programVersion (all six match).

#### D17-5 Verify in VaM: built packages — **verify in VaM**

Build a scene package and a look package with the app, archive the loose originals, and load both in VaM.

Acceptance criteria:
- [ ] Both load with no missing-file or reference errors, and look the same as before packaging (user check)
- [ ] An updated version of one of them loads too
- [ ] Problems logged as new items

#### D17-6 Change a built project and build the next version

After a build and a cleanup of the loose originals, the project's files are in the archive, not in Custom and Saves. The next version left them out, and links to them were reported as broken. After D17-4.

Acceptance criteria:
- [x] After a build it is clear how to change the project and build the next version
- [x] Files cleaned up after a build are still part of the project: the next version contains them without copying anything back by hand
- [x] A build never leaves out an included file without asking
- [x] The cleaned-up files can be put back in Custom and Saves through Pending, to edit them in VaM
- [x] The Files, Check before building and Build tabs are easy to spot, and it is clear which one is open
- [x] After a cleanup, links to files kept in the archive are not reported as broken: not for files already in the project and not for files added later

As built (D17-6): **Cause of the broken links:** the project's file list and the reference rewriter only looked in Custom and Saves, so after a cleanup a version 1 file was neither included nor found, and every link to it became "file is missing". Now one resolver (`Core/Builder/LooseArchive.cs`: `ProjectDisk`, `LooseArchive`) says where a project file is, and the file list, picker, search, local-file offers, Check, changes, build and cleanup all use it: the loose file first, then the copy under `_loose` in the archive, only when its size and SHA-256 match what a build of this project read (SPEC 12, "As built (D17-6)"). A copy that differs is never used. **No fallback to the package's own copy** (decision): a scene inside the package has rewritten references, so it isn't the original, and a file the user deleted from a ticked folder would come back unseen. Such a file is listed as not found and the build asks: **Build without them** or **Cancel**. The answer is kept in the build record (additive `leftOut`), so a ticked folder's file isn't asked about at every build; a file ticked itself is asked about until it is taken out. With the archive out of reach, every build asks. Trimmed build records now keep the lines of files no newer build lists, or their archived copies couldn't be checked any more. **Screen:** the Build button names the version ("Build version 2"), the Build tab says how to change the project, with **Change files**; cleaned-up files are listed as kept in the archive and can be taken out or added; **Put the files back** stages verified copies out of the archive. A link to an archived file taken out of the project says so, with **Add it**. The tabs use a new shared style (`SectionTabControl` in `Themes/Shell.xaml`, sizes in `Theme.xaml`); the Texture Studio's tabs are unchanged. A cleanup deletes a loose file against an identical copy from any earlier version, so nothing is stored twice. A copy out of the archive into Custom or Saves now needs VaM closed (put back, and the undo of a cleanup). Also fixed: deleting a project with an unsaved edit could write it back.

After review (D17-6): a file the user deletes or renames after **Put the files back** (or after undoing a cleanup) no longer comes back silently: it is shown as removed after it was put back, and the build asks whether to use the archived copy or leave it out (additive `putBack` on the project, `fromArchive` and `applied` on the build record). Every file a build recorded is found or named, also when a cleanup is applied while the files are listed, and Build and Apply never run together. An answer counts only once that version is applied, and covers a ticked folder that is gone. Files cleaned up after a build whose file list 0.9.13 trimmed are named and asked about, because they can't be verified. A cleanup after a creator rename finds the copies under the old name. Checking archived files shows progress with Cancel, and each file is hashed once per session while its size and date stay the same. The build message names links to archived files that were taken out of the project. Second review: an Apply waits until the build is staged, not only built; the queue can be changed while an Apply runs; an error during or after an Apply is shown on the Pending screen and no longer skips recording what was applied; a build counts as applied only when the moved package has its SHA-256 (builds recorded without one: the same file name).

Deferred (D17-6): putting back single files instead of all of them, and saying that a missing file's copy is in another project's archive folder.

### D18: Library health and safety

#### D18-1 Undo the last Apply

One button that reverses what an Apply changed, using the action log and the archive copies. Undo is itself staged as a Pending group with a dry run. The Log screen offers Undo for each earlier Apply too, newest first.

Acceptance criteria:
- [x] Moves are moved back, archived packages restored, repacked packages restored from their archive original, files in To be deleted moved back
- [x] An entry whose file changed since the Apply is skipped and reported, never forced
- [x] Undo is offered only for steps that can be reversed; the rest are listed as such
- [x] Tags, notes and overrides aren't touched

Built (D18-1): **Undo this Apply** under the results on Pending, and on the Log screen an Applies list (newest first) with a preview of the chosen one's undo (undone, can't be undone, changed since) plus **Undo this Apply** and **Undo last Apply**. The undo is staged as one Pending group ("Undo Apply of …"), with the usual dry run, VaM check and action log. Action log lines gain optional `applyId`, `entryId`, `entryAction`, `entryTitle`, `archiveCopy` and `modifiedUtc`; pending steps gain optional `expectedSha256` (Apply skips the entry when the file's SHA-256 no longer matches). No schema bump. Reversals: a move is moved back (out of the archive it is copied back, the archive keeps it), except a move into AddonPackages from anywhere but To be deleted or Keep (an inbox import or switch), which would take a package out of AddonPackages and is listed as not reversible, holding back its whole entry; a delete against the archive is reversed by copying the archive copy back; a copy out of the archive (Restore, Keep) is deleted against that archive copy; a repack gets its archive original back (RestoreOriginal, so the strip log marks it restored); an extracted file goes to the Recycle Bin. Not reversible, listed: the Recycle Bin, copies into the archive, a restore of an original, a deleted stripped package (its archive copy is the original: use Restore). Every file is checked against the log (size, modified time when logged, SHA-256), nothing is overwritten, and one changed file holds back its whole entry. Lines written by 0.9.7 and earlier have no Apply id: they are grouped by time (a gap over 5 minutes or a dry run starts a new group; the Log says this may include more than one Apply), checked without the modified time, and older lines that are part of a change of several steps (a path taken away and filled again, as in an inbox switch) are listed as not reversible. An older repack line finds its archive original through the strip log, else the one archive copy of that version; with several (re-uploads) it isn't undone. The undo group name carries the Apply id, so two Applies in the same second can both be staged.

#### D18-2 Duplicate morphs and startup load report

User report: the same morph is bundled in several packages instead of being a dependency, so VaM shows it several times (for example two "Thin Neck" morphs). It gets worse when the bundling package has preload morphs on in its meta.json, which loads its morphs at every startup. A report under Tools that groups morphs by display name across installed packages (package, path, byte-identical or not), marks packages with preload morphs on with their morph count, ranks packages by what they add at startup, and sends identical copies to de-bloat (D12).

Acceptance criteria:
- [x] Byte-identical, same-name-different-content and same-content-different-name cases are each detected (fixture tests)
- [x] A duplicate shows every package that has it and which is the original pack
- [x] Counts match a rescan

Built (D18-2): **Tools › Duplicate morphs**, with a Show choice: same name in several packages, same shape under other names, and preload at startup. Morphs are grouped by display name (the `.vmi`'s `displayName`, else the file name) per figure (female, male, …), since VaM lists morphs per figure. Byte-identical means every file of the morph matches by SHA-256; same shape means the `.vmb` (or `.dsf`) matches. Only installed packages the index says have morphs are opened (meta.json and the `.vmi` files), kept in memory by path + size + mtime; a file is hashed only when another copy shares its name or its shape file's size, into the de-bloat cache (`assethashes.json`). Off the UI thread with progress and Cancel; 2,500 synthetic packages with 12,750 morphs check in under a second here. Preload morphs is meta.json `customOptions` › `preloadMorphs` (`"true"`/`"false"`); absent counts as not set, shown as such and treated as off (D18-3 checks VaM's behaviour). The original pack, per content: the package other installed packages depend on most, then the one whose creator matches the creator folder in the morph's path, then a non-look, then the oldest file, then by name; the rule is on the screen and in docs/SPEC.md (Desktop app, 11). **Send identical copies to de-bloat** (per group, or for all) stages the D12 de-bloat for the packages holding a byte-identical copy of an original elsewhere; a package that is the original of any morph in the report (by name or same shape) is never sent, nor one other installed packages depend on (the summary counts those as "used by other packages"). Every de-bloat path (Looks, Library and this screen) goes through one rule (`DebloatHold`): a package a queued de-bloat points at is held back, and nothing sent at the same time or already queued is pointed at. Nothing new is stored: no index or `user.json` change.

#### D18-7 Duplicate morphs: versions of one package aren't duplicates

User report (2026-12-10): Duplicate morphs listed a duplicate every time several versions of one package were installed. Only the newest installed version of each package (Creator.Package) is compared now; older versions stay in the package list, since VaM still loads them, and the summary says how many were left out and why. Versions of one package never make a group, and neither does one version in two folders: Cleanup › Duplicates lists that (changed 2026-12-12).

Acceptance criteria:
- [x] Two versions of one package with the same morph give no duplicate group (test)
- [x] Two different packages with the same morph are still a duplicate, using the newest version of each (test)
- [x] Older versions are listed in the summary as not compared
- [x] Several morphs of one name inside one package are not reported (user feedback, 2026-12-12; test)
- [x] Female and male morphs are never compared with each other, in either list; the folder in the .var decides (test)
- [x] The same name with a different file size is a different morph, not a duplicate (test)
- [x] De-bloat never points a male morph at a female one or the other way round, on any screen (test)
- [x] A morph ignored in Health check by an earlier version stays ignored, and Stop ignoring brings back only the one chosen (test)
- [ ] User checks in the app

After the user's check (2026-12-12): "Same name in several packages" also listed groups that came from a single package; it now needs two packages. Groups are per figure, name and shape file size (the `.vmb`, or the `.dsf`; the small `.vmi` can differ without changing the shape). "Same shape under other names" compared female with male; it is per figure now. Two morphs of one name and size but with different bytes are still listed, as different contents. Health check uses the same groups. Its ignore key now always holds the size (`female/Thin Neck|800`); a key stored without one still hides every size of that name, and nothing in `user.json` is rewritten on load. Packages are counted by Creator.Package, so versions never make a group. The rows show the shape file size, and the same-shape list shows the figure. The de-bloat matcher (D12-2, used by Looks, Library, Health check and this screen) compared morphs by content only, so a male morph could be pointed at the identical female file; it now matches within one figure and prefers the copy at the same path.

As built (D18-7): `DuplicateMorphFinder.OlderVersions` picks, per package id, every installed file below the highest installed version (a package without a parsed id or version is always compared); a morph in one of them is left out of the same-name and same-shape groups and of hashing when the newest version has the same morph (same path, or same figure and name); a morph only the older version has is still compared, since VaM still loads it. `DuplicateMorphReport.OlderVersions` lists the older packages, and the screen's summary adds "N older package versions: morphs the newest version also has are not compared". Tests: `DuplicateMorphFinderTests` (versions only, newest of each package, a morph only the older version has), `DuplicateMorphsSectionTests` (summary).

#### D18-3 Turn off preload morphs — **verify in VaM**

Turn off preload morphs for selected packages. First verify in VaM whether VaM has its own per-package setting for this (Package Manager or user prefs). If it does, set that and leave the package untouched. If not, change the flag in meta.json with the repack primitive (D11-1), archive copy first, through Pending. After D18-2.

Acceptance criteria:
- [x] Decision recorded in `docs/SPEC.md`
- [x] After the change, VaM no longer shows the package's morphs at startup, and a look from that package still loads its morphs (user check)
- [x] Restorable from the archive original, and undoable (D18-1)

As built (D18-3; user decision, 2026-12-10): VaM has no per-package setting of its own (a test VaM's `AddonPackagesUserPrefs\*.prefs` hold only plugin choices), so the flag in the package's meta.json is changed, and changing the package is fine. **Tools › Duplicate morphs**, Show "Preload at startup": each row has **Turn off preload** (preload on) or **Turn on preload** (off or not set) next to its state, and the rows selected with Ctrl or Shift have **Turn off preload for N selected** and **Turn on preload for N selected**. A row whose package already has a change in the Pending queue is disabled until it is applied or removed; once that change leaves the queue the row says "Checking…" and stays disabled until the next check (the Refresh after Apply runs it again while the screen is open, or press Check again). Each package is one "Preload morphs" entry (`Core/Morphs/PreloadPlanner.cs`), several as one Pending group, with the usual staged notice and its Apply button: archive the original first when the archive doesn't hold it, then one repack (D11-1) whose spec carries `preloadMorphs` (`"false"` or `"true"`; left out of pending.json for other repacks) and sets meta.json's `customOptions` › `preloadMorphs`; every other field keeps its value and place, `customOptions` is added at the end when missing, other entries stay byte-identical and in order. The dry run says "Would turn preload morphs off in meta.json". Archive copies, packages in the inbox, Keep or To be deleted, unreadable ones and ones already in the wanted state are refused with a reason. After Apply the strip log records it (`preloadMorphs` on the strip record, left out otherwise, no schema change), so the package keeps the Stripped archive state for filters, sorting and Restore, but is labelled "Changed" in the Library column, "Archive: changed by Var Manager (preload morphs); the archive keeps the original" in the detail pane and "Changed" in the strip panel (`ArchiveStatus.ChangedOnly`); the Library filter option is now "Stripped or changed". Restore original and Disable use the archive original (Disable deletes the changed file against it, as for a stripped package, D11-3: this extends that exception and awaits the user's approval), Undo this Apply puts the original back, and a second change repacks the current file after checking that it is still Var Manager's logged change (`DerivedFromArchived`), so the changed file is never archived. A preload-only record never hides or blocks the redo offer of a real strip (`StripLog.RedoFor`). Turning it back on a package with only Var Manager's preload change, whose original already has that value and whose file still has the logged SHA-256, stages Restore original instead. A meta.json that can't be changed (not an object, `customOptions` not an object, a key twice) is refused with a reason; a staging error shows as an error notice. The health check's preload group still has no fix button (D18-5); that can call the same staging later.

#### D18-4 Back up your own data

Back up the data that can't be downloaded again: `user.json`, settings, package projects (D17) and Texture Studio job files. Not the index, thumbnails or packages. Target: a folder the user picks; for Google Drive, the folder Google Drive for desktop syncs (no Google login or extra package in the app).

Acceptance criteria:
- [x] Backup on demand and automatically (daily, and before each Apply), keeping the last N copies (setting)
- [x] Restore from a chosen backup, listing what it contains and its date; the current data is backed up first
- [x] A backup from an older app version restores (compatibility tests)
- [x] A clear error when the target folder is missing

Built: each backup is one zip with a manifest; package projects join the backup when D17 adds them. A backup before Apply that fails or is slow (over 5 seconds) never blocks Apply: Pending shows a warning (decision, D18-4).

#### D18-5 Library health check

One on-demand run that gathers what the app already finds into a single to-do list: missing dependencies, unreadable packages, duplicates, old versions, security flags (U1-4), bloat (D14-8), duplicate morphs and preload (D18-2), and packages with notes. Each line has a fix button where one exists, which stages the fix in Pending.

Acceptance criteria:
- [x] Grouped by problem type, with counts and total size where relevant
- [x] Each fix uses the existing feature, not a copy of its logic
- [x] A summary at the top, and the date of the last run
- [x] Problems can be marked "ignore" and stay hidden on later runs (stored in `user.json`)

Built (D18-5): **Tools › Health check**. **Run health check** gathers, off the UI thread with Cancel: missing dependencies (dependency graph), unreadable packages (installed, archive and Keep), duplicates and old versions (the Cleanup analyzer), security warnings on installed packages (the scan results in the index), looks that can be de-bloated (the D14-8 background check; looks whose badge you switched off are left out; "Not checked yet" until that check has finished after start), duplicate morphs and preload morphs (the D18-2 report, run as part of the check; if it fails or is cancelled those two groups say "Not checked") and packages with notes (one line per package, the note's first line). The gathering is `Core/Health/HealthCheck.cs`; each problem names the feature whose staging fixes it, and `Core/Health/HealthFixer.cs` calls that feature's own function (the app passes the same ones its screens use), after looking the packages up in the current index again (a line whose packages are gone, moved or changed is skipped with "changed since the check"): Restore from archive (a missing dependency the archive has), Bulk strip (one only nested elsewhere has no fix), Delete to the To be deleted folder (an installed unreadable package), Remove duplicate extras (not while the copy to keep is yours to pick), Disable under "Archive · old versions", Strip flagged code, and De-bloat through DebloatHold (looks, and the packages D18-2 would send for a morph). Preload morphs and notes have no fix (D18-3 adds one for preload). A group with more than one fix offers **Fix all**; a line shows "Staged" only when the files its fix works on are in the Pending queue afterwards (a fix the feature refused, for example with no archive folder set, stays a Fix), and staged lines aren't counted as "can be fixed here". An error while staging shows as a notice. Groups show their count, and total size for unreadable packages, duplicates (space the extras take) and old versions. The summary counts problems, groups, what can be fixed here and what is ignored; the date of the last run is shown under it. **Ignore** (per line or **Ignore all** per group) hides a line on later runs; **Show ignored** lists them with **Stop ignoring**. Stored in `user.json` as `healthCheck` (`lastRun`, `ignored`: keys `type|subject`, such as `old-version|Creator.Package.1`, `unreadable|Archive/Creator.Package.1` or `note|Creator.Package`), left out until first used, so no schema change, and read leniently: a bad value in it is dropped without making `user.json` unreadable; a version-specific key means a new version of a package is listed again. After a Refresh, an Apply or a change to notes, look choices or the de-bloat badge choice (also one that happens while the check runs) the screen says the list may be out of date and Fix waits for a new run; it doesn't run again on its own.

#### D18-6 Dependents list and count

Extend used-by (D3-3): a sortable "Used by" count column in list mode and a tile badge; the list split into looks, scenes, other packages and your own content (D9-1); a switch to include archived and kept packages; "Select all" stages them for an action.

Acceptance criteria:
- [x] A clothing package used by 14 looks and scenes shows 14, with each one listed
- [x] Counts follow `.latest`, `minN` and exact references the same way as the dependency graph
- [x] Counts update after a refresh

### U2: UI refresh from the Figma concept

Improve the existing WPF screens using the Figma Make concept as a visual reference (link in Jira, VM-236). Not a port: the concept is a React app in WebView2 and none of its code is used. Take layout, hierarchy and colour ideas only, built with WPF and no third-party UI libraries.

User decisions (2026-12-09):
- **Dark only.** This replaces the "follow Windows light/dark" rule in CLAUDE.md; U2-1 updates that rule when it's built. The user may restyle later, so every colour, size, radius and font lives in one theme file.
- **The name stays "Var Manager".** The concept's name is not used.
- **Summary cards** on the Library screen, clickable as filters.

Not taken from the concept:
- paging: the list stays virtualized for 10,000 packages;
- collections as labels only: Archive and Keep keep moving real files;
- downloaded web fonts: use Segoe UI Variable and Cascadia Mono, which ship with Windows.

Order: U2-1 first, then one screen at a time. The concept's sidebar is built in U1-1 and U1-2.

#### U2-1 Dark theme in one theme file

Switch the app to dark only, with the concept's palette:
- charcoal backgrounds: #111315 for the window, #15171A for the sidebar, #181A1D for panels, #2B2E32 for lines;
- light text: #F1F0EF, muted #AEB0B5;
- one orange accent, #FA9257;
- status colours: green for healthy, amber for needs review.

All colours, spacing, corner radius and text sizes go in one resource dictionary that every screen uses; no screen writes a colour directly. Fonts: Segoe UI Variable for text, Cascadia Mono for sizes, versions and counts.

Acceptance criteria:
- [x] The app is dark whatever the Windows setting
- [x] Every screen and dialog uses the theme file; a search for hex colours outside it finds none
- [x] Changing the accent in the theme file changes it everywhere (manual check, noted in the PR)
- [x] Text meets readable contrast on the dark backgrounds
- [x] CLAUDE.md's tech stack line says dark only, with the theme file's path
- [x] Screenshots of each screen before and after in the PR (as local offscreen renders on synthetic data, listed in the PR and kept out of git: no screenshots in the repo)

As built (U2-1): the theme is `src/VarManager.App/Themes/Theme.xaml`, merged by `Themes/Shell.xaml`, which App.xaml merges; App.xaml forces `ThemeMode="Dark"`. It holds the palette (the colours above, plus #1F2226 for menus and tooltips, #6B6F76 for control borders that must be seen, subtle #8C8F95 and disabled #6B6E74 text, healthy green #5DC27E, needs-review amber #F2C14E, problem red #FF8A80, neutral #9EA3AB, and #111315 for text on the accent), the app's own brush keys, the fonts (Segoe UI Variable Text, Cascadia Mono, the icon font), ten text sizes, the corner radii and a spacing scale. It also sets about 250 of Fluent's dark brush keys, each built from a palette colour, so built-in controls and the screens' existing Fluent key names follow the palette; every accent brush uses `AccentColor`. Contrast on panels: text 15.3:1, muted 8.0:1, subtle 5.4:1, accent 7.7:1, status colours above 7:1, text on the accent 8.3:1; disabled text is 3.4:1. Lines (#2B2E32) are decoration; control borders use Fluent's strokes or #6B6F76 (3.4:1). Every literal font size and corner radius in the screens now uses a theme key; sizes, versions and counts use Cascadia Mono. The size columns widened to 100 px (Security's Flags to 80) so sizes in the mono font fit. The focus line of text boxes, editable combo boxes and date pickers, focused fields and text selection are set too, so nothing shows the Windows accent. Margins inside each screen stay where they are (this item changes looks, not layout); they move onto the spacing scale as U2-2 to U2-5 restyle the screens. The Texture Studio preview's backdrop comes from the theme; the overlays drawn on a texture keep their own colours. `ThemeTests` fails on a hex or named colour in any XAML file but the theme, on a colour made in App code outside the listed Texture Studio overlays (each with a reason and a count), on a colour key the screens use that the theme doesn't define, and on a window that doesn't take its background, text colour and font from the theme. Native message boxes and folder pickers are drawn by Windows and follow its setting.

#### U2-2 Page headers and summary cards

Each main screen gets a header: a small label, the screen title, a one-line description, and its main buttons at top right. For the Library these are Refresh and Open Inbox.

The Library screen gets four summary cards under the header, each with an icon and a short caption: Total packages, Library size, Healthy, Needs review. Clicking a card filters the list. Needs review shows packages with missing dependencies, unreadable files or other flagged problems; it uses the D18-5 health check once that exists. After U2-1.

Acceptance criteria:
- [x] Card numbers match the index and update after Refresh
- [x] Clicking Needs review filters the list; clicking Total packages clears the filter
- [x] Cards collapse to two per row on a narrow window
- [x] The header doesn't push the list off a 1080p screen

As built (U2-2): one header control, `Shell/PageHeader.cs` (style `PageHeader` in `Themes/Shell.xaml`), drawn by the shell for whichever screen is open, so every main screen has it: the sidebar area as a small accent label (Var Manager for Pending, Log and Settings), the title, the section's one-line `Description` (trimmed when narrow, with a tooltip), and the screen's main buttons plus the detail pane toggle on the right. A narrow window puts the buttons under the text (`PageHeaderPanel`), so the title never trims. Header buttons are DataTemplates keyed `HeaderActions.<section key>` in `Shell/HeaderActions.xaml` (merged by `MainWindow.xaml`; `HeaderActionsTests` loads it and checks every key and the commands each binds): Library has Refresh (the status bar's, F5 still works) and Open Inbox; Looks Refresh; Health check Run (moved from its toolbar); Pending Clear queue, Dry-run and Apply (moved); Log Undo last Apply and Reload (moved). The other screens keep their buttons where they were: their main buttons sit with search or per-group controls. Cards: Library only, four in a `UniformGrid`, two per row below 720 px. They count what the location filter lists, before search and the other filters, one per package (one per file with "Show every version"); Healthy is that count minus Needs review. Needs review uses the health check's own gathering (`HealthCheck.PackagesNeedingReview`, a type-limited `HealthCheck.Gather`) with only the cheap per-package types, `HealthProblemTypes.PerPackage`: missing dependencies, unreadable, duplicates and security warnings, with the Library's dependency graph passed in and ignored problems left out (it recounts when the ignore list changes). It counts the listed rows, so a broken archive copy of an installed, readable package shows on the Health check screen but not on the card. Each flagged row keeps its problem types: tiles and list rows say "Needs review: …" in their tooltip, and a tile installed twice gets a Duplicate badge (the other reasons already had badges). The detail pane toggle draws a light fill when on (`SubtleToggleButton`), so the main button is the only orange one. Not counted: old versions and de-bloat (suggestions, and old versions need the Cleanup analysis), notes (your own to-dos), duplicate and preload morphs (they need the morph check, which reads every package). Duplicates no longer build the whole Cleanup analyzer (`CleanupAnalyzer.DuplicatesIn`). The check costs about 15 ms on 10,000 synthetic packages, on the UI thread inside the Library's load after a Refresh. A card filter is a filter like the others: a chip, counted in Filters, cleared by Clear filters; clicking an active card again turns it off. Header plus cards measure about 140 px at 100% scaling. Texts, sizes and the card colours come from new theme keys (`TextSizePageTitle`, `PageHeader*`, `SummaryCard*`, the `*SoftBrush` tints and `NeutralBrush`). Offscreen review renders: `tests/VarManager.App.Tests/Shell/PageHeaderReview.cs`, run with `VM_REVIEW=1`, writes them to `out/review/U2-2/`.

#### U2-3 List rows, tiles and type badges

Restyle list mode and grid tiles after the concept:
- **List rows:**
  - the thumbnail, then the package name with "creator · v3" underneath;
  - the type as a colour-coded badge (look, texture, scene, clothing, morph, preset, other);
  - the size in Cascadia Mono, and the location in its colour;
  - the selected row has an orange bar on the left.
- **Grid tiles:** the same type badge and location under the image, and an orange border on the selected tile.
- The type colours live in the theme file.

Keep everything that exists: virtualization, checkboxes and selection rules, sorting, column widths, and the status badges (archived, kept, bloat, note, preset). After U2-1.

Acceptance criteria:
- [x] Still scrolls smoothly with 10,000 packages in both modes
- [x] Existing badges and checkboxes still work and still fit
- [x] Selection still carries over between grid and list

As built (U2-3): the type badge doesn't classify anything itself: `Sections/TypeBadge.cs` shows the D16-1 type (PackageTypes.json, with the Looks verdict and the user's Set type choice, the same type Sort into folders uses) in one of seven colours. Mapping: Looks → look, Scenes → scene, Hair and Clothing → clothing, Morphs → morph, Textures → texture, Plugins → other, and Other → preset when the package ships an appearance preset, else other. The badge's text is the type's own word ("Hair", "Plugin", "Morph"), so a hair package says Hair in the clothing colour; a test fails when PackageTypes.json gets a type the mapping doesn't know. The colours are new theme keys: `Type<Kind>Color`, `Type<Kind>Brush` for the text and `Type<Kind>SoftBrush` (12%, `TypeSoftOpacity`) behind it; other has the muted text colour on a neutral tint. Badge text reads at 4.8:1 or more on its tint over a panel, a tile or a selected row. Locations are coloured text from `Location<Kind>Brush`: installed green (healthy), archived neutral, kept light blue (`KeepColor`), inbox amber; a row in several places takes the one that counts most (installed, else kept, else its own). List rows (Library, Looks, Inbox): the first column is a 32 px thumbnail (or the initials), the package name and "creator · v3" under it (`ListNameCellTemplate` in `Themes/Shell.xaml`), then a Type column with the badge; sizes and versions stay in Cascadia Mono, the Location column is in its colour, rows are 46 px (`ListRowHeight`), and the selected row has a 3 px accent bar on its left (`PackageRowTemplate`, built on the theme's row style by `Sections/PackageRowStyle.cs` for both lists; it follows the item's IsSelected). The Creator column is gone: the name column's header sorts by package, and its "Creator" part (accent while active; Tab reaches it, with an accent outline, and Enter or Space sorts) sorts by creator, so both sorts stay; an unrecognised file's empty second line collapses so its name centres; Type sorts by the badge's word. Saved widths still win for every column that stays; the name column holds the thumbnail and creator too, so its width is remembered under a new key, "name" (the old "creator" and "package" widths stay in the settings, unused); the name column starts at 300 px, minimum 200, and Location's minimum rose to 110 so "AddonPackages" fits. The Inbox list's File column became the same name cell (an unrecognised file shows its file name, with the reason under it; the row's tooltip has the file name), with a Type column; its selected rows have the Library's light fill and bar instead of the DataGrid's strong accent fill (`ListSelectedCellBrush`), so badges keep their contrast; its badges are worked out again when user.json changes (Set type, look marks); it has no Location column, as every file there is in the inbox. Tiles (Library, Looks, Inbox, Assets): the name, "creator · v3", then the type badge and the location in its colour (on Library and Looks tiles only for installed packages: the picture's Archived, Kept or Inbox badge already says where the others are), above the existing favorite, rating, versions and note line; the status badges stay on the picture and the selected tile keeps its accent border. Assets tiles show Hair or Clothing as the badge and "Bundled" on the picture for items bundled in looks (it said "Hair (bundled)" there). List thumbnails load like tile thumbnails, only for realized rows, and stop loading when a row is recycled (CleanUpVirtualizedItem), as tiles do. The templates use plain DataTriggers on strings (seven for the badge, four for the location) and no converters or effects; reading the badge, both lines and the location for 10,000 rows takes a few ms (`TypeBadgeTests`, asserted with `VM_PERF=1`). Scrolling 10,000 synthetic packages a full page at a time (Debug build, offscreen) takes about 18 ms per page to realize and lay out the new list rows (17 ms before U2-3, with shorter rows and no thumbnails) and 17 ms for a page of tiles (18 ms before); the review harness logs it to `out/review/U2-3/scroll.txt`. Offscreen review renders: `tests/VarManager.App.Tests/Shell/RowsTilesReview.cs`, run with `VM_REVIEW=1`, writes them to `out/review/U2-3/`.

#### U2-4 Detail pane with tabs

The detail pane gets a header and tabs, so it stops growing into one long scroll:
- At the top: a large preview with an enlarge button, then the title, "by creator" and the type badge.
- A health line: green "All dependencies resolved", or amber with the problem.
- Tabs:
  - **Overview:** package id, version, size, licence, location, tags, rating, note, presets.
  - **Dependencies,** with a count: what the package depends on, and what uses it.
  - **Contents:** the contents summary and the bundled content.
- The action buttons stay visible under the header.

Multi-selection keeps its current summary view. After U2-1.

Acceptance criteria:
- [x] Everything the pane shows today is reachable in one of the tabs
- [x] The last chosen tab is remembered
- [x] Clicking a dependency or used-by entry still navigates to it
- [x] Works in Library, Looks, Assets and Inbox

As built (U2-4): one header for every single-item pane, `DetailHeaderTemplate` in `Themes/Shell.xaml`: the preview (200 px, `DetailPreviewHeight`; 120 px, `DetailPreviewHeightShort`, when the pane is under 700 px, so the tabs show sooner: `PreviewHeightConverter`) with an enlarge button, the title, "by creator" and the U2-3 type badge (bound to the row or tile, so Set type updates it), a Cascadia Mono line (version and size) and the health line. The health line finds nothing itself (`Sections/DetailHealth.cs`): it words the pane's own dependency links and the row's health check reasons from U2-2 (installed twice, flagged plugin code; unreadable from the record), the way the health check sees them. Only an installed package's missing dependencies are amber ("2 dependencies missing"; a dependency only in the archive, inbox or Keep folder counts, as VaM sees it), and one marked Ignore on the Health check screen doesn't count (the line says how many are ignored; the Dependencies tab still lists them). An archived, kept or inbox package gets a neutral grey line instead ("2 dependencies not installed"), and in the Inbox a dependency that is in the inbox too is said to come with the import. Tabs are a plain `TabControl` with the theme's `DetailTabControl` / `DetailTabItem` styles (words on a line, the chosen one with an accent underline); the pane scrolls as a whole, so a short window still reaches everything. The chosen tab lives in `DetailPaneState` (`Sections/DetailPaneState.cs`), one per window, made by the shell from the UI state and handed to every section; it is saved as the new `UiState.DetailTab` ("overview", "dependencies", "contents"; null, the default and what older settings load as, opens Overview; an unknown value opens Overview too). The enlarged preview is an overlay over the whole window in `MainWindow.xaml` (no viewer existed to reuse), showing the thumbnail at once and then the same cached image decoded at up to 1,600 px, off the UI thread (`ThumbnailLoader.LoadLargeAsync`, never scaled up; the thumbnail stays if that fails). A click, its close button or Esc closes it. Esc is handled in `MainWindow.OnKeyDown` only while the preview is open (no window key binding that would swallow it otherwise); the Close button takes the focus when it opens, Enlarge gets it back when it closes, and Tab cycles inside the overlay. The scrim is the window colour at 97%: measured in the render, the UI behind it is 17 to 24 of 255, as that opacity gives. Library and Looks (`PackageDetailView.xaml`): Overview has the fields (package id, version, size, license, location, security verdict once scanned, modified), archive status, look verdict, type with Sort into folders and Set type, path, rating and favorite, note, tags, collections, presets, other versions and description; Dependencies (count of direct dependencies) has the dependency list, missing further down, the strip record (Restore original, redo), Strip dependencies and used-by with Select all and the archived-and-kept switch; Contents has the contents summary and the bundled content with De-bloat and the badge switch. The action buttons sit between header and tabs. Assets: Archive package under the header; Overview (kind, location, package link, tags), Used by (n) (packages and your own files), Contents (the item's file, what else its package holds). Inbox: the file's action under the header; Overview (class, note, fields, the same-name comparison with hashes), Dependencies (the file's dependencies checked against the index the inbox was last checked with, the graph built with each check, off the UI thread; clicking one opens it in the Library), Contents (contents and description). Multi-selection (Library, Looks, Inbox) keeps its summary view unchanged. Not in the pane before, so not added: duplicate morph details (Duplicate morphs screen) and Texture Studio entry points (Texture Studio's own pickers); the security verdict was only on tiles and the list, and is now also an Overview field. New theme keys: `DetailPreviewHeight`, `DetailPreviewHeightShort`, `DetailShortPaneHeight`, the `Detail*Margin`/`Padding` keys, `DetailFieldLabelWidth`, `EnlargedPreviewMargin`, `OverlayScrimBrush`, `PreviewButtonBrush`. Tests: `DetailPaneTabsTests` (tab memory and restore, the count, the health line for installed, archived and inbox packages with the ignore list, the enlarged preview with its larger image and Esc, the short-pane preview, navigation from dependency, used-by, Inbox and Assets entries, multi-selection, an inventory per screen and a check that every binding path the old panes used is still bound, exactly, in the XAML); Core `SettingsStoreTests` and `CompatibilityTests` cover the new field. Offscreen review renders: `tests/VarManager.App.Tests/Shell/DetailPaneReview.cs`, run with `VM_REVIEW=1`, writes them to `out/review/U2-4/`.

#### U2-5 Status filter, Ctrl+K and drag-and-drop

Small additions from the concept:
- A Healthy / Needs review dropdown next to the search box.
- Ctrl+K focuses search, and Ctrl+F still works. The search box shows the shortcut.
- Dropping .var files onto the window copies them into the Inbox folder and opens the Inbox. The files go through the normal Inbox flow; nothing is installed directly.
- Notices appear as a small toast at the bottom right. The staged notice keeps its Apply button (R1-17).

After U2-1.

Acceptance criteria:
- [x] The status filter combines with search and the other filters
- [x] Dropping non-.var files is ignored with a short message
- [x] Dropping when no Inbox folder is set asks for one in Settings

As built (U2-5): **Status dropdown:** All statuses / Healthy / Needs review (`LibrarySectionViewModel.StatusFilters`, `StatusFilterChoice`) next to the Library's search. It is the U2-2 card filter (`StatusFilter`) by another way in, not a second filter: choosing here marks the card, a card click changes the choice, and both share the chip, the Filters count and Clear filters. Library only, like the cards. The toolbar's left part (search, status, Filters, Folders) is now a `WrapPanel`, so on a narrow window it takes a second line instead of pushing the tile size and grid/list toggle off (at 1280 px with the detail pane open it wraps; at 1440 it fits on one line only without the detail pane, and with it open Folders goes to the second line once a filter count widens Filters). **Ctrl+K:** the main window handles Ctrl+K and Ctrl+F (`Shell/SearchShortcut.cs`) for every screen: it focuses the first visible search box marked `shell:SearchShortcut.IsSearchBox="True"` in the open screen and selects its text; the Library's own Ctrl+F handler is gone. Marked: Library and Looks, Assets, Missing dependencies, Security, Duplicate morphs, and the Package Builder's file search; each shows a small "Ctrl+K" keycap at its right end (style `SearchShortcutHint`; the boxes are 300 px, `SearchBoxWidth`, with room kept by `SearchBoxPadding`) and says "Search (Ctrl+K)" in its tooltip. Texture Studio's picker filters aren't a screen search and aren't marked. While the enlarged preview is open the shortcut is ignored. **Drag-and-drop:** the window takes file drops (`MainWindow` PreviewDragOver/PreviewDrop → `ShellViewModel.DropFiles` → `Shell/FileDropHandler.cs` → Core `Inbox/InboxDrop.cs`). The drop **stages** one verified copy per .var file into the inbox folder in Pending instead of copying at once, because of hard rule 4 (every file action goes through the queue; nothing touches the disk before Apply). It uses the existing Copy step, so Apply verifies the copy's SHA-256, never overwrites, writes the action log line with the hash, and leaves the dropped file where it is; no new step kind was needed. Each drop is its own group on the Pending screen, named with its time ("Copy into inbox · 2 dropped files · 14:32:05"), so two drops don't merge. A drop while an Apply runs is refused with "An Apply is running. Wait until it finishes, then drop the files again." (Apply works the queue on a worker thread). The Inbox then opens with the staged notice ("Staged 2 dropped files to copy into the inbox. Press Apply and they show in the Inbox list; the originals stay where they are.") and its Apply button; after Apply the rescan lists them in the Inbox, where they go through the normal Inbox flow. Rules: only names ending in .var are taken; other files are named as ignored (a drop of only those stages nothing and says so, on the open screen); a dropped **folder gives the .var files directly inside it, not its subfolders** (decided so a Downloads folder can be dropped whole), and a folder without any is named as ignored; a name the inbox already has is skipped with a message, never overwritten (the inbox's own re-upload and duplicate handling only works on files already in it, so a clash isn't copied in under another name); a file already in the inbox folder or already staged for it is skipped too; of two dropped files with one name the first is taken. No Inbox folder set: the open screen's notice says so with an **Open Settings** button, which opens Settings with the Inbox folder box focused and scrolled into view (`SettingsSectionViewModel.FocusFolder`); an Inbox folder Settings reports a problem with gets the same, as an error. Hard rule 5 needs nothing: Settings refuses an inbox inside AddonPackages, so the queue's VaM check (which only blocks steps touching AddonPackages) doesn't apply, except for a file dropped from inside AddonPackages itself: its copy reads from AddonPackages, so that Apply is blocked while VaM runs, as for any other step there. Files dragged straight out of an archive tool (7-Zip, WinRAR) are temp files the tool deletes after the drag, so they are staged but skipped at Apply as changed since staging; extract them first. The inbox folder is recognised also when it is a drive root (D:\). **Toasts:** the notice moved out of each screen into one toast at the bottom right of the content and detail pane, in the window's first row, so it never covers the status bar. The notice state moved into `SectionViewModel` (`Notice`, `NoticeAction`, `NoticeIsError`, `ShowNotice`, `DismissNoticeCommand`, `OpenPendingCommand`), replacing the ten copies in the sections; the screens set it as before, and their bars are gone from the XAML. `Shell/ToastViewModel.cs` shows the open screen's notice: a plain one hides itself after 6 s (hovering holds it); one with a button (Apply and Open Pending while anything is staged, R1-17, or its own action) or an error stays until closed. An error is a notice its screen marks as one (`ShowNotice(…, isError: true)`: a failed save, staging or undo plan, a failed or blocked Apply from the toast, a failed drop); the toast doesn't guess from the wording, so a package called "ErrorFix" or "1 can't be undone" doesn't make a notice stick. An error gets a red edge instead of the accent edge. When a plain notice's time runs out under the mouse, it hides 1.5 s after the mouse leaves. Security and Log now get Apply too (their notices are staged notices); the Log's undo line became its notice. Not moved: the Library's redo-strip suggestion (D11-3) and the Pending screen's undo line, which are prompts with their own actions. New theme keys: `Toast*`, `ShortcutHint*`, `SearchBoxWidth`, `SearchBoxPadding`, `StatusFilterWidth`, `ToolbarItemMargin`. Tests: App `LibraryStatusFilterTests`, `SearchShortcutTests` (the keys, an inventory of every search box and its hint, focusing in an unshown HwndSource), `FileDropTests`, `ToastTests`; Core `InboxDropTests` (staging only, Apply copies and logs the hash with the source untouched, not blocked while VaM runs, non-.var, mixed, clash, already staged, folders). Offscreen review renders: `tests/VarManager.App.Tests/Shell/ToastReview.cs`, run with `VM_REVIEW=1`, writes them to `out/review/U2-5/`.

#### U2-6 Inbox: Open folder button, Shift+drop moves files

User request (2026-12-10): an **Open folder** button on the Inbox screen, and drag-and-drop into the inbox where a plain drop copies and holding Shift while dropping moves the files.

- Open folder opens the Inbox folder in Explorer (opening a window, not a file action).
- A drop still stages a verified copy per .var file (U2-5). A Shift+drop stages a **move** instead (the queue's Move step: verified, logged, never overwrites).
- Files dropped from inside AddonPackages or the archive are always copied, even with Shift: a package leaves AddonPackages only for the archive, To be deleted or Keep (hard rule 2), and the archive is append-only (hard rule 1). The notice names them.
- The Inbox screen shows how to drop: "Drop .var files here to copy them into the inbox. Hold Shift to move them instead."

After U2-5.

Acceptance criteria:
- [x] Open folder opens the Inbox folder; it is disabled with a tooltip when no Inbox folder is set
- [x] A drop stages copies; a Shift+drop stages moves, and Apply leaves no file at the source (test)
- [x] Shift+drop from AddonPackages or the archive stages copies and says why (test)
- [x] User checks in the app

As built (U2-6): `InboxDrop.Plan` takes `move` and `copyOnlyFolders` (AddonPackages and the archive, from Settings); `InboxDropCopy.Move` marks each file, `InboxDropPlan.CopiedNotMoved` names the files copied instead, and `InboxDrop.Stage` stages `PendingStep.Move` under the action "Move into inbox" (a drop with both gets the group "Move or copy into inbox"). `MainWindow` reads Shift from `DragEventArgs.KeyStates`, shows the Move cursor while Shift is held, and reports Copy as the drop's result so Explorer never removes the source itself: the move is done by Apply. Open folder: `InboxSectionViewModel.OpenFolderCommand` with `InboxFolder` and `OpenFolder` set by the app; its tooltip says why it is off. Tests: Core `InboxDropTests` (move staged and applied, copy-only folders, plain drop unchanged), App `FileDropTests` (Shift+drop through the shell, Open folder).

### U3: Texture Studio layout

User-approved design (2026-12-12): the settings on the left, the picture always in view on the right, and the main button pinned at the bottom, for every Texture Studio tab. The colours and fonts are the U2 theme's; only the arrangement and the words change. Three steps: the parts first, in new files, because other items were changing the tabs at the same time; then the four picture tabs; then the Skin Builder.

Acceptance criteria for the whole item (met by U3-2 and U3-3):
- [x] Settings on the left, the picture always visible on the right, and Run, progress and Cancel pinned at the bottom
- [x] The look a tab works on is one line at the top, with Change… and, when a folder is used instead, Back to library look
- [x] Sources, Job and Save job.json are in one closed "Technical details" section
- [x] Results show as pictures per skin, with Send to Skin Builder as the next step; reports and check files are under "Other files"
- [x] Solid orange is used for the main button only
- [x] Search boxes have an icon and a text saying what they search, choice rows have a label, and Cleanup has one colour key
- [x] The DAZ files card shows only when something is missing
- [x] Everything fits at 1100 px and at 150% scaling
- [ ] User checks in the app

#### U3-1 The parts and the page frame

The reusable parts, each with a view model and a template, in `src/VarManager.App/TextureStudio/Layout/`. No tab uses them yet, so the app looks and works as before.

Acceptance criteria:
- [x] Page frame, source bar with picker, part strip, picture area, bottom bar, choice control, results and closed sections, each reusable with a view model
- [x] The size rule is stated and tested at 1600 px, 1280 px, 1100 px, 150% scaling and the smallest window, with and without the details pane: nothing is cut off and the bottom bar stays pinned
- [x] The picker works with the keyboard and makes only the rows in sight, with hundreds of looks
- [x] A part that can't be used, a job that can't run and an empty page say why in plain words
- [x] The neutral checkboxes, sliders and choices apply inside the frame only (test); every colour, font and size comes from `Theme.xaml`
- [x] Review pictures of Body swap and Cleanup, rendered offscreen, were compared with the approved design

As built (U3-1): a screen merges `StudioParts.xaml` and puts view models in the slots of `StudioFrame`; each draws itself. **Size rule** (`StudioFrameLayout`, in the room a tab gets: the window less the sidebar, the margins and the details pane): the settings are 344 px while the picture keeps 520, then narrow to 264; under 960 the part chips and choices get smaller and the zoom moves onto the picture; under 620 it is one column, picture first, and the page scrolls; a low window gets flatter source cards and chips. The bottom bar is pinned in every case. **Parts:** `StudioSourceBarViewModel` over the existing `TextureSetPickerViewModel` (the picker searches its own list, because the old filter drops the pick when the text hides it), `StudioPartStripViewModel`, `StudioPictureViewModel` with `StudioPreviewPicture` over the existing preview, `StudioActionBarViewModel`, `StudioResultsViewModel`, and the controls `StudioField`, `StudioFold` and `StudioChoiceList`. How a tab uses the parts is described at the top of `StudioFrame.cs`. In a very low window (under 480 px for the tab) the bottom bar keeps one line of text, and its buttons wrap to their own row when there is no room beside the text. A card made with `ForStudio` follows the shared look picker and the loose files, so cards on different tabs stay in step; `ForFolder` is the one for Convert. `StudioLayoutReview` writes the review pictures (`VM_REVIEW=1`).

#### U3-2 Body swap, Cleanup, Brows and Convert on the new layout

Move the four picture tabs onto the U3-1 parts, without changing what they do.

After U3-1, and after the open items that change these tabs.

Acceptance criteria:
- [x] The four tabs use the frame, the source bar, the part strip, the picture area and the bottom bar; their old toolbars, source lists and run rows are gone
- [x] The criteria of U3 that concern these tabs are met
- [x] Every setting of the old tabs is still there and writes the same job
- [ ] User checks in the app

#### U3-3 Skin Builder on the new layout

After U3-2.

Acceptance criteria:
- [x] The Skin Builder uses the same frame, cards, choices and bottom bar
- [x] Parts sent from the other tabs arrive as before
- [ ] User checks in the app

As built (U3-3): settings left (**Character**, the slots four maps wide with **More maps** for Detail and Decal), the sent maps (the tray) as a fold under them that opens by itself when maps arrive, with the column scrolling while a map is dragged near its edge; closed folds **Skin sliders** and **Genitals blend**. Right: the part strip with how many maps each part has, and the skin preview (`SkinBuilderPage`, `SkinPreviewFeed`: slot, character and slider changes wait 90 ms; a slider only shades again). No main button yet (T13-7). Not done: map views and a light control in the preview toolbar (the T13-5 preview has none). Also, from U3-2: Cleanup's spots are named "Spot 1", "Bump 1", "Hair area 1" (the id is the tooltip), Cleanup's summary shows only in the bar, Brows' button says "Find the brows" / "Remove the brows" / "Remove and regrow", a failed run shows its first sentence (the full text in the bar's tooltip), the help button has a "?", and Convert shows Before / after and Light it only once there is a converted tile.
