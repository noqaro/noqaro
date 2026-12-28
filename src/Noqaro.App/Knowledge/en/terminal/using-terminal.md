---
title: Use the Built-in Terminal
summary: Run multiple terminal sessions in the bottom panel or editor area, search history, and manage processes.
order: 10
keywords: [terminal, sessions, bottom panel, editor tab, find, clear, restart]
---

# Use the Built-in Terminal

The built-in terminal can run either in the bottom panel or as a full tab in the editor area, letting you run builds and scripts alongside your files.

![Built-in terminal and tool windows](assets/en/terminal-and-tools.png#only-light)
![Built-in terminal and tool windows](assets/en/terminal-and-tools-dark.png#only-dark)

## Open and switch terminal sessions

=== "Use in the bottom panel"
    1. Press ++ctrl+grave++ to show or hide the bottom terminal panel.
    2. Click **New** on the terminal toolbar (or press ++ctrl+shift+grave++) to start another session, and switch between open sessions from the tab list.
    3. Use **Clear** or **Restart** on the toolbar whenever you want a fresh screen or need to restart a hung process.

=== "Open as an editor tab"
    1. When you want more vertical room for long logs or side-by-side output, open the command palette (++ctrl+shift+p++) and create a terminal in the editor area.
    2. Drag, reorder, or close terminal tabs just like regular document tabs.

## Search terminal output

1. With focus inside a terminal, press ++ctrl+shift+f++ to open the terminal find bar.
2. Enter your search text and step up or down through the scrollback history.

## Frequently asked questions

??? note "What happens when I close a terminal tab?"
    Closing a terminal tab terminates only that session's shell process; other open terminal sessions continue running normally.

## See also

- [Configure Terminals and Shortcuts](profiles.md)
- [Understand the Workbench Layout](../getting-started/workbench-layout.md)
- [View and Filter Runtime Logs](../diagnostics/viewing-logs.md)
