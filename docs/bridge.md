# Plugin bridge

How the desktop app and the VaM plugin talk. They share one folder, `<VaM>/Saves/PluginData/VarManager/`, which VaM lets plugins read and write. Neither side ever reads the other's private data files; everything goes through the files below.

| File | Written by | Read by | Item |
| --- | --- | --- | --- |
| `index.json` | desktop app | plugin | D13-1 |
| `queue.json` | plugin | desktop app | D13-2 |
| `queue-done.json` | desktop app | plugin | D13-2 |
| `meshdump-<uvset>.json` (optional) | plugin | `vmtex mesh compare` | T2-5 |
| `meshdump-graft-<uvset>.json` (and `graft2-`), `meshdump-survey-<uvset>.json` (optional) | plugin | `vmtex mesh graft-compare` | T11-8e |
| `characters.json` | plugin | desktop app, `vmtex look` | T8-3 |

All files are UTF-8 JSON with a `schemaVersion` field. A reader that finds a newer `schemaVersion` than it knows should treat the file as unreadable and say so, not guess. The desktop app writes atomically (temp file, then replace) and keeps the previous version as `index.json.bak`.

## index.json (desktop → plugin)

Written after every Refresh and whenever your tags, favorites, ratings, collections, notes or look overrides change. It lists **looks only** (the D6 heuristic plus your overrides), one entry per `Creator.Package.Version`: the installed copy, or the archive copy when the look isn't installed.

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
      "collections": [ "Keepers" ],
      "note": "Skin normal map missing, otherwise fine"
    }
  ],
  "tags": [ "blonde" ],
  "collections": [ "Keepers" ],
  "installedPackages": [ "Gale.Bob.3", "Kestrel.Hana.1" ],
  "assets": [
    {
      "id": "Gale.Bob.3:/Custom/Hair/Female/Gale/Bob/Bob.vam",
      "package": "Gale.Bob.3",
      "path": "Custom/Hair/Female/Gale/Bob/Bob.vam",
      "name": "Bob",
      "creator": "Gale",
      "kind": "hair",
      "gender": "female",
      "tags": [ "Head", "Short" ],
      "uses": 2,
      "inLook": false
    }
  ]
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
| `note` | The user's note on this version (D16-2): the version's own note, else the note for every version of the package; `null` for none. Free text, may hold line breaks. Added without a schema change: older indexes lack it and older plugins ignore it. |
| `installedPackages` | Full name of every package in AddonPackages at export, looks or not. The plugin compares it with the packages VaM has to count new ones (P2-4). Added without a schema change: older indexes lack it, and the plugin then asks for a newer desktop app. |
| `assets` | Every hair and clothing item in AddonPackages (the Assets section, D15), from the newest installed version of each package, sorted by package and path (P7-1). Added without a schema change, like `installedPackages`. |
| `assets[].id` | The id VaM wears the item by, `<package>:/<path>`; its thumbnail is the same with `.jpg` instead of `.vam`. |
| `assets[].kind`, `gender` | `"hair"` or `"clothing"`; `"female"`, `"male"` or `null`, from the item's folder. |
| `assets[].creator`, `tags` | From the item's `.vam` (`creatorName`, `tags`); the package's creator when the `.vam` names none. |
| `assets[].uses` | Installed packages and your own scenes and presets that use the item; 0 means unused. |
| `assets[].inLook` | The item is bundled in a look rather than shipped in an asset package. |

## queue.json (plugin → desktop)

What the plugin asks the desktop app to do. The plugin owns this file: it adds requests and may remove ones that are done. The desktop app only reads it (never moves, rewrites or locks it), on start and on Refresh, and shows each request on the Pending screen to accept or dismiss. Numbers and booleans may be written as strings, the way VaM's SimpleJSON writes them.

```json
{
  "schemaVersion": 1,
  "actions": [
    { "id": "4f6c…", "type": "debloat", "package": "Kestrel.Hana.1", "createdAt": "2026-11-04T08:00:00+01:00" },
    { "id": "9a1b…", "type": "addTag", "package": "Kestrel.Hana", "tag": "blonde" }
  ]
}
```

