# Converter prototype (reference only)

Python prototype of the legacy skin converter (SPEC section 15). It proved every route on real skins on 2026-12-07; V4, G3 and G8 results were checked in VaM. **Port the logic to C# (T11); don't ship or call this code.** Paths inside the scripts point at the machine where the prototype ran. Read them as "where each file comes from" (SPEC 15.2 has the library-relative paths).

| File | What it does |
| --- | --- |
| `dsf.py` | Loads a `.dsf` (JSON, optionally gzip) |
| `uvset.py` | Mesh and UV set loading, with per-corner UV overrides |
| `convert.py` | Hop A: G2F target tiles → V4 or G3/G8 layout, including graft projection; sampling and push-pull padding. `python convert.py v4\|g3 <out> <res> <maps...>` |
| `convert_lib.py` | Shared helpers: triangulation, barycentric rasterizer, push-pull padding |
| `chain_g8.py` | Hop B: G8 layout → G9 (default) or G8.1 (`MODE=g81`) on the G8 mesh, composed with Hop A results (`<tile>_suv.npy` written by `convert.py`) |
| `make_g81.py` | Self-test helper: remaps a G8 skin into the G8.1 layout |

Lessons from the prototype that the port must keep:

1. **Explicit tile tables** (SPEC 15.5). The first version guessed a surface's source map from image content and got the Neck wrong on a skin with a pale background fill.
2. **Pad source maps inside their own islands before sampling.** Otherwise gutter colour bleeds in at source seams.
3. **Hop B needs exact barycentrics from the triangle,** not interpolated values from the lookup image. The lookup image only picks the triangle.
4. **The G9 graft's `default` UV set is already in G8 layout,** so Hop B needs no projection.

Prototype results (2048 px, mean ΔE of the G8.1 self-test): face 0.09, torso 0.03, limbs 0.02.
