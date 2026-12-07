# Changes since the first Phase 2 pack (2026-12-07, afternoon)

## New: legacy skin converter (goal 4, SPEC section 15, epic T11)

- Converts V4, G3, G8, G8.1, G9 and G2F character UV skins to VaM's G2F layout through mesh correspondence and the user's DAZ UV kits.
- A Python prototype proved all routes the same evening. V4, G3 and G8 results were checked in VaM. G8.1 passed a round-trip self-test (mean ΔE ≤ 0.09). The scripts are in `docs/phase2/converter-prototype/`.
- Epic T11 (9 items) comes right after T2 in the work order.

## Changed: UV data source

- G2F mesh and UV data now come from DAZ `.dsf` files in the user's library (SPEC 4.1). DAZ's vertex order is confirmed to match VaM's.
- The plugin mesh dump is no longer a gate. It's optional verification (T2-5, low priority).
- T2 items rewritten: T2-1 DSF reader, T2-2 DAZ library settings and scan, T2-3 rasterized UV maps, T2-4 seam table and region masks, T2-5 optional mesh dump. The old T2-1b (OBJ fallback) is gone.
- Open check O1 is no longer blocking. New open check O7: which genital UV VaM uses.

## Other changes

- T10-2 (UV set remap) removed: covered by T11 (G2F character UV sets are a same-mesh route).
- T9-1: the Texture Studio screen gets a fourth tab, Convert.
- Tone match (SPEC 6): sets on a different UV set are converted first instead of rejected.
- CLAUDE additions: DAZ content rules (never commit `.dsf`, kits or skins; never embed derived UV data in source) and the actual samples layout.
- User gates: T2-1 removed; T11-8 and T11-9 added.

## Jira

If the first CSV was imported:

- **Delete:** T2-1b and T10-2.
- **Replace** the T2 stories with the new T2-1 to T2-5.
- **Create:** epic T11 with its 9 stories.
- **Update** T9-1's description.

Otherwise import the new `jira-import-phase2.csv`.
