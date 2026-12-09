# Changes since the first handover

The first handover had CLAUDE.md, README.md, docs/SPEC.md, docs/BACKLOG.md and jira-import.csv. This update adds the desktop UI design and the rules that came out of it. Read this file once, then follow the docs as usual.

## New files

- `docs/UI.md`: window layout, library grid and list, selection, the pending changes queue, inbox bulk actions, theme, remembered UI state.
- `docs/ui/*.png`: six mockup screenshots, linked from UI.md.
- `docs/CHANGES.md`: this file.

## Rule changes (CLAUDE.md)

- **Hard rule 4:** every file action goes through the pending changes queue. Features stage entries; nothing touches the disk until the user presses Apply. Only Var Manager's own data (tags, favorites, ratings, overrides) changes immediately.
- **Hard rule 1:** re-uploads (same filename, different SHA-256) are archived under `<archive>\<Creator>\_reuploads\<yyyy-MM-dd>\`, never overwriting. Identical files are never stored twice.
- **Data files:** new `pending.json` holds the queue so it survives a restart.
- **Tech stack:** WPF's built-in Fluent theme following Windows light/dark (`ThemeMode="System"`); no third-party theme or control libraries.

## Backlog changes (docs/BACKLOG.md)

Items now follow list order, not number order: new items keep their own numbers.

| Item | Change |
| --- | --- |
| D0-6 App shell and theme | **New**, right after D0-1 |
| D0-7 Pending changes queue (core) | **New**, after D0-4 |
| D2-4 Scan on start and Refresh | Progress and Refresh now live in the status bar |
| D2-6 Status bar | **New** |
| D3-1 Library list mode | Renamed; checkbox selection built as a reusable component |
| D3-5 Thumbnail extraction and cache | **New** (moved forward from D6-2) |
| D3-6 Grid mode, view toggle and tile size | **New** (replaces D6-3) |
| D3-3 Detail pane | Renamed; multi-selection summary |
| D3-7 Pending changes screen | **New** |
| D4-2, D4-3, D8-1, D8-2, D8-3, D9-5, D11-2, D12-4 | Actions are staged in the pending queue instead of running directly |
| D4-1 Archive status | Re-uploads count as archived copies, not duplicates |
| D5-1 Classify inbox files | New "re-upload" and "newer version" classes |
| D5-2 Inbox review screen | Action dropdown per file; one action for a multi-selection |
| D5-3 Execute inbox actions | "Keep both" for re-uploads |
| D6-2 Looks section and badges | Replaces "Thumbnail extraction and cache" |
| D6-3 Grid view | **Removed** (now D3-6) |
| D7-1 Favorites and ratings | Shown on tiles; keyboard shortcuts; applied immediately |

## Work already done

If D0-1 is finished, nothing in it needs redoing. D0-6 builds out its empty window into the app shell.

## Jira (project VM)

If the original CSV was imported, update Jira to match: create D0-6, D0-7, D2-6, D3-5, D3-6 and D3-7 under their epics; delete D6-3; retitle D3-1, D3-3 and D6-2; and refresh the descriptions of the other changed items from docs/BACKLOG.md. If it wasn't imported yet, import the new jira-import.csv instead.

## 2026-12-08: new features, Phase 3 outline, parallel agents

- `docs/BACKLOG.md`: a new "Additions" section at the end with four buckets requested after Phase 1 shipped: U1 App menu and package security (VM-200), D16 Library sorting and notes (VM-213), D17 Package Builder (VM-216), D18 Library health and safety (VM-222). They don't block Phase 2. Profiles that swap package sets in and out of AddonPackages are not planned (user decision).
- `docs/phase3/README.md`: the Phase 3 outline (M1 and M2 Morph Studio, T12 skins to G8.1 and G9), each epic with a first prototype item.
- `CLAUDE.md`: names Phase 3, points to the additions, replaces the one-item-at-a-time rule, and adds "Parallel agents": ask the user before running agents in parallel, at most 3, each branched from main with its dependencies merged, no stacked PRs, and a separate agent reviews each PR.
- `.gitignore`: ignores `.claude/worktrees/`.

## 2026-12-09: U2 UI refresh, review-first cleanup, Waiting on me

- `docs/BACKLOG.md`: new bucket U2 UI refresh from the Figma concept (VM-236, items U2-1 to U2-5, VM-237 to VM-241) in the Additions section.
- `docs/phase2/BACKLOG.md`:
  - T9-2 (VM-195) now covers reviewing detected spots before running, a protect brush and a fix brush, click-to-toggle, and choices remembered per look.
  - T7-4 (VM-190) gains a protect mask, candidates that can be switched off by id, and a "detect only" run.
  - New T10-4 areola resize (VM-242), marked FUTURE: don't start.
- `CLAUDE.md`: "Waiting on me" rule. Move an issue there whenever it needs the user (a verify-in-VaM check, a user gate, files only the user has, or a decision), carry on with other work, and write the Jira comment for a non-developer: purpose, exact steps, pass and fail, and whether it can be skipped.

User decisions (2026-12-09):
- **Package profiles:** dropped.
- **AI skin generation inside the app:** dropped.
- **AI upscaling:** not an app feature. At most a manual step the user does before conversion.
- **Detection is a suggestion:** cleanup never changes a detected spot the user hasn't seen. The user can untick it or protect it (T9-2, T7-4).
- **UI:** dark only (U2). The "follow Windows light/dark" tech stack rule in CLAUDE.md changes when U2-1 (VM-237) is built, not before.