| `type` | Fields | What accepting does |
| --- | --- | --- |
| `debloat` | `package` (full name) | Stages a De-bloat entry (D12-4) in the pending queue. |
| `restoreFromArchive` | `package` (full name, or a reference such as `Creator.Package.latest`) | Stages copying the archive copy into AddonPackages: back into its old subfolder if it was disabled (D8-1). |
| `strip` | `package` (full name), `dependencies` | Stages stripping those dependencies (D11-2): only the ones the package lists itself, as it spells them, through your strip settings. |
| `addTag`, `removeTag` | `package` (`Creator.Package` or a full name), `tag` | Applied at once. |
| `favorite` | `package`, `favorite` (true/false) | Applied at once. |
| `rating` | `package`, `rating` (0 clears, 1 to 5) | Applied at once. |

`id` must be unique per request; a GUID is fine. Requests are shown oldest first by `createdAt`.

## queue-done.json (desktop → plugin)

Every request the desktop app has dealt with, so it is never shown or run again, even if it stays in queue.json. The plugin can use it to show results and to prune its queue.

```json
{
  "schemaVersion": 1,
  "done": [
    { "id": "4f6c…", "outcome": "staged", "message": "Staged 1 look to de-bloat · frees about 40 MB …", "at": "2026-11-04T08:05:00+01:00" }
  ]
}
```

`outcome` is `staged` (in the pending queue; it changes files only when the user applies it), `applied` (user data, changed at once), `dismissed`, or `failed` (with the reason in `message`).

## meshdump-&lt;uvset&gt;.json (plugin → desktop, optional)

Written only when you press **Dump Person mesh (UV check, optional)** in the plugin (Phase 2 T2-5). It holds the selected Person's figure mesh as VaM has it, so `vmtex mesh compare` can check a VaM UV set against its `.dsf`. Nothing else reads it, and nothing needs it: skipping it changes nothing. `<uvset>` is the character's UV set name (`DAZCharacter.UVname`, or its display name when that is empty) with every character other than ASCII letters, digits, `-` and `_` turned into `_`. A new dump of the same UV set replaces the old one.

```json
{
  "schemaVersion": 1,
  "app": "Var Manager plugin",
  "dumpedAt": "2026-12-10T12:00:00+01:00",
  "atom": "Person",
  "character": "Candace",
  "uvSet": "Base Female",
  "mesh": "targetMesh",
  "units": "unity",
  "baseVertexCount": 3,
  "uvVertexCount": 4,
  "positions": [0.01, 1.2, 0.05, ...],
  "uvs": [0.25, 0.5, ...],
  "uvBaseVertex": [0, 1, 2, 1]
}
```

| Field | Meaning |
| --- | --- |
| `mesh` | `targetMesh`: the figure without its grafts (the character's mesh is a merged mesh); `dazMesh`: the character's mesh as it is. |
| `positions` | x, y, z of every base vertex, unmorphed, in VaM's (Unity's) units and axes, in VaM's vertex order. |
| `uvs` | u, v of every UV vertex. VaM splits a vertex on a UV seam: the first `baseVertexCount` UV vertices are the base vertices, each one after that is a copy with its own UV. |
| `uvBaseVertex` | The base vertex of each UV vertex; `-1` where VaM gave none. When it is missing, the first `baseVertexCount` UV vertices are their own base vertex. |

The desktop reader is lenient (BOM, comments, trailing commas, numbers as strings) and refuses a newer `schemaVersion` with a message.

