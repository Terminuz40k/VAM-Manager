# Var Manager

A two-part tool for managing a Virt-A-Mate 1.x (VaM) library of 2,000–10,000 `.var` packages, plus an archive, sorted by creator, of the packages kept out of VaM. A package is kept in one place: AddonPackages while it is installed, the archive when it isn't. While sorting, the user can also park looks in an optional Keep folder (R1-13), always with an archive copy.

- **Desktop app**: a Windows app in C#/.NET with full file access. It handles packages as files: index, archive, inbox, enabling/disabling, cleanup, tags, dependency stripping, de-bloat.
- **VaM plugin**: the character workspace inside VaM. It handles the look browser, applying looks, and generating appearance and physics presets.
- **Texture Studio** (Phase 2, current phase): skin texture tools in the desktop app: body swap that keeps the face, cleanup, normal-map eyebrows, and a converter for legacy DAZ skins.
- **Morph Studio and DAZ conversions** (Phase 3, not started): converting characters and skins between DAZ figures and VaM's G2F, both ways. Outline: `docs/phase3/README.md`.

Phase 1 (desktop app and plugin): spec `docs/SPEC.md`, desktop UI `docs/UI.md`, work plan `docs/BACKLOG.md`. Phase 2: spec `docs/phase2/SPEC.md`, work plan `docs/phase2/BACKLOG.md`.

## Project links

| What | Where |
| --- | --- |
| GitHub repo | `VAM-Manager` |
| Jira | project **VAM-Manager**, key **VM** (Kanban, team-managed), at https://jeppe-skelmose.atlassian.net |
| Confluence | space **VAM-Manager**, key `VAMManager` |

Jira issue summaries start with the backlog ID, for example `D2-3 Incremental refresh`. That's how backlog items map to Jira keys (`VM-n`). `docs/BACKLOG.md` is the source of truth for scope and acceptance criteria; Jira tracks status.

## Current phase

Phase 2: Texture Studio. Spec: `docs/phase2/SPEC.md`. Backlog: `docs/phase2/BACKLOG.md`. Work order: T0 → T1 → T2 → T11 → T3 → T4 → T5 → T6 → T7 → T8 → T9 → T10. Park T11 items whose dependencies come later (T11-6 to T11-9) and return to them. Phase 1 is complete; change Phase 1 code only where a Phase 2 item needs an integration point, and say so in the PR. Phase 1's integration points are listed in `docs/phase2/SPEC.md` section 12.

Phase 1 (complete, maintained): the desktop app (buckets D0 → D13 and the R1 release items) and the VaM plugin (the P items in `docs/BACKLOG.md`). The plugin's code is in `src/VarManager.Plugin`, and the logic it shares with the desktop app stays in `src/VarManager.Core/Shared`, plugin-compatible (see "Shared code constraints"). `tools/build-plugin.ps1` assembles the plugin folder for VaM; `tools/check-plugin.ps1 -Vam <folder>` compiles it against the VaM installed on the machine (run it after changing plugin code that calls VaM).

Additions requested after Phase 1 shipped (U1, D16, D17, D18) are at the end of `docs/BACKLOG.md`, under "Additions". They don't block Phase 2; their order and timing are in the table there. Items labelled `after-phase2` in Jira (D17) wait for Phase 2 unless an agent is free.

Each item has an ID (for example `D2-3` or `T1-1`) and acceptance criteria. An item is done when its acceptance criteria pass and its tests are green.

## Tech stack: standalone, no runtime dependencies

The app must be standalone with minimal dependencies. That rules out any database (no SQLite, no SQL of any kind) and any runtime NuGet packages.

- .NET 10 (LTS), C#, WPF. Only what ships with .NET:
  - System.IO.Compression for reading and writing `.var` files (they are zip files)
  - System.Text.Json for all JSON, with lenient options (see below)
  - MVVM through a few small base classes of our own (an `ObservableObject` and a `RelayCommand`), no toolkit
  - The thumbnail grid uses WPF's built-in `VirtualizingStackPanel` over rows of tiles, no third-party panel
  - The look is dark only (user decision, U2): WPF's built-in Fluent theme forced to dark (`ThemeMode="Dark"`), with every colour, font, text size and corner radius in one theme file, `src/VarManager.App/Themes/Theme.xaml`. No third-party theme or control libraries
- **Test-only:** xUnit. It is a development dependency and is never shipped.
- **Distribution:** one self-contained single-file exe (`dotnet publish -r win-x64 --self-contained -p:PublishSingleFile=true`). No installer, and no .NET install needed on the machine.
- **Runtime NuGet packages: none.** Adding one requires the user's explicit approval. Propose it in the PR description with the reason, and never add one silently.

