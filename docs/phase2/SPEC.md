# Var Manager Phase 2: Texture Studio

Skin texture tools for VaM 1.x Person atoms, built into the Var Manager desktop app, with a small addition to the VaM plugin. Everything runs locally. Nothing in this phase modifies a `.var` or a source texture.

Backlog: `docs/phase2/BACKLOG.md`. Rules: `docs/phase2/CLAUDE-additions.md` (merged into `CLAUDE.md` in T0-1).

## 1. Goals

1. **Body swap that keeps the face.** Keep a character's face diffuse map and swap in the torso, limbs and genital maps from another texture set.
   - **a. Neck seam:** no visible seam where the face tile meets the torso tile.
   - **b. Skin tone:** the swapped body keeps the original character's skin tone (a tanned set swapped onto a pale character stays pale), while its detail (pores, texture, normal, specular and gloss) comes from the new set.
2. **Cleanup.** Remove blemishes, scars and pubic hair from diffuse, normal, specular and gloss maps, with UV island borders and texture quality preserved.
3. **Normal maps.**
   - **a.** Remove blemishes (moles, melanomas) that show in the normal map, including ones that don't show in the diffuse.
   - **b.** Remove pubic hair from the normal map.
   - **c.** Remove the existing eyebrows from the normal map and generate new eyebrow normals guided by the diffuse map. This must give a good result even when the diffuse brows are soft or low-detail.

4. **Legacy skin converter.** Convert skins made for Victoria 4, Genesis 3, Genesis 8, Genesis 8.1 and Genesis 9 Female, and G2F character UV sets, into VaM's G2F layout. Section 15. The method is proven by a working prototype (`docs/phase2/converter-prototype/`), checked in VaM for V4, G3 and G8.

Non-goals for this phase: a 3D preview, GPU processing, ML models (optional in T10).

## 2. Architecture

| Part | What | Notes |
| --- | --- | --- |
| `src/VarManager.Textures` | Image processing library | Desktop only. Not in `Shared`. |
| `src/VarManager.Textures.Cli` | `vmtex` command-line harness | Every algorithm is reachable here before any UI exists. |
| DAZ `.dsf` reader | Reads figure geometry, UV sets and geografts from the user's DAZ library | Desktop only. Section 15.3. |
| Plugin: mesh dump (optional) | Verifies a VaM UV set against its `.dsf` | Follows the plugin/Shared constraints in `CLAUDE.md`. |
| Desktop UI: Texture Studio | New screen (T9) | Built in Phase 1's UI framework. |

Integration points with Phase 1 are listed in section 12. T0-1 fills that section in from the real code before any Phase 2 code is written.

**Image library.** WPF's built-in codecs (`System.Windows.Media.Imaging`: `PngBitmapDecoder`/`Encoder`, `JpegBitmapDecoder`, 8- and 16-bit formats) for decoding and encoding, so Phase 2 adds no runtime NuGet package (user decision, T0-1). `VarManager.Textures` and `vmtex` therefore target `net10.0-windows`. Do all processing in our own planar `float[]` buffers, never in WPF bitmap types.

**Processing model.** Every operation is a pure function from input maps plus parameters to output maps. A **job file** (`job.json`) records the inputs, all parameters and the random seed. The same job file gives identical output. The UI only builds job files and runs them.

## 3. Conventions

- **Resolution scale.** Pixel parameters in this spec are given for a 4096 px tile. Scale them by `s = tileWidth / 4096`.
- **Color.** Diffuse maps are sRGB. Convert sRGB → linear → XYZ (D65) → CIELAB for color statistics and tone work. Specular and gloss maps are single-channel and treated as linear data.
- **Internal precision.** `float32` per channel.
- **Output.** Lossless PNG. 8-bit by default (VaM shows 8-bit anyway), with a 16-bit option once open check O4 is answered. Pixels outside the edit mask are copied bit-identical from the source. Only edited pixels are re-quantized, with light triangular dither on diffuse maps to avoid banding.
- **File names.** Outputs get new names with a short content hash, for example `torso_D_3fa91c.png`. VaM caches compressed textures by path, so reusing a name can show a stale cached texture.
- **Tiles.** "Tile" means one VaM skin zone map: face, torso, limbs, genitals. "Set" means a group of tiles (diffuse, specular, gloss, normal per zone) from one creator's texture set.

## 4. UV data

All seam, mask and orientation work depends on knowing the mesh's UV layout. G2F and G2M topology is fixed, but VaM base characters use different **UV sets** (for example Base Female, Olympia, Victoria 7). All UV data is stored per UV set.

### 4.1 Mesh and UV source: DAZ `.dsf` files

The mesh and UV data come from the user's own DAZ library, read directly from DAZ's `.dsf` files. No export step, and nothing from DAZ is ever shipped with the app or committed to git.

- G2F geometry: `data/DAZ 3D/Genesis 2/Female/Genesis2Female.dsf` (21,556 vertices, 21,098 polygons, 28 material groups)
- VaM's base layout: `data/DAZ 3D/Genesis 2/Female/UV Sets/DAZ 3D/Base/Base Female.dsf`
- other G2F UV sets (Victoria 5, Victoria 6, character UVs): any `.dsf` under `Genesis 2/Female/UV Sets/`

DAZ's G2F vertex order matches VaM's. That's confirmed: textures converted through these files load correctly aligned in VaM. The `.dsf` format is described in 15.3; the reader is shared by every Phase 2 feature.

VaM tile membership per G2F material group (VaM's own UV templates confirm it):

| VaM tile | Material groups |
| --- | --- |
| face | Face, Lips, Nostrils |
| torso | Ears, Head, Hips, Neck, Nipples, Torso |
| limbs | Feet, Fingernails, Forearms, Hands, Legs, Shoulders, Toenails |
| genitals | the G2F genitalia mesh; layout is torso-like (open check O7) |

As built T11-8a: the genitals tile's graft, inner-island, ring and opening-zone masks come from VaM's genitals UV template and VaM's `FemaleBase` maps, not from mesh data (job `genital-masks`; docs/phase2/T11-8-genitals-tile.md 3.1 "As built").

As built T11-8b: genitals donors (the maps the genitals tile takes its labia and opening from) are listed and checked against those masks by `GenitalDonorCatalog` (job `genital-donor-check`, `vmtex genitals donors`); the default donor is in settings (`genitals.defaultDonor`), a look's choice in user.json (`genitalDonors`), and VaM's `FemaleBase` is the fallback (docs/phase2/T11-8-genitals-tile.md 3.2 "As built").

**Plugin mesh dump (optional, T2-5).** A plugin action that dumps the live Person's vertex positions and UVs to the shared folder, used only to verify that a VaM UV set matches its `.dsf` (and for UV sets that exist only in VaM, if any turn up).

### 4.2 Derived UV data (desktop)

Built once per UV set and per tile resolution, then cached in app data:

- **Island map:** per texel, the UV island id (`-1` for the gutter). Rasterized from the triangles.
- **Surface map:** per texel, the surface id. Gives free masks for fingernails, toenails, lips and anything else the mesh separates.
- **Position map:** per texel, the 3D position on the G2F mesh (interpolated from its triangle). Used to generate region masks and to mirror masks (4.3).
- **Frame map:** per texel, the 3D directions of +U and +V (from the triangle containing it), plus **texel size in mm** (from 3D triangle area ÷ UV area). Used for tangent-aware patch donors, eyebrow flow direction ("up" on the face) and physical strand sizes.
- **Seam table:** every UV boundary edge whose mesh edge has a partner on another island, within the same tile or across tiles. It's stored as pairs of sample points along the edge at about 1-texel spacing: `(tileA, uvA, tileB, uvB, arcLength, seamId)`. Seams are named; the important ones are `face|torso` (neck), `torso|limbs` (shoulders, hips), `torso|genitals`. The naming rules are data (`seam-names.json`): a seam has a name from its tiles (or tile and surfaces), a part where the rules give one (`face|torso` is split into neck, hairline and ear; `torso|limbs` into shoulder and hip), and a side (left, right or center) from where it sits on the body.
- **Edge padding:** after any edit, island content is dilated into the gutter (8 px × s) so mipmapping doesn't pull gutter color into the edges. Applied to every output map.

### 4.3 Region masks

Region masks tell the tools where to look: brows on the face tile, the pubic area, the areolas. They are **generated** per UV set and tile resolution from the `.dsf` geometry, not hand-painted and not shipped (user decision, T0-1): nothing derived from DAZ content goes into git or the app. They're cached in app data with the other derived UV data.

**Generated masks.** Each mask is defined by rules over the G2F mesh in 3D: material groups, plus distances and directions from landmarks such as the eye, nipple and navel vertices. The rules are rasterized through the UV set (the position map in 4.2), then feathered. The rules live in a data file, measured in cm on the mesh, never in texture pixels, so one rule works for every UV set and character. They describe search areas, not exact shapes: detection (sections 8 and 9) finds the exact brow or hair inside them. Exact rules are worked out in T2-6 and checked on overlay sheets.

| Mask | Tile | Used by | Rule (starting point, tuned in T2-6) |
| --- | --- | --- | --- |
| `areola` | torso | tone stats exclusion | the Nipples group grown by a radius around each nipple |
| `genital_mucosa` | genitals | tone stats exclusion | inner genital surfaces (needs O7) |
| `pubic_search` | torso + genitals | pubic hair detection | front of the body between the hips, below the navel, down onto the genitals |
| `brow_search_L`, `brow_search_R` | face | brow detection | above each eye, from the nose bridge to the temple, up into the forehead |
| `face_features` (eyes, lips, nostrils, brows) | face | blemish detection exclusion | Lips and Nostrils groups, eye openings grown by a margin, the brow search areas |

Fingernails, toenails and lips come straight from the surface map where the mesh has those surfaces.

**Manual masks.** The user can paint any mask by hand instead of, or on top of, a generated one: with the brush (UI, T9-2) or as a PNG (CLI). A painted mask either **adds** to the generated one, **subtracts** from it, or **replaces** it. Painted masks are the user's data: they're stored in app data per UV set, or per look when they belong to one character (for example a scar), and never in git. The same applies to edit masks for cleanup (8.1).

**Mirror.** Any mask, generated, painted or an edit mask, can be mirrored to the other side of the body: mask one nipple, mirror it, and the other nipple is masked too. Mirroring works on the surface, not the image: each texel's 3D position (position map, 4.2) is reflected across the body's center plane (x → −x), and the mask value is read at the mirrored surface point on the same UV set. So it works when the two sides sit on different islands or tiles, or when the layout isn't symmetric. Modes: **add** the mirrored copy to the mask (default), or **replace** the other side with it. A texel near the center line maps onto itself. Available in the UI (T9-2) and as `vmtex mask mirror`.

`vmtex uv-wire` exports a UV wireframe PNG per tile, for painting masks and checking them.

## 5. Shared building blocks

### 5.1 Frequency separation

- **Masked Gaussian (normalized convolution):** blur `(I·W) / blur(W)` where W is the valid-texel weight (inside the island and not excluded). Blurs never mix across islands or pull in gutter or excluded pixels.
- **Base and detail:** `base = maskedBlur(I, σ)`, `detail = I − base`. Diffuse in Lab, specular and gloss as single channel, normals in slope space (5.2).

### 5.2 Normal map representation

- **Decode:** `n = 2·rgb − 1`, VaM convention green = −V (DirectX-style, O5; `NormalDefaults.VaM`): green is flipped on decode and encode so slopes are +v-up inside. A per-set "OpenGL normal map" toggle (`opengl`) keeps green as +V for maps made that way.
- **Slope space:** `p = −nx/nz`, `q = −ny/nz`, with `nz` clamped at ≥ 0.05. Slopes are additive, so frequency separation, blending, filling and strand addition all happen in `(p, q)`.
- **Encode:** `n = normalize(−p, −q, 1)`, then `rgb = (n + 1)/2`.
- **Detail normals:** `detail = (p, q) − maskedBlur((p, q), σ_shape)`, with σ_shape = 40 px × s by default. The base layer holds shape: brow ridge, mons, muscle definition. Hair, pores and small moles are in the detail layer.
- **Curvature:** `κ = ∂p/∂u + ∂q/∂v` (Laplacian of the implied height), with v up the image, so in pixel terms `∂q/∂v = −∂q/∂y`. Used for blob detection.
- **Rotation:** to move a normal-detail patch between areas whose UV frames differ by angle φ in the surface plane, rotate `(p, q)` by φ. Only when the patch itself is turned by φ in UV as well (rotated sampling of every map); a patch moved by translation alone keeps its slopes as they are (see 5.3, as built).

### 5.3 Fill engine

Used by cleanup, normal cleanup and brow removal. Inputs: a set of aligned maps for one tile (any of diffuse, normal, specular, gloss), an edit mask, a per-map policy, and donor constraints.

1. **Mask prep:** dilate the mask by 3 px × s and feather it over 4 px × s.
2. **Split** each map into base and detail (σ_base = 24 px × s for diffuse, specular and gloss; σ_shape for normals).
3. **Base layer, per policy:**
   - `replace`: harmonic (membrane) fill. Solve Laplace's equation inside the mask with the surrounding base as the boundary condition, using a multigrid or conjugate gradient solver. This removes the blemish's or hair's color and keeps the tone continuous.
   - `keep`: leave the base as is. Used for normals when removing hair or brows, so shape survives.
4. **Detail layer:** PatchMatch-based completion (Barnes et al. 2009, with Wexler-style multi-scale EM voting). It runs on a **guide** that stacks the detail layers of all supplied maps, weighted so diffuse L and normal slopes dominate.
   - Patch size: 9 px × s. Pyramid: until the mask is about 4 px across (thickest part).
   - Donors must be: on the same island, outside every edit and exclusion mask, within the donor radius (default 10% of tile width, or a user-drawn donor region), and with a frame angle within 20° of the target (from the frame map: the angle between the +U directions and the angle between the +V directions both at most 20°).
   - Reuse penalty: a candidate donor costs 0.1 × (sum of squared guide weights) more for each other hole texel already taking its centre from the same donor texel (the occurrence term of Kaspar et al. 2015), so the fill doesn't copy one spot again and again.
   - Masks (edit, exclusion, donor region, island) count a texel when its value is above 0.5.
   - Deviation from the first draft (T3-2, measured on painted dots in a procedural skin texture): with the pyramid stopping at about 16 px, the top level's hole was seeded too smoothly and up to 87 hole texels took their content from one donor texel, a visible flat repeat. Stopping at about 4 px brought that to at most 4, and with the reuse penalty 2997 of 3042 targets have distinct donors. Both are job parameters (`coarsestSize`; the penalty in `PatchMatchOptions.ReusePenalty`).
5. **Sync:** one correspondence field (offset map) is computed and then applied to **every** map's detail layer. Normal-detail patches can be rotated by the frame-angle difference (off by default; see "As built" below). That keeps diffuse, normal, specular and gloss consistent: no bald-but-bumpy skin.
6. **Recombine** base and detail, blend across the feather, renormalize normals, composite only masked texels over the source, and re-pad islands.
   - As built (T3-3, `MultiMapFill`, job `cleanup-fill`): the mask grows by 3 px × s **on its own island only** (never across a narrow gutter onto a neighbouring island) and the feather runs **inward** from the grown mask's edge over 4 px × s (both at least 1 texel), with the mask itself at full weight, so nothing outside the grown mask changes. The gutter within the padding width (8 px × s) of the grown mask is re-padded from the edited islands; all other texels are written bit-identical. The base/detail split runs per island; `replace` splits from the texels outside the mask, `keep` from the whole island. With `keep`, the swapped detail rarely averages to what it replaced over σ, so the low-pass of the change (masked blur at σ over the island) is taken out again inside the edit, faded by the feather, until it is under 1e-4 (at most 32 passes, job parameter `baseCorrection`); the base layer of 5.2, re-split from the written 8-bit map, then moves well under 0.1° (measured 0.03° on a 4096 torso). Diffuse is split and guided in RGB (luminance plus R − G and B − G), not Lab as 5.1 says, like the T3-2 fill. Alpha planes are never edited. The job takes the tile's figure and UV set .dsf for islands and frames, and the other edit masks and exclusion masks of the tile, which never donate; it refuses to write when any donor's frame is further than the angle limit from its target's.
   - Normal rotation is **off by default** (`rotateNormals`). PatchMatch copies patches by UV translation only, and tangent-space normals follow the UV frame, so translated (p, q) already line up with the copied diffuse. Rotating (p, q) without rotating the copied layout twists bumps against the diffuse. Rotating properly would need rotated sampling of the patch for every map together (diffuse, normal, specular, gloss), with the slopes rotated by the same angle; the frame-angle limit keeps that need small.
7. **Seam fix-up:** if the mask touches an island boundary that has a partner in the seam table, run seam leveling (7.1) on that seam segment, with both sides leveled to their mean, on every edited map.
   - As built (T3-4, `SeamFixup`, cleanup-fill parameter `seamFix`, default on with .dsf inputs): a seam sample is leveled when an edited texel (one that differs from the source) lies within the band (6 px × s) of either side's seam texel. Each side's band mean is the mean of the island texels within the band whose nearest seam texel (same island, distance transform) it is; raw values, not a blurred base layer, because the blur spread the big step at the middle of an edit along the seam. Step = partner − own; δ = how far each side's mean moved in the edit. Both are smoothed along the seam (Gaussian over 3D distance between samples, σ 6 px × s). The correction is the part of the step the edit added, per channel: how far the step lies outside the range from 0 to the source's step (both smoothed). So a step the source already had (a painted outline, a texture mismatch) is never leveled, a step the edit shrank (a blemish at the seam cleaned away) stays as the edit left it, and a step it grew or flipped goes back to the source's. It is capped at |δA| + |δB| (smoothed only with σ/3), so the correction stops where the edit stops; it is shared by |δ| (an unmoved side doesn't change, two sides moved alike meet half way) instead of always at the mean. A capped correction taken straight from per-sample movement striped textured skin on the review sheets, hence the light smoothing of the cap.
   - The correction fades into the island with 1 − smoothstep(d / 24 px × s), scaled by the fade's mean over the band so the band mean moves by the full amount; then the gutter round it is re-padded. Everything else is bit-identical.
   - Normals are leveled in slope space; the partner's slopes are carried into this side's tangent frame through 3D with the frame maps (a 2×2 least-squares map, so mirrored UV halves such as the back midline work).
   - Two tiles: the library takes several tiles (an unedited partner tile is read, never changed). The cleanup-fill job edits one tile, so samples whose partner is on another tile are counted (`crossTileSkipped`) and left; the torso|genitals job of 8.4 passes both tiles.

## 6. Tone match (goal 1b)

Inputs: the original character's body diffuse tiles O (torso, limbs, genitals) and the new set's body diffuse tiles N. They must be on the same UV set; otherwise convert the new set first with the legacy converter (section 15; G2F character UV sets are a same-mesh route). Specular, gloss and normal maps come from N unchanged.

**Skin mask for statistics:** island texels minus fingernails, toenails, `areola` and `genital_mucosa`, minus outliers more than 2.5 robust standard deviations from the median in L or chroma (tattoos, makeup, tan-line edges, leftover hair).

### 6.1 Global mode (default)

