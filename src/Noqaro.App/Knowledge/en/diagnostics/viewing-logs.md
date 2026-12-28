---
title: View and Filter Runtime Logs
summary: Inspect live or archived logs in the Logs tool window, and configure log level and retention.
order: 10
keywords: [logs, live session, log level, filter, Debug, rotation]
---

# View and Filter Runtime Logs

The **Logs** tool window displays structured runtime events from the workbench host and active extensions.

## Inspect and filter logs

1. Open the **Logs** tool window from the tool window bar (or press ++ctrl+shift+p++ and run **Logs**).
2. Switch between **Live Session** and archived log files, and filter by source (**All Sources** or a specific extension), severity level, and search text.
3. Use the toolbar actions to **Find** (++ctrl+f++), toggle **Follow Tail**, **Clear View**, **Export Logs…**, or **Open Logs Folder**.

## Configure level and retention

Open [Logging](noqaro://settings/noqaro.workbench/logging) settings to adjust:

- **Minimum log level**: Defaults to `Information`; lower to `Debug` or `Trace` temporarily when diagnosing an issue.
- **Max file size** and **Retained files**: Controls automatic file rotation and cleanup of older archives.
- **Redact sensitive data** (enabled by default): Masks marked tokens and sensitive values in log output.

## See also

- [Export Diagnostics and Common Issues](troubleshooting.md)
- [Link a Local Extension in Development](../extensions/dev-link.md)
