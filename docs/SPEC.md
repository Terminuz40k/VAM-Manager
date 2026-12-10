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

- Browse all packages or only looks, with thumbnails and search by creator and name. Filters: location, missing dependencies, no preset, disabled, unused.
- Favorites, ratings, tags and custom collections are stored in the app's own data files, keyed by `Creator.Package` so they survive version updates.
- **Notes** (D16-2): a free-text note per package ("skin normal map missing, otherwise fine"), in `user.json` keyed by `Creator.Package` (`note`), so it survives rescans, new versions, archiving and moves. A note can be kept to one version (`versionNotes`, by version number); that version shows its own note instead. Applied at once, never through Pending. Search matches note text, and a "Has note" filter lists packages with one. The plugin index carries each look's note, and the plugin shows it in the look detail.

### 3. Archive tracking

- Layout: one folder per creator, `D:\VAM backup\<Creator>\`. The creator comes from the filename and is matched case-insensitively.
- Status per package: installed only, archived only, both, or both but different (hash mismatch).
- Keeps every version of every package; old versions only ever leave AddonPackages, never the archive.
- **Re-uploads:** a file with the same name as an archived one but different contents (a silent re-upload by the creator) is kept too, under `<Creator>\_reuploads\<yyyy-MM-dd>\` with its original filename. The main creator folder keeps the first copy. Identical files (same hash) are never stored twice.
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

### 6. Unused packages, old versions and duplicates

- **Unused:** packages that aren't looks and that no enabled package, or scene or preset of your own in `Saves` and `Custom`, depends on.
- **Old versions:** lower versions of a package where nothing pins that exact version. `.latest` and `.minN` references resolve to the newest version.
- **Duplicates:** the same `Creator.Package.Version` present more than once in AddonPackages, for example in two subfolders.
  - The copy kept is the one in the deepest folder: packages you sorted into subfolders are the ones you chose to keep, while new downloads land at the top of AddonPackages. When two or more copies share the deepest folder level, you pick the one to keep; nothing is removed from that group until you do. You can also keep any other copy instead.
- Action for all three: archive, or remove the extras, in bulk after reviewing the list. An extra with an identical archive copy is deleted against it; any other extra moves to the To be deleted folder.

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

- Hashes every asset file in the look `.var` (`.vam`, `.vab`, `.vaj`, `.vmi`/`.vmb`, textures) and finds byte-identical files in other installed packages. Matching by hash, not by path, catches renamed or moved copies.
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
- **Same name:** morphs are grouped by display name, case-insensitively, per figure (the folder after `Custom/Atom/Person/Morphs`: female, male, …), because VaM lists morphs per figure. Each copy is compared by SHA-256 of all its files: byte-identical copies share one content; otherwise the group has several contents.
- **Same shape, other name:** copies whose shape file (the `.vmb`, or the `.dsf`) is byte-identical but whose display names differ.
- **Hashing:** a file is hashed only when another copy has the same name or a shape file of the same size. Hashes go to the de-bloat cache (`assethashes.json`), keyed by package path + size + mtime. Reading and hashing run off the UI thread, with progress and Cancel.
- **Original pack** (the copy to keep), per content: the package other installed packages depend on most (direct dependencies, by package id); then the one whose creator matches the creator folder in the morph's path (`Morphs/female/<Creator>/…`); then a package that isn't a look; then the oldest file; then by name. The rule is shown on the screen.
- **Startup load:** every installed package with morphs, those with preload morphs on first, ranked by how many morphs they load at startup, then by their size.
- **Send to de-bloat** stages, through the existing de-bloat flow (D12) and the Pending screen, the packages that hold a byte-identical copy of an original in another package. A package that is the original of any morph in the report (by name, or of a same-shape group) is never sent, and neither is a package other installed packages depend on; the summary says how many were left out for that reason. Every de-bloat path (Looks, Library, the plugin and this report) follows one rule, so two de-bloats never undo each other: a package that a de-bloat already in the queue points at (a repointed reference or an added dependency) is held back and the notice says so, and a new de-bloat never points at a package sent at the same time or already queued for de-bloat. De-bloat removes every bundled item of a package that has an identical original installed, not only the morph.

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
- **Never touched:** values without one of those extensions. These include built-in hair and clothing names, built-in morph names, atom names (`"receiverAtom" : "Person#2"`), storable ids and `internalId` (`"Alice:Short Hair"`).
- **Trigger targets** (VaM 1.22). When the key is `receiverTargetName` and the value starts with `toggle:`, `hair:` or `clothing:`, VaM sets the prefix aside while it checks the value and keeps the prefix in the output. A package reference behind such a prefix is never changed to the version option, but it is still recorded as a dependency.

| Value in the source file | Written to the package | Recorded |
| --- | --- | --- |
| `Custom/Atom/Person/Textures/Alice/skin_D.png`, included | `SELF:/Custom/Atom/Person/Textures/Alice/skin_D.png` | nothing |
| the same, not included, file exists | unchanged | issue `FIXABLE: References local file not included in package` |
| the same, not included, file missing | unchanged | issue `BROKEN: References local file not included in package. File is missing` |
| `./Textures/skin_D.png`, or a bare `skin_D.png` (no `/`): relative to the file's own folder | unchanged, even when included | when the resolved file isn't included: `FIXABLE: References local relative file <path> not included in package`, or `BROKEN: ... not included in package. File is missing` |
| `Bob.Hair.3:/Custom/Hair/Female/Bob/Short/Short.vam`, option **Latest** | `Bob.Hair.latest:/Custom/Hair/Female/Bob/Short/Short.vam` | dependency `Bob.Hair.latest` |
| the same, option **Minimum** | `Bob.Hair.min3:/...` (the version written in the reference; the newest installed version when that exact version isn't installed) | dependency `Bob.Hair.min3` |
| the same, option **Exact** | unchanged | dependency `Bob.Hair.3` |
| the same, `Bob.Hair` not installed at all | rewritten by the option as above | issue `BROKEN: Missing package that is referenced`; dependency marked missing |
| `Alice.Sample.4:/Custom/Atom/Person/Textures/Alice/skin_D.png` (an earlier version of the package being built), included | `SELF:/Custom/Atom/Person/Textures/Alice/skin_D.png` | nothing |
| the same, not included | unchanged | `FIXABLE: References older version of this package, but file not included in new one`, or `BROKEN: References older version of same package, but file not included and file is missing` |
| `C:/Users/alice/skin_D.png`: anything with `:/` whose part before `:/` has fewer than three dot-separated parts | unchanged | `BROKEN: References file outside of install directory` |
| `"receiverTargetName" : "clothing:Custom/Clothing/Female/Alice/Top/Top.vam"`, included | `"clothing:SELF:/Custom/Clothing/Female/Alice/Top/Top.vam"` | nothing |
| `"receiverTargetName" : "hair:Bob.Hair.3:/Custom/Hair/Female/Bob/Short/Short.vam"` | unchanged, whatever the option | dependency `Bob.Hair.3` |

- **Which option applies.** Each reference to another package follows one of two options. The **script option** (default **Exact**) applies when the referenced package (that exact version if installed, else the newest installed) has a `Custom/Scripts` folder. The **standard option** (default **Latest**) applies otherwise. The choice depends on the package, not on the reference. A clothing reference to a package that also ships a plugin therefore stays exact. That is the likely reason why one sample scene kept an exact clothing reference while its other non-plugin references became `.latest`.
- **Hair and clothing by uid.** If a line holds no reference but is `"id" : "<value>"`, and `<value>` equals the `uid` of an included `.vam` (for example `Alice:Short Hair`), VaM writes `"id" : "SELF:/Custom/Hair/Female/Alice/Short Hair/Short Hair.vam"`. The match is exact, so `internalId` and storable ids such as `Alice:Short HairSim` stay as they are. Path-style ids are references like any other: `"id" : "Custom/Hair/Female/Alice/Short Hair/Short Hair.vam"` becomes `SELF:/...` when included, and `"id" : "Bob.Hair.3:/..."` follows the option.
- **Presets by name.** If a line is `"presetName" : "Bob.Looks.2:Evening"`, VaM writes `SELF:Evening` for the package being built (`Alice.Sample.2:Evening`). For another package it applies the option as above and records the dependency.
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

VaM's JSON writer formats it: `{ ` on the first line, 3-space indent, `"key" : "value", ` with a space before each line break, LF line endings, no BOM and no final newline. Every value is a string (`"false"`, not `false`). The fields, in this order:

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
| `dependencies` | Keyed by the package reference as written after the rewrite (`Bob.Hair.latest`, `Bob.Tools.13`), in the order first met. Each value is `{ "licenseType" : "<that package's licence>", "dependencies" : { … } }`. The nested object holds that package's own `meta.json` dependencies, recursively, and each package appears only once in the whole tree. A package that isn't installed gets `{ "missing" : "true", "licenseType" : "MISSING", "dependencies" : { } }`. Empty: `{ }`. |
| `customOptions` | `{ "preloadMorphs" : "false" }` (`"true"` when ticked). It was the only option seen. |
| `hadReferenceIssues` | `"true"` when any reference issue was left at finalize. |
| `referenceIssues` | One `{ "reference" : "<value>", "issue" : "<FIXABLE: … or BROKEN: …>" }` per issue left, otherwise `[ ]`. |

Before zipping, VaM warns, without blocking, when a dependency is `PC`, `PC EA` or `Questionable`, and when a `PC` or `PC EA` package depends on an `NC` package.

**What VaM leaves behind.** `AddonPackagesBuilder\` gets one folder per built version, `Creator.Package.N.var\`, holding `meta.json` and the processed files. VaM never removes these folders, so every earlier version's folder stays. One empty version folder was found, probably from a prep that was abandoned. The `.depend.txt` file, if written, stays in AddonPackages; none were found in the user's AddonPackages.

**What this means for Var Manager (D17-3, D17-4)**

- The default options rewrite exact references to other packages as `.latest`, except for packages with scripts. A scene saved against `Bob.Hair.3` ships as `Bob.Hair.latest`. Var Manager offers the same two options with the same defaults.
- VaM's version number ignores the archive and versions that aren't loaded, and its zip step overwrites a file of the same name. Var Manager takes the next version after every version in AddonPackages *and* the archive, and never overwrites (D17-4).
- The rewrite is line-based. A minified or hand-edited file, with several values on a line or a value split across lines, would be rewritten only partly by VaM. Var Manager may parse the JSON instead, as long as the strings it writes are the same as VaM's.
- **Rebuilding the samples.** VaM strips `SELF:/` before it checks a value, so the rewrite is idempotent. Unpacking a sample into a scratch VaM-like folder, rebuilding it with its own `contentList` and options, and comparing the result gives the same references and dependency keys. That makes the samples usable for the D17-3 diff test, although most of their original sources are gone. Compare the entry names, the JSON strings and the `meta.json` fields, not the zip bytes or the entry order.
- A licence type of a dependency needs that package installed. A test without the referenced packages sees them as missing.

**Open questions**

1. **Case and slash mismatches.** The behaviour for references whose case or slashes differ from the file on disk comes from the code, not from a sample. Should Var Manager copy VaM (leave them and warn) or fix them to the file's real path?
2. **Minimum and `.latest`.** With the Minimum option, a source reference that already says `.latest` seems to become `.minlatest` (from the code, not seen). Var Manager should write `.min<newest installed>` instead.
3. **`.depend.txt`.** Should Var Manager write it? The plan is no (nothing reads it), unless the user wants it for the Hub.
4. **Line endings.** Should Var Manager write CRLF in rewritten JSON like VaM? It doesn't matter to VaM; the diff test should not depend on it.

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
