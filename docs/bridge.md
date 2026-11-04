# Plugin bridge

How the desktop app and the VaM plugin talk. They share one folder, `<VaM>/Saves/PluginData/VarManager/`, which VaM lets plugins read and write. Neither side ever reads the other's private data files; everything goes through the files below.

| File | Written by | Read by | Item |
| --- | --- | --- | --- |
| `index.json` | desktop app | plugin | D13-1 |
| `queue.json` | plugin | desktop app | D13-2 |

All files are UTF-8 JSON with a `schemaVersion` field. A reader that finds a newer `schemaVersion` than it knows should treat the file as unreadable and say so, not guess. The desktop app writes atomically (temp file, then replace) and keeps the previous version as `index.json.bak`.

## index.json (desktop → plugin)

Written after every Refresh and whenever your tags, favorites, ratings, collections or look overrides change. It lists **looks only** (the D6 heuristic plus your overrides), one entry per `Creator.Package.Version`: the installed copy, or the archive copy when the look isn't installed.

```json
{
  "schemaVersion": 1,
  "exportedAt": "2026-11-04T08:30:00+01:00",
  "app": "Var Manager",
  "looks": [
    {
      "fullName": "Kestrel.Hana.1",
      "packageId": "Kestrel.Hana",
      "creator": "Kestrel",
      "package": "Hana",
      "version": 1,
      "installed": true,
      "disabled": false,
      "size": 240000000,
      "lookReason": "Ships an appearance preset",
      "lookOverride": null,
      "appearancePresets": 1,
      "scenes": [ { "path": "Saves/scene/Hana.json", "persons": 1 } ],
      "dependencies": [ "Gale.Bob.3" ],
      "missingDependencies": [ "Moss.Skin.latest" ],
      "restorableFromArchive": [ "Moss.Skin.latest" ],
      "favorite": true,
      "rating": 4,
      "tags": [ "blonde" ],
      "collections": [ "Keepers" ]
    }
  ],
  "tags": [ "blonde" ],
  "collections": [ "Keepers" ]
}
```

| Field | Meaning |
| --- | --- |
| `installed` | In AddonPackages, so VaM has it loaded. `false` for a look only in the archive. |
| `disabled` | Disabled by Var Manager (archived and taken out of AddonPackages); Enable puts it back. |
| `lookReason` | Why it counts as a look, for showing to the user. |
| `lookOverride` | `"look"`, `"notLook"` or `null`: the user's manual choice. |
| `scenes[].path` | Inside the package; open it as `<fullName>:/<path>`. `persons` is `null` when the scene couldn't be read. |
| `dependencies` | Direct dependencies from meta.json. |
| `missingDependencies` | References at any depth that nothing in AddonPackages satisfies (VaM shows the package red for these). |
| `restorableFromArchive` | Missing references the archive holds a package for; the plugin can ask for a restore. |
| `rating` | 1 to 5; 0 for no rating. |

## queue.json (plugin → desktop)

Specified with D13-2.
