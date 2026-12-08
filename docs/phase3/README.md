# Phase 3: conversions between VaM and DAZ (outline)

Not started. Phase 3 starts after Phase 2's T11 converter is done and O7 (which genital UV VaM uses, T11-8) is answered. Each epic below is an outline with one first prototype item; break it down into items after that prototype, the way the P epic was broken down after M4.

Order: M1 prototype (M1-1, M1-2) → T12 → M2.

| Epic | Jira | First item |
| --- | --- | --- |
| M1 Morph Studio: Genesis characters to G2F | VM-201 | M1-1 joint-centre check (VM-209), M1-2 one G8 character (VM-210) |
| M2 Morph Studio: VaM G2F characters to G8.1 and G9 | VM-202 | M2-1 one VaM character to G9, body only (VM-211) |
| T12 Texture Studio: VaM G2F skins to G8.1 and G9 | VM-203 | T12-1 one VaM skin (VM-212) |

## M1 Morph Studio: Genesis characters to G2F

Convert DAZ characters (V4, G3, G8, G8.1, G9) to VaM-compatible G2F morphs with adjusted rigging. Design from the chat of 2026-12-07:

- **Export:** the character from DAZ at base resolution, no subdivision, posed to G2F's zero pose with a generated pose preset per generation (collars and shoulders, thighs, hands and fingers, feet, a little spine and neck). DAZ evaluates its own morphs, including encrypted products, so the tool never reads DAZ formulas.
- **Correspondence:** each G2F vertex maps to the source mesh through the same UV routes as the T11 skin converter (V4 UV set, Cayman kits), grafts included.
- **Transfer:** once per generation, a "base on G2F" morph, checked by eye. Per character, the difference from its own base, transferred relative to each bone (blended by skin weights near joints), so the T-pose / A-pose difference doesn't distort arms, shoulders, legs and hands. Areas the kits don't cover (inner mouth, eye sockets, nostrils) are filled smoothly from the surroundings.
- **Rigging:** recompute G2F's joint centres from the new shape, from the vertex rings around each joint (like DAZ's Adjust Rigging to Shape). Most important: eyes, jaw, shoulders, hips, spine and neck lengths.
- **HD detail:** baked into a normal map with the Phase 2 normal tools.

Risks: unverified whether VaM morphs accept joint-centre changes (M1-1); eyelids, lips, nostrils and ears are most sensitive; custom expressions don't carry over; male figures need the male kits; extreme proportions may crease with VaM's own correctives.

#### M1-1 Verify in VaM: joint-centre changes in morphs — **USER GATE**

Acceptance criteria:
- [ ] A test morph that moves one joint loads in VaM, and the joint is seen to move (user check)
- [ ] Decision recorded in a Phase 3 spec

#### M1-2 Prototype: one G8 character to G2F — **USER GATE**

The user exports one distinctive G8 character with the generated pose preset, plus front and side screenshots.

Acceptance criteria:
- [ ] The face is recognisable next to the DAZ screenshots (user check)
- [ ] Raised arms in VaM show no collapsed armpits or shoulder creases
- [ ] Findings and the breakdown of M1 recorded

## M2 Morph Studio: VaM G2F characters to G8.1 and G9

The M1 correspondence in reverse. DAZ re-fits its own skeleton to a new shape, so rigging should be simpler than in M1.

Roadblocks:
- Getting the finished shape out of VaM needs a plugin mesh dump (close to T2-5, which stops being optional).
- The shape comes out in G2F's T-pose and must go onto an A-pose figure. Whether DAZ can undo that on import is unverified.
- Genitals: in VaM they are part of the G2F setup; in G8.1 and G9 they come from a separate geograft product that may not be installed, and different grafts don't match each other. First version: body only, genitals skipped and reported.

#### M2-1 Prototype: one VaM character to G9, body only — **USER GATE**

After M1-2.

Acceptance criteria:
- [ ] The shape loads on G9 in DAZ and is recognisable (user check)
- [ ] Whether DAZ can undo the T-pose to A-pose difference on import is answered
- [ ] Findings and the breakdown of M2 recorded, including the genital geograft approach

## T12 Texture Studio: VaM G2F skins to G8.1 and G9

The T11 converter in reverse, through the same kits.

Roadblocks: VaM's three body maps spread over more, larger G9 tiles, so the result is softer; parts G2F doesn't cover need filling (the G9 nails, as in T11-7); the genitals tile needs a genital geograft UV on the target and the O7 answer.

#### T12-1 Prototype: one VaM skin to G8.1 and G9 — **USER GATE**

After T11.

Acceptance criteria:
- [ ] Converted maps line up on G8.1 and G9 in DAZ (user check)
- [ ] A coverage report lists the target areas G2F doesn't cover
- [ ] Findings and the breakdown of T12 recorded, including nails and the genitals tile
