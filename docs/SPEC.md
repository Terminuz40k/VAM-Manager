# Var Manager: Goal & MVP spec

Source of truth for scope. Work order is in `BACKLOG.md`; rules and conventions are in `CLAUDE.md`.

## Goal

Var Manager keeps a library of 2,000–10,000 `.var` files, plus a creator-sorted archive of the packages you keep out of VaM, under control. A package is kept in one place: AddonPackages while it is installed, the archive when it isn't (R1-1). It has two parts with separate jobs:

- **Desktop app:** everything about packages as files. Index, archive, an inbox for new downloads, enabling and disabling packages, cleanup, tags, dependency fixes, de-bloat.
- **VaM plugin:** everything about characters. Browsing looks, applying them, and generating appearance and physics presets.

It solves five problems:

1. **Finding looks.** A look browser with thumbnails, both in the desktop app and in VaM.
2. **Missing presets.** Many look `.var`s ship only a scene. The plugin extracts the Person atoms as appearance presets, plus breast and glute physics presets where those were changed.
3. **Dependency mess.** For each look: see what's missing, fetch it from the archive or the Hub, or strip unwanted dependencies.
4. **Bloat and load times.** Unused, old and duplicate packages move out of AddonPackages, and bundled copies of other creators' assets get de-bloated.
5. **Archive and new downloads.** See what's archived versus installed. New `.var`s in an inbox folder get imported, archived, or deleted if they're duplicates.

## Architecture

The two parts split by domain, not importance. The desktop app handles packages as files; the plugin handles characters inside VaM. They exchange data through `<VaM>/Saves/PluginData/VarManager/`, which the plugin is allowed to write to:

- desktop → plugin: package index, tags, look overrides
- plugin → desktop: action queue (strip, de-bloat, restore from archive, tag changes)

Only the desktop app changes `.var` files. The plugin reads packages and writes presets. The `.var` parsing, version rules, reference parsing and look heuristic live in one set of source files (`VarManager.Core/Shared`) that will compile into both.

Locations:

