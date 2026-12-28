---
title: Customize Keymap
summary: Filter or look up bindings by view or keystroke, record shortcuts, and inspect cross-view sharing.
order: 30
keywords: [keymap, shortcuts, keybindings, keyboard, record, reset, conflict, find by key]
---

# Customize Keymap

Open [Keymap](noqaro://command/noqaro.workbench/keymap.open) from the top-right gear menu (**Keymap…**) or the Command Palette to inspect and customize bindings for built-in and extension commands. Commands are organized in a tree by scope, such as **Workbench**, the text editor, and extension views.

## Filter and look up bindings

Enter space-separated terms to match command names or IDs, or open the **Filter** menu to narrow the list by binding status (**Bound**, **Unbound**, **Modified**, **Shared Key**) or command scope (**All Views & Workbench**, **Active View**, or an individual view). Toggle **Find by Key** in the header and press a shortcut to list every command bound to it (switching between **Exact** and **Prefix** for two-step chords).

## Record bindings and conflicts

1. Double-click a command row or click **Record Shortcut** in the right details pane, then press the new shortcut (`F1`–`F12`, or a combination with `Ctrl`, `Alt`, or `Meta`; two-step chords are supported—press ++enter++ to save or ++esc++ to cancel).
2. Use **Clear Shortcut** to unbind, **Reset to Default** on the header to restore an individual command, or **Reset All Modified Bindings** on the left toolbar to restore all customized bindings. Changes apply immediately.

Two commands in the same view cannot share a shortcut and show an inline conflict notice. Different views can share a shortcut safely; the details pane lists cross-view commands bound to the same shortcut so you can jump directly between them.

## See also

- [Navigate with the Command Palette](command-palette.md)
- [Configure Terminals and Shortcuts](../terminal/profiles.md)
