# 04 Workspace VFS & Secrets

Virtual file system provider, workspace mount lifecycle, and encrypted extension secrets backed by the Master Password vault.

## Demonstrated APIs

- `builder.AddFileSystem(...)`, `ComposeFileSystemAsync`, `IFileSystemFavorites`, and `FrozenDictionary` seed data
- `IWorkspace.State` (`NoWorkspace` / `OpenWorkspace`) with exhaustive `union` matching and `IEditors.OpenAsync` on custom VFS URIs
- `ISecrets` (`State`, `PromptAndStoreAsync`, `GetAsync`, `GetMetadataAsync`, `DeleteAsync`, `SecretAccessMode`) with per-extension `SecretKey` isolation
- Exhaustive `union` matching on `SecretPromptResult` and `SecretReadResult` plus `SearchValues<char>` token validation
