# AGENTS.md

Guidance for AI coding agents working on Deckhand.

## Project

Deckhand is a personal remote control for a Windows 11 PC, used **only on a home LAN**.

- **PC agent:** C# on the current .NET LTS (currently .NET 10), lightweight tray app, running as a normal user (never elevated). No Electron, no web UI, no cloud services.
- **Client (later):** native Android app in Kotlin with XML views, `minSdk 25`. It must run well on a 1 GB RAM phone.
- **Language:** all code, comments, docs, commit messages and UI text in English.

## Milestones

Implement only the requested milestone; do not build ahead into later milestones.

1. **Agent skeleton, HTTPS API and device pairing.** (Done)
2. Launch and close allowlisted apps.
3. Android app.
4. OBS control via `obs-websocket`.
5. Hardware monitoring and WHEA errors.
6. `winget` and extras.

Milestone 1 complete: tray app, HTTPS API, self-signed certificate generated on first run, pairing (short-lived one-time code + certificate fingerprint shown in tray), rate-limited pairing, tokens stored hashed, device revocation, single protected `GET /api/status` endpoint, tests, try-it script.

## Milestone 1 design decisions (keep these invariants)

### Runtime and packaging

- WinForms `NotifyIcon` tray app (`src/Deckhand.Agent`), no main window. One instance per Windows session (named mutex `Local\Deckhand.Agent.SingleInstance`).
- `Deckhand.Core` has no UI/ASP.NET dependencies. `Deckhand.Api` hosts the Minimal API. `Deckhand.Agent` is the composition root.
- Runs fully as the current user. Never require or request elevation. Never modify Windows Firewall; provide the command in docs only.
- Local data lives in `%LOCALAPPDATA%\Deckhand\`:
  - `settings.json` — `port` (default `47470`, configurable while stopped) and `certificateThumbprint`.
  - `devices.json` — paired devices; only SHA-256 hashes of tokens are stored, never plaintext tokens.
- Writes to JSON files go through atomic temp-file + replace (`AtomicFile`).

### Certificate and pinning

- Self-signed certificate `CN=Deckhand Agent`, RSA 2048, SHA-256, **10-year validity**, stored with private key in `CurrentUser\My`; thumbprint in `settings.json`.
- SANs include machine hostname, `localhost`, loopback and current LAN IPv4 addresses at generation time.
- **IP address changes must never regenerate the certificate or break pairing.** Existing usable certificates are always reused regardless of current addresses. Only a missing certificate, missing private key, or expiry replaces it (which requires re-pairing).
- Clients trust by **pinning the SHA-256 certificate fingerprint**, not by CA or hostname validation.
- **UX rule:** the phone must display the fingerprint it observed; the user visually compares it with the PC tray. The user should never have to type the fingerprint. Only after confirmation may the phone send the pairing code.

### Pairing and tokens

- Single active pairing code at a time, 8 characters from `ABCDEFGHJKLMNPQRSTUVWXYZ23456789` (no `I`, `O`, `0`, `1`), displayed as `XXXX-XXXX`.
- Code TTL: **2 minutes**; single use; new code replaces any previous code; closing the pairing dialog clears it.
- **After 5 failed pairing attempts the code is invalidated** even if the correct code is presented later. Invalid device names do not consume the code or count as failed attempts.
- Device name: trimmed, 1-64 characters, no control characters.
- Rate limit: 5 attempts per minute per source IP and 20 per minute globally, sliding window, 429 with `Retry-After`. Blocked attempts are not counted; successful attempts are counted.
- Device token: 256-bit random, base64url (43 chars), returned once in the pairing response. Only its SHA-256 hash (base64) is persisted. Lookup uses fixed-time comparison over hashes.
- Revocation from the tray removes the device and persists immediately; next request with that token gets 401.
- Pairing codes and tokens must never be logged.

### API

- HTTPS only, HTTP/1.1, Kestrel `ListenAnyIP`, default port `47470`, no HTTP listener, no web UI, no CORS, no server header, max request body 16 KB.
- `POST /api/pair` (code + device name → token) is the only unauthenticated endpoint.
- `GET /api/status` is the only protected endpoint in milestone 1: `Authorization: Bearer <token>`; returns agent name/version, server time, device id/name. Missing/invalid/revoked token → `401` JSON with `WWW-Authenticate: Bearer`.
- Error JSON: `{ "error": "...", "message": "..." }`; rate limited adds `retryAfterSeconds`. Do not distinguish wrong vs expired vs invalidated code in HTTP responses (always `401 invalid_code`).
- Unknown routes return 404; HTTP requests to the HTTPS port fail at TLS.

### Tray UI

- Menu: **Pair a device...**, **Devices...**, **Exit**; double-click icon opens pairing.
- Pairing dialog shows LAN URLs (`https://<ip>:<port>`), local loopback URL, live code with countdown, failed-attempt count, multiline fingerprint, copy code/fingerprint, **New code**, **Close**. It polls `PairingService.GetSnapshot()` (state: None/Active/Expired/Invalidated/Consumed).
- Devices dialog lists name, paired time, last used (updates persisted at most once per minute) and supports confirmed revocation.
- `scripts/try-api.ps1` must pin the certificate fingerprint before sending the code/token, support `-Fingerprint` and interactive comparison, and never print the token. Works in PowerShell 7 and Windows PowerShell 5.1.

## Repository layout

```
src/Deckhand.Core/
  Certificates/     CertificateFactory, CertificateService, Fingerprint, ICertificateStore, WindowsCertificateStore
  Configuration/    AgentPaths, AgentSettings, AgentSettingsStore, AtomicFile
  Devices/          DeviceStore, DeviceInfo
  Network/          NetworkAddresses
  Pairing/          PairingService, PairingRateLimiter
  Security/         TokenGenerator
src/Deckhand.Api/   DeckhandServer, DeckhandServerOptions, DeviceTokenAuthenticationHandler, ApiContracts
src/Deckhand.Agent/ Program, TrayApplicationContext, PairingDialog, DevicesDialog, IconFactory
tests/Deckhand.Tests/
scripts/try-api.ps1
```

## Commands

```powershell
dotnet build Deckhand.slnx
dotnet test Deckhand.slnx
dotnet build Deckhand.slnx -c Release
dotnet run --project src/Deckhand.Agent
```

- `TreatWarningsAsErrors` is enabled repo-wide; keep the build warning-free.
- Tests use `ManualTimeProvider`, temp directories and loopback Kestrel with ephemeral ports; they must not require elevation or modify the real certificate store.
- Integration tests disable parallelization within their collection.

## Conventions

- Nullable reference types enabled; file-scoped namespaces; English names/comments/docs.
- Use `TimeProvider` instead of `DateTimeOffset.UtcNow`/`DateTime.UtcNow` in Core/API logic so expiry and rate limits stay testable (UI timers may use wall clock for countdown display).
- Never weaken certificate validation or token hashing for convenience. Never put tokens, pairing codes, private keys or real LAN secrets into logs, fixtures or docs.
- Do not run firewall commands or change firewall rules as part of development.
- When behavior changes, update `README.md`, this file if design-relevant, and tests.
