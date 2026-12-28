---
title: Configure Terminals and Shortcuts
summary: Set the default shell, add custom terminal profiles, adjust font size and scrollback, and control shortcut behavior.
order: 20
keywords: [terminal settings, custom terminals, shell, PowerShell, font size, scrollback, shortcuts]
---

# Configure Terminals and Shortcuts

Open [Terminal](noqaro://settings/noqaro.workbench/terminal) settings to configure your default shell, custom terminal definitions, and keybinding behavior inside terminal views.

## Default and custom terminals

1. Under **Custom Terminals**, click **Add Terminal** and specify a **Name** and **Executable** (such as `pwsh.exe` or `/usr/bin/fish`), plus optional arguments, working directory (supports `${workspace}`), and `KEY=VALUE` environment variables. Enable **Lock tab title** if you want to ignore dynamic title updates from CLI programs.
2. Select your preferred profile under **General → Default Terminal** (applies to newly opened sessions without altering running sessions).
3. Adjust **Font Size** and **Scrollback Lines** as needed.

## Terminal shortcut options

- **Smart Ctrl+C Copy**: Copies text when a selection exists in the terminal, and sends an interrupt signal to the shell when nothing is selected. You can also always copy and paste with ++ctrl+shift+c++ and ++ctrl+shift+v++.
- **Allow Workbench Shortcuts in Terminal**: Keeps multi-modifier workbench shortcuts (such as Command Palette and panel toggles) active while typing in a terminal. Single `Ctrl+letter` keys always pass straight to the shell; turn this off if a TUI program needs full control over multi-modifier shortcuts.

## See also

- [Use the Built-in Terminal](using-terminal.md)
- [Customize Keyboard Shortcuts](../getting-started/shortcuts.md)
