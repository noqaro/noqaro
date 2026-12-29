---
title: Handle External Changes and File Associations
summary: Resolve conflicts when external tools modify open files, and assign default editors by file pattern.
order: 30
keywords: [external changes, conflict, reload, overwrite, save as, file associations, default editor]
---

# Handle External Changes and File Associations

While a file is open in Noqaro, another program—such as Git switching branches or a build script—may modify the file on disk. Noqaro protects your work based on whether you have unsaved edits.

![External changes and automatic recovery flow](assets/file-recovery-flow.svg#only-light)
![External changes and automatic recovery flow](assets/file-recovery-flow-dark.svg#only-dark)

## Resolve an external modification conflict

- **Saved file**: Noqaro silently reloads the updated content from disk so you always see the latest version.
- **File with unsaved edits**: A conflict banner appears at the top of the tab so you can choose what happens next:
  1. **Reload**: Discard your unsaved changes and load the version from disk.
  2. **Overwrite**: Save your current editor content over the file on disk.
  3. **Save As**: Save your edits to a new file so you can compare both versions safely.

!!! warning "Confirm before overwriting"
    Choosing **Overwrite** replaces the changes written by the external tool. If you are unsure what changed, choose **Save As** first to keep a copy.

## Choose default editors for file types

When installed extensions register multiple editors for the same file extension (for example, a preview or structured editor), you can configure default associations:

1. Click **File Associations…** in the top-right gear menu, or open the [File Associations](noqaro://command/noqaro.workbench/file-associations.open) tab.
2. Select an existing pattern on the left (or click **New Association** to add a file or folder wildcard pattern such as `*.md`, `Dockerfile`, or `docs/**/*.txt`), then select its default editor on the right. More specific path patterns automatically take precedence over general extension patterns.
3. Enter any sample path in the **Test Path** bar at the bottom to verify which editor matches and locate the winning rule.

## See also

- [Browse Files and Manage Tabs](browsing-and-tabs.md)
- [Change File Encoding and Line Endings](encoding-eol.md)
- [Install, Update, and Manage Extensions](../extensions/install-and-manage.md)
