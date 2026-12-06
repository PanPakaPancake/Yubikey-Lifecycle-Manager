# Entra permissions and privacy

**English** · [Deutsch](../BERECHTIGUNGEN-DATENSCHUTZ.md)

This page answers the first questions of customers, security officers and data protection officers: which rights the platform gets in Microsoft Entra, what it needs them for, and which personal data it stores, where and for how long. It helps with the record of processing activities (Art. 30 GDPR) and with approving the app in a tenant. It is not legal advice.

## Who processes what

The platform is **self-hosted**. There is no service run by the project that receives data. The operator is the controller (an IT service provider usually acts as processor for its customers). All data lives in the PostgreSQL database and the `data` volume on your own server, and in the backups.

Only the server opens outbound connections, and only to targets the operator configures: Microsoft Entra / Graph of the connected tenants, your mail server, configured webhooks, ticket systems via the API, optionally an external backup target. In addition it checks the GitHub API once a day for new versions (turn off with `Ylm__UpdateCheckEnabled=false`) and contacts `ghcr.io`/Sigstore during updates. The agent only talks to the server it was paired with.

## Permissions in Entra

During setup the platform creates its own multi-tenant app registration in the **home tenant**. Customer tenants grant admin consent to this app when they are connected. The app signs in with a certificate (no client secret) that exists only on your server.

### Application permissions (Microsoft Graph)

| Permission | Used for |
|---|---|
| `UserAuthenticationMethod.ReadWrite.All` | Core function: register a passkey (FIDO2) on behalf of a person (`fido2Methods/creationOptions`, `POST fido2Methods`), read registered methods (inventory, sync, rollout overview), optionally remove old methods and create Temporary Access Passes (TAP) |
| `User.Read.All` | Find and show people (name, UPN, mail, department, account enabled), detect leavers |
| `GroupMember.Read.All` | Target groups of a tenant, batches from a group, profile per group, protected groups |
| `Policy.Read.All` | Check the passkey (FIDO2) and TAP policies (tenant checks) |
| `Policy.ReadWrite.AuthenticationMethod` | "Fix now": set missing settings of the FIDO2 or TAP policy |
| `AuditLog.Read.All` | Report "registered methods" (`userRegistrationDetails`) for the rollout overview and protection of admin accounts; last sign-in (`signInActivity`) for the reminder "keys not used for a long time" |
| `Organization.Read.All` | Show name and domains of the tenant, identify it unambiguously |

`UserAuthenticationMethod.ReadWrite.All` is the most powerful one: whoever takes over the platform could change sign-in methods in every connected tenant. That is why the platform does not belong on the open internet, admins sign in phishing-resistant, critical actions require a fresh confirmation, and every change is in the audit log. If you don't need TAP and "remove methods", set `YLM_GRAPH_PERMISSIONS=passkeys`: the platform then asks only for `UserAuthMethod-Passkey.ReadWrite.All` (create, read, delete passkeys) and `UserAuthenticationMethod.Read.All` (read methods) instead, and can no longer change passwords, phone numbers or Authenticator entries (see [Operations](OPERATIONS.md#settings-env)).

### Delegated permissions

| Where | Permission | Used for |
|---|---|---|
| Admin sign-in to the platform | `openid`, `profile`, `email`, `User.Read` | Single sign-on with Entra; the platform reads only name, UPN and object ID of the signed-in admin |
| Once during setup (app "Microsoft Graph Command Line Tools") | `Application.ReadWrite.All`, `AppRoleAssignment.ReadWrite.All`, `DelegatedPermissionGrant.ReadWrite.All` | Create the app registration, service principal and admin consent. The token stays in memory only and is discarded after setup. Alternative: PowerShell script or manual creation |

The platform does **not** read mail, files, calendars or individual sign-in logs.

## Personal data stored

| Data | Of whom | Purpose | Where |
|---|---|---|---|
| Entra object ID, UPN, display name, mail, department, account enabled | people with a key or in batches/requests | key ↔ person, inventory, reports | database |
| Key data: serial number, model, firmware, passkey ID and AAGUID, registration date, who registered it, last use | keys and their holders | lifecycle, security advisories, evidence | database |
| Custodian, notes, custom fields and tags | as entered by the operator | as defined by the operator | database |
| Platform users: UPN, name, role, tenant responsibility, passkey data (public key), hashes of recovery codes, encrypted TOTP secret | admins, helpdesk, auditors | sign-in and permissions | database, keys in the `data` volume |
| Audit log: time, actor, action, target (e.g. UPN), details, IP address | every action | traceability, tamper evidence | database (hash chain) |
| Agents: PC name, paired person, version, last contact | admin PCs | connection and updates | database |
| PIN letters | people during registration | handing over the first PIN | **memory only**, 30 minutes (batches 4 hours), never in the database |
| Profile photo | signed-in admins (Entra SSO) | shown at the top right | not stored; loaded from Graph and cached in memory only |

PINs are not stored. Passkeys never leave the YubiKey; the platform only knows the public part that Entra knows as well.

## Retention

| What | How long |
|---|---|
| Data of a tenant after offboarding | 30 days (`Ylm__OffboardingRetentionDays`), then deleted; the audit log keeps the record |
| Registrations removed in Entra | kept as history on the key (date and reason) until the key is deleted or the tenant offboarded |
| Audit log | unlimited, append-only (required for the hash chain). If you need a retention period, export and archive it externally; there is deliberately no delete function |
| Webhook deliveries | with the event content in the database, for troubleshooting |
| Backups | 14 days (`BACKUP_KEEP_DAYS`), encrypted; copies at an external target per its own rules |
| Server logs | Docker default (`docker compose logs`), without PINs or tokens |

Access and erasure requests for individual people: inventory and audit log can be searched and exported by UPN. Keys of a leaver are reset, retired or deleted; audit log entries remain (legitimate interest in traceability, Art. 17(3) GDPR). Record this in your record of processing activities.

## Technical and organizational measures (excerpt)

- Run in the internal network or behind ZTNA, HTTPS everywhere, security headers and content security policy.
- Admin sign-in via Entra (the operator's Conditional Access) or local passkey; permissions per role and tenant; re-confirmation before critical actions; rate-limited sign-in.
- App certificate and secrets encrypted with ASP.NET Data Protection; backups with AES-256 and a passphrase.
- Audit log as a hash chain, daily anchor sent outside (webhook/mail), integrity check in the UI.
- Signed container images and agent updates; updates with backup and automatic rollback.

Details: [Operations](OPERATIONS.md), [security policy](../../SECURITY.md).
