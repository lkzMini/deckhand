# Deckhand

A personal remote control for a Windows 11 PC, from an Android phone, on your home network.

No cloud, no accounts, no web UI. A small tray agent runs on the PC as your normal user, and a native app talks to it over HTTPS with a pinned certificate.

## What it does

- **OBS:** stream, record and pause, switch scenes, mute audio, and close OBS only when that is safe.
- **Apps:** open and close the apps you picked on the PC, plus your own shortcuts to programs, folders and links.
- **PC:** volume, microphone, media keys, lock, sleep, restart, shut down, send a link or text, and `winget` updates.
- **Monitor:** CPU, GPU, memory, temperatures, network, disks and Windows hardware errors.

## Screenshots

**Phone: OBS**, idle and while live (renders of the app's screens)

![OBS tab, idle and live](docs/images/android-obs.png)

**Phone: PC, Power and Monitor** (renders of the app's screens)

![PC, Power and Monitor screens](docs/images/android-pc.png)

**PC: choose what your phone shows**

![OBS deck page of the Deckhand window](docs/images/pc-obs-deck.png)

Colors always mean the same: red is live, recording or destructive; amber is paused, muted or a warning; green is connected or on; gray is off; blue is selection.

## Requirements

| | |
| --- | --- |
| PC | Windows 11 (Windows 10 should also work) |
| Phone | Android 7.1 or newer (API 25); runs well with 1 GB of RAM |
| To build | .NET SDK 10, JDK 17 or newer, Android SDK platform 35 |
| For OBS | OBS Studio with its WebSocket server enabled |

## Quick start

1. **Build and run the PC agent.** It appears in the notification area.

   ```powershell
   dotnet build Deckhand.slnx -c Release
   .\src\Deckhand.Agent\bin\Release\net10.0-windows\Deckhand.Agent.exe
   ```

2. **Allow it through the firewall**, on private networks only. See [the firewall rule](docs/setup.md#firewall-for-phone-access); Deckhand never changes the firewall itself.
3. **Build and install the app** ([details](docs/setup.md#release-apk)).

   ```powershell
   cd android
   .\gradlew.bat assembleRelease
   ```

4. **Pair.** On the PC open **Devices > Pair a device**. On the phone enter the address and code, check that both fingerprints match, and confirm.
5. **Choose what to show** on the Apps and OBS deck pages.

## Security in short

- Designed for a home LAN. **Do not expose the port to the internet.**
- The phone pins the certificate you confirmed and sends nothing if it changes.
- Each device has its own token, stored on the PC only as a hash, and you can revoke it at any time.
- Devices send ids only. Paths, arguments and links are configured on the PC.
- The agent is never elevated. The optional temperature service is a separate, read-only program.

## Documentation

| Document | Contents |
| --- | --- |
| [Setup and configuration](docs/setup.md) | Building, first run, local files, allowed apps, OBS, sensor service, firewall, release APK |
| [Android app](docs/android.md) | Screens, pairing, storage and error handling |
| [API, pairing and security](docs/api.md) | Endpoints, certificate pinning and security notes |
| [Testing](docs/testing.md) | Automated tests, the `try-api.ps1` script and manual checklists |
| [AGENTS.md](AGENTS.md) | Design decisions and rules for working on the code |

## Project layout

| Path | Purpose |
| --- | --- |
| `src/Deckhand.Core` | Pairing, certificates, apps, OBS client, monitoring, power, winget |
| `src/Deckhand.Api` | HTTPS API |
| `src/Deckhand.Agent` | Tray agent |
| `src/Deckhand.App` | WinUI 3 window |
| `src/Deckhand.SensorService` | Optional service for CPU and drive temperatures |
| `android/` | Android app (Kotlin, XML views, no extra libraries) |
| `tests/` | .NET tests; none of them touch real apps |
| `scripts/` | API test script and sensor service installer |

## License

Deckhand is licensed under the [MIT License](LICENSE).
