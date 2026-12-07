# CLAUDE.md additions for Phase 2 (merge in T0-1)

## Current phase

Phase 2: Texture Studio. Spec: `docs/phase2/SPEC.md`. Backlog: `docs/phase2/BACKLOG.md`. Work order: T0 → T1 → T2 → T11 → T3 → T4 → T5 → T6 → T7 → T8 → T9 → T10. Park T11 items whose dependencies come later (T11-6 to T11-9) and return to them. Phase 1 is complete; change Phase 1 code only where a Phase 2 item needs an integration point, and say so in the PR.

## Texture hard rules

1. **Never modify source textures, `.var` files or DAZ library files.** Read textures through the Phase 1 package reader or from plain files. Never write into an input folder or the DAZ library.
2. **Outputs only under the configured output roots:** `out/` during development, and `<VaM>/Custom/Atom/Person/Textures/VarManager/...` for generated looks. File names carry a content hash; never reuse a name.
3. **Precision:** process in float32. Texels outside an edit mask are copied bit-identical from the source. Output is lossless PNG, 8-bit unless the job asks for 16-bit.
4. **Every edit re-pads UV islands** before writing.
5. **Every algorithm is reachable from `vmtex` and fully described by `job.json`.** Same job file, same seed → byte-identical output.
6. **Edit all maps of a tile together.** When a fill touches diffuse, it also runs on normal, specular and gloss maps if present, with one shared correspondence.
7. **No textures and no DAZ content in git.** `samples/` and `out/` are git-ignored. DAZ `.dsf` files, UV kits and skins are the user's licensed content. Read them from the user's DAZ library or `samples/`, never copy them into the repo, and never embed values derived from them (UV tables, vertex lists) in source code. Derived caches go to app data. Tests use procedural fixtures, and tests that need DAZ files skip cleanly when the files are absent.
8. **No GPU and no ML dependencies** before T10. Use `Span<T>`, `Parallel.For` and plain arrays.
9. **Plugin code** (the optional mesh dump) follows the existing Shared/plugin constraints.
10. **Tile tables are data.** The converter's surface-to-map tables (SPEC 15.5) live in a data file. Never infer them from image content.

## Visual review

Unit tests can't tell whether skin looks right. For every algorithm item:

- Run it on the real maps in `samples/` and write review sheets to `out/review/<item-id>/`.
- Open the sheets and look at them before calling the item done. In the PR or summary, name the sheets you checked and what you saw.
- Parameter defaults are starting points. If a sheet looks wrong, tune and say what changed.
- Items marked **USER GATE**: stop after producing the outputs, list exactly what to load in VaM and what to look for, and wait.

## Samples (already on the user's machine)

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
