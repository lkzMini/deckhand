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
2. **Launch and close allowlisted apps.** (Done)
3. Android app.
4. OBS control via `obs-websocket`.
5. Hardware monitoring and WHEA errors.
6. `winget` and extras.

Milestone 1 complete: tray app, HTTPS API, self-signed certificate generated on first run, pairing (short-lived one-time code + certificate fingerprint shown in tray), rate-limited pairing, tokens stored hashed, device revocation, single protected `GET /api/status` endpoint, tests, try-it script.

Milestone 2 complete: local `apps.json` allowlist, OBS detection on first run, authenticated app list/launch/close/force-close endpoints, single-instance launch with verified foreground reporting, graceful close policies, explicit force close (forbidden for OBS), extended try script with Windows Credential Manager storage, tests using a fake runtime, manual real-app checklist in `README.md`.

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
- `GET /api/status` is the milestone 1 protected endpoint: `Authorization: Bearer <token>`; returns agent name/version, server time, device id/name. Missing/invalid/revoked token → `401` JSON with `WWW-Authenticate: Bearer`.
- Error JSON: `{ "error": "...", "message": "..." }`; rate limited adds `retryAfterSeconds`. Do not distinguish wrong vs expired vs invalidated code in HTTP responses (always `401 invalid_code`).
- Unknown routes return 404; HTTP requests to the HTTPS port fail at TLS.

### Tray UI

- Menu: **Pair a device...**, **Devices...**, **Exit**; double-click icon opens pairing.
- Pairing dialog shows LAN URLs (`https://<ip>:<port>`), local loopback URL, live code with countdown, failed-attempt count, multiline fingerprint, copy code/fingerprint, **New code**, **Close**. It polls `PairingService.GetSnapshot()` (state: None/Active/Expired/Invalidated/Consumed).
- Devices dialog lists name, paired time, last used (updates persisted at most once per minute) and supports confirmed revocation.
- `scripts/try-api.ps1` must pin the certificate fingerprint before sending the code/token, support `-Fingerprint` and interactive comparison, and never print the token. Works in PowerShell 7 and Windows PowerShell 5.1.

## Milestone 2 design decisions (keep these invariants)

### Allowlist and config

- App allowlist lives only in `%LOCALAPPDATA%\Deckhand\apps.json`; API clients address apps by id only and the API never accepts paths, arguments, environment variables or commands from clients.
- API ids: `claude`, `whatsapp`, `discord`, `obs` (lowercase slug, unique). Local `AppDefinition` fields: `id`, `name`, `launch` (`type`: `msix`+`aumid`, `squirrel`+`updateExe`/`processStart`, `executable`+`path`/`workingDirectory`), `closeBehavior` (`gracefulExit`/`minimizeToTray`/`gracefulOnly`), `allowForceClose`.
- Paths expand `%VAR%` when loaded; generated config keeps `%LOCALAPPDATA%` style templates. Executable launches (OBS) require both an absolute executable path and an absolute working directory (`bin\64bit` for OBS).
- OBS must never be hardcoded to a machine-specific drive/path. Detect it when generating the default config from the Start Menu shortcut (target and "Start in" directory), then uninstall registry, then standard install folders. If not found, omit `obs` from `apps.json` with a clear message to add it manually.
- Claude launches via MSIX AUMID `Claude_pzs8sxrjxfjjc!Claude`; process matching must only match processes under the current package install location, never Claude Code CLI processes under `%LOCALAPPDATA%\Claude-Data`.
- WhatsApp launches via MSIX AUMID `5319275A.WhatsAppDesktop_cv1g1gvanyjgm!App`; it can be running hidden in the tray with no main window (`MainWindowHandle == 0`).
- Discord launches via `%LOCALAPPDATA%\Discord\Update.exe --processStart Discord.exe`; never pin an `app-x.y.z` folder; match `Discord.exe` only under `%LOCALAPPDATA%\Discord\app-*`.
- Claude `closeBehavior` default is conservatively `minimizeToTray` based on bundled evidence; live close behavior was intentionally not tested and must stay documented in the `README.md` manual checklist.

### Launch and close behavior

- Endpoints (all bearer-authenticated): `GET /api/apps`, `POST /api/apps/{id}/launch`, `POST /api/apps/{id}/close`, `POST /api/apps/{id}/force-close` (force close is a separate explicit endpoint).
- Launch a stopped app once → `started`. Launch an already-running app must restore/bring to front or use normal single-instance activation (MSIX/Squirrel), never start a second instance. Report `broughtToFront` only after verifying the app actually reached the foreground; otherwise report `alreadyRunning`. Operations for the same app are serialized.
- Ordinary close: graceful `WM_CLOSE`, wait about 4 seconds, never escalate to termination. Hidden `minimizeToTray` app → `runningInTray` without sending a close message. Outcomes: `closed`, `runningInTray`, `stillRunning`, `alreadyStopped`.
- OBS `closeBehavior` is always `gracefulOnly`, `allowForceClose` is rejected by validation, and runtime force-close for OBS is always forbidden (`403 force_close_not_allowed`), even if config is hand-edited, until milestone 4 can detect recording/streaming.
- **Clients must ask for user confirmation before closing OBS and before any force close.**
- Force close outcomes: `forceClosed`, `alreadyStopped`; terminate only processes owned by that app definition. Unknown ids → `404 app_not_found`; operation failures → `500` sanitized `launch_failed`/`close_failed`/`force_close_failed` with no paths or internal details.
- `GET /api/apps` response items: `id`, `name`, `running`, `closeBehavior`, `forceCloseAllowed`. Launch/close/force-close responses include `id`, `running`, `outcome` using the values above.

### Try script and tests

- `scripts/try-api.ps1` actions: default/`status`, `list`, `launch <id>`, `close <id>`, `force-close <id>`, `forget`. Stores device token and pinned fingerprint in Windows Credential Manager (generic credential target `Deckhand CLI|<server URL>`) for the current Windows user; never prints the token or saves it to files.
- `-Pair` or `-Code` forces fresh pairing. On later runs a changed server fingerprint or a `401` must refuse automatically and instruct re-pairing with `-Pair`. `forget` deletes the stored credential locally.
- Automated tests must never launch, close, force-close or terminate real applications; use the fake runtime. Real-app verification stays in the README manual checklist. Agents must not close or force-close running apps on the user's PC without asking first.

## Repository layout

```
src/Deckhand.Core/
  Apps/             AppDefinition, AppsConfigValidator, AppsConfigStore, DefaultAppsConfig, AppManager, IAppRuntime
  Certificates/     CertificateFactory, CertificateService, Fingerprint, ICertificateStore, WindowsCertificateStore
  Configuration/    AgentPaths, AgentSettings, AgentSettingsStore, AtomicFile
  Devices/          DeviceStore, DeviceInfo
  Network/          NetworkAddresses
  Pairing/          PairingService, PairingRateLimiter
  Security/         TokenGenerator
src/Deckhand.Api/   DeckhandServer, DeckhandServerOptions, DeviceTokenAuthenticationHandler, ApiContracts
src/Deckhand.Agent/ Program, TrayApplicationContext, PairingDialog, DevicesDialog, IconFactory, WindowsAppRuntime, ObsInstallLocator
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
- Do not launch, close or force-close real apps during automated tests or investigation without the user's permission; tests use the fake runtime.
- When behavior changes, update `README.md`, this file if design-relevant, and tests.
