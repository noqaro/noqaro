---
title: Install and Manage Extensions
summary: Install or replace .noqaro-ext packages, review overview and terms, and manage enabling, disabling, and uninstalling.
order: 10
keywords: [install extension, .noqaro-ext, enable, disable, replace, uninstall, restart]
---

# Install and Manage Extensions

Built-in and user-installed extensions are managed in the **Extensions** tab. Select any extension to read its **Overview** (and optional **Terms of Use**), alongside its publisher, license, feedback and support channel, and homepage link.

![Extensions view](assets/en/extensions.png#only-light)
![Extensions view](assets/en/extensions-dark.png#only-dark)

## Install or replace an extension package

1. Click the **Extensions** button in the top-right corner of the main window (or open [Extensions](noqaro://extensions)).
2. Click **Install…** above the extension list and choose a `.noqaro-ext` package file (or drag and drop a `.noqaro-ext` file onto the window).
3. If the extension is already installed, confirm **Replace** to stage the new version while keeping your saved settings and local data.
4. Click **Restart Now** in the banner above the list to finish loading. Before restarting, you can click **Cancel Install** or **Undo Update** on the extension page at any time.

## Enable, disable, or uninstall

1. Select the extension in [Extensions](noqaro://extensions), using the **All / Enabled / Disabled** filter bar to narrow the list if needed.
2. Toggle the **Enabled / Disabled** switch in the top-right corner of the detail pane, or open the more-actions menu (`⋮`) and choose **Uninstall** or **Uninstall & Delete Data…**.
3. All extension changes take effect after restarting Noqaro. Choosing **Uninstall & Delete Data…** permanently deletes the extension's saved local data and vault credentials on the next launch.

## See also

- [Load a Local Extension in Development](dev-link.md)
- [Manage Signed-in Accounts](../security/accounts.md)
- [Security and Vault](../security/secrets.md)
