# Var Manager backlog (Jira project VM)

Desktop app first. Work the buckets in order; items inside a bucket are in build order too. Each item is meant to be about a day of work or less: split it if it grows. Items marked **verify in VaM** need the user to test in VaM; stop and ask.

## Milestones

| Milestone | Buckets | Outcome |
| --- | --- | --- |
| **M1** Usable library tool | D0, D1, D2, D3, D4, D5 | Index, browse, archive and inbox. After M1 the app already replaces manual file shuffling. |
| **M2** Curation and cleanup | D6, D7, D8, D9, D10 | Looks, thumbnails, tags, enable/disable, unused/old/duplicate cleanup, report. |
| **M3** Package editing | D11, D12 | Strip dependencies and de-bloat. Highest risk: these modify .var files. |
| **M4** Plugin bridge | D13 | Desktop side of the shared folder, so the plugin phase can start. |
| **M5** VaM plugin | P | Character workspace in VaM. Not detailed yet; break down when M4 is done. |

## M1: Usable library tool

### D0: Foundation

Repo, settings and the safety primitives every later bucket uses.

#### D0-1 Solution skeleton and CI

Create the solution layout from CLAUDE.md (App, Core, Core/Shared, Tests, Fixtures). Add .editorconfig, nullable enabled except Shared, a GitHub Actions workflow on windows-latest, and self-contained single-file publish.

Acceptance criteria:
- [ ] `dotnet build` and `dotnet test` pass locally and in CI
- [ ] CI publishes one self-contained VarManager.exe as a build artifact
- [ ] The app and Core projects reference no NuGet packages; only the test project references xUnit
- [ ] Empty WPF window starts
- [ ] Core/Shared builds with nullable disabled

#### D0-2 Settings

Settings for VaM root folder, archive root and inbox folder, stored in `VarManagerData\settings.json` next to the exe. AddonPackages, Saves and Custom are derived from the VaM root. Includes the shared data-file helper: schemaVersion, atomic save with .bak, fallback on corrupt files.

Acceptance criteria:
- [ ] Settings screen with folder pickers
- [ ] Data-file helper: corrupt file falls back to .bak; unit tests for save, load and migration
- [ ] Invalid or missing folders show a clear error and block scanning
- [ ] Settings survive restart

#### D0-3 File operations service with safety rules

One IFileOps service that every file change goes through: copy with hash verify, move, delete to Recycle Bin, atomic replace, dry-run mode, VaM.exe running check.

Acceptance criteria:
- [ ] Dry-run performs no file changes and returns the planned operations
- [ ] Atomic replace leaves the original intact if the write fails
- [ ] Running VaM.exe is detected and blocks AddonPackages operations unless overridden
- [ ] Unit tests against temp folders

#### D0-4 Action log

Append-only action log in `actions.jsonl`, one JSON object per line: action, source, destination, SHA-256, timestamp, result. A simple log view in the app.

Acceptance criteria:
- [ ] Every IFileOps call writes one entry, including dry-runs (marked as such)
- [ ] Log view lists entries newest first and filters by action

#### D0-5 Fixture generator

Test helper that builds synthetic .var zips: meta.json (valid, BOM, trailing commas, broken), scenes with N Person atoms, appearance presets, hair/clothing/morph/texture files, SELF: and cross-package references.

Acceptance criteria:
- [ ] Generates a 10,000-package fixture library in under a minute
- [ ] Used by the tests in D1

### D1: Reading .var files

Turn a .var file into structured data, tolerating real-world mess.

#### D1-1 Package name parsing (Shared)

Parse `Creator.Package.Version.var` into creator, package, version. Case-insensitive identity, original case preserved.

Acceptance criteria:
- [ ] Valid names parse; invalid names are reported, not thrown
- [ ] Plugin-compatible: no System.IO, conservative C#

#### D1-2 Dependency reference parsing and resolution (Shared)

Parse references `Creator.Package.12`, `.latest`, `.minN`. Resolve a reference against the set of available versions.

Acceptance criteria:
- [ ] Exact, latest and minN resolve correctly, including when nothing satisfies them
- [ ] Table-driven unit tests

