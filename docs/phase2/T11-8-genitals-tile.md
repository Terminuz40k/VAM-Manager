# T11-8 Genitals tile: spec and backlog split

Replaces the single T11-8 item. Source: the planning doc "Var Manager: Genitals tile and figure morph conversion — plan" (11 Dec 2026), with the user's answers A1–A8. Male figures are out of scope.

## 1. What VaM's genitals tile is (measured)

- VaM's female uses a **third-party genital graft**, a separate mesh from the 21,556-vertex body. It isn't selectable as its own object in VaM. DAZ G2F skins ship nothing for it.
- VaM's default `Custom/Atom/Person/Textures/FemaleBase/genitalsD.png` (4096 px) **is the torso map plus genital paint**. Compared with `FemaleBase/torsoD.jpg`:

| Region | Content | vs torso |
| --- | --- | --- |
| Outside the graft (ears, chest, nipples, …) | torso pixels, never sampled by the graft | identical |
| **Outer ring**: graft islands on the torso layout (fan from mons to perineum, two small patches at the hip creases) | torso layout, so the graft takes torso colour where it meets the body | identical, except an **opening zone** around the vulva and anus |
| **Inner islands**: two islands over the torso layout's belly/navel area | labia, clitoral hood, vaginal canal | replaced by genital paint |
| Gutter | flat fill | different, never sampled |

- The UV template `samples/Genesis2female/UV Maps/G2F GENS (defaultmat).png` shows this layout. **Use it, not the "HIGH RES" one** (user decision A8). The community PSD template in `samples/` is built the same way: a full torso base layer, then painted labia/clitoris/cavity/anus layers.
- VaM's built-in auto-generation blends the torso diffuse with a built-in template that has light pubic hair, and its colour blending is rudimentary (user, A1). **That is the bar to beat.**

## 2. Decisions (user answers)

| # | Decision |
| --- | --- |
| A1 | Must beat VaM's own generator: hair-free donor paint and a proper tone match |
| A2 | The genital mesh isn't selectable in VaM. Masks come from the template; finding the mesh through the plugin is an optional, timeboxed investigation |
| A3 | The user keeps a collection of genitals textures with different islands. Donor is chosen per look, with a default. VaM's `FemaleBase` is only the fallback |
| A4 | If the source skin has genitals painted on its torso map, the genitals tile ignores that paint and uses the donor's |
| A5 | Output is always hair-free; donors are hair-free |
| A6 | Stock skins show no graft seam in diffuse, specular, gloss or normal. Only diffuse is tone-matched; S, G and N islands are copied from the donor unchanged |
| A7 | Female only |
| A8 | Use the standard `G2F GENS (defaultmat).png` template |

## 3. Design

Genitals tile = **converted torso tile (copy) + donor's opening zone and inner islands, diffuse tone-matched to the torso.**

### 3.1 Masks (once per resolution, cached in app data, never in git)

Build three masks at 4096 px, resampled per output resolution:

1. **Graft islands:** threshold the template's wire lines, close small gaps, flood-fill from the outside; everything enclosed is graft. Split into connected islands.
2. **Inner vs ring:** classify each island by VaM's own maps. Inner islands are where `FemaleBase/genitalsD` differs strongly from `FemaleBase/torsoD` (mean ΔE > 10 inside the island). Everything else is the ring. Read these maps from the VaM install path the app already knows; don't copy them anywhere.
3. **Opening zone:** inside the ring, the pixels where `genitalsD` differs from `torsoD` (ΔE > 6), closed, hole-filled, dilated by 24 px × s. It must also cover **the whole inner border of the ring around the vulva**. That border is where the ring meets the inner islands on the mesh, so if donor paint fills both sides, the donor's own continuity carries over and no 3D seam data is needed. Feather the opening zone's outer edge by 12 px × s.

Write a mask review sheet: template overlaid on `FemaleBase/genitalsD`, with the three masks in distinct colours.

**As built T11-8a.** `GenitalMaskBuilder` in `src/VarManager.Textures/Genitals`, job `genital-masks`, `vmtex genitals masks`.

