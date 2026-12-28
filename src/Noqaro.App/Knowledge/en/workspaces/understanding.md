---
title: Understand Workspaces and Mounts
summary: Learn how Noqaro maps multiple physical folders into a single logical file tree.
order: 10
keywords: [workspace, concept, mounts, logical path, read-only]
---

# Understand Workspaces and Mounts

Think of a **workspace** as a virtual project folder. It does not move files on disk—instead, it stores a set of **mounts** that point to real folders and presents them side by side in the Explorer tree.

![Workspace mounts and path variables](assets/workspace-mounts.svg#only-light)
![Workspace mounts and path variables](assets/workspace-mounts-dark.svg#only-dark)

## Why use a workspace

- **Work across separate folders**: If your app source lives in `D:\Projects\Web` and your API docs live in `E:\Docs\Api`, mounting them as `/web` and `/docs` lets you search and edit both in one window.
- **Include virtual sources from extensions**: Extensions can also mount remote or virtual storage into the same workspace, behaving just like local folders.
- **Protect reference folders**: Marking a mount as **Read-only** displays a lock indicator in the file tree and helps prevent accidental edits to reference code or shared specs.

## Why path variables matter

Folder locations often differ from one computer to another (for example, `C:\Users\Alice\Code` vs. `D:\Work`). Replacing the machine-specific prefix with a **path variable** such as `${RepoRoot}` lets you share one workspace manifest across machines without editing every mount path.

## See also

- [Create Workspaces and Manage Folders](managing-folders.md)
- [Use Path Variables Across Machines](variables-migration.md)
- [Browse Files and Manage Tabs](../editing/browsing-and-tabs.md)
