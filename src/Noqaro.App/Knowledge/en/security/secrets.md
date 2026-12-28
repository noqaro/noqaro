---
title: Vault
summary: Protect extension credentials with a Master Password and Quick PIN, configure auto-lock, and audit or delete stored secrets.
order: 20
keywords: [secrets, vault, master password, pin, credentials, encryption, auto-lock]
---

# Vault

API tokens, passwords, and private keys saved by extensions are never stored in plain text in configuration files. They are encrypted and managed in **Vault**.

## Master Password and Locking

- **Per-extension isolation**: Each extension has its own encrypted catalog and cannot access credentials stored by other extensions.
- **Master Password and Security Phrase**: When initializing the vault, you create a Master Password and a 1–8 character security phrase (letters, digits, or Hanzi). Your security phrase is shown in the top-right corner of every vault prompt so you can verify authenticity. Your Master Password is never uploaded or stored in plain text; if forgotten, you can only reset the vault.
- **Auto-lock**: Configure an idle auto-lock timeout (5, 15, 30, or 60 minutes, or on app exit), or click **Lock Now** at any time.

## Quick PIN Unlock

Once a Master Password is set, you can optionally configure a 4–12 character Quick PIN for faster unlocking:

- **Current session only (default)**: The PIN is kept in memory only and cleared when you quit the app; the next launch requires your Master Password.
- **Keep across restarts**: Allows unlocking with your PIN after restarting the app. Recommended only on trusted personal devices.
- **Brute-force protection**: After 5 consecutive failed PIN attempts, the Quick PIN is automatically revoked and unlocking falls back to your Master Password without deleting stored credentials.

## Audit or Delete Stored Credentials

1. Open [Vault](noqaro://settings/noqaro.workbench/vault) and unlock the vault.
2. Review stored entries by extension and last updated time under **Stored Extension Credentials** (plaintext values are never displayed in Settings).
3. Click **Delete** next to any credential you want to remove.

!!! warning "Effect of deleting credentials or resetting the vault"
    Deleting a credential causes its extension to prompt for re-entry the next time it is needed. Resetting the vault permanently erases all stored credentials and any saved PIN.

## See also

- [Manage Signed-in Accounts](accounts.md)
- [Privacy Settings and Anonymous IDs](privacy.md)
- [Export Diagnostics and Common Issues](../diagnostics/troubleshooting.md)
