# Phase 2 handover: Texture Studio

## Files

- `docs/phase2/SPEC.md`: what to build and how, with algorithms and defaults
- `docs/phase2/BACKLOG.md`: 12 epics (T0–T11), 51 items with acceptance criteria
- `docs/phase2/CLAUDE-additions.md`: hard rules for texture and DAZ-file work, merged into `CLAUDE.md` by item T0-1
- `docs/phase2/converter-prototype/`: the working Python prototype of the legacy skin converter (reference for T11)
- `docs/phase2/CHANGES.md`: what changed since the first Phase 2 pack
- `jira-import-phase2.csv`: the backlog for Jira project VM. Same column mapping as the Phase 1 import; labels `phase2`, `texture-studio`, `user-gate`.

## What Phase 2 delivers

1. **Body swap that keeps the face:** tone match to the original skin, plus a seamless neck.
2. **Cleanup:** blemishes, scars and pubic hair removed across diffuse, normal, specular and gloss maps.
3. **Normal-map tools:** blemish and hair removal, plus new eyebrow relief generated from the diffuse.
4. **Legacy skin converter:** V4, G3, G8, G8.1, G9 and G2F character UV skins converted to VaM's G2F layout. Proven by the prototype; V4, G3 and G8 checked in VaM.

## Setup

1. Unzip into the repo root and commit. If you unzipped the first Phase 2 pack, this one replaces it.
2. Add `samples/` and `out/` to `.gitignore` if they aren't already.
3. Samples are already in place (`CLAUDE-additions.md`, "Samples").
4. Note your DAZ library path; Claude Code asks for it in T2-2.
5. Optional: import `jira-import-phase2.csv` into project VM (Settings → System → External system import → CSV, same column mapping as before). If you imported the first Phase 2 CSV, delete those issues first or use `CHANGES.md` to update them.

## First prompt for Claude Code

> Phase 1 is done. Read docs/phase2/README.md, docs/phase2/CHANGES.md, docs/phase2/SPEC.md, docs/phase2/BACKLOG.md, docs/phase2/CLAUDE-additions.md and docs/phase2/converter-prototype/README.md. Then do T0-1: merge the additions into CLAUDE.md and fill in SPEC section 12 from the real Phase 1 code. Stop and list any conflicts between the spec and Phase 1 before starting T0-2.

After that:

> Next item.

## Where you'll be asked to test in VaM

- **T11-8:** the genitals tile.
- **T11-9:** converted skins: a real G8.1 skin, the G9 sample, normal maps.
- **T4-6:** eyebrows on three faces.
- **T6-4:** body swap (tone match + neck seam).
- **T7-5:** cleanup.

Everything between those is checked by Claude Code itself through the review sheets in `out/review/`.
