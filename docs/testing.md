# Testing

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
2. Asks you to confirm it matches the fingerprint in the Deckhand window. Nothing is sent if you answer no. You can pass `-Fingerprint` (for example copied from the pairing panel) to have the script check it automatically; a mismatch aborts before anything is sent.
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

On a real device, prefer **OBS only** for real launch and close actions, and leave apps you are using untouched. The app examples below (Claude, WhatsApp, Discord) apply only if you added them on the Apps page. Automated Android tests never touch any real app.

1. Start the Release agent as a normal user. Verify `%LOCALAPPDATA%\Deckhand\apps.json` was created and contains only (if OBS is installed) `obs` with the real detected `obs64.exe` path and `workingDirectory`. If OBS was not found, confirm the explanatory message was shown and add OBS manually if desired.
2. Pair the try script as above and run `list`. Confirm running flags match which apps are actually running and OBS shows `gracefulOnly` with `forceCloseAllowed: false`.
3. Add the apps you want to check on the **Apps** page, then for each one:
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

### Android manual verification checklist

Run this after installing the APK on the device (use `adb -s <serial>`). **Real actions are only tested with OBS.** Never launch, close or force-close Claude, Discord or WhatsApp while testing; for those, only confirm they appear in the list with the correct running/stopped state and that their buttons are enabled/disabled sensibly. Ask which device to install on before running `adb install`.

1. Make sure the phone and PC are on the same private home network, the PC network profile is **Private**, the Release agent is running, and the firewall rule (see [the firewall rule](setup.md#firewall-for-phone-access)) allows TCP `47470` only on Private/LocalSubnet. Test `Get-NetConnectionProfile` on the PC first.
2. Open the app with no saved session: it opens the pairing screen. Verify invalid address/code messages are clear; verify the fingerprint appears only after **Fetch certificate**, that cancelling sends nothing, and that rotating on the confirmation screen keeps the pending fingerprint (no code is sent until you confirm).
3. Open **Pair a device...** in the tray, enter the LAN IP, code and device name on the phone, fetch the certificate and confirm the fingerprint matches the PC. Confirm pairing succeeds; the device appears in the **Devices** page. Verify the app shows the app list and that `obs` shows `gracefulOnly` with **no Force close** button; Claude/WhatsApp/Discord show read-only state and buttons without being launched or closed.
4. Rotate the phone on the main screen and during an in-progress action/confirmation; confirm no duplicate requests are sent (server log or device list) and the UI recovers with correct busy/state. Rotate during pairing observation/confirmation and confirm pairing is not duplicated or lost.
5. Use **Refresh** to reload the list; stop the agent and tap **Refresh** to see the clear connection-refused message; start it again and confirm **Refresh** recovers. If OBS is installed and stopped, tap **Launch** for OBS (only OBS) and confirm the PC opens it; tap **Close** for OBS, verify the confirmation dialog mentions recording/streaming, cancel once and then confirm when nothing is recording. Confirm ordinary close never force-terminates OBS, and **Force close** is never offered for OBS.
6. Use **Connection** to change e.g. between the PC's LAN IP and hostname (same certificate): the list still loads and no re-pairing is needed. Point it at an unreachable address/port and confirm clear errors; then restore the correct address. Revoke the device on the **Devices** page, tap **Refresh**, and confirm the app reports the token is revoked and asks you to pair again with **Pair again** on the Connection screen.
7. Confirm the app does not poll in the background: leave it on another screen or press Home, watch PC/server activity (or Wi-Fi/data usage), and verify no repeated requests until you return/refresh. Check that the token never appears in logcat (`adb -s <serial> logcat`) or in saved app data in plaintext.

### Keep screen on checklist

1. With **Keep screen on** on, wait longer than the phone's screen timeout on each tab, also with the agent stopped: the screen stays on.
2. Press the power button: the phone locks normally, and no requests reach the PC while the screen is off.
3. Leave the app, or turn the option off: the screen times out as usual. Reopen the app: the choice is remembered.

### Rotation checklist

1. On each tab rotate both ways several times: the app does not close and the selected tab stays.
2. Rotate with a confirmation dialog open: it is still there, and nothing was sent to the PC.
3. Tap a scene, then rotate: the command is sent once.
4. In landscape, no tab scrolls as a whole; extra tiles scroll inside their own column.

### OBS deck verification checklist

Do this with OBS only, and never start a real stream just to test.

1. With OBS closed, open the OBS tab: it says OBS is not running. Tap **Launch OBS** and wait for the tiles.
2. Without a saved password the deck explains where to enter it. Save a wrong one, then the right one, in the Deckhand window.
3. Switch scenes and mute or unmute inputs from the phone, then change them in OBS: the tiles follow within about a second.
4. Tap **Stream** and cancel the dialog. Nothing must happen in OBS.
5. Record a short clip: start, pause, resume, stop with confirmation. While it records, **Close** for OBS must be refused. Repeat the refusal with the replay buffer and the virtual camera running.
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
4. **Restart, cancelled:** ask for a restart and cancel it on the phone. Repeat and cancel it from the tray menu.
5. **Restart, sleep and shut down** for real when it suits you. With OBS recording, all three must be refused.
6. **App updates:** check for updates, pick one small app and update it. Approve the UAC prompt on the PC if it appears. Decline one to see the error.
7. **Stream mode:** set it up on the OBS deck page with OBS open, close OBS, then tap **Stream mode**. OBS opens with your scene and your apps start; the stream stays off.
8. **Start with Windows:** turn it on in Settings, sign out and in again, and check that the icon appears.
