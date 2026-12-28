---
title: Create Workspaces and Manage Folders
summary: Create, switch, or archive workspaces, mount folders, and configure read-only access and exclusions.
order: 20
keywords: [create workspace, add folder, mount, read-only, archive, restore, delete workspace, exclusions]
---

# Create Workspaces and Manage Folders

You can maintain dedicated workspaces for different projects or tasks. One workspace is open at a time, while inactive workspaces can be switched to or archived whenever needed.

![Workspace management view](assets/en/workspaces.png#only-light)
![Workspace management view](assets/en/workspaces-dark.png#only-dark)

## Create a workspace and mount folders

1. Open [Workspace Management](noqaro://command/noqaro.workbench/workspace.manage) (or press ++ctrl+shift+p++ and run **Manage Workspaces…**).
2. Click **New** in the top bar (double-click the workspace name to rename it).
3. Click **Mount…** on the workspace row, select a folder, and confirm its **Mount Path** (for example, `/app`).
4. Repeat for any additional folders, then click **Switch** to open the workspace.

!!! tip "Keep reference folders read-only"
    Set **Access** to **Read-only** when adding or editing a mount to display a lock badge in the file tree and block write or delete operations through the workspace.

## Archive, restore, or permanently delete a workspace

Archiving hides inactive workspaces from your active list while preserving their mounts, saved tab sessions, and extension indexes in a frozen read-only state:

1. Click **More actions** (`⋯`) on an inactive workspace and choose **Archive Workspace** (if the workspace is active, click **Close** first).
2. Switch the top filter to **Archived** to manage frozen workspaces:
   - Click **Restore** to return the workspace to **Active**;
   - Click **Delete Permanently…** to remove its manifest, saved session tabs, and workspace-scoped extension data.

!!! note "Deletion safety boundary"
    A workspace must be archived before it can be permanently deleted. Neither unmounting a folder nor permanently deleting a workspace modifies or deletes your original files on disk.

## Exclude build outputs from file search

Large generated folders such as `bin`, `obj`, `node_modules`, and `dist` slow down file indexing:

1. Open [Workspace & Files](noqaro://settings/noqaro.workbench/workspace) settings.
2. Select **Global Defaults** or **Current Workspace**, enter a folder name or glob pattern (such as `dist`, `assets/raw/**`, or `*.log`), and click **Add** (or pick one of the quick presets).
3. Rules take effect immediately; workspace exclusions merge with global defaults.

## Frequently asked questions

??? note "Why are Mount Path and Access locked while a workspace is active?"
    An active workspace only permits equivalent source-path edits that resolve to the same directory (such as converting a literal path to a path variable). Close the workspace first to rename a mount path or change its access mode.