#### D1-3 Open a .var and read meta.json leniently

Open the zip, list entries, read meta.json tolerating BOM, trailing commas, comments and string-typed numbers. Flatten nested dependencies.

Acceptance criteria:
- [ ] Broken zip or meta.json marks the package `unreadable` with a reason; the scan continues
- [ ] Direct and transitive dependencies are both available

#### D1-4 Content summary

From the entries and scene JSON: count scenes, Person atoms per scene, appearance presets, assets by type (hair, clothing, morphs, textures), and total size.

Acceptance criteria:
- [ ] Person atoms are detected by atom type in scene JSON
- [ ] Large scenes parse without loading the whole package into memory

#### D1-5 Hashing with cache

SHA-256 of whole files, computed lazily and cached by path + size + mtime.

Acceptance criteria:
- [ ] A second request for an unchanged file does not re-hash
- [ ] Changing the file invalidates the cache

### D2: Index

A fast, incremental file-based index of all three locations.

#### D2-1 Index file format and persistence

`index.json`: one record per physical .var file with location, name, size, mtime, hash, meta.json summary, dependencies and contents summary. Loaded fully into memory at start, with in-memory lookups by full name and by package id. Saved through the data-file helper.

Acceptance criteria:
- [ ] 10,000-record index loads in under 2 seconds (target)
- [ ] A missing or corrupt index triggers a full rescan instead of an error
- [ ] The format is documented in docs/storage.md

#### D2-2 Scanner for AddonPackages, archive and inbox

Walk the three locations (AddonPackages recursively), record each .var with its location type, parse with D1.

Acceptance criteria:
- [ ] Fixture library of 10,000 packages indexes completely
- [ ] Files that are not .var are ignored

#### D2-3 Incremental refresh

Skip unchanged files by path + size + mtime; remove files that vanished; re-parse changed ones.

Acceptance criteria:
- [ ] Refresh with no changes on 10,000 packages: under 10 seconds (target)
- [ ] Added, changed and deleted files are all reflected

#### D2-4 Scan on start and Refresh button

Run a refresh on app start and on a Refresh button. Show progress, allow cancel, keep the UI responsive. No background watching.

Acceptance criteria:
- [ ] Progress shows files done / total
- [ ] Cancel stops within a second and leaves the index consistent

#### D2-5 Dependency graph queries

Queries for missing dependencies per package, used-by, and transitive dependencies, against enabled packages in AddonPackages.

Acceptance criteria:
- [ ] Unit tests on a fixture graph with chains, cycles and missing nodes

### D3: Library browser v1

A working list UI over the index.

#### D3-1 Package list

Virtualized list: creator, package, version, size, location(s), dependency status.

Acceptance criteria:
- [ ] Scrolls smoothly with 10,000 rows
- [ ] Sortable by every column

#### D3-2 Search and filters

Search by creator and package name. Filters: location, missing dependencies, unreadable.

Acceptance criteria:
- [ ] Search updates as you type without freezing

#### D3-3 Package detail panel

Metadata, dependencies with installed/missing status, used-by, contents summary.

Acceptance criteria:
- [ ] Clicking a dependency or a used-by entry navigates to it

#### D3-4 Missing dependency report

Library-wide list of missing dependencies, sorted by how many packages need each one.

Acceptance criteria:
- [ ] Shows which packages need each missing dependency

### D4: Archive

Track and maintain the creator-sorted archive.

#### D4-1 Archive status

Per package: installed only, archived only, both, both but different (hash mismatch). Shown as a column and a filter.

Acceptance criteria:
- [ ] Hash comparison runs only for packages present in both places

#### D4-2 Archive packages

Copy installed packages to `<archive>/<Creator>/`, matching an existing creator folder case-insensitively or creating it. Verify the hash after copying. Single and bulk.

Acceptance criteria:
- [ ] Never overwrites an existing archive file
- [ ] A different file with the same name is reported as a conflict, not copied

#### D4-3 Restore from archive

Copy a package from the archive into AddonPackages. Used by the missing dependency report's restore action.

