---
title: Export Diagnostics and Common Issues
summary: Export redacted runtime logs and troubleshoot workspace, extension, terminal, and encoding issues.
order: 20
keywords: [diagnostics, export logs, redaction, troubleshooting, FAQ]
---

# Export Diagnostics and Common Issues

Before sharing logs in a bug report, verify that **Redact sensitive data** is enabled in [Logging](noqaro://settings/noqaro.workbench/logging) settings, then click **Export Logs…** in the **Logs** tool window.

## Common issues

??? note "A folder or file does not appear in file search"
    Confirm that its parent folder is mounted in the active workspace, then open [Workspace & Files](noqaro://settings/noqaro.workbench/workspace) to check whether a global or workspace exclusion pattern or the folder entry limit skips it.

??? note "Disabling, upgrading, or uninstalling an extension did not take effect yet"
    Extensions already active in the current session remain loaded until you restart Noqaro.

??? note "A workbench shortcut triggers while typing in the terminal"
    Single `Ctrl+letter` keys always pass straight to the shell. To also prevent multi-modifier workbench shortcuts (such as Command Palette or panel toggles) from firing inside the terminal, open [Terminal](noqaro://settings/noqaro.workbench/terminal) settings and turn off **Allow Workbench Shortcuts in Terminal**.

??? note "A non-UTF-8 text file displays garbled characters"
    Click the encoding indicator in the editor status bar (for example `UTF-8`) and reopen or convert the file using its original encoding.

## See also

- [View and Filter Runtime Logs](viewing-logs.md)
- [Security and Vault](../security/secrets.md)
- [Privacy and Device Identifiers](../security/privacy.md)
