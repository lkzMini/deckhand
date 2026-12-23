# API, pairing and security

## Pairing flow and certificate pinning

The certificate is generated once on first run and has a **10-year validity**. It is reused on every restart. **An IP address change never regenerates the certificate and never breaks existing pairings.** It is only replaced if it is missing, expired, or its private key is unusable; after replacement, devices must pair again.

The client trusts the server by **pinning the certificate fingerprint**, not by a public CA or by hostname. That is why a LAN IP change keeps working: the client already knows the pinned certificate.

How the Android app pairs, and the rule any client must follow:

1. On the PC, choose **Pair a device...** in the tray menu or the Devices page. A new code, addresses and the fingerprint are shown.
2. On the phone, connect to the PC address and enter the one-time code. The phone reads the certificate offered by the server and **displays its SHA-256 fingerprint on screen**.
3. The user **visually compares** the fingerprint shown on the phone with the one in the Deckhand window. **The user never types the fingerprint.**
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

## Security notes

- Device tokens are 256-bit random values, encoded as base64url without padding. Only SHA-256 token hashes are written to disk.
- Pairing codes are 8 characters from a 32-character unambiguous alphabet (40 bits), in memory only, never logged.
- Codes and tokens are never logged. The API is HTTPS only with the generated certificate.
- The app allowlist lives only in local `%LOCALAPPDATA%\Deckhand\apps.json`; API clients can address apps by id only and cannot supply paths, arguments, environment variables or commands. Process detection and force close are scoped to each app's own install definition, and OBS force close is always forbidden.
- `scripts/try-api.ps1` stores its device token and pinned fingerprint as a generic Windows Credential Manager entry for the current Windows user (never in files or printed output). Treat the Windows account as trusted, and revoke unused devices in the Deckhand window.
- The Android app pins the certificate fingerprint the user confirmed and refuses certificate changes before sending any token or code; token and code are never logged or saved in plaintext. The token is encrypted with a non-exportable AES-GCM Android Keystore key and stored in private SharedPreferences with backups/device transfer disabled. The one-time code is not stored or restored across rotation, and the app sends no pairing code until the user confirms the displayed fingerprint. Android uses TLS without hostname verification by design (the pinned certificate fingerprint is the identity, so PC IP changes keep working).
- Links from the phone are opened only if they are plain `http` or `https`; the validated address is passed to the default browser and never to a command line. Any paired phone can replace the PC clipboard, but none can read it.
- winget and `shutdown.exe` are started by full path, without a shell, with fixed arguments. The only variable part is a package id from the PC's own list.
- The optional sensor service is the only elevated part. It accepts no input, its pipe is outbound-only and limited to one Windows account, and the agent only trusts a pipe owned by SYSTEM.
- Pairing is intentionally simple for a home LAN; do not expose the port to the internet or to untrusted networks.
