# Var Manager Phase 2 backlog: Texture Studio (Jira project VM)

Work top to bottom, one item at a time. Items marked USER GATE stop and wait for the user.
Spec references point to `docs/phase2/SPEC.md`.

Order: T0, T1, T2, then T11 (the legacy converter, already proven by a prototype, so it delivers value first), then T3 fill engine, T4 eyebrows (the riskiest feature), T5 tone match, T6 neck seam, T7 cleanup, T8 output, T9 UI, T10 extras. T11-6 to T11-9 depend on later epics; park them and return when their dependencies are done.

Added 2026-12-11 (user handover): T11-8 is split into T11-8a to T11-8e plus the T11-8 user gate (`docs/phase2/T11-8-genitals-tile.md`), T11-11 to T11-17 convert extras, and epic T13 Skin Builder (`docs/phase2/CONVERT-EXTRAS-AND-SKIN-BUILDER.md`). Work order from there: T11-8a, T11-8b, T11-8c, T11-8d, the T11-8 gate (T11-8e any time), then T11-13 (T11-13a, then T11-13b), T11-11, T11-14, T11-15, T11-16, T13-1, T13-2, T13-3, T13-4, T13-6, T13-7, T13-5, T13-8, T13-9. T11-12 and T11-17 fit in whenever their inputs exist. **Blocked on samples:** T11-17 (a VaM eye preset in `samples\skin-presets\`).

## T0 Phase 2 onboarding

### T0-1 Map Phase 1 integration points

Read the Phase 1 code. Merge docs/phase2/CLAUDE-additions.md into CLAUDE.md. Fill in SPEC section 12 rows for project layout, .var reading API, package index, shared folder protocol, preset writer and UI framework. No feature code.

Acceptance criteria:
- [x] CLAUDE.md contains the Phase 2 rules
- [x] SPEC section 12 has every Phase 1 row filled with file/class names
- [x] Any conflict between the spec and Phase 1 is listed for the user

### T0-2 Answer preset-format open checks

From real presets and scenes in samples/ (or the user's library), find: skin material storable IDs and parameters, texture slot names per zone, the path format for local Custom textures, and how the character/UV set is recorded (O2, O3).

Acceptance criteria:
- [x] SPEC section 12 rows for material storables, UV set record and path format are filled with real examples
- [x] O2 and O3 marked answered or escalated

## T1 Foundations

### T1-1 Projects, image I/O and color

Create VarManager.Textures and VarManager.Textures.Cli. Planar float32 image type; PNG/JPG load, PNG save (8- and 16-bit); sRGB, linear, XYZ and Lab conversions. Image I/O through WPF's built-in codecs (O6, decided in T0-1).

Acceptance criteria:
- [x] Load then save of an untouched 8-bit PNG is bit-identical
- [x] Lab conversion matches reference values within 0.01
- [x] No runtime NuGet package added

### T1-2 Filters

Masked Gaussian (normalized convolution), frequency separation, distance transform with nearest-source index, morphology (dilate, erode, close, fill holes), structure tensor, DoG.

Acceptance criteria:
- [x] Unit tests on synthetic images
- [x] Masked blur never mixes values across a mask boundary (test)
- [x] A 4096 px masked blur runs in under 2 s on the dev machine

### T1-3 Normal map codec

Decode/encode with OpenGL/DirectX toggle, slope space (p, q), renormalize, curvature, in-plane rotation of slope detail.

Acceptance criteria:
- [x] Untouched normal map round-trips bit-identical
- [x] Split into base and detail then recombine: max angle error under 0.5 degrees
- [x] Curvature of a synthetic dome is a single blob at the right place

### T1-4 Job files and CLI skeleton

job.json schema (inputs, parameters, seed, version); vmtex commands wired to run a job; output folder rules (never write next to inputs, hash-named files).

Acceptance criteria:
- [x] Same job.json twice gives byte-identical outputs
- [x] vmtex refuses to write into an input folder or a .var
- [x] Inputs can be plain files or Phase 1 package paths

### T1-5 Review sheets

Relit preview (4 azimuths), before/after comparison sheet with difference heatmap, UV wireframe overlay. Seam strip is added in T6-1.

Acceptance criteria:
- [x] vmtex sheet produces the PNGs in out/review/
- [x] Relit preview of a synthetic bump looks correct from all 4 lights

### T1-6 Job types found by discovery

Shared contract for items built side by side: `JobRegistry.CreateDefault` finds every top-level public `IJobHandler` (each needs a parameterless constructor; one without throws) in VarManager.Textures, so a new job type is a new class and never an edit to `JobRunner.cs`.

Acceptance criteria:
- [x] Every existing job type is still registered (test)
- [x] A new handler class is registered without editing `JobRunner.cs`
- [x] Duplicate type names still fail clearly

## T2 UV data

### T2-1 DSF reader

Reader for DAZ .dsf files (JSON, optionally gzip): geometry (vertices, polylist, material groups), UV sets with polygon_vertex_indices overrides and UDIM offsets, geograft data (vertex_pairs, hidden_polys). SPEC 15.3. Tests find the user's .dsf files through the DAZ library setting or in samples/ (git-ignored) and skip when absent.

Acceptance criteria:
- [x] Loads Genesis2Female.dsf: 21556 vertices, 21098 polygons, 28 material groups
- [x] Loads Base Female, Victoria 4 and Genesis 3 Female UV sets for G2F with correct per-corner UVs
- [x] Loads a Cayman graft with its hidden_polys and vertex_pairs

### T2-2 DAZ library settings and scan

Setting for the DAZ library path. Scan for the figure files and UV sets Phase 2 needs; list available G2F UV sets.

Acceptance criteria:
- [x] Settings page or config entry for the library path
- [x] Scan reports found and missing files with their product names

### T2-3 Rasterized UV maps

From the G2F .dsf and a UV set: island map, surface map, frame map (3D +U/+V directions, texel size in mm) and edge padding per tile and resolution, cached in app data. SPEC 4.2.

Acceptance criteria:
- [x] Island overlay matches the VaM UV templates in samples/
- [x] Padding fills the gutter 8 px x s without touching island texels
- [x] Texel size in mm is plausible across the face tile (sanity range logged)

### T2-4 Seam table

Paired sample points along every island boundary with a partner, named seams (SPEC 4.2). vmtex uv-wire export.

Acceptance criteria:
- [x] Each seam pair maps to the same 3D position within 0.1 mm
- [x] Seam overlay sheet shows face|torso exactly along the neck

### T2-6 Region masks: generated, manual and mirrored

Position map per texel. Generate the region masks from 3D rules over the G2F mesh, rasterized through the UV set (SPEC 4.3); the rules are a data file in cm, not tied to any texture. Manual masks (PNG in the CLI, brush later in T9-2) add to, subtract from or replace a generated mask, stored per UV set or per look in app data. Mirror any mask to the other side of the body through the 3D position (vmtex mask mirror). Done before T2-5, which is optional.

Acceptance criteria:
- [x] Overlay sheets on the VaM UV templates show every generated mask in the right place (areolas, pubic area, brows, face features)
- [x] A mask painted on one nipple, mirrored, covers the other nipple on the overlay sheet
- [x] Mirroring a mask twice gives the original back (within the feather)
- [x] Masks are generated, never committed; missing DAZ files give a clear error naming the file

Deferred to O7 (T11-8): `genital_mucosa` and the genitals-tile part of `pubic_search`; the rules file marks them skipped.

### T2-5 Optional plugin mesh dump

Plugin action that dumps the live Person's vertices and UVs to the shared folder, and a desktop check that compares it with the .dsf UV set. Only needed if a UV set exists in VaM but not as a .dsf. Low priority.

Acceptance criteria:
- [x] Comparison reports max UV and position difference
- [x] Can be skipped without blocking anything

As built: the plugin's **Dump Person mesh (UV check, optional)** button writes the selected Person's figure mesh (base vertex positions unmorphed, UVs with VaM's seam-split UV vertices, schemaVersion 1) to `Saves/PluginData/VarManager/meshdump-<uvset>.json` (docs/bridge.md; writer in `Shared/MeshDump.cs`). `vmtex mesh compare <dump> --figure <.dsf> --uv <UV set .dsf>` runs a `mesh-compare` job: it finds the unit and axis conversion (and a flipped v) that fits, and reports the max and mean position difference in cm and the max UV difference both ways (VaM to .dsf, and .dsf to VaM, which catches a missing seam), with a MATCH or DIFFERENT line (exit code 3) against limits of 0.01 cm and 0.0001 UV. Nothing reads the dump or the report, so skipping it blocks nothing. **Verified in VaM (2026-12-10):** the user dumped a stock female Person with the Base Female UV set from the test VaM; `vmtex mesh compare` against Genesis2Female.dsf and Base Female.dsf gave 21556 vertices, a max position difference of 0.000017 cm and a max UV difference of 0: RESULT: MATCH, so VaM keeps the .dsf vertex order. A second dump with a niche UV set that has no .dsf here matched the positions too (its UVs differ from Base Female, as expected).

## T11 Legacy skin converter

### T11-1 Route registry

Routes V4, G3/G8, G8.1, G9 and G2F character UV sets with their required files and products (SPEC 15.2) and the verified tile tables (SPEC 15.5). Availability from the T2-2 scan.

Acceptance criteria:
- [x] Each route reports available or the missing product by name
- [x] Tile tables are data, not code, and match SPEC 15.5 exactly

### T11-2 Hop A: G2F to source layout

Port the prototype (docs/phase2/converter-prototype/convert.py): rasterize G2F target tiles, interpolate source UVs for normal polygons, project hidden-polygon texels onto grafts (SPEC 15.4). Cache correspondence per route and resolution.

Acceptance criteria:
- [x] Graft projection p99 distance under 0.05 cm on the G3 kit
- [x] Correspondence cache reused on the second run (log shows cache hit)

### T11-3 Hop B: G8 layout to G8.1 and G9

Inverse lookup per G8 UDIM tile with exact barycentrics; G9 graft through its default (G8 layout) UV set; compose with Hop A into one correspondence (SPEC 15.4). Port of chain_g8.py.

Acceptance criteria:
- [x] Under 0.01% of texels without a source triangle on G9
- [x] Composed correspondence samples the source once

### T11-4 Sampling, padding and diffuse end-to-end

Source island padding, bicubic sampling, output padding, coverage report (SPEC 15.8). vmtex convert for diffuse on all routes with review sheets (SPEC 15.10). vmtex convert also wires T11-5's source map assignment: it prints the assignment and its issues, and takes the confirmation flags (choose a file per map and type, take a preset), moved here from T11-5.

Acceptance criteria:
- [x] Prototype parity: mean dE under 0.5 per tile against the prototype outputs in samples/converted
- [x] G8.1 self-test: mean dE under 0.2 against the direct G8 route
- [x] Review sheets for V4, G3, G8, G9 samples generated and checked
- [x] `vmtex convert` prints the source map assignment and takes the confirmation flags (from T11-5)
- [x] `vmtex convert` builds or loads the Hop A correspondence (T11-2) from the job file (route, tile, resolution; cache in app data)
- [x] The G3 kit's crown reads the body map at about 7x magnification (seen in T11-2's sheets): the G3 and G8 review sheets show the crown, checked for a bald look

Note, as run (criteria wording unchanged): parity at 4096 against samples/converted, mean dE 0.27 to 0.41 per tile (V4 highest: 2000 px sources; the prototype truncated to 8 bits where the port rounds). G8.1 self-test at a 2048 output with the remapped G8.1 maps made at the G8 maps' own 4096: face 0.028, torso 0.004, limbs 0.001. With the G8.1 maps made at 2048 it measures 0.427, 0.392, 0.412; a control (the G8 skin redrawn into its own G8 layout at 2048, through the g3 route) measures 0.497, 0.423, 0.412, so that gap is the second resampling of the skin, not hop B (SPEC 15.10 note). A conversion with a cached correspondence takes 7 to 13 s per skin, PNGs and review sheet included.

### T11-5 Source map assignment

Read surface-to-image assignment from a DAZ material preset (.duf); filename and UDIM heuristics as fallback; confirmation via CLI flags (UI in T9) (SPEC 15.6).

Acceptance criteria:
- [x] All sample skins assign correctly by heuristics
- [x] A .duf preset overrides the heuristics (tested on a synthetic preset: no sample preset references images through a channel)

The CLI confirmation flags moved to T11-4 (`vmtex convert`), where the converter first calls the assignment.

### T11-6 Other map types

Specular/gloss/roughness through the same correspondence; normal maps with tangent-frame rotation; bump/height to normal in the target layout (SPEC 15.7). Depends on T1-3 and T2-3.

Acceptance criteria:
- [x] Relit preview of a converted normal map shows no lighting flips across graft areas or tile borders
- [x] Bump-converted normals match the diffuse features' positions

### T11-6a Bump specks where the correspondence folds

About 25 texels over 30° remained on bump-converted normals (G3 face 12, G3 torso 5, V4 torso 4, G3 limbs 4), in clusters of 2–6 texels where the correspondence's derivative changes abruptly between neighbouring texels (a fold). Fix it in the correspondence or the bump path, not by loosening the checks.

Acceptance criteria:
- [x] Bump-path texels over 30° are ≤ 5 per tile on the analytic relief test (the existing T11-6 test)
- [x] The diffuse conversion parity tests are unchanged; no parity tolerance loosened

Note, as built: the correspondence now carries its derivative solved per texel within its own triangles (hop A, composed through hop B; cache format 3), used by the normal-map turn on every route, so G8.1 and G9 normal maps turn slightly differently too. The bump path on hop A routes measures the relief on the source surface itself (each source texel's 3D point, a least-squares fit to its island neighbours) and needs no derivative of the correspondence; where the source layout overlaps itself it keeps the UV-gradient way; measured 0 texels over 30° on every G3 and V4 tile (before: 12, 5, 4 and 4). Hop B routes (G8.1, G9) keep the UV-gradient bump path: their source mesh is G8's shape, not the target's.

### T11-7 Fingernail fix for the G9 route

Fill target nail islands with the fill engine, toned from the source fingertip nail area (SPEC 15.9). Depends on T3.

Acceptance criteria:
- [x] Nail islands no longer soft or smeared on the G9 sample

Note, as built: the fix reads each target nail from the source's fingertip nail area itself (found from the UV data: the hand skin round each nail, through the route's correspondence), mapped by the fill engine's membrane (harmonic fill), then smoothed; the PatchMatch detail fill isn't used, because the G9 sample's nail area holds no texture at nail scale and the only donors (hand skin) are about five times coarser than G2F's nails, so it would paint pores onto the nails (SPEC 15.9 as built). Job parameters `nailFix` (default on for g9) and `nailSmoothing`; vmtex convert `--no-nail-fix`, `--nail-smoothing`.

### T11-8 Genitals tile (split 2026-12-11)

Replaced by T11-8a to T11-8e and the T11-8 user gate below. Spec: `docs/phase2/T11-8-genitals-tile.md` (what VaM's genitals tile is, the user's decisions A1 to A8, and the design). Female only. Order: T11-8a, T11-8b, T11-8c, T11-8d, gate; T11-8e can run any time and blocks nothing.

### T11-8a Genital masks from the template and VaM's maps (VM-266)

Section 3.1: graft islands from `G2F GENS (defaultmat).png` (not the HIGH RES template), inner islands vs ring by comparing VaM's `FemaleBase/genitalsD` with `FemaleBase/torsoD` (read in place from the VaM install), and the opening zone. Masks at 4096 px, resampled per resolution, cached in app data, never in git.

Acceptance criteria:
- [x] Masks built from the template and the user's `FemaleBase` maps
- [x] 2 inner islands found
- [x] Review sheet shows the opening zone covering the whole vulva and anus area and the ring's inner border

As built: library `GenitalMaskBuilder` (`src/VarManager.Textures/Genitals`), cache `GenitalMaskCache` (app data, keyed by the SHA-256 of the three input files, the options and the resolution), job `genital-masks` and `vmtex genitals masks --template <png> --vam <VaM folder> --out <folder>` (or `--female-base`, or `--data` for the VaM folder in settings; `--save` keeps the job with paths relative to its folder). VaM's `genitalsD.png` is the map used (the torso plus genital paint, 4096 px); `genitalsD.jpg` is white outside the graft and isn't read, nor is any `_backup` file. On the test VaM: 5 islands (2 inner: mean ΔE 23.4 and 19.7; 3 ring: the fan with the anus patch at 8.1, the two hip-crease patches at 0.8), 1 mesh hole (the ring's vulva opening). Added to the spec's steps (docs/phase2/T11-8-genitals-tile.md 3.1 "As built"): a mesh hole is told from a face by size against the cells around it, and the opening zone is kept to the ring island that holds the hole (a stray difference on a hip patch was in it otherwise).

### T11-8b Donor list (VM-267)

Section 3.2: donors from the texture-set index and files the user adds; layout validation; default donor in settings with a per-look and per-job override; thumbnails; a hair warning when the T7-3 detector fires inside a donor's islands. VaM's `FemaleBase` is only the fallback.

Acceptance criteria:
- [x] Donors found from the index and added files
- [x] Invalid layouts rejected with a message
- [x] Default donor setting plus per-look override
- [x] Thumbnails

As built: `GenitalDonorFinder` (Core) finds donors: VaM's FemaleBase (fallback, always first), sets and lone genitals diffuse images in the texture-set index, and added files and folders (settings `genitals.addedDonors`). `GenitalDonorCatalog` (`src/VarManager.Textures/Genitals`) checks each against the T11-8a masks (square, at least 512 px, inner islands at least ΔE 6 from the skin around them, ring at least 60% skin-coloured; S/G/N of another size left out with a warning), runs the T7-3 hair detector over the islands and opening zone (mucosa and island edges left out; hair is a warning, never cleaned), and caches results and thumbnails in `<data>\TextureCache\genital-donors`. Choice: job, then look (user.json `genitalDonors`, by texture set key), then default (settings `genitals.defaultDonor`), then FemaleBase; a gone or refused choice falls back with a note. Job `genital-donor-check`; `vmtex genitals donors --template <png> [--vam <VaM>] [--data <VarManagerData>] [--add <path>]... [--default <key>] [--out <folder>]` writes the list sheet. FemaleBase's light hair on the outer labia isn't found (detector limit). Details: docs/phase2/T11-8-genitals-tile.md 3.2 "As built".

Fix (VM-267, after merge): genitals maps that are black or flat colour outside the graft were refused as "the same skin as around them" (three of six real genitals maps). When the band outside the graft isn't skin (under 90% skin-coloured, or flat: L* spread under 0.2), the inner islands are compared with the donor's own ring skin instead, with a higher bar (contrast 12, not 6), because torso maps with a black surround score up to 10 against their ring. All six real maps pass (two with a genuine hair warning); FemaleBase and the torso maps in the genitals slot score as before, and VaM's and the six sets' torso maps with a black surround are refused. Tests: `GenitalDonorSurroundTests` (black, grey, flat skin-coloured and half-black surrounds pass; torso, plain skin and blank maps with them are refused; faint paint passes against the band but not against the ring), `GenitalDonorSamplesRealFileTests` (`samples/Genital skin samples/`: genitals maps usable; torso maps refused, also with a black surround), and a cache entry from the older check is checked again.

### T11-8c Build the genitals tile (VM-268)

Sections 3.3 and 3.4: torso copy (D, S, G, N), the donor's opening zone (feathered) and inner islands (not feathered), diffuse tone match with the T5 transfer (skin-like full strength, mucosa at the T5-6 reduced rule), S/G/N from the donor unchanged, re-pad. Outputs `GenitalsD/S/G/N` with hash names, written into the generated preset.

Acceptance criteria:
- [x] Ring pixels outside the dilated opening zone bit-identical to the torso tile in all four maps (except a ring island where the torso has placeholder paint, taken whole from the donor: see below)
- [x] S/G/N islands bit-identical to the donor
- [x] Mean ΔE between toned donor skin and torso ring skin under 3
- [x] Output in the preset
- [x] Review sheet with before/after crops

As built: `GenitalTileBuilder` (`src/VarManager.Textures/Genitals/GenitalTile.cs`), job `genitals-tile`, `vmtex genitals tile --template <png> --torso <D> [--torso-s/-g/-n <map>] (--vam <VaM> | --data <VarManagerData>) --cache <folder> --out <folder> [--donor <key or path>] [--add <path>]... [--name <name>] [--param k=v]... [--save <job.json>]`. Writes `<name>_D/_S/_G/_N`, a review sheet and `<name>_report.json`; S/G/N come from the donor, else FemaleBase's, else the torso's (noted). The donor is picked with `GenitalDonorCatalog` and refused donors stop the job; a donor of another size is resampled. Four additions to the spec's steps: the L scale of the T5 transfer is clamped to 0.9 to 1.1 (T5's 0.7 to 1.3 hit 1.3 on every converted torso and left the zone lighter), and a smooth local match (torso minus toned donor along the feather, filled across the zone) takes the slow shading difference out of the graft edge; where the torso isn't skin on the graft inside the feather (gutter, or genitals painted on the torso), the donor's weight is raised towards 1 there instead of blending it in; and where the zone runs past the graft's outer border (round the anus patch, where its feather lies in the gutter), the local match also reads the torso along that border, so the paste meets the body there. The donor is pasted on the graft only, never on the gutter. The look job's new `genitalsTile` parameter sets `autoBlendGenitalTextures` and `autoBlendGenitalSpecGlossNormalTextures` to false in the preset. Measured (ring skin ΔE before → after, graft edge band ΔE before → after), FemaleBase and a darker synthetic donor on the converted G3, G8, G9 and V4 torsos and two Cleanup sample torsos: ring 0.02 to 0.12 on all 12 pairs (before 1.05 to 37.0); edge 0.12 to 0.52 except G9 (2.0: that torso has genitals painted on, and its dark shading outside the zone stays, since the ring there is the torso's copy); outer seam (graft border in the zone, where the torso is skin) 0.06 to 0.48 (before 1.1 to 37.5; 3.1 on the converted G3 with FemaleBase without the seam band). Details: docs/phase2/T11-8-genitals-tile.md 3.3 and 3.4 "As built".

Follow-up (placeholder torsos): many torso maps in VaM's layout leave the area the genitals tile replaces unpainted, with a flat grey-blue block on the mons and on the hip-crease patches and smeared skin round it; a copy put those on the genitals mesh, and the grey pulled the tone statistics. Placeholder paint (not skin-coloured, or flat) is now kept out of the statistics and the local match, and a ring island where at least 5% of the texels outside the zone are placeholder paint is taken whole from the toned donor, meeting the torso at its outer seam (narrow exception to the bit-identical ring rule, which still holds for every other island). On the six genital sample sets: the two with placeholder paint go from 87,000 and 75,000 non-skin ring texels in the tile to 0, ring skin ΔE 0.1 and 0.2, outer seam 0.07 and 0.05; the other four are unchanged (no island replaced). Review sheets now also show the ring fan and a hip-crease patch with the graft outline. Review fixes: mucosa takes half the transfer's hue turn (`mucosaHueShift`, default 0.5), so on the pink torso FemaleBase's mucosa lands at hue 3° (its creator's own: −2°) instead of mauve −12°, other sets move 5° at most; the graft edge is reported as n/a (null in the report, with a note) when the feather lies wholly on replaced islands, and the sheet title adds the outer seam; the grey left at the hip patches was checked against the UVs and lies off the genitals mesh. Tests: `Placeholder_paint_on_the_ring_is_replaced_and_kept_out_of_the_statistics`, `Where_the_feather_lies_on_replaced_islands_the_graft_edge_is_reported_as_not_measured`, `A_report_with_nothing_measured_says_n_a_not_NaN`, `Mucosa_takes_only_a_share_of_the_hue_turn_on_a_torso_of_another_hue`, and the real-file test runs over `samples/Genital skin samples/<set>/` when present.

### T11-8d UI: donor picker and genitals step in Convert, Body swap and generated looks (VM-269)

Acceptance criteria:
- [x] Picker with thumbnails
- [x] The genitals tile is regenerated when the torso changes (cleanup, tone)

As built: a **Genitals tile** card on Body swap, Cleanup and Convert (`StudioGenitalsStepViewModel`, `GenitalDonorListViewModel` in `src/VarManager.App/TextureStudio/StudioGenitals.cs`). The donor list is VaM's FemaleBase, the donors the texture-set index knows and the files you added (settings `genitals.addedDonors`; **Add donor file…**), each checked by `GenitalDonorCatalog` (T11-8b, cached) and shown with its thumbnail; a refused donor is dimmed, says why and can't be picked. Picking a donor stores it for the look (user.json `genitalDonors`; on Convert, keyed by the skin folder as `folder:<full path>`, the same key the history uses; with no look picked, the pick becomes the default); **Make default** sets settings `genitals.defaultDonor` (FemaleBase is stored as no default); **Use the default** forgets the look's donor. No new data fields. The switch **Build the genitals tile after each run** is shared by the tabs and starts on when a default donor is set (spec 3.4), else off. When it is on, Run (and Re-run from the history) builds a `genitals-tile` job (T11-8c) after the tab's job, from the torso that run made (`GenitalsTorsos`: Convert's `<name>_torso_D/S/G/N` per output set; body-swap's report; a tone match alone (toned torso diffuse, or the body set's with direction face); a neck seam alone; a clean of the torso tile), with the donor for the look, in its own folder under `TextureStaging\studio\<tab>` and its own history entry; the tab's own review sheet stays. A new torso (another clean, tone strength, direction) has another hashed file name, so its tile is a new job: never left stale. The card reads the history to say whether the newest torso has a tile with the donor shown; after the switch was off or another donor was picked, **Build genitals tile now** builds it without running the tool again. The genitals UV template is read from the DAZ files folder (`GenitalTemplate.Find`: `G2F GENS (defaultmat).png` anywhere under `VarManagerData\DAZ files`); without it, or without the VaM folder or FemaleBase maps, the card says what to do and nothing is built. Cleanup on the face or limbs says the tile is built from the torso. `GenitalsTileJob.Slots` reads a run's genitals slots for `LookJob.Create(..., genitalsTile: true)`; no tab builds a generated look yet (T9-4), so writing the tile into a staged look's preset waits for that, as for the torso (staging stays `vmtex look --stage`). Tests: `GenitalsStepTests` (App), `GenitalTileTests` (slots into the look job). Review: `out/review/T11-8d/` (`GenitalsStepReview`, `VM_REVIEW=1`), and the tile on the converted G8 sample torso with FemaleBase (ring skin dE 4.2 to 0.0, graft edge 1.9 to 0.5).

### T11-8e Optional: genital mesh investigation, timeboxed one day (VM-270)

Section 3.5. Nothing depends on it.

Acceptance criteria:
- [ ] Mesh dumped and compared, or closed as not possible with what was tried (waits for the user's graft dump from VaM)

As built (the dump and the compare are ready; the criterion waits for the user's dump). **What VaM's API shows** (read from `Assembly-CSharp.dll` of VaM 1.20): the character's skin mesh (`DAZCharacter.skin.dazMesh`) is a `DAZMergedMesh` (the T2-5 dump already reported `targetMesh` for a stock female Person), with public fields `targetMesh` (the figure), `graftMesh` and `graft2Mesh` (the grafts), plus `numGraftBaseVertices`, `startGraftVertIndex`. Every `DAZMesh` has public `materialNames`, `UVPolyList` / `basePolyList` (`MeshPoly`: `vertices`, `materialNum`), `meshGraft` (`DAZMeshGraft`: `vertexPairs` of `vertexNum` → `graftToVertexNum`, and `hiddenPolys`) and `graftTo`. So the graft is reachable from a plugin. **Plugin:** the button **Dump genitals graft mesh (optional)** (under the T2-5 button) writes `meshdump-survey-<uvset>.json` (every DAZ mesh on the Person: role, vertex and polygon counts, welds, materials) and `meshdump-graft-<uvset>.json` (and `graft2-` when there is one): the graft in the T2-5 format plus `materialNames`, `polygons`, `polygonMaterial`, `welds`, `hiddenPolygons`, `graftToBaseVertexCount` (docs/bridge.md; additive, schemaVersion stays 1). Compiles against the real VaM (`tools/check-plugin.ps1`). **Desktop:** `MeshDumpFile` reads the new fields; `GraftMeshComparison` (`src/VarManager.Textures/Genitals/`) rasterizes the `defaultmat` polygons (all polygons when no material has that name; polygons in another UV tile moved into 0..1) at the template's size and compares them with the template's graft islands as the masks use them (`GenitalMaskBuilder.GraftFromTemplate`): islands of both with the share the other covers, texels that disagree beyond a tolerance (4 px at 4096), IoU, where the welded vertices fall, and RESULT: MATCH (differences at most 1 % of the template's graft) or DIFFERENT. Job `graft-compare`, `vmtex mesh graft-compare <dump> --template <G2F GENS (defaultmat).png> [--out]` (default `out/review/T11-8e`, exit code 3 when different), writing the report and a review sheet (grey both, red mesh only, blue template only, yellow mesh wire, magenta welds; close-up). Tests: `GraftCompareTests`, `GraftCompareCliTests` (procedural layout of `GenitalLayout` and a synthetic graft on its grid). **Next:** the user presses the button on a stock female Person and the comparison is run on the dump; if it differs, the masks can be built from the mesh instead (a follow-up, not part of this item).

### T11-8 USER GATE: genitals tile in VaM (VM-160)

Acceptance criteria:
- Three looks (one converted G8, one G9, one body swap), two different donors: no visible edge where the graft meets the body, labia colour plausible against the skin, no pubic hair (user check)

### T11-9 Batch conversion and converter user gate

Convert a folder of skins in one job; outputs go into the texture set index (T8-1 when available). USER GATE: user checks a real G8.1 skin, the G9 sample and converted normal maps in VaM.

Acceptance criteria:
- Batch run converts every skin it can and lists the ones it skipped and why
- User approves in VaM or follow-ups logged

### T11-10 Convert tab: pick between several images for one map, or convert them all

User feedback on 0.9.11: a skin folder with two face textures (two make-up variants, say) couldn't be converted on the Convert tab; the assignment stopped as ambiguous with no way to choose.

Acceptance criteria:
- [x] For each map and type where several images fit (any route map, any map type), the source list shows a picker with the candidate files (with thumbnails) and a "Convert all" choice. Picking a file passes it as an override and the run goes ahead
- [x] "Convert all" runs the conversion once per candidate, as variants: each output set gets its own name suffix (from where the file names differ, else 1, 2, ...), shares the other maps, and reuses the cached correspondence. Each set is a separate result (its own name stem, review sheets and report). Several "Convert all" slots pair by suffix when their suffixes come from the names and match, otherwise every combination, at most 8 sets; a specular, gloss or roughness slot that other converted maps lack is left out with a note
- [x] Choices are in job.json as additive fields (a pick is the input itself; "Convert all" is the `variants` parameter) and reachable from `vmtex convert` (`--map <map>[:<type>]=*`). Same job file, byte-identical output. Old convert jobs still load (test)
- [x] Rescanning the folder shows the pickers again, preselected with the last choice for the same files (kept while the app runs; other candidate files ask again)
- [x] Tests: two face diffuse images are blocked without a choice and convert after picking one; Convert all writes two complete output sets with different names and the shared maps byte-identical; a picker appears for an ambiguous non-face slot (view model test)
- [x] A folder with only some maps (for example only the face) converts those maps: a map without a diffuse image is a note ("No torso image: the torso map won't be converted"), the tiles that read it are left out (listed on the tab and in the report), and only a folder with no diffuse image at all is blocked. Same in `vmtex convert`; a look staged from such a run carries only the converted zones
- User checks in the app with the folder that failed

Note, as built: staging converted outputs as looks doesn't exist yet (no Texture Studio tab stages); each set's files carry their own name stem (`<name>_<suffix>_face_D_<hash>.png`), so when staging lands each set is its own look. The preview shows the first set's files and says so (corrected 2026-12-12).

**Rework (VM-258, user check of 0.9.13).** The check failed: with two heads to convert, the torso and limbs the two sets share were written twice; the outputs had new names instead of the source files' names; and the set's make-up faces, lip maps and eye maps were left out without a word.

Acceptance criteria:
- [x] A map several sets share is converted and written once; every set is still listed complete (job report, the run's record, preview, genitals step, Skin Builder tray) and points at the shared file
- [x] Outputs keep the source file's name: `<source file>_<hash>.png`, with `_N`, `_S`, `_G`, `_R` for the other map types; source files with the same name keep apart by their folder's name; a tile made from several files keeps the old naming. Nothing in the app reads a tile or map type from these names: the run's record says it
- [x] Old job files write the same files under the same names (the new behavior is in additive job parameters: `shareMaps`, `names`, `classRules`)
- [x] Whole set with two characters: each has its own plain face, make-up and lips go with the head of the same name, a file that names neither goes on the head it is most alike, and the list says which head is used. A set with one head converts to the same images as before
- [x] Reflection images are skipped, by a rule that isn't about one set's names
- [x] Map by map: when the folder also holds make-up, lip or eye files, the tab says so in one line and points to **Whole set**
- [x] Tests: shared once, naming, name clashes, two characters, old jobs unchanged, a reflection image skipped, a single-head set unchanged; the T11-10 sample's classes and heads (skipped when absent)
- [ ] User checks in the app and in VaM with the folder that failed

After the review: a second head counts as a character only when it comes out with the same body maps as the others, its own or shared; otherwise it is a make-up face of the character the body is named for, with its detail map as before. When the two share the whole body the names can't tell, so the list says how to class the second head as make-up. A plain lip map is no longer offered for the Face Diffuse slot. The preview and the folder notice say when a folder holds several skins and whose maps are used, and a damaged record gives one plain notice.

Note, as built: SPEC 15.6 "As built (T11-10 rework)".

### T11-11 Eye surfaces in every route (VM-271)

Spec: `docs/phase2/CONVERT-EXTRAS-AND-SKIN-BUILDER.md` section 2. Irises, Pupils, Sclera, Cornea and Lacrimals in every route's tile tables (Hop B with G8 UDIM 1006 and 1007); one image in the G2F base eye layout, 2048 px by default (4096 optional); a per-job and per-look "convert sclera" switch.

Acceptance criteria:
- [x] The G8, G3 and G9 samples convert with irises centred in the target discs and pupils aligned within 1% of the disc radius
- [x] Review sheet: converted map with the G2F eye wireframe overlay

Note, as built: every route's tile table has an eye section (data, SPEC 15.5 "Eye surfaces"); an eye map converts on its own into one image in the G2F eye layout (2048 px, 4096 optional), from `vmtex convert --eyes`, a convert job's map `eyes`, or a set job's `eyes` class (named after the eye file). "Convert sclera" per job and per eye input, off giving the iris half with a neutral or transparent sclera half. Hop B registers the G3 eye layout's discs onto G8 base's (both measured from the UV data at run time) and reaches past G8's gaps; without it the G9 pupil came out magnified 2.3 times with a ring. How the 1 % criterion is read and tested: the pupils as painted in these samples already sit 2.08 % to 3.41 % of the radius off their own UV disc centres, so no conversion can put them within 1 % of the G2F disc centre. The test holds the geometry to 1 % instead: each G2F disc centre must read within 1 % of the radius of the source layout's own disc centre, and the output's painted pupil may be at most 1 % of the radius further off its disc centre than the source's painted pupil is off its own. Measured at 2048 on the G8, G3 and G9 samples: the disc centres read 0.14 % to 0.16 % off; the fitted iris circles sit 0.24 % to 1.29 % off centre (held to 5 %, the limbus is soft); the painted pupils are 0.36 % to 2.41 % off, against the source's own 2.08 % to 3.41 % (closer than the source's on G3 and G9; on G8 the right eye 2.40 % against 2.31 %, 0.09 % more). Every texel finds a source. Old jobs convert as before (test: a job without the eye map writes the same skin bytes). Review sheets in `out/review/T11-11/`. Details in SPEC 15.9 (As built T11-11). The Convert tab's own eye controls are not part of this item (the set review list, T11-13b, shows eye maps with their class).

### T11-12 Radial fallback for unknown eye maps (VM-272)

Circle fit for iris and pupil, radial remap into G2F's iris discs, circles confirmed once per pack. Fits in whenever its inputs exist.

Acceptance criteria:
- [x] A loose iris image converts with no route selected
- [x] Circle overlay shown for confirmation

Note, as built: `vmtex eyes-radial <images|folders|packages>` and job type `eyes-radial`. Without `--confirm` it fits the circles on the pack's first image, prints them (also in the `--circles` text form) and writes a circles picture per image (pupil red, iris green), nothing converted; `--circles px,py,pr,ix,iy,ir[;...]` corrects them, `--daz <folder> --confirm` converts. The job holds the pack's circles in `circles` (texels of the first image, scaled to same-shaped images, another shape refused); a job without them fits and writes the fitted circles into its job copy, so re-running the copy gives the same bytes (test). The circle fit (`EyeCircleFit`): gradient Hough on a working copy of at most 512 px, the pupil as the innermost clearly-brighter-outwards ring in log luminance, the iris as the ring outside it best by contrast times the fibre texture lost across it, its centre tried at nearby peaks (pupils painted off-centre), widened to the outer edge of a plain painted ring round the fibres (a darker grey ring, then the map's black: both steps the same way and the band smooth), one or two eyes; then refined at full size on 360 rays with a robust circle fit. On procedural irises (centred, off-centre pupils, small and large pupils, soft pupil edge, two eyes, a DAZ-style layout with sclera discs as decoys, an iris inside a grey ring, an iris on a sclera disc) the iris centre is found within 0.01 % of its radius, the iris radius within 0.5 %, the pupil within 0.03 %. The remap (`EyeRadialConverter`) uses G2F's iris discs measured from the G2F mesh and UV set at run time (visible pupil from the iris mesh's inner hole, limbus from the sclera's front opening): pupil to visible pupil, the band between the circles to the band up to the limbus, past the limbus outwards from the iris circle at the band's scale (the ring hidden under the sclera); the sclera half neutral or transparent. On the G8, G3 and G9 samples treated as unknown (2048 px): the fit finds both irises, centres 0.76 % to 1.86 % of the limbus radius off their own layout's disc centres; the converted pupils sit 0.01 % to 0.64 % of the limbus radius off VaM's disc centres (the routes of T11-11: 0.18 % to 3.10 %, since they keep the pupils as painted); mean ΔE76 to the route result over the visible iris 6.5 to 7.0 (G8, G9) and 10.2 to 10.7 (G3, whose fibrous iris is painted inside a plain grey ring: the fit takes the ring's outer edge, 1.18 of its layout's limbus, so the ring shows whole; taking the fibres' edge, 0.86, stretched the fibres and lost the ring, ΔE 12.9 to 14.2). Review sheets in `out/review/T11-12/`. Details in SPEC 15.9 (As built T11-12). The Convert tab's own controls for it are not part of this item.

### T11-13 Bulk set job (VM-273) (split 2026-12-11)

One job converts a whole texture set (folders or a package), route chosen once, every image classified by name and layout, the classification reviewed and fixed in a list before running, all on the shared cached correspondence; output names keep the source names. Bump becomes normal, specular converts too (T11-6). Extends T11-9 and T11-10. The backbone for the items below.

Split, as it is more than a day of work: T11-13a the job, the classifier and `vmtex convert-set` (review and fixes in job.json and on the command line); T11-13b the review list on the Convert tab.

### T11-13a Bulk set job: classifier, job and vmtex (VM-273)

Acceptance criteria:
- [x] A V4 set with several makeups, lips and eyes converts in one run
- [x] The log lists every file with its class and result
- [x] The classes are reviewable and fixable before running: printed by `vmtex convert-set`, corrected with `--class <file>=<class>`, held per file in job.json (`classes`, additive; an empty entry is classed at run time). Same job file, byte-identical output; old convert jobs still load and convert as before (test)

Note, as built: the V4 sample holds a face, torso and limbs map, an eye bump map and a teeth map only; the end-to-end test adds three make-up faces painted on the real face, two lip maps cut from it and two procedural eye maps (12 files: 8 converted, the 3 eye maps and the teeth skipped with their reasons). The G8 sample's real lip map classes by name and by layout; its eye map by name (its half-black sclera discs pair too weakly for the layout check, which finds the G3, G9 and V4 eye maps). Classes, layout statistics and the plan are in SPEC 15.6 (As built T11-13a). Make-up faces and lip maps convert diffuse only, on the tiles that read their map, named after their own files; lip outputs are black outside the lip map's own texels; eye maps were listed and skipped until T11-11, which converts them.

### T11-13b Convert tab: review list of a set's classes

Acceptance criteria:
- [x] The Convert tab can convert a whole set (a folder or a package): one row per image with its thumbnail and a class picker (the classes of the route), preselected with the classifier's class and its reason; a changed class goes into the job's `classes`
- [x] Theme values only from Theme.xaml; the Convert tab guide and docs/UI.md describe the steps
- [x] View model test: a class changed in the list ends up in the job

Note, as built: the Convert tab has two modes, **Map by map** (as before) and **Whole set**. In whole-set mode the source box takes a folder (with its subfolders) or a .var package (**Package…**); the images are collected with `SetSources` (preset and scene thumbnails in a package left out) and read through the job input reader (a package entry is read in memory, the package never changed). Each image is decoded once per source, off the UI thread: its layout statistics and a thumbnail of at most 96 px, frozen, shown at 64 px. A route change classes the kept statistics again (a class the user changed stays when the new route has it). The list (`ConvertSetListViewModel`, `ConvertSetListView.xaml`) shows the file name, the classifier's reason (or "Changed by you. Found: ..."), and a picker of `SetClass.All(route)`; a changed row is outlined in the accent colour; **Reset classes** goes back to the classifier's. The job is the T11-13a set job: the readable images as inputs, `classes` with the user's changed classes and the others empty (classed at run time the same way, so the set report keeps the classifier's reasons), `name` as `vmtex convert-set` names it (the words the plain maps' names share, else the folder's or package's name). An image that can't be read is listed with why and left out of the job. Sources lists the output sets (`SetPlan`) and what is left out. Run, results and history are those of any Convert run (history per source path); the review sheet shown is the set review sheet, and after a run each row shows its file's result from the set report (cleared when a class changes). A source with more than 400 images is refused (a drive or library chosen by mistake), and choosing another source while one is read cancels the old read. On the V4 sample, the list classes the face, torso and limbs as plain diffuse and leaves out the eye bump and the teeth map, as T11-13a's `vmtex convert-set` does. Review renders: `out/review/T11-13b/` (synthetic skins).

### T11-14 Makeup outputs (VM-274)

Per makeup face: the full converted makeup face, and a makeup detail map (4096 RGBA PNG on the face layout, alpha where it differs from the set's plain face). Skipped with a message without a plain face.

Acceptance criteria:
- [x] On a sample set, the detail map over the plain face reproduces the makeup face within mean ΔE 3 inside the alpha area
- [x] No visible halo at the alpha edge in the review sheet

Note, as built: a set job (T11-13a) writes, besides each make-up face converted in full, `<file>_face_detail_<hash>.png` (RGBA, straight alpha, the job's resolution, default 4096) and its review sheet; job parameters `makeupDetail`, `makeupThreshold` (ΔE, default 5), `makeupClose` (default 6 px at 4096), `makeupFeather` (default 12 px at 4096), and the same `vmtex convert-set` options. Alpha 1 where the blurred Lab difference is above the threshold (specks dropped, closed), with a fade-out that follows the difference down to 0.3 × the threshold (a cut at the threshold showed as a ring in the first review run); colour = the make-up face at alpha 1, unmixed from the plain face at partial alpha, carried outwards under low and zero alpha and in the gutter, so filtering in VaM brings no fringe. A set without a plain image of the make-up's map, or without the face tile, skips the detail map and the set report says why. The V4 sample has no make-up faces, so the test paints two on its real face and saves them as JPEG. Measured at 2048: mean ΔE 0.25 and 0.26 inside the alpha, gutter included; 0.19 to 0.21 at the 1/2, 1/4 and 1/8 mipmaps. Review sheets in `out/review/T11-14/`. Details in SPEC 15.7 (As built T11-14). Which VaM slot (Detail or Decal) and VaM's blend are checked in VaM at the Skin Builder gate (T13-9).

### T11-15 Lip detail maps (VM-275)

Lip map through the face route, written as a 4096 RGBA PNG for the face Detail slot (Decal selectable); default alpha from the G2F `Lips` surface, option for the whole source rectangle. Tuning waits for the user's DAZ lip samples; the code can be built first.

Acceptance criteria:
- [x] The lip map over two different converted faces shows no rectangle edge (review sheet)
- [x] Output is PNG with alpha

Note, as built: a set job (T11-13a) writes, besides each lip map converted on the face tile, `<file>_face_detail_<hash>.png` (RGBA, straight alpha, the job's resolution, default 4096; `lipSlot` decal names it `_face_decal_`, same pixels) and its review sheet. The rectangle is the lip map's non-black bounding box; on the tile, the texels whose source position lies inside it, 4 source pixels (at 4096) in from its edge, through the conversion's own correspondence. Alpha (`lipAlpha` lips, default): VaM's Lips surface, read from the G2F UV data at run time, at full strength out to `lipDilate` past its edge (default −4 texels at 4096: inside it) and a smoothstep down to 0 over `lipFeather` (default 8), so the fade straddles the edge, times a smoothstep in from the landed rectangle's edge, 0 on its last texel: the alpha is 0 before the rectangle ends. `lipAlpha` rectangle: all of the landed rectangle, feathered in from its edge (a tile without a Lips surface falls back to it, and the report says so). Colour: the lip map inside the rectangle, carried outwards under low and zero alpha and in the gutter, so filtering brings no black from the lip map's ground. `lipDetail` false writes none; the converted maps are the same bytes either way. Tested on the G8 sample's real lip map (the only lip map in `samples/`; the other DAZ lip samples the user will add are still to come, so the defaults aren't tuned on them): its rectangle covers all of the Lips surface; on the face tile's islands the alpha is 0 on and next to the lip map's black ground, and the layer over the set's own converted face and over the G3 and V4 samples' converted faces is exactly the face wherever the alpha is 0. In the review sheets (`out/review/T11-15/`) no rectangle edge shows over any of the three faces. The plan's defaults (grown 16, feather 8) showed a clear ring of the G8 skin round the lips over the G3 and V4 faces, so after that review they were replaced by −4/8: the ring is gone, the lips stay fully covered, and only a faint 1 to 2 texel light rim along the upper lip's edge remains (the source painting's own soft lip line); the rectangle option shows the rectangle as a soft patch of the source's skin over a different face, as expected. VaM's blend of the Detail and Decal slots is checked at the Skin Builder gate (T13-9). Details in SPEC 15.7 (As built T11-15).

### T11-16 Merge layers (VM-276)

A lip detail map and a makeup layer alpha-composited, in a chosen order, into one face detail PNG.

Acceptance criteria:
- [x] The merged PNG equals compositing the inputs in order (pixel test)
- [x] The result is listed in the Skin Builder tray (delivered with T13-2: the tray isn't built yet; the merge writes what the tray needs, see below)

Note, as built: job `merge-layers` and `vmtex merge-layers <bottom> <layer>... <top> --out <folder>` merge any number of RGBA layers on the face layout, bottom first, with straight-alpha "over" in float32 (`A' = a + A·(1 − a)`, `C' = (a·c + A·(1 − a)·C) / A'`; alpha 0 passes through and alpha 1 replaces, bit for bit; an input without alpha is opaque). Colour under merged alpha 0 is filled from around it (push-pull), so no halo; the inputs' alpha is already padded into the gutter by the tools that made them and "over" keeps it. Inputs of another size (same aspect ratio) are resampled to the largest, or to `resolution`, on premultiplied colour, and the report says so. Writes `<name>_face_detail_<hash>.png` (8-bit, or `bitDepth` 16), the review sheet, and `<name>_merge_<hash>.json` for the Skin Builder tray: `kind` `faceDetail`, the output, and the layers in order with their inputs and SHA-256. Pixel tests against a reference in double; on the V4 sample at 4096 the merged map over the face is within mean ΔE 0.003 (largest 0.57, 8-bit rounding) of the layers stacked. No Texture Studio UI here: the Skin Builder (T13) hosts it. Details in SPEC 15.7 (As built T11-16).

Note (T13-2): the tray lists a merge's result: **Add from a job folder…** on the Skin Builder tab reads the folder's `_merge_*.json` (`kind: faceDetail`, `output`) and lists the map as "Face detail, merged". Read generically (any `_merge_*.json` with an `output`), so it works with the merge job as PR #237 writes it; tick the criterion above when that PR merges.

### T11-17 Eye presets (VM-277) — **blocked on samples**

Blocked until a sample VaM eye preset is in `samples\skin-presets\`. One eye preset per converted eye map, pointing at it; sclera included when converted.

Acceptance criteria:
- The preset loads in VaM and shows the converted eye (user check)

## T3 Fill engine

### T3-1 Harmonic fill

Membrane (Laplace) fill of a masked region from its boundary, multigrid or CG, per channel.

Acceptance criteria:
- [x] Fills a 300 px hole at 4K in under 3 s
- [x] Result has no visible edge on a smooth gradient test

### T3-2 PatchMatch completion

Multi-scale PatchMatch with EM voting on a stacked guide; donor constraints (same island, outside masks, radius or donor region, frame angle within 20 degrees).

Acceptance criteria:
- [x] Removes painted dots from a procedural skin texture with no visible repetition
- [x] No donor texel violates a constraint (debug map)

### T3-3 Multi-map sync

One correspondence applied to diffuse, normal, specular and gloss detail layers; normal patch rotation; base policies replace/keep; feathered composite; re-padding.

Acceptance criteria:
- [x] Texels outside the dilated mask are bit-identical in every map (gutter texels within the re-pad width of it are re-padded, texture rule 4)
- [x] With policy keep, the normal base layer is unchanged inside the mask (under 0.1 degrees)
- [x] The cleanup job passes the tile's frame map to the donor rules (frame angle within 20 degrees), with a test that a donor across a frame turn is refused
- [x] The cleanup job passes the other edit masks and the exclusion masks to the donor rules, with a test that no donor lies in any of them

### T3-4 Seam fix-up for edits

When a mask touches an island boundary with a seam partner, level that seam segment on every edited map.

Acceptance criteria:
- [x] Synthetic edit across a seam leaves no step in the seam strip

As built: `SeamFixup` (library, same tile or several tiles) and cleanup-fill step 7 (same tile; on by default with .dsf inputs). A cleanup-fill job over two tiles at once (torso|genitals, SPEC 8.4) is left to the pubic hair item, which builds that job; the library already levels a seam across two tiles (reviewed on the shoulder, torso|limbs).

## T4 Eyebrows on normal maps

### T4-1 Brow detection and spine

Density map D, brow mask, spine spline with medial/lateral ends from 3D (SPEC 9.1).

Acceptance criteria:
- [x] Correct masks and spine on all sample faces, shown in an overlay sheet
- [x] Medial end correct on mirrored UV layouts

### T4-2 Brow removal

Normal map brow removal with policy keep; optional diffuse removal; remove-only mode (SPEC 9.2).

Acceptance criteria:
- [x] Relit preview shows no strand relief in the brow area
- [x] Base layer change under 1 degree (brow ridge intact)

As built: `BrowRemoval` (library) and job `brow-remove` (inputs: figure .dsf, UV set .dsf, face diffuse, face normal; optional specular and gloss with the diffuse option). The job finds the brows as `brow-detect` does, grows both masks by 12 px × s and fills them with the T3 fill engine, normal policy keep. Donors exclude the eye surroundings (`eyeDonorMarginCm`, 1 cm) and stray dark texels the detector saw outside the masks. `removeDiffuse` (default off) also fills the diffuse (and specular and gloss) with policy replace and the same correspondence. `mode` is `removeOnly` (`generate` came with T4-4). Changed in T4-4: the written edit mask (`face_brow_edit`) is the fill's footprint, the 12 px × s mask grown by the fill's own 3 px × s plus the re-padded gutter, since the fill changes those texels too (SPEC 9.2). Both criteria are measured independently of the fill's own numbers: relit fine relief in the brow over that of the skin 3–10 mm round it, and the angle between σ_shape-blurred unit normals before and after. Each measure has a control that fails it: the unedited map for relief, and a fill with policy replace for the base. The samples hold no face normal maps, so the real-face runs use pseudo normal maps (diffuse darkness as height plus a ridge along the spine). Not yet checked on a real face normal map; recheck at T4-6 (user gate).

### T4-3 Flow field

Parametric template plus measured structure-tensor direction with coherence blend (SPEC 9.3).

Acceptance criteria:
- [x] Flow overlay sheet shows the herringbone pattern on a soft-brow face
- [x] On a detailed-brow face, flow follows the painted strands

As built: job `brow-flow` (SPEC 9.3 "As built"). Deviation: the measured direction also needs strand contrast relative to the surrounding skin, not only coherence, so a soft airbrushed brow keeps the herringbone template; T4-6 should revisit the gate's defaults.

### T4-4 Strand renderer

Roots, path integration, taper and profile, 2x render with max blend, slopes added to cleaned normal (SPEC 9.4 steps 1-5, 8).

Acceptance criteria:
- [x] Same seed gives identical output
- [x] Normals outside the dilated brow mask change under 0.5 degrees
- [x] Strand length and width match the mm settings via texel size

As built: library `BrowStrands` and `mode: generate` of job `brow-remove` (SPEC 9.4 "As built"). The criteria are measured from the written maps with the tests' own code: job outputs byte-compared for the same seed (and a different seed must differ); the angle between the generated map and both the input and the cleaned map outside the written edit mask (the fill's footprint), with controls that fail: hairs not confined, and the narrower 12 px mask against the input; hair length and width segmented from the output normal map on synthetic tiles with a known texel size, both for wide hairs (width rebuilt by integrating the slope across each hair) and for the default one-texel hairs (width from the cross-section's area, which the filters keep), with controls that render with a wrong texel size or wider hairs and fail. The 2× box downsample stair-stepped one-texel hairs; 4× with a tent filter lowers the checker energy over the hairs from 0.53 to 0.31 (the box is the control). Default strength 2 and density 0.75 per mm² from the review sheets (pseudo normal maps; recheck on real face normal maps at T4-6).

### T4-5 Diffuse-driven detail and diffuse strand layer

Optional height-from-diffuse mix weighted by coherence; optional diffuse darkening layer (SPEC 9.4 steps 6-7).

Acceptance criteria:
- [x] Both options off by default and fully covered by job.json

As built: library `BrowStrandLayers`, parameters `diffuseDetail` (mix, with `diffuseDetailSigmaPx` and `diffuseDetailRefL`) and `diffuseDarken` (L*) of job `brow-remove` with `mode: generate` (SPEC 9.4 "As built (T4-5)"). Off (0, the default) leaves T4-4's maps byte-identical (checked against the T4-4 build on the reference face at 4096; the report gains the four values) and is covered by `Job_layers_off_by_default_give_the_same_maps_as_explicit_zeros`. Each option was also measured on the written maps with the tests' own code (own CIELAB, own 5×5 box high-pass, own slope decode). Diffuse detail: the normalized inner product of the added slopes with the gradient of the painted darkness, on the five sample faces at 4096 with mix 1, over brow texels with w ≥ 0.5 is 0.79 to 0.87 on, −0.03 to 0.02 off; over texels with w ≤ 0.05 (and no w above it within 2 texels) on equals off to 0.001 on every face. Synthetic face (strands vs noise): coherent 0.07 → 0.85, noise 0.01 → 0.03; the control (the same mix with w = 1 everywhere) takes the noise to 0.86 and fails. Diffuse layer: on wide synthetic hairs the inside of each hair darkens by 8.01 L* for k = 8 and 19.95 for k = 20, never more than k + 0.1; no texel changes off the hairs or outside the edit; the control (hairs not confined) changes 1297 texels outside. On the sample faces (k = 20) no diffuse or normal texel changes outside the written edit mask, none darkens off the hairs, the darkest is 20.2 L*. The high-pass σ is 2 px × s, not SPEC's 1 (sheets: dotted relief at 1). With both layers on, the darkening follows the mixed relief: the coverage is mixed like the height (synthetic face, mix 1, k 20, w ≥ 0.9: 7 of 2577 darkened texels not raised and 0 of 2570 raised texels not darkened; the strand coverage alone, the first build, as the control: 1189 of 2368 and 1391 of 2570). Hue kept (CIE xy shift over hair insides 0.0009 at k = 20; a grey darkening, the control, 0.083). The mix stays 2.5 texels clear of the edit's edge (edge row unchanged; with clearance 0, the control, 143 texels change). Off is pinned by SHA-256 of the maps of a synthetic generate job as the T4-4 build (16643cf) wrote them. Specular and gloss are not darkened (a colour layer, not a fill; T4-6 may revisit). Review sheets in `out/review/T4-5/` (pseudo normal maps, as T4-2/T4-4).

### T4-6 Eyebrow user gate

USER GATE: generate brows for three faces from samples/, including one with soft low-detail diffuse brows. Produce presets or texture files to load in VaM, plus sheets. Tune default strength with the user's feedback.

Acceptance criteria:
- User approves the result in VaM or the follow-up changes are logged as new items

## T5 Tone match

### T5-1 Skin mask and global tone match

Robust Lab statistics over all three body tiles, per-channel transfer with clamped spread, optional joint a/b transfer, strength slider, nails untouched (SPEC 6.1).

Acceptance criteria:
- [x] Tone-matching skin B onto a different skin A brings B's mean Lab to within ΔE 2 of A's, moves its per-channel percentiles (P5..P95) toward A's and moves no per-channel spread away from A's (0.15 tolerance), measured over each image's own skin mask against the untouched B as a control (the user's decision: the tone match moves one skin onto a different skin's tone; there is no pale/tanned pair of one skin). Measured independently of the job's report: plain means, standard deviations and P5/P25/P50/P75/P95 per channel from the written PNGs, over the test's own mask (UV islands eroded by 3 px × s, nails grown by 8 px × s, 2.5σ outliers in L and chroma), never per-texel ΔE. Met on the palest and darkest of the five G2F-layout sample skins (the numbers are for the samples on the user's machine as of this item; the test picks its pair at run time and skips without two skins at least ΔE 6 apart) (torso and limbs at 2048, mean ΔE 9.74 apart), both ways: B onto A mean ΔE 9.74 → 0.31, A onto B 9.74 → 0.28; mean P5..P95 gap L 9.04 → 0.82 / 0.38, a 1.35 → 0.37 / 0.41, b 3.27 → 0.32 / 0.19; spread gap L 1.46 → 0.73 / 0.30, a 0.39 → 0.32 / 0.38, b 0.39 → 0.18 / 0.11 (the L spread ratio is 1.6, so the 0.7–1.3 clamp leaves part of the gap one way). Also met on a synthetic tan of the reference skin (mean dE 17.3 → 0.58 at 2048). Test `ToneMatchTwoSkins`.
- [x] Nails bit-identical outside the feather (all fingernail and toenail texels unchanged on the real limbs tile)

Job `tone-match` (`ToneMatchJob`, code in `src/VarManager.Textures/Tone/`).

### T5-2 Spatial mode and mix

Masked frequency separation with base from O and detail from N, mix slider (SPEC 6.2).

Acceptance criteria:
- [x] Mix 0 equals global output; mix 1 carries the original's tone map (mix 0 byte-identical to the global mode, synthetic and on the samples; mix 1 on a synthetic tan with a tan line of the samples' reference skin at 2048, over the skin mask: low-pass ΔE to the original 0.07, global 1.55, torso 0.10 against 2.83; high-pass ΔE to the new set 0.44; nails bit-identical)
- [x] No island-gutter bleed (padding check) (per-island masked blur: a green gutter in the new set changes no island texel of the real torso and limbs tiles; synthetic: a loud gutter and a red neighbouring island in reach of the kernel change no texel of the island next to them; the pad is rebuilt from the islands)

Job `tone-match` with `mode: spatial` / `mix` (`ToneSpatial` in `src/VarManager.Textures/Tone/`).

### T5-3 Inter-tile seam check

Measure dE across torso|limbs and torso|genitals before and after (SPEC 6.3).

Acceptance criteria:
- [x] Output never worse than the new set by more than dE 0.5 on those seams (the job measures torso|limbs and torso|genitals in the new set and the output, gates the seam's mean and each part's mean at 0.5 and the 90th percentile of the per-sample increase at 0.75, and falls back when worse: spatial/mix to global, then global with the spread scales capped at 1, then writes nothing; `seamCheck: warn` is an explicit opt-out. On the two-skin pair at 2048, torso|limbs: global +0.09 and −0.12 (P90 +0.21, +0.03); spatial +0.66 and +0.50 (shoulder parts up to +1.05, P90 +1.41), so it fell back to global. Controls: the darker skin with its limbs tile 2 L lighter fails, 0.45 → 2.01; a synthetic 2 L step over a quarter of the seam fails on P90 (0.96) though its mean adds only 0.17. torso|genitals isn't measured while the genitals tile has no UV data (O7); measured on a synthetic graft)
- [x] Check result printed in the job log (`tone-log_<hash>.txt`, which says what was asked and what was written and is written even when every attempt fails; plus `seamCheck` and `requestedMode` in the report)

Job `tone-match` (`ToneSeamCheck` in `src/VarManager.Textures/Tone/`). Follow-up: T5-4, a seam-aware spatial base, so the spatial mode keeps through the check.

### T5-4 Seam-aware spatial tone base

The spatial mode (T5-2) blurs each UV island on its own. Where the tone difference between the two skins changes gradually across the torso|limbs seam, that makes a step (+0.9 to +1.05 ΔE at the shoulders on the real two-skin pair), so the T5-3 seam check always falls back to global on real skins. Compute the low-pass base so it continues across seams, using the seam table: blur in a domain where the seams are stitched together, or carry the base across each seam before blurring (SPEC 6.2).

Acceptance criteria:
- [x] On the real two-skin pair, spatial mode passes the T5-3 seam check (mean, per-part and P90 gates) without falling back (torso|limbs at 2048: mean +0.044 and +0.025, P90 +0.21 and +0.22, written as spatial; per island it was +0.66 and +0.50, P90 +1.41 and +1.42, and fell back)
- [x] Mix 0 still equals global, and nothing bleeds into the gutter; all existing T5-2 and T5-3 tests still pass (the stitch is built only when mix > 0; the apron lives in each island's blur buffer and the output writes only island texels: gutter shift 0 and a different gutter colour changes nothing, synthetic; on the real pair gutter texels farther than 8 px from an island are identical per island and stitched)
- [x] No shoulder part adds more than 0.5 ΔE (shoulder left/right +0.09/+0.05 and +0.11/+0.04, against +1.05/+0.93 and +0.94/+0.84 per island)

Job `tone-match` parameter `spatialSeams` (`stitch` default, `island` as T5-2) (`ToneSeamStitch` in `src/VarManager.Textures/Tone/`).

### T5-5 Chroma-preserving tone transfer

With a large tone change (a darker skin set onto a pale look) the per-channel a/b offsets of the global transfer push the less saturated parts of the new set (hands, palms, knees) toward grey or blue-grey; the user saw grey areas on the hands in VaM. Add a polar a/b transfer that scales chroma by the ratio of the sets' mean chroma and turns hue by the difference of their circular mean hues, and make it the default (SPEC 6.1, as built T5-5).

Acceptance criteria:
- [x] On the PaleLook sample the result's mean Lab is within ΔE 2 of the original's, the hands keep at least 90% of the original's hand chroma (83% with the offset transfer), and no skin texel drops below the original's chroma P1 (at most 2% of skin texels below it; the original has 1% there by definition). Measured at 2048 over torso and limbs: ΔE 0.50, hands 98%, 0.04% below P1 (separate: 0.57, 83%, 3.5%). Also on a second pale/darker pair: ΔE 0.14, hands 93%, 1.6% below P1 (separate: 0.27, 88%, 3.0%)
- [x] The two-skin acceptance of T5-1 still passes (with the hue spread matched, b spread gap 0.39 → 0.39 and 0.39 → 0.43, allowed +0.15; with the chroma ratio alone it moved to 0.58)
- [x] abTransfer separate and joint write the T5-1 bytes; a job without abTransfer uses chroma (documented). Direction face keeps separate as its default until it has a checked sheet; the Body swap tab writes abTransfer explicitly
- [x] Review sheets in out/review/T5-5 checked

As built: job `tone-match` (and `body-swap`, and so the Body swap tab) parameter `abTransfer` `chroma` (default), `separate` or `joint`; `ToneTransformOptions.ChromaAb`, `ToneChromaFit`, and `MeanChroma`, `ChromaSpread`, `MeanHue`, `HueSpread` on `ToneStats`. The hand criterion was first worded as "90% of the body's mean chroma". The look's own hands are less saturated than its body (88% on the first pair), so that would ask for hands more saturated than the look's. It is measured against the look's own hand chroma instead (hands/body in the result: 87.1% and 93.6%; the look's own: 88.1% and 97.0%). Tests: `ToneChromaTests` (procedural), `ToneChromaRealSamples` (both pairs, skipped when absent; sheets with `VM_REVIEW=1`). Known trade-offs (SPEC 6.1): nipples, areolas and genital mucosa come out lighter and less saturated on a pale look (follow-up T5-6), and the darker set's knee shadow shows slightly mauve.

### T5-6 Keep nipple, areola and genital colour through the tone match

In the T6-4 check in VaM the tone was right, but after a big lightening (a darker body set onto a pale look) the nipples and areolas and the pink parts of the genitals came out too light and grey: the global transform compresses L by its spread scale (about 0.7) and scales every texel's chroma by k (about 0.5). Leaving those areas untouched was rejected (it would look jarring); the user chose a colour-only approach first, with no region masks: give the features part of their contrast back after the match. Also, a look without a genitals map (the PaleLook sample) left the body set's genitals tile at its own, darker tone.

Acceptance criteria:
- [x] On both PaleLook samples, areolas and genital mucosa keep more of their contrast to the surrounding skin (ΔL and chroma excess closer to the new set's), measured over masks the test derives itself (by chroma excess over the set's skin P90 and over the local ordinary skin, and local darkness). At 2048, chroma excess over the local skin (body set / T5-5 / V1 re-saturation): areolas +6.1 / +3.2 / +5.0 and +7.2 / +3.4 / +5.4, genitals tile +14.6 / +9.7 / +12.5 and +33.4 / +16.4 / +23.1; areola ΔL with the darkness keep (first pair, L scale 0.7) −13.3 / −9.3 / −11.2 (the second pair's L scale is 1.19, so there is no L compression to give back and V2 equals V1)
- [x] For variants 1 and 2, ordinary skin is unchanged compared with T5-5 (mean ΔE < 0.5 outside the feature masks: at most 0.10 for V1, 0.37 for V2 on the first pair's genitals tile, 0.07 elsewhere), and the neck seam step is not worse (0.872 → 0.871 and 0.815 → 0.815; V3 0.906 and 0.834)
- [x] Seam checks still pass (no fallback on either pair in any variant), and the T5-1 two-skin test (ToneMatchTwoSkins) still passes
- [x] A look without a genitals diffuse still gets the body set's genitals tile toned with the same transform (`newOnlyTiles`; the Body swap tab adds it; first pair: ordinary genitals skin moves by ΔL +14.5 with the torso's +15.1)
- [x] The user checked the variants in VaM: the keep alone is still too grey next to pale skins that look right, so the features get a colour of their own (below)

Follow-up, living colours (`featureColour`): on three pale sets the user picked as right, nipples have two to three times the chroma excess of ours and a pinker hue, and the mucosa is clearly pinker and darker.

Acceptance criteria:
- [x] On both PaleLook samples with the default choice (natural), nipple lightness, chroma above the skin and hue, and the mucosa's lightness, chroma and hue, inside and at the opening, lie within the range the three target sets span (tolerance 1.5 in L, chroma and degrees; `ToneFeatureRealSamples`)
- [x] Ordinary skin is unchanged compared with T5-5 outside the features (the same bytes on the torso away from the areolas, the limbs and the face), and the neck seam step is not worse (the same: 0.929 and 0.841)
- [x] No visible ring, patch or flat colour on the full-size sheets (out/review/T5-6c)
- [x] The off switch ("As the skin", or a job without `featureColour`) gives the T5-5 bytes
- [ ] The user compares the choices in VaM

As built: job `tone-match` (and `body-swap`) parameters `featureChroma`, `featureDarkness`, `featureKnee`, `featureSoftness`, `featureSigma`, `saturation` (all off by default: a job without them writes the T5-5 bytes) and `newOnlyTiles`; `ToneFeatureKeep` in `src/VarManager.Textures/Tone/`; `ChromaPercentiles` and `LightnessPercentiles` on `ToneStats` (SPEC 6.1, as built T5-6). The variants for VaM: V1 `featureChroma: 1`, V2 `featureChroma: 1, featureDarkness: 1`, V3 `saturation: 0.15` (comparison only). Tests: `ToneFeatureTests` (procedural), `ToneFeatureRealSamples` (both pairs, skipped when absent; sheets with `VM_REVIEW=1` in out/review/T5-6), App `A_look_without_a_genitals_map_still_tones_the_body_sets_genitals`. Review sheets in out/review/T5-6 checked.

As built, living colours: job parameter `featureColour` (`skin`, `natural`, `vibrant`, `look`) of `tone-match`, `body-swap` and `genitals-tile`; `ToneFeatureColour` in `src/VarManager.Textures/Tone/` (SPEC 6.1). The Body swap tab has the choice "Nipples and genitals" (Natural, Vibrant pink, Like the look's own, As the skin), remembered per body set in user.json (`TextureSetFeatureColours`), and its genitals step builds the tile in the colour of the run that made the torso. After review: faint features get part of the step (no on/off), both nipples share one amount, a shadow without redness or a round shape isn't a nipple, and a brown anus is coloured in proportion to its darkness. Tests: `ToneFeatureColourTests`, `GenitalTileTests`, `ToneFeatureRealSamples` (skipped when absent), App `BodySwapMaterialTests`, `GenitalsStepTests` and `TextureStudioJobTests`.

## T6 Neck seam

### T6-1 Seam color leveling and seam strip

Band sampling, smoothed delta, distance-based falloff with face share (SPEC 7.1); seam strip sheet (SPEC 7.4).

Acceptance criteria:
- [x] Mean dE along the neck seam under 1.5 after leveling on the samples
- [x] Seam strip before/after generated

### T6-2 Detail and normal leveling

Detail strength gain and normal base leveling across the neck band (SPEC 7.2), also for specular and gloss.

Acceptance criteria:
- [x] Detail strength ratio at the seam within 15% after leveling
- [x] Relit seam strip shows no line

As built: job `neck-seam` (SPEC 7.2 "As built"): multi-band detail gain with fixed-point passes, a boost cap (`maxDetailBoost`, 2×) that hands the rest of the ratio to the other side as attenuation, and normal base leveling as 3D tilts, for diffuse, specular, gloss and normal maps together. Both criteria are measured independently of the leveler on the written PNGs (own high-pass detail ratio; own relit line contrast), with controls that fail them: the unleveled input, detail off, and the wrong normal convention. On 6 sample pairings the face/torso detail ratio went from 0.12–1.61 to 0.88–1.10, and the relit line from about 1.6 to 0.10–0.13 L*; T6-1's neck bound still holds (at most 1.25 / 1.39 ΔE). The samples hold no normal, specular or gloss maps for these sets, so those runs use pseudo maps made from the diffuse. Not yet checked on real normal maps; recheck at T6-4 (user gate).

Test note (VM-250): the default test run checks these criteria at 2048, where the finest detail band is coarser and case 5's gloss ratio sits at 1.143 against the 1.15 limit. The 4096 acceptance numbers above need a run with `VM_REVIEW=1` whenever the leveler changes.

### T6-3 Material equalization

Per-group material handling when writing the preset (SPEC 7.3), remembered per favorite set.

Acceptance criteria:
- [x] Generated preset differs from the original only in texture paths and the chosen material groups (diff test: `LookMaterialTests`, with the look's own material and with the body set's)

As built: job `look` parameters `material` (`character` default, `set`) and `setMaterial` (the body set's surface values), `LookMaterial` in `src/VarManager.Textures/Looks/`. The choice is `textureSetMaterials` in user.json, by texture set key; the Body swap tab has the switch (SPEC 7.3, as built).

### T6-4 Body swap user gate

USER GATE: full pipeline (tone match, neck seam, preset) on the user's sample looks; load in VaM.

Acceptance criteria:
- User approves in VaM or follow-ups logged

## T7 Cleanup detection

### T7-1 Diffuse blemish detection

DoG candidates on L and a*, exclusions, candidate list output (SPEC 8.2).

Acceptance criteria:
- [x] Candidate sheet on samples; false positives on features under 10% after exclusions

### T7-2 Normal blemish detection

Curvature blobs, cross-reference with diffuse candidates, source tags (SPEC 8.3).

Acceptance criteria:
- [x] Moles present only in the normal map are found on the samples
- [x] Each candidate tagged diffuse/normal/both

### T7-3 Pubic hair detection

Darkness, high-frequency energy and coherence score in pubic_search on torso and genitals, diffuse and normal (SPEC 8.4).

Acceptance criteria:
- [x] Mask covers the hair on the samples with a threshold slider
- [x] Mask spans both tiles where the hair crosses the seam

As built: job `pubic-detect` (SPEC 8.4 "As built"); `threshold` is the slider. The samples have stubble and faint hair, not full pubic hair, so painted strands on the real skins are the coverage check. The genitals tile waits for open check O7 (no UV data or masks yet): the job does the torso, and the seam crossing is checked on the torso's own hip seam with the multi-tile seam handling the genitals tile will use. Blonde hair on tanned skin is not found (darkness-based).
Re-check the torso|genitals seam crossing on real skins when the genitals tile arrives (T11-8, open check O7).

### T7-4 Clean command

vmtex clean: candidates plus user masks, fill policies per task, all maps of the tile set, seam fix-up, sheets.

User decision (2026-12-09): automatic detection is a suggestion and is never applied blindly. For the clean command this means:
- `vmtex clean` takes a **protect mask** as well as the user's fix masks. Protected texels are copied bit-identical on every map, whatever detection, fix masks or region masks say.
- Detected candidates can be switched off by id in job.json (unticked in the UI, T9-2).
- A **detect only** run writes the candidate list and an overlay sheet without changing anything, so the UI can show the spots for review first.

Acceptance criteria:
- [x] One command cleans diffuse, normal, specular and gloss consistently (job `clean` / `vmtex clean`: one MultiMapFill correspondence per task for all four maps, hair then blemishes, seam fix-up after. Synthetic: every unprotected spot's darkness goes from 0.14–0.16 to at most 0.002 and its mole dome from mean slope 0.13–0.18 to 0.006–0.007, specular and gloss changed at the same spots; nothing changes outside the written edit mask)
- [x] Relit preview shows no bald-but-bumpy areas (`<tile>_clean_relit` and `out/review/T7-4/torso_hair_1to1.png`, four lights before/after. Real torso at 2048 with painted hair: slope detail on the strands 0.080 → 0.027 against 0.022 on the skin round the patch, L* 38.5 → 68.2 against 69.4; synthetic: relief 0.097 → 0.006)
- [x] Texels under the protect mask are bit-identical on every map, whatever detection, fix masks or region masks say (test: protect discs under a detected spot and over detected hair, covered by a fix mask and a fixRegions region mask; on the real torso and face 0 of all protected channel values differ)
- [x] A candidate switched off by id in job.json leaves its texels bit-identical on every map (test: `disable` with a `both` candidate's id; its box is bit-identical on all four maps while the other spots are cleaned; an id the run didn't find is refused)
- [x] A detect-only run writes the candidate list and overlay sheet and no maps (test: `detectOnly` writes `_clean_candidates`, `_clean_overlay` and `_clean_normal_overlay` only)

As built: SPEC 8.6. One tile per run; the genitals tile and torso|genitals seam wait for O7 (T11-8), and the fill pass then needs the multi-tile job. Hair outside `pubic_search` isn't detected; the user's `hair` mask cleans it. The crotch-notch false positive of T7-3 is filled too unless switched off (it lies under the genital graft in VaM).

### T7-5 Cleanup user gate

USER GATE: clean the user's sample sets (blemishes, a scar via mask, pubic hair) and load in VaM.

Acceptance criteria:
- User approves in VaM or follow-ups logged

### T7-6 Pubic hair clean: fill only the hair, keep the labia

Bug found by the user in 0.9.11 (Cleanup tab, pubic hair, a real torso diffuse with the vulva drawn on the torso tile): the hair layer's generated `pubic_search` region went to the clean job as the hair mask, so the whole region (about 280,000 texels at 4096, the hips included) was patch-filled, and the labia with it, in blocks. The detected hair region reached into the labia too (closed and hole-filled down to the cleft). T7-4 assumed the crotch lies under the genital graft in VaM, which is wrong for skins that draw the labia on the torso tile.

Acceptance criteria:
- [x] The pubic hair task fills only detected hair strands (darker than the local skin base, joined by hysteresis, slightly grown), bounded by the detected hair regions and the hair areas; a generated region never becomes the fill mask. The Cleanup tab sends a hair layer's region as a `hairArea` (strands found inside it), a painting added to it as a `hair` mask (filled as painted). The detected strands are their own mask (`<tile>_clean_hair_mask`, and a `hair` block in the candidate list and report), drawn in the overlay before anything is cleaned; the user paints additions (hair) and removals (protect)
- [x] The vulva and mucosa are protected by default: a generated `vulva` zone on the torso tile (3D rule in `region-masks.json`, no DAZ values in code; `hairKeep`) is left out of detection and kept bit-identical by the hair task, and pink or red mucosa (a* above the skin's around it) never counts as hair and is kept; both change only where the user paints fix or hair over them. They apply only when hair is filled: blemish-only and fix-only jobs are unchanged
- [x] The fill keeps the skin underneath: on the user's sample no blocks or smears, the skin tone continues and the strands' L* comes back to the skin's (49.3 → 58.0 against 59.0 round them)
- [x] On the user's sample: 32,584 texels change (0.9.11: 293,363), all within the strands' fill reach, the vulva zone (34,010 texels, front of the crotch plus a 763-texel stub at the tile edges) bit-identical. Test `PubicHairCleanRealFileTests` (Large images, skips without the sample) and procedural `PubicHairStrandsTests` (synthetic skin, dark strands, a pink blob: strands only, mucosa and kept regions bit-identical, same job same bytes)
- [x] Reachable from vmtex and job.json, additive only: role `hairArea`, parameters `hairFill` (`strands` default, `region` for the T7-4 behaviour), `hairKeep`, `strand…`, `mucosa…`. Old jobs load; an explicit `hair` mask is still filled as given (user intent), so the fix is where the tab builds the job
- [x] User checks in VaM: clean a skin with pubic hair and labia on the torso tile; hair gone, labia unchanged (passed 2026-12-12: "Much better result"; the missing genitals part became T7-8)

As built: SPEC 8.6 "As built T7-6".

### T7-7 Cleanup tab: reset, list in the details pane, calmer spot detection

Feedback from the user on 0.9.11: no way to clear every mask and detection at once; the details pane is empty on the Cleanup tab; spot detection far too eager (460 spots plus a hair region on a real torso diffuse, the user switched off 460).

Acceptance criteria:
- [x] Reset clears the spots found, the spots switched off and the painted masks (and their generated regions) for the current look and tile, after a confirmation; Undo reset puts everything back until the next run. Mask files are never deleted: only the references to them are dropped (a later painting with the same content reuses the file)
- [x] The details pane lists every change the next clean makes, grouped by kind (spots on the diffuse, bumps on the normal map, spots on both maps, pubic hair, masks) with counts; each entry has show or hide on the tile, on or off, remove, and a click centres the tile on it. Switching one off there is the same as unticking it on the tile (the same objects; view model test). A mask switched off stays painted but isn't sent to the clean, and that is saved (`cleanupchoices.json`, additive field `off`); a spot removed there is saved as removed (additive `removed`) and stays out after a restart until ticked again
- [x] Spot detection has a sensitivity (job parameter `sensitivity`, 0 to 1) with a calm default 0.3: spots are ranked by strength (contrast × distinctness against the skin's grain, small spots and crowded spots weighed down), pores, freckle fields and skin grain fall below the cut, and spots centred on the navel, ear and fold features are left out. Raising it shows more; 1 keeps everything detection finds. Deterministic, in job.json, `vmtex clean --param sensitivity=0.6`
- [x] Old jobs without `sensitivity` keep the old behaviour (same candidates, same output, no new fields); the tab always writes it (user decision taken here: a job file says what it does, and the tab's lists from 0.9.11 stay readable). The tab keeps the value per look and tile
- [x] On the user's torso sample the default keeps 8 spots (no sensitivity: 460; at 0.6: 27). Tests `CleanWithoutSensitivityTests` (a full clean without the parameter pinned to the bytes main gave before T7-7), `SpotSensitivityTests` (procedural moles, pore grain, a freckle field and a fold) and `SpotSensitivityRealFileTests` (Large images, skips without the sample), `CleanupDetailsTests`, `CleanupChoicesTests`
- [ ] User checks in the app: on the Cleanup tab find spots on a torso with the default sensitivity (a short list of clear moles), raise the slider and find again (more, fainter spots), use the details pane (show, off, remove, click to centre), Reset then Undo reset

As built: SPEC 8.2 "As built T7-7" and 8.6 "As built T7-7". Review sheets in `out/review/T7-7/`: per skin and tile, `_default` (the spots kept at 0.3), `_added` (what 0.6 adds) and `_overview`, plus `tab_*.png` (the tab and details pane rendered offscreen from synthetic data).

### T7-8 Cleanup on the genitals map

Feedback from the user on 0.9.13: a genitals map can be picked in the look's maps, but the Cleanup tab has no Genitals part, so it can't be cleaned.

Acceptance criteria:
- [x] The Cleanup tab has a Genitals part when the look has a genitals map; Face, Torso and Limbs are unchanged. Without one the part is greyed out with the reason on screen. When the genitals UV template, the VaM folder or VaM's FemaleBase maps are missing, the tab says what to add and where
- [x] Pubic hair and spots are found on it, and can be ticked, painted over and cleaned like on the torso (brushes, regions, mirror, undo, reset, details pane); diffuse, normal, specular and gloss are cleaned together with one correspondence; islands re-padded; texels that aren't cleaned bit-identical
- [x] Labia, inner skin and anus are protected by default, from detection and from the fill; a fix or hair mask over them overrides it
- [x] The torso border: the look's torso diffuse is read next to the genitals map, so hair across the border is found as one region. Cleaning both maps, in either order, leaves no new step (numbers in SPEC 8.6)
- [x] Everything is in `vmtex clean` and job.json; face, torso and limbs jobs give byte-identical outputs with the same names (checked against main on the hair sample's torso and the reference face and limbs); `cleanupchoices.json` and `CleanupMasks\` take the new part without a format change
- [ ] User checks in VaM: clean a genitals map with hair, load it with the cleaned torso; hair gone, labia unchanged, no line at the border

As built: SPEC 8.6 "As built T7-8". Review sheets in `out/review/T7-8/`. Tests: `GenitalCleanTests` (procedural), `GenitalCleanSizeTests` (the same hair at 4096, 2048 and 1024), `CleanupGenitalsTests` (view model). Not done: the separate `pubic-hair-detect` job still searches only the figure's tiles; the Cleanup tab doesn't use it.

## T8 Texture sets and preset output

### T8-1 Texture set index

Extend the package index to detect texture sets (zone -> map paths, resolution, UV set) in presets, scenes and Custom folders; favorites; thumbnails.

Acceptance criteria:
- [x] Sets found in sample packages with correct zones
- [x] Favorites persist across rescans

As built: sets live in `IndexContent.TextureSets` and `TextureImages` (index.json) and in owncontent.json for loose files; records from before are scanned once for them without a reread (`NeedsTextureCheck`). The UV set isn't in any file (O2): a set carries the `character` when the file names it. Favorites are `textureSetFavorites` in user.json, keyed version-independently (`TextureSetKey`). `TextureSetCatalog` and `TextureSetPickerViewModel` are what T9-1 uses.

### T8-2 Generated look output

Write textures to Custom/Atom/Person/Textures/VarManager/<Creator>/<Look>/ with hash names, write the textured preset via the Phase 1 preset writer, store job.json alongside. Per the T0-1 decision, outputs are written to a staging folder and reach VaM through the pending changes queue; the preset text comes from PresetTransform (SPEC 10, 12).

Acceptance criteria:
- [x] Preset loads in VaM with the new textures (user check)
- [x] Re-running the job.json reproduces the files
- [x] The app's job runs accept only output folders under the configured output roots (`out/`, the staging folder); a job naming another folder, such as VaM's Textures folder, is refused (texture rule 2; `vmtex` enforces rule 1 since T1-4)
- [x] The job.json stored with a look holds no absolute user paths (relative inputs, no `packages`/`output`)

Verified in VaM (2026-12-10): the check look (the G2F reference skin, Base Female layout, limbs as 16-bit PNG) installed through Pending and loaded from the appearance presets. On a Person whose character uses another UV set (Female 3, Olympia) the textures were misaligned; after switching the character to one that uses Base Female they lined up. The preset only sets textures and keeps the current character (SPEC 12.1), so the UV set has to be handled: T8-3.

### T8-3 Generated looks land on the right UV set

Found in the T8-2 check: a generated preset that sets only textures keeps the Person's character, and VaM characters use different UV sets. The generated look records the UV set its textures are made for (job.json and the preset's Var Manager metadata). When the source preset names a character, the generated preset keeps it; when it doesn't, it sets a character known to use that UV set, if one is known. The character to UV set map is per machine, filled from the plugin (which reads the UV set name, as the T2-5 mesh dump does) and stored in app data; nothing is hardcoded. The plugin's look browser warns when the selected Person's UV set differs from the look's and offers to switch the character.

Acceptance criteria:
- [x] A generated look made for Base Female, applied to a Person whose character uses another UV set, either switches to a Base Female character or shows a warning naming both UV sets (the preset sets a Base Female character when it has a `geometry` storable without one; otherwise the plugin warns, naming both UV sets, and offers **Switch character to the look's UV set**. Tests: `GeneratedLookTests`, `CharacterUvSetsTests`; the warning itself needs the VaM check below)
- [x] Looks whose source preset names a character are unchanged (test: a scene naming Female 1 gives a byte-identical preset with and without `uvSet` and `character`)
- [ ] Verify in VaM: a character with another UV set gets the warning or the switch; a Base Female character gets neither

VaM check skipped by the user 2026-12-12.

As built: SPEC 10 (As built T8-3) and 12.1. The look records its UV set as the job parameter `uvSet` in its kept job file, not in the preset: VaM's preset format stays as VaM writes it, and the plugin finds the job from the textures the Person wears, so it also works when the preset is loaded from VaM's own preset menu. The character to UV set map comes from the plugin (`characters.json`, docs/bridge.md) into `VarManagerData\characteruvsets.json`. A character is written only into a preset that already has a `geometry` storable; adding one that holds only the character could reset the Person's morphs, hair and clothing.

## T9 Texture Studio UI

### T9-1 Screen shell and pickers

Texture Studio screen: look picker, body set picker (favorites first), tabs Body swap / Cleanup / Brows / Convert (route availability, source assignment, review sheet), in Phase 1's UI framework and theme.

Acceptance criteria:
- [x] Builds a valid job.json from the UI for each tab

As built: one sidebar entry, Texture Studio, with the four tabs; the pickers are T8-1's `TextureSetPickerViewModel`. Each tab's job passes `JobRunner.Check` in the view model tests, and the non-convert jobs run end to end on the real G2F figure when `samples/` is present. Running jobs from the screen is T9-4 (SPEC 11, as built).

### T9-1a DAZ files: which are needed and where to put them

User feedback (2026-12-09, build 0.9.8): it must be clearer which DAZ files Texture Studio needs and where they go. Each tab's Route card becomes a DAZ files card.

Acceptance criteria:
- [x] Each tab lists every DAZ file it needs, one row per file, found or missing. Convert lists the chosen route with the routes it builds on (Victoria 4 adds the G2F files). A `*` pattern (Cayman's `gg_*.dsf`) is one row with a readable name ("gg_….dsf, any file whose name starts with gg_")
- [x] A missing file shows its file name, the DAZ product it comes with, where it sits in a DAZ library (`data\DAZ 3D\...` or `data\Cayman\...`, from its path pattern) and the full folder under `VarManagerData\DAZ files\` to put it in
- [x] "Open DAZ files folder" (and "Open folder" on each missing file) opens the folder in Explorer, creating the folders and README first (`DazDropFolder.Ensure`, off the UI thread); "Check again" reruns Settings' DAZ scan without going to Settings
- [x] A found file shows where it was found (the DAZ files folder or the DAZ library) as a short path, with the full path in a tooltip
- [x] Plain words, no route ids; a line says why the files are needed and that they are the user's licensed DAZ content, so the app can't include them
- [x] When everything is found the card is one line, "All DAZ files found", with Show files to unfold the list
- [x] View model tests (`DazFilesPanelTests`): missing and found rows, Convert with its dependencies, the folder paths, Check again and Open folder

As built: `DazFilesViewModel` on every tab (`StudioTabViewModel.DazFiles`), rows from `StudioDaz.Rows`. The library folder comes from the path pattern, unless the file's entry in `daz-requirements.json` has the optional, display-only `library` field, which wins. That is set for Genesis 8.1's UV set, whose pattern starts at `Female 8_1\...`: `data\DAZ 3D\Genesis 8\Female 8_1\UV Sets\DAZ 3D\Base\`. Matching stays suffix-based on `path`; the README lists `library` too. `DazDropFolder.FolderOf` is now public so the card names exactly the folders `Ensure` makes.

### T9-2 Mask view and brush

Tile view with zoom, mask overlay, brush and eraser, candidate list with toggles, donor-region brush. Paint over a generated region mask (add, subtract, replace) and a Mirror button that copies the mask to the other side of the body (SPEC 4.3).

User decision (2026-12-09): automatic detection is only a suggestion. Detection can pick up nipples, small tattoos or beauty marks the user wants to keep, so nothing found automatically is changed before the user has seen it:
- **Review before running:** every detected spot is shown on the tile as an outline, colour-coded by what found it (diffuse, normal, both), and listed with a checkbox. The user unticks what should stay, then runs.
- **Fix brush:** paint extra areas to clean, such as a scar or a spot detection missed.
- **Protect brush:** paint areas that must never change, such as tattoos and beauty marks. Protected areas beat everything: detection, the fix brush and generated region masks.
- **Click to toggle:** clicking a detected spot on the tile ticks or unticks it, faster than the list for many spots.
- **Remembered per look:** unticked spots and the fix and protect masks are saved with the look's job, so re-running after a package update keeps the choices.

Split (2026-12-10) into T9-2a (review before running) and T9-2b (brushes), both under VM-195. The criteria are split between them below.

### T9-2a Review before running: tile view, spots and tick boxes

The Cleanup tab runs the `clean` job (T7-4). Nothing found automatically is changed before the user has seen it: the first run only finds the spots (`detectOnly`), the tile view and a list show them, and the next run cleans what is still ticked.

Acceptance criteria:
- [x] A detected spot that is unticked is bit-identical in the output on every map (test, through the real clean job)
- [x] Clicking a spot on the tile toggles it, and the list follows
- [x] Choices reload with the look's job, and a re-run with the same job gives the same output (the tick boxes)

As built: Run says **Find spots** until this job's spot list (`<tile>_clean_candidates`) is in its output folder, then **Clean**; the job reads every map the look has for the tile (diffuse, normal, specular, gloss of the diffuse's size). The tile view (`TileView`) draws the look's diffuse, decoded at most 2048 px wide, and one outline per spot in `OnRender` (diffuse yellow, normal map blue, both magenta, hair regions violet boxes, unticked grey dashed), with wheel zoom about the pointer (100% to 3200%, nearest-neighbour from 400%), drag to pan and click to toggle (the smallest outline under the click wins). The list has a tick box per spot, Tick all and Untick all. Unticked spots are stored per look and tile in `VarManagerData\cleanupchoices.json` (schema version, temp file and atomic replace, .bak; in the D18-4 backup and the upgrade backup) with their place on the tile, and matched back by place (the nearest spot within the stored radius), because ids are positions in a detection's list and another run can number them differently. The matched spots' ids are the job's `disable`; a choice with no spot at its place is kept and named, and a choices file restored from .bak or set aside says so. Run waits for a refresh still building the job (shared tab code), so it never sends the job from before an untick or a look change. The history keeps each run's job, so a re-run cleans exactly what it cleaned before.

### T9-2b Brushes, mirror and painted masks

Fix, protect and hair brushes, an eraser and brush size; a donor-region brush (the clean job's `region` role); painting over a generated region mask (add, subtract, replace); Mirror (SPEC 4.3, `MaskMirror` through the 3D surface, nothing DAZ-derived in code). Paint into a downscaled preview bitmap and keep the full-resolution mask as a byte array updated per stroke. Masks are PNG files named by a content hash in the studio's own folder in app data, never in an input folder, and go into the job as `fix`, `hair`, `protect` and `region` inputs; the choices file names them per look and tile (additive field).

Acceptance criteria:
- [x] Brush masks save into the job and reload
- [x] Mirror copies a painted mask to the other side of the body
- [x] A detected spot covered by the protect brush is bit-identical in the output on every map (test)
- [x] The protect mask wins over detection, the fix brush and generated region masks (test)
- [x] Painted masks reload with the look's job, and a re-run with the same job gives the same output

As built: the tile view's tools are Spots (click to tick, as in T9-2a), Fix, Protect, Hair, Donor area and Eraser, with a brush size (1 to 256 px of the tile) shown as a ring round the pointer; with a brush, left-drag paints and right-drag moves the tile. The eraser rubs out every layer under it. Each layer (`PaintedMask`) is a byte per texel at the tile's size, with a preview at most 1024 px wide kept in step stamp by stamp; the view copies only the changed part into its `WriteableBitmap`. Undo puts back the last stroke, mirror or clear (up to 30 steps, 256 MB). Fix, hair and protect can be painted over a generated region mask of the tile (picker under the tools, add, subtract or replace): the app makes the region at run time from the figure (`RegionMaskCache`, the same cache the jobs use) and the job reads the painting applied to it. Mirror uses `MaskMirror` (add mode) on the figure's UV maps built at run time (`UvMapCache`), nothing DAZ-derived in code. Masks are PNGs in `VarManagerData\CleanupMasks\`, named `<role>_<16 hex of SHA-256 of the content>.png` and never rewritten, so a job in the history still reads what it ran with; the clean job (not the detect-only job, so painting never makes the spots be found again) gets them as `fix`, `hair`, `protect` and `region` inputs. `cleanupchoices.json` names them per look and tile in the additive field `masks` (role, file, resolution, region, op); a file without it loads as before. A painting made at another tile size is resampled; one that can't be read is named and starts empty, the file left as it is. Painting is enough to clean when no spot is ticked. The masks folder's PNGs are in the D18-4 backup; they aren't in the upgrade backup, since the app never rewrites or deletes them. A stroke ends with a refresh, so Run waits for the job with it.

Review fixes (same PR):
- The tile view always maps the pointer in texels of the full tile (the diffuse's own width), before and after Find spots, so a 4096 tile with its 2048 preview paints where the pointer is. With no resolution, the view counts the image's pixels, not its DPI-dependent size.
- A stroke, undo or clear writes its PNG and the choices entry at once, on the UI thread, so a quick look change or closing the app keeps it.
- A stored painting that can't be read stays named in the choices file until the user paints, clears or mirrors that layer.
- A mask PNG is flushed to disk before it is moved into place, and an empty or unreadable file under a hash name is written again.
- `CleanupChoicesFile`, `CleanupChoice` and `CleanupMask` keep fields written by newer versions (`JsonExtensionData`).
- The hair brush is orange, so it stands apart from the violet and magenta spot outlines.

### T9-3 Previews

Relit preview with draggable light, before/after slider, seam strip view.

Acceptance criteria:
- [x] Preview updates within 1 s for a crop after a parameter change (a light, region or mode change on a 4096 tile with its maps decoded: 31–50 ms for a 1024 crop at 1:1 and for the whole tile shrunk to 1024, `PreviewCropTimingTests`; asserted with `VM_PERF=1`)

As built: every tab has a **Preview** panel under its review sheet (`StudioPreviewViewModel`, drawn by `PreviewView`). Modes: **Before / after** (one map of the chosen tile, with a split the user drags on the preview or sets with the Split slider; a normal map is shown lit grey), **Relit** (the normal map lit with Lambert plus Blinn-Phong, `Relight`'s own shading, from a light the user drags on the preview: direction round the middle, lower towards the edge, 10° to 90°; a drag, never a click, moves it, so a double-click doesn't; optionally over the diffuse; before and after split too, the split moved by its handle at the bottom or the slider; when a run changed only the diffuse, after is the same normal map lit over the new diffuse, and the status says so) and, on Body swap, **Seam strip** (the `neck-seam_strip` sheet the last run wrote, SPEC 7.4, filling the panel's width and scrolled with the wheel or a drag). The wheel zooms about the pointer (up to 64×, texels shown as squares past 1:1), right-drag pans, double-click or Whole tile shows the whole tile. Before is the job's input map (look or body set, the edited one first); after is the map the last run of exactly this job wrote for it, found by the handlers' naming (`<input>_tone_…`, `…_neckseam_…`, `_clean`, `_brows` over `_nobrow`; the longest chain wins), so the preview never runs a job. Convert shows the tiles it wrote, after only (no before in the same UV space). Fast path (`src/VarManager.Textures/Review/PreviewCrop.cs`): only the part on screen is sampled, at the size on screen (1:1, or shrunk by a whole factor, box filter, at most 1024 px), and lit with `Relight.Render`; at 1:1 a relit crop is exactly the crop of the relit tile (test). Decoded maps are kept in one `PreviewImageCache` for all tabs (normal maps as slopes only, no alpha planes; least recently used dropped past 768 MB, but never the maps a render holds or the last render used, so a render needing more than the budget doesn't decode again on each light drag; a map is decoded once even when two renders ask at once; a file changed on disk, by size or time, is read again; emptied on another look and on leaving the screen). Renders run on the thread pool; a newer one cancels the older, whose frame is never shown. Plain files are read into memory sharing delete, so a preview never holds a file open. Tests: `PreviewCropTests` (crop and relit math, cache), `StudioPreviewTests` (modes, stale renders, slider, light, zoom, before and after files, the renderer on PNGs, a Cleanup run showing before then after). Review: `out/review/T9-3/` (`StudioPreviewReview`, `VM_REVIEW=1`: the panel rendered offscreen in every mode on procedural maps, and a relit brow crop of a sample face with a pseudo normal map).

### T9-4 Generate and history

Run jobs with progress and cancel; per-look job history; re-run after a package update.

Acceptance criteria:
- [x] Cancel leaves no partial outputs
- [x] History lists jobs per look and re-runs them

As built: each Texture Studio tab has **Run**, **Cancel** and **Open folder** (SPEC 11, as built T9-4). A run goes through the same runner as `vmtex run` (`JobRunner.Run` with a new `IProgress<JobProgress>` + `CancellationToken` overload, behind `TextureOutputRoots.Run`), on the thread pool, one job at a time. Progress is the current step (reading inputs, the handler's own steps, each file written) with a moving bar; the handlers say no fraction yet. Every studio job type checks for cancel between its stages, and the fill engine between iterations; the pickers and options are locked while a job runs, closing the app cancels it (up to 5 s for cleanup), and stray `.tmp` files under the studio folder are swept at start. A run that doesn't finish, cancelled or failed, keeps nothing: the output writer deletes every file the run wrote and every folder it created (files an earlier finished run of the same job left stay), in vmtex too. The results list the files and show the run's review sheet. History is `VarManagerData\studiohistory.json` (schema 1, `DataFile` save and load; a corrupt file is set aside and the history starts again; not in `UpgradeBackup`, since outputs can be regenerated), newest 500 runs. Each tab lists its runs for the look on screen (Convert: the skin folder), newest first, with Re-run (the recorded job.json) and Open outputs. When the library has a newer version of a job's input package, the entry says so and offers Re-run with the newer package: the same job with those inputs moved to the newest version, in its own output folder. Tests: Run from the screen writes the same bytes as `vmtex run` on the saved job (the converter on the synthetic DAZ library). No tab builds a generated look yet, so there is no "Stage for VaM" action; staging stays with `vmtex look --stage` (T8-2) until a tab builds a look. Chaining tone into seam is T9-5.

### T9-7 Brows tab: a clear step-by-step flow, face maps only

User feedback (0.9.11): the brow function is unintuitive, and the look list on the Brows tab should show only the face maps, not torso, limbs and genitals.

Acceptance criteria:
- [x] On the Brows tab the look list shows only the face: looks without a face diffuse are hidden, with a note saying how many; each row shows the face maps ("face: diffuse, normal") and the face resolution. A per-tab option the picker understands (`TextureSetScope`), so other tabs keep today's list. View model test
- [x] The tab reads as numbered steps in plain words: (1) Find the brows, (2) choose Remove the brows or Remove and regrow, (3) Run, then compare before and after. One plain sentence each; no tool names in the main text (they stay in tooltips and job.json)
- [x] Hair flow is no longer a separate choice: Find runs the hair flow job after it, and "Show hair flow" on the result shows it instead of the outline
- [x] The result shows a before/after of the face around the brows (the face normal map, lit, after a remove), large enough to judge
- [x] job.json and vmtex unchanged: old brow jobs still load, and for the same choices the tab writes the same job as before (test)
- [ ] User checks in the app

As built: the Brows tab has three numbered step cards; the step Run does now has the accent edge. Step 1's button and step 2's two buttons choose what Run does (the jobs are the ones the tab built before: `brow-detect`, and `brow-remove` with `mode` `removeOnly` or `generate`); step 3 holds **Run: find the brows** / **Run: remove the brows** / **Run: remove and regrow**, Cancel, Open folder, the status and the files written. After `brow-detect` finishes for the look on screen, Run starts `brow-flow` on the same face: the job the old Hair flow choice built, in its own folder and history entry, deterministic like any job (a new `FollowUpJob` hook in `StudioTabViewModel`). Under the steps, **Brows found** shows the outline sheet (`face_brow_overlay`) of the Find job for this face, or with **Show hair flow** the flow sheet (`face_brow_flow_overlay`); both are found by the jobs' own folders, so they stay on screen on step 2. The preview sits right under it and zooms on the brow on the tile's left with a margin (from Find's `face_brow.json` spine samples, else the edit mask's box), once per new record or mask; after a remove it shows the face normal map lit, before and after. The look picker takes a `TextureSetScope` (zones to show, map required) from the tab on screen: on Brows it lists looks with a readable face diffuse, rows say "face: diffuse, specular, gloss, normal" and the face resolution; the picked look stays listed (marked "no face maps") when it doesn't fit, so moving between tabs never drops it. The Look maps card shows only the face row on Brows. Shared changes: `StudioTabViewModel` (`LookScope`, `HasOwnResultLayout`, `FollowUpJob`, `LoadSheet` protected), `TextureSetPickerViewModel` (`Scope`, `HiddenCount`), `LooseMapsViewModel` (`ShownZones`, `ShownRows`), `StudioPreviewViewModel.ShowRegion`, and the shared tab body hides its own Run, review sheet and preview on a tab that lays them out itself. Tests: `BrowsTabTests`. Review: `out/review/T9-7/brows_*.png` (`BrowsTabReview`, `VM_REVIEW=1`: the screen rendered offscreen on the synthetic library, with real Find and Remove and regrow runs on a procedural face with painted brows when the samples' G2F files are there).

### T9-5 Body swap: tone match and neck seam in one run, either direction

User request (2026-12-09): tone match and neck seam are usually both needed to match a face to a body; and a choice to tone match the body maps to the face or the face map to the body's tone.

Acceptance criteria:
- [x] One Body swap run can do tone match and then neck seam together. Both are on by default, and each step can still be switched off (the tab's Tone match and Neck seam boxes; job `body-swap` parameters `tone` and `seam`)
- [x] A direction choice: match the body maps to the face's tone (the default, and today's behaviour), or match the face map to the body's tone (`direction: body | face`, in `body-swap` and in `tone-match`)
- [x] Both directions edit all maps of a tile together (diffuse, normal, specular, gloss) and keep texels outside the edit bit-identical (texture rules 3 and 6) (the tone step edits the diffuse only, SPEC 6; the seam step levels every map given with one seam geometry. Synthetic test: in the face direction every torso map's pixels equal the body set's and the face's gutter beyond the pad is bit-identical; the face's gloss and normal maps are leveled with it)
- [x] It is fully described by job.json and reachable from vmtex (texture rule 5). The same job and seed give byte-identical output. Old job files without the new fields keep today's behaviour (a `body-swap` run writes the same bytes as `tone-match` and then `neck-seam` on the toned file; `tone-match` and `neck-seam` job files from main write the same files, by content hash, on this branch, checked on the samples. One intended change: the tab's neck-seam-only job now also takes the normal maps when both sets have them (texture rule 6), so for such sets the job the tab builds, and its output, differ from main's)
- [x] Review sheets for both directions on the samples go to `out/review/T9-5/` (`BodySwapReview`, palest and darkest sample skin swapped both ways, both directions)
- [x] It runs from the screen through the T9-4 Run, Cancel and history, with cancel checkpoints in the combined run (each step reports "Tone match: …" / "Neck seam: …"; a cancel during the seam step removes the tone step's files too)

As built: job `body-swap` (`BodySwapJob`) runs `ToneMatchJob` and then `NeckSeamJob` themselves through the run's output writer (`JobContext.ForStep`); no algorithm of its own. The neck seam reads the toned map back from the file the tone step wrote. Inputs: figure and UV set .dsf, the look's body tiles, the body set's, the look's face map per `maps` type, the body set's torso map per `maps` type other than diffuse. Writes both steps' files and `body-swap_report` (for each tile and map, the file to use). Face direction: `tone-match direction: face` fits the transform from the two sets' body statistics with the roles swapped (the look's body tone onto the body set's) and applies it to the look's face, so the face keeps its own relation to the body it was made with; global only. In the face direction the neck seam then defaults to `faceShare` 1, `detailShare` follows `faceShare` (so at the default the body set's maps stay as they are and the face takes the whole step; a lower Face share hands the torso the same part of the detail step as of the colour step), and `maxDetailGain` defaults to 2: with β 1 the leveler's 2× boost cap doesn't apply, and without this the face's detail could be raised up to 16×. The tab builds `body-swap` for both steps or for the face direction, and `tone-match` / `neck-seam` as before for one step in the body direction (same jobs, same output folders); Face share keeps its own value per direction (0.7 body, 1 face); normal maps now go along to the neck seam when both sets have them. Samples (2048, palest and darkest skin both ways): neck step 2.8–3.8 → 1.0–1.2 ΔE in all four runs (face direction 1.04 and 1.19 with the gain cap; 1.24 and 1.24 without it, where one face's detail ratio went 0.58 → 1.01 uncapped and 0.81 capped); face direction moves the face 6.7–9.0 ΔE and the torso 0.00; body direction moves the face at most 0.02.

### T9-6 Pick loose map files from anywhere

User request (2026-12-09): "I also want the ability to manually select loose map files from outside the VAM folder structure."

Acceptance criteria:
- [x] Each map slot (diffuse, normal, specular, gloss, per tile) can be set to a file picked with a file dialog, anywhere on disk: PNG, JPG, BMP and TIFF, which is what WPF's built-in codecs read. TGA isn't supported (Windows has no TGA decoder); the dialog's filter says so, and a TGA in a slot or a picked folder gets a line saying to save it as PNG. No package added
- [x] A whole loose set can be picked by choosing a folder. Maps are assigned by the usual name rules (`TextureFileNames`, as for folder sets) and can be changed by hand
- [x] Loose files are only read, never moved or changed (texture rule 1) (test: a run leaves the file's bytes, date and folder as they were)
- [x] The job.json records the full paths, and the screen shows which slots are loose files (marked in the maps card and as "loose file" in Sources)
- [x] It works in every tab that takes maps (Body swap: look and body set; Cleanup and Brows: the look). Convert already takes a folder

As built: a "Look maps" card on Body swap, Cleanup and Brows, and a "Body set maps" card on Body swap (`LooseMapsViewModel`): a grid of the four zones by diffuse, specular, gloss and normal showing the file in each slot, with "…" to pick a file and × to go back to the set's map, plus **Pick folder…** and **Clear loose files**. Loose files replace the picked set's maps in those slots (`TextureStudioSectionViewModel.Look` / `BodySet`); with no set picked they form a set of their own, named and keyed (`loose:<folder>`, for the history) after their folder. A folder replaces the picker's choice; choosing another set in the picker drops the loose files (a list rebuild or filter keeps them). Before a job is built, each loose file the job reads is checked off the UI thread: missing, not a readable format or an unreadable header gives a problem line naming the slot and path, the Sources row turns into a warning, and Run is off; sizes come from the file header, so the size checks between maps apply. If a refresh starts before an earlier check has stored a loose file's size, it is built again with the size. A folder read is dropped when the user picks a set while it is read, and a folder with no skin maps leaves the look as it was. A history entry whose job reads a plain file that is gone (a loose map, or the DAZ figure or UV set) says "Can't re-run: … is gone (moved, renamed or deleted)" and Re-run is off. `TextureSetMap.IsLoose` (in memory only) and `TextureSetCatalog.FolderMaps(minMaps)` are the Core changes. Not done: remembering loose choices per look between sessions (no stored data was added).

### T9-8 Texture Studio: a short guide in the details pane for each tool

User request: the details pane on the right is unused in Texture Studio. Show a short guide there for the selected tool, written for a non-developer: what the tool is for, what you need (which look, which maps, which DAZ files), the steps numbered and matching the tab's controls, what a good result looks like and what to do if it looks wrong, and where the result goes (staging, then the pending changes queue). Guides are plain text, one per tab, easy to update; other details-pane content for a tab (Cleanup's "Changes on this tile", T7-7) stays fully working below the guide.

Acceptance criteria:
- [x] Every Texture Studio tab shows its guide in the details pane, and it changes with the tab (view model test)
- [x] Each guide covers purpose, what you need, steps, good result and where the result goes
- [x] Wording checked against the tab's actual labels (read the XAML; quote button labels exactly)
- [ ] User checks in the app

As built: one guide per tab (Body swap, Cleanup, Brows, Convert: the four tabs on the screen), as embedded Markdown files `src/VarManager.App/TextureStudio/Guides/<tab key>.md`, read by `StudioGuide` (a small subset: `#` title, `##` headings, `1.` steps, `-` bullets, paragraphs, `**bold**` for control labels; anything else shows as plain text; a tab with no file gets a one-line "no guide yet"). The section's detail is now a `StudioDetailViewModel` per tab (made once, kept): the guide in an expander headed "How to use <tab>", and the tab's own detail below it (`Extra`: Cleanup's `CleanupDetailsViewModel`, null elsewhere), drawn by `StudioDetailView`. Alone, the guide fills the pane and scrolls; with Cleanup's list below, it takes at most 360 px and scrolls on its own, and the list keeps the rest. Whether the guide is open is remembered in settings (`UiState.StudioGuideCollapsed`, a new field, default false: the guide opens, also for settings from before), through `DetailPaneState.IsStudioGuideExpanded`, shared by every tab. Each guide's "Where the result goes" says what happens today: results are saved in the staging folder (`TextureStaging\studio\<tab>`), **Open folder** shows them, nothing goes into VaM from the tab, and files reach VaM only through **Pending** and **Apply** (no tab stages a generated look yet, T9-4). Tests: `StudioGuideTests` (the guide follows the tab and Cleanup keeps its list; one detail per tab; the folded state in the UI state and its default for old settings; every tab has its own guide; each guide has the five headings in order with text under each, numbered steps 1 to n, staging, Pending and Open folder in "Where the result goes", no backlog ids; every bold label is a string the Texture Studio's XAML or view models show, or Pending and Apply; the parser), `CleanupDetailsTests` updated for the new detail. Review: `out/review/T9-8/` (`StudioGuideReview`, `VM_REVIEW=1`: the pane rendered offscreen on each tab, on Cleanup before and after Find spots, and folded).

## T13 Skin Builder (epic VM-278)

A new Texture Studio tab: every tool sends its outputs here; it writes one VaM skin preset per look and hands the look to the Package Builder. Spec: `docs/phase2/CONVERT-EXTRAS-AND-SKIN-BUILDER.md` section 3. T12 stays reserved for figure morph conversion (Phase 3). Assumed defaults: the preview approximates VaM's skin shader; lip and makeup layers go in the face Detail slot by default.

### T13-1 Skin preset model, reader and writer (VM-279)

Reads and writes VaM's skin preset format, also inside `.var` packages. Slider names, ranges and defaults come from the user's sample presets in `samples\Skin presets\` (all minimum, all maximum, optionally defaults), shipped as a data file and overridable in app data; nothing hardcoded.

Acceptance criteria:
- [x] Round trip of all 12 skin presets in the user's install is lossless
- [x] Ranges loaded from the samples

As built (format part): `VarManager.Core/SkinPresets` (SPEC section 16). `VamJsonDocument` keeps the file's text as read and edits only the changed value's characters (new fields added after the last one in VaM's layout); `SkinPreset` gives typed access to the character, `setUnlistedParamsToDefault`, the h/s/v colours, the numeric sliders, Face and Nails, the 24 slot URLs and the `autoBlendGenital*` fields, and reads loose files and files inside packages through `PackageEntryReader`. Lossless means byte-identical: run against the user's test install (`VM_VAM_ROOT`), all 12 skin presets come back byte for byte, also after reading every typed field and after an edit and its undo, and each parsed tree written fresh in VaM's format equals the file. Ranges: `SkinSliderRanges` (computed from all-minimum, all-maximum and optional defaults presets found by name in `samples\skin-presets\`) and `SkinSliderRangeStore` (`VarManagerData\skinsliderranges.json`) are built and tested on synthetic presets; the real import (below) is wired up in T13-4.

As built (ranges, after the user added the samples): the samples are `samples\Skin presets\` (`Preset_Skin preset MIN.vap`, `Preset_Skin preset MAX.vap`, no defaults preset); `SkinSliderRanges.FindSamplesFolder` accepts the folder in any case with a space, dash, underscore or nothing between the words. A field with the same value in both presets isn't a slider, so the import gives exactly the nine skin sliders (teeth, tongue, mouth and `renderQueue` drop out). Without a defaults preset the defaults come from the built-in "Lexi (VaM default)" profile. The result ships as the embedded data file `SkinPresets/skin-slider-ranges.json` (`SkinSliderRanges.BuiltIn`), used when `VarManagerData\skinsliderranges.json` has none (`SkinSliderRangeStore.LoadOrBuiltIn`; app data overrides it as a whole; a corrupt file falls back to the shipped ranges). Ranges are soft: values outside them (built-in Kayla's Specular Bumpiness 1.464 on a 0..1 slider) are kept and written unchanged; `SpanFor(value)` extends a slider's span to show one. Two built-in slider profiles for T13-4, as data in `SkinPresets/skin-profiles.json` (`SkinProfiles`): "Lexi (VaM default)" and "Kayla", with the values VaM's skin menu shows and VaM's own h/s/v colours (SPEC 16.2 and 16.3, with the range table). Tests: `SkinSliderRangesTests`, `SkinProfilesTests`, `SkinSliderRangesSampleTests` (the real import, and that the shipped file equals it; with `VM_SAMPLES`), `SkinProfileInstallTests` (the profiles against VaM's REN presets; with `VM_VAM_ROOT`).

### T13-2 Tray and Send buttons (VM-280)

Acceptance criteria:
- [x] Every listed tool (Convert, Body swap, Cleanup, Brows, Genitals, Merge layers, the bulk set job) can send to the tray
- [x] Tray contents survive a restart

As built: a fifth Texture Studio tab, **Skin Builder** (`SkinBuilderViewModel`; the look pickers are hidden on it, its guide is `Guides/skin-builder.md`), for now the tray with a marked place below it for the slot grid, character and sliders. **Send to Skin Builder** on Convert, Body swap, Cleanup and Brows (the last run's maps: own job, follow-up and genitals tile), on every History entry (that run), and on the genitals tile card (the newest torso's tile). Merge layers and the set job have no tab: the tray's **Add from a job folder…** reads a job output folder (studio staging or any `vmtex` `--out` folder) and its job copy (`job_<hash>.json`): a convert job with `classes` is a set job and arrives as one group marked Set; a merge-layers folder's `_merge_*.json` (`kind: faceDetail`, `output`) marks its map as a merged face detail. Which outputs are maps and what each is (`VarManager.Core/SkinBuilder/SkinTrayGather`): review sheets, overlays, masks and reports are left out by name; the kind comes from the run's own records (the set report's class per variant part: make-up face, make-up detail, lip map, lip detail or decal, eye; the merge record; the genitals tile's `slots`; a body swap's report, whose final maps replace the tone step's), then the tool's inputs (an output named after an input is that input's zone and map), then the words in the name; the user can change it per map. Entries reference files and are never copied; a file that is gone shows as missing, **Remove missing** clears them; a run sent twice isn't added twice. Stored in `VarManagerData\skinbuildertray.json` (`SkinTrayStore`: schemaVersion 1, atomic save with .bak, lenient load, a corrupt file falls back to the .bak or an empty tray with a notice and is kept aside); precious, so `UpgradeBackup` and the D18-4 backup include it. Kinds carry the slot they go in for T13-3 (`SkinTrayKinds.Slot`: detail maps to face Detail, decals to face Decal, make-up face to face Diffuse, eye maps none). Tests: `SkinTrayTests` (Core), `SkinBuilderTrayTests` (App: each tool sends, history send, genitals card, set as one group, merge, restart, missing file, corrupt file, the tab), `ConvertSetTests` (a real set job's folder reaches the tray with its kinds), the compatibility tests (a folder without the file loads an empty tray). Review: `out/review/T13-2/` (`SkinBuilderReview`, `VM_REVIEW=1`).

### T13-3 Slot grid and character (VM-281)

Acceptance criteria:
- [x] A converted set fills the grid (face, torso, limbs, genitals × Diffuse, Specular, Gloss, Normal, Detail, Decal) automatically
- [x] A UV mismatch is shown, with the matching characters offered

As built: the **Skin preset** card above the tray on the Skin Builder tab (`SkinGridView` over `SkinGridViewModel`), a thin view of the Core model `SkinGrid` (SPEC 16.6). An empty grid fills from any send; a whole converted skin (Convert, set job) also replaces a grid only the app filled; a grid the user changed keeps its maps until **Fill grid** on a tray group is pressed. With several maps for one slot the plain map wins, then the first that isn't missing; make-up and lip maps beyond that are the user's choice in the slot's menu. A slot takes a map by dragging from the tray, from its menu (tray maps for it, **Pick a file…**, **Empty this slot**) or the Delete key to empty it. The character dropdown holds only characters whose UV set (T8-3's `characteruvsets.json`) matches the maps; a converted skin is Base Female and starts on Lexi, VaM's default character. A mismatch, or maps made for different UV sets, shows a warning naming both UV sets and up to six matching characters as buttons; a character the user chose is never changed by the app. VaM's genital auto-blend goes off per part as in T11-8c: the color blend with a genitals diffuse in its slot, the specular, gloss and normal blend with one of those; otherwise its settings show. `SkinGrid.WriteTo` puts it all in a `SkinPreset` for T13-5 and T13-7; nothing writes a preset file or stages anything yet. The work survives a restart (`VarManagerData\skinbuilder.json`, precious, in both backups). Phase 1 change: `MainWindow`'s file drop leaves a dragged tray map to the slots. Tests: `SkinGridTests` (Core), `SkinGridViewModelTests` (App), the compatibility tests. Review: `out/review/T13-3/` (`SkinGridReview`, `VM_REVIEW=1`).

### T13-4 Sliders and slider profiles (VM-282)

Acceptance criteria:
- [x] Every slider writes the right preset field
- [x] A profile attached to a set loads with it

As built: the **Sliders** card below the tray on the Skin Builder tab (`SkinSlidersView` over `SkinSlidersViewModel`), a thin view of `SkinSliders`, which is part of `SkinGrid`; `SkinGrid.WriteTo` writes the whole work, sliders included (SPEC 16.7). Three colour pickers, the nine numeric sliders, and Face and Nails with the choices each character really has in VaM. The user's profiles, and the sets they are attached to, are in `skinprofiles.json`. A set's profile loads when the set fills the slots, unless the sliders hold changes no profile has: those stay, and the set's profile is offered. Deferred: there is no button to import slider ranges (the shipped ranges are used; `skinsliderranges.json` still overrides them). The look in VaM is checked at the T13-9 gate.

### T13-5 Desktop preview, approximate (VM-283)

GPU rendering allowed for this preview only, never for map processing: needs a CLAUDE.md exception to texture rule 8 before this item starts.

Acceptance criteria:
- A known VaM skin preset, viewed next to a VaM screenshot the user supplies, looks plausibly similar (user check)
- [x] Moving each slider visibly changes the preview the same direction VaM does

As built: a CPU renderer (`VarManager.Textures/Preview`), not the GPU: it meets the timing, needs no shader compiler, and renders headless for tests, the CLI and the swatch (T13-6). The CLAUDE.md exception to texture rule 8 is recorded for this preview only and isn't used. The G2F figure is read at run time from the user's `.dsf` files (face, torso, limbs, and the eyes in fixed colours; the genitals tile is VaM's own graft, which no `.dsf` has, so it isn't drawn). Two stages: a camera change rasterizes and samples every map once; a slider change only re-shades, 21 to 27 ms at 720 × 960 in Release on the user's machine (logged; asserted under 100 ms with `VM_PERF=1`). Shader and studio in SPEC 16.5. Every numeric slider and the three colours move a measured quantity the expected way, on a procedural sphere (`SkinPreviewTests`) and on the G2F figure with VaM's Lexi maps (`SkinPreviewReview`); Global Illumination Filter isn't shaded (what it does in VaM isn't known), so it changes nothing in the preview. The control (`SkinPreviewView` over `SkinPreviewViewModel`, labelled "Approximate preview: the final check is in VaM.") and `vmtex preview` are built; the Skin Builder tab wasn't merged yet, so T13-3 and T13-4 put the control in the tab and feed it the slots and sliders. Review renders in `out/review/T13-5/`.

### T13-6 Swatch thumbnail with pack counts (VM-284)

Acceptance criteria:
- [x] Counts match the package contents
- [x] Text readable at VaM's thumbnail size

As built: `VarManager.Textures/Swatch`, job type `swatch`, `vmtex swatch` (SPEC 16.4). A 512 px JPEG (`<name>_<hash>.jpg`, plus a `.json` record of region, colours and counts) of the face diffuse around the eyes, nose and mouth: the region is the `face_features` region mask's extent on the face tile, from the figure and UV set .dsf files at run time, grown by 4 % and made square (or a `region` parameter). The picture comes from a pluggable renderer; only `flat` exists until T13-5: the crop × the base preset's Skin Color (h,s,v from the preset, multiplied in linear light). Counts come from a package-content description (`contents`: `{kind: lips|makeup|eyes, variant}` items; one count per distinct variant, zero counts left out; T13-7 fills it from the real package), drawn one line per non-zero count, right-aligned bottom right (stacked lines read at thumbnail size, one slash-separated line wouldn't), bold Segoe UI 50 px at 512 (lines 0.8 of the line height apart, 10 px from the edges, so the block sits beside the mouth rather than over its corner) with a dark outline, colour from Settings (Skin Builder card, `skinBuilder.swatchTextColor`, default #FFD400). VaM's preset thumbnail size wasn't measured: estimated 96 to 200 px; the readability test and the review images cover 96, 128, 160 and 200. Copying the JPEG next to the `.vap` under the preset's name is T13-7's.

### T13-7 Package per look (VM-285)

Acceptance criteria:
- One package per look holds the preset, every map it uses and all extras
- Built package loads in VaM with textures resolved (user check)

### T13-8 Open existing skin presets (VM-286)

Acceptance criteria:
- The 12 presets in the user's install open with all slots and sliders populated

### T13-9 USER GATE: Skin Builder in VaM (VM-287)

Two converted V4 sets and one G8 set, through bulk convert, Skin Builder and Build VAR.

Acceptance criteria:
- The preset applies correctly, the slider values look as set, the extras can be swapped in and the thumbnail counts are right (user check)

## T10 Optional extras

### T10-1 LaMa fill (ONNX)

Optional ML fill for large regions, on native-resolution crops, as an alternative detail fill. Needs a runtime package (ONNX Runtime): ask the user before starting (CLAUDE.md, no runtime NuGet packages without approval).

Acceptance criteria:
- Off by default; model downloaded on demand; same sync rules as T3-3

### T10-3 Poisson seam correction

Replace falloff-based seam correction with a Poisson membrane if T6 shows artifacts.

Acceptance criteria:
- Only built if T6-4 feedback asks for it

### T10-4 Resize areolas on a skin texture (future)

**FUTURE: don't start.** User decision (2026-12-09): core features come first. Pick this up only when the user asks for it.

Resize the areola on a skin texture while keeping natural skin around it.

Method:
- **Outline and centre:** the areola outline comes from the generated region masks (T2-6) and can be adjusted with the mask brush (T9-2). The centre comes from the 3D nipple position.
- **Scaling:** frequency separation. Scale only the colour layer around the centre, with a soft transition ring, and keep the original fine skin detail around it.
- **Shrinking:** the uncovered ring is filled with nearby skin (T3 fill).
- **Enlarging:** areola colour goes over the existing skin detail.
- **Other maps:** normal, specular and gloss maps follow the same change, so lighting matches the new size.
- **Sides:** both sides together, or each side separately.
- **Settings:** size (%), roundness (oval), edge softness, and a before/after preview.

Not included: nipple size. The nipple is mesh shape in VaM (morphs), so a texture-only change would misalign with the 3D bump. At most, the texture follows a nipple morph the user has already set.

Depends on T2-6 region masks, T3-2 PatchMatch fill, T3-3 multi-map sync and T9-2 mask brush.

Acceptance criteria (draft):
- Texels outside the dilated areola area are bit-identical on every map
- At 80% and 120% size the relit preview shows no ring or seam at the edge
- Mirror symmetry: both sides change by the same amount unless set separately
- USER GATE: a resized look checked in VaM
