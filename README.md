# Deckhand

Deckhand is a personal remote control for a Windows 11 PC, used only on a home LAN.

- **PC agent:** C# on .NET 10 (LTS), a lightweight Windows Forms tray app with a WinUI 3 window, running as a normal user. No Electron, no web UI, no cloud services, no elevation.
- **Android client (`android/`):** native Kotlin app with XML views, `minSdk 25`, designed to run well on a 1 GB RAM phone.

**Current status:** all six milestones are complete: agent skeleton, HTTPS API and device pairing; launch and close allowlisted apps; native Android app; OBS stream deck; hardware monitor; app updates, power, audio, sharing and stream mode.

## Requirements

- Windows 11 (Windows 10 should also work)
- [.NET SDK 10.0](https://dotnet.microsoft.com/) to build and run the PC agent
- For the Android app: JDK 17 or newer (Android Studio's bundled JBR works), Android SDK platform 35 and build-tools. No Android Studio project step is required; the Gradle wrapper builds the app from the command line.

## Build, test and run

### PC agent

```powershell
dotnet build Deckhand.slnx
dotnet test Deckhand.slnx
dotnet run --project src\Deckhand.Agent
```

For a Release build and run (this is the executable path used in the firewall command below):

```powershell
dotnet build Deckhand.slnx -c Release
.\src\Deckhand.Agent\bin\Release\net10.0-windows\Deckhand.Agent.exe
```

The agent has no console window; it runs in the notification area (system tray). Only one instance can run per Windows session.

### Android app

The app lives in `android/` (Gradle wrapper 8.7, Android Gradle Plugin 8.5.2, Kotlin 2.0.20, `compileSdk`/`targetSdk` 35, `minSdk` 25). It uses framework XML views and APIs only: no Compose, no AndroidX/Material runtime dependencies and no Google Play Services. JVM tests use JUnit 4 and `org.json`. The first build downloads the Gradle distribution and test dependencies.

In PowerShell, point Gradle at a JDK 17+ and the Android SDK, then build and check:

```powershell
$env:JAVA_HOME = 'D:\Program Files\Android\Android Studio\jbr'   # any JDK 17+ works
$env:ANDROID_HOME = "$env:LOCALAPPDATA\Android\Sdk"               # your SDK path
cd android
.\gradlew.bat testDebugUnitTest
.\gradlew.bat lintDebug
.\gradlew.bat assembleDebug
```

`lintDebug` must stay clean (`No issues found`); it checks API 25 compatibility and catches accidental use of newer APIs. The debug APK is written to `android\app\build\outputs\apk\debug\app-debug.apk`.

From the repository root, install on a device or emulator with `adb`:

```powershell
& "$env:LOCALAPPDATA\Android\Sdk\platform-tools\adb.exe" devices
& "$env:LOCALAPPDATA\Android\Sdk\platform-tools\adb.exe" -s <device-serial> install -r android\app\build\outputs\apk\debug\app-debug.apk
```

Always pass `-s <device-serial>` when more than one device or emulator is attached, and confirm which device to install on before running the install command. Then open **Deckhand** on the device (or run `adb -s <device-serial> shell am start -n com.deckhand.app/.MainActivity`).

The primary test device is the 1 GB RAM Moto G (Android 7.1 / API 25). An API 35 emulator verifies newer edge-to-edge/layout behavior only; it does **not** prove API 25 compatibility, so check on the API 25 device as well.

## Repository layout

| Path | Purpose |
| --- | --- |
| `src/Deckhand.Core` | Pairing, device tokens, certificate handling, settings, app allowlist/config, launch/close orchestration, the OBS client, hardware monitoring, winget, power, sharing and stream mode. No UI or HTTP dependencies. |
| `src/Deckhand.Api` | ASP.NET Core Minimal API host: HTTPS, pairing endpoint, app endpoints, bearer authentication, status endpoint. |
| `src/Deckhand.App` | WinUI 3 window opened from the tray; the build copies it to `app\` next to the agent. |
| `src/Deckhand.Agent` | WinForms tray app: composition root, control pipe, installed-app scan, icons, Windows app runtime, OBS detection and hardware readings that need no elevation. |
| `src/Deckhand.SensorService` | Optional, separate elevated Windows service that only publishes temperatures on a local pipe. |
| `tests/Deckhand.Tests` | xUnit unit tests and Kestrel HTTPS integration tests (apps use a fake runtime; no real apps are touched). |
| `scripts/install-sensor-service.ps1` | Installs or removes the optional sensor service (run it elevated). |
| `scripts/try-api.ps1` | Small script to pair and call the API from this PC with certificate pinning and Credential Manager token storage. |
| `android/` | Native Android app (`com.deckhand.app`): `core/` pure Kotlin logic with JVM tests, `platform/` Android transport/Keystore/controller, activities/XML layouts including `layout-sw600dp` tablet variants. |

## First run and local data

On first run the agent:

1. Creates `%LOCALAPPDATA%\Deckhand\settings.json` with the default port `47470`.
2. Creates a self-signed HTTPS certificate and stores it with its private key in the current user's certificate store (`CurrentUser\My`, subject `CN=Deckhand Agent`). No administrator rights are needed.
3. Creates `%LOCALAPPDATA%\Deckhand\apps.json`. No app is preselected: the only entry is OBS Studio, when detected, because the OBS screen needs it. If OBS is not found, a message explains how to add it.
4. Starts the HTTPS-only API on all interfaces at port `47470`.

Files and state:

| Location | Contents |
| --- | --- |
| `%LOCALAPPDATA%\Deckhand\settings.json` | `port` and `certificateThumbprint`. Managed by the agent; `port` is user-editable while the agent is stopped. |
| `%LOCALAPPDATA%\Deckhand\devices.json` | Paired devices. Contains only SHA-256 hashes of device tokens, never the tokens themselves. |
| `%LOCALAPPDATA%\Deckhand\apps.json` | Local app allowlist (ids, names, launch definitions, close behavior and force-close permission). Never written by API clients. |
| `%LOCALAPPDATA%\Deckhand\obs.json` | OBS WebSocket password, encrypted with DPAPI for the current Windows user. Created only when you save a password in the Deckhand window. |
| `%LOCALAPPDATA%\Deckhand\obsdeck.json` | Order, names and visibility of the scenes, audio inputs and actions on devices. |
| `%LOCALAPPDATA%\Deckhand\streammode.json` | Scene name and app ids for stream mode. Created when you save them in the Deckhand window. |
| `Cert:\CurrentUser\My` | The agent certificate and private key (referenced by `certificateThumbprint` in settings). |

### Changing the port

Use **Settings > Port** in the Deckhand window; the agent restarts. Then update the firewall rule and the address on your devices.

If the configured port is already in use, the Status page says so.

## Tray icon and Deckhand window

The tray icon shows the state by color: green all good, amber needs attention, red not working, gray starting. Its menu has **Open Deckhand** (also a click on the icon), **Pair a device...**, **Exit**, and **Cancel restart/shutdown** while a phone has asked for one.

The window (`app\Deckhand.App.exe`, WinUI 3) is a separate process that only runs while open. It talks to the agent over a named pipe that only your Windows account can open; the agent stays the only writer of settings.

- **Status:** agent, firewall rule and network profile (read only), OBS, sensor service and paired devices with last seen. Problems say how to fix them; the window never changes the firewall itself.
- **Apps:** tick installed apps (nothing is preselected), add a program, folder or web link, set name, icon and arguments, drag to reorder.
- **OBS deck:** reorder, rename and hide scenes, audio inputs and actions, and set up stream mode.
- **Devices:** pair a device and revoke devices. Revocation invalidates the token immediately.
- **Settings:** Start with Windows (off by default; one entry under `HKCU\Software\Microsoft\Windows\CurrentVersion\Run`), OBS password (never shown again), sensor service instructions, port and the first-run guide.

The first-run guide opens on a new setup: pair a device, connect OBS, choose apps.

The pairing panel shows the LAN addresses, a one-time code (`XXXX-XXXX`, valid for 2 minutes) and the certificate's SHA-256 fingerprint.

Pairing rules:

- The code is single-use and expires after 2 minutes. "New code" replaces it immediately.
- **5 failed pairing attempts invalidate the code**, even if the correct code is supplied afterwards. Generate a new code to continue. The source IP has also used its 5-per-minute rate limit at that point, so it may need to wait for the rate-limit window to pass before trying a new code.
- Closing the pairing panel or leaving the page clears the active code.
- Pairing attempts are rate-limited to **5 per minute per source IP** and **20 per minute globally** (`429` with `Retry-After`).

## Pairing flow and certificate pinning

The certificate is generated once on first run and has a **10-year validity**. It is reused on every restart. **An IP address change never regenerates the certificate and never breaks existing pairings.** It is only replaced if it is missing, expired, or its private key is unusable; after replacement, devices must pair again.

The client trusts the server by **pinning the certificate fingerprint**, not by a public CA or by hostname. That is why a LAN IP change keeps working: the client already knows the pinned certificate.

Intended Android client flow (milestone 3) and the rule the client must follow:

1. On the PC, choose **Pair a device...** in the tray menu. A new code, addresses and the fingerprint are shown.
2. On the phone, connect to the PC address and enter the one-time code. The phone reads the certificate offered by the server and **displays its SHA-256 fingerprint on screen**.
3. The user **visually compares** the fingerprint shown on the phone with the one in the Deckhand window. **The user never types the fingerprint.**
4. If they match, the user confirms on the phone. The phone pins that fingerprint and only then sends the pairing code over the pinned TLS connection.
5. The server returns a per-device token once. The phone stores it and sends `Authorization: Bearer <token>` on later requests, always requiring the pinned certificate.
6. If the fingerprint does not match, the phone refuses to continue and sends nothing.

The pairing code may still be typed on the phone (it is short and single-use). The fingerprint is never typed.

Because the certificate is pinned, its Subject Alternative Names (machine hostname and LAN IPv4 addresses known at generation time) are informational: a client that pins the fingerprint accepts the certificate even if the PC's IP address later changes. Replacing the certificate changes the fingerprint and requires re-pairing.

## Allowlisted apps

The agent can launch and close only apps listed in the local allowlist `%LOCALAPPDATA%\Deckhand\apps.json`. API clients address apps by **id only**; the API never accepts paths, arguments, environment variables or commands from a client.

A new `apps.json` contains only OBS. Version 1 files are upgraded on start and a copy is kept as `apps.json.v1.bak`. The list order is the order devices show. These are examples of entries:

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
- Custom actions are launch-only and are never tracked or closed: `command` (absolute `.exe` `path`, fixed `arguments`, never OBS), `folder` (absolute `path`) and `url` (`http`/`https` `url`).
- Environment variables such as `%LOCALAPPDATA%` in paths are expanded when loaded; generated files keep the variable form. Paths must resolve to absolute paths.
- `closeBehavior`: `minimizeToTray` (closing hides the window and the app may stay running in the tray), `gracefulExit` (closing should exit), or `gracefulOnly` (close never escalates; used for OBS).
- `allowForceClose` can never be enabled for `obs` or for any `gracefulOnly` app; validation rejects it at startup.
- Process detection is scoped to the app's own install location:
  - MSIX apps match only processes under the installed package directory (so Claude Code CLI processes under `%LOCALAPPDATA%\Claude-Data` are never treated as Claude desktop).
  - Discord matches `Discord.exe` only directly inside a version folder of `%LOCALAPPDATA%\Discord` (`app-x.y.z` or `phoenix-x.y.z`), never the launcher stub in the root; it launches via the stable `Update.exe --processStart Discord.exe` path, never a pinned `app-x.y.z` folder.
  - Executable apps match only the configured executable path.

### Launch and close behavior

- **Launch:** if the app is stopped, it starts once and the response is `started`. If it is already running, the agent tries to restore/foreground the existing window (or surface a tray-hidden app through its normal MSIX/Squirrel single-instance activation). It reports `broughtToFront` **only after verifying a window of the app actually reached the foreground**; otherwise it reports `alreadyRunning`. It never starts a second instance for an already-running app.
- **Close (ordinary):** if the app is stopped, the response is `alreadyStopped`. For a `minimizeToTray` app that is already hidden in the tray, the response is `runningInTray` without sending a close message. Otherwise the agent posts `WM_CLOSE` to the app's main window and waits up to about 4 seconds. If the process exits, the response is `closed`. If it stays running, the response is `runningInTray` for `minimizeToTray` apps or `stillRunning` for `gracefulExit`/`gracefulOnly` apps. **Ordinary close never escalates to termination.**
- **Force close:** only through the separate explicit endpoint. For allowed apps it terminates only the processes that belong to that app's definition and returns `forceClosed` (or `alreadyStopped`). Requesting force close for OBS returns `403 force_close_not_allowed` and never terminates it, whatever its state. **Clients must ask the user for confirmation before closing OBS and before any force close.**
- **Closing OBS:** right before sending the close message the agent asks OBS for its state. It refuses (`409`) while OBS is streaming, connecting a stream, recording or paused, while the replay buffer or the virtual camera is active, and whenever the state cannot be verified (no password, wrong password, WebSocket server disabled). OBS itself would otherwise open an "outputs are active" question on the PC that nobody is there to answer; the replay buffer may hold unsaved footage and the virtual camera may be feeding a call.
- An `apps.json` entry that points to `obs64.exe` under another id keeps all OBS protections.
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

- `code`: the code shown in the Deckhand window. Case, spaces and hyphens are ignored.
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
      "forceCloseAllowed": true,
      "kind": "app"
    },
    {
      "id": "obs",
      "name": "OBS Studio",
      "running": false,
      "closeBehavior": "gracefulOnly",
      "forceCloseAllowed": false,
      "kind": "obs"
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
| `409` | `obs_streaming`, `obs_recording`, `obs_replay_buffer_active`, `obs_virtual_camera_active`, `obs_state_unverified` | OBS was not asked to close because it is busy or its state could not be verified. |
| `404` | `app_not_found` | The id is not in the local allowlist. |
| `500` | `launch_failed`, `close_failed`, `force_close_failed` | Sanitized operation failure; no paths or internal exception details are returned. |

### OBS endpoints

All require the bearer token. The agent talks to OBS only at `127.0.0.1:4455` with obs-websocket 5.x. Every route is one fixed operation; there is no way to send an arbitrary OBS request. Scene and input ids are opaque values from the state response and are resolved against the live OBS lists.

| Endpoint | Action |
| --- | --- |
| `GET /api/obs` | Current state |
| `POST /api/obs/record/start`, `/record/pause`, `/record/resume` | Recording |
| `POST /api/obs/record/stop` | Stop recording; needs `{ "confirm": true }` |
| `POST /api/obs/stream/start`, `/stream/stop` | Streaming; both need `{ "confirm": true }` |
| `POST /api/obs/scenes/{id}/activate` | Switch the program scene |
| `POST /api/obs/inputs/{id}/mute`, `/unmute` | Mute an audio input |
| `POST /api/obs/stream-mode/start` | Start OBS, select the scene and start the apps chosen in the Deckhand window; never starts the stream |

`inputs` lists what the OBS audio mixer shows: audio sources in the program output, not hidden in the mixer, and for window, game and browser sources only with their audio option ticked. `actions` (`stream`, `record`, `pause`, `streamMode`) and the order and names of scenes and inputs follow `obsdeck.json`.

Commands are idempotent (starting a running recording does nothing) and return the same body as `GET /api/obs`:

```json
{
  "connection": "connected",
  "streamMode": { "configured": true, "running": false, "steps": [] },
  "stream": { "active": false, "reconnecting": false, "durationMs": 0 },
  "record": { "active": true, "paused": false, "durationMs": 754000 },
  "virtualCameraActive": false,
  "currentSceneId": "5c412a262086b9701cda0630",
  "scenes": [{ "id": "5c412a262086b9701cda0630", "name": "Game" }],
  "inputs": [{ "id": "25d21617e095d7cc24f52542", "name": "Mic/Aux", "muted": false }],
  "actions": [{ "id": "stream" }, { "id": "record" }, { "id": "pause" }, { "id": "streamMode" }]
}
```

`connection` is `connected`, `notRunning`, `passwordRequired`, `authenticationFailed` or `unavailable`; the fields after `streamMode` are present only when connected. While stream mode runs, and for two minutes after, `steps` lists each part with `name`, `status` (`pending`, `running`, `done`, `failed`) and an `error` code. `replayBufferActive` and `virtualCameraActive` are omitted when OBS does not have that output available.

| Status | `error` | Meaning |
| --- | --- | --- |
| `400` | `confirmation_required` | The request lacked `{ "confirm": true }`. Clients must ask the user first. |
| `404` | `obs_scene_not_found`, `obs_input_not_found` | The id is not in OBS any more. |
| `409` | `obs_not_recording`, `obs_request_failed` | OBS cannot do that now. |
| `409` | `stream_mode_not_configured`, `stream_mode_no_obs`, `obs_streaming`, `obs_recording` | Stream mode cannot run. |
| `503` | `obs_not_running`, `obs_password_required`, `obs_authentication_failed`, `obs_unavailable` | No usable OBS connection; nothing was sent. |
| `503` | `obs_result_unknown` | The connection was lost after sending the command. It is not repeated. |

### `GET /api/monitor`

Requires the bearer token. Read-only. The PC takes a sample only when a client asks, so nothing runs while no phone shows the monitor.

```json
{
  "alertLevel": "normal",
  "cpu": { "loadPercent": 12.6 },
  "gpu": { "name": "AMD Radeon RX 9070 XT", "loadPercent": 3 },
  "memory": { "usedBytes": 8589934592, "totalBytes": 34276966400 },
  "disks": [
    { "name": "C:", "usedBytes": 429496729600, "totalBytes": 998579896320, "activePercent": 4.2, "readBytesPerSecond": 2048, "writeBytesPerSecond": 0 }
  ],
  "network": { "receivedBytesPerSecond": 1572864, "sentBytesPerSecond": 5120 },
  "temperatures": [
    { "name": "GPU Core", "kind": "gpu", "celsius": 54, "level": "normal" }
  ],
  "sensorService": "notRunning",
  "whea": { "available": true, "level": "normal", "recentErrors": 0, "recentCorrected": 0, "events": [] }
}
```

- Levels are `normal`, `warning` and `critical`. Temperature limits: CPU and GPU 85/95 °C, GPU hot spot 95/105 °C, GPU memory 100/108 °C, drives 70/80 °C. Motherboard sensors are shown but never raise an alert, because their names and scaling are unreliable.
- `sensorService` is `connected`, `driverMissing` (the service runs but PawnIO is not installed) or `notRunning`. Without the service, CPU and drive temperatures are missing and everything else works.
- `whea` lists up to 20 Windows hardware error events from the last 30 days. `recentErrors` and `recentCorrected` count the last 7 days and raise a critical or a warning alert. `available: false` means the log could not be read, which is not the same as no errors.
- `gpu` is omitted when no supported GPU is found.

### Power, audio and sharing

All require the bearer token. Power and audio commands return the same body as `GET /api/pc`:

```json
{
  "power": { "pending": { "action": "restart", "secondsRemaining": 23 } },
  "audio": { "output": { "percent": 35, "muted": false }, "microphone": { "muted": true } }
}
```

| Endpoint | Action |
| --- | --- |
| `GET /api/pc` | Current state |
| `POST /api/power/lock`, `/sleep`, `/restart`, `/shutdown` | All need `{ "confirm": true }` |
| `POST /api/power/cancel` | Cancel a pending action |
| `POST /api/audio/volume` | `{ "percent": 0-100 }`, default output device |
| `POST /api/audio/mute`, `/unmute` | Output |
| `POST /api/audio/microphone/mute`, `/unmute` | Default microphones (recording and calls) |
| `POST /api/audio/media/play-pause`, `/next`, `/previous`, `/stop` | Media keys |
| `POST /api/share/link` | `{ "url": "https://..." }`, opens in the default browser |
| `POST /api/share/text` | `{ "text": "..." }`, replaces the clipboard (up to 4000 characters) |

- Restart and shutdown wait **30 seconds** and can be cancelled from the phone or the tray. They never force apps to close, so an app with unsaved work can hold them; Windows then shows its usual screen on the PC.
- Sleep, restart and shutdown are refused (`409`) in the same cases as closing OBS, and while an app upgrade runs. This is checked again when the 30 seconds are over; `power.lastFailure` then says why nothing happened.
- Only complete `http` and `https` links without user name or password are opened. Everything else is `400 invalid_link`.
- Other errors: `confirmation_required`, `invalid_volume`, `invalid_text` (`400`); `power_action_pending`, `upgrade_running`, `nothing_to_cancel`, `audio_device_missing` (`409`); `power_failed`, `audio_failed`, `share_failed` (`500`).

### App upgrades (winget)

| Endpoint | Action |
| --- | --- |
| `GET /api/winget` | Last list and progress |
| `POST /api/winget/scan` | Look for pending upgrades in the `winget` source |
| `POST /api/winget/upgrade` | `{ "ids": ["7zip.7zip"], "confirm": true, "confirmAll": false }` |
| `POST /api/winget/cancel` | Skip the upgrades that have not started |

- Only ids from the last scan are accepted. Selecting every pending upgrade also needs `confirmAll` (`400 confirm_all_required` otherwise); the app asks a second time.
- Upgrades run one after another with fixed arguments. A running installer is never interrupted.
- The agent is not elevated. Installers that need it show the normal UAC prompt **on the PC**, and you approve it there. A declined or expired prompt marks only that app as failed.
- OBS is upgraded only while it is closed. Other running apps may be closed by their own installers.
- winget has no machine-readable output, so its table is parsed. Rows that are not fully understood are left out.
- Errors: `winget_busy` and `winget_selection_invalid` (`409`).

### Optional sensor service

Windows gives CPU, motherboard and drive temperatures only to administrators, and CPU temperatures also need the [PawnIO](https://pawnio.eu) driver. The tray agent never runs elevated, so those readings come from a small separate service. It runs as LocalSystem, takes no input at all, and writes readings to a local named pipe that only your Windows account can open and that refuses network logons.

Build it from a normal PowerShell:

```powershell
dotnet publish src\Deckhand.SensorService -c Release -o artifacts\sensor-service
```

Then, from an **elevated** PowerShell in the repository root:

```powershell
powershell -ExecutionPolicy Bypass -File scripts\install-sensor-service.ps1
```

The script copies the files to `C:\Program Files\Deckhand\SensorService`, checks that normal users cannot change them, and creates the automatic service `DeckhandSensors`. If you elevate with a different administrator account, add `-UserName 'PC\you'` with the account that runs the agent. Repeat both steps to update it. To remove it:

```powershell
powershell -ExecutionPolicy Bypass -File scripts\install-sensor-service.ps1 -Uninstall
```

The script never installs PawnIO; it only tells you whether it is present.

### Set up OBS

1. In OBS open **Tools > WebSocket Server Settings**, tick **Enable WebSocket server**, keep port `4455` and authentication enabled.
2. Use **Show Connect Info** to copy the password.
3. In the Deckhand window choose **Settings > OBS connection > Set password** and paste it. The connection is tested right away.

The password is encrypted with DPAPI for your Windows account, is never logged and is never part of an API response.

## Try it from this PC

1. Start the agent and choose **Pair a device...** in the tray menu.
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
2. Asks you to confirm it matches the tray fingerprint. Nothing is sent if you answer no. You can pass `-Fingerprint` (for example copied from the pairing panel) to have the script check it automatically; a mismatch aborts before anything is sent.
3. Prompts for the one-time code (or pass `-Code ABCD-EFGH`).
4. Calls `POST /api/pair` over a connection that only accepts the pinned fingerprint.
5. Stores the issued token and pinned fingerprint in **Windows Credential Manager** as a generic credential named `Deckhand CLI|<server URL>` for the current Windows user. The token is never printed or written to a file.
6. Calls the requested action (default `status`).

### Later runs (stored credential)

The script reads the stored credential and checks the server's offered certificate fingerprint against the stored pin before sending anything.

- If the fingerprint changed or does not match the pin, the script refuses, sends nothing and tells you to re-pair with `-Pair`.
- If the server answers `401`, the script refuses, does not retry or re-pair automatically, and tells you the token was revoked or invalid and to use `-Pair`.
- `-Pair` (or supplying `-Code`) forces a fresh pairing flow and replaces the stored credential after it succeeds. Re-pairing creates a new device entry on the PC; revoke the old one in the **Devices** page if needed.
- If you cancel or mismatch the fingerprint, the existing credential is left untouched.

### Actions

| Command | Calls |
| --- | --- |
| `pwsh .\scripts\try-api.ps1` or `... status` | `GET /api/status` |
| `pwsh .\scripts\try-api.ps1 list` | `GET /api/apps` |
| `pwsh .\scripts\try-api.ps1 launch <id>` | `POST /api/apps/<id>/launch` |
| `pwsh .\scripts\try-api.ps1 close <id>` | `POST /api/apps/<id>/close` |
| `pwsh .\scripts\try-api.ps1 force-close <id>` | `POST /api/apps/<id>/force-close` |
| `pwsh .\scripts\try-api.ps1 obs`, `monitor`, `pc` or `updates` | `GET /api/obs`, `/api/monitor`, `/api/pc` or `/api/winget` (read-only) |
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

The script pairs as `Deckhand CLI (<COMPUTERNAME>)` by default; override with `-DeviceName`. The new device appears in **Devices** in the Deckhand window, where you can revoke it. Calling the API from this PC over loopback does not require a firewall rule.

## Manual real-app test checklist

Automated tests never launch, close or terminate real apps; they use a fake runtime. Run this checklist yourself after the build, on a PC with the real apps installed. **Confirm before closing OBS and before any force close; Closing Claude, Discord or WhatsApp may hide them in the tray rather than exit, and force close discards unsaved state.** If an app is in use, skip that item and test later.

For milestone 3 verification on a real device, use **only OBS** for real launch/close actions. Claude, WhatsApp and Discord are left untouched (listed read-only) because they are in constant use; verify their presence, state and buttons from the list only. Automated Android tests never touch any real app.

1. Start the Release agent as a normal user. Verify `%LOCALAPPDATA%\Deckhand\apps.json` was created and includes `claude`, `whatsapp`, `discord` and (if OBS is installed) `obs` with the real detected `obs64.exe` path and `workingDirectory`. If OBS was not found, confirm the explanatory message was shown and add OBS manually if desired.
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
5. Revoke the `Deckhand CLI` device on the **Devices** page, then run `list`: expect the script to report HTTP 401 and tell you to re-pair with `-Pair`. Run `forget` and confirm it removes the stored credential. Re-pair with `-Pair` and confirm a new token works; revoke any leftover old `Deckhand CLI` device entry if you don't need it.
6. Restart the agent and confirm `apps.json` is reused (no duplicate config or OBS warning) and existing device tokens still work while the certificate stays the same.

## Android app

The Android client is a native Kotlin app in `android/` (`com.deckhand.app`). It is intentionally small and framework-only: no Compose, no AndroidX runtime libraries, no Google Play Services. `core/` holds pure Kotlin, JVM-tested logic (fingerprint/hex, address parsing, JSON codec, error mapping, encrypted session store abstraction, pairing state machine and action policies). `platform/` holds the Android glue: a raw `SSLSocket` HTTPS/1.1 transport, Android Keystore AES-GCM encryption, private `SharedPreferences`, and an application-scoped controller that survives activity recreation.

### Screens and behavior

- **Pairing screen:** enter the PC IP/host, port (default `47470`), the one-time code from the tray, and a device name; tap **Fetch certificate**. The phone opens a TLS connection and reads only the server's leaf certificate SHA-256 fingerprint; no HTTP request, code or token is sent. Compare the displayed fingerprint with the PC tray, then tap **Confirm & pair**. Only then does the phone open a new connection pinned to that fingerprint and send `POST /api/pair`. A fingerprint mismatch or untrusted certificate aborts before any HTTP bytes are written. The code is single-use on the PC; if it expired or was invalidated, create a new code in the tray.
- **Four tabs:** OBS, Apps, PC, Monitor, with a connection chip next to the title and a settings (Connection) button.
- **OBS (main screen):** everything about OBS. Stream and Record, the other actions chosen on the PC, scenes, audio, and **Close OBS** (confirmed; disabled while an output runs). Starting or stopping a stream and stopping a recording ask for confirmation; if the state changes while the dialog is open, the dialog closes instead of doing something else. When OBS is closed the screen offers **Launch OBS** and, if set up, **Stream mode**, which never starts the stream. If the PC stops answering, the last tiles stay visible but disabled.
- **Apps:** an icon grid of what is configured on the PC, in that order; OBS is not listed. Tap opens an app, hold shows Bring to front, Close and (only if allowed) Force close. The list is read each time the screen opens, with the refresh button in the header, and again when the PC says an app is no longer on it.
- **PC:** volume, mute, media keys, lock, app updates, send to PC, and a separate **Power** screen with Sleep, Restart and Shut down, each confirmed.
- **Monitor:** CPU, GPU, memory, temperatures, network, disks and hardware errors, polled only while visible.
- **App updates** (from PC): check for winget updates, select apps and update them after a confirmation, with progress for each one. Updating everything asks twice.
- **Send to PC** (from PC, or from the share menu of any Android app): open a link on the PC or copy text to its clipboard. Nothing is sent until you tap a button.
- **Connection:** change the PC IP/host or port without re-pairing, or start a new pairing. The device token and pinned certificate fingerprint are preserved. If the new address presents a different certificate, the request is refused before the token is sent and the app tells you to pair again.
- **Pair again** (on the Connection screen) starts a fresh pairing flow and replaces the saved session on success.
- **No background polling:** the deck reads the state about once per second, only while it is visible, over one kept-alive pinned TLS connection that is closed when you leave it. It slows down while the PC does not answer and stops when the token was revoked or the certificate changed. The app list is loaded once when the Apps screen becomes visible (or on explicit **Refresh**, after an address change, or after pairing). A failed load stays failed until **Refresh** is tapped; rotating the screen does not auto-retry or duplicate requests. Pairing observation, pairing confirmation and app actions keep their single-flight state in the application-scoped controller, and a pending action confirmation survives rotation.

### Android pairing and storage

1. On the PC tray, open **Pair a device...** to show the PC address(es), one-time code and SHA-256 fingerprint.
2. On the phone, open **Deckhand**, enter the PC's LAN IP/host and port, the code, and a device name, then tap **Fetch certificate**.
3. Compare the fingerprint on the phone with the fingerprint in the PC tray. The fingerprint is never typed on the phone.
4. If they match, tap **Confirm & pair**. The code is sent only after this confirmation over a connection pinned to the observed fingerprint.
5. On success, the token is encrypted with an AES-256-GCM key stored in the Android Keystore; only the IV and ciphertext (hex) plus the pinned fingerprint, address and device metadata are kept in private `SharedPreferences` (`MODE_PRIVATE`). The plaintext token and pairing code are never logged, never written to storage, and the code field is excluded from saved instance state and rotated/cleared when not needed.

If the stored token can no longer be decrypted (for example, the Keystore key was lost), the app clears the saved session and asks you to pair again. Android backup and device transfer are disabled for this app's data (`allowBackup=false` plus explicit exclusion rules), so the encrypted token is not copied to backups.

### Error handling

Clear messages distinguish an unknown host, connection refused (agent not running or wrong port), timeout, no route, TLS failure, certificate pin mismatch (nothing is sent), revoked/invalid token (`401`, pair again), invalid/expired pairing code (`401`, create a new code), OBS force close forbidden (`403`, never offered in UI), unknown app (`404`), rate limiting (`429` with retry seconds) and sanitized agent failures. The app never echoes internal server paths or exception details.

### Android manual verification checklist

Run this after installing the debug APK on the device (use `adb -s <serial>`). **Real actions are only tested with OBS.** Never launch, close or force-close Claude, Discord or WhatsApp during milestone 3 testing; for those, only confirm they appear in the list with the correct running/stopped state and that their buttons are enabled/disabled sensibly. Ask which device to install on before running `adb install`.

1. Make sure the phone and PC are on the same private home network, the PC network profile is **Private**, the Release agent is running, and the firewall rule (see below) allows TCP `47470` only on Private/LocalSubnet. Test `Get-NetConnectionProfile` on the PC first.
2. Open the app with no saved session: it opens the pairing screen. Verify invalid address/code messages are clear; verify the fingerprint appears only after **Fetch certificate**, that cancelling sends nothing, and that rotating on the confirmation screen keeps the pending fingerprint (no code is sent until you confirm).
3. Open **Pair a device...** in the tray, enter the LAN IP, code and device name on the phone, fetch the certificate and confirm the fingerprint matches the tray. Confirm pairing succeeds; the device appears in the **Devices** page. Verify the app shows the app list and that `obs` shows `gracefulOnly` with **no Force close** button; Claude/WhatsApp/Discord show read-only state and buttons without being launched or closed.
4. Rotate the phone on the main screen and during an in-progress action/confirmation; confirm no duplicate requests are sent (server log or device list) and the UI recovers with correct busy/state. Rotate during pairing observation/confirmation and confirm pairing is not duplicated or lost.
5. Use **Refresh** to reload the list; stop the agent and tap **Refresh** to see the clear connection-refused message; start it again and confirm **Refresh** recovers. If OBS is installed and stopped, tap **Launch** for OBS (only OBS) and confirm the PC opens it; tap **Close** for OBS, verify the confirmation dialog mentions recording/streaming, cancel once and then confirm when nothing is recording. Confirm ordinary close never force-terminates OBS, and **Force close** is never offered for OBS.
6. Use **Connection** to change e.g. between the PC's LAN IP and hostname (same certificate): the list still loads and no re-pairing is needed. Point it at an unreachable address/port and confirm clear errors; then restore the correct address. Revoke the device on the **Devices** page, tap **Refresh**, and confirm the app reports the token is revoked and asks you to pair again with **Pair again** on the Connection screen.
7. Confirm the app does not poll in the background: leave it on another screen or press Home, watch PC/server activity (or Wi-Fi/data usage), and verify no repeated requests until you return/refresh. Check that the token never appears in logcat (`adb -s <serial> logcat`) or in saved app data in plaintext.

### OBS deck verification checklist

Do this with OBS only, and never start a real stream just to test.

1. With OBS closed, open the deck: it says OBS is not running. Tap **Launch OBS** and wait for the tiles.
2. Without a saved password the deck explains where to enter it. Save a wrong one, then the right one, in the tray.
3. Switch scenes and mute or unmute inputs from the phone, then change them in OBS: the tiles follow within about a second.
4. Tap **Stream** and cancel the dialog. Nothing must happen in OBS.
5. Record a short clip: start, pause, resume, stop with confirmation. While it records, **Close** for OBS on the Apps screen must be refused. Repeat the refusal with the replay buffer and the virtual camera running.
6. Turn Wi-Fi off on the phone: the tiles dim and stop reacting. Turn it on: they recover by themselves.

### Monitor verification checklist

1. Open **Monitor** and compare CPU, memory, disk and network with Task Manager; small differences are normal.
2. Without the sensor service the banner says that CPU and drive temperatures are missing; the rest keeps working.
3. Install the sensor service, wait a few seconds and check that CPU and drive temperatures appear. Stop the `DeckhandSensors` service: they disappear and the banner returns.
4. Tap **Hardware errors** and compare it with Event Viewer (System log, source WHEA-Logger).

### PC controls verification checklist

Automated tests use fakes for all of this, so check it once by hand. Save your work first.

1. **Volume and mute:** move the slider, mute and unmute the sound and the microphone, and compare with Windows Settings. Try the media keys while something plays.
2. **Send to PC:** share a web page from the phone browser to Deckhand and tap **Open link**. Copy a text and paste it on the PC.
3. **Lock** the PC and unlock it.
4. **Restart, cancelled:** ask for a restart and cancel it on the phone. Repeat and cancel it from the tray.
5. **Restart, sleep and shut down** for real when it suits you. With OBS recording, all three must be refused.
6. **App updates:** check for updates, pick one small app and update it. Approve the UAC prompt on the PC if it appears. Decline one to see the error.
7. **Stream mode:** set it up in the tray with OBS open, close OBS, then tap **Start stream mode**. OBS opens with your scene and your apps start; the stream stays off.
8. **Start with Windows:** turn it on in the tray, sign out and in again, and check that the icon appears.

## Firewall for phone access

The agent **does not modify Windows Firewall and never asks for elevation**. Windows may show its own prompt the first time the agent listens; allow **Private networks only**.

### Check the network profile is Private first

The firewall command below uses `-Profile Private`. If Windows classifies the active network as Public, the rule will not apply and the phone cannot connect. Check in PowerShell:

```powershell
Get-NetConnectionProfile
```

Find the active Wi-Fi or Ethernet adapter and confirm it shows `NetworkCategory : Private`. If it shows `Public`, change that network to a private network in Windows Settings (Network & internet), then run the command again. The agent, build and tests never change firewall or network settings.

### Create the rule (Release agent, elevated PowerShell)

Build the PC agent in Release first (`dotnet build Deckhand.slnx -c Release`), then run this in an elevated PowerShell from the repository root:

```powershell
$exe = (Resolve-Path .\src\Deckhand.Agent\bin\Release\net10.0-windows\Deckhand.Agent.exe).Path
New-NetFirewallRule -DisplayName "Deckhand Agent" -Direction Inbound -Action Allow `
  -Program $exe -Protocol TCP -LocalPort 47470 -Profile Private -RemoteAddress LocalSubnet
```

- `-Profile Private` and `-RemoteAddress LocalSubnet` restrict access to the home/private network and local subnet only.
- If you changed the port in `settings.json`, also change `-LocalPort`.
- If you publish or move the executable, update `-Program`; the rule only applies to that exact executable path. Running the agent from `bin\Debug` instead of `bin\Release` uses a different executable path and will not match this rule.
- Remove it later with `Remove-NetFirewallRule -DisplayName "Deckhand Agent"`.

This command is intentionally **not** run by the build, tests, or agent.

## Tests

`dotnet test Deckhand.slnx` runs the .NET tests. None of them launch, close or terminate real applications; all app tests use an in-memory fake runtime.

`android\gradlew.bat testDebugUnitTest` runs the JVM tests for the Kotlin logic and the TLS transport (no Android device required): fingerprint/hex normalization and matching, server address validation, JSON request/response/error codecs and action outcome checks, error message mapping, encrypted session storage/address preservation/decrypt-failure reset, pairing confirmation gating/single-flight/save/failure/cancel, action availability/confirmation policies and duplicate-action gating. Lint checks the Android code/resources/API 25 compatibility.

- **PairingServiceTests:** code format, single use, normalization, expiry, wrong-code counting, invalidation after 5 failed attempts, replacement by a new code, device name validation, clearing.
- **PairingRateLimiterTests:** per-source limit, global limit, sliding window recovery, rejected attempts not counted.
- **DeviceStoreTests:** tokens stored only as hashes, reload persistence, authentication, last-used updates, revocation, malformed file rejection.
- **CertificateTests:** 10-year self-signed certificate with SANs and server-auth EKU, fingerprint formatting, reuse when IP addresses change, replacement when expired, settings defaults/validation.
- **AppsConfigTests:** default config generation with and without detected OBS, generated `apps.json` template and environment-variable expansion, malformed config rejection, duplicate/invalid ids, launch validation, OBS/gracefulOnly force-close rejection.
- **AppManagerTests:** running state/policies, launch once vs foreground-verified `broughtToFront` vs `alreadyRunning`, activation for tray-hidden apps, OBS graceful-only, sanitized failures, ordinary close never force-terminates, explicit force close policy and OBS rejection.
- **ObsServiceTests, ObsApiIntegrationTests:** the real WebSocket client against a fake obs-websocket 5.x server: authentication, state, fixed commands, confirmations, reconnects, and every reason to refuse closing OBS.
- **ApiIntegrationTests:** real Kestrel HTTPS server with pinned certificate: pair then status, 401 cases, revocation, code invalidation after 5 failures and 429 rate limiting, invalid device names, unknown code.
- **MonitorTests:** sampling, caching, alert limits, WHEA history, missing sources, the monitor endpoint, and the sensor pipe over a real local pipe.
- **PowerServiceTests, WingetTests, PcApiIntegrationTests:** cancel window, OBS and upgrade checks, table parsing, selection rules, exit codes, link and text validation, stream mode, authentication and confirmation of every route. All of them use fakes: nothing is locked, restarted, opened or installed.
- **AppApiIntegrationTests:** app endpoint auth, allowlist state/policies, launch/close/force-close responses and outcomes, OBS force-close 403, sanitized launch errors, unknown ids, client bodies/query ignored, ordinary close never force-terminates.

## Security notes

- Device tokens are 256-bit random values, encoded as base64url without padding. Only SHA-256 token hashes are written to disk.
- Pairing codes are 8 characters from a 32-character unambiguous alphabet (40 bits), in memory only, never logged.
- Codes and tokens are never logged. The API is HTTPS only with the generated certificate.
- The app allowlist lives only in local `%LOCALAPPDATA%\Deckhand\apps.json`; API clients can address apps by id only and cannot supply paths, arguments, environment variables or commands. Process detection and force close are scoped to each app's own install definition, and OBS force close is always forbidden.
- `scripts/try-api.ps1` stores its device token and pinned fingerprint as a generic Windows Credential Manager entry for the current Windows user (never in files or printed output). Treat the Windows account as trusted, and revoke unused devices from the tray.
- The Android app pins the certificate fingerprint the user confirmed and refuses certificate changes before sending any token or code; token and code are never logged or saved in plaintext. The token is encrypted with a non-exportable AES-GCM Android Keystore key and stored in private SharedPreferences with backups/device transfer disabled. The one-time code is not stored or restored across rotation, and the app sends no pairing code until the user confirms the displayed fingerprint. Android uses TLS without hostname verification by design (the pinned certificate fingerprint is the identity, so PC IP changes keep working).
- Links from the phone are opened only if they are plain `http` or `https`; the validated address is passed to the default browser and never to a command line. Any paired phone can replace the PC clipboard, but none can read it.
- winget and `shutdown.exe` are started by full path, without a shell, with fixed arguments. The only variable part is a package id from the PC's own list.
- The optional sensor service is the only elevated part. It accepts no input, its pipe is outbound-only and limited to one Windows account, and the agent only trusts a pipe owned by SYSTEM.
- Pairing is intentionally simple for a home LAN; do not expose the port to the internet or to untrusted networks.

## Milestones

1. **Agent skeleton, HTTPS API and device pairing.** Done: tray app, HTTPS API, self-signed certificate, pairing with code, rate limiting, hashed tokens, revocation, status endpoint, tests, try-it script.
2. **Launch and close allowlisted apps.** Done: local `apps.json` allowlist, OBS detection at first run, authenticated app endpoints, single-instance launch/foreground verification, graceful close policies, explicit force close with OBS forbidden, extended try script with Credential Manager storage, tests and manual real-app checklist.
3. **Android app.** Done: native Kotlin/XML app in `android/` (`minSdk 25`), phone and tablet layouts, dark theme, certificate-fingerprint-confirmed pairing with pinned TLS, Keystore-encrypted token storage, app list with launch/close and policy/confirmation-gated force close, editable PC address preserving token/pin, clear errors, no background polling, rotation-safe single-flight operations, JVM unit tests, clean Android lint, APK build/install docs and OBS-only manual device checklist.
4. **OBS stream deck.** Done: loopback-only obs-websocket client, DPAPI-protected password entered in the tray, fixed endpoints, OBS close protection, live tile grid on Android with confirmations and keep-alive polling only while visible.
5. **Hardware monitor.** Done: usage, temperatures and WHEA events without elevation, an optional read-only sensor service for administrator-only sensors, alerts, Android monitor screen polled only while visible.
6. **winget and extras.** Done: selected winget upgrades with progress, power actions with a cancel window, audio and media keys, link and text sharing, stream mode, optional start with Windows, and a consistency pass over the Android screens.

## Release APK

From `android/`, with `JAVA_HOME` and `ANDROID_HOME` set:

```powershell
.\gradlew.bat assembleRelease
```

The APK is written to `app\build\outputs\apk\release\app-release.apk`. To sign it with your own key,
create the keystore with `keytool -genkeypair` and put `storeFile` (relative to `android/`), `storePassword`,
`keyAlias` and `keyPassword` in `android/keystore.properties`. Keep both files and a backup out of Git.
Without that file the APK is signed with the local debug key. Changing the key later means uninstalling
the app on each device and pairing it again.