Acceptance criteria:
- [ ] Restore from the missing dependency report fills the gap and updates the index

### D5: Inbox

Process new downloads with confirmation.

#### D5-1 Classify inbox files

Each file: duplicate (same name + hash already present), conflict (same name, different hash), older version, or new.

Acceptance criteria:
- [ ] Unit tests for every class

#### D5-2 Inbox review screen

List with class and suggested action per file (Import, Archive only, Delete). Change the action, select many, confirm.

Acceptance criteria:
- [ ] Nothing runs until confirmed

#### D5-3 Execute inbox actions

Import = archive + copy to AddonPackages; Archive only; Delete = Recycle Bin. Log everything. Show missing dependencies of newly imported packages.

Acceptance criteria:
- [ ] Inbox file is removed only after the archive copy verifies
- [ ] Each action appears in the action log

## M2: Curation and cleanup

### D6: Looks and thumbnails

Know which packages are looks and show them visually.

#### D6-1 Look heuristic and overrides (Shared)

A package is a look if it has appearance presets, or scenes with Person atoms and little else. Manual overrides stored in `user.json` win on every rescan.

Acceptance criteria:
- [ ] The rule is documented in code comments and tested on fixtures
- [ ] Overrides survive a full rescan

#### D6-2 Thumbnail extraction and cache

Extract the preset .jpg, or the scene .jpg when there is none, into a thumbnail cache folder keyed by package and entry.

Acceptance criteria:
- [ ] Thumbnails are extracted lazily as tiles come into view
- [ ] The cache is invalidated when the package changes

#### D6-3 Grid view

Virtualized thumbnail grid with a looks-only toggle and a preset badge (shipped / none).

Acceptance criteria:
- [ ] Smooth scrolling through 3,000+ look tiles

### D7: Tags and collections

Curate the library. Stored in `user.json`, keyed by Creator.Package so it survives updates.

#### D7-1 Favorites and ratings

Favorite toggle and a 1–5 rating per package.

Acceptance criteria:
- [ ] Kept when a new version of the package is indexed
- [ ] Filterable

#### D7-2 Tags

Free tags, many per package, with autocomplete and a tag filter.

Acceptance criteria:
- [ ] Rename and delete a tag across all packages

#### D7-3 Collections

Named collections of packages, with add/remove from list and grid.

Acceptance criteria:
- [ ] A package can be in several collections
- [ ] Collection filter

### D8: Enable/disable

Control what VaM loads, safely, using the archive.

#### D8-1 Disable and enable

Disable: make sure an identical archive copy exists (archive first if not), then delete from AddonPackages. Enable: copy back from the archive.

Acceptance criteria:
- [ ] Disable never deletes without a hash-verified archive copy
- [ ] Enable restores to the original subfolder

#### D8-2 Bulk by creator, tag or collection

Disable or enable groups, with a review list first.

Acceptance criteria:
- [ ] Review list shows count and total size

#### D8-3 Dependency warnings

Warn when a package being disabled is needed by an enabled package. D9-1 adds your own scenes to this check.

Acceptance criteria:
- [ ] The warning names the dependent packages

### D9: Cleanup: unused, old versions, duplicates

Find what can leave AddonPackages.

#### D9-1 Scan your own content

Scan loose scene and preset JSON in Saves and Custom (outside .vars) for package references; those packages count as used.

Acceptance criteria:
- [ ] References with exact, latest and minN versions are all recognized

#### D9-2 Unused packages

Packages that aren't looks and that nothing enabled, and none of your own content, depends on.

Acceptance criteria:
- [ ] List with size and reason

#### D9-3 Old versions

Lower versions of a package where nothing pins that exact version.

Acceptance criteria:
- [ ] A version pinned by an exact reference is never listed

#### D9-4 Duplicates

The same Creator.Package.Version present more than once in AddonPackages.

Acceptance criteria:
- [ ] Shows every path of each duplicate

#### D9-5 Review and act

Bulk disable (unused, old) or remove extras (duplicates) after review.

Acceptance criteria:
- [ ] Goes through D8 and IFileOps rules; all actions logged

### D10: Library report