## Data storage: plain files

All app data lives in a `VarManagerData\` folder next to the exe, so the app is portable. Everything is loaded into memory at start; 10,000 package records fit easily.

| File | Contents |
| --- | --- |
| `settings.json` | folder paths and preferences |
| `index.json` | one record per physical .var file: location, name, size, mtime, hash, parsed meta.json summary, dependencies, contents summary |
| `user.json` | tags, favorites, ratings, collections, look overrides, strip and de-bloat logs, keyed by `Creator.Package` |
| `actions.jsonl` | append-only action log, one JSON object per line |
| `pending.json` | the pending changes queue, so staged actions survive a restart |
| `assethashes.json` | cache of per-asset hashes for de-bloat, keyed by package path + size + mtime |
| `thumbs\` | thumbnail cache |
| `studiohistory.json` | Texture Studio job history (T9-4): each run's job.json, time, result and outputs; not precious (outputs can be regenerated), so `UpgradeBackup` leaves it out |
| `cleanupchoices.json` | Texture Studio Cleanup choices per look and tile (T9-2): the detected spots the user unticked; precious (can't be rebuilt), so the D18-4 backup includes it |
| `skinbuildertray.json` | the Skin Builder's tray (T13-2): each send as a group (tool, source, folder, set or not) with references to the map files and their kinds; precious (the user's gathering and kind fixes can't be rebuilt), so `UpgradeBackup` and the D18-4 backup include it |
| `skinbuilder.json` | the skin preset being built in the Skin Builder (T13-3): the map in each slot (a reference to the file), the character, the genital blend settings and the skin sliders (T13-4); precious (the user's choices can't be rebuilt), so `UpgradeBackup` and the D18-4 backup include it |
| `CleanupMasks\` | the Cleanup tab's painted masks (T9-2b): PNGs named by content hash, never rewritten; included in the D18-4 backup |
| `PackageProjects\` | Package Builder projects (D17-2): one `<id>.json` per project (names, metadata, included folders and files, exclusions, last build version); precious, so the D18-4 backup includes it |
| `characteruvsets.json` | which UV set each VaM character uses (T8-3), copied from the plugin's `characters.json`; rebuildable, so `UpgradeBackup` and the D18-4 backup leave it out |
| `skinprofiles.json` | the user's skin slider profiles (T13-4) and which texture set each is attached to; the built-in profiles ship inside the app and aren't in it; precious (can't be rebuilt), so `UpgradeBackup` and the D18-4 backup include it |
| `skinsliderranges.json` | Skin Builder slider ranges and defaults (T13-1), imported from all-minimum, all-maximum and (optional) defaults skin presets; only exists after an import, and then overrides the ranges shipped inside the app; rebuildable, so `UpgradeBackup` and the D18-4 backup leave it out |
| `BuilderStaging\` | packages the Package Builder built and verified, waiting in Pending to be moved into AddonPackages (D17-4); a file no pending entry uses any more is removed at the next build |
| `version.json` | the app version that last used the folder (R0-9) |
| `backups\` | copies of settings, user, pending, actions, own-content and Cleanup choices files, plus `PackageProjects\*.json*` and `CleanupMasks\*.png` in the same sub-folders, made before a different app version uses the folder; never deleted by the app |

Rules for every data file:

- Each file carries a `schemaVersion`. On load, older versions are migrated in code.
- Save by writing a temp file, then atomically replacing the old one. Keep the previous version as `.bak`.
- A corrupt or unreadable file must never crash the app. Fall back to `.bak`, or rebuild the index by rescanning; `user.json` is never silently discarded.
- `index.json` can always be rebuilt from the disk. `user.json` and `actions.jsonl` can't, so treat them as precious.

## Compatibility with existing users (from 0.9)

The user runs released versions on their real library. Every later version meets an existing `VarManagerData` folder, archive and AddonPackages, and must keep working with them:

- **Data files:** a new version loads everything an older released version wrote, without losing anything. Add fields; never rename or remove stored fields, and never change what a stored value means. A change that needs it bumps `schemaVersion` and adds a migration with a test.
- **Saved data per release:** `tests/Fixtures/Data/<version>/` holds the data files as that version wrote them, and `CompatibilityTests` loads them. Never edit a saved folder; when a version is released, write a new one (`VM_WRITE_COMPAT_FIXTURES=<version>`) and add it to the tests. The tests for every older version keep passing.
- **The index** may be read again once after an update (`NeedsReread`), but an update never forces a full rescan or drops records, and never touches `user.json` to do it.
- **Settings:** new settings get defaults that keep the old behavior; nothing asks the user to set up again.
- **Plugin bridge:** the desktop app and the plugin may be different versions for a while. Bridge changes are additive (new fields, no schema bump), and each side copes with a file that lacks them.
- **Version number:** `<Version>` in `Directory.Build.props`. Raise it for each build the user gets for everyday use; a different version backs up `VarManagerData` first (`UpgradeBackup`).

## Solution layout

```
src/VarManager.App/            WPF app (views, view models)
src/VarManager.Core/           scanning, index and data files, file operations, domain services
src/VarManager.Core/Shared/    plugin-compatible pure logic (naming, versions, references, look heuristic)
src/VarManager.Plugin/         the VaM plugin (compiled by VaM from source)
src/VarManager.Textures/       Phase 2 image processing, desktop only (net10.0-windows: WPF codecs)
src/VarManager.Textures.Cli/   Phase 2 `vmtex` command-line harness (developer tool, not published with the app)
tests/VarManager.Core.Tests/
tests/VarManager.App.Tests/    view model tests
tests/VarManager.Textures.Tests/  Phase 2 image library tests (procedural images; samples/ tests skip when absent)
tests/VarManager.Plugin.Compile/  compiles the plugin with C# 7.3 against VaM API stubs
tests/Fixtures/                generators that build synthetic .var files for tests
```

Never commit real third-party `.var` files, real user paths or screenshots of content. Tests build synthetic packages with the fixture generator.

## VaM domain essentials

- **Package filename:** `Creator.PackageName.Version.var`, where Version is an integer. The package id is `Creator.PackageName`; with the version it's the full name. Treat creator and package names case-insensitively when matching. Preserve the original case on disk.
- **A .var is a zip.** The root holds `meta.json` plus VaM's folder structure, for example:
  - `Saves/scene/*.json` (+ `.jpg` thumbnail)
  - `Custom/Atom/Person/Appearance/**/*.vap` (+ `.jpg`)
  - `Custom/Hair/**`, `Custom/Clothing/**` (items made of `.vam` metadata, `.vab` geometry, `.vaj` default settings)
  - `Custom/Atom/Person/Morphs/**` (`.vmi` + `.vmb`)
  - `Custom/Atom/Person/Textures/**`
- **meta.json dependencies** map package references to nested objects that carry their own dependencies (transitive). The reference forms are:
  - `Creator.Package.12`: exactly version 12
  - `Creator.Package.latest`: newest installed version
  - `Creator.Package.min12`: version 12 or newer
- **References inside scene and preset JSON:**
  - `SELF:/path`: a file inside the same package
  - `Creator.Package.Version:/path` (or `.latest:`): a file in another package
  - a plain path: built-in VaM content or loose files
- **VaM's JSON** (SimpleJSON) stores most values as strings, for example `"0.65"`. Real-world `meta.json` files can contain a BOM, trailing commas or comments. Parse leniently. A broken package must never abort a scan: mark it `unreadable`, log why and continue.
- VaM scans **AddonPackages recursively**, so subfolders are allowed. The same full name in two places is a duplicate, and VaM lists those in its startup error report.
- VaM marks a package red in its Package Manager, and lists it in the startup error report, when a dependency in `meta.json` is missing.
- Scenes contain atoms. A Person atom has `"type" : "Person"`, and its appearance lives in its storables. Breast and glute physics are separate storables (`BreastControl`, `GluteControl`, plus the soft-body physics storables).

## Hard rules (safety)

1. **The archive is append-only.** Never modify or delete files in the archive. Keep every version of every package. A re-upload (same filename, different SHA-256) never overwrites: it goes to `<archive>\<Creator>\_reuploads\<yyyy-MM-dd>\<original filename>`, dated by the file's modified date. Identical files are never stored twice.
2. **Never delete a file from AddonPackages** (user decision, R1). A package leaves AddonPackages only by going to the archive (deleted against an archive copy with an identical SHA-256, or moved there), by moving to the user's **To be deleted** folder, which only the user empties, or by moving to the user's **Keep** folder once the archive holds an identical copy (user decision, R1-14). Exception (user decision, D11-3): a package Var Manager stripped may be deleted against its archive original when the original's SHA-256 and the stripped file's SHA-256 both match the strip log. The original plus the log rebuild it, so stripped files are never archived. The same holds for a package whose preload-morphs setting Var Manager changed (user decision, D18-3): its strip log records the change, and Disable or Restore deletes it against the archive original on the same checks.
3. Any other deletion that isn't backed by an archive copy (an inbox file) goes to the **Recycle Bin**.
4. Every file action goes through the **pending changes queue** (`docs/UI.md`): features stage entries, the user reviews them, can dry-run, and applies them. Nothing touches the disk before Apply. Every applied entry writes an **action log** entry: action, source, destination, hash, timestamp. Only Var Manager's own data (tags, favorites, ratings, overrides) changes immediately.
5. **VaM must not be running** during file operations on AddonPackages. Detect `VaM.exe`, warn, and only proceed if the user overrides.
6. **No background file watching.** Scans run when the app starts and when the user presses Refresh, nothing else.
7. **Repacking a .var:** write to a temp file, verify that the zip opens and `meta.json` parses, then atomically replace the original. Before the first modification of a package, make sure the archive holds its original.
8. Paths come from settings. Never hardcode user paths.

## Texture hard rules (Phase 2)

1. **Never modify source textures, `.var` files or DAZ library files.** Read textures through the Phase 1 package reader or from plain files. Never write into an input folder or the DAZ library.
2. **Outputs only under the configured output roots:** `out/` during development, and a staging folder in app data for generated looks. Files reach `<VaM>/Custom/Atom/Person/Textures/VarManager/...` only through the pending changes queue, like every other file action (user decision, T0-1). File names carry a content hash; never reuse a name.
   Images are decoded and encoded with WPF's built-in codecs; no image NuGet package (user decision, T0-1).
3. **Precision:** process in float32. Texels outside an edit mask are copied bit-identical from the source. Output is lossless PNG, 8-bit unless the job asks for 16-bit.
4. **Every edit re-pads UV islands** before writing.
5. **Every algorithm is reachable from `vmtex` and fully described by `job.json`.** Same job file, same seed → byte-identical output.
6. **Edit all maps of a tile together.** When a fill touches diffuse, it also runs on normal, specular and gloss maps if present, with one shared correspondence.
7. **No textures and no DAZ content in git.** `samples/` and `out/` are git-ignored. DAZ `.dsf` files, UV kits and skins are the user's licensed content. Read them from the user's DAZ library or `samples/`, never copy them into the repo, and never embed values derived from them (UV tables, vertex lists) in source code. Derived caches go to app data. Tests use procedural fixtures, and tests that need DAZ files skip cleanly when the files are absent.
8. **No GPU and no ML dependencies** before T10, except the Skin Builder's desktop preview (T13-5, user decision 2026-12-11), which may render on the GPU; map processing never does. Use `Span<T>`, `Parallel.For` and plain arrays. The exception allows no runtime NuGet packages and no native DLLs beyond what ships with Windows and .NET.
9. **Plugin code** (the optional mesh dump) follows the existing Shared/plugin constraints.
10. **Tile tables are data.** The converter's surface-to-map tables (`docs/phase2/SPEC.md` 15.5) live in a data file. Never infer them from image content.

## Visual review (Phase 2)

Unit tests can't tell whether skin looks right. For every algorithm item:

- Run it on the real maps in `samples/` and write review sheets to `out/review/<item-id>/`.
- Open the sheets and look at them before calling the item done. In the PR or summary, name the sheets you checked and what you saw.
- Parameter defaults are starting points. If a sheet looks wrong, tune and say what changed.
- Items marked **USER GATE**: stop after producing the outputs, list exactly what to load in VaM and what to look for, and wait.

## Samples (Phase 2, on the user's machine, git-ignored)

```
samples/
  Victoria4/            V4 skin (vykkelpie_*) + Victoria 4 for G2F product zip
  Genesis2female/       VaM G2F reference skin (Diffuse/), VaM UV templates (UV Maps/), G2F .dsf files
  Genesis3female/       G3 skin (L3D-Amberlee1*)
  Genesis8female/       G8 skin (3DA_Inanna*)
  Genesis9/             G9 skin (G9River_*)
  Starter essentials/   Genesis 1, 2, 3, 8 and 8.1 figure .dsf files, UV sets, map templates
  *.rar                 Cayman kits: Genesis 3 UVs for G2F, Genesis 9 UVs for G8 and 8.1
  converted/            prototype converter outputs (reference for parity tests) + prototype scripts
  VAM Template for G2 Genitalia Beta 3(1).psd
```

Extract the `.rar` kits into a git-ignored folder (for example `samples/kits/`), or point the DAZ library setting at the user's real library, where the kits are installed. For Phase 2 cleanup and tone tests, add sample sets as `samples/<look-name>/{original,new-set}/` with `_D`, `_N`, `_S`, `_G` suffixes and a `notes.txt` (UV set, normal map convention, what to look for).

## Shared code constraints

`src/VarManager.Core/Shared` will later be compiled by VaM's in-game plugin compiler (Unity Mono, older C#, sandboxed API). Code in that folder must follow these rules:

- No `System.IO`, no `System.Text.Json`, no async.
- Pure functions over strings, streams or simple DTOs passed in by the caller.
- Conservative language features: classes, generics, LINQ, basic string interpolation. No records, `init`, file-scoped namespaces, nullable annotations, switch expressions or newer pattern matching. The plugin phase will confirm the exact limit; until then, err old.
- Exclude the folder from `<Nullable>enable</Nullable>`.
- **No enums.** VaM's compiler crashes VaM outright on any enum, even an unused one. Use `int` constants in a static class (see `ReferenceKind`). A desktop-only enum lives outside `Shared`.
- **ASCII only in code.** Write other characters as `\u` escapes; comments may use them.

## Performance targets

- Incremental Refresh of 10,000 packages with no changes: under 10 seconds. Skip unchanged files by path + size + mtime.
- The first full scan may take minutes. It must show progress and be cancellable.
- SHA-256 hashes are computed lazily, when a feature needs them, and cached by path + size + mtime.
- The UI never blocks: scanning and file operations run off the UI thread.

## Working agreement

- Work in order: the next item is the first unfinished one in the current phase's backlog, unless the user names another.
- One backlog item per branch/PR, each in its own worktree when items run side by side.
- Put the Jira key first so Jira links the branch, commits and PR to the issue. Branch: `VM-<n>-<item-id>-<short-slug>`, for example `VM-14-D2-3-incremental-scan`. Commit messages and the PR title start with `VM-<n>`. If you don't know the key for an item, ask the user rather than guessing.
- Jira board flow: To Do → In Progress → In Review (PR open) → Waiting on me → Done. If you have Jira access, move the issue as you go; otherwise tell the user which status it should be in.
- **Waiting on me.** Move an issue to Waiting on me whenever it needs the user: a **verify in VaM** check, a USER GATE, files only the user can provide, or a decision you stopped on. Then carry on with other work. Add a Jira comment written for a non-developer:
  - what the check is for;
  - the exact steps: files, folders, commands, and what to click;
  - what pass and fail look like;
  - whether it can be skipped.

  Don't use criterion names or open-question codes such as O3 on their own; say in plain words what they mean.
- When an item is done, tick its acceptance criteria in `docs/BACKLOG.md` in the same PR.
- Core logic needs unit tests built on fixture packages. UI items need a short manual test note in the PR.
- Every PR description lists which acceptance criteria are met and anything deferred.
- If an item turns out bigger than about a day of work, split it and update `docs/BACKLOG.md` in the same PR.
- Anything marked **verify in VaM** needs the user to test in VaM. Stop and ask instead of guessing.

## Parallel agents

The user is not a developer. You decide when parallel agents make sense.

Before starting work, say in plain language which items you'd run, whether in parallel or one at a time, and why. Wait for the user's OK before starting parallel agents.

Run items in parallel only when all of these are true:
- Every item they depend on is merged into main.
- They don't change the same files or shared formats (job.json schema, CLI command registration, shared image types, `user.json` fields, the sidebar menu).
- Each can be tested on its own.
- They are big enough to be worth the extra token usage.
If unsure, work one item at a time.

When you do:
- At most 3 at once, each in its own worktree, branch and PR, branched from main. Don't stack PRs.
- List the files you expect to change first. Stop and tell the user if another open PR touches them.
- A change to a shared contract goes in its own small PR first.
- Worktrees have no `samples/`: set `VM_SAMPLES` to the main checkout's `samples` folder, and report any test that skipped.
- Timing limits in tests (for example the 4K harmonic fill) are only asserted with `VM_PERF=1` on an idle machine; a normal run only logs the time.
- **Test runs and memory.** No two agents run the full test suite at the same time. Several full runs at once have used more than 30 GB of RAM.
  - While building or reviewing, each agent runs only the tests for its own item, with `dotnet test --filter`, and only the test projects its item touches.
  - The coordinating agent does one full run of a PR before merging it, one PR at a time.
  - When an agent finishes or stops, it closes its test processes: no `testhost` or `dotnet test` of its own is left running. This also applies when working alone.
  - Test classes that load real samples or build images of 2048 px or more go in the `Large images` test collection and release their caches after the class (see `tests/VarManager.Textures.Tests/LargeImages.cs`).
- Build each item and run its tests. Have a separate agent that didn't write the code review each PR.
- If many items are already In Review, help clear those before starting new ones.

Afterwards, tell the user what is done, what failed, and what they need to check themselves.
