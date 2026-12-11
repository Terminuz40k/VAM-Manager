# Convert extras (eyes, makeup, lips, bulk sets) and Skin Builder

Spec and backlog for two additions, from the planning doc "Var Manager: Genitals tile and figure morph conversion — plan", Parts C and D (11 Dec 2026), with the user's answers.

- **Part C:** new items T11-11 to T11-17 in epic T11.
- **Part D:** the Skin Builder, new epic **T13**. T12 is reserved for figure morph conversion.
- **Separate:** T9-9 (job JSON panel hidden by default) was handed over on its own.

Two defaults are assumed and can be changed later without rework:

- **D6:** the Skin Builder preview is an approximation of VaM's skin shader, built into the desktop app.
- **D8:** lip and makeup layers go in the **face Detail** slot by default; Decal is selectable.

## 1. Facts this rests on

### Eye maps are covered by the existing UV kits (checked on the samples)

| Source | How G2F's eye polygons map | Evidence |
| --- | --- | --- |
| G3, G8, G8.1 | G3 kit on G2F maps Irises, Pupils, Sclera, Cornea and Lacrimals onto the G3/G8 eye layout (iris discs in the bottom half, sclera discs in the top half) | overlays exactly on `3DA_InannaEyes01.jpg` and `L3D-Amberlee1Eyes-Color2.jpg` |
| G9 | G9 kit on G8 maps G8's eye polygons (G8 UDIM 1006 for iris, pupil and sclera; 1007 for cornea) onto G9's one-disc-per-eye layout | overlays exactly on `G9River_Eyes_01.jpg` |
| V4 | V4 UV set on G2F; eye layout close to G2F's own | UV ranges match G2F base |
| **Target** | G2F base eye layout: iris discs bottom half, sclera top half | matches VaM's `Textures/Eyes/Devin_Eyes_Aqua.jpg` (2048 px) |

### Eyes in VaM

Eyes have their own texture slots and presets in VaM, outside the skin preset (user, C1/D4). Appearance presets carry `irises` (built-in choice such as `"Irises": "Color 14"`, plus colours) and `sclera` storables. The exact eye preset format is **not known yet**: it waits for a sample eye preset in `samples\skin-presets\`.

### Lip maps

Example `3DA_InannaLips01.jpg`: a 4096 px face-layout image, black except a small rectangle around the mouth. The user will add more DAZ lip samples (C3).

### Makeup

Older DAZ sets ship makeup as full face maps with makeup painted on (C4). In VaM, the face **Detail** slot layers on top of the face diffuse; one detail map per slot, one decal per slot. Stacking several layers in VaM needs a plugin (Decal Maker), which the user doesn't want (C5).

### A typical V4 set (C6)

Face, torso and limbs maps, 1–15 makeup faces, 1–15 lip colours, 1–10 eye colours, and bump and specular maps.

### VaM skin preset format (read from 12 skin presets in the user's install)

```json
{ "setUnlistedParamsToDefault": "true",
  "storables": [
    { "id": "geometry", "character": "Female 1" },
    { "id": "skin", "Skin Color": {"h":"0","s":"0","v":"1"}, "Specular Color": {…}, "Subsurface Color": {…},
      "Specular Intensity": "1", "Gloss": "4.25", "Specular Fresnel": "0.8",
      "Specular Texture Offset": "-0.48", "Gloss Texture Offset": "-0.01", "Diffuse Texture Offset": "0",
      "Diffuse Bumpiness": "0.1", "Specular Bumpiness": "0.2", "Global Illumination Filter": "0",
      "Face": "No Makeup", "Nails": "…", "hideMaterial": "false", "renderQueue": "1999" },
    { "id": "textures",
      "faceDiffuseUrl": "…", "torsoDiffuseUrl": "…", "limbsDiffuseUrl": "…", "genitalsDiffuseUrl": "…",
      "<region>SpecularUrl", "<region>GlossUrl", "<region>NormalUrl", "<region>DetailUrl", "<region>DecalUrl": "…",
      "autoBlendGenitalTextures": "true", "autoBlendGenitalSpecGlossNormalTextures": "true",
      "autoBlendGenitalLightenDarken": "0", "autoBlendGenitalHueOffset": "0", "autoBlendGenitalSaturationOffset": "0" },
    { "id": "teeth", … }, { "id": "tongue", … }, { "id": "mouth", … } ] }
