# VAM-Manager

Var Manager: a standalone Windows app (and later a VaM plugin) for managing a large Virt-A-Mate 1.x `.var` library and a creator-sorted archive of every download.

- `CLAUDE.md`: context, rules and working agreement for Claude Code
- `docs/SPEC.md`: what the tool does
- `docs/UI.md`: how the desktop app looks and behaves, with mockups in `docs/ui/`
- `docs/CHANGES.md`: what changed since the first handover
- `docs/BACKLOG.md`: the work, in build order, with acceptance criteria
- `jira-import.csv`: the backlog as Jira epics and stories

Status: planning done; nothing built yet. Next item: **D0-1 Solution skeleton and CI**.

## One-time setup

1. **Repo.** Commit these files to the root of `VAM-Manager` (`CLAUDE.md`, `README.md`, `jira-import.csv`, `docs/`).
2. **Jira (project VM).** In Jira, go to Settings → System → External system import → CSV, and pick project **VM**. Map the columns:
   - Issue Id → Issue Id
   - Parent Id → Parent
   - Issue Type → Issue Type
   - Summary → Summary
   - Description → Description
   - every Labels column → Labels

   That imports 15 epics and 62 stories, with each story under its epic. Afterwards, delete `jira-import.csv` from the repo or leave it as a record.
3. **Board.** Add the columns To Do, In Progress, In Review, Waiting on me and Done. Set a WIP limit of 1 on In Progress. Turn on the Kanban backlog so only the next items show on the board.
4. **GitHub ↔ Jira.** Install the "GitHub for Jira" app and connect the repo. Branches, commits and PRs that start with `VM-<n>` then show up on the issue.
5. **Confluence (space VAMManager).** Paste `docs/SPEC.md` as the spec page and link it from the space home. Keep the repo copy as the source of truth.

## Starting Claude Code

Open the repo in VS Code and give Claude Code this first prompt:

> Read CLAUDE.md, docs/SPEC.md and docs/BACKLOG.md. Then start item D0-1. Its Jira key is VM-__ (look it up in Jira by summary if you have access). Follow the working agreement, and stop when D0-1's acceptance criteria pass and the PR is ready.

Each item after that:

> Next item.

## Build

```
dotnet build
dotnet test
dotnet publish src/VarManager.App -c Release -r win-x64 --self-contained -p:PublishSingleFile=true
```

The output is one `VarManager.exe`. App data is written to `VarManagerData\` next to it.

## Updating

1. Close Var Manager.
2. Build the new version (see Build) and replace `VarManager.exe` with the new one. Keep the `VarManagerData\` folder next to it: it holds your settings, tags, favorites, logs and pending changes.
3. Start the app. The title bar shows the version. When the version differs from last time, the app first copies your data files to `VarManagerData\backups\`, then carries on as before; the first Refresh may take longer while it reads new details from your packages.
4. For the VaM plugin, build it with `tools\build-plugin.ps1` and copy the folder over the old one in VaM's `Custom\Scripts\`.
