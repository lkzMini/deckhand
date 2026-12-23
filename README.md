# Deckhand

Deckhand is a personal remote control for a Windows 11 PC, used only on a home LAN.

- **PC agent (this repository, milestone 1):** C# on .NET 10 (LTS), a lightweight Windows Forms tray app running as a normal user. No Electron, no web UI, no cloud services, no elevation.
- **Android client (milestone 3):** native Kotlin app with XML views, `minSdk 25`, designed to run well on a 1 GB RAM phone.

**Current status:** milestone 1 is complete: agent skeleton, HTTPS API and device pairing. Later milestones are not implemented yet.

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
| `src/Deckhand.Core` | Pairing, device tokens, certificate handling, settings and storage. No UI or HTTP dependencies. |
| `src/Deckhand.Api` | ASP.NET Core Minimal API host: HTTPS, pairing endpoint, bearer authentication, status endpoint. |
| `src/Deckhand.Agent` | WinForms tray app: composition root, pairing dialog, devices/revocation dialog. |
| `tests/Deckhand.Tests` | xUnit unit tests and Kestrel HTTPS integration tests. |
| `scripts/try-api.ps1` | Small script to pair and call the API from this PC with certificate pinning. |

## First run and local data

On first run the agent:

1. Creates `%LOCALAPPDATA%\Deckhand\settings.json` with the default port `47470`.
2. Creates a self-signed HTTPS certificate and stores it with its private key in the current user's certificate store (`CurrentUser\My`, subject `CN=Deckhand Agent`). No administrator rights are needed.
3. Starts the HTTPS-only API on all interfaces at port `47470`.

Files and state:

| Location | Contents |
| --- | --- |
| `%LOCALAPPDATA%\Deckhand\settings.json` | `port` and `certificateThumbprint`. Managed by the agent; `port` is user-editable while the agent is stopped. |
| `%LOCALAPPDATA%\Deckhand\devices.json` | Paired devices. Contains only SHA-256 hashes of device tokens, never the tokens themselves. |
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

Protected endpoint. Requires `Authorization: Bearer <token>`. This is the only protected endpoint in milestone 1.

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

The script:

1. Connects with TLS and prints the SHA-256 fingerprint offered by the server.
2. Asks you to confirm it matches the tray fingerprint. Nothing is sent if you answer no. You can also pass `-Fingerprint` (for example copied with **Copy fingerprint**) to have the script check it automatically; a mismatch aborts before anything is sent.
3. Prompts for the one-time code (or pass `-Code ABCD-EFGH`).
4. Calls `POST /api/pair` over a connection that only accepts the pinned fingerprint, keeps the token in memory (it is not printed or saved), then calls `GET /api/status` and prints the JSON response.

Example:

```powershell
pwsh .\scripts\try-api.ps1 -Server https://127.0.0.1:47470 -Code ABCD-EFGH
```

The script pairs as `Deckhand CLI (<COMPUTERNAME>)` by default; override with `-DeviceName`. The new device appears in **Devices...** in the tray, where you can revoke it. Calling the API from this PC over loopback does not require a firewall rule.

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

`dotnet test Deckhand.slnx` runs 29 tests:

- **PairingServiceTests:** code format, single use, normalization, expiry, wrong-code counting, invalidation after 5 failed attempts, replacement by a new code, device name validation, clearing.
- **PairingRateLimiterTests:** per-source limit, global limit, sliding window recovery, rejected attempts not counted.
- **DeviceStoreTests:** tokens stored only as hashes, reload persistence, authentication, last-used updates, revocation, malformed file rejection.
- **CertificateTests:** 10-year self-signed certificate with SANs and server-auth EKU, fingerprint formatting, reuse when IP addresses change, replacement when expired, settings defaults/validation.
- **ApiIntegrationTests:** real Kestrel HTTPS server with pinned certificate: pair then status, 401 cases, revocation, code invalidation after 5 failures and 429 rate limiting, invalid device names, unknown code.

## Security notes

- Device tokens are 256-bit random values, encoded as base64url without padding. Only SHA-256 token hashes are written to disk.
- Pairing codes are 8 characters from a 32-character unambiguous alphabet (40 bits), in memory only, never logged.
- Codes and tokens are never logged. The API is HTTPS only with the generated certificate.
- Pairing is intentionally simple for a home LAN; do not expose the port to the internet or to untrusted networks.

## Milestones

1. **Agent skeleton, HTTPS API and device pairing.** Done: tray app, HTTPS API, self-signed certificate, pairing with code, rate limiting, hashed tokens, revocation, status endpoint, tests, try-it script.
2. Launch and close allowlisted apps.
3. Android app (Kotlin, XML views, `minSdk 25`, 1 GB RAM friendly).
4. OBS control via `obs-websocket`.
5. Hardware monitoring and WHEA errors.
6. `winget` and extras.
