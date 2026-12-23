# Setup and configuration

## Build and run

### PC agent

```powershell
dotnet build Deckhand.slnx
dotnet test Deckhand.slnx
dotnet run --project src\Deckhand.Agent
```

For a Release build and run (this is the executable path used in the [firewall rule](#firewall-for-phone-access)):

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

The tray icon shows the state with a color and a mark: green check all good, amber `!` needs attention, amber cross not working, gray starting. Its menu has **Open Deckhand** (also a click on the icon), **Pair a device...**, **Exit**, and **Cancel restart/shutdown** while a phone has asked for one.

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
- Claude's default `closeBehavior` is conservatively set to `minimizeToTray`: its bundled text says closing the window usually leaves it running in the system tray. This was not live-verified during implementation; see the [manual checklist](testing.md#manual-real-app-test-checklist).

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
