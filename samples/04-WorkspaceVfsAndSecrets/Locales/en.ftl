ext-name = 04 Workspace VFS & Secrets
ext-description = Virtual file system provider, workspace mount lifecycle, and encrypted user-consent secrets.

fs-memvault = Memory Vault
secret-api-token = Service API Token

cmd-open-vault-note = Workspace VFS: Open Memory Vault Note
cmd-inspect-workspace = Workspace VFS: Inspect Active Workspace
cmd-configure-api-token = Secrets: Configure API Token
cmd-verify-api-token = Secrets: Verify API Token
cmd-delete-api-token = Secrets: Delete API Token

vfs-title = Memory Vault
vfs-no-workspace = No workspace is currently open.
vfs-workspace-summary = Active workspace '{ $name }' has { $count } mount(s).

secrets-title = Vault Secrets
secret-prompt-title = Configure Service API Token
secret-prompt-description = Enter a token to store encrypted with OS user-verification protection.
secret-stored = Token stored securely.
secret-canceled = Token configuration canceled.
secret-auth-failed = Authentication failed: { $reason }
secret-vault-unavailable = Vault unavailable: { $reason }
secret-access-denied = Access denied: { $reason }
secret-not-found = No token configured yet.
secret-unlocked-valid = Unlocked valid token ({ $length } chars).
secret-unlocked-invalid = Unlocked token ({ $length } chars), but it contains unexpected whitespace or control characters.
secret-delete-confirm-title = Delete API Token
secret-delete-confirm-body = Permanently remove the stored API token from the vault?
secret-delete-confirm-ok = Delete
secret-deleted = API token deleted.
