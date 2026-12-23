# Deckhand

Deckhand is a personal remote control for a Windows 11 PC, used only on a home LAN.

- **PC agent (this repository, milestones 1-2):** C# on .NET 10 (LTS), a lightweight Windows Forms tray app running as a normal user. No Electron, no web UI, no cloud services, no elevation.
- **Android client (milestone 3):** native Kotlin app with XML views, `minSdk 25`, designed to run well on a 1 GB RAM phone.

**Current status:** milestones 1 and 2 are complete: agent skeleton, HTTPS API and device pairing; launch and close allowlisted apps. Later milestones are not implemented yet.

## Requirements

- Windows 11 (Windows 10 should also work)
- [.NET SDK 10.0](https://dotnet.microsoft.com/) to build and run from source

## Build, test and run

```powershell
dotnet build Deckhand.slnx
dotnet test Deckhand.slnx
dotnet run --project src/Deckhand.Agent
```

For a Release build:

```powershell
dotnet build Deckhand.slnx -c Release
.\src\Deckhand.Agent\bin\Release\net10.0-windows\Deckhand.Agent.exe
```

The agent has no console window; it runs in the notification area (system tray). Only one instance can run per Windows session.

## Repository layout

| Path | Purpose |
| --- | --- |
| `src/Deckhand.Core` | Pairing, device tokens, certificate handling, settings, app allowlist/config and launch/close orchestration. No UI or HTTP dependencies. |
| `src/Deckhand.Api` | ASP.NET Core Minimal API host: HTTPS, pairing endpoint, app endpoints, bearer authentication, status endpoint. |
| `src/Deckhand.Agent` | WinForms tray app: composition root, pairing dialog, devices/revocation dialog, Windows app runtime and OBS detection. |
| `tests/Deckhand.Tests` | xUnit unit tests and Kestrel HTTPS integration tests (apps use a fake runtime; no real apps are touched). |
| `scripts/try-api.ps1` | Small script to pair and call the API from this PC with certificate pinning and Credential Manager token storage. |

## First run and local data

On first run the agent:

1. Creates `%LOCALAPPDATA%\Deckhand\settings.json` with the default port `47470`.
2. Creates a self-signed HTTPS certificate and stores it with its private key in the current user's certificate store (`CurrentUser\My`, subject `CN=Deckhand Agent`). No administrator rights are needed.
3. Creates `%LOCALAPPDATA%\Deckhand\apps.json` with the default app allowlist (Claude, WhatsApp, Discord and, when detected, OBS Studio). If OBS is not found, it is left out and a message explains how to add it.
4. Starts the HTTPS-only API on all interfaces at port `47470`.

Files and state:

| Location | Contents |
| --- | --- |
| `%LOCALAPPDATA%\Deckhand\settings.json` | `port` and `certificateThumbprint`. Managed by the agent; `port` is user-editable while the agent is stopped. |
| `%LOCALAPPDATA%\Deckhand\devices.json` | Paired devices. Contains only SHA-256 hashes of device tokens, never the tokens themselves. |
| `%LOCALAPPDATA%\Deckhand\apps.json` | Local app allowlist (ids, names, launch definitions, close behavior and force-close permission). Never written by API clients. |
| `Cert:\CurrentUser\My` | The agent certificate and private key (referenced by `certificateThumbprint` in settings). |

### Changing the port

1. Exit Deckhand from the tray menu.
2. Edit `%LOCALAPPDATA%\Deckhand\settings.json` and change `"port"` (valid range 1-65535).
3. Update the firewall rule if you created one, then start Deckhand again.

If the configured port is already in use, the agent shows an error and exits.

## Tray app

Right-click the tray icon:

- **Pair a device...** opens the pairing dialog (double-clicking the icon does the same).
- **Devices...** lists paired devices with name, pairing time and last API use, and lets you revoke a device. Revocation invalidates its token immediately.
- **Exit** stops the API and exits.

The pairing dialog shows:

- LAN addresses to enter on the phone, for example `Wi-Fi: https://192.168.1.23:47470` (plus `This PC only: https://127.0.0.1:47470` for local testing).
- A one-time pairing code (`XXXX-XXXX`), valid for 2 minutes.
- The certificate's SHA-256 fingerprint, formatted over two lines.

Pairing rules:

- The code is single-use and expires after 2 minutes. "New code" replaces it immediately.
- **5 failed pairing attempts invalidate the code**, even if the correct code is supplied afterwards. Generate a new code to continue. The source IP has also used its 5-per-minute rate limit at that point, so it may need to wait for the rate-limit window to pass before trying a new code.
- Closing the dialog clears the active code.
- Pairing attempts are rate-limited to **5 per minute per source IP** and **20 per minute globally** (`429` with `Retry-After`).

## Pairing flow and certificate pinning

The certificate is generated once on first run and has a **10-year validity**. It is reused on every restart. **An IP address change never regenerates the certificate and never breaks existing pairings.** It is only replaced if it is missing, expired, or its private key is unusable; after replacement, devices must pair again.

The client trusts the server by **pinning the certificate fingerprint**, not by a public CA or by hostname. That is why a LAN IP change keeps working: the client already knows the pinned certificate.

Intended Android client flow (milestone 3) and the rule the client must follow:

1. On the PC, open **Pair a device...** in the tray. A new code, addresses and the fingerprint are shown.
2. On the phone, connect to the PC address and enter the one-time code. The phone reads the certificate offered by the server and **displays its SHA-256 fingerprint on screen**.
3. The user **visually compares** the fingerprint shown on the phone with the one in the PC tray. **The user never types the fingerprint.**
4. If they match, the user confirms on the phone. The phone pins that fingerprint and only then sends the pairing code over the pinned TLS connection.
5. The server returns a per-device token once. The phone stores it and sends `Authorization: Bearer <token>` on later requests, always requiring the pinned certificate.
6. If the fingerprint does not match, the phone refuses to continue and sends nothing.

The pairing code may still be typed on the phone (it is short and single-use). The fingerprint is never typed.

Because the certificate is pinned, its Subject Alternative Names (machine hostname and LAN IPv4 addresses known at generation time) are informational: a client that pins the fingerprint accepts the certificate even if the PC's IP address later changes. Replacing the certificate changes the fingerprint and requires re-pairing.

## Allowlisted apps

The agent can launch and close only apps listed in the local allowlist `%LOCALAPPDATA%\Deckhand\apps.json`. API clients address apps by **id only**; the API never accepts paths, arguments, environment variables or commands from a client.

On first run the agent generates `apps.json` with:

| Id | Name | Launch definition | Close behavior | Force close |
| --- | --- | --- | --- | --- |
| `claude` | Claude | MSIX AUMID `Claude_pzs8sxrjxfjjc!Claude` | `minimizeToTray` | allowed |
| `whatsapp` | WhatsApp | MSIX AUMID `5319275A.WhatsAppDesktop_cv1g1gvanyjgm!App` | `minimizeToTray` | allowed |
| `discord` | Discord | `%LOCALAPPDATA%\Discord\Update.exe --processStart Discord.exe` | `minimizeToTray` | allowed |
| `obs` | OBS Studio | detected `obs64.exe` path and its working directory | `gracefulOnly` | **forbidden** |

OBS is detected at generation time from the Start Menu shortcut (preferred; its target and "Start in" directory are used), then uninstall registry entries, then standard install folders. No machine-specific path is hardcoded. If OBS is not found, the `obs` entry is omitted and the agent shows a message; add it manually to `apps.json` later if you install or move OBS. A classic executable app requires both `path` and `workingDirectory`; OBS must run with its `bin\64bit` working directory.

Generated config shape:

```json
{
  "apps": [
    {
      "id": "claude",
      "name": "Claude",
      "launch": { "type": "msix", "aumid": "Claude_pzs8sxrjxfjjc!Claude" },
      "closeBehavior": "minimizeToTray",
      "allowForceClose": true
    },
    {
      "id": "discord",
      "name": "Discord",
      "launch": {
        "type": "squirrel",
        "updateExe": "%LOCALAPPDATA%\\Discord\\Update.exe",
        "processStart": "Discord.exe"
      },
      "closeBehavior": "minimizeToTray",
      "allowForceClose": true
    },
    {
      "id": "obs",
      "name": "OBS Studio",
      "launch": {
        "type": "executable",
        "path": "C:\\Program Files\\obs-studio\\bin\\64bit\\obs64.exe",
        "workingDirectory": "C:\\Program Files\\obs-studio\\bin\\64bit"
      },
      "closeBehavior": "gracefulOnly",
      "allowForceClose": false
    }
  ]
}
```

Rules:

- Ids are lowercase slugs (`a-z`, digits, hyphens), unique, max 32 characters. Names are 1-64 characters.
- `launch.type` is `msix` (`aumid`), `squirrel` (`updateExe` plus a plain executable filename in `processStart`), or `executable` (`path` plus `workingDirectory`).
- Environment variables such as `%LOCALAPPDATA%` in paths are expanded when loaded; generated files keep the variable form. Paths must resolve to absolute paths.
- `closeBehavior`: `minimizeToTray` (closing hides the window and the app may stay running in the tray), `gracefulExit` (closing should exit), or `gracefulOnly` (close never escalates; used for OBS).
- `allowForceClose` can never be enabled for `obs` or for any `gracefulOnly` app; validation rejects it at startup.
- Process detection is scoped to the app's own install location:
  - MSIX apps match only processes under the installed package directory (so Claude Code CLI processes under `%LOCALAPPDATA%\Claude-Data` are never treated as Claude desktop).
  - Discord matches `Discord.exe` only under `%LOCALAPPDATA%\Discord\app-*`; it launches via the stable `Update.exe --processStart Discord.exe` path, never a pinned `app-x.y.z` folder.
  - Executable apps match only the configured executable path.

### Launch and close behavior

- **Launch:** if the app is stopped, it starts once and the response is `started`. If it is already running, the agent tries to restore/foreground the existing window (or surface a tray-hidden app through its normal MSIX/Squirrel single-instance activation). It reports `broughtToFront` **only after verifying a window of the app actually reached the foreground**; otherwise it reports `alreadyRunning`. It never starts a second instance for an already-running app.
- **Close (ordinary):** if the app is stopped, the response is `alreadyStopped`. For a `minimizeToTray` app that is already hidden in the tray, the response is `runningInTray` without sending a close message. Otherwise the agent posts `WM_CLOSE` to the app's main window and waits up to about 4 seconds. If the process exits, the response is `closed`. If it stays running, the response is `runningInTray` for `minimizeToTray` apps or `stillRunning` for `gracefulExit`/`gracefulOnly` apps. **Ordinary close never escalates to termination.**
- **Force close:** only through the separate explicit endpoint. For allowed apps it terminates only the processes that belong to that app's definition and returns `forceClosed` (or `alreadyStopped`). Requesting force close for OBS returns `403 force_close_not_allowed` and never terminates it. **Clients must ask the user for confirmation before closing OBS and before any force close.** OBS force close stays forbidden until milestone 4 can detect recording/streaming.
- Claude's default `closeBehavior` is conservatively set to `minimizeToTray`: its bundled text says closing the window usually leaves it running in the system tray. This was not live-verified during implementation; see the manual checklist below.

## API

- HTTPS only on port `47470` by default, HTTP/1.1, all interfaces. There is no HTTP listener, no web UI and no CORS.
- JSON request/response bodies, camelCase property names. Maximum request body size is 16 KB.

### `POST /api/pair`

Unprotected by token; protected by the one-time code, failure limits and rate limits.

Request:

```json
{
  "code": "ABCD-EFGH",
  "deviceName": "Pixel 8"
}
```

- `code`: the code shown in the tray. Case, spaces and hyphens are ignored.
- `deviceName`: 1-64 characters after trimming, no control characters.

Success: `200 OK`

```json
{
  "token": "<43-character base64url token>",
  "deviceId": "9f2c...",
  "deviceName": "Pixel 8"
}
```

The token is returned only once. The PC stores only its SHA-256 hash.

Errors:

| Status | `error` | Meaning |
| --- | --- | --- |
| `400` | `invalid_device_name` | Missing, empty, too long or control characters in `deviceName`. Does not consume the code or count as a failed attempt. |
| `401` | `invalid_code` | Wrong, expired, consumed, invalidated or missing code. Wrong attempts count towards the 5-failure limit. |
| `429` | `rate_limited` | Per-IP or global rate limit exceeded. Includes `Retry-After` header and `retryAfterSeconds` in the body. |

### `GET /api/status`

Protected endpoint. Requires `Authorization: Bearer <token>`. It returns agent and device status.

Success: `200 OK`

```json
{
  "status": "ok",
  "agent": {
    "name": "Deckhand Agent",
    "version": "0.1.0"
  },
  "serverTimeUtc": "2026-12-23T03:16:04.5162555+00:00",
  "device": {
    "id": "9f2c...",
    "name": "Pixel 8"
  }
}
```

Missing, malformed, unknown or revoked tokens return `401 Unauthorized` with `WWW-Authenticate: Bearer` and body:

```json
{
  "error": "unauthorized",
  "message": "A valid device token is required."
}
```

### App endpoints

All app endpoints are protected by `Authorization: Bearer <token>`; the same `401 unauthorized` rules apply. They accept **no client-supplied launch/command data**: only the app id in the URL path is used, and request bodies (if any) are ignored. Ids are matched against the local allowlist.

#### `GET /api/apps`

Lists the allowlist with current state and policies:

```json
{
  "apps": [
    {
      "id": "claude",
      "name": "Claude",
      "running": true,
      "closeBehavior": "minimizeToTray",
      "forceCloseAllowed": true
    },
    {
      "id": "obs",
      "name": "OBS Studio",
      "running": false,
      "closeBehavior": "gracefulOnly",
      "forceCloseAllowed": false
    }
  ]
}
```

#### `POST /api/apps/{id}/launch`

Starts a stopped app or surfaces an already-running app. No request body is required.

```json
{
  "id": "claude",
  "running": true,
  "outcome": "started"
}
```

`outcome` is `started`, `broughtToFront` (only after foreground verification) or `alreadyRunning` (already running but could not be verified in the foreground; never starts a second instance).

#### `POST /api/apps/{id}/close`

Requests an ordinary graceful close (`WM_CLOSE`) and never force-terminates. No request body is required.

```json
{
  "id": "discord",
  "running": true,
  "outcome": "runningInTray"
}
```

`outcome` is `closed`, `runningInTray`, `stillRunning` or `alreadyStopped`.

#### `POST /api/apps/{id}/force-close`

Explicit force close for apps configured with `allowForceClose` (never OBS). Clients must ask the user for confirmation before calling this. No request body is required.

```json
{
  "id": "claude",
  "running": false,
  "outcome": "forceClosed"
}
```

`outcome` is `forceClosed` or `alreadyStopped`.

#### App endpoint errors

| Status | `error` | Meaning |
| --- | --- | --- |
| `401` | `unauthorized` | Missing, malformed, unknown or revoked device token. |
| `403` | `force_close_not_allowed` | Force close is forbidden for this app (always for OBS). |
| `404` | `app_not_found` | The id is not in the local allowlist. |
| `500` | `launch_failed`, `close_failed`, `force_close_failed` | Sanitized operation failure; no paths or internal exception details are returned. |

## Try it from this PC

1. Start the agent and open **Pair a device...** in the tray.
2. In a terminal in this repository, run:

```powershell
pwsh .\scripts\try-api.ps1
```

Windows PowerShell 5.1 works too:

```powershell
powershell -File .\scripts\try-api.ps1
```

### First run (pairing)

1. Connects with TLS and prints the SHA-256 fingerprint offered by the server.
2. Asks you to confirm it matches the tray fingerprint. Nothing is sent if you answer no. You can pass `-Fingerprint` (for example copied with **Copy fingerprint**) to have the script check it automatically; a mismatch aborts before anything is sent.
3. Prompts for the one-time code (or pass `-Code ABCD-EFGH`).
4. Calls `POST /api/pair` over a connection that only accepts the pinned fingerprint.
5. Stores the issued token and pinned fingerprint in **Windows Credential Manager** as a generic credential named `Deckhand CLI|<server URL>` for the current Windows user. The token is never printed or written to a file.
6. Calls the requested action (default `status`).

### Later runs (stored credential)

The script reads the stored credential and checks the server's offered certificate fingerprint against the stored pin before sending anything.

- If the fingerprint changed or does not match the pin, the script refuses, sends nothing and tells you to re-pair with `-Pair`.
- If the server answers `401`, the script refuses, does not retry or re-pair automatically, and tells you the token was revoked or invalid and to use `-Pair`.
- `-Pair` (or supplying `-Code`) forces a fresh pairing flow and replaces the stored credential after it succeeds. Re-pairing creates a new device entry on the PC; revoke the old one in **Devices...** if needed.
- If you cancel or mismatch the fingerprint, the existing credential is left untouched.

### Actions

| Command | Calls |
| --- | --- |
| `pwsh .\scripts\try-api.ps1` or `... status` | `GET /api/status` |
| `pwsh .\scripts\try-api.ps1 list` | `GET /api/apps` |
| `pwsh .\scripts\try-api.ps1 launch <id>` | `POST /api/apps/<id>/launch` |
| `pwsh .\scripts\try-api.ps1 close <id>` | `POST /api/apps/<id>/close` |
| `pwsh .\scripts\try-api.ps1 force-close <id>` | `POST /api/apps/<id>/force-close` |
| `pwsh .\scripts\try-api.ps1 forget` | Deletes the stored credential locally (no server request) |

Example first pairing and launch (PowerShell 7):

```powershell
pwsh .\scripts\try-api.ps1 launch claude -Server https://127.0.0.1:47470 -Fingerprint "<copied fingerprint>" -Code ABCD-EFGH
```

Then repeat actions without pairing again:

```powershell
pwsh .\scripts\try-api.ps1 list
pwsh .\scripts\try-api.ps1 close discord
pwsh .\scripts\try-api.ps1 forget
```

The script pairs as `Deckhand CLI (<COMPUTERNAME>)` by default; override with `-DeviceName`. The new device appears in **Devices...** in the tray, where you can revoke it. Calling the API from this PC over loopback does not require a firewall rule.

## Manual real-app test checklist

Automated tests never launch, close or terminate real apps; they use a fake runtime. Run this checklist yourself after the build, on a PC with the real apps installed. **Confirm before closing OBS and before any force close; Closing Claude, Discord or WhatsApp may hide them in the tray rather than exit, and force close discards unsaved state.** If an app is in use, skip that item and test later.

1. Start the agent. Verify `%LOCALAPPDATA%\Deckhand\apps.json` was created and includes `claude`, `whatsapp`, `discord` and (if OBS is installed) `obs` with the real detected `obs64.exe` path and `workingDirectory`. If OBS was not found, confirm the explanatory message was shown and add OBS manually if desired.
2. Pair the try script as above and run `list`. Confirm running flags match which apps are actually running and OBS shows `gracefulOnly` with `forceCloseAllowed: false`.
3. For each allowed app:
   - Launch it while stopped (`launch <id>`): expect `started` and one app instance/window appears.
   - Launch it again while running: expect `broughtToFront` if its window actually came to the foreground, otherwise `alreadyRunning`; confirm no second instance was started (check Task Manager or repeat `list`).
   - Check that Claude Code CLI processes are not reported as Claude desktop and that `close claude` targets only the desktop app window.
4. Ordinary close checks (accept that a tray app stays running):
   - Open Claude's main window and run `close claude`. **Record the actual result** (this was not live-tested during implementation): expected `runningInTray` if Claude hides in the tray and keeps running, `closed` if it actually exits. If it actually exits, update its `closeBehavior` in `apps.json` to `gracefulExit` if you prefer the exact policy; both keep the agent's reported running state accurate.
   - `close claude` again while it is hidden in the tray: expect `runningInTray` and no window pops up.
   - Repeat the visible-window and hidden-tray checks for WhatsApp and Discord: expect `closed` if the app exits, otherwise `runningInTray`; verify no process was force-terminated.
   - For OBS, make sure nothing is recording or streaming first. Run `close obs` with its main window open: expect `closed` (normal OBS exit) or `stillRunning` if a window/dialog remains; verify the agent never terminates it.
   - Run `force-close obs`: expect HTTP 403 / `force_close_not_allowed`, and OBS stays running. This is enforced even if you edit `apps.json`.
   - Only when you intentionally want to discard state: run `force-close` on a running Claude/WhatsApp/Discord and verify the app processes are gone and `list` reports `running: false`.
5. Revoke the `Deckhand CLI` device in the tray **Devices...**, then run `list`: expect the script to report HTTP 401 and tell you to re-pair with `-Pair`. Run `forget` and confirm it removes the stored credential. Re-pair with `-Pair` and confirm a new token works; revoke any leftover old `Deckhand CLI` device entry if you don't need it.
6. Restart the agent and confirm `apps.json` is reused (no duplicate config or OBS warning) and existing device tokens still work while the certificate stays the same.

## Firewall for phone access

The agent **does not modify Windows Firewall and never asks for elevation**. Windows may show its own prompt the first time the agent listens; allow **Private networks only**.

To create the rule explicitly (recommended), run an elevated PowerShell in the repository root after building Release:

```powershell
$exe = (Resolve-Path .\src\Deckhand.Agent\bin\Release\net10.0-windows\Deckhand.Agent.exe).Path
New-NetFirewallRule -DisplayName "Deckhand Agent" -Direction Inbound -Action Allow `
  -Program $exe -Protocol TCP -LocalPort 47470 -Profile Private -RemoteAddress LocalSubnet
```

- `-Profile Private` and `-RemoteAddress LocalSubnet` restrict access to the home/private network and local subnet only.
- If you changed the port in `settings.json`, also change `-LocalPort`.
- If you publish or move the executable, update `-Program`; the rule only applies to that exact executable path.
- Remove it later with `Remove-NetFirewallRule -DisplayName "Deckhand Agent"`.

This command is intentionally **not** run by the build, tests, or agent.

## Tests

`dotnet test Deckhand.slnx` runs 69 tests. None of them launch, close or terminate real applications; all app tests use an in-memory fake runtime.

- **PairingServiceTests:** code format, single use, normalization, expiry, wrong-code counting, invalidation after 5 failed attempts, replacement by a new code, device name validation, clearing.
- **PairingRateLimiterTests:** per-source limit, global limit, sliding window recovery, rejected attempts not counted.
- **DeviceStoreTests:** tokens stored only as hashes, reload persistence, authentication, last-used updates, revocation, malformed file rejection.
- **CertificateTests:** 10-year self-signed certificate with SANs and server-auth EKU, fingerprint formatting, reuse when IP addresses change, replacement when expired, settings defaults/validation.
- **AppsConfigTests:** default config generation with and without detected OBS, generated `apps.json` template and environment-variable expansion, malformed config rejection, duplicate/invalid ids, launch validation, OBS/gracefulOnly force-close rejection.
- **AppManagerTests:** running state/policies, launch once vs foreground-verified `broughtToFront` vs `alreadyRunning`, activation for tray-hidden apps, OBS graceful-only, sanitized failures, ordinary close never force-terminates, explicit force close policy and OBS rejection.
- **ApiIntegrationTests:** real Kestrel HTTPS server with pinned certificate: pair then status, 401 cases, revocation, code invalidation after 5 failures and 429 rate limiting, invalid device names, unknown code.
- **AppApiIntegrationTests:** app endpoint auth, allowlist state/policies, launch/close/force-close responses and outcomes, OBS force-close 403, sanitized launch errors, unknown ids, client bodies/query ignored, ordinary close never force-terminates.

## Security notes

- Device tokens are 256-bit random values, encoded as base64url without padding. Only SHA-256 token hashes are written to disk.
- Pairing codes are 8 characters from a 32-character unambiguous alphabet (40 bits), in memory only, never logged.
- Codes and tokens are never logged. The API is HTTPS only with the generated certificate.
- The app allowlist lives only in local `%LOCALAPPDATA%\Deckhand\apps.json`; API clients can address apps by id only and cannot supply paths, arguments, environment variables or commands. Process detection and force close are scoped to each app's own install definition, and OBS force close is always forbidden.
- `scripts/try-api.ps1` stores its device token and pinned fingerprint as a generic Windows Credential Manager entry for the current Windows user (never in files or printed output). Treat the Windows account as trusted, and revoke unused devices from the tray.
- Pairing is intentionally simple for a home LAN; do not expose the port to the internet or to untrusted networks.

## Milestones

1. **Agent skeleton, HTTPS API and device pairing.** Done: tray app, HTTPS API, self-signed certificate, pairing with code, rate limiting, hashed tokens, revocation, status endpoint, tests, try-it script.
2. **Launch and close allowlisted apps.** Done: local `apps.json` allowlist, OBS detection at first run, authenticated app endpoints, single-instance launch/foreground verification, graceful close policies, explicit force close with OBS forbidden, extended try script with Credential Manager storage, tests and manual real-app checklist.
3. Android app (Kotlin, XML views, `minSdk 25`, 1 GB RAM friendly).
4. OBS control via `obs-websocket`.
5. Hardware monitoring and WHEA errors.
6. `winget` and extras.
