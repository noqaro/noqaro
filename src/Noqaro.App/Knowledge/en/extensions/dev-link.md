---
title: Load a Local Extension in Development
summary: Enable Developer Mode and load a build output folder to test an extension without packaging.
order: 20
keywords: [developer mode, local development, load folder, debugging]
---

# Load a Local Extension in Development

While developing an extension, you can load its build output folder directly instead of packaging a `.noqaro-ext` file after every change.

## Load a build output folder

1. Open [System & Developer](noqaro://settings/noqaro.workbench/system) settings and enable **Developer mode**.
2. Open the [Extensions](noqaro://extensions) tab and click the **Load Local Development Folder…** button next to **Install…**.
3. Select the extension's build output folder (for example `bin/Debug/net11.0`), then click **Restart Now**.

Noqaro loads an isolated copy of that folder at startup, so rebuilding the project in your IDE or terminal while Noqaro is open does not lock output files. Restart Noqaro after rebuilding to run your latest changes.

To remove the local extension without deleting your source or build folder on disk, open the more-actions menu (`⋮`) and choose **Remove Local Extension**.

## See also

- [Install and Manage Extensions](install-and-manage.md)
- [View and Filter Runtime Logs](../diagnostics/viewing-logs.md)