```

- Regions: `face`, `torso`, `limbs`, `genitals`. URLs inside packages are `Creator.Package.N:/Custom/...`.
- `geometry.character` selects the UV set and must match the maps (T8-3).
- `setUnlistedParamsToDefault` means loading resets everything the preset doesn't list.

## 2. Part C: convert extras

### T11-11 Eye surfaces in every route

- Add Irises, Pupils, Sclera, Cornea and Lacrimals to the tile tables for every route.
- Hop B: include G8 UDIM tiles 1006 and 1007; the G9 kit's eye polygons route through as above.
- Output: one image in the G2F base eye layout, 2048 px by default (4096 optional).
- A per-job and per-look switch **"convert sclera"** (C2): off keeps the iris half only, with the sclera half filled from the target layout's neutral sclera or left transparent (configurable).

Acceptance criteria:
- the three samples (G8 Inanna, G3 Amberlee, G9 River) convert with irises centred in the target discs and pupils aligned within 1% of the disc radius
- review sheet: converted map with G2F eye wireframe overlay

### T11-12 Radial fallback for unknown eye maps

For iris packs that match no route (Poser, Genesis 1, loose iris images):

- detect each iris disc and pupil with a circle fit
- remap radially into G2F's iris discs
- the user confirms the detected circles once per pack (overlay preview); the rest of the pack reuses them

Acceptance criteria:
- a loose iris image converts with no route selected
- circle overlay shown for confirmation

Built (T11-12): `vmtex eyes-radial` and job type `eyes-radial`; see SPEC 15.9 (As built T11-12).

### T11-13 Bulk set job

One job converts a whole texture set:

1. **Input:** a folder, several folders, or a package.
2. **Route:** chosen once.
3. **Classification** of every image:
   - by name: face, head, torso, body, limbs, arms, legs, lips, lip, mu, makeup, eye, iris, sclera, bump, spec, …
   - by layout: eye discs; lip map = face layout with one small non-black rectangle; makeup face = full face tile
4. **Review:** the user reviews and fixes the classification in a list before running.
5. **Conversion:** everything runs on the shared cached correspondence. Output names keep the source names.

Bump becomes normal and specular converts too, using the existing T11-6 handling. This extends T11-9 and T11-10.

Acceptance criteria:
- a V4 set with several makeups, lips and eyes converts in one run
- the log lists every file with its class and result

### T11-14 Makeup outputs

Both outputs, per makeup face (C4):

1. **Full makeup face:** converted like any face.
2. **Makeup detail map:**
   - converted makeup face minus converted plain face of the same set
   - alpha where they differ: ΔE above a threshold slider, closed and feathered
   - RGB = makeup colour
   - written as a 4096 RGBA PNG on the face layout
   - needs the plain face in the set; otherwise skipped with a message

Acceptance criteria:
- on a sample set, the detail map over the plain face reproduces the makeup face within mean ΔE 3 inside the alpha area
- no visible halo at the alpha edge in the review sheet

### T11-15 Lip detail maps

Convert the lip map through the face route, then write a 4096 RGBA PNG on the face layout (D8 default: for the face Detail slot).

- **Default alpha:** G2F `Lips` surface (from the T2-3 surface map) dilated by 16 px × s, feathered 8 px × s, clipped to where the source rectangle lands.
- **Option:** the whole source rectangle, feathered.
- **Rectangle detection:** bounding box of non-black pixels in the source.

**Blocked:** tuning on the user's lip samples (C3); the code can be built before they arrive.

Acceptance criteria:
- the lip map over two different converted faces shows no rectangle edge (review sheet)
- output is PNG with alpha

### T11-16 Merge layers

Pick a lip detail map and a makeup layer (detail map or decal). The app alpha-composites them, in a chosen order, into **one** face detail PNG. That replaces stacking in VaM (C5).

Acceptance criteria:
- the merged PNG equals compositing the inputs in order (pixel test)
- the result is listed in the Skin Builder tray

### T11-17 Eye presets

**Blocked** until a sample VaM eye preset is in `samples\skin-presets\`.

Write one eye preset per converted eye map, in VaM's eye preset format, pointing at the converted map. If sclera is converted, include it.

Acceptance criteria:
- the preset loads in VaM and shows the converted eye (user check)

## 3. Part D: Skin Builder (epic T13)

A new **Texture Studio** tab. Every tool sends its outputs here; it writes one VaM **skin preset** per look (C8) and hands the look to the Package Builder.

### T13-1 Skin preset model, reader and writer

- Reads and writes the format in section 1, including from inside `.var` packages.
- **Slider names, ranges and defaults** come from the user's sample presets in `samples\Skin presets\` (all sliders at minimum, all at maximum, and optionally one at defaults), shipped as a data file and overridable in app data. Nothing is hardcoded.

Done: the samples are in `samples\Skin presets\`; the ranges ship as a data file and two built-in slider profiles (Lexi, Kayla) come with them (`docs/phase2/SPEC.md` 16.2 and 16.3).

Acceptance criteria:
- round trip of all 12 skin presets in the user's install is lossless
- ranges loaded from the samples

### T13-2 Tray and Send buttons

- A **Send to Skin Builder** button in Convert, Body swap, Cleanup, Brows, Genitals, Merge layers, and the bulk set job.
- Sent maps land in a tray with thumbnail, kind (face D, makeup face, lip detail, eye, …) and source.
- A bulk set arrives as one group.

Acceptance criteria:
- every listed tool can send to the tray
- tray contents survive a restart

### T13-3 Slot grid and character

- **Grid:** 4 rows (face, torso, limbs, genitals) × 6 columns (Diffuse, Specular, Gloss, Normal, Detail, Decal). Slots fill automatically from a sent set; drag from the tray or pick a file to change one. No eye slots (D4).
- **Character:** a dropdown limited to characters whose UV set matches the maps, defaulting to Base Female for converted skins.
- **Genitals:** when the genitals tile from T11-8 is in its slot, VaM's genital auto-blend is set off. Otherwise the auto-blend fields are exposed.

Acceptance criteria:
- a converted set fills the grid automatically
- a UV mismatch is shown, with the matching characters offered

### T13-4 Sliders and slider profiles

**Sliders** (D2), using VaM's names and ranges from T13-1:

- colour pickers: Skin Color, Specular Color, Subsurface Color
- numeric: Specular Intensity, Gloss, Specular Fresnel, Specular/Gloss/Diffuse Texture Offset, Diffuse Bumpiness, Specular Bumpiness, Global Illumination Filter
- dropdowns: Face and Nails choices

No teeth, tongue, mouth or eye sliders.

**Slider profiles:** save the sliders as a named profile and attach it to a texture set as its recommended settings, which load automatically with that set.

Acceptance criteria:
- every slider writes the right preset field
- a profile attached to a set loads with it

### T13-5 Desktop preview (D6: approximate)

- **Scene:** a 3D view of the G2F base mesh from the `.dsf` files the app already reads, with the slot maps on their regions. Orbit camera, three lights, neutral background.
- **Shader:** approximates VaM's skin material:
  - diffuse × Skin Color, with Diffuse Texture Offset
  - specular map × Specular Color × Intensity, with Specular Texture Offset
  - Gloss and Gloss Texture Offset driving the highlight sharpness; Fresnel term
  - normal map strength scaled by Diffuse and Specular Bumpiness
  - Subsurface Color as tinted wrap lighting
  - Detail and Decal alpha-composited over the diffuse
- **Labelling:** "approximate"; the final check stays in VaM.
- **Rendering:** GPU rendering is allowed here (an exception to the "no GPU" rule in CLAUDE.md, for preview only, never for map processing).
- **Performance:** slider changes update within 100 ms on the user's machine.

Acceptance criteria:
- a known VaM skin preset, opened and viewed next to a VaM screenshot the user supplies, looks plausibly similar (user check)
- moving each slider visibly changes the preview the same direction VaM does

### T13-6 Swatch thumbnail with pack counts

- **Size:** 512 × 512 JPG next to the `.vap` (VaM's preset thumbnail convention).
- **Content:** a crop of the face diffuse around the eyes, nose and mouth (region taken from the face tile's UV layout), shown with the base skin preset applied in the preview shader, or flat if the preview isn't available.
- **Pack counts** (C8): text in the bottom-right corner, one line per non-zero count, for example `10 Lips / 14 MU / 8 Eyes`. Bold, in a distinct colour (default #FFD400 with a dark outline; colour in Settings).

Acceptance criteria:
- counts match the package contents
- text readable at VaM's thumbnail size

### T13-7 Package per look

- **Send to Package Builder:** creates (or updates) a D17 package project for the look containing:
  - the skin preset and its thumbnail
  - all maps the preset uses
  - the extra makeup faces, makeup and lip detail maps, eye maps and eye presets as loose textures the user can swap in VaM
- **Build VAR:** same, then runs the D17-4 build after one confirm dialog (name, version, licence). Depends on D17-4.
- **Metadata:**
  - creator from **Settings** (C7), shared with the Package Builder
  - package name from the source set, sanitised for VaM
  - description naming the source figure and route
- **Paths:** D17-3 rewrites local paths to package paths.
- **Licence:** defaults to the most restrictive option. A warning appears if a sharing licence is picked for converted DAZ content.

Acceptance criteria:
- one package per look holds the preset, every map it uses and all extras
- built package loads in VaM with textures resolved (user check)

### T13-8 Open existing skin presets

Load any skin preset from the library, including inside `.var` packages, into the grid and sliders to edit it, reuse its sliders, or save a slider profile from it.

Acceptance criteria:
- the 12 presets in the user's install open with all slots and sliders populated

### T13-9 USER GATE: Skin Builder in VaM

Two converted V4 sets and one G8 set, through bulk convert → Skin Builder → Build VAR. Load in VaM and check:

- the preset applies correctly
- the slider values look as set
- the extras can be swapped in
- the thumbnail counts are right

## 4. Order

1. T11-13 bulk set job: the backbone for everything else (split: T11-13a job, classifier and `vmtex convert-set`; T11-13b the Convert tab's review list).
2. T11-11 eyes.
3. T11-14 makeup.
4. T11-15 lips.
5. T11-16 merge layers.
6. T13-1 preset model.
7. T13-2 tray.
8. T13-3 slot grid.
9. T13-4 sliders.
10. T13-6 thumbnail.
11. T13-7 packaging.
12. T13-5 preview.
13. T13-8 open existing.
14. T13-9 gate.

T11-12 and T11-17 fit in whenever their inputs exist.

## 5. Waiting on the user (not blocking the start)

- `samples\skin-presets\` (or `samples\Skin presets\`, where the T13-1 minimum and maximum skin presets now are): one VaM eye preset (T11-17)
- A few DAZ lip textures in `samples\` (T11-15 tuning)
- C1: how VaM's eye slots and presets work, which the user is checking
