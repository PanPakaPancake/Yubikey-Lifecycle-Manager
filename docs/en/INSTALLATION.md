# Installation in four steps

**English** · [Deutsch](../INSTALLATION.md)

This guide gets Yubikey Lifecycle Manager running on a Windows PC in about 15 minutes. For a Linux server in your company network, see [Install on a server](#install-on-a-server) below.

The screenshots show the German interface; the platform and the tray app switch to English automatically when your browser or Windows is set to English (or via the language switch at the top right). The English labels are given in the text.

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="../bilder/installation/ablauf-dark.gif">
  <img alt="Flow: start server, set up, install agent, pair" src="../bilder/installation/ablauf-light.gif">
</picture>

## What you need

| | |
|---|---|
| **Windows 10 or 11** | with local administrator rights |
| **[Docker Desktop](https://www.docker.com/products/docker-desktop/)** | installed and running |
| **Microsoft Entra account** | Global Administrator of your tenant, only for the setup |
| **YubiKey 5** | for testing, ideally a key without important passkeys on it |

## 1. Start the server

Open PowerShell (no administrator rights needed) and paste:

```powershell
irm https://raw.githubusercontent.com/PanPakaPancake/Yubikey-Lifecycle-Manager/main/install.ps1 | iex
```

<img alt="PowerShell: the install script downloads everything, starts the platform and prints setup token and passphrase" src="../bilder/installation/powershell.gif" width="860">

The script downloads the released containers and starts everything. Once, Windows asks via UAC whether a certificate may be added: **confirm with Yes**. Browser and agent then trust the address `https://localhost`.

At the end the window shows two values:

- the **setup token**: you need it in the browser in a moment.
- the **backup passphrase**: store it in your password manager now. Without it no backup can be restored.

The browser then opens by itself.

## 2. Set up

At `https://localhost/setup` a wizard guides you through four short steps.

1. **Setup token:** paste the token from the PowerShell window and click **Next**.
2. **Basics:** enter the name of your organization. The address `https://localhost` is already correct.
3. **Sign in with Microsoft** as Global Administrator. The platform then creates everything it needs in Entra by itself: app registration, certificate and permissions (which ones and why: [Permissions and privacy](PERMISSIONS-PRIVACY.md)). This takes up to two minutes.
4. Confirm yourself as the first Owner and sign in with your YubiKey. The platform then recommends printing **recovery codes** right away under **My account → Recovery codes**.

> If your tenant blocks this sign-in, the wizard offers a PowerShell script as an alternative. Details (German): [Operations, section 2](../BETRIEB.md#2-einrichtung-einmalig).

## 3. Install the agent

The agent is a small Windows program. It talks to the plugged-in YubiKey, which a browser alone cannot do.

In the web UI go to **My agent** on the left, click **Download agent** and install the MSI with a double click. The tray icon then appears at the bottom right of the taskbar.

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="../bilder/installation/agent-herunterladen-dark.png">
  <img alt="My agent page with download button and pairing code" src="../bilder/installation/agent-herunterladen-light.png" width="420">
</picture>

> As long as the MSI is not yet code-signed, Windows SmartScreen shows a warning. Click "More info" and "Run anyway".

## 4. Pair

So that the agent knows which platform it belongs to, it is paired once:

1. On the **My agent** page click **Generate pairing code**.
2. Right-click the tray icon and choose **Pair …**.
3. Enter `https://localhost` as server address plus the code. The address is always exactly the one in the browser's address bar.

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="../bilder/installation/koppeln-dark.gif">
  <img alt="Pairing: generate a code in the UI, enter it in the tray, agent is connected" src="../bilder/installation/koppeln-light.gif">
</picture>

When it worked, the tray shows **Connected** and the **My agent** page lists your PC as **online**. Plug in a YubiKey and model, serial number and firmware appear.

**Done.** Next, connect your first customer tenant under **Tenants** (if you did not already connect your own in the wizard) and set up the first key under **Register**.

## Staying up to date

The platform announces new versions itself: a dot next to **Global settings** shows them. Under **Global settings → Version and updates** one click on **Update to … now** is enough. It makes a backup first and rolls back automatically if the new version does not start. The agents on the PCs update themselves afterwards.

Now and then, run the command from step 1 again. It also refreshes the configuration files. Data and settings are kept.

## Troubleshooting

| Problem | Solution |
|---|---|
| The browser warns about the certificate. | The UAC prompt was declined. Run as administrator: `certutil -addstore Root "$env:USERPROFILE\YubikeyLifecycleManager\ylm-root-ca.crt"` |
| The setup token is lost. | In the folder `%USERPROFILE%\YubikeyLifecycleManager`: `docker compose logs server \| findstr Setup-Token` |
| The tray reports an error while pairing. | Enter the address exactly as in the browser, i.e. `https://localhost` without a port. Port 8080 is internal only. Pairing requires confirming as administrator of this PC (UAC prompt). |
| The tray shows "pairing invalid – pair again". | The agent was removed in the UI or the platform was reinstalled. Generate a new code and pair again. |
| The platform does not start. | Is Docker Desktop running? In the install folder check `docker compose ps` and `docker compose logs server`. |

Please report other problems as an [issue on GitHub](https://github.com/PanPakaPancake/Yubikey-Lifecycle-Manager/issues), questions in [Discussions](https://github.com/PanPakaPancake/Yubikey-Lifecycle-Manager/discussions).

## Install on a server

For permanent use in a team the platform belongs on a Linux server in the internal network or behind protected access (ZTNA, VPN). It is not meant to be exposed to the internet.

```bash
curl -fsSL https://raw.githubusercontent.com/PanPakaPancake/Yubikey-Lifecycle-Manager/main/install.sh | sudo bash
```

The script asks for the variant (internal certificate authority, your own certificate or an existing reverse proxy) and the DNS name. Then continue with step 2 above, using the server's address instead of `https://localhost`.

All variants, backups, updates and settings: [Operations](OPERATIONS.md) (summary in English) and [BETRIEB.md](../BETRIEB.md) (complete, German).
