# Var Manager: data files

Everything Var Manager knows lives in plain files in `VarManagerData\` next to `VarManager.exe`, so the app is portable: copy the folder and its data comes along. There is no database. Rules and reasons are in CLAUDE.md, "Data storage".

## Rules for every file

- **`schemaVersion`** is in every file (in every line, for `actions.jsonl`). When the app finds an older version it migrates it in memory, step by step (`DataFileMigration`). If a file comes from a *newer* version of the app, a copy is kept as `<file>.schema-v<N>` before it's used, so fields this version doesn't know aren't lost.
- **Atomic save**: the app writes `<file>.tmp`, flushes it to disk, then swaps it in with `File.Replace`. The previous version becomes `<file>.bak`.
- **Corrupt files never crash the app.** An unreadable file is moved aside as `<file>.corrupt-<yyyyMMdd-HHmmss>` (never deleted) and the `.bak` is used. If that is unreadable too, defaults are used. For the index, that means a full rescan.
- **Lenient reading**: comments, trailing commas, numbers written as strings, any property casing. Files are written in camelCase.
- `index.json` can always be rebuilt from the disk. `user.json`, `actions.jsonl` and `pending.json` can't, so they're never discarded.

| File | What | Rebuildable |
| --- | --- | --- |
| `settings.json` | folders and remembered UI state | partly: folders must be chosen again |
| `index.json` | one record per .var file on disk | yes, by rescanning |
| `actions.jsonl` | every file operation, append-only | no |
| `pending.json` | the pending changes queue | no |
| `user.json` | tags, favorites, ratings, collections, notes (`note`, `versionNotes`, D16-2), health check ignores and last run (`healthCheck`, D18-5), overrides, strip and de-bloat logs (D6+). Fields it doesn't know, from a newer app version, are kept as they are when it saves (from D16-2 on) | no |
| `assethashes.json` | per-asset hash cache for de-bloat (D12) | yes |
| `PackageProjects\` | the Package Builder's projects (D17-2), one `<id>.json` per project (schema 1): `id`, `creator`, `packageName`, `license` (VaM's list: FC, CC BY, CC BY-SA, CC BY-ND, CC BY-NC, CC BY-NC-SA, CC BY-NC-ND, PC, PC EA, Questionable), `description`, `credits`, `instructions`, `promotionalLink`, `folders` (included folders, read again on every use so files added later are in), `files`, `excluded` (left out of an included folder), `lastBuildVersion` and `lastBuilt` (null until D17-4 builds it), `builds` (build records, SPEC 12; the file lines also say which archived original is the right one, so a trimmed record keeps the lines no newer build has; D17-6 adds, each absent when empty or false: `leftOut`, files the user agreed to build without; `fromArchive`, files whose archived copy the user chose; `applied`, the package reached AddonPackages, so those answers count), `putBack` (D17-6, absent when empty: files copied back out of the archive and not cleaned up since), `created`, `modified`. Paths are relative to the VaM folder with `/`. Saved as they change, with a `.bak`; fields from a newer app version are kept. A file that can't be read is reported and kept, never overwritten. Backed up by D18-4 | no |
| `version.json` | the app version that last used this folder (R0-9): `{ "schemaVersion": 1, "appVersion": "0.9.0" }` | yes |
| `backups\` | before a different app version uses the folder, copies of `settings.json`, `user.json`, `pending.json`, `actions.jsonl`, `owncontent.json` and `cleanupchoices.json` (with their `.bak` files), and of `PackageProjects\*.json*` (D17-2) and `CleanupMasks\*.png` (T9-2b) in the same sub-folders, go to `backups\<yyyy-MM-dd HHmm> <old> to <new>\` (R0-9). The app never deletes them | no |
| `thumbs\` | thumbnail cache (D3-5): `<package key>-<entry key>.jpg`, or `.none` when the package has no image. The package key hashes path, size and modified time, so a changed package is extracted again; stale files are pruned after each refresh | yes |

## settings.json

Indented JSON, schema 1.

```json
{
  "schemaVersion": 1,
  "folders": {
    "vamRoot": "C:\\Games\\VaM",
    "archiveRoot": "D:\\VAM backup",
    "inboxFolder": "C:\\Users\\me\\Downloads\\VaM"
  },
  "ui": {
    "window": { "left": 120, "top": 80, "width": 1440, "height": 900, "maximized": false },
    "lastSection": "library",
    "detailPaneWidth": 320,
    "detailPaneCollapsed": false
  }
}
```

AddonPackages, Saves and Custom are derived from `vamRoot` (`VamFolders`), not stored.

## index.json

Compact JSON (one line, `null` fields left out), schema 1. It is loaded into memory at start, with lookups by path, by full name (`Creator.Package.Version`) and by package id (`Creator.Package`). All lookups are case-insensitive. A 10,000-record index loads in well under 2 seconds.

```json
{
  "schemaVersion": 1,
  "scannedAt": "2026-11-02T16:52:00+01:00",
  "records": [
    {
      "path": "C:\\Games\\VaM\\AddonPackages\\Looks\\Northlight.Mira_Look.4.var",
      "location": "addonPackages",
      "fullName": "Northlight.Mira_Look.4",
      "creator": "Northlight",
      "package": "Mira_Look",
      "version": 4,
      "size": 195035136,
      "modifiedUtc": "2026-03-12T10:00:00Z",
      "sha256": "9f2c…e1a4",
      "unreadable": false,
      "description": "…",
      "licenseType": "CC BY",
      "programVersion": "1.22.0.3",
      "hadReferenceIssues": false,
      "dependencies": ["Kestrel.HairPack_02.7", "Moonward.SkinTextures.3", "Saltmarsh.Morphs.latest"],
      "allDependencies": ["Kestrel.HairPack_02.7", "Moonward.SkinTextures.3", "Saltmarsh.Morphs.latest", "Kestrel.Base.3"],
      "content": {
        "scenes": [{ "path": "Saves/scene/Mira.json", "persons": 1 }],
        "appearancePresets": 1,
        "hair": 2,
        "clothing": 0,
        "morphs": 14,
        "textures": 6,
        "totalSize": 201326592
      }
    }
  ]
}
```

| Field | Meaning |
| --- | --- |
| `path` | Full path; the record's key. The same package in two places is two records. |
| `location` | `addonPackages`, `archive` or `inbox`. |
| `fullName`, `creator`, `package`, `version` | From the file name, original spelling kept. Missing if the name didn't parse. |
| `size`, `modifiedUtc` | Used with `path` to skip unchanged files on refresh (D2-3). |
| `sha256` | Filled in lazily, only when a feature needs it. |
| `unreadable`, `reason` | Bad name, damaged zip, or missing or broken meta.json. The reason is shown to the user. |
| `dependencies` | Top-level references in meta.json, in file order (`Creator.Package.12`, `.latest`, `.min12`). |
| `allDependencies` | Every reference at any depth, each once (direct ones first). |
| `content.scenes[].persons` | Person atoms in that scene; missing if the scene's JSON couldn't be read. |

## actions.jsonl

Append-only, one compact JSON object per line, flushed to disk on every write. It is never rewritten or truncated. A damaged line is skipped when the log is read and stays in the file.

```json
{"schemaVersion":1,"timestamp":"2026-11-02T17:49:27.06+01:00","action":"copy","result":"done","dryRun":false,"source":"C:\\…\\Inbox\\Kestrel.Hana.3.var","destination":"D:\\VAM backup\\Kestrel\\Kestrel.Hana.3.var","sha256":"d5dd…f493","size":174063616}
{"schemaVersion":1,"timestamp":"2026-11-02T17:49:27.11+01:00","action":"recycle","result":"blocked","dryRun":false,"source":"D:\\VAM backup\\Velvetbox\\Velvetbox.Noor.2.var","message":"Files in the archive are never deleted."}
```

`action`: `copy`, `move`, `delete` (permanent, backed by an identical archive copy, given as `destination`), `recycle` (to the Recycle Bin), `replace` (repack). `result`: `done`, `wouldRun` (dry-run), `blocked`, `failed`.

## pending.json

Indented JSON, schema 1: the pending changes queue, saved on every change.

```json
{
  "schemaVersion": 1,
  "entries": [
    {
      "id": "6f0c…",
      "action": "Disable",
      "title": "Velvetbox.Noor.2",
      "stagedAt": "2026-11-02T16:55:00+01:00",
      "steps": [
        {
          "kind": "delete",
          "source": "C:\\Games\\VaM\\AddonPackages\\Looks\\Velvetbox.Noor.2.var",
          "archiveCopy": "D:\\VAM backup\\Velvetbox\\Velvetbox.Noor.2.var",
          "sourceSize": 249561088,
          "sourceModifiedUtc": "2026-03-12T10:00:00Z"
        }
      ],
      "warnings": []
    }
  ]
}
```

`kind`: `copy`, `move`, `delete` (needs `archiveCopy`) or `recycle`. `sourceSize` and `sourceModifiedUtc` are the snapshot taken at staging. If either has changed on Apply, the entry is skipped, never applied blindly.
