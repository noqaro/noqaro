---
title: Manage Signed-in Accounts
summary: Sign in or out of account providers, and review or revoke extension access grants.
order: 10
keywords: [accounts, sign in, sign out, authorization, session, revoke]
---

# Manage Signed-in Accounts

Extensions that provide authentication register in the workbench account center. When another extension interactively requests a session for the first time, Noqaro prompts you to **Allow** or **Deny** access.

## Sign in and sign out

1. Click the account button in the top-right title bar (and choose **Manage Accounts…**), or open [Accounts](noqaro://settings/noqaro.workbench/accounts) settings.
2. Under **Account Providers**, click **Sign In** next to the provider; click **Sign Out** to end the local session.

## Revoke extension access

1. Open [Accounts](noqaro://settings/noqaro.workbench/accounts) settings.
2. Under **Authorized Extensions**, click **Revoke** next to the extension. The extension will need your permission again before accessing that account.

## See also

- [Security and Vault](secrets.md)
- [Privacy and Device Identifiers](privacy.md)
- [Install, Update, and Manage Extensions](../extensions/install-and-manage.md)