What `vmtex mesh compare` checks: vertex positions by index, and the UVs at each vertex in both directions (every VaM UV is one the `.dsf` gives that vertex, and every UV a `.dsf` corner uses at that vertex is in VaM's). It does not check which face uses which UV. A different unit (m or cm), mirrored axes or a flipped v still count as a MATCH, and the report names the conversion it used. UV vertices without a base vertex, or a dump without UVs, give DIFFERENT.

## meshdump-graft-&lt;uvset&gt;.json and meshdump-survey-&lt;uvset&gt;.json (plugin → desktop, optional)

Written only when you press **Dump genitals graft mesh (optional)** in the plugin (Phase 2 T11-8e). VaM's female genitals are a separate mesh grafted onto the figure: the character's skin mesh is a `DAZMergedMesh` whose `targetMesh` is the figure (what the T2-5 dump writes) and whose `graftMesh` (and `graft2Mesh`, when there is one) is the graft. The button writes:

- `meshdump-survey-<uvset>.json`: every DAZ mesh found on the selected Person (the merged mesh, its target and grafts, then every `DAZMesh` component under the Person), each with `path` (game object name), `type`, `role` (`dazMesh`, `targetMesh`, `graftMesh`, `graft2Mesh` or `component`), `baseVertexCount`, `uvVertexCount`, `polygonCount`, `weldCount`, `graftTo` and `materialNames`. It is written even when no graft is found, so the graft can be looked for elsewhere.
- `meshdump-graft-<uvset>.json` (and `meshdump-graft2-<uvset>.json`): the graft in the T2-5 format above (`mesh` is `graftMesh` or `graft2Mesh`), plus these optional fields:

| Field | Meaning |
| --- | --- |
| `materialNames` | The mesh's material names (the genitals texture is `defaultmat`). |
| `polygons` | Every polygon's corners (3 or 4) as UV vertex indices, VaM's `UVPolyList` (`basePolyList` when that is missing). |
| `polygonMaterial` | Every polygon's material number, an index into `materialNames`. |
| `welds` | `[graft vertex, body vertex, ...]` pairs: VaM's `meshGraft.vertexPairs`, the graft vertices that follow the body. |
| `hiddenPolygons` | The body polygons the graft hides (`meshGraft.hiddenPolys`). |
| `graftToBaseVertexCount` | The vertex count of the mesh the graft is welded to. |

The fields are additive: schemaVersion stays 1 and a T2-5 reader ignores them. `vmtex mesh graft-compare <dump> --template "G2F GENS (defaultmat).png"` rasterizes the `defaultmat` polygons at the template's size and compares them with the graft islands the genitals masks use (T11-8a); it writes a report (islands of both, texels that disagree beyond the tolerance, where the welded vertices fall, RESULT: MATCH or DIFFERENT, exit code 3) and a review sheet.

## characters.json (plugin → desktop)

Which UV set each VaM character uses (Phase 2 T8-3). No preset or scene records it, so the plugin reads it from VaM: every female and male character the Person's character list has, with its `DAZCharacter.UVname` and gender. It writes the file when the plugin is loaded and a Person is in the scene, and again only when that list changes. Each character once, sorted by name.

```json
{
   "schemaVersion" : "1",
   "app" : "Var Manager plugin",
   "writtenAt" : "2026-12-10T12:00:00+01:00",
   "characters" : [
      { "character" : "Female 3", "uvSet" : "UV: Olympia", "gender" : "female" },
      { "character" : "Lexi", "uvSet" : "UV: Base Female", "gender" : "female" }
   ]
}
```

| Field | Meaning |
| --- | --- |
| `character` | The name in VaM's Character list. |
| `uvSet` | The UV set as VaM names it. Readers compare UV set names without the `UV:` prefix and case: `UV: Base Female` is the UV set a look job calls `Base Female`. |
| `gender` | `female` or `male`. |

The desktop app copies it into `VarManagerData\characteruvsets.json` on start and Refresh (`vmtex look` does the same before it runs), keeping characters a later file no longer lists. The reader is lenient (BOM, comments, trailing commas, numbers as strings) and ignores a file with a newer `schemaVersion`, saying so.

The plugin also reads, never writes, the job files of generated looks in VaM's `Custom/Atom/Person/Textures/VarManager/<Creator>/<Look>/` (T8-2): when a Person wears textures from such a folder and the `job_<hash>.json` that made them has a `uvSet` parameter different from the Person's character's UV set, it warns and offers to switch the character.