- Compute robust statistics (5% trimmed mean, MAD-based spread) in Lab over the skin mask of **all three body tiles together**, for O and for N.
- Transform: `x' = μO + (x − μN) · clamp(σO/σN, 0.7, 1.3)` per channel. Option: a joint linear (Monge–Kantorovich) transfer on (a, b) for better hue matching. Since T5-5 the default on (a, b) is the chroma-preserving transfer (as built below); the per-channel form is `abTransfer: separate`.
- **Strength** slider 0–1 (default 1) blends between N and the transformed result.
- The **same transform** applies to every texel of all three tiles. One transform keeps the new set's own torso/limbs/genitals seams matched. Nails are masked out (feathered) and left unchanged. Areolas and mucosa get the transform too; they're only excluded from the statistics.
- As built (T5-1, job `tone-match`):
  - Statistics come from the island texels of each tile, eroded by 2 px × s so texels mixed with the gutter don't count; tiles above 2 million texels are sampled on a regular grid. The spread is 1.4826 × MAD.
  - The joint (a, b) transfer builds each covariance from the robust spreads and the inlier correlation of a and b, and clamps the eigenvalues of the Monge–Kantorovich map to the same 0.7–1.3 range.
  - "Every texel" means every island texel. The gutter isn't edited: the pad (4.2) is rebuilt from the transformed islands, and gutter beyond the pad stays bit-identical. Otherwise the transform's offset turns a black gutter dark blue.
  - The nail feather goes outward from the Fingernails and Toenails surfaces over 4 px × s, so every nail texel stays bit-identical.
  - The genitals tile has no UV data yet (O7). There, a flat background (one colour on at least a quarter of the image border, within 6/255, connected to the border) is left unchanged and kept out of the statistics. `genital_mucosa` is left to the outlier cut.
  - Edited texels get a triangular dither of one quantization step, seeded by the job.
  - The genitals background is kept only when its colour is at least ΔE 10 from the median of the rest of the tile. A gutter filled with one flat skin colour is not a background, so every texel is edited. The notes give the background texel count per tile.
  - The statistics are refused (nothing written) when they can't be one skin: mean L outside 10..97, a robust spread above 20 or an L spread below 0.25, or fewer than 70% of samples kept by the outlier cut. That catches a gutter counted as skin when there is no UV data.
  - Outputs are written only after every tile and the result statistics succeeded.
  - The dither stream comes from the tile name.
  - When the joint transfer falls back to separate scales (a degenerate covariance), the report notes it.
  - The job writes `tone-report.json` with the statistics of O, N and the result, the mean-colour ΔE before and after, and the transform.
  - As built (T5-5, job `tone-match` parameter `abTransfer`, default `chroma`): a chroma-preserving (polar) a/b transfer.
    - Why: with a large tone change (a darker set onto a pale look: L 66 → 81, a 19 → 10, b 27 → 14) the per-channel offsets of `separate` move every texel's a and b by the same amount (about −13 and −17). Parts of the new set that are already less saturated than its mean (backs of the hands, palms, knees) end up near grey or blue-grey. On the first pale/darker sample pair at 2048 the hands kept 83% of the look's own hand chroma, with visible grey patches.
    - How: L as in `separate` (scale and offset). (a, b) in polar form with no offset: every texel's chroma is multiplied by k, and its hue deviation δ from the new set's mean hue hN becomes δ' with `tan(δ'/2) = s_h · tan(δ/2)`, around the original's mean hue hO. That turns the mean hue by Δh = hO − hN and scales small deviations by s_h, compressing large ones smoothly toward ±180°. The map is strictly increasing and keeps ±180° in place, so it is one-to-one on the hue circle and no hue folds past another.
      - k is the ratio of the two sets' trimmed mean of per-texel chroma over the statistics' inliers (not the chroma of the mean a/b).
      - hO and hN are circular mean hues: the mean of the inliers' unit (a, b) directions, leaving out texels with chroma below 0.5.
      - s_h is the ratio of their hue spreads: 1.4826 × MAD of the wrapped deviation from the mean hue, over the inliers with at least half the mean chroma (a near-grey texel's hue is mostly noise).
      - All of them come from the same robust statistics as 6.1 (mask, grid sampling, outlier cut, 5% trim). A grey texel stays grey; a set with no hue at all leaves (a, b) as they are.
    - Clamps: k to 0.25–4 and Δh to ±45°, as sanity bounds. s_h to minScale..maxScale (0.7–1.3), like the per-channel spread ratios. The spread clamp doesn't apply to k: k is a ratio of means like the offsets, not a spread, and it is about 0.5 on the sample pairs. On both sample pairs s_h hits the clamp (raw 2.27 and 1.81, used 1.3).
    - The hue spread is matched because without it the T5-1 two-skin acceptance failed. Scaling chroma by k alone scales the a/b spreads by k too, and the b spread moved away from the target (gap 0.39 → 0.58, allowed +0.15). With s_h, the b gaps are 0.39 and 0.43 in the two directions, inside the allowance.
    - The chroma spread is not matched apart from k. A log-space chroma spread match was tried: it pulled the less saturated parts down again (first pair's hands 98% → 94% of the look's, second pair's 93% → 90%) and changed nothing in the two-skin test.
    - Strength blends per texel, `x + s · (T(x) − x)`, like the other modes; strength 0 is bit-identical. Nails, gutter, padding and dither are unchanged. The seam check's capped fallback caps k and s_h at 1. In the report, `transform.matrix` rows 1 and 2 are the transfer's linear part at the mean, k · R(Δh), for reading only.
    - Spatial mode: `abTransfer` shapes the global transform only, so it applies to the global part of a mix and to the seam check's global fallbacks. The spatial part, `base(O) + detail(N)`, already carries the original's local colour (its hands come from the original's hands), so it is unchanged.
    - Direction face (T9-5): the default stays `separate`, because chroma in that direction has no checked review sheet yet. `abTransfer: chroma` may be asked for; it runs the same fit the other way (k and Δh inverted), moving the face onto the body set's tone. Every combination is supported; nothing is refused.
    - The Texture Studio's Body swap tab writes `abTransfer` into every job with the tone step: `chroma` in the body direction, `separate` in the face direction. A job built now therefore names its transfer, and its hash and output folder keep their meaning if a default changes again.
    - Report: a chroma run's `tone-report` gets `chroma`: `ratio`, `rawRatio`, `hueShift`, `rawHueShift` (degrees), `ratioClamped`, `hueClamped`, `hueSpreadScale`, `rawHueSpreadScale`, `hueSpreadScaleClamped`, and `meanChroma` and `meanHue` of the original, the new set and the result. `transform.rawScales` and `clamped` hold L, k and Δh. A `separate` or `joint` run's report is unchanged.
    - Compatibility: the body default changed from `separate` to `chroma`, so a tone-match or body-swap job.json in the body direction without `abTransfer` (including those the Body swap tab built before T5-5) now writes different bytes. Set `abTransfer: separate` to reproduce a T5-1..T5-4 output. `separate` and `joint` write exactly the earlier bytes, in both directions and through the capped fallback: tests `Separate_and_joint_write_the_previous_bytes`, `Face_direction_with_separate_or_joint_writes_the_previous_bytes` and `The_capped_fallback_with_separate_writes_the_previous_bytes`, with hashes recorded on main before T5-5. The library's `ToneTransformOptions` still defaults to separate. Kept as the body default because the user saw the grey hands in VaM with `separate`.
    - Known trade-offs:
      - Strongly coloured features (nipples and areolas, genital mucosa, lips on a body tile) keep their chroma only in proportion to k. On a pale look they come out lighter and less saturated than the look's own (the user saw this in VaM; T5-6 adds a feature keep for it). The offset of `separate` left more red there; the spatial mode carries the look's own.
      - The knee shadow the darker set has shows as a slightly mauve shadow, where the look has a pink knee blush. Neither global transfer reproduces the blush; the spatial mode does.
    - Measured on two pale/darker sample pairs, separate → chroma.
      - At 2048 over torso and limbs (the genitals tile has no UV data):
        - mean ΔE to the look 0.57 → 0.50 and 0.27 → 0.14;
        - hand chroma as a share of the look's own hand chroma 83% → 98% and 88% → 93%;
        - skin texels below the look's chroma P1 3.5% → 0.04% and 3.0% → 1.6% (the second set has white texels inside its islands, 1.5% of them before any edit).
      - At full size:
        - torso|limbs seam (new set → output) 0.92 → 0.99 with separate and 0.60 with chroma; 0.69 → 0.57 and 0.47;
        - neck seam step after leveling 1.22 → 0.93 and 0.86 → 0.84.
      - The spatial mode with chroma on the second pair: ΔE 0.08, hands 99.7%.
  - As built (T5-6, `ToneFeatureKeep`, job `tone-match` and `body-swap` parameters `featureChroma`, `featureDarkness`, `featureKnee`, `featureSoftness`, `featureSigma`, `saturation`, and `newOnlyTiles`): give features their contrast back after the match.
    - Why: after a big lightening (L scale 0.7, chroma ratio k about 0.5) the areolas and the genital mucosa keep only k of their chroma excess and 0.7 of their dark contrast, so they read too light and grey in VaM (T6-4 check). Leaving them unedited was rejected; the user chose a colour-only approach, no region masks.
    - Selection, from colour statistics only: a texel x of the set the transform is fitted from has a chroma excess, the larger of (a) its chroma above that set's skin chroma at `featureKnee` (percentile of the statistics' inliers, default 95: large saturated areas such as the mucosa) and (b) its chroma more than one robust chroma spread above the *local ordinary skin level* (small features such as the areolas, whose chroma is ordinary for the body as a whole, about its P90, but not for the skin round them). The local level is a masked Gaussian (σ `featureSigma`, default 100 px at 4096, × s) over the tile's ordinary skin only: chroma at most the set's P75 and L at least its P25; none where less than 5% of the kernel is ordinary skin. Both go through a soft knee of width `featureSoftness` spreads (0, then d²/2w, then d − w/2): no hard threshold.
    - `featureChroma` r (0..1): |y.ab| gets `r · (1 − k) · excess` added (hue as the transform made it), k = |y.ab| / |x.ab| per texel; only where the transform lowered the chroma. At r = 1 a feature's excess over its skin is about the new set's again.
    - `featureDarkness` r (0..1): local only. A texel more than an L spread below the local ordinary level gets `r · (1 − sL) · excess` taken from y.L, sL the transform's L scale, only when it is below 1. A global dark knee was tried first: it darkened the broad darker fill round the first pair's genitals graft into a patch on the sheet.
    - Edge fade: on a tile with UV data the keep fades out toward the island edges (smoothstep from 1σ to 0.25σ from the gutter or a nail), so a texel at a UV seam stays as the transform made it. Without it the first pair's neck seam step went 0.872 → 0.996: the darker set has a more saturated band along the torso's neck edge, which both measures picked up. The genitals tile without UV data has no fade.
    - `saturation` s (−0.5..1), the comparison variant: every edited texel's chroma × (1 + s). It moves ordinary skin too (mean ΔE about 2.5 at 0.15) and with it the neck seam (0.872 → 0.906 and 0.815 → 0.834).
    - The seam check's capped fallback keeps `featureChroma` and `featureDarkness` but drops `saturation`: the fallback exists to keep the seams, and a whole-body chroma raise is what its chroma ratio cap of 1 rules out. The local level is computed once per tile and reused across the fallback attempts.
    - A texel below every knee keeps the transform's result exactly; strength scales the saturation and strength 0 stays the identity. The keep shapes the global transform (the global part of a mix, the seam check's fallbacks, direction face). The report gets `features` (the parameters, the knees and spreads used) only when an option is on.
    - Compatibility: all off by default, so a job without them writes the T5-5 bytes (hashes recorded on main before T5-6, `Separate_and_joint_write_the_previous_bytes`). Which variant becomes the Body swap tab's default waits for the user's check in VaM; the tab writes none of them yet.
    - `newOnlyTiles`: tiles of `tiles` the original has no map for (a look without a genitals diffuse). The original's inputs leave them out; the statistics are measured on the tiles both sets have; the new-only tile gets the same transform (global only in the spatial mode). The Body swap tab adds the body set's genitals tile this way when the look has none, instead of skipping it, so it no longer stays at the body set's tone. In the spatial mode a new-only tile can't carry the look's tone map (the look has none), so it gets the global transform only, and its seam to the torso is not checked (torso|genitals isn't measured while the genitals tile has no UV data, 6.3); the tab says so in a note in its sources list rather than refusing the run.
    - Measured at 2048 on the two pale/darker sample pairs, over the test's own masks, contrast as the mean over the features minus the local ordinary skin of the same image (body set → T5-5 → V1 `featureChroma 1` → V2 `+ featureDarkness 1` → V3 `saturation 0.15`):
      - areola chroma excess +6.1 → +3.2 → +5.0 → +5.0 → +3.7 and +7.2 → +3.4 → +5.4 → +5.4 → +3.9; areola ΔL on the first pair −13.3 → −9.3 → −9.3 → −11.2 (the second pair's L scale is 1.19: nothing to give back);
      - genitals tile chroma excess +14.6 → +9.7 → +12.5 → +12.6 → +11.1 and +33.4 → +16.4 → +23.1 → +23.1 → +18.8;
      - skin outside the features, mean ΔE to T5-5: V1 at most 0.10, V2 at most 0.37 (first pair's genitals tile), V3 1.8 to 2.6;
      - neck seam step after leveling 0.872 / 0.871 / 0.871 / 0.906 and 0.815 / 0.815 / 0.815 / 0.834; the torso|limbs seam check passes without a fallback in every run.
      - At full size (the outputs for the VaM check, body-swap with the neck seam): torso|limbs seam (new set → output) 0.92 → 0.60 for T5-5, V1 and V2 alike, 0.66 for V3; 0.69 → 0.47, V3 0.51. Neck step after leveling 0.929 / 0.928 / 0.928 / 0.976 and 0.841 / 0.841 / 0.841 / 0.851.
    - The areolas keep the body set's own hue (brownish pink on both pairs), not the look's pinker one: the keep gives back contrast, it doesn't carry the look's colour.
  - **Measuring the acceptance (T5-1).** The tone match moves one skin onto a *different* skin's tone (user decision), so the acceptance tone-matches one real skin (B) onto another (A). They are different textures, so per-texel ΔE between them measures detail, not tone. Measure on each image's own skin mask (islands minus nails and their surroundings, minus outliers): the ΔE between the mean Lab of the result and of A, against the untouched B as a control, plus the per-channel spreads, percentiles and L/a/b histograms. The test computes these from the written PNGs with its own mask, not from the job's report. Per-texel ΔE is only meaningful for a synthetic tan made from the original itself.

### 6.2 Spatial mode

- `out = base(O) + detail(N)`, with masked frequency separation (5.1) per tile at σ_tone = 60 px × s.
- This carries the original's tone distribution across (blush, tan lines or none) and drops the new set's tan lines. Large blotches in O carry across too, which is why it isn't the default.
- **Mix** slider between global and spatial (default 0 = global only).
- As built (T5-2, job `tone-match`, parameters `mode`, `mix`, `spatialSigma`):
  - `mode: spatial` sets mix 1 by default; `mix` 0..1 blends the global and spatial results in Lab per texel. Mix 0 is the T5-1 path, byte-identical; mix 1 takes the spatial result alone. `mode: global` with a mix above 0, `mode: spatial` with mix 0 and `spatialSigma` in the global mode are refused.
  - The base is a masked low-pass in Lab **per UV island**, not per tile: each island is blurred on its own by normalized convolution, in its bounding box grown by the kernel radius (the same result as a full-tile masked blur with only that island's weight). So neither the gutter nor a neighbouring island bleeds into a texel's base, however strongly coloured. Nail surfaces take no part (their texels stay bit-identical through the keep weight, as in 6.1); the nail feather does. A tile without UV data (genitals, O7, or `withoutUvSet`) is one region minus its flat background.
  - Computed as `N + strength · (base(O) − base(N))`, which is `base(O) + detail(N)` at strength 1. The shift is 0 where O or N has no region.
  - σ_tone is `spatialSigma` (default 60, 4..512) × s.
  - Only island texels are edited, then re-padded, as in 6.1. The dither, the nail keep weight, the plausibility checks and the buffered outputs are those of 6.1.
  - O and N tiles must be the same size in the spatial mode (refused otherwise); resizing one to the other is not built.
  - The report gets `mix` and `spatialSigma`, and `mode` is `global`, `spatial` or `mix`. A global run's report is unchanged.
  - Measured on a synthetic tan with a tan line (a paler band on the torso) of the samples' reference skin at 2048: low-pass ΔE to the original over the skin mask 1.55 global → 0.07 spatial (torso 2.83 → 0.10), high-pass ΔE to the new set 0.44, mean ΔE to the original 1.75 → 0.52.
- As built (T5-4, `ToneSeamStitch`, job `tone-match` parameter `spatialSeams`): the base continues across seams.
  - Why: an island blurred on its own sees only its own side near a seam, so its base there is the mean of a half disc reaching inward. Where base(O) − base(N) changes across the seam, the two sides' half discs disagree by about 1.6 σ × the gradient, a step (T5-3 measured +0.84 to +1.05 at the shoulders).
  - How: each island gets an apron, which is extra texels in its own blur buffer, never in the image. It is laid on the texels outside the island within the kernel radius (3σ) of the island's seam samples. That covers every seam in the seam table between two job tiles with UV data, across tiles (`torso|limbs`) or inside one (fingers, forearms, neck, torso cuts). Each apron texel goes through its nearest seam sample. Its outward distance t and its offset s along the seam become inward ρt and ρs on the other side, where ρ is the local texel-size ratio along the seam, from neighbouring samples. The texel then takes that side's colour, and only if it lies on the sample's island there. So the nails, the gutter and a narrower island never give colour. The far side of the 1:2 fan beyond a seam's end gets no apron. In the normalized convolution the apron texels count like the island's own, so near a seam the disc is whole and both sides' bases average the same stretch of surface. The apron is laid on every stride-th texel (stride ⌊σ/15⌋, at least 1; each texel weighted stride²). At 2048 there are about 0.2 M apron texels on the torso tile and 0.3 M on the limbs tile.
  - O and N get the same apron (one link set from the new set's region maps). The colours are read in a pass before the outputs, one tile at a time. The island's own texels are still the only ones written, so the gutter stays as it was and the pad is rebuilt as before. The apron stops at the tile border. It is deterministic: the order is fixed, and ties go to the lower sample.
  - `spatialSeams`: `stitch` (default) or `island` (T5-2's per-island base). It is refused in the global mode. Without the UV set, or for a tile without UV data (genitals, O7), islands are blurred on their own and the log says so. The spatial report gets `spatialSeams` (as asked) and `spatialSeamsBuilt` (whether the stitch ran: not without a seam table, and not at strength 0, where the log says so); a global run's report is unchanged.
  - Compatibility: the default is `stitch`, so a spatial-mode job.json from T5-2 without `spatialSeams` now writes different bytes (texture rule 5 still holds within one build; across builds a changed default changes the output). Set `spatialSeams: island` to reproduce a T5-2 output. Kept as the default because no generated tone output has shipped yet.
  - Measured on the two-skin pair at 2048 (torso|limbs): the spatial mode passes T5-3 as asked. The mean goes from +0.66 and +0.50 per island to +0.044 and +0.025 stitched, and P90 from +1.41 and +1.42 to +0.21 and +0.22. The shoulder parts go from up to +1.05 to at most +0.11, and the hips are within ±0.03. The seams inside a tile improve too, by mean single-sample ΔE per island → stitched: forearms 3.03 → 0.81, hands 3.25 → 1.86, feet 2.41 → 2.18 and 3.23 → 1.66, neck 1.94 → 0.97. Hips|Hips, a step the new set already has (3.37), moves 3.61 → 3.71. The skin|nail seams get slightly worse: Feet|Toenails 9.36 → 9.68 and 16.45 → 17.58 (the nails are kept as they were, so this step follows the shift on the toe tips, which the stitch changes there); Fingernails|Hands improves (12.18 → 11.68, 13.64 → 12.48). The change from per island is confined to bands along seams. It is largest at fingertips and toe tips, where the base of a thin island is now shared with its other half.

### 6.3 Check

Measure the mean ΔE across the `torso|limbs` and `torso|genitals` seams in N and in the output. The output must not be worse than N by more than ΔE 0.5.

- As built (T5-3, job `tone-match`, `ToneSeamCheck` in `src/VarManager.Textures/Tone/`):
  - The step is measured with the seam table (4.2) and the T6-1 seam check: per seam sample, the mean of 4 × s texels inward on each side's tile (after the first texel, so an unpadded gutter in N doesn't count), in Lab, averaged along the seam over 16 × s samples either way (at least 3), then CIE76 ΔE between the sides. The average along the seam makes it a tone step: per texel, two different textures meet and their detail (raised by a spread scale above 1) would read as a step. Every seam named `torso|limbs` (shoulders, hips, both sides) counts together; the parts are reported too. The output is measured as written (quantized to its bit depth).
  - Skipping the first texel means a line one texel wide right at the seam (in N or the output) is invisible to this check; it measures tone steps, not seam lines.
  - Three gates, so a local step can't hide in the mean over a long seam: the name's mean increase and each part's mean increase (a seam table label, such as `torso|limbs/shoulder/left`) at most ΔE 0.5, and the 90th percentile of the per-sample increase (after − before, both smoothed) at most 0.75. A step of 2 L on the torso side over a quarter of the synthetic seam adds only 0.17 to the mean but 0.96 at P90, and fails. On the real pair below, global P90 is 0.03 to 0.21 and spatial 1.41.
  - When the output fails a gate on either seam, the job falls back (user-visible in the log): a spatial or mixed run to the global mode; then the global mode with the spread scales capped at 1 (an affine Lab map with no scale above 1 can't widen a step). If that fails too, no image or report is written and the job fails with the numbers; the job log is still written. Parameter `seamCheck: warn` writes the output as asked with a warning instead (an explicit opt-out, for review or a seam leveled afterwards).
  - The result is in the job log `tone-log_<hash>.txt` (its first line says what was asked and what was written, for example `asked mode spatial, written mode global`; then one line per seam and part, per attempt) and in the report's `seamCheck` (seams with `addedP90` and `failures`, attempts, `fellBack`, `passed`). The report's `requestedMode` is the mode asked; `mode` is the mode written.
  - `torso|genitals` is not measured while the genitals tile has no UV data (O7): the job's seam table comes from the figure and its UV set only, so it has no such seam, and the log says so. The check measures it when a seam table with the genitalia graft is given (tested on a synthetic graft). A job without a genitals tile (converted skins have none) or without the UV set says that instead.
  - Measured on the two-skin pair of T5-1 at 2048 (torso|limbs, 3489 samples): global B onto A 0.45 → 0.55 (+0.09, P90 +0.21), A onto B 0.68 → 0.56 (−0.12, P90 +0.03). The spatial mode as built in T5-2 adds a step at the shoulders (parts +0.84 to +1.05, whole seam +0.66 and +0.50, P90 +1.41 and +1.42), visible in the seam strips: its per-island base is a one-sided average at the island border, so a gradient in base(O) − base(N) across the seam becomes a step. On the pair, the spatial mode therefore falls back to global. A seam-aware base lets it pass: built in T5-4 (6.2).

## 7. Neck seam (goal 1a)

Runs after tone match. Inputs: the kept face tile maps (from the character) and the new torso tile maps (tone-matched diffuse plus the new set's normal, specular and gloss).

### 7.1 Seam leveling (diffuse, specular, gloss)

1. For each `face|torso` seam sample, average the base layer over a band 6 px × s deep on each side, inward along its own island. That gives `Δ(t) = torso − face` in Lab (or single-channel for specular and gloss), with t = arc length.
2. Smooth Δ(t) along the seam (Gaussian, 20 px × s).
3. Spread the correction into each side with a smooth falloff over distance d from the seam (smoothstep from 1 at the seam to 0 at D = 120 px × s). Face side gets `+α·Δ`, torso side gets `−(1−α)·Δ`. Default face share α = 0.7.
4. Nearest-seam lookup uses a distance transform that stores the nearest seam sample per texel.
5. Upgrade path, only if 3–4 shows artifacts: solve for the correction as a Poisson membrane (T10-3).

As built (T6-1, job `neck-seam`, `src/VarManager.Textures/NeckSeam/`):

- Every `face|torso` sample is leveled (neck, ear and hairline parts), so the whole face border moves together; the check measures the `neck` part.
- **Distances are 3D on the mesh**, not in UV. Band, nearest sample and falloff all use the 3D distance from each texel's surface point to the nearest seam sample (a k-d tree over the samples). UV cuts inside a tile (ears and scalp, scalp and neck) join two points that are the same on the mesh, so both sides of a cut get the same weight and Δ. Measuring in UV added steps of up to 4.7 ΔE on those cuts.
- **Each tile keeps its own scale**: band and D are × s texels of that tile, turned into mm through the tile's own texel size along the seam. The face tile is denser, so the face side reaches 120 × s face texels and the kept face stays as it was beyond that. A cut inside one tile has both sides at that tile's scale, so it stays continuous.
- Base layer: a masked Gaussian (σ = band) over the seam's own islands. A sample's band is the texels of its own island within the band whose nearest sample it is. Samples with an empty band take Δ from the smoothing.
- Smoothing along the seam uses 3D distance between samples, with σ = 20 px × s, so seam parts and branches join without an arc-length order.
- Gutter texels within 64 px × s of an island take the correction of their nearest island texel, faded by 1 − smoothstep(distance / 64 px × s); farther gutter is left alone. Many maps paint skin into the gutter, and a gutter left at the old tone shows at lower mip levels. Then the edit is re-padded, and only gutter texels whose nearest island texel was edited take the padded value. Everything else stays bit-identical.
- Specular and gloss maps given with the diffuse take the same geometry, per channel in their stored values; alpha is never touched.
- **Check** (`SeamCheck`, reusable for any seam, for example T5-3's): per seam sample, the mean of the first few texels inward on each side's tile (bilinear, along the seam's inward direction), in Lab, ΔE76 between the sides, averaged. It reads the texels, not the leveling's own band means. The report gives it at 4 × s texels deep and at 1 texel (the partner texels). It also gives the 1-texel step on every other face/torso seam within the falloff, which must not grow by more than 0.5 on average.

### 7.2 Detail and normal leveling

- **Detail strength:** compare the standard deviation of the detail layer in each band. Scale the face detail with a gain that goes from `(σ_torso/σ_face)^β` at the seam to 1 at D (β default 0.5, meaning meet halfway), and the torso side the opposite way.
- **Normals:** the same gain on the slope-space detail, plus leveling of the base slopes (7.1 applied to p and q). Then renormalize.

As built (T6-2, job `neck-seam`, parameters `detail`, `detailShare`, `detailSigma`, `detailBand`, `maxDetailGain`, `maxDetailBoost`, `normalConvention`; `NeckSeam/SeamDetail.cs`):

- Runs in the `neck-seam` job with 7.1's geometry (3D distances, each tile's own scale, nearest sample), for diffuse, specular, gloss and normal maps given together (texture rule 6). Each map type has its own ratios; the geometry is shared.
- **Order:** detail first, then the tone (7.1), with Δ measured on the detail-leveled maps. Near an island's edge a band isn't zero-mean (a one-sided blur over a tone gradient), so scaling it shifts the edge's tone a little. With Δ taken from the source, that showed as +0.3 ΔE on the neck step of one sample pair, over T6-1's 1.5 bound.
- **Bands, not one detail layer.** Two skins rarely differ by the same factor at every scale: on the samples the finest pores differed most, and one σ 24 split left the fine texture 20–40% off while its own number said 1. The detail is split per island into bands σ = 24 px × s, ÷ 3, ÷ 9 … down to 0.5 texel (normals from σ_shape = 40), each blur applied to the previous one, and each band gets its own ratio and gain.
- **Strength:** per sample and band, the RMS over the texels of its own island within `detailBand` (16 px × s, 3D) whose nearest sample it is. That is deeper than the tone band, because an RMS needs more texels than a mean. Sums of squares and counts are smoothed along the seam (σ 20 px × s, 3D), then r = σ_torso/σ_face, capped to 1/`maxDetailGain` … `maxDetailGain` (16, so with β = 0.5 each side's detail moves at most 4×).
- **Gain:** the face's band takes exp(β·ln r·w), the torso's exp(−(1−β)·ln r·w). w = 1 over the detail band (where the strength was measured), then 1 − smoothstep down to 0 at D, and it tapers to 0 over the last 2 px × s before the island's edge, where a map's own padding and stretched edge texels sit. Island texels only; the edit is re-padded as in 7.1.
- **Boost cap:** no side's detail is raised by more than `maxDetailBoost` (2×); when β would raise one side more, the rest of the ratio attenuates the other side. Raising weak detail also raises whatever else is in it: on one sample pair, a 4× face boost turned faint stretched texels along the face island's edge into a visible streaky band in the relit strip, and the neck ΔE rose over T6-1's bound. Attenuating strong detail has no such risk. With β 0 or 1 one side does all of it and the cap doesn't apply.
- **Fixed-point passes.** Gaussian bands overlap, so raising one band while lowering its neighbours partly cancels when the output is split again: one pass reached only about half the needed gain (in log). After applying, each band's remaining ratio is measured on the detail-leveled output (before the tone step, whose ramp a one-sided blur at the island edge would read as detail). Its log is added to the total ratio, which is split between the sides again (cap and boost cap included) and applied to the source again: 2 extra passes (`NeckSeamLeveler.DetailRefinements`).
- **Normals in 3D.** The face and torso tiles' UV frames differ at the seam, so slopes can't be leveled as (p, q). Each texel's slopes become a 3D tilt g = p·U + q·V (U, V: the unit 3D directions of +u and +v on its triangle, `UvTileMaps.FrameU/V`). The 7.1 leveling (band means, smoothing, α share, falloff) runs on g. A texel's correction goes back into its own frame by least squares and is encoded as a unit normal; gutter texels use their nearest island texel's frame. Detail bands of normals are split in (p, q), because strength doesn't depend on the frame. Decode and encode use the job's convention (default directx, VaM).
- **Report:** for normal maps the step is the angle between the two sides' mean normals (3D, each through its own frame), smoothed along the seam over 8 samples so pore-level slope noise doesn't read as a step. Every map also gets the face/torso detail ratio before and after, from the leveler's own bands.
- **Checks, independent of the leveler** (`NeckSeamMeasures`, tests):
  - *Detail ratio:* on the written 8-bit PNGs, using the test's own nearest-texel walk inward from each neck sample, rows 1–6 × s, each texel once. High-pass = value − mean of the same island's texels in a 7 × 7 box. Values: L*, the mean of the channels, or (p, q) decoded in the test. Face RMS / torso RMS must be within 15%.
  - *Relit line:* each normal texel next to the seam is lit in 3D through its own triangle's frame, with one surface normal per sample shared by both sides and four lights 35° up. The L* step between the first 6 rows on each side is smoothed along the seam (σ 16 samples). The mean |step| of the worst light must be under 1 L*. The baseline is the same measure between two bands inside the face.
  - Each check has controls that fail it: the unleveled input, detail leveling off, and normals decoded with the wrong convention on a fixture whose face island is turned 90° in UV.
- The samples hold no normal, specular or gloss maps for these sets, so the real-file run uses pseudo maps made from each pair's diffuse: darkness as height for normals (twice as strong on the torso, plus a 3D base tilt of about 3°), and fine luminance for gloss (twice as strong on the torso). Not yet checked on real normal maps; recheck at T6-4 (user gate).

### 7.3 Material equalization

When writing the preset (section 10), the face and torso skin material settings are handled per group:

- **Color and tint:** from the character (default).
- **Specular, gloss and bump strength:** from the character or from the new set, chosen per set; the choice is remembered per favorite set.
- **Face vs torso:** option to copy the torso's values onto the face so both zones render the same, on by default.

The VaM storable IDs and parameter names for skin materials are found in T0-2 from real presets and listed in section 12.

As built (T6-3, job `look`, `LookMaterial` in `src/VarManager.Textures/Looks/`):

- **One skin material.** VaM 1.x keeps one set of skin material values for every zone, in the `skin` storable (12.1); no file has face or torso values of its own. Face and torso therefore always render with the same values, and the "copy the torso's values onto the face" option has nothing to act on, so there is no switch for it. If a face-only material shows up in a real preset, this is where it would go.
- **Groups.** *Color and tint*: `Skin Color`, `Specular Color`, `Subsurface Color`, `Diffuse Texture Offset`, always the character's. *Surface*: `Specular Intensity`, `Gloss`, `Specular Fresnel`, `Diffuse Bumpiness`, `Specular Bumpiness`, `Specular Texture Offset`, `Gloss Texture Offset`, the character's (default) or the body set's. Every other parameter, and every other storable (eyes, hair and clothing materials, morphs, physics), is the character's, untouched.
- **Job.** Parameter `material`: `character` (default; the preset's `skin` is left exactly as it was) or `set`, which takes the surface values from `setMaterial`, an object of the body set's values as VaM writes them (`{"Gloss": "6.689"}`; keys outside the surface group are refused). The values are in the job, so the kept job reruns byte for byte without the body set's file. An existing parameter keeps its place in `skin`; a new one goes last; a preset without `skin` gets one with the set's values only.
- **A value the set leaves at VaM's default.** VaM writes only values that differ from the default, so a surface parameter missing from the set's `skin` is the default, whose number isn't known here. When the preset has `setUnlistedParamsToDefault: "true"` (VaM's appearance presets, and Phase 1's extracted ones) the parameter is removed, so VaM loads its default; otherwise the character's value is kept. Either way the run writes a note in `look-log_<hash>.txt` at the top of the output folder (never staged). A set whose file has no `skin` storable (a folder set, or a partial preset) says nothing about the material: `ReadSetMaterial` gives nothing for it and the look keeps its own values, and the tab says so for a folder set.
- **Remembered per set.** user.json `textureSetMaterials`, by texture set key (`TextureSetKey`, version-independent like favorites): only `"set"` is stored, so a set not listed, and every set in an older user.json, keeps the look's values. It is kept for any body set, favorite or not, so the choice doesn't vanish when a set is unstarred.
- **Screen.** Body swap has a **Skin material** switch (Look's specular and gloss / Body set's specular and gloss), loaded and saved for the picked body set; `ReadSetMaterial` reads the set's values from its preset or scene for the look job. No tab builds a look yet (section 10), so the switch takes effect when one does; `vmtex look` takes the parameters in a job file.

### 7.4 Check: seam strip

The seam strip sheet (`SeamStrip`; the `neck-seam` job writes it with `strip: true`) straightens the neck seam. For each seam sample t, it draws the band from the face tile above and the band from the torso tile below, next to each other. Any color or detail mismatch shows as a horizontal line. Before and after are shown stacked, with a ΔE plot along t.

## 8. Cleanup: diffuse and normal (goals 2, 3a, 3b)

### 8.1 Masks

Sources, all merged into one edit mask per tile:

- auto-detected candidates (8.2–8.4), each one a toggle
- user-supplied mask PNGs (CLI) or the brush (UI, T9), optionally mirrored to the other side (4.3)

### 8.2 Blemishes in the diffuse map

- Difference-of-Gaussians on L and a* at scales 2–12 px × s.
- Candidates: a blob darker than its surroundings by more than ΔL 4, **or** redder by more than Δa* 4; area between 4 and 1500 px² × s²; roughly round (circularity > 0.4).
- Excluded: `face_features`, `areola`, nails, `pubic_search` (handled by 8.4).
- Output: candidate list (id, tile, bounding box, score, source = `diffuse`).

As built (T7-1, job `blemish-detect`, library `Cleanup/BlemishDetector`; every value below is a job parameter):

- **Inputs:** the figure .dsf, the UV set .dsf and one diffuse tile; parameter `tile` (face, torso or limbs). Exclusions are region masks (`exclude`, default per tile: face `face_features`; torso `areola`, `pubic_search`; limbs `fingernails`, `toenails`). Excluded and gutter texels get weight 0 in every blur (masked Gaussian), so a feature never darkens or reddens the surround of the skin next to it. The genitals tile waits for O7.
- **Scales:** inner σ from 2 to 12 px × s in √2 steps (2, 2.83, 4, 5.66, 8, 11.3), each against the next (ratio √2); the blurs are built incrementally. The DoG is divided by (k − 1)/(k + 1), the peak a matched Gaussian blob gives, so it estimates contrast at any size.
- **Blobs:** regions where the response reaches 0.75 × the threshold (`seedFactor`), strongest first. Each is segmented at half its own contrast (flood fill from its extreme, relative to the skin in an annulus at 2σ to 3σ) and measured against the ring just outside the footprint: ΔL = ring median − footprint mean, Δa likewise. Kept when ΔL > 4 or Δa > 4, area 4 to 1500 px² × s², circularity 4πA/P² > 0.4 (P from boundary edges × π/4).
- **Deviations, seen on the samples** (candidates over the five sample skins and three tiles): (1) a footprint that runs on past 4σ is rejected (`open`): cut off by the flood limit, a crease or streak looked round. (2) Texture gate: the contrast must also exceed 3 × the ring's robust spread (1.4826 × MAD, `minRingContrast`); pores and redness in a red cheek vary by as much as the threshold. (3) Isolation: at most 15% of the ring may itself be half as dark or red as the blob (`maxRingShare`); fragments of lid creases and wrinkles. (4) Crowding: a candidate with 4 or more others within 64 px × s (`crowdRadiusPx`, `crowdCount`) is dropped unless its score is 1.5 × their median (`crowdRatio`); freckle fields and follicles on legs are texture, a mole among them still stands out. Without the gates 5,740 candidates, 125 on features; with them 1,704, 32 on features. The defaults are starting points for T7-4/T7-5: the user decides in VaM whether freckles count.
- **Outputs:** `<tile>_blemish_candidates.json` (per candidate: id `<tile>-dNNNN`, tile, source `diffuse`, channel `L`, `a` or `both`, score = the larger of ΔL/4 and Δa/4 over the passing channels, centroid, box, area, radius, circularity, ΔL, Δa, ring spreads, scale, 3D position in cm; plus the parameters and rejection counts by reason), `<tile>_blemish_mask` (footprints) and `<tile>_blemish_overlay` (yellow darker, cyan redder, magenta both; exclusions blue).
- **Memory:** detection holds about 25 float planes of the tile at its peak (Lab, weights, the incremental blurs, responses, outputs): about 1.7 GB at 4096 and four times that per doubling. The job refuses tiles over 8192 px (about 7 GB) with a message to scale down.
- **Checks:** false positives on features counted against feature regions built apart from the exclusion masks (material groups with their own margins by vertex distance, the eyeball for eyes and lids, the navel landmark, the brows found by T4-1, ears); blemishes painted into the real skins at known places for recall. Review sheets in `out/review/T7-1/`.

As built T7-7 (sensitivity, `Cleanup/SpotStrength`, a `clean` job parameter; the user's 0.9.11 run found 460 spots on a torso and the user kept one):

- **Strength** per spot: contrast (the score: the larger of ΔL/4 and Δa/4 for the diffuse, the relief score for the normal map) × √(distinctness / 3), distinctness = contrast against the ring's robust spread; × a size factor (area / 16 px² × s², at most 1: pores); × a crowding factor 1/√(1 + n/4), n the other spots within 128 px × s (freckle fields and follicles share the weight). A spot found on both maps gets × 1.25.
- **Cut:** kept when strength ≥ 4^(1 − sensitivity): 0.3 (default in the tab) → 2.64, 0.6 → 1.74, 1 → every spot. Below 1 a spot centred on the feature folds (the normal map's exclusions that the diffuse doesn't have: navel, lid, ear and nail folds) is left out too.
- **Additive:** without `sensitivity` the job finds, lists and cleans exactly as before (no strength, no new fields). With it, the candidate list has a `sensitivity` block (value, cutoff, found, kept, left out as faint, left out on features) and a `strength` per candidate; ids are the detection's own, so a list at one sensitivity refuses `disable` ids only another found.
- **Measured** (found → at 0.6 → at 0.3): the user's torso 460 → 27 → 8 (416 faint, 36 on the navel and ears); G2F reference face 225 → 27 → 7, torso 246 → 49 → 26, limbs 367 → 36 → 13; converted G3 torso 85 → 42 → 23, limbs 38 → 13 → 5; converted V4 torso 204 → 54 → 19, limbs 302 → 61 → 16; pale, G8 and G9 skins 0 to 3 per tile. On the sheets the default keeps clear moles and dark marks; what 0.6 adds is fainter marks, grain only past about rank 25. Remaining false positives at the default on the reference torso: a spot in the crotch crease, a stubble hair, one at an island edge.

### 8.3 Blemishes in the normal map

- Blob detection on curvature κ (5.2) at the same scales. A raised mole is a strong negative-curvature blob (positive for a pit; both count).
- Threshold: more than 4 robust standard deviations above the tile's curvature noise.
- **Cross-reference** with 8.2 within a 4 px × s radius. Each candidate is tagged `diffuse`, `normal` or `both`.
- Fill policy for normal-map moles: `replace` on the base layer as well (a mole is a local bump, not shape).

As built (T7-2, an optional fourth input to `blemish-detect`, library `Cleanup/NormalBlemishDetector` and `Cleanup/BlemishCrossReference`; every value below is a job parameter, prefixed `normal`):

- **Input:** the tile's normal map after the diffuse (`normalConvention`, default `directx`, VaM's). It is decoded to slopes and brought to the diffuse's size in slope space: box average for a whole-factor larger map, bilinear otherwise (recorded as `resampled`). Maps up to 8192 px (the tile limit); a larger one is refused with a message to scale it down. Without it the job writes exactly what T7-1 wrote, plus `sources` and `counts`. The `normal…` values and `normalConvention` are checked even when no normal map is given.
- **Curvature:** for each σ of 8.2 the slopes are masked-blurred (incrementally) and κ taken by central differences; texels whose stencil touches gutter or an exclusion get none. Response = κ / max(tile noise, local noise): tile noise is 1.4826 × MAD of κ over a fixed sample of up to 2²⁰ valid texels, floored at `normalMinNoise` / σ² (a flat map finds nothing); local noise is 1.2533 × the masked mean |κ| in a Gaussian window of max(32 px × s, 4σ) (`normalLocalNoiseSigmaPx`, 0 for the tile noise only), with |κ| capped at 4 tile-noise units first so a blob doesn't raise its own noise. Per texel the scale with the largest |response| is kept, signed.
- **Blobs:** raised and pits are labelled apart, strongest first. Core = flood fill at half the peak (same sign; past 4σ + 4 px it is a fold, `open`); area 4 to 1500 px² × s² and circularity > 0.4 on the core; texture gate and isolation on the ring as in 8.2 (the ring's opposite-sign values count as 0: a dome's foot is its own). A weaker opposite-sign blob peaking within radius + 3σ of a candidate is its rim (`lobe`). Crowding as in 8.2. The **footprint** is the core grown by its radius, at least min(2σ, 2 px) (no further than the ring, so a small bump found at a coarse scale is not over-covered): a dome's curvature halves at half its radius, so the core alone would leave the mole's rim for the fill.
- **Deviations, seen on the samples** (two sets of real VaM normal maps, face, torso and limbs, one at 8192 and one at 2048): (1) **threshold 8, not 4** (`normalThreshold`): on a 16 M-texel tile the 4 sd tail of pore texture alone gives 750 to 1,000 candidates per tile, nearly all at scale 2 and response 4 to 5.5; at 8 it gives 7 to 69. (2) **Local noise**: pore fields (cheeks, nose, knees) are many times busier than the rest of a tile; against the tile's noise every strong pore there was a blob. (3) **More exclusions**: the normal pass excludes the diffuse exclusions plus the region mask `normal_features` (`normalExclude`): lid folds past the eye margin, nose wings and alar crease, the philtrum and lip line, ears, the navel and the nail folds, all curvature on a normal map. Without it, 18 of 160 (set 1, 11%) and 16 of 102 (set 2, 16%) candidates fall inside the mask (ears and nails mostly); with it none fall inside by construction, so the census also checks the band 48 to 128 px past the mask's edge against the rest of the tile. Per set the band holds 0.3× (set 1) and 2.2× (set 2) the density elsewhere; the worst tiles are set 1 face (2 candidates, 4×: two small isolated raised dots on the cheek) and set 2 limbs (6 of 18, 9.8×: toe joint creases where the toes meet the foot and UV island edges near the toes, 51 to 109 px from the nail folds, so widening the nail margin would not reach them and no mask condition targets toes). The census test fails if a set's band density passes 3×.
- **Cross-reference:** a diffuse and a normal candidate match when their centres are within 4 px × s (`crossRadiusPx`) **or** their footprints share a texel (a large mole's two centroids can be further apart than 4 px). Each diffuse candidate keeps its id `<tile>-dNNNN` and gets `source` `both` (with the matching normal candidates under `normal`: id, relief, score, response, box, area, scale) or `diffuse`; each unmatched normal candidate is added after them with id `<tile>-nNNNN` (numbered by the normal detection's score order), `source` and `channel` `normal`, `relief` (`raised` or `pit`), `response` (sd), `coreAreaPx`, `ringSpread`, plus the common fields (score, centre, box, area, radius, circularity, scale, position). Top level: `sources`, `counts` (diffuse, normal, both), and a `normal` block (convention, resampling, exclusions, parameters, scales, noise per scale, rejections). All additive: a reader of the T7-1 format still finds every field it knew.
- **Outputs:** the mask holds every footprint (diffuse and normal); the overlay draws normal-only candidates in orange and gives `both` candidates a second, orange ring; `<tile>_blemish_normal_overlay` draws the same over the normal map relit from the top left.
- **Checks:** bumps and pits painted into the real normal maps (face and torso of both sets; radius 3 to 18 px, steepest slope 0.15 to 0.5) on clean skin with the diffuse untouched: found and tagged `normal` 109 of 112 from radius 4 px up (97%), 126 of 144 in all (the radius-3 ones are pore-sized; 17 of 32), relief right on all found, position error median 0.16 px; the unpainted run is the control (no candidate within 100 px of a place, none gained or lost elsewhere). Painted with a matching diffuse spot: every one found on the normal map was tagged `both`. Unpainted, the maps give 7 to 69 normal-only candidates per tile (set 1: 142, set 2: 75 across face, torso and limbs), small isolated bumps on smooth skin with nothing in the diffuse. Memory: about 1.9 GB peak at 4096 with both passes (the normal pass runs after the diffuse one and holds about 12 planes). Review sheets in `out/review/T7-2/`.

### 8.4 Pubic hair

- Within `pubic_search` on the torso and genitals tiles.
- Diffuse features: darkness relative to the masked local base (σ 24 px × s), high-frequency energy, and orientation coherence from the structure tensor. Hair is dark, busy and oriented; pores aren't oriented.
- Normal features: high-frequency energy of the slope detail and its coherence.
- Combine into a score, threshold it (slider), close and dilate (3 px × s), and keep the connected regions.
- Fill policy: diffuse, specular and gloss `replace`; normal `keep` (the mons stays). Donors: lower abdomen and inner thigh by default.
- This region crosses the `torso|genitals` seam, so both tiles are edited in one job and the seam fix-up (5.3 step 7) runs.

As built (T7-3, job `pubic-detect`, library `Cleanup/PubicHairDetector`; every value below is a job parameter, lengths px × s):

- **Tiles:** the torso only for now. The genitals tile has no UV data or region masks until open check O7, so the job refuses it with that reason and `pubic_search` uses its torso part. The detector already takes several tiles plus seam links, so the genitals tile joins without a design change.
- **Inputs:** the figure and UV set `.dsf` (for the search mask, the island mask and the seam table), the diffuse of each tile, then optionally the normal map of each tile (`normalConvention`). Exclusions (`exclude`, region masks) are optional.
- **Darkness:** the base is the masked coarse-grid skin base of 9.1 (`baseSigmaPx` 24), iterated `baseIterations` 3 times, each time leaving out texels darker than the base by more than `baseKeep` × `deltaLRef` (0.15 × 12 L*), so dense hair doesn't pull its own base down. Darkness = (base − L*) / 12 clamped, blurred in a window (`windowSigmaPx` 10, smaller than the 24 px base so a trimmed strip stays sharp), ramped by `darkRef` 0.25.
- **Energy:** detail = blur(L*, `detailSigmaPx` 3) − L*, dark side only, minus a noise floor of `noiseFactor` 4 × the tile's robust detail spread (1.4826 × MAD over skin outside the search). Energy = window RMS of what is left / `energyRef` 1.5. **Deviation:** energy over the raw detail found belly skin lines and pore fields; only dark detail beyond the noise floor counts.
- **Coherence:** structure-tensor coherence of the strand detail (not of L*), weighted by strand energy in the window, ramped between `coherenceLow` 0.2 and `coherenceHigh` 0.6. **Deviation:** coherence of L* was high on smooth gradients and skin creases; on the strand detail it measures line-ness of the strands themselves.
- **Score:** weighted geometric mean of darkness, energy and coherence (`darkWeight` 1, `energyWeight` 2, `coherenceWeight` 0.5), times a **strand share gate** (added): the share of the window's darkness that is fine detail, ramped between `strandShareLow` 0.15 and `strandShareHigh` 0.35 (both 0 turns it off). It keeps out smooth dark areas: painted genitals, shadows, a darker crotch.
- **Normal map:** slope detail energy (relative to the tile's median) and its two-channel coherence give a normal score; the final score is max(score, (1 − `normalWeight`) × score + `normalWeight` × √(normal score × darkness)). The normal map raises faint hair that has relief, never lowers a score, and adds nothing where the diffuse isn't dark.
- **Threshold** (`threshold` 0.4, the slider), then close (`closeRadiusPx` 3), dilate (`dilateRadiusPx` 3), fill holes and clip to the search area. Connected regions under `minAreaPx` 2000 px² × s² are dropped (raised from a few hundred: on the samples the small leftovers were skin texture).
- **Seams:** the UV set's seam table gives texel links (`seams`, default on); every link whose two ends are on searched tiles is used, seams inside one tile too (the torso's own hip seam under the crotch). Hysteresis across links: where one end has hair within reach of the link and the other end scores at least `seamFactor` 0.5 × threshold, the weak texels connected to it on the other side join the mask. Regions are joined across links before the area cut, so two small parts of one patch on either side of a seam are kept together. Each region records its tiles, boxes, link count and `crossesSeam`.
- **Outputs:** per tile `<tile>_pubic_mask` (8-bit), `<tile>_pubic_score` (16-bit), `<tile>_pubic_overlay` (search outline, mask tint and edge) and, with a normal map, `<tile>_pubic_normal_overlay`; `pubic_hair.json` (parameters, seams, per-tile counts and area in cm², regions largest first, dropped regions, notes).
- **Findings on the samples** (five torso skins: the reference VaM skin and four converted skins; none has full pubic hair): at 0.4 the reference skin's stubble is partly covered (6.5% of the search; at 0.25 most of it, plus one false patch on the upper belly) and a converted skin's faint fine hair along the labia crease is found (3.8%); the other three are empty. A false positive stays at the crotch notch of the reference skin, where its painted vulva slit is dark, busy and oriented; it lies where the genital graft covers the torso in VaM. Painted strands (dense, sparse, faint, trimmed) are covered on every skin. **Limitation:** blonde hair on tanned skin isn't darker than the skin and is not found (0 and 7% on the two tan skins, 86 to 97% on the pale ones); a darkness-based detector can't see it, so the user's mask is the way for it.
- **Seam crossing on real data:** with strong hair on one side of the hip seam and faint hair on the other, the faint side is masked only with seam links (2,264 to 2,657 texels at 4096, none without) and the region is one, crossing the seam. Review sheets in `out/review/T7-3/`.

### 8.5 Scars

Brush only (UI) or a user mask PNG (CLI). Fill policy as for blemishes. Raised or sunken scars also show on the normal map, so the normal map is always included in the fill when present.

### 8.6 Clean command

As built (T7-4, job `clean`, `vmtex clean`, `Cleanup/CleanJob`; every value is a job parameter):

- **Inputs:** the figure and UV set .dsf, then the tile's images in the order `roles` names them: `diffuse`, `normal`, `specular`, `gloss` (at most one each, all the same size), `fix` (a user mask cleaned as a blemish or scar, 8.5), `hair` (a user mask cleaned as hair), `protect`, `exclude` (never donates), any number of each, and `region` (donor region). `tile` is face, torso or limbs (the genitals tile waits for O7). `fixRegions`, `hairRegions` and `protectRegions` add region masks to the three.
- **Detection:** `detect` (`blemish`, plus `pubic` on the torso, by default) runs the T7-1/T7-2 blemish detection (on the normal map too when one is given) and the T7-3 pubic hair detection, with the parameters of those jobs in nested objects `blemish` and `pubic` (`vmtex clean --param blemish.deltaL=5`). Candidates keep the detection jobs' ids: `<tile>-dNNNN` (diffuse or both; a matched normal candidate's id `<tile>-nNNNN` is an alias), `<tile>-nNNNN` (normal only), and `<tile>-pNNNN` for a hair region (`PubicHairTileResult.RegionIds`, added for this).
- **Detection is a suggestion** (user decision 2026-12-09): `disable` switches candidates off by id; an id the run didn't find is refused, so a list from a run with other parameters can't clean the wrong spot. A switched-off candidate's footprint is protected, except where the user's own fix or hair masks cover it. `detectOnly: true` writes the candidate list (`<tile>_clean_candidates.json`: id, task, source, channel or relief, enabled, score, centre, box, area, protected texels) and the overlay (`<tile>_clean_overlay`, and `_normal_overlay` over the relit normal map: blemishes in the T7-1/T7-2 colours, hair regions magenta, switched-off candidates grey, fix masks outlined white, protect green) and no maps.
- **Fill, per task:** detected blemishes (grown by `blemishGrowPx`, 2 px × s) and `fix` masks are the blemish task, every map `replace` (a mole is a bump, 8.3); detected hair and `hair` masks are the hair task, normal `keep`, the rest `replace` (8.4). `blemishPolicies` / `hairPolicies` (`normal=keep,…`) override. Hair is filled first, then blemishes over the result, each with `MultiMapFill` (one correspondence for every map, texture rule 6); while one task fills, the other task's texels and protected and excluded texels never donate. The fill's own checks (base converged, no donor-rule violation, no donor inside a blocked mask, frame angle) are made per pass, as in `cleanup-fill`. Those blocked texels also never set the `replace` base (`MultiMapFillOptions.BaseExclusion`, added for this, default off so `cleanup-fill` and `brow-remove` are unchanged): on the first review sheets a protected disc of hair inside the hair region tinted the whole membrane brown around it. The membrane also solves over the blocked texels joined to the edit (only targets are written): the masked blur gives a blocked texel the known mean only within the Gaussian's reach, so deeper inside a wide blocked area it kept its own value and, as the membrane's boundary, still pulled the fill towards it (up to 19 levels next to the protected hair on the review torso).
- **Seams and protect:** every texel under the protect mask (protect inputs, `protectRegions`, switched-off candidates not under a `fix` or `hair` mask) is copied back from the source on every map before the seam fix-up, so a filled value in a protected texel never reaches the seam's band means or crosses the seam, and again after it, so it is bit-identical whatever the fills, the seam fix-up or the gutter re-pad did (`protectRestoredValues` in the report counts what was put back). Gutter texels within the padding width of a restored texel that changed are then padded again from the islands as written (texture rule 4; `protectRepaddedTexels`). The seam fix-up (5.3 step 7) runs once, against the untouched source. Protected texels are also taken out of the edit masks before the fill, so the fill doesn't aim at them.
- **Outputs:** `<map>_clean` per map at its bit depth, `<tile>_clean_edit` (every texel that changed on any map), `<tile>_clean-report.json` (per pass: policies, targets, filled, checks; seam fix-up; protect counts), the candidate list and overlays, and with `review` (default on) `<tile>_clean_review` (before/after with ΔE and angle heatmaps over up to 40 edits) and `<tile>_clean_relit` (the six largest edits relit from four sides, before and after). Progress steps and cancel checkpoints per stage through `JobContext.Report`, plus the fill engine's own. Memory: the job drops the detection results, region masks and each pass's fill result once used. Its live peak at 2048 with four maps is about 2.5 to 3 GB (it runs under a 3 GB GC heap limit, not under 2 GB), reached in the fill's PatchMatch; without a heap limit the working set reaches 4 to 5.5 GB, mostly garbage not yet collected. The review harness peaks at about 4.1 GB, 3.9 GB under a 3.5 GB heap limit, and about 12 GB at 4096.
- **Review** (`out/review/T7-4/`, the reference diffuse with a real normal map set, 2048): torso with painted pubic hair (detected inside `pubic_search`, the rest by a user hair mask) and a protect disc over the strongest blemish and part of the hair; face blemishes with a protect disc. Moles and red spots go from the diffuse and the normal map together with no visible fill edge; the hair's relief goes with its colour; protected texels unchanged.

As built T7-6 (bug fix, the user's 0.9.11 run: the whole `pubic_search` region patch-filled, labia included):

- **Strands, not regions** (`Cleanup/PubicHairStrands`, `hairFill`: `strands` default, `region` for the T7-4 behaviour): inside the switched-on hair regions and the `hairArea` masks, a strand texel is darker than the masked local skin base (σ 24 px × s, 3 passes leaving out texels more than 2 L* darker) by `strandDeltaL` 8 L* (at least `strandNoiseFactor` 3 × the skin's darkness spread round the area); texels darker by `strandLowDeltaL` 4 that touch a strand join it; groups under `strandMinAreaPx` 4 px² × s² are pores and are dropped; the rest is grown `strandGrowPx` 1 px × s. Only those texels are the hair task's fill mask (the fill adds its own dilate and feather). The skin between strands is never a target, so it stays and is the membrane's boundary: the skin tone continues and patches are small.
- **Kept regions** (`hairKeep`, default `vulva` on the torso when the rules have it): region masks left out of pubic detection and kept bit-identical **by the hair task only**: they are blocked while hair is filled and copied back after the hair pass, unless the user's own `fix` or `hair` mask covers them. They aren't added to the protect mask, and they're built only when hair is filled (pubic detection on, a `hairArea`, or hair regions), so blemish-only and fix-only jobs give the same output as before T7-6, and a torso job without hair doesn't need the vulva landmarks. The `vulva` rule: 21 to 25 cm below the navel, 2.4 cm either side of the midline, from 10 cm behind to 10 cm in front of the navel, feather 0.3 cm, in the Hips and Torso groups; minus the inner surfaces under the crotch deeper than 22.6 cm below the navel and more than 1.2 cm from the midline, which the torso UV puts at the tile's left and right edges (the back midline). Its top edge is at the top of the cleft on the review skin, so the hair above stays fillable. Where those inner walls meet the outer lips, their 3D positions overlap, so a box can't fully separate them: a cut at 22.2 cm left no texel at the tile edges but let strands be found and patch-filled on the outer sides of the lower lips; at 22.6 cm the lips are kept and a stub of 763 texels (2% of the zone) stays at the tile edges, next to the back opening, where keeping skin out of the hair fill is harmless.
- **Mucosa:** a* at least `mucosaDeltaA` 5 above the skin's a* (σ 48 px × s, from the texels the base kept), not strand-dark, in groups of at least 300 px² × s² (groups cut by the edge of the area are kept whatever their size), grown `mucosaGrowPx` 3 px × s, near the hair area: never a strand, kept by the hair task like the vulva zone. The strands' 1 px rim may pass the hair area but never onto a kept texel or mucosa. (24 px² let reddish knots of hair through as "mucosa", which stayed as dots after the clean.)
- **Roles:** `hairArea` (new): where strands are found; `hair`: filled as given (user intent), as before, so an old job that passes a region as `hair` still fills it whole. The Cleanup tab no longer does that: a hair layer over a generated region sends the region (with the painting applied by the op) as `hairArea`, and with op add the painting itself as `hair`; replace sends the painting as `hair`. A switched-off hair candidate isn't protected where a `hairArea` covers it.
- **Outputs (additive):** `<tile>_clean_hair_mask` (the strands, also on a detect-only run), a `hair` block in the candidate list and the report (fill, keep, kept texels, strand and mucosa counts, levels), the overlay tints the strands rather than the region.
- **Review** (`out/review/T7-6/`, the user's 4096 torso with hair and labia on the tile): with the hair layer as `hairArea`, 32,584 texels change (0.9.11: 293,363), all within the strands' reach (22,584 strand texels); the vulva zone (34,010 texels) bit-identical; no blocks at 1:1 or 4×. With pubic detection only, 30,367 change. Two strand fragments of a few dozen texels below the lower lips, just outside the zone, are filled without visible change. A faint 18 × 20 texel step remains at the top of the cleft where the filled skin meets the darker skin just above the kept zone.

As built T7-7 (the Cleanup tab):

- **Sensitivity** slider (0 to 1 in steps of 0.1, default 0.3) written into every detect and clean job; kept per look and tile in `cleanupchoices.json` (additive `sensitivity`, absent at the default). The list folder follows the job's hash, so another value means Find spots again; a value already found reuses its list.
- **Details pane** ("Changes on this tile"): groups by kind with counts (the spots switched on, the masks with paint or a region), each entry with show or hide on the tile (hidden entries still go into the clean), on or off, remove (a spot: switched off and out of the list until ticked again in the tab, stored as removed in `cleanupchoices.json`, additive `removed` on the spot, so it stays out after a restart; a mask: the painting rubbed out, undoable, and its region dropped) and a click that centres the tile on it. A mask switched off is kept but not sent to the clean (`cleanupchoices.json`, additive `off` on the mask).
- **Reset** (with a confirmation): drops the spots found, the spots switched off, the painted masks and their regions for the look and tile; mask files stay (named by content, never deleted). Reset before the first refresh has read the stored paintings empties the stored list too, and Undo reset stores it again and reads it back. Undo reset restores it all until the next run; the snapshot is kept in memory only.

## 9. Eyebrows on the normal map (goal 3c)

### 9.1 Brow detection

- In `brow_search_L/R` on the face diffuse: darkness relative to the local skin base, `D = clamp((L_base − L)/ΔL_ref, 0, 1)` with ΔL_ref = 25, smoothed by 2 px × s.
- Brow mask: D > 0.15, closed, holes filled, largest component per side.
- **Spine:** a smooth curve through the D-weighted centroid of slices along the mask's main axis (cubic spline, 8 control points), parametrized t = 0 at the medial end (head, near the nose) to 1 at the lateral end (tail). The medial end is the one nearer the face tile's midline, worked out in 3D through the frame map, so mirrored UV layouts work.

As built (T4-1, job `brow-detect`; every value below is a job parameter):

- **Skin base:** L is CIELAB L*. `L_base` is a masked Gaussian (island texels only) with σ = 6 mm on the mesh (`baseSigmaMm`, converted with the median texel size of the search area, so it means the same on every UV set), in 3 passes (`baseIterations`): each pass after the first leaves out the texels the previous one found dark (D > 0.15), so the brow doesn't darken its own base. The wide blur runs on a grid coarsened by a whole factor and is interpolated back.
- **Eye margin:** texels within 0.6 cm of an eye opening on the mesh (`eyeMarginCm`, the `eye` landmark of 4.3) are never brow: the search area's lower edge reaches the upper lid.
- **Largest component → uppermost region (deviation, seen on the samples):** on the G2F reference face, lid make-up and socket shading below the brow are about as dark as the brow and touch it after closing, so the largest component was the brow plus the make-up, much larger than the brow alone. So after closing (6 px × s), the dark area is split along the valleys of D: a seeded watershed from cores with D > 0.4 (`seedThreshold`; a side whose darkest D stays below that, a soft brow, seeds halfway between the threshold and its darkest D) that always grows into the darkest unclaimed texel. Touching regions are joined again when their valley holds D ≥ 0.7 × the lower peak (`mergeRatio`: a sparse brow head next to the dense body), or when they lie side by side rather than stacked: their cores (D ≥ half their peak) overlap across the face (|x| on the mesh) by less than half of the shorter one (`stackOverlap`: clumps of a patchy brow; lid make-up spans the same |x| as the brow and stays apart). Of the regions holding at least 30% of the heaviest one's D-mass (`minShare`), the brow is the uppermost on the body (mean +y in 3D). Then holes are filled. A brow under 20 mm² (`minAreaMm2`) counts as not found. The output says why a brow wasn't found: nothing above the threshold, dark areas that didn't qualify, or a region too small.
- **Spine:** D-weighted principal axis of the mask; 8 slices evenly spaced along it from end to end (`controlPoints`); each control point is the slice's D-weighted centroid across the axis, at the slice's position along it (so the end points sit at the brow's ends); a natural cubic spline through them, resampled to 257 points evenly spaced in arc length (t). Each slice also has its D-weighted mean 3D position; the end with the smaller |x| is medial (t = 0). Each sample carries its tangent (toward the tail) and an "up" normal, the side that is +y in 3D through the frame map (for 9.3).
- **Outputs:** `face_brow_density` (D, 16-bit), `face_brow_L` / `face_brow_R` (masks), `face_brow_overlay` (the brow area: search outline, masks, spine, medial end cyan, lateral end magenta) and `face_brow.json` (per brow: area in mm², spine length in mm, control points and samples in texels with t, tangent and up normal, medial and lateral ends with their 3D positions, or why the brow wasn't found).
- Checked on the five sample faces in the base layout and on a mirrored layout (u → 1 − u, the same masks mirrored, the same medial ends): review sheets in `out/review/T4-1/`.

### 9.2 Brow removal on the normal map

- Edit mask: the brow mask dilated by 12 px × s. Brow relief in normal maps usually extends past the painted brow.
- Fill engine, normal policy `keep`: the brow ridge stays and only the strand detail is replaced. Donors: forehead and brow-bone skin outside the mask.
- Option "also remove from diffuse" (default off): useful when the look uses eyebrow hair items or a decal. Diffuse policy `replace`.
- Mode "remove only" skips generation.
- As built (T4-2, changed in T4-4): the fill grows the 12 px × s mask by its own `dilate` (3 px × s) and feathers inside that, and re-pads the gutter round it, so it changes texels up to 3 px × s past the 12 px mask. The edit mask the job writes (`face_brow_edit`, `editTexels` in the report) is therefore the fill's footprint: every texel that may differ from the input. The 12 px × s mask alone is reported as `browGrownTexels`; generated strands (9.4) stay inside it.

### 9.3 Flow field

Hair direction θ(x) is built from a parametric template and overridden by measured direction where the diffuse shows strands.

- **Surface frame:** "up" is the UV direction whose 3D direction is closest to +Y (head up), and "lateral" points from the spine's head to its tail. Both come from the frame map.
- **Template:** angle relative to the spine tangent, as a function of t and of which side of the spine the point is on:
  - head (t < 0.15): 60–85° from the spine, pointing upward and slightly lateral
  - body (0.15–0.8): hairs below the spine point up and out (+25°), hairs above the spine point down and out (−20°), so they converge along the spine (the real herringbone pattern)
  - tail (t > 0.8): along the spine, pointing laterally and slightly down (−5° to −10°)
  - angles interpolate smoothly between zones; every parameter is in the job file
- **Measured:** structure-tensor orientation of the diffuse L detail (σ 1.5 px × s, integration 4 px × s), with coherence c ∈ [0, 1]. Orientation is ambiguous by 180°; take the sign that agrees with the template.
- **Blend:** `θ = slerp(template, measured, w)`, with `w = clamp((c − 0.3)/0.4, 0, 1) · fidelity` and the fidelity slider defaulting to 1.

As built (T4-3, job `brow-flow`, library `BrowFlow`; every value below is a job parameter):

- **Frame and angles:** angles are measured from the T4-1 spine tangent (head to tail) toward its "up" normal (up on the body through the frame map), so the template is the same on mirrored layouts. Head: 85° at t = 0 to 60° at t = 0.15; body: +25° below the spine, −20° above, switching smoothly across ±0.5 mm of the spine (`spineBlendMm`); tail: −5° at t = 0.8 to −10° at t = 1. Zones hand over with a smoothstep 0.1 wide in t (`zoneBlend`).
- **Extent:** the field covers texels up to 6 mm outside each brow mask (`reachMm`), where strands end; the nearer brow owns a texel. Directions are unit vectors in texels (x right, y down), root to tip.
- **Measured:** the structure tensor reads L* minus a 4 px × s masked Gaussian of it (`detailSigmaPx`), so the brow's own broad edge doesn't count as a strand.
- **Deviations, seen on the samples:** (1) a contrast factor: w is also multiplied by `clamp((contrast − 3)/1.5, 0, 1)` (`contrastLow`, `contrastRange`). Contrast is the RMS gradient of that L detail divided by the skin's own: the median over the ring between 2 × the measured feather (or half the reach) and the reach, floored at 0.1 L* per texel at 4096 (`skinContrastFloor`) so a blurred skin doesn't make every streak count. Being relative, it reads the same on an upscaled, pale or dark-on-dark face. A soft, airbrushed brow has faint streaks along its length that are as coherent as painted hairs; coherence can't tell how faint they are, so without this the soft brow lost its herringbone to them. Share of the brow mask with w ≥ 0.5 (L / R), first without a gate, then with the first absolute gate (0.6 / 0.6 L* per texel), then as built: reference face 93 / 95 → 63 / 73 → 71 / 80 %; converted G3 92 / 94 → 71 / 75 → 84 / 85 %; G8 93 / 93 → 53 / 52 → 72 / 72 %; G9 93 / 92 → 84 / 84 → 83 / 81 %; V4 (soft) 80 / 77 → 18 / 17 → 23 / 20 %. The gate's defaults are starting points: **T4-6 tuning should revisit them** with the rendered strands. (2) The measured direction counts fully inside the brow mask and fades out over 8 px × s beyond it (`measuredFeatherPx`), so forehead lines and lid creases don't steer the hairs. (3) w also fades as the measured line nears perpendicular to the template: full up to 60° off it, then linearly in cos δ to 0 at 90° (`perpendicularFade` 30). Near 90° the sign chosen to agree with the template flips between neighbouring texels, and the turns would cancel.
- **Outputs:** `face_brow_flow_overlay` (streamlets on a grid over the diffuse, dot at the root, cyan = template, yellow = measured), `face_brow_flow_template` (template only), `face_brow_flow` (16-bit over the tile: R, G = 0.5 + 0.5 · direction, B = w) and `face_brow_flow.json` (parameters; per brow the skin contrast, the mean coherence, the share of the mask with w ≥ 0.5 and the mean turn from the template).
- **Decoding the flow map:** 8- or 16-bit quantization leaves decoded directions slightly off unit length, so renormalize `(2R − 1, 2G − 1)` after decoding; a length near 0 (the undefined 0.5, 0.5) means no flow there.
- Checked on the five sample faces: review sheets in `out/review/T4-3/`.

### 9.4 Strand synthesis

1. **Roots:** Poisson-disk sampling inside the brow mask with density ∝ D^γ (γ = 1.2). Default count about 300 per brow, scaled by brow area in mm² (from the frame map). A sparse ring of roots in a 4 px × s feather outside the mask avoids a hard edge.
2. **Paths:** integrate θ from each root (RK2, step 0.5 px) for length L ~ U(6, 10) mm, converted to px through the texel size. Add per-strand angle jitter (±8°) and a slight constant bend.
3. **Profile:** width w0 = max(0.08 mm, 1.0 px) at the root, tapering to 0.3·w0 at the tip. Cross-section height `h = h0 · taper · sqrt(1 − (d/r)²)`, h0 ~ U(0.8, 1.0).
4. **Render** into a height buffer at 2× resolution with max-blending (overlapping hairs don't stack), then downsample.
5. **To normals:** slopes = gradient of the height × strength (slider, default tuned in T4-6), added to the cleaned normal's slopes inside the brow region, then encoded.
6. **Diffuse-driven detail (optional):** where coherence is high, mix in height from the high-pass diffuse L (σ 1 px × s), weighted by w from 9.3, so the relief lines up with painted hairs.
7. **Diffuse strand layer (optional, default off):** darken the diffuse L by `k · coverage` (k slider) so the color matches the new relief.
8. **Determinism:** the seed is stored in the job file and in the per-character settings.

Sliders: density, length, thickness, strength, fidelity (template ↔ measured), the two optional layers, seed.

As built (T4-4, job `brow-remove` with `mode: generate`, library `BrowStrands`; every value below is a job parameter):

- **One job:** generation runs after the removal of 9.2 in the same job, so "remove only" (9.2) is the other mode. The flow is computed as `brow-flow` does (all its parameters apply); the strands go into the brow mask grown by 12 px × s only, inside the written edit mask (the fill's footprint, 9.2), so every texel outside the edit mask keeps the input's bytes. Writes `<normal>_brows`; with `debug` also `<normal>_nobrow` and `face_brow_strands` (the height, 16-bit, normalized). The report gets a `strands` block: the seed, the texel size, the parameters and per brow the roots asked for, drawn and clipped, and the mean drawn and target length in mm.
- **Roots:** variable-radius Poisson-disk sampling (dart throwing, at most 30 tries per root): a root is drawn with weight D^γ (`densityGamma` 1.2) inside the mask and `rootFeatherDensity` (0.3) × the mask's mean weight, falling to 0, in the ring of `rootFeatherPx` (4 px × s) outside it; two roots keep `poissonSpacing` (0.5) × the local mean spacing apart. Count = `density` (0.75 roots per mm²) × the brow's area on the mesh, plus the ring's share. Roots only where the flow is defined and the hair keeps clear of the edit's edge.
- **Paths:** RK2 midpoint, `stepPx` 0.5 tile px, L ~ U(`lengthMinMm` 6, `lengthMaxMm` 10) mm through the median texel size of 9.1; per strand a constant turn U(±`angleJitter` 8°) and a bend U(±`bend` 10°) spread evenly over the length. A path stops where the flow is undefined or where its hair would come within half its width + 2.5 px of the edge of the 12 px mask, and is then tapered over the length it got ("clipped" in the report).
- **Profile:** w0 = max(`widthMm` 0.08 mm, `minWidthPx` 1 tile px), tip `tipTaper` 0.3; h = h0 · taper · r0 · sqrt(1 − (d/r)²) in texels, h0 ~ U(`heightMin` 0.8, `heightMax` 1). Flat ends at the root and the tip (no round caps).
- **Render (deviation):** `supersample` 4, not 2, max blend, then a tent downsample (`downsample: tent`, each texel weighs the buffer by a triangle 2 texels wide; `box` is the first build's mean of a texel's own samples). Hairs one texel wide stair-stepped into a faint checker under side light with the 2× box; the share of slope energy at the (−1)^(x+y) frequency over the hairs went from 0.53 (2× box) to 0.31 (4× tent). The downsampled coverage is kept as the hook for the diffuse strand layer (step 7, T4-5). Only the hairs' region is kept (height, coverage, slopes, clearance), not whole-tile planes.
- **Strength:** default 2 (`strength`), seen on the review sheets: the hairs are one texel wide at 4096 on the sample faces (texel about 0.09 mm), and at 1 they tilt the normal only about 6°. At 2 the relief reaches about 30° inside the brow (about 26° after the 4× tent render) and single hairs are clear in the relit zoom; 3 aliased with the first 2× box render. T4-6 tunes it with the user.
- **Determinism:** one `Random` seeded with the job's seed, drawn in a fixed order (left brow, then right; roots, then per strand length, jitter, bend, height). Same job file, same bytes.
- Checked on the five sample faces with the pseudo normal maps of the T4-2 review (the samples hold no face normal maps): review sheets in `out/review/T4-4/`.

As built (T4-5, steps 6–7, library `BrowStrandLayers`, same job; both layers off by default, every value a job parameter):

- **Diffuse-driven detail** (`diffuseDetail`, the mix m, 0 .. 1, default 0 = off): inside the 12 px × s mask the height becomes (1 − m·w) · strands + m·w · h_diffuse, with w the flow's blend weight of 9.3 (`BrowFlowField.Weight`: coherence × strand contrast × fidelity, faded outside the brow mask). h_diffuse = clamp((local mean L* − L*) / `diffuseDetailRefL` (4 L*), 0, 1) × the root half-width × the mean h0, so a painted hair stands as high as a drawn one; lighter-than-local texels give no height. The local mean is a masked Gaussian over the islands with σ `diffuseDetailSigmaPx` × s. **Deviation:** σ is 2 px × s, not 1 (seen on the review sheets: at 1 the painted hairs, two to four texels wide at 4096, broke into dots under side light; at 2 they stay whole). The mix keeps the hairs' clearance (2.5 texels) from the mask's edge: the encode keeps every texel outside the mask, so relief reaching the edge would end in a cliff there. A mix of 0 returns the strands untouched.
- **Diffuse strand layer** (`diffuseDarken`, k in L*, default 0 = off): L* lowered by k × the coverage inside the 12 px × s mask, by scaling linear RGB with the luminance ratio (chromaticity kept, new L* exactly the target; alpha untouched). It starts from the cleaned diffuse with `removeDiffuse`, else from the input diffuse, and is written as `<diffuse>_brows` (the cleaned `_nobrow` then only with `debug`). **Rule 6:** the coverage follows the relief: the strands' 4× tent coverage of T4-4, and with the detail mixed in, the same mix as the height, (1 − m·w) · coverage + m·w · clamp(darkness / refL, 0, 1), so the darkening sits where the mixed relief stands (the painted hairs where w is high); it is a colour layer, not a fill, so the specular and gloss maps are left alone (the hairs' sheen comes from the relief). T4-6 may revisit this with the user.
- **Off is T4-4:** with both at 0 the job's maps are byte-identical to T4-4's (checked on the reference face at 4096); the report's strand parameters gain the four values.
- Checked on the five sample faces with the same pseudo normal maps: review sheets in `out/review/T4-5/`.

### 9.5 Checks

- The relit preview shows individual strands following the brow flow.
- Outside the dilated brow mask, normals change by less than 0.5°.
- The base (shape) layer inside the brow region changes by less than 1° (brow ridge intact).

## 10. Outputs and presets

- **Texture files:** a job writes into a staging folder in app data, never straight into VaM. The files are then staged as pending changes (Phase 1's queue) that copy them to `<VaM>/Custom/Atom/Person/Textures/VarManager/<Creator>/<Look>/`, hash-named (section 3); the user reviews and applies them like any other change (user decision, T0-1). The preset and `job.json` go the same way.
- **Preset:** a copy of the look's appearance preset (from Phase 1's index or preset generator), with:
  - texture paths replaced per zone and map type with the generated or chosen files
  - material settings handled per 7.3
  - everything else (morphs, hair, clothing, physics) untouched
- The exact path format VaM uses for local Custom files in presets is confirmed in T0-2.
- Each generated look keeps its `job.json` next to its textures, so it can be re-run when a source package updates.

As built (T8-2, job `look`, `src/VarManager.Textures/Looks/`):

- **Job `look`.** Input 1 is the look's appearance: a `.vap` preset, or a scene `.json` whose Person atom (`atom`, default the first) becomes a preset through Phase 1's `PresetTransform.Extract` (physics left out). The other inputs are maps, one per slot in `slots` (`torsoDiffuse` or `torsoDiffuseUrl`, comma-separated, in order). `creator` and `look` name the folders; names that aren't plain folder names (at most 40 characters, no Windows device names such as `CON` or `nul.txt`) are refused, not cleaned. A plain-file map (a generated one) is copied into the look's texture folder, a PNG byte for byte (so a 16-bit PNG stays 16-bit), anything else re-encoded as a lossless 8-bit PNG, named `<slot>_<hash>.png`. A package map (`Creator.Package.latest:/…`) isn't copied: the preset names it by reference. In the preset, `SELF:/` and texture paths relative to the saved file's folder become `Creator.Package.Version:/…` of the package the appearance came from, assigned slots get `Custom/Atom/Person/Textures/VarManager/<Creator>/<Look>/<file>` (VaM-folder relative, forward slashes, 12.1), and everything else is kept as it was. A missing `textures` storable is added. A loose appearance (no package) with texture paths relative to its folder must lie under a VaM folder's `Custom/` or `Saves/` (the folder with `AddonPackages`); those paths become VaM-relative (`Saves/scene/tex/faceD.png`), and one that can't be resolved inside that VaM folder is refused. Such a look keeps the resolved preset as its source copy (`source_<hash>.vap`) and its kept job drops `atom`, so a re-run doesn't need the original folder.
- **Layout.** The job's output folder mirrors the VaM folder: `Custom/Atom/Person/Textures/VarManager/<Creator>/<Look>/` holds the maps, `job_<hash>.json` and, for a plain-file appearance, a copy `source_<hash>.vap|json`; `Custom/Atom/Person/Appearance/VarManager/<Creator>/<Look>/Preset_<Look>_<hash>.vap` is the preset. Every name carries a content hash. The runner's own job copy (with absolute paths, as for every job) stays at the top of the output folder and is never staged.
- **Kept job file.** `job_<hash>.json` has the same type, parameters and seed; its inputs are the look's own files (relative to the job file) or package references; it has no `output` or `packages`, and `resolvedInputs` name packages by file name only. Running it again (`GeneratedLookService.Rerun`, or `vmtex look`) gives the same files byte for byte, as long as the referenced packages haven't changed.
- **Output roots.** `TextureOutputRoots` holds the staging folder `VarManagerData\TextureStaging` and, for development, `out/`. The app's job runs and `vmtex look` go through it, and a job naming any other folder (VaM's Textures folder, say) is refused before anything is read. A look without an output folder goes to `TextureStaging\looks\<Creator>\<Look>`. Plain `vmtex run` still enforces rule 1 only. `vmtex look` has no development root unless `--dev-out` names one, and `--stage` refuses while Var Manager (`VarManager.exe`) runs, since the app would save its own queue over the entry (`--force` overrides).
- **Into VaM.** `GeneratedLookStager` stages one pending entry, "Install generated look", `<Creator> / <Look>`, of Phase 1 Copy steps (verified, never overwrite) from staging into `<VaM>/Custom/...`: maps and job file first, the preset last. Files VaM already has with the same bytes are skipped; a same-named file with other bytes is refused. Every file's VaM destination, after resolving `..`, must lie under one of the two `VarManager` roots and be shorter than 260 characters, or the whole look is refused. Apply writes an action-log line per copy, as for other actions. No new step kind, so `pending.json` is unchanged in format. If Apply fails partway (disk full, say), the copies already made stay and the entry stays queued, but applying it again fails on those copies, because Copy never overwrites. To recover, remove the entry on the Pending screen and stage the look again: staging skips the files VaM already has.
- **Not yet:** a thumbnail next to the preset; running the jobs that made the generated maps again when a package updates (the kept job copies their results; chaining them is T9-4). Staging paths repeat creator and look, so very long names on a deep data folder can pass Windows' 260-character limit.

As built (T8-3, the look's UV set; found in T8-2's VaM check: a preset that only sets textures keeps the Person's character, and characters use different UV sets):

- **The look records its UV set.** Job `look` takes `uvSet`, the VaM UV set its maps are made for (`Base Female`; compared without VaM's `UV:` prefix and case). It is a job parameter, so it is in the kept `job_<hash>.json` next to the textures in VaM. The preset itself gets no extra field: VaM's preset format stays as VaM writes it, and the plugin finds the job from the textures the Person wears (below), which also works for a preset loaded from VaM's own preset menu.
- **Character to UV set map, per machine.** The plugin reads every character's UV set from VaM (`DAZCharacter.UVname` of the selector's female and male characters) and writes `characters.json` to the bridge folder (docs/bridge.md). The desktop app copies it into `VarManagerData\characteruvsets.json` (`CharacterUvSetStore`, schema 1, temp file and atomic replace with a .bak, lenient load; rebuildable, so `UpgradeBackup` leaves it out) on start and Refresh; `vmtex look` does the same from `--vam`. Nothing is hardcoded: until the plugin has run with a Person in the scene the map is empty.
- **Character in the preset.** Job `look` takes `character`, the character to set when the look's preset names none. `GeneratedLookService` fills it from the map for a job with `uvSet` and no `character` (`CharacterUvSetStore.Choose`: characters the newest plugin report listed rank before older entries, which are kept; within a rank the first by name; narrowed to a gender when one is given, and with none given no character is chosen if both genders use the UV set; `vmtex look` prints the choice and why), and it is written into the job, so the kept job gives the same preset on any machine. `LookJob.ApplyCharacter` decides, and notes which in `look-log`:
  - the preset names a character (every scene Person does): kept, the preset is byte-identical to one made without `uvSet` and `character`;
  - the preset has a `geometry` storable without a character: the character is set. That storable already sets morphs, hair and clothing, so the preset becomes what VaM saves for a full appearance;
  - the preset has no `geometry` storable (most appearance presets, 12.1): no character is written. A `geometry` storable holding only the character could reset the Person's morphs, hair and clothing, since presets set unlisted values to their defaults; the plugin's warning covers this case.
- **Plugin warning and switch.** Every 2 seconds the plugin looks at each Person's `textures` storable. A texture under `Custom/Atom/Person/Textures/VarManager/<Creator>/<Look>/` leads to that folder's `job_*.json` that lists the file; when its `uvSet` differs from the character's UV set, the plugin logs a warning naming both UV sets and the characters (of the Person's gender) that use the look's, once per change of character or textures, and shows it under **UV set check**. A mismatch must last two checks in a row before it is shown, so a preset still loading doesn't flash one. A Person is evaluated again only when its character or texture paths change; job files are read only for a texture not seen before, and the answer is cached (a "none" too), so a quiet check reads nothing from disk. `characters.json` is written once per character selector, when the list differs from the last one written. One plugin instance runs the check (a static owner); a second one loaded in the same VaM says so, as long as VaM compiles both into one assembly. **Switch character to the look's UV set** switches the selected Person when it has a warning, else the first warned Person, calling `DAZCharacterSelector.SelectCharacterByName` with the first of those characters by name; when there is none it says so. A Person whose character uses the look's UV set, or a look without `uvSet` (made before T8-3), gets no warning.
- **Not yet:** the Texture Studio tabs don't build `look` jobs (11, T9-4), so `uvSet` is set in the job file for `vmtex look`; a look whose maps are all package references (nothing in its VarManager folder) can't be traced back to its job, so it gets no warning.

## 11. Review tools

- **Relit preview:** a tile rendered in UV space with Lambert plus Blinn-Phong specular, using the diffuse as albedo optionally, lit from 4 azimuths at 35° elevation (sheet) or a draggable light (UI). The tangent frame is taken as the UV frame, which is good enough for judging local relief.
- **Comparison sheet:** for each named region (neck band, each brow, pubic area, each blemish candidate up to 40), a before/after crop of diffuse and relit normal, plus a difference heatmap (ΔE for diffuse, angle for normals).
- **Seam strip:** 7.4.
- **UV wireframe overlay:** island and seam outlines drawn on a tile, for checking masks.

All sheets go to `out/review/<job or item>/` as PNGs.

Sheet labels are drawn with WPF text (Segoe UI), so a sheet is byte-identical only on the same machine with the same fonts. Sheets are for people to look at, not texture outputs: they are the one exception to texture rule 5's byte-identical rule, and no test compares sheet bytes across machines. Texture outputs never contain text.

As built (T9-1, Texture Studio screen, `src/VarManager.App/TextureStudio/`):

- One sidebar entry, **Texture Studio** (`texture-studio`), replaces the four planned entries Body swap, Cleanup, Brows and Convert; the screen holds them as tabs. Convert to DAZ stays a planned entry (Phase 3).
- A **Look** picker (presets and scenes) and a **Body set** picker (every set, folders included) on the left, both `TextureSetPickerViewModel` over `TextureSetCatalog` (T8-1), favorites first. The body set picker shows only on Body swap; Convert hides both and takes a source folder.
- Each tab shows route availability (the G2F figure and UV set .dsf from the DAZ library scan, or the converter routes for Convert), the source assignment (one row per input, missing ones marked), the problems that stop a job, the job.json it builds, and the newest review sheet in that job's output folder (so never a sheet of another look, set or option).
- Jobs per tab: Body swap builds `tone-match` (global or spatial) or `neck-seam` (diffuse, plus specular, gloss and normal when both sets have them), or, with both steps or in the face direction, `body-swap` (T9-5, below); tiles only one set has are skipped. Cleanup builds `blemish-detect` for face, torso or limbs. Brows builds `brow-detect`, `brow-flow` or `brow-remove` (remove only, or remove and regrow). Convert builds `convert` from `RouteRegistry` and `SourceMapAssigner`, with resolution, name, the DAZ library roots, and the UV set for G2F.
- Outputs go to `VarManagerData\TextureStaging\studio\<tab>\<job hash>\`, where the hash is the first 8 hex digits of the SHA-256 of the job's text without its output folder: one folder per job (inputs and parameters). The converter cache goes to `VarManagerData\TextureCache\`. "Save job.json" writes the job to `TextureStaging\studio\jobs\<tab>_<hash>.json`.
- Every time a tab builds its job, the job goes through `TextureOutputRoots.Check` (the output folder is under the output roots, texture rule 2) and `JobRunner.Check`, the checks `JobRunner.Run` makes before a handler starts: a known type, only the handler's parameter names, every input there, and an output folder that is not in an input's folder or a .var (texture rule 1). A job that fails either is shown as a problem with the checker's message; no job.json is shown and Save is off. Checks inside a handler (input counts, parameter ranges) run only when the job runs (T9-4).
- Off the UI thread: the texture set catalog is built with `Task.Run` when the screen opens after a library change, and each tab's build (reading a skin folder for Convert, the checks above, finding the review sheet) runs on the thread pool; the tab's choices are taken on the UI thread first, and a newer build wins over one still running. Only the tab on screen is built when a pick or the DAZ scan changes; the others are built when selected.
- **Not yet:** mask view and candidate list (T9-2); before/after previews (T9-3, below); manual overrides of the converter's assignment.

As built (T9-3, previews):

- Every tab has a **Preview** panel: **Before / after** (one map of a tile, split dragged on the preview), **Relit** (the relit preview above with a light dragged on the preview, direction round the middle and lower towards the edge, over grey or the diffuse; before and after split too, by the split's handle at the bottom; a run that changed only the diffuse shows the same normal map lit over the new diffuse) and, on Body swap, **Seam strip** (the last run's `neck-seam_strip` sheet, 7.4, at the panel's width, scrolled). A normal map in Before / after is lit grey from the same light.
- Before is the job's input map; after is the output the last run of the same job wrote for it, matched by the handlers' output names (`<input>_tone_<hash>`, then `…_neckseam_<hash>`; `_clean`; `_brows` over `_nobrow`). A preview never runs a job; before a run it shows before only. Convert shows the tiles it wrote.
- Only the part on screen is rendered, at the size on screen (1:1, or a whole-factor box shrink, at most 1024 px; `PreviewCrop`), with `Relight`'s shading, so a light or region change on a 4096 tile takes tens of milliseconds once the maps are decoded. Decoded maps (normal maps as slopes, no alpha) are shared by the tabs in a cache with a 768 MB budget that never drops what the current or last render uses, emptied on another look and on leaving the screen. Renders run off the UI thread; the newest wins and an older one's result is dropped.

As built (T9-5, body swap in one run, either direction):

- Job `body-swap` runs tone match (section 6) and then the neck seam (section 7) on the toned maps in one run: the two handlers themselves, through the run's output writer (`JobContext.ForStep`), so progress names each step ("Tone match: …", "Neck seam: …"), cancel is checked inside both, and a run that stops removes both steps' files. The seam reads the toned map back from the written file, so the output is byte-identical to running `tone-match` and then `neck-seam` on that file. Parameters `tone` and `seam` (both default true) switch a step off; each step's own parameters are passed through and refused when that step is off. It also writes `body-swap_report` naming, per tile and map, the file to use (an output, or an input left as it was).
- **Direction** (`direction`, in `body-swap` and `tone-match`): `body` (default, as before) tone-matches the body set's body tiles to the look. `face` tone-matches the look's face diffuse instead, with the transform fitted from the same body statistics with the roles swapped (the look's body tone onto the body set's), so the face keeps its own offset from the body it was made with; global only (the spatial mode needs the same tile in both sets). The body tiles are only read; the inter-tile seam check doesn't apply. In `body-swap` the neck seam then defaults to `faceShare` 1, with `detailShare` following `faceShare` unless the job gives it: at the default the face side is the edited side and the body set's maps stay pixel-identical; a lower face share hands the torso the same part of the detail step as of the colour step. `maxDetailGain` defaults to the boost cap (2) in this direction, because with β 1 the leveler skips its 2× boost cap and the face's detail could otherwise be raised up to 16×. On the samples the residual neck step after the face-direction tone match (2.8–3.8 ΔE) leveled to 1.04 and 1.19 with the face alone, under 7.1's 1.5 bound (one face's detail ratio 0.58 → 0.81 with the cap, 1.01 without).
- The tone step edits only the diffuse (section 6: the other maps keep their values); the seam step levels every map given (diffuse, specular, gloss, normal) with one geometry, on both tiles (texture rule 6).
- Body swap tab: **Tone match** and **Neck seam** boxes (both on) and a direction choice (**Body to the face's tone**, default; **Face to the body's tone**). One step in the body direction builds `tone-match` or `neck-seam` as before (the neck seam now also takes the normal maps when both sets have them, texture rule 6, so for such sets that job and its output differ from T9-4's); anything else builds `body-swap`. Face share keeps one value per direction (0.7 and 1). A look without a face diffuse says which box to change (untick Neck seam; in the face direction also choose Body to the face's tone) instead of leaving Run off without a reason.

As built (T9-7, Brows tab as steps, face maps only):

- The Brows tab reads as three numbered steps: **1 Find the brows** (outlines the brows on the face), **2 Choose what to do** (**Remove the brows** or **Remove and regrow**), **3 Run, then compare** (the Run button says what it runs). Tool names are only in tooltips and job.json. For the same choice the tab builds the same job as before (`brow-detect`; `brow-remove` with `mode` `removeOnly` or `generate`).
- Hair flow is not a choice any more: when Find's `brow-detect` run finishes, Run starts `brow-flow` on the same face (its own job, folder and history entry, as the old choice built it). **Show hair flow** on the **Brows found** area swaps the outline sheet for the flow sheet.
- The preview sits under the result and zooms on one brow with a margin (from `face_brow.json`, else the edit mask); after a remove it shows the face normal map, lit, before and after.
- The look picker lists only looks with a readable face diffuse on this tab, by their face maps and face resolution, with a note saying how many are hidden; the picked look stays listed (marked) if it doesn't fit. The Look maps card shows the face row only. Other tabs are unchanged.

As built (T9-4, run and history):

- Each tab has **Run**, **Cancel** and **Open folder** under its job. Run takes the job the tab shows and runs it in-process with `TextureOutputRoots.Run` → `JobRunner.Run(job, base, registry, progress, cancellation)`, the runner `vmtex run` uses, on the thread pool. One job runs at a time across the tabs. Same job and seed, same bytes: a test runs the Convert tab's job from the screen and then `JobRunner.RunFile` on its saved job.json, and compares every file.
- **Progress:** `JobContext.Report(step, fraction)` names the step and stops a cancelled run; the runner reports reading the inputs and starting the handler, and the output writer each file it writes. Convert reports each source map and each finished tile, tone-match each tile, neck-seam its two stages. No handler gives a fraction yet, so the bar moves without a value.
- **Cancel and failure keep nothing:** cancel is checked at every `Report` and before every output file. When a run ends without finishing (cancelled, a `JobException`, any other exception), the writer deletes every file the run wrote and every folder it created that is then empty, deepest first; files that were already there with the same bytes (a finished run of the same job) stay. This applies to `vmtex run` too.
- **Cancel checkpoints:** besides the runner's own, blemish-detect, brow-detect, brow-flow and brow-remove report each stage (reading, UV maps and masks, detection, fill, strands, overlay); the T3 fill engine checks between PatchMatch EM rounds and conjugate gradient iterations (`PatchMatchOptions.Cancellation`, `HarmonicFillOptions.Cancellation`, from `CleanupFillJob.Options`); tone-match reports each tile's statistics, seam stitching, each transfer and each seam-check attempt; neck-seam checks between maps and detail passes (`NeckSeamOptions.Cancellation`). None changes an output byte (the tests that pin output hashes pass unchanged).
- **While a job runs** the look and body set pickers and the tab's options are disabled. If the look (or Convert's folder) is different when the run ends, its files don't replace what the tab shows; the status says which look it was for and the run is in that look's history. A look change clears the last run's results.
- **Closing the app** cancels a running job and waits up to 5 s for it to remove what it wrote. At start, stray `*.tmp` files under `TextureStaging\studio\` (a run killed while writing one file) are deleted; nothing else is touched.
- **Results:** the run's files (job copy last) and its review sheet, the first output matching the tab's sheet patterns, shown in the review area.
- **History:** `VarManagerData\studiohistory.json` (`StudioHistory`, schema 1, temp file and atomic replace with a .bak; a corrupt file is set aside and never stops the app). Each run records its tab, its subject (the look's texture set key, version-independent, or `folder:<path>` for Convert), the job.json text, start and end, the result (`done`, `cancelled`, `failed` with the message) and the outputs. The newest 500 runs are kept. Each tab lists its runs for the look on screen, newest first, with Re-run (the recorded job.json, even when the tab now builds another) and Open outputs.
- **Re-run after a package update:** an input `…\Creator.Package.12.var:/entry` whose package has a newer version among the texture sets' packages marks the entry ("Newer package: Creator.Package.13") and offers Re-run with the newer package: the same job with those inputs moved to the newest .var, same entry, written to the folder named by the new job's hash (the folder the tab builds for the updated look).
- **Not staged:** no tab builds a generated look (`look` job) yet, so there is no Stage for VaM; files reach VaM only through `vmtex look --stage` and the pending changes queue (T8-2).

## 12. Integration with Phase 1 (filled in by T0-1/T0-2)

Filled in by T0-1 from the Phase 1 code at version 0.9.5. Rows marked T0-2 come from real presets.

| Item | Phase 1 reality | Notes |
| --- | --- | --- |
| Solution and project layout, target framework | `VarManager.slnx`. `src/VarManager.App` (WPF, `net10.0-windows`, `UseWPF`, published as one self-contained single-file exe named `VarManager.exe`), `src/VarManager.Core` (`net10.0`, no UI), `src/VarManager.Core/Shared` (its own project `VarManager.Core.Shared.csproj`, plugin-compatible C# 7.3, nullable off), `src/VarManager.Plugin` (compiled by VaM from source). Tests: `tests/VarManager.Core.Tests`, `tests/VarManager.App.Tests` (xUnit), `tests/VarManager.Plugin.Compile` (netstandard2.0, C# 7.3, VaM API stubs), `tests/Fixtures` (synthetic `.var` generator). `Directory.Build.props`: nullable on, warnings as errors, deterministic, `<Version>` (0.9.5). The only NuGet packages are the test packages. | New: `src/VarManager.Textures` (`net10.0`, or `net10.0-windows` if it decodes through WPF; see conflict C1) referenced by the App, and `src/VarManager.Textures.Cli` (`vmtex`). Both get added to `VarManager.slnx`. The App publish must stay one exe; `vmtex` is a second, developer-facing exe. |
| `.var` reading API (to load textures by package path) | `VarManager.Core.Packages.VarReader.Read(path)` returns `VarReadResult` (name, status, `meta.json` summary, `Entries` as `VarEntry(Path, Length)`, `ContentSummary`); it never throws on a broken package. There is **no** shared "open one entry" helper: features open the zip themselves with `System.IO.Compression.ZipFile.OpenRead` and `GetEntry` (for example `Debloat/AssetHashCache.cs`, `Files/FileOps.cs` for Extract). Entry paths use `/`. VaM-style references (`Creator.Package.Version:/path`, `SELF:/`) are parsed by `Shared/PackageReference.cs` and `Shared/ReferenceScanner.cs`; package names by `Shared/PackageName.cs`. | T1-4 adds a small read-only `PackageEntryReader` (open by package path or `Creator.Package.Version:/entry` resolved through the index) in Core rather than in Textures, so it sits next to `VarReader`. `ContentSummary` already counts images under `Custom/Atom/Person/Textures/` (`IndexContent.Textures`). |
| Package index (to extend with texture sets, T8-1) | `VarManager.Core.Index`: `IndexRecord` (one per physical `.var`: path, `PackageLocation` AddonPackages/Archive/Inbox/Keep, name parts, size, mtime, lazy SHA-256, meta summary, dependencies, `IndexContent`), `PackageIndex` (by path, full name, package id), `IndexStore` (`VarManagerData/index.json`, `IndexFile` schema 1, saved compact through `Data/DataFile.cs`), `LibraryScanner` (full scan and incremental refresh by path + size + mtime), `LibraryService` (owns the index, runs refreshes off the UI thread). Re-reading after an update is triggered by `IndexRecord.NeedsReread`. User data (favorites, tags, ratings, hidden) is in `User/UserStore.cs` (`user.json`), keyed by `Creator.Package`. Loose (non-package) files under the VaM folder are indexed by `OwnContent/OwnContent.cs` (`OwnContentScanner`, own data file). | T8-1 adds fields to `IndexContent` (additive, no schema bump; old records reread once via `NeedsReread`) or a separate rebuildable `texturesets.json`; favorites of texture sets go in `user.json` as new fields. Compatibility rules in `CLAUDE.md` apply. |
| Shared folder protocol (mesh dump output) | `<VaM>/Saves/PluginData/VarManager/` (`Settings/VamFolders.PluginData`), documented in `docs/bridge.md`. Files: `index.json` (desktop → plugin, `Bridge/BridgeExport.cs`), `queue.json` (plugin → desktop, `Bridge/BridgeQueue.cs`, `Shared/PluginQueue.cs`), `queue-done.json` (desktop → plugin). UTF-8 JSON with `schemaVersion`; desktop writes atomically. Each side writes only its own files. The plugin writes with VaM's `FileManagerSecure` (allowed under `Saves/` and `Custom/`); requests are read only at start-up and Refresh (no file watching). | The mesh dump (T2-5) becomes a new plugin-written file, for example `meshdump-<uvset>.json`, added to `docs/bridge.md`. A 21,556-vertex dump as JSON is a few MB; fine. Additive, no schema bump of existing files. |
| Preset writer (to produce the textured preset) | **No desktop preset writer.** Presets are made by the plugin: `Shared/PresetTransform.Extract(sceneJson, atomId, package, physicsDefaults)` turns a scene's Person atom into appearance (`.vap`) and physics preset text (storables kept by an explicit list: `geometry`, `skin`, `textures`, eye and mouth materials, anatomy, hair and clothing item storables), rewriting `SELF:/` to `Creator.Package.Version:/`. `Shared/PresetGeneration` plans targets: `Custom/Atom/Person/Appearance/<Creator>/<Package>/Preset_<Scene>_<Atom>.vap`. The plugin writes the files with `FileManagerSecure`; the desktop only finds them afterwards (`OwnContent/GeneratedPresets.cs`). Preset JSON is parsed in Shared with `Shared/JsonLite.cs` (desktop code uses System.Text.Json). | Desktop T8-2 can reuse `PresetTransform` (pure, callable from Core) to get the appearance preset text, then replace texture paths in the `textures` storable and material values in `skin`. Writing the preset and textures into the VaM folder is a desktop file write: see conflict C2. |
| UI framework and theme (Texture Studio screen) | WPF with `ThemeMode="System"` (built-in Fluent, light/dark) in `App.xaml`, plus `Themes/Shell.xaml`. MVVM: `Mvvm/ObservableObject.cs`, `Mvvm/RelayCommand.cs`. A screen is a `Shell/SectionViewModel` subclass (key, title, glyph, badge, detail pane, `QuickApply` for "Apply now" notices) with a `DataTemplate` in `MainWindow.xaml`; sections are created and wired in `App.xaml.cs` and listed in `ShellViewModel`. Long work runs off the UI thread with `IProgress<T>` + `CancellationToken` (see `Shell/ScanStatusViewModel.cs`). Image display today: `Thumbnails/ThumbnailLoader.cs` (WPF `BitmapImage`). Folder settings: `Settings/AppSettings.cs` (`FolderSettings`), validated in `Settings/FolderValidator.cs`, edited through `Sections/SettingsSectionViewModel.cs` + `FolderSettingViewModel.cs`. UI conventions: `docs/UI.md`. | Texture Studio = a new `TextureStudioSectionViewModel` and view (T9). DAZ library path (T2-2) = a new `FolderSettings.DazLibrary` (null default, old behavior unchanged) plus a `FolderField` row in Settings. |
| Skin material storable IDs and parameter names | T0-2: storable `skin` holds the skin material values (`Skin Color`, `Specular Color`, `Subsurface Color` as HSV objects; `Specular Intensity`, `Gloss`, `Specular Fresnel`, `Diffuse Bumpiness`, `Specular Bumpiness` and the `* Texture Offset` values as number strings). Texture files live in a separate storable `textures`. Other Person material storables: `irises`, `sclera`, `lacrimals`, `teeth`, `tongue`, `mouth`, `FemaleEyelashes`, `MaleEyelashes`. Details in 12.1. | Phase 1 already keeps `skin` and `textures` in appearance presets (`PresetTransform.AppearanceIds`). Material equalization (7.3) edits values in `skin`; texture output edits `textures`. |
| How a preset or scene records the character / UV set | T0-2: storable `geometry`, field `character`, a VaM character name (seen: `Female 1`, `Female Custom`, `Lexi`, `Kayla`, `Evey`, `Futa Kayla`). Nothing in a preset or scene names the UV set. Appearance presets often leave `character` out and keep the current one. Details in 12.1. | Assumed: character → UV set is a fixed VaM mapping that presets don't record; it needs a VaM check (O2). T8-3: the plugin reads it from VaM (`DAZCharacter.UVname`) into `characters.json`, and generated looks record their UV set (section 10, As built T8-3). |
| Texture path format for local Custom files | T0-2: no real example of a loose local file; all real paths are package or file-relative. Seen: `Creator.Package.latest:/Custom/Atom/Person/Textures/...`, `SELF:/Custom/Atom/Person/Textures/...`, and a bare file name relative to the saved file's folder. Expected for loose files (inferred, needs a VaM check): `Custom/Atom/Person/Textures/<folder>/<file>.png`, relative to the VaM folder, forward slashes. Details in 12.1. | T8-2 writes the inferred form; its user check (preset loads in VaM) confirms it (O3). |

Phase 1 data that Phase 2 adds to (all additive): `settings.json` (DAZ library path, texture output root), `user.json` (texture set favorites, per-character brow and material choices), new rebuildable caches in `VarManagerData/` (UV maps, correspondences; safe to delete, never backed up by `UpgradeBackup`).

### 12.1 Preset format (T0-2)

Read from the user's library sample (26 packages: 77 `.vap` appearance presets, 11 scenes, 14 Person appearances with skin data). VaM writes only values that differ from the default, so any field below can be missing. Examples are anonymized.

**Skin material: storable `skin`.**

| Parameter | Kind | Example |
| --- | --- | --- |
| `Skin Color` | HSV object | `{"h": "0.0445", "s": "0.1355", "v": "1"}` |
| `Specular Color` | HSV object | `{"h": "0.0620", "s": "0.1103", "v": "1"}` |
| `Subsurface Color` | HSV object | `{"h": "0.0698", "s": "0.1870", "v": "0.9020"}` |
| `Specular Intensity` | number | `"0.5"`, `"0.819"`, `"2.5"` |
| `Gloss` | number | `"6"`, `"8"`, `"6.689"` |
| `Specular Fresnel` | number | `"1"`, `"0.651"` |
| `Diffuse Bumpiness` | number (inferred from the name: normal map strength on diffuse lighting) | `"0"`, `"0.551"`, `"2"` |
| `Specular Bumpiness` | number (inferred from the name: normal map strength on specular) | `"0.464"`, `"2"` |
| `Diffuse Texture Offset`, `Specular Texture Offset`, `Gloss Texture Offset` | number | `"0.032"`, `"-0.032"`, `"0.428"` |
| `Global Illumination Filter` | number | `"0"`, `"1"` |
| `Face`, `Nails`, `Pubic Hair` | VaM option name | `"Nude"`, `"Purple"`, `"Shaved"` |
| `customTexture_MainTex`, `_SpecTex`, `_GlossTex`, `_DecalTex` | path, always empty in the sample | `""` |
| `customTexture<n>TileX/TileY/OffsetX/OffsetY` | number | `"1"`, `"0"` |
| `hideMaterial`, `renderQueue` | bool, number | `"false"`, `"1999"` |

All values are strings, as VaM's JSON stores them. Colors are HSV, each part 0 to 1. In the sample (77 presets, 11 scenes) the skin's maps were always in the `textures` storable and the `customTexture_*` slots were always empty. That is an observation, not a rule: code reading presets must still handle filled slots.

Other Person material storables use the same parameter names, plus `Diffuse Color` and a slot list of their own: `irises`, `sclera` (with `customTexture_BumpMap`), `lacrimals`, `teeth`, `tongue`, `mouth`, `FemaleEyelashes`, `MaleEyelashes` (with `Alpha Adjust`, `Alpha Cutoff`, `customTexture_AlphaTex`). Clothing and hair materials are storables named `<Creator>:<Item>Material<Name>` and aren't Phase 2's concern.

**Texture slots: storable `textures`.** One key per zone and map, `<zone><Map>Url`:

| Zone | Diffuse | Specular | Gloss | Normal | Decal | Detail |
| --- | --- | --- | --- | --- | --- | --- |
| face | `faceDiffuseUrl` | `faceSpecularUrl` | `faceGlossUrl` | `faceNormalUrl` | `faceDecalUrl` | `faceDetailUrl` |
| torso | `torsoDiffuseUrl` | `torsoSpecularUrl` | `torsoGlossUrl` | `torsoNormalUrl` | `torsoDecalUrl` | `torsoDetailUrl` |
| limbs | `limbsDiffuseUrl` | `limbsSpecularUrl` | `limbsGlossUrl` | `limbsNormalUrl` | `limbsDecalUrl` | `limbsDetailUrl` |
| genitals | `genitalsDiffuseUrl` | `genitalsSpecularUrl` | `genitalsGlossUrl` | `genitalsNormalUrl` | `genitalsDecalUrl` | `genitalsDetailUrl` |

An empty string means the slot is unset. `*DetailUrl` was always empty in the sample. The same storable holds the genital blend settings: `autoBlendGenitalTextures`, `autoBlendGenitalSpecGlossNormalTextures` (`"true"`/`"false"`), `autoBlendGenitalHueOffset`, `autoBlendGenitalSaturationOffset`, `autoBlendGenitalLightenDarken` (numbers, for example `"0.04"`). Files seen: `.jpg` (141) and `.png` (53).

**Path formats seen in `textures`.**

| Form | Example | Seen |
| --- | --- | --- |
| Another package, newest version | `Creator.Package.latest:/Custom/Atom/Person/Textures/Creator/Look/torsoD.jpg` | 81 |
| The same package | `SELF:/Custom/Atom/Person/Textures/Creator/Look/faceD.jpg` | 97 |
| Relative to the saved file's folder | `torsoD.jpg` (a scene in a package, with the file next to it under `Saves/scene/`) | 16 |
| Fixed version `Creator.Package.12:/...` | none in `textures` in the sample; Phase 1's `PresetTransform` writes it when it rewrites `SELF:/` | 0 |
| Loose local file under the VaM folder | none in the sample | 0 |

All package paths point under `Custom/Atom/Person/Textures/`. For a loose local file the expected form is `Custom/Atom/Person/Textures/VarManager/<Creator>/<Look>/<hash>.png`: relative to the VaM folder, forward slashes, no prefix. This is inferred, not seen. Whether VaM ever writes a path relative to the preset's own folder isn't known: the bare file names above came from scenes inside packages, not from presets pointing at loose files. T8-2 writes the VaM-folder-relative form, and its user check (O3) notes which form VaM writes when it saves the preset.

**Character and UV set: storable `geometry`.** The field `character` holds a VaM character name. Values seen: `Female 1`, `Female Custom`, `Lexi`, `Kayla`, `Evey`, `Futa Kayla`. Every scene Person atom had it. Only 7 of the 77 appearance presets had a `geometry` storable at all (most were partial: skin or clothing only), and 6 of those 7 left `character` out, so loading them keeps the current character. No field names the UV set, and no other field in `geometry`, `skin` or `textures` changes it (`geometry` also holds `morphs`, `hair`, `clothing`, `disableAnatomy` and collider and morph-gender switches). The UV set follows from the character through VaM's own fixed mapping, which the files don't record.

As built (T8-3): VaM names a character's UV set in `DAZCharacter.UVname` (seen: `UV: Base Female` on Lexi, `UV: Olympia` on Female 3, from the T2-5 mesh dumps). The plugin reports every character's into `characters.json`; a generated look records its UV set in its job file, sets a character only when its preset has a `geometry` storable without one, and otherwise relies on the plugin's warning. The reasoning is in section 10, As built (T8-3).

## 13. Open checks

| # | Question | When | Fallback |
| --- | --- | --- | --- |
| O1 | ~~Can the plugin read the mesh?~~ No longer blocking: UV data comes from `.dsf` files (4.1). The optional dump (T2-5) still needs plugin mesh access. | T2-5 | skip the dump |
| O2 | ~~How is the UV set recorded in presets and scenes?~~ Answered in T0-2: only as the character name, `geometry` → `character` (12.1). **Escalated:** which UV set each VaM character uses isn't in any file. Check in VaM: for each base character in the Character list, load a known Base Female texture set and see if it lines up; note the ones that don't (expected: a few, such as Olympia). The plugin mesh dump (T2-5) can confirm it per character. | T0-2, user check | user picks the UV set per look |
| O7 | Which genitalia mesh and UV layout does VaM use for the genitals tile? The user's `VAM Template for G2 Genitalia` PSD and the "GENS" vs "GENS HIGH RES" templates are the starting point. | T11-8 | genitals tile = converted torso tile (current stopgap) |
| O3 | ~~Texture slots per zone, path format, skin material storables~~ Answered in T0-2: `textures` → `<zone><Map>Url`, `skin` parameters, package path forms (12.1). **Escalated:** the path form for loose local files wasn't in the data. Check in VaM: save an appearance preset that uses a texture from `Custom/Atom/Person/Textures/` and see how the `textures` storable writes the path (expected `Custom/Atom/Person/Textures/...`); note whether it is relative to the VaM folder or to the preset's own folder. T8-2's user check covers it too. | T0-2, user check | — |
| O4 | Does VaM load 16-bit PNG correctly? | T8-2, user test (moved from T1-1: 16-bit output is a developer option in `vmtex resave --16` until then) | 8-bit output only |
| O5 | VaM normal map convention. **Closed (VM-232): green = −V (DirectX-style), now the default (`NormalDefaults.VaM`).** Measured on real VaM skin normal maps instead of in VaM: a real surface's slope field is curl-free, so the convention that makes the decoded slopes integrable is the right one. Two independent sets of VaM skin normal maps (torso, face, limbs each) all chose green = −V; the ratio of curl energy to divergence energy was 8× and 180× lower on the torso maps (4×/15× face, 4×/1.5× limbs). The method was checked on synthetic maps encoded both ways (it picks the right one with a ratio over 10⁴). The T1-3 dome maps (`o5-domes-*.png`) can still confirm it in VaM: the DirectX one should look raised. | T1-3, VM-232 | done |
| O6 | ~~ImageSharp license acceptable?~~ Answered in T0-1: no ImageSharp; WPF's built-in codecs (section 2). | — | — |

## 14. User gates

Some backlog items end with **"User gate"**. Claude Code stops there, lists the outputs to load in VaM and what to look for, and waits. Gate items:

- T11-8 (genitals tile in VaM)
- T11-9 (converted skins in VaM, including a real G8.1 skin and normal maps)
- T4-6 (eyebrows on three faces, including one with soft brows)
- T6-4 (neck seam and tone in VaM)
- T7-5 (cleanup on real maps)

## 15. Legacy skin converter (goal 4)

Converts skins made for older or newer DAZ figures into VaM's G2F layout. A Python prototype proved every route on real skins (`docs/phase2/converter-prototype/`). The V4, G3 and G8 results were checked in VaM: aligned, no visible seams.

### 15.1 Principle

The converter **never matches images against each other**. For every target texel it finds the point on the G2F mesh that texel belongs to, follows that point through meshes that carry both UV layouts, and reads the source texel at the same surface point. The source is sampled **once**, even when the route has two steps. Different tile splits, island shapes and seam positions between generations don't matter.

Where a source layout can't be expressed on the G2F mesh (a G2F polygon would straddle a source seam), the third-party UV kits use **geografts**: small replacement mesh patches cut along the source seams, carrying their own UVs. The converter treats a graft as extra mesh: wherever a graft hides G2F polygons, the correspondence comes from the graft.

### 15.2 Routes and required files

Paths are relative to the user's DAZ library (`data/...`), configured once in settings. The app scans the library, shows which routes are available, and names the missing product for each unavailable one. **These files are the user's licensed content: read them in place, never copy them into the repo or ship them.**

The app reads this table from a data file, `src/VarManager.Textures/Daz/daz-requirements.json` (T2-2). The app looks for the files first in its own drop-in folder, `VarManagerData\DAZ files\`, which it creates with one empty folder per required file and a README listing them (user decision, T2-2). The user copies their own files in once, so they survive app updates. The folder is on the user's machine only: never in git or in the exe. Then it looks in the DAZ library setting, if one is set. Each path there is matched as a case-insensitive suffix of the `.dsf` files found in the library, so a product is found whatever content folder it's installed in.

| Source | Route | Files needed | Product |
| --- | --- | --- | --- |
| G2F character UVs | same mesh | the UV set `.dsf` under `Genesis 2/Female/UV Sets/` | (the character) |
| Victoria 4 | same mesh, one hop | `Genesis 2/Female/UV Sets/DAZ 3D/Victoria 4/Victoria 4.dsf` | Victoria 4 for Genesis 2 Female (DAZ 16559) |
| Genesis 3, Genesis 8 | G3 kit on G2F, 5 grafts | `Genesis 2/Female/UV Sets/Cayman/Genesis 3 UVs/Genesis 3 Female.dsf`; `Cayman/Genesis 3 UVs/Geograft_{Head,Shldr_L,Shldr_R,Leg_L,Leg_R}/gg_*.dsf` and each graft's `UV Sets/Cayman/Base/Genesis 3 Female.dsf` | Genesis 3 UVs for Genesis 2 Female(s) (Cayman, DAZ 34371) |
| Genesis 8.1 | G8.1 → G8 on the G8 mesh, then the G3 route | `Genesis 8/Female/Genesis8Female.dsf`, `Genesis 8/Female/UV Sets/DAZ 3D/Base/Base Female.dsf`, `Genesis 8/Female 8_1/UV Sets/DAZ 3D/Base/Base 8.1 Female.dsf` | G8 and G8.1 Starter Essentials (free) + the G3 kit |
| Genesis 9 | G9 kit on G8 (1 graft), then the G3 route | G8 files above; `Genesis 8/Female/UV Sets/Cayman/Genesis 9 UVs for Genesis 8/Genesis 9.dsf`; `Cayman/Genesis 9 UVs for Genesis 8/Genesis 9 UVs - Geografts/Geograft_G8F_BASE_1144.dsf` with its `UV Sets/Cayman/Base/default.dsf` (G8 layout) and `Genesis 9.dsf` | Genesis 9 UVs for Genesis 8 and 8.1 Female (Cayman, DAZ 91834) + the G3 kit |

Facts verified on the user's files:

- G3 and G8 share one base UV layout.
- The G8.1 figure (`Genesis8_1Female.dsf`) is the G8 mesh: same 16,556 vertices, same polygon order, identical positions. Only the UV layout and material groups differ.
- Graft vertices lie on the base surface: projection distance p99 < 0.03 cm.

### 15.3 DSF format (what the reader must handle)

- Files are JSON, sometimes gzip-compressed. Detect by trying gzip first.
- `geometry_library[0]`:
  - `vertices.values`: [x, y, z] in cm
  - `polylist.values`: `[polygon_group, material_group, v0, v1, v2(, v3)]`, triangles and quads
  - `polygon_material_groups.values`: names
  - `default_uv_set`
- `uv_set_library[0]`:
  - `uvs.values`: [u, v] list
  - `polygon_vertex_indices`: `[poly, vertex, uv_index]` overrides for seam-split corners; every other corner uses uv index = vertex index
  - UDIM tiles are encoded as integer offsets in u (G8: skin tiles 0–4; G8 Base Female uses tiles up to 6 for the other surfaces)
- A graft geometry also has `graft.vertex_count` and `graft.poly_count` (the target figure's counts, used for validation), `graft.vertex_pairs` (graft vertex → figure vertex) and `graft.hidden_polys` (figure polygons the graft replaces).
- Quads triangulate as (0,1,2) and (0,2,3).

### 15.4 Correspondence

**Hop A, G2F texel → source layout** (all routes):

1. Per VaM tile, rasterize the G2F `Base Female` UV triangles. Each texel gets a G2F polygon and barycentric coordinates.
2. **Polygon not hidden by a graft:** interpolate the polygon's source-layout UVs with those barycentrics. The source tile comes from the tile tables (15.5).
3. **Polygon hidden by a graft:** interpolate the 3D position on the G2F mesh, find the closest point on the graft triangles, and interpolate the graft's source UVs there. The source tile comes from the graft's material group. The prototype found candidates from the 8 nearest graft triangle centroids, then did a plane projection with clamped barycentrics; a BVH is fine too.

**Hop B, G8 layout → G8.1 or G9 layout** (on the G8 mesh):

1. Build an inverse lookup per G8 UDIM tile: an image at 4096 storing the id of the G8 triangle that covers each texel, dilated 3 px so edge queries still find a triangle.
2. Exclude G8 polygons hidden by the G9 graft. Add the graft's triangles using its `default` UV set, which is already in G8 layout, so no projection is needed.
3. For each Hop-A result in G8 layout, look up the triangle, compute **exact** barycentrics from the triangle's G8 UVs, and interpolate its G8.1 or G9 UVs. The target tile comes from the UDIM offset (G8.1) or the tile table (G9).
4. Hop A for these routes is the G3 route. Its source tiles map to G8 UDIM tiles as head 0, body 1, legs 2, arms 3.

**Caching.** A route's correspondence (per target tile: source tile id plus float32 u, v per texel) depends only on the route and the output resolution. Compute it once, cache it in app data, and reuse it for every skin on that route. Batch conversion then only samples.

### 15.5 Tile tables (verified, do not auto-detect)

The tables live in `src/VarManager.Textures/Converter/tile-tables.json` (T11-1); a test compares them with this section. Never decide a surface's source tile from image content. The prototype tried and failed: a skin with a pale background fill sent the Neck surface to the wrong map.

**V4 source** (FACE, TORSO, LIMBS maps): the same grouping as the VaM target table in 4.1.

**G2F character UV sets** (face, torso, limbs maps), *assumed, not verified*: the same grouping as the VaM target table in 4.1, since the set is on the G2F mesh. T11-5's source assignment confirms it per UV set; a set that splits its maps differently needs its own table here.

**G3 kit on G2F** (head, body, arms, legs maps):

| Source map | G2F material groups | Graft material groups |
| --- | --- | --- |
| head | Face, Lips, Nostrils, Ears | Face |
| body | Head, Neck, Torso, Nipples, Hips | Torso |
| arms | Shoulders, Forearms, Hands, Fingernails | Arms |
| legs | Legs, Feet, Toenails | Legs |

**G8 base UDIM:** 1001 head (Face, Lips, Ears, EyeSocket), 1002 torso, 1003 legs (+ toenails), 1004 arms (+ fingernails).

**G8.1 base UDIM:** 1001 face, 1002 head (scalp and back of head, new in 8.1), 1003 body, 1004 legs, 1005 arms. 1006 is the mouth and 1007 the eyes, both ignored.

**G9 kit on G8** (head, body, arms, legs maps):

| Source map | G8 material groups | Graft material groups |
| --- | --- | --- |
| head | Face, Lips, Ears, EyeSocket | Head |
| body | Torso | Body |
| arms | Arms, Fingernails | Arms |
| legs | Legs, Toenails | — |

The graft's `Mouth Cavity` group is ignored.

### 15.6 Source map assignment

1. If the user gives a DAZ material preset (`.duf`), read the image path per surface and channel from it.
2. Otherwise use filename heuristics: `Head`/`Face`, `Body`/`Torso`, `Arms`, `Legs`, `Limbs`, and UDIM suffixes `_1001`–`_1005`.
3. The user confirms the assignment (CLI flags first, then UI) before converting. A wrong assignment is obvious in the review sheet, but it's cheaper to confirm first.

As built (T11-10, `ConvertVariants`, job `convert` parameter `variants`, Convert tab): where several images fit one map and type, the Convert tab's source row is a picker of the files (small thumbnails) plus "Convert all". A picked file goes to the assigner as an override (`SourceMapOverride`), so the job reads it like any confirmed file. "Convert all" converts once per file: the job lists every candidate as an input and `variants` names, per input, the sets that read it (empty: every set; for example `,,Pale,Tan` for a shared torso and limbs and two face images). Each set is converted on its own (its images read again, because padding works in place) and written as `<name>_<suffix>_...` with its own review sheets and report; the sets share one correspondence cache, so the extra sets only sample. The suffix is where the file names differ, cut at word boundaries (`Face_Pale`, `Face_Tan` give `Pale`, `Tan`), cleaned to letters, digits, `-` and `_`, at most 24 characters; when a name has nothing of its own or two come out the same, the sets are numbered 1, 2, .... Several "Convert all" slots pair by suffix when their suffixes, taken from the names, match (the face and torso `Pale` together; numbered suffixes never pair, since 1 and 2 say nothing about which files go together); otherwise every combination is made, suffixes joined with `_`, at most 8 sets, more is a problem the user narrows down by picking. Specular, gloss and roughness need an image for every converted map, so a "convert all" (or any pick) of one of those types that some converted map lacks is left out with a note, on the tab and in vmtex, and Run never fails on it. A job without `variants` converts exactly as before. `vmtex convert --map <map>[:<type>]=*` does the same from the command line. The tab keeps the user's choices while the app runs, keyed by the map, type and candidate files, so the same folder shows the last choice again and a changed set of candidates asks again.

As built (T11-10, partial skins): a route map without a diffuse image no longer blocks (assignment issue `MapNotConverted`, a note); only a skin with no diffuse image for any map does (`MissingDiffuse`). The converter leaves out every tile that reads a missing map: first by the tile table (the maps of the tile's figure groups, `SkinConverter.TilesFor`), then by the tile's correspondence (a graft or UDIM texel reading a missing map); the report lists the tiles left out and why, and a run that can convert no tile fails. Specular, gloss and roughness must then be complete only over the maps that have a diffuse image. The Convert tab shows which tiles a partial skin converts; a look made from the outputs carries only the converted zones' maps (the look job sets only the slots it is given).

### 15.7 Map types

- **Diffuse:** bicubic sampling.
- **Specular, gloss, roughness:** the same mapping, single channel, linear data.
- **Normal maps:** remap the vectors, then rotate each tangent-space normal's XY by the in-plane angle between the source and target UV frames at that surface point (frame maps from 4.2, built for both layouts), then renormalize.
- **Bump/height maps** (V4 and G3-era skins): remap as height, then convert to a normal map in the target layout with the slope tools (5.2), with a strength slider.
- Translucency, SSS and makeup layers are out of scope for v1.

As built (T11-6, `SkinConverter`, `FrameTransform`, `MapSampler`, job `convert` parameters `types`, `bumpStrength`, `normalConvention`, `outputNormalConvention`, `rotateNormals`):

- Every map of a tile goes through the one correspondence of that tile (texture rule 6), with the same source padding (15.8 step 1) and output padding. Inputs are typed per map (`types`, or `--map <map>:<type>=<file>`); diffuse is required for every map. Specular, gloss and roughness are written `_S`, `_G`, `_R`: one channel when every source is grey, else RGB; a scalar type must be given for every map or for none. Normal and bump may be partial: the maps without one read as flat, with a warning.
- **Frames:** the per-texel turn is built from the correspondence itself, not from separate frame maps: the target-to-source UV Jacobian (T11-6a: solved per texel by the builder within the texel's own target, source and graft triangles, composed through hop B's triangle on the G8.1 and G9 routes, and kept in the correspondence cache, format 3; this changed the normal-map turn on every route, G8.1 and G9 included; otherwise finite differences over neighbouring texels of the same map and graft; a neighbour more than 8 texels of the source image away is across a source seam and never used; at a smaller seam the shorter one-sided difference, averaged when both sides agree within 0.25; with one usable axis the other is it turned a quarter, mirrored when the nearest texel along it with both axes is) together with the target figure's 3D triangle frames gives the source surface's dP/du and dP/dv, and the renderer's frame (T = +U in the face plane, B = ±N × T by handedness) on both sides. The turn is stored as cos, sin and a mirror sign (x' = c·x + s·y, y' = sign·(c·y − s·x)); texels with no usable neighbours take a neighbour's turn (8 passes) or stay unturned. The job report gives, per tile, the share of texels turned more than 10°, mirrored, filled and unturned. `rotateNormals = false` is the unturned control.
- **Normal maps** are read bicubic in RGB, decoded in the source convention, turned, re-encoded in the output convention (unit vectors). The output defaults to VaM's, `directx` (green = −V, O5). DAZ skins come either way, so the source convention is `normalConvention`: `auto` (default) reads it from the maps with two measures that must agree (`NormalConventionDetector`; slopes of a real surface are a gradient): a curl vote, where each texel whose two readings differ clearly votes for the curl-free one (at least 1000 votes and a 65 % majority), and O5's curl-energy ratio, curl over divergence energy per reading (the winner at least 1.3× lower). Both are pooled over the skin's normal maps. When they disagree or either is weak the maps are read as VaM's `directx` and the report calls the convention UNCERTAIN; it lists both measures per map and pooled; `opengl` or `directx` set it.
- **Bump/height maps:** on hop A routes (T11-6a) the relief is measured on the source surface: each source texel's 3D point (the source islands keep their triangles' 3D corners; a texel inside two triangles, where the layout overlaps itself, has none, and a read within 2 texels of one takes the UV way below), the height's gradient in world space fitted by least squares to the texel's 8 island neighbours in its triangle's tangent plane (damped where the neighbours span it poorly), padded, read bicubically at the texel's source UV and taken into the target's tangent frame. No derivative of the correspondence is involved, so a fold can't make a speck. On hop B routes the height (mean of the colour channels) is differentiated in each source map's own layout, only between texels of the same UV island (triangles joined through shared UV indices, so two islands that merely touch in the layout stay apart), one-sided at an island edge, never into padding; the gradient is then padded and read bicubic at the correspondence's source UV. The surface gradient solves it against the source's u and v axes on the surface (the target's 3D frame through the inverse of the correspondence's derivative). Where those axes are ill-conditioned (smaller singular value under 0.15 of the larger: a collapsed or sheared source layout) the solve is damped (Tikhonov, τ = 0.25 · 0.15² · λ₁), so nothing is amplified; with no usable axes at the texel (no derivative within 8 source texels) a well-conditioned neighbour's within 3 texels, else the resampled height differenced in the target layout. `bumpStrength` is the height in mm of a full 0 → 1 bump step (default 1, 0 < s ≤ 100). When a tile has both a normal and a bump map, the slopes add into one `_N` map.
- Measured (T11-6 relief test, 2048 px, analytic relief drawn on the source figure; texels that read where the source layout overlaps itself are left out, as no image can hold a 3D relief there): per texel, turned normal maps differ from the reference by a mean of 0.04–0.10° (p99 0.6–1.4°), bump-converted ones by 0.03–0.09° (p99 0.5–1.1°, no texel over 30°; T11-6a: before the bump path measured the relief on the source surface, up to 12 texels per tile were, in small clusters where the correspondence's derivative folds, changing abruptly between neighbouring texels), the unturned control by 1.1–3.1°. Across source seams, graft borders and the seam table, both stay within a mean of 1.4° and a p99 of 12.5°, against the control's 16–19°. A displacement map converted as bump lands on the diffuse features (cross-correlation peak offset 0).

### 15.8 Sampling, padding, coverage

1. Pad each source map inside its own islands before sampling: rasterize the source-layout triangles of that map, then push-pull fill everything outside them. Otherwise gutter colour bleeds in at source seams.
2. Sample with bicubic filtering, once per texel, from the composed correspondence.
3. Pad the output islands (4.2 edge padding).
4. Report target texels that found no source (the prototype had about 45 of 30 million on the G9 route). Fill them by padding; flag the job if there are more than 0.01%.
5. Output resolution: default 4096, 8192 optional. Warn when the source is much smaller (V4 skins are often 2000 px).

As built (T11-4): the source island mask is the map's source-layout triangles rasterized at the image size and grown by one texel, as in the prototype. Push-pull runs its pyramid down to 1 × 1, so a texel far from any island never fills with black (the prototype stopped when one side reached 1). Bicubic is Keys' cubic with a = −0.75 and mirrored edges, without OpenCV's 1/32-texel rounding. The output is edge-padded (4.2), then the rest of the gutter is push-pull filled. A source map in a UDIM tile (G8.1) is read with its tile offset removed. `vmtex convert` prints the assignment (15.6) and runs only with `--confirm`; the job file holds the confirmed files, the route, the DAZ folders and the cache folder (correspondences, UV maps and source islands, all keyed by the .dsf files' path, size and time).

### 15.9 Known gaps

- **G9 fingernails.** G9 paints its nails onto the fingertip skin, while G8 and G2F have separate nail polygons, which land in an empty area of the G9 arms map and come out soft. Fix: fill the target nail islands with the fill engine, toned from the source fingertip nail area. That's T11-7.

  *As built (T11-7, `NailFix`, job `convert` parameters `nailFix`, default true on g9 only, and `nailSmoothing`):* everything comes from the UV data at run time, never from image content or values in the code. The nail islands are the target tile's `Fingernails` islands. Each nail's fold ring is the `Hands` texels within 0.2 cm of the nail's triangles on the G2F mesh; through the route's correspondence the ring traces the edge of the source's fingertip nail area (the part of the source fingertip that the G2F nail covers; it lies outside the route's source islands, so it is saved before the source padding and read only for the nails). Each nail rim texel takes the source UV of the nearest fold texels (inverse-distance mean of 8), smoothed along the rim (Gaussian, σ 12 texels at 4096, so the tone doesn't crease where the rim turns a corner), and the fill engine's membrane (`HarmonicFill`) fills the UVs inside the rim, so the island maps onto the nail area without folds; cracks between the island's triangles count as inside. Every map of the tile is read there (texture rule 6), each nail is smoothed on its own with a masked Gaussian (σ 16 texels at 4096, the normal map as slopes), and the gutter within the pad width of the nails is padded again (4.2 edge padding; the normal map as slopes), then blended into the old gutter out to twice the pad width, so there's no step. Every other texel is bit-identical to the conversion without the fix. The source's nail area is about four times smaller than G2F's nails (G9 sample: about 50 source texels across a 200-texel nail at 4096), and on the G9 sample it holds no painted nail, only the skin's own padding streaks, which the smoothing removes; the PatchMatch detail fill is not used, since the only donors (hand skin) are about five times coarser than the nails and would paint pores onto them. Measured on the G9 sample at 2048: the mean luminance step inside the nails falls from 0.93 to 0.08 levels (test `G9_nails_are_filled_from_the_fingertip_and_nothing_else_changes`).
- **Genitals tile.** Needs O7. Then build it as the converted torso layout, plus the genital islands mapped through the kits' genitalia UV sets:
  - V4 kit: `Genesis 2/Female Genitalia/UV Sets/DAZ 3D/Victoria 4/`
  - G3 kit: `Genesis 2/Female Genitalia/UV Sets/Cayman/Genesis 3 UVs/`
  - G9 kit: `Genesis 8/Female Genitalia/UV Sets/Cayman/...`
  - G8 and G9 skins often ship their own genitals map (for example `G9River_Gens_D`)
- **G9 eyebrows.** Many G9 skins put brows on separate attachments, so they come out browless. The brow tools (section 9) can add relief, and optionally a painted strand layer.
- **Eyes, mouth, lashes:** out of scope for v1.

### 15.10 Checks

- **Review sheet per conversion:** full tiles with gutters darkened, plus crops of the graft areas (neck/jaw, both shoulders, both thighs), the face, and the hands with nails.
- **Self-test (no real skin needed):** remap any G8 skin into the G8.1 layout (same mesh), convert that through the G8.1 route, and compare it with the direct G8 route. Prototype result: mean ΔE 0.09 face, 0.03 torso, 0.02 limbs; no texel over ΔE 5. The port must match that within mean ΔE 0.2.

  *Note, T11-4 as run (the check above is unchanged):* the remapped G8.1 maps were made at the G8 maps' own 4096 and converted at 2048: mean ΔE face 0.028, torso 0.004, limbs 0.001. With the G8.1 maps made at 2048 the result is face 0.427, torso 0.392, limbs 0.412. A control proves that gap is the second resampling of the skin, not hop B: the G8 skin redrawn into its own, unchanged G8 layout at 2048 and run through the g3 route gives face 0.497, torso 0.423, limbs 0.412 against the same direct route (test `Self_test_gap_with_2048_maps_is_the_second_resampling_alone`).
- **Prototype parity:** for the sample skins, C# output vs prototype output, mean ΔE < 0.5 per tile.
- **Graft projection:** p99 distance < 0.05 cm, else fail the route with a clear message (wrong or modified kit files).
- **Performance:** the prototype takes about 60 s per skin at 4096 in Python. Target for the C# version: under 15 s per skin with a cached correspondence.

## 16. Skin Builder (epic T13)

Spec and backlog: `docs/phase2/CONVERT-EXTRAS-AND-SKIN-BUILDER.md` Part D. The skin preset format is in its section 1.

### 16.1 Skin preset model (T13-1)

As built (T13-1): `VarManager.Core/SkinPresets` (desktop only; nothing in `Shared`).

- **`VamJsonDocument`** keeps a JSON file's text exactly as read and records where each value sits. It parses leniently (UTF-8 BOM, `//` and `/* */` comments, trailing commas, single-quoted strings, bare tokens) and never converts a value: VaM's strings (`"0.8"`, `"true"`) stay strings, a bare token stays as written. An edit replaces only the edited value's characters; a new member goes after the object's last member, and a new array item after the last item, indented like them and written the way VaM writes JSON (three-space indents, `"key" : value`, `", \n"` between members). A removed member takes its separator with it. Each edit returns a new document parsed from the new text. New text uses the file's line breaks (CRLF in a CRLF file, else LF). Text nested deeper than 256 levels is a format error, never a stack overflow; `SkinPreset.Load` refuses a preset over 16 MB.
- **`SkinPreset`** gives typed access on top: `Character` (`geometry.character`), `SetUnlistedParamsToDefault`, the skin colours as h/s/v (`HsvColor`), the numeric sliders (`GetSkinNumber`/`SetSkinNumber`, written with the shortest invariant float text), `Face` and `Nails`, the 24 slot URLs (`GetTextureUrl(region, map)`, `faceDiffuseUrl` … `genitalsDecalUrl`; `""` is an empty slot, as VaM writes it) and the five `autoBlendGenital*` fields; `GetField`/`SetField`/`RemoveField` reach any other field. The skin storable is `skin`, or, when there is none, the first storable with a `Skin Color` (one built-in character's preset names it after the character). A missing storable is added on the first set. Storable ids match case-insensitively, field names exactly (as VaM does); a repeated field name reads and edits the last one, the one VaM keeps.
- **Reading:** `SkinPreset.Load` takes a plain file or a file inside a package (`C:\…\Creator.Package.1.var:/Custom/…`, or `Creator.Package.1:/Custom/…` looked up in a packages folder) through Phase 1's `PackageEntryReader`. `SkinPreset.Create(character)` starts a new preset. `Save` writes a temp file and moves it into place; it writes wherever it is told, so callers keep texture rule 2 (outputs under the output roots, into VaM only through the pending changes queue).
- **Lossless means byte-identical:** reading and writing an unchanged preset gives the same bytes (BOM, line endings, spacing, member order, unknown storables such as `teeth`, `tongue`, `mouth`). Editing one field changes only that field's value text; setting it back gives the original bytes. Checked on the 12 skin presets in the user's test install: all 12 byte-identical, and each one also comes out identical when its parsed tree is written fresh in VaM's format, so the parse keeps every token (test `SkinPresetInstallTests`, run with `VM_VAM_ROOT` set to a VaM folder; skipped without it; read-only).

### 16.2 Slider ranges (T13-1, blocked on samples)

`SkinSliderRanges.FromPresets(min, max, defaults)` makes a range for every numeric field (string or bare token that reads as a number) listed in both a preset saved in VaM with every slider at its minimum and one with every slider at its maximum, keyed by storable and field; the defaults preset, when there is one, gives each default. Colours and choices are pickers and get no range. Nothing is hardcoded. `SkinSliderRanges.Import(folder)` reads the samples folder (`samples\skin-presets\`): `.vap` files whose names contain `min`, `max` and, optionally, `default`, exactly one of each. `SkinSliderRangeStore` keeps the result in `VarManagerData\skinsliderranges.json` (schema version 1, `DataFile` save and load; rebuildable from the sample presets, so backups leave it out). **Blocked:** the sample presets aren't there yet, so the real import is untested (test `SkinSliderRangesSampleTests` skips until they are) and nothing calls the import yet; T13-4 loads the file at start and offers the import.
