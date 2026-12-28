---
title: Use Path Variables Across Machines
summary: Parameterize mount paths with variables, export verbatim .noqaro-ws manifests, and bind variables after import.
order: 30
keywords: [path variables, export, import, manifest, .noqaro-ws, portable]
---

# Use Path Variables Across Machines

Path variables and `.noqaro-ws` manifests let you move workspaces across machines or share project layouts with teammates without hardcoding drive letters and local directories.

## Variable scopes

| Variable scope | Applies to | Typical use |
| :--- | :--- | :--- |
| **Workspace variable** | Current workspace only (higher precedence) | Project-specific roots such as `${ProjectRoot}`. |
| **Global variable** | All workspaces on this machine | Shared personal base directories such as `${CodeRoot}` or `${Assets}`. |

When both scopes define the same variable name, the **workspace variable** overrides the **global variable**.

## Convert mount paths to variables and export

![Mount editor and variable replacement](assets/en/mount-editor.png#only-light)
![Mount editor and variable replacement](assets/en/mount-editor-dark.png#only-dark)

1. Open [Workspace Management](noqaro://command/noqaro.workbench/workspace.manage) and define a global or workspace variable (for example, `RepoRoot`).
2. Add or edit a mount: when a literal folder path falls under a defined variable, click **Replace with Variable** (or click any chip under **Available variables**) to switch to `${RepoRoot}/app`. Click **Expand to Full Path** at any time to revert to the concrete URI.
3. Click **Export…** on the workspace row to save the `.noqaro-ws` manifest.

!!! note "Verbatim export"
    Export writes mount entries exactly as configured without implicit path rewriting: mounts using `${Variable}` store only the variable expression (local variable values are omitted), whereas literal paths remain literal. Convert mounts to variables before sharing a manifest externally.

## Import a manifest on another machine

1. Open [Workspace Management](noqaro://command/noqaro.workbench/workspace.manage) and click **Import…** (or open the `.noqaro-ws` file directly).
2. The workspace is added to the list immediately without blocking modal prompts. If the manifest references variables not yet defined on this machine, an **unbound** badge appears on the workspace row.
3. Click **Workspace Path Variables** on that row, select the local directory for each unbound variable, choose **Workspace** or **Global**, and save. Matching mounts resolve automatically.

## Frequently asked questions

??? note "Can I switch a literal mount path to a variable while the workspace is open?"
    Yes. As long as the variable expression resolves to the exact same directory, you can replace a literal path with a variable directly in **Edit Mount** without closing the workspace.

## See also

- [Understand Workspaces and Mounts](understanding.md)
- [Create Workspaces and Manage Folders](managing-folders.md)