One screen with the numbers.

#### D10-1 Report screen

Count and size of AddonPackages and of the archive, looks versus other, largest packages, missing dependencies with restore-from-archive.

Acceptance criteria:
- [ ] Numbers match the index
- [ ] Restore uses D4-3

## M3: Package editing

### D11: Strip dependencies

Remove unwanted dependencies from meta.json.

#### D11-0 Verify in VaM: ignore option — **verify in VaM**

The user checks whether the Package Manager has a per-package option to ignore missing-dependency errors that also clears the startup error report. If yes, implement setting it instead of D11-2 repacking.

Acceptance criteria:
- [ ] Decision recorded in docs/SPEC.md

#### D11-1 Repack primitive

Replace one entry in a .var: write to temp, verify that the zip opens and meta.json parses, atomic replace. Requires an archive copy of the original first.

Acceptance criteria:
- [ ] Byte-identical for all other entries
- [ ] Fails safely on a locked file

#### D11-2 Strip UI

Tick dependencies in a package's detail panel, preview the new meta.json, apply.

Acceptance criteria:
- [ ] After the strip, a rescan no longer reports those dependencies as missing

#### D11-3 Strip log, redo and restore

Log of strips per package; when a new version arrives, offer to redo the strip; restore the original from the archive.

Acceptance criteria:
- [ ] Redo applies the same removals to the new version
- [ ] Restore returns the archive original

### D12: De-bloat looks

Repoint bundled copies of other creators' assets to the originals.

#### D12-1 Asset item grouping

Group files into items: hair and clothing (.vam + .vab + .vaj + their textures), morphs (.vmi + .vmb), textures.

Acceptance criteria:
- [ ] Fixture tests for each item type

#### D12-2 Match against installed packages

Hash each item's files and find byte-identical copies in other installed packages. Classify each item as matched, modified or unmatched.

Acceptance criteria:
- [ ] An item counts as matched only if all its files match
- [ ] Matching ignores paths

#### D12-3 Reference rewrite

For matched items, replace every occurrence of the old SELF: path in all JSON entries of the package with `Creator.Package.Version:/path`, and add the dependency to meta.json.

Acceptance criteria:
- [ ] Global replace covers storable IDs and morph UIDs
- [ ] No partial-path collisions (one path being a prefix of another)

#### D12-4 Apply and report

Delete the bundled files, repack (D11-1), verify, log, and report space saved per look and in total. Restore from the archive.

Acceptance criteria:
- [ ] Dry-run shows exactly what would change

#### D12-5 Verify in VaM: de-bloated looks — **verify in VaM**

The user loads 5 de-bloated looks in VaM and compares them with the originals: hair, colors, clothing, morphs, textures.

Acceptance criteria:
- [ ] All 5 load identically, or the differences are logged as bugs

## M4: Plugin bridge

### D13: Plugin bridge (desktop side)

The shared folder contract.

#### D13-1 Export index for the plugin

Write the index (looks only plus dependency status), tags and overrides to `<VaM>/Saves/PluginData/VarManager/` as versioned JSON. Document the format in docs/bridge.md.

Acceptance criteria:
- [ ] Written on every refresh
- [ ] Schema version field present

#### D13-2 Import the plugin's action queue

Read queued actions from the plugin (strip, de-bloat, restore from archive, tag changes) and show them for confirmation.

Acceptance criteria:
- [ ] Processed entries are marked done, never re-run

## M5: VaM plugin

### P: VaM plugin (to be broken down)

Outline only. Break these into items when M4 is done.

#### P1 Plugin skeleton and index reader

Session plugin that reads the exported index.

#### P2 Look browser

Thumbnail grid with tags, badges and filters.

#### P3 Actions per look

Apply, add as new Person, open scene.

#### P4 Preset generation — **verify in VaM**

JSON transform, per look and bulk; includes verifying against VaM's own presets.

#### P5 Breast and glute physics

Defaults from a live Person atom, diff view, physics presets.

#### P6 Dependency status and queues — **verify in VaM**

Fetch from archive or Hub, queue strip and de-bloat; includes verifying Hub downloader access.
