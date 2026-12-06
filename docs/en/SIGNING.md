# Code signing of the agent

**English** · [Deutsch](../SIGNIERUNG.md)

Without a signature, Windows SmartScreen warns when the agent is installed, and virus scanners are more suspicious. The release build signs `YlmAgent.exe`, `YlmTray.exe` and the MSI through **SignPath.io**; for open-source projects the **SignPath Foundation** provides certificate and service free of charge. Until the credentials are configured in the repository, the release produces an unsigned MSI as before; nothing breaks.

Good to know:

- The certificate names **"SignPath Foundation"** as publisher, not the project. Windows shows it that way too.
- Every signing request has to be **approved by hand** in SignPath (a Foundation requirement). A release needs two approvals: first the two EXE files, then the MSI. The release run waits up to an hour per step.
- Only what GitHub Actions built from this repository gets signed. SignPath verifies that itself.

## What the agent checks

- If the running agent is signed, it installs only updates with a **valid signature from the same signer** (name in the certificate). Otherwise the update is aborted and the MSI deleted. The checksum from the server is checked in addition, as before.
- Because the SignPath Foundation signs many projects under the same name, the agent also checks the **UpgradeCode** of a signed MSI. A foreign package, also signed by the Foundation, is rejected.
- A still unsigned agent accepts the first signed update. From then on the rule above applies.
- Optional, in `appsettings.json` in the agent's program folder (or as environment variable `Agent__...`):
  - `Agent:RequireSignedUpdates=true` rejects unsigned updates even on an unsigned agent.
  - `Agent:TrustedSigner="CN=..., O=..., C=US"` additionally allows a specific signer, e.g. when moving to another certificate.

## Container images

Server, updater and Caddy images are signed separately with [cosign](https://docs.sigstore.dev/) (keyless, GitHub OIDC) and carry an SBOM and SLSA provenance, starting with version 0.14.4. The updater verifies the signature before every click update. Details and the command for checking by hand: [Operations](OPERATIONS.md#updates).

## Setting up SignPath (maintainers)

The step-by-step setup (application to the Foundation, GitHub app, artifact configurations in [`.signpath/`](../../.signpath/), secret `SIGNPATH_API_TOKEN`, variable `SIGNPATH_ORGANIZATION_ID`, test signing) is described in the German [SIGNIERUNG.md](../SIGNIERUNG.md#einrichtung-schritt-für-schritt). Conditions of the Foundation: <https://signpath.org/terms>.