| Location | Example | Who writes |
| --- | --- | --- |
| AddonPackages | `<VaM>/AddonPackages/**` | desktop app; VaM's own Hub downloader |
| Archive | `D:\VAM backup\<Creator>\` | desktop app, append-only |
| Inbox | a chosen folder | the user's downloads |
| Presets | `<VaM>/Custom/Atom/Person/...` | plugin |
| Shared folder | `<VaM>/Saves/PluginData/VarManager/` | both |

## Desktop app

A C#/.NET Windows app with full file access, shipped as one standalone exe. It has no database and no runtime dependencies; its data is plain JSON files in a folder next to the exe. It owns the package index that both parts use. Operations on AddonPackages run with VaM closed, or are followed by a package rescan in VaM.

The window layout, the grid and list views and the pending changes queue are described in `UI.md`. Every file action is staged in the pending changes queue and only runs when you press Apply.

### 1. Library index

- Indexes three locations: AddonPackages (recursive), the archive and the inbox.
- Records per package: creator, name, version, size, hash, location(s), contents (scenes, Person atoms, presets, assets) and dependencies.
- Look detection: a package counts as a look if it has appearance presets, or scenes with Person atoms and little else. Manual overrides ("look" / "not a look") win on every rescan.
- Incremental: only new or changed files are parsed again. Scans run when the app opens and when you press Refresh, never in the background.
- Exports the index, tags and overrides to the shared folder for the plugin.
- Security scan (U1-4): while a package's zip is open, its plugin code and program files (`.cs`, `.cslist`, `.dll`, and `.exe`, `.bat`, `.cmd`, `.ps1`, `.vbs`, `.scr`) are checked against static rules: no plugins, clean plugins, suspicious, or possible malware. Only those files are read. The rules live in a data file (`src/VarManager.Core/Security/SecurityRules.json`), each with a reason in plain words; every flag names the file, the line and the reason. The result is stored in the package's index record and checked again only when the file changes or the rules' version goes up; records from before the scan are checked once on the next Refresh, without reading the rest of the package again. A package that couldn't be opened because it was locked is tried again on the next Refresh; a damaged zip is not. Rules run over the whole file (a call split across lines still matches); comments, string contents and preprocessor lines don't count as code, but the holes of interpolated strings do. A clean result is not proof that a package is safe.

### 2. Library browser, tags and collections

- Browse all packages or only looks, with thumbnails and search by creator and name. Filters: location, missing dependencies, no preset, disabled.
- Favorites, ratings, tags and custom collections are stored in the app's own data files, keyed by `Creator.Package` so they survive version updates.
- **Notes** (D16-2): a free-text note per package ("skin normal map missing, otherwise fine"), in `user.json` keyed by `Creator.Package` (`note`), so it survives rescans, new versions, archiving and moves. A note can be kept to one version (`versionNotes`, by version number); that version shows its own note instead. Applied at once, never through Pending. Search matches note text, and a "Has note" filter lists packages with one. The plugin index carries each look's note, and the plugin shows it in the look detail.

### 3. Archive tracking

- Layout: one folder per creator, `D:\VAM backup\<Creator>\`. The creator comes from the filename and is matched case-insensitively.
- Status per package: installed only, archived only, both, or both but different (hash mismatch).
- Keeps every version of every package; old versions only ever leave AddonPackages, never the archive.
- **Re-uploads:** a file with the same name as an archived one but different contents (a silent re-upload by the creator) is kept too, under `<Creator>\_reuploads\<yyyy-MM-dd>\` with its original filename. The main creator folder keeps the first copy. Identical files (same hash) are never stored twice.
- **Loose originals** (D17-4): your own loose files in Custom and Saves that a package you built with the Package Builder holds are archived, when you choose, under `<Creator>\_loose\<Creator.Package.N>\` at their VaM-relative paths (SPEC 12, "As built (D17-4)"). They aren't packages and aren't indexed.
- The archive copy is the untouched original. Strip and de-bloat use it as their backup, and restore copies it back.

### 4. Inbox

- Checks a chosen folder for new `.var` files when the app opens and when you press Refresh.
- Classifies each file:
  - **duplicate:** same filename and same hash already archived or installed
  - **re-upload:** same filename, different hash
  - **older version:** a newer version of the package is already present
  - **new**
- Suggests an action per file: Import (move it into AddonPackages; no archive copy is kept), Archive only (move it to the archive), or Delete (for duplicates). For a re-upload: Keep both and stay on the installed file (default), Keep both and switch to the re-upload, or Skip. "Keep both" moves the re-upload to the archive under `_reuploads`; switching instead archives the installed file (as Disable does) and moves the re-upload into its place. Nothing runs without your confirmation, one file at a time or in bulk.
- New imports show their missing dependencies right away.

### 5. Archive and restore packages

- **Archive** (called Disable before R1-2) takes a package out of AddonPackages into the archive: it is deleted against an identical archive copy, or copied there first. **Restore** (called Enable) copies it back into the AddonPackages subfolder it came from; the archive copy stays, because the archive is append-only. In the code and the stored data the actions keep their old names, "Disable" and "Enable".
- Archived packages stay in Looks and Library, greyed out with an "Archived" badge.
- **Delete** (R1-3) moves installed packages out of AddonPackages to a **To be deleted** folder chosen in Settings. Nothing is deleted: the files stay there until you delete them yourself. A name already there gets a " (2)" suffix. Packages only in the archive can't be deleted, because the archive is append-only.
- **Keep folder** (R1-13, user request): an optional folder chosen in Settings for sorting a large library. Looks you want to keep are parked there, out of VaM and out of the Looks list, and moved back into AddonPackages when you're done (R1-14). **Keep** on an installed look makes sure the archive has an identical copy (copying it there first if needed), then moves the look to the Keep folder under the subfolder it had in AddonPackages; on an archived look it copies it from the archive. **Move back** moves kept looks into AddonPackages, to that subfolder; **Move all kept back** stages every kept look as one group. Nothing is overwritten.
- **Hide** (R1-15, user request): a look can be hidden from the Looks list, for VaM's own looks or looks that are only there as dependencies of others. It is a mark in `user.json` (`hidden`), like a favorite, and changes no files; the Library still lists the package. "Show hidden looks" under Filters lists them, marked "Hidden", to unhide. Var Manager scans it as its own location ("Keep"); a kept look is listed only when the **Kept** location is shown. It must be separate from AddonPackages, the archive, the inbox and the To be deleted folder.
- Works per package, per creator, per tag or per collection.
- Warns when the package being disabled is a dependency of an enabled package or of your own scenes.

### 6. Old versions and duplicates

- No list of unused packages (removed in D9-6, user decision, 2026-12-12): "not a look and nothing depends on it" is also true of scripts, assets and skin packs the user does want, so it says nothing about whether a package can go.
- **Old versions:** lower versions of a package where nothing pins that exact version. `.latest` and `.minN` references resolve to the newest version.
- **Duplicates:** the same `Creator.Package.Version` present more than once in AddonPackages, for example in two subfolders.
  - The copy kept is the one in the deepest folder: packages you sorted into subfolders are the ones you chose to keep, while new downloads land at the top of AddonPackages. When two or more copies share the deepest folder level, you pick the one to keep; nothing is removed from that group until you do. You can also keep any other copy instead.
- Action for both: archive, or remove the extras, in bulk after reviewing the list. An extra with an identical archive copy is deleted against it; any other extra moves to the To be deleted folder.

### 7. Strip dependencies

VaM has no per-package option to ignore missing dependencies (checked by the user, D11-0). The only ways to clear a dependency error are to remove the package, install the dependencies, make dummy packages, or remove the dependency from the package's `meta.json`. Var Manager does the last.

- From the plugin's queue or directly: tick dependencies in a package's `meta.json`, remove them and repack. A log records the package, the removed dependencies and the date.
- **What can be ticked:** any top-level dependency. Missing ones are highlighted and ticked by default. Removing a top-level dependency removes its nested dependencies with it; nested ones can't be stripped on their own.
- **Plugin dependencies:** a setting, *Keep plugin dependencies* (on by default), leaves dependencies the package only uses for plugins (`.cs`, `.cslist`, `.dll`) unticked and labelled. They can still be ticked by hand. A missing dependency the package doesn't reference can't be recognised as a plugin.
- **When a stripped dependency is used by the package:** a setting with four choices:
  - *Warn only if it affects the character* (default): warn when the package's appearance presets, or a Person atom in one of its scenes, use files from it (clothing, hair, morphs, skin textures, decals, overlays). Plugins, environments, other atoms and scene assets don't count, because most looks ship a promo scene with many dependencies of its own.
  - *Warn*: warn for any use.
  - *Block*: refuse to strip a dependency the package uses.
  - *Say nothing*.
- Content references stay in place. VaM may log errors when it tries to load them, but the package drops out of VaM's startup error report and is no longer highlighted red in the Package Manager.
- The file keeps its name: other packages and scenes refer to it by name. Its archive status becomes **Stripped**, because the archive holds the untouched original.
- **No extra copies.** The repack replaces the installed file in place, and its archive original is the one the archive keeps anyway. The log stores only the removed `meta.json` text. Stripped files are never archived; the original plus the log rebuild them.
- **Log** (in `user.json`, keyed by `Creator.Package`): the version, the date, each removed dependency with the exact `meta.json` block removed, the original's SHA-256 and the stripped file's SHA-256. The package's detail pane shows it.
- **Restore** puts the archive copy whose SHA-256 matches the recorded original back over the stripped file (staged, atomic, and verified against that SHA-256). The stripped file is replaced, not recycled: the archive original and the log can rebuild it, so keeping it would only waste space. The log entry is marked restored, not deleted.
- **Stripping a stripped package again** starts from the stripped file and adds to the same log entry. The repack checks that the archive copy still has the original's SHA-256 and the file still has the logged stripped SHA-256; if the file changed in between, it refuses until the original is restored.
- **Disabling or de-bloating a stripped package** never archives the stripped file. Disable deletes it against its archive original, checking the original's SHA-256 and the logged stripped SHA-256 (an exception to hard rule 2). De-bloat changes it from that original the same way and updates the logged SHA-256. Enable puts the original back and offers the same strip again.
- **A new version** of a stripped package arrives with the original `meta.json`. The app offers to redo the strip from the log; one click stages it.
- One package at a time for now; stripping a dependency from many packages at once is a later item (D11-4).

### 8. De-bloat looks

Look `.var`s often bundle copies of other creators' hair, clothing, morphs and textures, referenced as `SELF:/…`. Deleting those copies breaks the look; repointing them to an identical copy in the original package doesn't. Hair color and sim settings are stored in the scene or preset JSON, not in the hair files, so they survive the repoint.

- Hashes every asset file in the look `.var` (`.vam`, `.vab`, `.vaj`, `.vmi`/`.vmb`, textures) and finds byte-identical files in other installed packages. Matching by hash, not by path, catches renamed or moved copies. A morph matches only a morph for the same figure (female, male, female_genitalia, …), because VaM lists morphs per figure. When a package holds several identical copies, the one at the same path is used.
- Classifies each asset:
  - **matched:** an identical copy exists, so it can be repointed safely
  - **modified:** a partial match with different bytes, so it stays
  - **unmatched:** no source package is installed, so it stays and is flagged as a fetch candidate
- Only an item whose files all match is repointed. If `.vab` and `.vam` match but `.vaj` differs, the item counts as modified.
- For each matched item: replace every occurrence of the old path with `<Creator>.<Package>.<version>:/<path>` (a global replace, because paths also appear in storable IDs and morph UIDs), add the source package to the dependencies, delete the bundled copies and repack.
- The creator's own morphs never match, so they always stay.
- Reports the space saved per look and in total.
- **Extract** (R1-6): a bundled morph (its `.vmi` with its `.vmb`) or skin texture that has no original installed can be copied out of the look to the same path in the VaM folder, for example `Custom\Atom\Person\Morphs\female_genitalia\<creator>\<morph>.vmi`, so other looks can use it after the look is archived. It is a pending change: the package is only read, a file already in the VaM folder is never overwritten, nothing is written into the archive, and each written file is checked against the package by SHA-256 and logged.

### 9. Library report

- Count and size of AddonPackages and of the archive, looks versus everything else, and the largest packages.
- Missing dependencies across the library, sorted by how many packages need each one. Those the archive holds can be restored in one click.

### 10. Assets

Hair and clothing as items of their own (added after the MVP; docs/BACKLOG.md, D15).

- The index lists each package's hair and clothing items, with the name, creator, tags and type their `.vam` gives, and the items each package's scenes and presets use.
- An Assets section shows every installed hair and clothing item as a tile with its thumbnail, and which looks use it. Filters: hair or clothing, female or male. Each tile is labelled Hair or Clothing, with "(bundled)" for an item bundled in a look.
- Morphs and textures are not listed one by one: a library has tens of thousands, with no name or creator in them.

### 11. Duplicate morphs and startup load

Added after the MVP (docs/BACKLOG.md, D18-2). A report under Tools for morphs that several installed packages bundle instead of depending on one package, so VaM lists them more than once, and for packages that load their morphs at every startup.

- **What is read:** only installed, readable packages whose index record counts morphs. For each, meta.json's `customOptions` › `preloadMorphs` (`"true"` on, `"false"` off, absent: not set, treated as off) and each `.vmi`'s `displayName` (else the file name). A morph is a `.vmi` with the `.vmb` of the same name, or a `.dsf` on its own, grouped as de-bloat groups them. Results are kept in memory by path + size + mtime, so a second check reads only what changed. Nothing new is stored: the index and `user.json` are untouched.
- **Same name:** morphs are grouped by display name, case-insensitively, per figure (the folder after `Custom/Atom/Person/Morphs`: female, male, …), because VaM lists morphs per figure, and by the size of the shape file (the `.vmb`, or the `.dsf`): another size is another morph that shares the name (user decision, 2026-12-12). A group counts only when more than one package holds the morph; several morphs of one name inside a single package are never reported, versions of one package count as one package, and so does one version in two folders (Cleanup › Duplicates lists that). A morph in an older installed version is left out when the newest version has a morph of the same name for the same figure, or at the same path, whatever its size: the newest version replaces it. Each copy is compared by SHA-256 of all its files: byte-identical copies share one content; otherwise the group has several contents.
- **Same shape, other name:** copies for the same figure whose shape file (the `.vmb`, or the `.dsf`) is byte-identical but whose display names differ. A morph only renamed between two versions of one package isn't listed.
- **Hashing:** a file is hashed only when another copy for the same figure has a shape file of the same size. Hashes go to the de-bloat cache (`assethashes.json`), keyed by package path + size + mtime. Reading and hashing run off the UI thread, with progress and Cancel.
- **Original pack** (the copy to keep), per content: the package other installed packages depend on most (direct dependencies, by package id); then the one whose creator matches the creator folder in the morph's path (`Morphs/female/<Creator>/…`); then a package that isn't a look; then the oldest file; then by name. The rule is shown on the screen.
- **Startup load:** every installed package with morphs, those with preload morphs on first, ranked by how many morphs they load at startup, then by their size.
- **Send to de-bloat** stages, through the existing de-bloat flow (D12) and the Pending screen, the packages that hold a byte-identical copy of an original in another package. A package that is the original of any morph in the report (by name, or of a same-shape group) is never sent, and neither is a package other installed packages depend on; the summary says how many were left out for that reason. Every de-bloat path (Looks, Library, the plugin and this report) follows one rule, so two de-bloats never undo each other: a package that a de-bloat already in the queue points at (a repointed reference or an added dependency) is held back and the notice says so, and a new de-bloat never points at a package sent at the same time or already queued for de-bloat. De-bloat removes every bundled item of a package that has an identical original installed, not only the morph.
- **Turn preload morphs off or on** (D18-3; user decision, 2026-12-10). VaM has no per-package setting of its own for this: a test VaM's per-package user prefs (`AddonPackagesUserPrefs\*.prefs`) hold only `pluginsAlwaysEnabled` and `pluginsAlwaysDisabled`, and nothing about preload was found. So Var Manager changes the flag in the package itself: meta.json's `customOptions` › `preloadMorphs`, set to `"false"` (off) or `"true"` (on), VaM style; every other field keeps its value and place, `customOptions` is added at the end when missing, and every other file stays byte-identical. Each row of the startup list has **Turn off preload** (preload on) or **Turn on preload** (off or not set), and the selected rows have the same as bulk buttons. Each package is one "Preload morphs" entry in Pending: archive the original first if the archive doesn't hold it, then one repack (D11-1: temp file, verified, atomic replace). Only readable installed packages are changed; archive copies and packages in the inbox, Keep or To be deleted are refused, and a package with a change already in the queue can't be staged again. After Apply the change is recorded in the strip log like a strip (a `preloadMorphs` field on the record, left out otherwise; no schema change), so the package shows as changed by Var Manager with the archive keeping its original (the Stripped archive state, labelled "Changed"; the Library filter is "Stripped or changed"): Restore original, Disable (deleted against that original, as a stripped package is, D11-3; extending that exception awaits the user's approval) and Undo this Apply (D18-1) all go back to the original, and a second change repacks the current file after checking that it is still Var Manager's logged change (SHA-256 of the file and of the archive original against the log), so the changed file is never archived. A preload-only record doesn't hide the offer to redo a real strip. Turning it back when the package has only Var Manager's preload change, its file still has the logged SHA-256, and the original already has the wanted value, puts the archive original back instead of changing the package again. An older version shows such a record as a strip with no dependencies; versions with the code strip (U1-5) keep the field when they save `user.json`, older ones drop it, which leaves a strip record whose archive copy is still the original.

### 12. Package Builder: how VaM writes packages

Added after the MVP (docs/BACKLOG.md, D17). Var Manager's Package Builder (D17-2 to D17-4) should give the same result as VaM's own Package Builder, so D17-1 mapped what VaM does. The sources were six packages the user built with VaM 1.20 and 1.22 (two hair packs, a clothing item with presets, a skin texture pack, a skin preset with its textures, and a scene with an appearance preset, a morph, textures and a sub-scene), the prep folders VaM left in `AddonPackagesBuilder`, the source files still in Custom (the hair and skin presets; the others had been removed after packaging), and the builder's code in VaM 1.22's managed assembly, read without running VaM. The examples below are invented: the creator is `Alice` and her package is `Sample`; `Bob` is another creator.

**How a build runs**

1. **Content.** The user adds files and folders under the VaM folder. The file dialog offers `Saves`, `Saves\scene`, `Custom` and `Custom\Atom\Person` as shortcuts. Each addition is a content item. A folder is read again at prep time, with all its subfolders. Adding a file also adds these companion files if they exist, each as a content item of its own:
   - a `.json`, `.vap`, `.vam`, `.scene` or `.assetbundle` brings the `.jpg` of the same name;
   - a `.vam` brings its `.vaj` and `.vab`;
   - a `.vmi` brings its `.vmb`.

   Nothing a file refers to (textures, morphs, hair) is added automatically. The reference check below reports those files, and **Fix references** adds the ones that exist on disk and preps again. If the package name is empty, the first item added fills it with its file name without the extension.
2. **Prep.**
   - **Names.** The creator name comes from VaM's User Preferences, and VaM refuses to build if it's `Anonymous`. In the creator and package names, characters Windows doesn't allow in file names, dots and spaces become `_`.
   - **Version.** It is the newest version of `Creator.Package` that VaM has loaded, plus 1, or 1 if VaM has none. VaM only knows the packages it has loaded from AddonPackages; it doesn't look in the archive or in its own prep folders.
   - **Prep folder.** VaM uses `AddonPackagesBuilder\Creator.Package.N.var\` as the prep folder, deleting it first if it already exists. Every included file is copied to its own relative path there:
     - `.json`, `.vap` and `.vaj` files (lower-case extension; the match is case-sensitive) go through the reference rewrite below.
     - `.cslist` files are copied unchanged. Each of their lines is checked as a path relative to the `.cslist`'s folder.
     - `.fav` files are left out.
     - Everything else is copied byte for byte, including `.vam`, `.vmi`, `.psd` and `.prefs`.
3. **Finalize.** VaM writes `meta.json` into the prep folder and zips the prep folder to `AddonPackages\Creator.Package.N.var`, overwriting a file of that name if there is one. When the package has dependencies, VaM also writes `Creator.Package.N.var.depend.txt` next to the package. Each line names one dependency, padded into columns: the id, `By:` and the creator, `License:` and the licence, then `Link:` and the promotional link if it has one.

**Reference rewrite.** The rewrite works on the text, line by line, not on parsed JSON. VaM's JSON writer puts one key and value on each line, so it works for any file VaM saved.

- **`SELF:/` is removed first.** If a source line contains `SELF:/` (copied from a package), VaM removes it, then treats the value like any other local path.
- **What counts as a reference.** A line is checked when it holds `"key" : "value"` and the value ends in one of these extensions (any case): `mp3 ogg wav jpg jpeg png gif tif tiff avi mp4 assetbundle scene json vmi vam vap cs cslist dll`. Only the first such pair on a line is looked at.
- **Keys that are never rewritten:** `name`, `displayName` and `audioClip`.
- **Never touched:** values without one of those extensions, with two exceptions described below: an `"id"` equal to the `uid` of an included `.vam`, and `"presetName"`. Untouched values include built-in hair and clothing names, built-in morph names, atom names (`"receiverAtom" : "Person#2"`), storable ids and `internalId` (`"Alice:Short Hair"`).
- **Trigger targets** (VaM 1.22). When the key is `receiverTargetName` and the value starts with `toggle:`, `hair:` or `clothing:`, VaM sets the prefix aside while it checks the value and keeps the prefix in the output. A package reference behind such a prefix is never changed to the version option, but it is still recorded as a dependency.

The **Evidence** column says where each row comes from. *Seen* means it shows in the samples or in VaM's prep folders. *Code* means it was read from VaM 1.22's builder code and not seen in a sample. *Unknown* means the code calls something that wasn't traced.

| Value in the source file | Written to the package | Recorded | Evidence |
| --- | --- | --- | --- |
| `Custom/Atom/Person/Textures/Alice/skin_D.png`, included | `SELF:/Custom/Atom/Person/Textures/Alice/skin_D.png` | nothing | seen |
| the same, not included, file exists | unchanged | issue `FIXABLE: References local file not included in package` | code |
| the same, not included, file missing | unchanged | issue `BROKEN: References local file not included in package. File is missing` | code |
| `./Textures/skin_D.png`, or a bare `skin_D.png` (no `/`): relative to the file's own folder | unchanged, even when included | when the resolved file isn't included: `FIXABLE: References local relative file <path> not included in package`, or `BROKEN: ... not included in package. File is missing` | seen (unchanged); code (issues) |
| `Alice.Sample.4:/Custom/Atom/Person/Textures/Alice/skin_D.png` (an earlier version of the package being built), included | `SELF:/Custom/Atom/Person/Textures/Alice/skin_D.png` | nothing | seen (prep folder) |
| the same with any other version suffix (`Alice.Sample.latest:/`, `Alice.Sample.min2:/`): only `Creator.Package` is compared, case-sensitively | `SELF:/...` when included | nothing | code |
| an earlier version of the package being built, not included | unchanged | `FIXABLE: References older version of this package, but file not included in new one`, or `BROKEN: References older version of same package, but file not included and file is missing` | code |
| `C:/Users/alice/skin_D.png`: anything with `:/` whose part before `:/` has fewer than three dot-separated parts | unchanged | `BROKEN: References file outside of install directory` | code |
| `"receiverTargetName" : "clothing:Custom/Clothing/Female/Alice/Top/Top.vam"`, included | `"clothing:SELF:/Custom/Clothing/Female/Alice/Top/Top.vam"` | nothing | code |
| `"receiverTargetName" : "toggle:Custom/Clothing/Female/Alice/Top/Top.vam"`, included | `"toggle:SELF:/Custom/Clothing/Female/Alice/Top/Top.vam"` | nothing | code |
| `"receiverTargetName" : "hair:Alice.Sample.4:/Custom/Hair/Female/Alice/Short/Short.vam"` (an earlier version of the package being built), included | `"hair:SELF:/Custom/Hair/Female/Alice/Short/Short.vam"` | nothing; when not included, the older-version issue above | code |
| `"receiverTargetName" : "hair:Bob.Hair.3:/Custom/Hair/Female/Bob/Short/Short.vam"` | unchanged, whatever the option | dependency `Bob.Hair.3` (missing when not installed) | code |
| `"id" : "Alice:Short Hair"`, equal to the `uid` of an included `.vam` | `"id" : "SELF:/Custom/Hair/Female/Alice/Short Hair/Short Hair.vam"` | nothing | code |
| `"presetName" : "Alice.Sample.3:Evening"` (any version of the package being built) | `"presetName" : "SELF:Evening"` | nothing | code |
| `"presetName" : "Bob.Looks.2:Evening"`, option Latest | `"presetName" : "Bob.Looks.latest:Evening"` | dependency `Bob.Looks.latest` | code |

**References to other packages.** The source form, the option that applies and what is installed decide the result. The examples use `Bob.Hair`, written as `Bob.Hair.<form>:/Custom/Hair/Female/Bob/Short/Short.vam`. Each cell gives the form written to the package; the dependency key is that same form. When `Bob.Hair` isn't installed at all, VaM also records `BROKEN: Missing package that is referenced` and marks the dependency missing. The same rules apply to `presetName` (`Bob.Looks.2:Evening`).

| Source form | Installed | Latest | Minimum | Exact | Evidence |
| --- | --- | --- | --- | --- | --- |
| `.3` | version 3 | `.latest` | `.min3` | `.3` | seen (Latest, Exact); code (Minimum) |
| `.3` | only version 5 | `.latest` | `.min5` | `.3` (the licence recorded is version 5's, with no issue) | code |
| `.3` | none | `.latest` | `.min3` | `.3` | code |
| `.latest` | any version | `.latest` | `.minlatest` (a VaM bug) | `.latest` | code |
| `.latest` | none | `.latest` | `.minlatest` | `.latest` | code |
| `.min3` | version 3 or newer | `.latest` | `.minmin3` (a VaM bug) | `.min3` | code |
| `.min3` | only older versions | `.latest` | `.minmin3` or `.min<newest>`, depending on VaM's closest-version lookup | `.min3` | unknown |
| `.min3` | none | `.latest` | `.minmin3` | `.min3` | code |

- **Which option applies.** Each reference to another package follows one of two options. The **script option** (default **Exact**) applies when the referenced package has a `Custom/Scripts` folder. VaM checks that exact version if it is installed, or else the newest installed version. The **standard option** (default **Latest**) applies otherwise, and always to a package that isn't installed, since VaM can't see its scripts. The choice depends on the package, not on the reference, so a clothing reference to a package that also ships a plugin stays exact. *Guess, not checked:* that may be why one sample scene kept an exact clothing reference while its other non-plugin references became `.latest`. The referenced package wasn't opened to confirm it.
- **Hair and clothing by uid.** If a line holds no reference but is `"id" : "<value>"`, and `<value>` equals the `uid` of an included `.vam` (for example `Alice:Short Hair`), VaM writes `"id" : "SELF:/Custom/Hair/Female/Alice/Short Hair/Short Hair.vam"`. The match is exact, so `internalId` and storable ids such as `Alice:Short HairSim` stay as they are. Path-style ids are references like any other: `"id" : "Custom/Hair/Female/Alice/Short Hair/Short Hair.vam"` becomes `SELF:/...` when included, and `"id" : "Bob.Hair.3:/..."` follows the option.
- **Presets by name.** If a line holds no reference and no uid match, and is `"presetName" : "<package>:<name>"`, the part before the first `:` is checked. Any version of the package being built (`Alice.Sample.3:Evening`, also `.latest` or `.minN`; only `Creator.Package` is compared) becomes `SELF:Evening`. Another package follows the option and is recorded as a dependency: under Latest, `Bob.Looks.2:Evening` becomes `Bob.Looks.latest:Evening` (from code).
- **Morphs.** A local morph's `"uid" : "Custom/Atom/Person/Morphs/female/Alice/Smile.vmi"` becomes `SELF:/...` when the morph is included. Built-in morph uids and the `name` field are never touched.
- **Plugins.** `"plugin#0" : "Custom/Scripts/Alice/Tool.cs"` becomes `SELF:/...` when included. A plugin in another package keeps its exact version under the default script option, for example `"plugin#0" : "Bob.Tools.13:/Custom/Scripts/Bob/Tool.cslist"`, and is recorded as dependency `Bob.Tools.13`.
- **Textures** in skin and appearance presets and scenes (`faceDiffuseUrl`, `torsoNormalUrl`, decal and image `url`, sub-scene `storePath`) follow the table. Clothing and hair settings in `.vaj` and `.vap` usually use `./`-relative texture paths (`customTexture_MainTex : "./Textures/top_D.jpg"`), and those are left as they are.
- **Case and slashes.** These come from reading VaM's code; the samples have no such case.
  - A path is compared with the list of included files as an exact string: forward slashes, relative to the VaM folder, in the case the file has on disk. A reference whose case differs isn't matched. It stays a local path and is reported as `FIXABLE` (Windows finds the file anyway).
  - A path written with backslashes has no `/`, so VaM treats it as relative to the file's folder.
  - The comparison with the name of the package being built is case-sensitive.
- **Text format.** A rewritten file is written back line by line with CRLF line endings, a final CRLF, UTF-8 with no BOM (a BOM in the source is dropped), and the source's modified date. The rest of the text is unchanged: the user's skin preset, with its references to an earlier version of its own package changed to `SELF:/` and its line endings changed, matched VaM's prep-folder copy byte for byte. Copied files (`.vam` included, which stay LF) are unchanged.

**The zip**

- **Entries.** The zip has one entry for every file in the prep folder, starting with `meta.json`, then the content in file-system order. There are no folder entries, and names carry the UTF-8 flag.
- **Compression.** Every entry uses Deflate. Files whose extension matches `mp3 ogg wav jpg jpeg png gif tif tiff avi mp4 assetbundle scene vac zip` (any case) use level 0, so the compressed size is slightly larger than the file. Everything else uses level 9.
- **Dates.** Each entry's date is the file's modified date. Content therefore keeps the dates of its source files, and `meta.json` carries the build time.
- **Prep folder.** For two of the samples, the prep folder holds exactly what the zip holds, byte for byte.

**meta.json**

VaM's JSON writer formats it: `{ ` on the first line, 3-space indent, `"key" : "value", ` with a space before each line break, LF line endings, no BOM and no final newline. Every value is a string (`"false"`, not `false`). The fields, in this order: An empty object or array is written over two lines: the opening `{ ` or `[ `, a line break, then the closing bracket at the field's indent, for example `"dependencies" : { ` followed by `   }, `.

| Field | Value |
| --- | --- |
| `licenseType` | One of `FC`, `CC BY`, `CC BY-SA`, `CC BY-ND`, `CC BY-NC`, `CC BY-NC-SA`, `CC BY-NC-ND`, `PC`, `PC EA`, `Questionable`. VaM's descriptions: FC free content, credit not required; CC licences as their names; PC paid content, may not be distributed or built upon; PC EA paid early access until a date, then the secondary licence; Questionable "should not distribute". Found as string literals in VaM 1.22's `VaM_Data\Managed\Assembly-CSharp.dll`, next to the builder's other strings. |
| `EAEndYear`, `EAEndMonth`, `EAEndDay`, `secondaryLicenseType` | Only for `PC EA`, written right after `licenseType`. Years `"2020"`…`"2030"`, months `"Jan"`…`"Dec"`, the day as a number string, and the secondary licence as a licence type. |
| `creatorName`, `packageName` | The fixed names. They match the file name when VaM writes the package. One sample had been renamed afterwards, so its `meta.json` names differ from its file name. |
| `standardReferenceVersionOption` | `"Latest"` (default, shown as "Latest (Recommended)"), `"Minimum"` or `"Exact"`. |
| `scriptReferenceVersionOption` | `"Exact"` (default, shown as "Exact (Recommended)"), `"Minimum"` (shown as "MinVersion") or `"Latest"`. |
| `description`, `credits`, `instructions`, `promotionalLink` | Free text, `""` when empty. |
| `programVersion` | The VaM version that built it, for example `"1.22.0.8"`. |
| `contentList` | The content items as the user added them, not the expanded file list. These are files and folders, relative to the VaM folder, with forward slashes and no trailing slash, in the order added, each companion right after its file. A folder and a file inside it can both be listed. |
| `dependencies` | Keyed by the package reference as written after the rewrite (`Bob.Hair.latest`, `Bob.Tools.13`), in the order first met. Keys are compared as exact strings, so one package can appear under two keys: a trigger target keeps `Bob.Hair.3` while a normal reference to the same package becomes `Bob.Hair.latest`. Each value is `{ "licenseType" : "<that package's licence>", "dependencies" : { … } }`. The nested object holds that package's own `meta.json` dependencies, recursively, keyed as that package wrote them. Inside one top-level dependency's subtree, a package that was already met isn't repeated (this guards against cycles), but the same package can appear again under another top-level dependency (from code). A package that isn't installed gets `{ "missing" : "true", "licenseType" : "MISSING", "dependencies" : { } }`. Empty: `{ }`. |
| `customOptions` | `{ "preloadMorphs" : "false" }` (`"true"` when ticked). It was the only option seen. |
| `hadReferenceIssues` | `"true"` when any reference issue was left at finalize. |
| `referenceIssues` | One `{ "reference" : "<value>", "issue" : "<FIXABLE: … or BROKEN: …>" }` per issue left, otherwise `[ ]`. |

Before zipping, VaM warns, without blocking, when a dependency is `PC`, `PC EA` or `Questionable`, and when a `PC` or `PC EA` package depends on an `NC` package.

**What VaM leaves behind.** `AddonPackagesBuilder\` gets one folder per built version, `Creator.Package.N.var\`, holding `meta.json` and the processed files. VaM never removes these folders, so every earlier version's folder stays. One empty version folder was found, probably from a prep that was abandoned. The `.depend.txt` file, if written, stays in AddonPackages; none were found in the user's AddonPackages.

**What this means for Var Manager (D17-3, D17-4)**

- **Options.** By default VaM writes references to other packages as `.latest`, except for packages with scripts. A scene saved against `Bob.Hair.3` ships as `Bob.Hair.latest`. Var Manager offers the same two options with the same defaults.
- **Version.** VaM's version number ignores the archive and versions that aren't loaded, and its zip step overwrites a file of the same name. Var Manager's next version is above every version of `Creator.Package` it can find, and it never overwrites a file (D17-4). It looks in:
  - AddonPackages;
  - the archive, including `_reuploads`;
  - the Keep folder;
  - the inbox;
  - the To be deleted folder;
  - the project's last build version (D17-2).
- **Parsing.** The rewrite is line-based. A minified or hand-edited file, with several values on a line or a value split across lines, would be rewritten only partly by VaM. Var Manager may parse the JSON instead, as long as the strings it writes are the same as VaM's.
- **Two keys for one package.** A dependency key is the reference as written, so a package can be listed twice: a trigger keeps `Bob.Hair.3` while a normal reference becomes `Bob.Hair.latest`. VaM does that; Var Manager keeps both keys too, so its output matches.
- **Diff test (D17-3, used again in D17-4).**
  - **Where the samples are.** The test reads the samples from the folder in the environment variable `VM_TEST_VARS`, default `<repo>\test vars`, sub-folder `builder samples`, and skips cleanly when the folder is absent.
  - **Rebuild.** VaM strips `SELF:/` before it checks a value, so unpacking a sample into a scratch VaM-like folder gives usable sources. Each sample is rebuilt with its own `contentList` and options.
  - **Stub catalogue.** The rewriter gets a stub catalogue of the referenced packages instead of a real library, built from the sample's own `meta.json` dependencies. For each package it holds:
    - the id;
    - the version: the number in an exact key, or any version for a `.latest` key;
    - whether it has scripts: true when the key stayed exact even though the standard option is Latest;
    - the licence: the dependency's `licenseType`.

    A dependency marked missing is left out of the catalogue. A package that isn't installed has no known scripts, so it gets the standard option, as in VaM.
  - **What is compared.** The test compares the entry names, the reference strings in the JSON, the dependency keys and the `meta.json` fields, as parsed content. It doesn't compare zip bytes, entry order or line endings. The references are expected to match VaM's for every sample, given that catalogue. Nested dependencies can't be checked, because the catalogue doesn't know the dependencies' own dependencies.

**Decisions for D17-3** (coordinator, on D17-1's open questions)

1. **Case and slash mismatches.** A reference whose case or slashes don't match the file on disk is left as written. The check list shows a warning with a **Fix** action that rewrites it to the file's real path. Var Manager never rewrites it silently.
2. **Minimum and `.latest`.** Under Minimum, a `.latest` source becomes `.min<newest installed version>`, and a `.minN` source stays `.minN`. Var Manager doesn't copy VaM's `.minlatest` and `.minmin3`.
3. **No `.depend.txt`** is written.
4. **Text format.** Rewritten files use CRLF line endings and keep the source's modified date, like VaM. The diff test compares parsed content, not line endings.

**As built (D17-3)**

- **Where.** `Core/Builder/BuildRewriter.cs` is the rewrite as pure logic. It takes the included files, their text, the creator and package name, the two options, the installed packages and the project's fixes. It returns each rewritten `.json`, `.vap` and `.vaj` text, the dependencies and the issues. `Core/Builder/BuildChecker.cs` runs it on a project from disk. Nothing is written: D17-4 builds.
- **Text.** The rewriter works line by line on the text, as VaM does, and only the first `"key" : "value"` with a listed extension on a line is rewritten. On a minified line, the later references stay as they are (tested). The output is the lines joined with CRLF, with a final CRLF. `BuildText.Decode` drops a BOM and `BuildText.Encode` writes UTF-8 without one. Keeping the modified date is D17-4's job. Values are the raw JSON text, so a backslash is seen as written (`\\`).
- **Where Var Manager differs from VaM.**
  - **`SELF:/`.** Var Manager removes `SELF:/` only from the value it checks. VaM removes it from the whole line, which would break a `SELF:/` value without a listed extension.
  - **Version options.** Decision 2: Var Manager never writes `.minlatest` or `.minmin`. Under Minimum, a `.latest` reference to a package that isn't installed stays `.latest`.
  - **Case and slashes.** Decision 1: a mismatch is a warning, `CaseMismatch`, for VaM-relative paths, relative paths and paths in an earlier version of the package being built alike. **Fix** stores the real path in the project's `referenceFixes`, and the rewrite uses that path instead, so an included file becomes `SELF:/`. A relative path whose case differs is fixed to the file's VaM-relative path. A stored fix shows in the check list as fixed, with **Undo fix**, which removes it and checks again. **Add it** is never offered for a file that is already in the package.
  - **`../` paths.** A value starting with `../` is read relative to the file's folder, like `./`, and resolved from there. It stays as written, even when the file it names is included. The only exception is a path that climbs above the VaM folder: the `..` is dropped, so the path stays inside it, as `ProjectFiles.Normalize` does.
  - **Drive paths with backslashes.** VaM's test for "outside the install directory" looks for `:/`. Var Manager also reports a value starting with a drive letter, a colon and a backslash (`C:\\Users\\…` in the JSON text) as `BROKEN: References file outside of install directory`. VaM would read it as a relative path and report it as a missing file. Either way the reference is broken; this message says why.
- **Installed packages.** The catalogue is the readable packages in AddonPackages, from the index. A package has scripts when its security scan found code under `Custom/Scripts/`. A record from before that scan counts as having none.
- **Dependencies.** Each dependency has a status:
  - `Installed`: the reference resolves;
  - `OtherVersion`: an exact or `.minN` version isn't installed, but another version is;
  - `Missing`: no version is installed.

  The licence is that of the version the reference resolves to, else of the newest installed version, else `MISSING`. A missing package is also a `BROKEN: Missing package that is referenced` issue, for meta.json. The check list shows that package under Dependencies, not again as an issue.
- **Issues.** VaM's issue texts are used word for word. Each issue lists every included file that uses the reference. An issue offers **Add it** when the file exists under Custom or Saves. Add it adds the file with its companions: the `.jpg` of a `.json`, `.vap` or `.vam`, the `.vaj` and `.vab` of a `.vam`, and the `.vmb` of a `.vmi`.
- **Project fields** (additive; schema 1 is unchanged): `standardReferenceOption` (default `Latest`), `scriptReferenceOption` (default `Exact`) and `referenceFixes`. An older project reads with VaM's defaults.
- **Diff test** (`BuilderSampleDiffTests`). The test strips `SELF:/` from each sample's JSON before the rewrite, so the rewriter has to put every one back. It then compares each string value of the parsed JSON, the top-level dependency keys and the `referenceIssues` texts with the sample's own. All six samples match: 50 JSON files and 195 references in all, 4 dependency keys, and no issues, as VaM recorded. The samples show local references becoming `SELF:/` and the rewrite being idempotent. They don't exercise the version options: every package reference in them is already in its final form, and `.latest` and exact references come out unchanged. The Latest, Minimum and Exact transforms are covered by the version-grid unit tests (`BuildRewriterTests`) instead. A synthetic package checks that the comparison runs, and a second one checks that it catches a wrong reference. Both run without the samples.

**As built (D17-4)**

- **Where.** `Core/Builder/PackageBuild.cs` writes a package (`PackageWriter`), its meta.json (`VamJson`, VaM's layout) and the build record; `Core/Builder/PackageBuildService.cs` finds the next version, builds into the staging folder and stages the move; `Core/Builder/LooseCleanup.cs` plans and stages the cleanup of loose originals.
- **Version.** One above every version of `Creator.Package` found, case-insensitively: the index (AddonPackages, archive, inbox, Keep), the same folders on disk at build time (AddonPackages, the archive and Keep recursively, so `_reuploads` too; the inbox's top level), the To be deleted folder, the staging folder, the files Pending reads or writes, the project's last build version and every build it recorded. A version taken by a build that was then removed from Pending stays taken; VaM doesn't mind gaps.
- **The package.**
  - The files are the project resolved now (D17-2), without `.fav` files. A `.json`, `.vap` or `.vaj` whose references the rewrite changes goes in rewritten (CRLF, UTF-8 without BOM); every other file, including a JSON file the rewrite leaves as it is, goes in byte for byte.
  - Entries: `meta.json` first, then the files in path order (ordinal; VaM adds them in the order the file system lists each folder, so the entry order can differ from a VaM-built package while the content is the same), with forward slashes, the UTF-8 flag where needed, and each source's modified date (clamped to the zip range). The extensions VaM stores at level 0 are stored uncompressed (.NET has no deflate level 0); everything else uses the smallest size.
  - `meta.json` follows the field table above, in its order: `programVersion` is `1.22.0.8`, what VaM 1.22's own Package Builder wrote in the newest samples (the others say `1.20.77.9`). `contentList` lists each included folder, or its included files when parts of it are left out, then each included file. `customOptions.preloadMorphs` is `"false"` (the form has no option for it yet). The nested dependencies come from the index: each installed package's own meta.json dependency keys, resolved like a top-level key, recursively, with VaM's guard (a key met already in that top-level subtree isn't repeated) and the missing form for a package that isn't installed. `referenceIssues` holds the check's issues left, in VaM's words; a case or slash mismatch is written as VaM would see it, `FIXABLE: References local file not included in package`.
  - **PC EA** isn't built yet: it needs an end date and a secondary licence, which the form doesn't have. Build says so (decision, D17-4).
- **Problems.** Build runs the check again. Broken references, missing packages and unreadable files stop it until the user confirms (**Build anyway**); warnings (a local file left out, a case mismatch) don't. The licence warnings VaM gives before it zips (a PC, PC EA or Questionable dependency; an NC dependency of a PC or PC EA package) are shown and put on the Pending entry; they don't stop a build.
- **Verify, then stage.** The zip is written to `VarManagerData\BuilderStaging\Creator.Package.N.var.building`, then opened again: it must hold a meta.json that parses and names the package, and exactly the files written, each with the SHA-256 recorded while writing. Only then does it get its final name (never over an existing file); a package that fails is removed. Build then stages one Pending entry, **Build package › Build Creator.Package.N**: a move from the staging folder into the top of AddonPackages. It is refused when AddonPackages already has that file or Pending already puts one there, and the move itself never overwrites (`FileOps`). Apply logs the move in `actions.jsonl` (source, destination, SHA-256, entry title), as every move. Nothing is written to `AddonPackagesBuilder`. A staged package that no Pending entry uses any more (removed from Pending) is deleted from the staging folder at the next build; it is Var Manager's own file.
- **Build record** (with the project, additive: `builds`, oldest first; an older project reads with none; only the newest three keep their file list, meta.json and messages, older ones keep version, time, file name, size and SHA-256, and since D17-6 the lines of files no newer build lists, and are marked `trimmed`): version, time, file name, SHA-256 and size of the package, the meta.json text, the reference issues and licence warnings, and each file's VaM-relative path, size, modified time (UTC) and SHA-256 at build time, with the SHA-256 of its copy in the package (different only for a rewritten file). `lastBuildVersion` and `lastBuilt` are set from it.
- **Changed files.** Compared with the newest build that is in AddonPackages or waiting in Pending (the last build when none is), so a build removed from Pending doesn't hide changes since the installed one: a file included now and not then is added, one then and not now is removed (unticked or gone), and for the others size decides first; the same size and modified time count as unchanged without hashing; the same size with another time is hashed and compared with the recorded SHA-256.
- **Where a build is.** In AddonPackages when the file is at its top with the recorded size and SHA-256 (or the index lists it in a subfolder of AddonPackages with them; the hash recorded at build time stands in while the moved file keeps its size and date, otherwise the file is hashed once per size and date), waiting in Pending when a Pending entry reads it from the staging folder, else neither; the project list and the editor then show "(not installed)".
- **Cleanup of loose originals** (decision, D17-4). Nothing in the app archived loose files before, so the cleanup follows the hard rules for packages:
  - Loose files go to the archive, never deleted: under the creator's archive folder (an existing one whatever its case), in `_loose\<Creator.Package.N>\`, at the path they had in the VaM folder. For example `Saves\scene\Alice\Beach.jpg` built into `Alice.Beach.3` goes to `<archive>\Alice\_loose\Alice.Beach.3\Saves\scene\Alice\Beach.jpg`. The library scan only reads `.var` files, so these aren't listed as packages.
  - Offered once the build is in AddonPackages. Each entry of the installed package that the build put there and that is under Custom or Saves (never meta.json or a `.var`) is looked up in the VaM folder and compared with the entry itself: **identical** when the loose file has the same size and SHA-256 as the entry; **rewritten** when the package holds it with rewritten references and the loose file still has the size and SHA-256 the build read; otherwise **changed**, left alone. A file no longer there is skipped.
  - By default only identical files are archived. Rewritten files (scenes and presets whose references became `SELF:/`) can't be byte-identical; a box archives them too, off by default. A file whose companion stays loose (the same folder and name with another extension: a scene's thumbnail, an item's `.vaj` and `.vab`, a morph's `.vmb`) stays with it, and so does every loose file of the build that a JSON, `.vap`, `.vaj` or `.vam` file staying loose names by plain path (repeated until nothing more stays), so a kept scene keeps its textures. Loose scenes outside the package aren't checked; the card says that they lose the files archived.
  - Each file is its own Pending entry, grouped as **Archive loose originals · Creator.Package.N**: a move into the archive (a verified copy, then the source removed, across drives). Each step carries the loose file's SHA-256 from the comparison, so Apply skips a file changed since. When an identical file is already at the destination, the loose file is deleted against it instead (checked by SHA-256 on Apply); a different file there is never overwritten, and that loose file stays. A file already queued for cleanup isn't queued twice.
  - The project still contains the files it cleaned up: the next build reads them from the archive (D17-6, below). Undoing the Apply (D18-1) copies them back from the archive, as does **Put the files back**.
  - Moving or deleting a loose file in Custom or Saves needs VaM closed, like AddonPackages (hard rule 5); Apply says so and can be overridden.
- **Not done here:** PC EA's end date and secondary licence, and a `preloadMorphs` option.

**As built (D17-6): the next version after a cleanup**

- **Where a project file is.** `Core/Builder/LooseArchive.cs` answers this for everything that reads project files: the included list and its counts, the picker and its search, the offer of local files, the check and its rewrite, the changed files, the build and the cleanup. In order:
  1. the loose file in Custom or Saves, always first;
  2. the archived original: a file at the same path in one of the archive's `<Creator>\_loose\<Creator.Package.N>\` folders, when its size and SHA-256 match a line of this project's build records. Every version's folder is searched, under every creator the project or its builds name, because files may have been cleaned up after different versions. The newest recorded build of a file decides which content is the right one. Hashes are cached by path, size and time, and the archive is only read;
  3. otherwise it is **not found**, with the reason: no copy in the archive, a copy that is another file, or an archive that can't be reached.
- **Every recorded file is accounted for.** After the folders are listed, each included file a build recorded must be found or named as not found. One that was loose a moment earlier and isn't listed was moved in between, so the project is resolved once more; if it still isn't listed (it is hidden, for example), it is named. Build and Apply never run together: an Apply waits for a running build until the built package is staged (so it takes that along), and Build refuses while Pending applies (`PackageBuildService.TryHold`, kept around `Build` and `Stage`). Staging anything else during an Apply is safe: the queue changes and saves its list under a lock. When an Apply can't save pending.json afterwards, or the app can't note what it did, the Pending screen says so; what was applied is still recorded and the library refreshed.
- **Put back, then removed.** A file copied out of the archive (**Put the files back**, or the undo of a cleanup) is noted with the project (`putBack`, additive, absent when empty) when the Apply is done. While it is noted and no longer in Custom or Saves, the user removed or renamed it, so the archived copy isn't used silently: the file list and the changes show it as removed after it was put back, and the build asks: **Use the archived copy** or **Build without it**. The note goes away when the file is cleaned up again, when the put back is undone, when a build with the archived copy is applied, and when the user ticks the file by name.
- **Builds trimmed by 0.9.13** lost their whole file list. Files in such a build's `_loose` folder that no build record names can't be verified, so they aren't used: they are listed as not found, with the folder to copy them from, and the build asks. While the archive is out of reach (a drive that is off) that folder can't be listed, so the build doesn't ask about those files.
- **A ticked folder** has no per-file list, so the files it held come from the build records: a recorded file under an included folder is part of the project unless it is excluded. A file taken out stays out.
- **The package's own copy isn't used.** A rewritten scene isn't the original any more, and a file the user deleted would return without a word. Build asks instead.
- **Build.** Files not found stop the build before anything is written: they are listed with the reason, and the user picks **Build without them** or **Cancel**. The answers are recorded with the build (`leftOut`, and `fromArchive` for archived copies chosen; additive, absent when empty) and count once that version reaches AddonPackages (`applied`); a build discarded in Pending answered nothing. After that, a file that only came from a ticked folder, or a ticked folder that is gone, isn't asked about again, unless the archive is out of reach; a file ticked itself is. If nothing is found at all, the build fails and says so. An archived file is hashed again while it is written; a mismatch fails the build.
- **Changed files.** An archived file counts as unchanged; one that isn't found shows as **Not found**, not as removed.
- **Check.** An archived file of the project is included, so links to it become `SELF:/`. A link to an archived file that was taken out of the project is a warning, "kept in the archive, not in this project", with **Add it**; the build message names it too. A file found nowhere is a broken link, as before.
- **Checking the archived files** (SHA-256) shows how far it is, with **Cancel**, under whichever tab is open: for the file tree, the offer of local files, the check, the changes and the build. A hash is kept while the file's path, size and date stay the same, for as long as the app runs. It isn't saved: `assethashes.json` is keyed by package, and `index.json` holds packages only.
- **Put the files back** stages one Pending entry per file under **Put loose files back · Creator.Package**: a copy from the archive to its path in the VaM folder, with the expected SHA-256, never over an existing file. Undo deletes the loose copy against the archive. It needs VaM closed, like the cleanup: a copy out of the archive into Custom or Saves is now blocked while VaM runs. Until the next cleanup VaM sees the content twice, and the screen says so.
- **Cleaning up again.** A loose file identical to an archived copy from any version of the package, under any creator name the project was built with, is deleted against that copy; only changed files go into the new version's `_loose` folder.

**Evidence.**
- **Seen in the samples and prep folders:**
  - local texture, morph, image and sub-scene paths becoming `SELF:/`;
  - `./` paths left as they are;
  - references to non-script packages becoming `.latest` under Latest, and plugin packages kept exact;
  - an earlier version of the package being built becoming `SELF:/` (prep folder);
  - `internalId`, built-in morphs, atom names and trigger atoms left alone;
  - `meta.json` for the non-PC-EA licences, including the empty `{ }` and `[ ]` layout;
  - the zip's compression levels and dates;
  - the prep folder layout;
  - CRLF line endings and kept modified dates.
- **From VaM 1.22's code:** everything else, including every *code* and *unknown* row above, the PC EA fields, the issue texts, version numbering and `.depend.txt`.
- **VaM versions.** The scene sample was built with VaM 1.20.77.9, the other samples with 1.20 or 1.22. Nothing in them contradicts the 1.22 code.

## VaM plugin (later phase)

The character workspace inside VaM. It reads the desktop app's index and never modifies a `.var`.

### 1. Look browser

- A thumbnail grid of looks from the index, using the preset `.jpg`, or the scene `.jpg` when there is no preset.
- Each tile shows: creator · package · version; preset badge (shipped / generated / none); dependency badge (OK / N missing); breast and glute physics badges (default / N changed).
- Search by creator and name. Filters: tags, favorites, collections, no preset, missing dependencies, modified physics. Packages added since the last index show as a count, with a notice to press Refresh in Var Manager.
- You can favorite or tag a look from inside VaM. The change goes to the desktop app through the shared folder.

### 2. Actions per look

Apply to the selected Person atom · add as a new Person atom · open the original scene · generate presets.

### 3. Preset generation

- Per look: a picker lists the Person atoms in the package's scene(s), and you tick which ones to extract.
- Bulk: one pass over every look with no preset. It extracts every Person atom, then shows a review list where you delete the presets you don't want.
- Output: `.vap` + `.jpg` under `Custom/Atom/Person/Appearance/<Creator>/<Package>/`, named `<Scene>_<AtomName>`.
- Method: transform the scene JSON directly. `SELF:/…` references are rewritten to `<Creator>.<Package>.<version>:/…`.
- Looks that already have a preset are skipped, unless you force it.

### 4. Breast and glute physics

- VaM keeps breast physics and glute physics as their own preset types, separate from appearance.
- Reads `BreastControl`, `GluteControl` and the soft-body physics storables. Defaults come from a live Person atom in VaM.
- Scenes normally leave out parameters at their default value; presets write all values. Both paths compare each value against its default.
- Diff view per look: parameter · default · the look's value.
- When physics are modified, preset generation also writes Breast Physics and Glute Physics presets next to the `.vap`.
- The appearance preset also carries the breast or glute physics the look changes from the defaults, area by area, so applying it gives the look's physics. Physics at their defaults stay out of it, so applying a look doesn't reset physics the user set. (User decision.)

### 5. Dependency status per look

- Lists dependencies, installed or missing.
- "Fetch missing" takes what it can from the archive, through the desktop app's queue, and hands the rest to VaM's Hub downloader.
- "Strip" and "De-bloat" queue the look for the desktop app.

### 6. Assets

- The installed hair and clothing items from the desktop app's Assets catalog, in a panel of their own: search by name, creator, package or tag; hair or clothing; female or male; items bundled in looks only on request. Each tile is labelled Hair or Clothing, with "(bundled)" for an item bundled in a look.
- Put an item on the selected Person, or take it off, the way VaM's own hair and clothing menus do.

## Out of scope for MVP

- Managing morphs and skin textures as separate assets. (Hair and clothing came later: "Assets" above.)
- Lazy or on-demand package loading in the style of var_browser. That needs BepInEx.
- Browsing the Hub for new looks.

## Constraints

- **Plugin sandbox:** VaM's restricted file API, older C#. Shared code follows the rules in `CLAUDE.md`.
- **Files in use:** desktop operations on AddonPackages require VaM to be closed, or a package rescan in VaM afterwards.
- **Edits don't carry over:** a new package version arrives without your strip or de-bloat. The log makes redoing it a one-click job.

## Verify during build (needs the user in VaM)

- [x] Whether the Package Manager has a per-package option to ignore missing-dependency errors that also removes the package from the startup error report. If it doesn't, stripping `meta.json` is the only route. (Before D11; checked in D11-0.)
- [x] Whether a sandboxed plugin can open VaM's Hub downloader with a given list of packages. Fallback: the plugin shows the list. (Plugin phase; checked in P6-3.)
- [x] The preset JSON transform against presets VaM saves itself, on 10–20 looks, including physics. (Plugin phase; checked in P4-2.)
- [x] De-bloated looks load identically in VaM, on 5 real looks. (D12; checked on 3 looks in D12-5, user decision.)

## Prior art

- [VarLens](https://pypi.org/project/varlens-tui/): an open-source terminal tool with an orphan finder, a missing-package report and an SQLite scan cache.
- [VAM Dependency Bridge](https://github.com/hasback-code/vambridge): copies missing `.var` files from a master archive into AddonPackages.