- **Which genitalsD.** VaM's `FemaleBase` folder holds `genitalsD.png` (4096 px, the torso map plus genital paint) and a smaller `genitalsD.jpg` that is white everywhere outside the graft. Only the `.png` matches the torso outside the paint, so it is the one compared; the `.jpg` and any `_backup` file are never read. Both maps are read in place from `<VaM>/Custom/Atom/Person/Textures/FemaleBase`.
- **Graft islands.** Wire lines are opaque template pixels darker than 0.75, thickened by 1.5 px to close gaps. The cells between them are labelled (4-connected); cells reached from the border are outside. The template draws the ring's vulva opening as one large cell, so a flood fill alone would call it graft: an enclosed cell is a **mesh hole** when it touches at least 10 other cells, is at least 6× their median size and at least 2000 px² × s². The graft is everything else, eroded back by the thickening; islands under 400 px² × s² are dropped.
- **Opening zone.** Ring pixels with ΔE > 6 (specks under 64 px² × s² dropped), plus the ring's pixels within 24 px × s of its hole and the hole itself, kept to the ring island that holds the hole (fan with the anus patch; a small difference on a hip-crease patch is not an opening); closed (8 px × s), hole-filled, dilated 24 px × s, kept off the inner islands, and feathered inward over 12 px × s, so the zone's dilated outline is where it reaches 0.
- **Resolutions.** Built at the template's size (4096); other resolutions are area-averaged (whole factors) or bilinear, so edge texels hold fractions. Cached in app data (`TextureCache`), keyed by the SHA-256 of the three files, the options and the resolution; a hit gives the same floats as a build.
- **Result on the test VaM:** 5 islands: 2 inner (mean ΔE 23.4 and 19.7), the fan with the anus patch (8.1, from its paint) and the two hip-crease patches (0.8); 1 mesh hole; opening zone 80,102 px at 4096. The review sheet shows the zone covering the vulva, the anus and the whole inner border.

### 3.2 Donors

- **Sources:** genitals maps found by the texture-set index (T8-1) in the user's library, plus files the user adds. A donor is a VaM-layout genitals set: D required, S/G/N optional (missing ones fall back to the converted torso's maps for the ring, and to `FemaleBase` for the islands).
- **Validation:** a donor must match the template layout. Check that its inner islands differ from its own surroundings and that its ring area looks like skin. Reject with a clear message otherwise.
- **Listing:** name, source package, thumbnail crop of the inner islands and opening zone. One default donor in settings, overridable per look and per job.
- **Hair:** donors are expected hair-free (A5). If the hair detector (T7-3) fires inside a donor's islands, show a warning on that donor; don't auto-clean.

**As built T11-8b.** `GenitalDonorFinder` (Core, `TextureSets/GenitalDonorSources.cs`) finds donors; `GenitalDonorCatalog` and `GenitalDonorCheck` (`src/VarManager.Textures/Genitals`) check them; job `genital-donor-check`; `vmtex genitals donors`.

