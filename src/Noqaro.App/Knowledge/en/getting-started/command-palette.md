---
title: Navigate with the Command Palette
summary: Search commands, workspace files, and tool windows from the keyboard.
order: 20
keywords: [command palette, search, quick open, search everywhere, Ctrl+P, Ctrl+Shift+P, Ctrl+T]
---

# Navigate with the Command Palette

The command palette combines command execution, file navigation, and tool window switching in one popup. Press ++tab++ while the palette is open to cycle across **All**, **Commands**, **Files**, and **Tool Windows**.

![Command palette](assets/en/command-palette.png#only-light)
![Command palette](assets/en/command-palette-dark.png#only-dark)

## Entry shortcuts

| Shortcut | Initial scope | Purpose |
| :--- | :--- | :--- |
| ++ctrl+shift+p++ | **Commands** (`>`) | Search global and active-view commands (view-specific entries show their view label). Toggle **Show disabled** to inspect unavailable commands. |
| ++ctrl+p++ | **Files** | Fuzzy-match open tabs and files across mounted workspace folders by name or path fragment. |
| ++ctrl+t++ | **All** | Search commands, workspace files, and tool windows together. |

If an editor- or tool-window-specific command does not appear, focus that view first and reopen the palette. Press ++alt+down++ in the search box to browse recent queries.

## When a file does not appear in search

File search only indexes ready mounts in the active workspace and skips directories excluded by glob rules or exceeding the per-folder entry cap. Open [Workspace & Files](noqaro://settings/noqaro.workbench/workspace) to review **Global Defaults**, **Current Workspace** exclusions, and **Local File Search Limit**.