- **Sources.** VaM's `FemaleBase` (`genitalsD.png`, plus `genitalsS`, `G`, `N` when there; read in place), always listed first as the fallback. From the texture-set index: every set with a genitals diffuse map that was found (once per map; S/G/N from the same set), plus genitals diffuse images in packages (newest version) and in your own loose content that no set lists (S/G/N from the same folder by file name). Maps in VaM's FemaleBase folder are left to the fallback. Added files and folders (settings `genitals.addedDonors`): a file is a diffuse map; a folder is searched with its subfolders, one donor per folder with a genitals diffuse map; `_backup` files are skipped. A path that is gone, or a folder without a genitals diffuse map, is listed with a message.
- **Keys** (stored in settings, user.json and job.json): `Creator.Package:/<entry>` for a package map (no version), the path relative to the VaM folder for loose content, a full path for an added file, `vam:FemaleBase` for the fallback. Compared case-insensitively; full paths are made canonical.
- **Validation** at the donor's size or 2048, whichever is smaller (masks from the T11-8a cache). Refused: a map that isn't square or is under 512 px; a map whose inner islands don't stand out from the skin around them (mean ΔE of the islands from the mean colour of a band 8 to 64 px × s outside the graft, less the band's own, must be at least 6); a map whose ring outside the opening zone isn't at least 60% skin-coloured (L 12 to 97, chroma 3 to 65, hue 0 to 100°). A specular, gloss or normal map of another size than the diffuse is left out with a warning. On the test VaM, FemaleBase scores contrast 17.7 and skin share 1.0; its torso map put in the genitals slot scores 0.8 and is refused.
- **Black or flat surround (fix, VM-267).** Many genitals maps are black, or one flat colour, outside the graft. The band there isn't skin, so the contrast compared the islands with black or paint and good maps were refused (on six real genitals maps: three refused at −9.1, −6.0 and −3.5). The band is now the reference only when at least 90% of it is skin-coloured and its lightness varies (standard deviation of L* at least 0.2; flat paint is below). Otherwise the islands are compared with the donor's own ring skin: ring texels outside the opening zone and at least 12 px × s from the islands' edges, the same measure (islands' mean ΔE from its mean colour, less its own). The report says which reference was used and gives the band's skin share and spread. Real maps: the three refused ones now score 20.6, 27.7 and 36.4 against the ring (band skin share 0.77, 0.68 and 0.06); the three others and FemaleBase keep their band scores (13.0 to 35.3; 17.7); all six sets' torso maps put in the genitals slot are still refused (−0.3 to 1.5, all against the band, whose skin share is 0.99 to 1.0). Two of the six now carry a hair warning (3.9% and 7.6%): one was refused before, so its hair was never searched; its sheet shows real pubic hair above the vulva. The ring alone separates less well than the band: VaM's and the six sets' torso maps, with everything off the graft painted black, score 0.4 to 10.1 against their ring (6.2 for VaM's), while genitals maps score 14.3 to 40.6 against theirs (14.3 VaM's `genitalsD.png`, 17.0 its `genitalsD.jpg`, which is white off the graft). So against the ring the bar is higher, 12, and a torso map with a black surround in the genitals slot is still refused. New tuning: `minBandSkinShare` (0.9), `minBandSpread` (0.2) and `minRingContrast` (12).
- **Hair.** The T7-3 detector runs over the inner islands and the opening zone, leaving out mucosa (a* more than 8 above the median a* of the donor's ring skin, as 3.3 finds it) and a 12 px × s margin along the islands' edges. Without those, the detector read the inner labia folds and the islands' painted edge as strands on FemaleBase. Hair gives a warning and an amber tint in the thumbnail; nothing is cleaned. Rejected donors aren't searched. **Limitation:** FemaleBase's light brown hair on the outer labia isn't found (not darker than the skin; the known limit of the detector, SPEC 8.4), so FemaleBase shows no hair warning.
- **Thumbnail:** the inner islands and the opening zone cropped by the masks, side by side, texels outside them dimmed (a rejected map that can't be cropped shows whole). Results and thumbnails are cached in `<data>\TextureCache\genital-donors` (rebuildable), keyed by the donor's key and inputs, each file's size and time, the mask inputs' hashes and both option sets.
- **Choice:** `GenitalDonorCatalog.Pick` takes the job's donor, then the look's (user.json `genitalDonors`, by the look's texture set key), then the default (settings `genitals.defaultDonor`), then FemaleBase. A chosen donor that is gone or refused falls back to FemaleBase with a plain note. T11-8c's job takes the job's choice as a `donor` parameter (a donor key).

### 3.3 Building the tile (all map types unless noted)

1. **Torso copy:** start each genitals map (D, S, G, N) as a bit-identical copy of the corresponding converted or body-swapped torso map.
2. **Opening zone:** paste the donor's opening zone, feathered (3.1).
3. **Inner islands:** paste the donor's inner islands, not feathered (island edges are mesh seams).
4. **Diffuse tone match (D only):**
   - Apply the T5 chroma-preserving transfer from the donor's skin to the target torso skin, using two masks inside the pasted area:
     - **skin-like:** outer labia, clitoral hood, mons part of the opening zone
     - **mucosa:** inner labia and canal, found by redness (a* above the island's skin median + a threshold)
   - The statistics come from the donor's ring skin versus the target torso's ring skin, outside the opening zone.
   - Skin-like pixels get the full transfer; mucosa gets the same reduced-strength rule T5-6 uses for nipples and lips.
5. **S, G, N:** pasted from the donor unchanged (A6).
6. **Re-pad islands** (rule 4 in CLAUDE.md).

Pubic hair on the **ring outside the opening zone** follows the torso, since it is a copy. If the user cleans the torso with T7, the genitals tile must be rebuilt from the cleaned torso. The job graph handles this: genitals depend on the final torso.

**As built T11-8c.** `GenitalTileBuilder` and `GenitalTileLayout` (`src/VarManager.Textures/Genitals/GenitalTile.cs`), job `genitals-tile`, `vmtex genitals tile`. Details beyond the steps above:

- **Paste weight:** 1 on the inner islands (Inner > 0.5), else the opening zone's feather on the graft (0 outside it, and 0 on the gutter, the vulva opening among it). Texels with weight 0 are the torso's bytes, untouched, apart from the re-pad below.
- **Statistics:** both maps' ring skin is the ring outside the opening zone (Ring > 0.5, Opening 0). The transfer is `ToneTransform.Fit` with chroma on (T5); its L scale is clamped to 0.9 to 1.1, because with T5's 0.7 to 1.3 every converted torso hit the 1.3 limit and the zone came out lighter than the torso round it.
- **Mucosa:** a smooth step round the donor ring's median a* + 8 (softness 4). Mucosa takes the T5-6 reduced rule (feature chroma and darkness kept, `ToneFeatureKeep.LocalLevel` on the donor); skin-like texels take the full transfer; the two blend by the mucosa weight. **Mucosa hue (added):** mucosa takes only half the transfer's hue turn (`mucosaHueShift`, 0 keeps the donor's mucosa hue, 1 turns it like the skin; default 0.5); lightness and chroma still follow the reduced rule. On every donor sample mucosa lies 20 to 30° of hue below its ring skin, but on a pink torso (skin hue about 8° against the donors' 45 to 50°) the full turn of −35° took FemaleBase's mucosa from 26° to −12°, mauve on the sheet, where the pink set's own creator painted it at −2°. With half the turn it lands at 3°. On the torsos near the donors' hue (turns within ±10°) the mucosa moves 5° at most (2 to 4° on the samples).
- **Local match (added):** a global transfer leaves a slow difference between the toned donor and the torso along the feather (the donor's shading isn't the torso's). The tile measures torso − toned on the band where both exist (ring, not inner, opening below 1; torso outliers past 2.5σ in L or chroma left out, so painted marks aren't carried in), smooths it (masked Gaussian, σ 16 px at 4096), fills it across the zone harmonically, and adds it. The inner islands take one constant: the mean offset on the ring within 24 px of the vulva hole. **Outer seam:** where the zone runs past the graft's outer border into the gutter (all round the anus patch, and the vulva's lower sides), its feather lies off the mesh and the paste is at full strength right up to where the graft is welded to the body. So the band of ring texels within 8 px × s of that border (not the vulva hole) is read too, and the paste meets the torso's local level there. Without it, the anus patch came out lighter and yellower than the body round it (seam ΔE 3.1 on the converted G3 with FemaleBase; 0.3 with it). The report gives the seam ΔE (`seamDeltaE`: ring texels pasted within 3 px × s of the border).
- **Torso gaps (added):** a torso texel on the graft that isn't skin (gutter or a border line of a torso in VaM's own layout, or genitals painted on the torso) would be blended into the graft by a plain feather. On graft texels in the feather, the donor's weight is raised towards 1 by how far the torso texel lies from the torso's ring skin (3 to 5 times its spread, in L or chroma). Graft texels outside the zone stay the torso's (the copy); the report counts the ones that aren't skin and warns above 2000 at 4096 px. On the samples: 0 to 1359 gap texels filled (the most on a torso with genitals painted on), and the gutter seen round the anus patch on a torso in VaM's own layout lies off the graft (it's the genitals tile's gutter too), so nothing on the mesh takes it.
- **Placeholder paint (added):** many torso maps in VaM's layout leave the area the genitals tile replaces unpainted: a flat block (grey-blue on the samples) over the mons and over the hip-crease patches, with the skin round it smeared outwards by the creator's padding. VaM's own auto-blend samples that area, which is why its tile looks wrong on such torsos. Those texels are on the genitals mesh, so a copy shows them, and the grey also pulled the tone statistics (the torso's ring skin measured L 75.4, b* 1.5 with the grey in it, against 76.8 and 2.2 without). A ring texel is placeholder paint when the torso there isn't skin-coloured (L 12 to 97, chroma 3 to 65, hue −30° to 100°: wider than the donor check's 0°, since pale pink torsos have skin just below 0°; the samples' blocks lie at −60° to −90°) or is flat (root of the summed Lab variances over 7 × 7 px × s under 0.2; skin on the samples is 0.5 and up at the 1st percentile). Placeholder texels never count in the torso's statistics, the local match or the edge measure, and count as gaps in the feather. A ring island (the fan with the anus patch, or a hip-crease patch) where at least 5% of the texels outside the opening zone are placeholder paint is **taken whole from the toned donor** (weight 1 on all its texels; its smeared skin can't be told from real skin texel by texel): the local match there reads the torso only on the seam band along the island's outer border (not the placeholder texels) and fills the offset across the island, so the island meets the body at the weld. The torso's statistics then add its skin 8 to 64 px × s outside the graft (the body skin the graft is welded to), since the replaced islands' ring no longer counts. The gutter round a replaced island is re-padded like the rest. **This is a narrow exception to the bit-identical ring rule:** it applies only to islands whose torso paint isn't skin; every other island stays the torso's copy bit for bit. On the six genital sample sets the share is 0 to 0.3% on the four painted torsos and 38 to 50% on the two with placeholders, so the 5% line has a wide margin. Placeholder blocks that reach past a graft island (seen at the hip patches) stay: checked against the masks from VaM's genitals template and G2F's Base Female torso UVs on the pink sample, no placeholder texel is left on a graft island or within 2 px of one; the 24 to 46 per patch 2 to 8 px out are the pad's copies of the graft's edge (skin-coloured, only flat); everything beyond the pad's 8 px is off the genitals mesh, and about 2,300 of those texels per hip patch lie on the torso mesh, which VaM draws from the torso tile, so they are the torso map's own problem and the genitals tile can't change them. Options `replacePlaceholders` (default true), `placeholderShare` (0.05), `flatSpread` (0.2); the report gives `placeholderTexels` and `replacedIslands`, and a note says when islands were taken from the donor. When the opening zone's feather lies wholly on replaced islands there is no torso skin left in it to meet, so the graft edge measure isn't taken: `edgeDeltaE` and `edgeDeltaEBefore` are null with a note (they were −1, and the sheet title said NaN), and the sheet title gives the outer seam instead, which is where the paste meets the body there. Measures are only reported; none of them feeds the tile.
- **Compose:** in sRGB, weight·toned + (1 − weight)·torso, with the T5 triangular dither, at the torso's bit depth.
- **S, G, N:** the donor's map where it has one; else VaM's `FemaleBase` `genitalsS/G/N` (noted); else the torso map unchanged (noted). A map the torso set lacks isn't written. On the inner islands the donor's texels are copied exactly; on the feather they're blended (normals renormalized).
- **Re-pad:** the padding islands are the graft islands only; the vulva opening and the rest of the gutter are padded from the graft next to them, and gutter texels beyond the pad's reach of a pasted texel keep the torso's value. The donor's own gutter paint (FemaleBase has white lines in the hole) isn't copied.
- **Donor size:** a donor of another size than the torso is resampled to it, with a note.

### 3.4 Output

- `GenitalsD/S/G/N` with hash names next to the converted or body-swapped set.
- Added to the generated preset by the T8-2 writer, for the genitals texture slots.
- Produced automatically by the Convert tab (T11) and the Body swap tab (T9-5) when a donor default exists, and on demand for any generated look.

**As built T11-8c.** Outputs `<name>_D/_S/_G/_N_<hash>.png`, where `<name>` is the torso map's name up to its last "torso" plus "genitals" (for example `G8_x_torso_D` gives `G8_x_genitals`), plus `<name>_review` (the sheet) and `<name>_report.json` (donor, resolution, the slot each file goes in, the tone numbers, the options, notes and warnings). The T8-2 look job takes the files in its `genitals*Url` slots; with its new parameter `genitalsTile` set it also sets the preset's `autoBlendGenitalTextures` (when the genitals diffuse is set) and `autoBlendGenitalSpecGlossNormalTextures` (when any genitals S/G/N is set) to false, so VaM uses the tile instead of blending the torso in. The Convert and Body swap steps are T11-8d.

**As built T11-8d.** Body swap, Cleanup (torso tile) and Convert have a **Genitals tile** card: the donor picker with thumbnails (refused donors dimmed with the reason, not pickable), the per-look choice (user.json `genitalDonors`; Convert keys it by its skin folder) and the default (settings), and the switch **Build the genitals tile after each run** (on at start when a default donor is set). With it on, each run that makes a torso (a conversion, a body swap or tone match, a neck seam, a torso clean) and each Re-run is followed by a `genitals-tile` job from that run's torso, so the genitals depend on the final torso: a new torso is a new job and a new tile. The card reads the tab's history to say whether the newest torso has its tile with the donor shown; **Build genitals tile now** builds it after a donor change. The template is read from the DAZ files folder. Writing the tile into a staged look waits for a tab that builds looks (T9-4); `GenitalsTileJob.Slots` gives the look job its slots.

### 3.5 Optional: find the genital mesh (timeboxed to one day)

Plugin investigation: look for the graft's mesh among the Person's components, for example a DAZ mesh or skin object whose material is `defaultmat` or whose vertex count isn't 21,556.

- **If found:** dump vertices, UVs, polygons and the vertices welded to the body (same format as T2-5), and compare its rasterized islands with the template masks. Report the differences.
- **If not found:** close it as not possible and keep the template masks.

Nothing else depends on it.

## 4. Backlog items (epic T11, replacing T11-8)

| ID | Item | Acceptance criteria |
| --- | --- | --- |
| T11-8a | Genital masks from template + VaM classification (3.1) | Masks built from `G2F GENS (defaultmat).png` and the user's `FemaleBase` maps; 2 inner islands found; review sheet shows the opening zone covering the whole vulva and anus area and the ring's inner border |
| T11-8b | Donor list (3.2) | Donors found from the index and added files; invalid layouts rejected with a message; default donor setting plus per-look override; thumbnails |
| T11-8c | Build genitals tile (3.3, 3.4) | Ring pixels outside the dilated opening zone bit-identical to the torso tile in all four maps; S/G/N islands bit-identical to the donor; mean ΔE between toned donor skin and torso ring skin under 3; output in preset; review sheet with before/after crops |
| T11-8d | UI: donor picker and genitals step in Convert, Body swap and generated looks | Picker with thumbnails; the genitals tile is regenerated when the torso changes (cleanup, tone) |
| T11-8e | Optional: genital mesh investigation (3.5), timeboxed one day | Mesh dumped and compared, or closed as not possible with what was tried |
| T11-8 | **USER GATE:** genitals tile in VaM | Three looks (one converted G8, one G9, one body swap), two different donors: no visible edge where the graft meets the body, labia colour plausible against the skin, no pubic hair |

Order: T11-8a → T11-8b → T11-8c → T11-8d → gate. T11-8e can run any time and doesn't block anything.

## 5. Inputs already in place

- Template: `samples/Genesis2female/UV Maps/G2F GENS (defaultmat).png`
- VaM's `FemaleBase` maps: in the user's VaM install (read in place)
- Converted test skins: `samples/converted/` and T11 outputs
- **Optional from the user:** 2–3 favourite donor sets in `samples/genitals-donors/<name>/` (D, plus S/G/N if they exist), so T11-8c can be tested with real donors before T11-8b's list is built. Without them, use `FemaleBase` plus donors found by the index.
