# Progress: product polish

Resume point for a new session. The request: turn the prototype into a finished product (WinUI 3 PC app,
four-tab Android app). Talk to the user in Spanish; no subagents; keep output short.

## Request (summary)

- PC: WinUI 3 window from the tray (tray agent stays light when closed): Status, Apps, OBS deck, Devices and
  pairing, Settings. Status shows agent, OBS, sensor service, firewall/network profile, devices and last seen;
  tray icon color by state; problems explain the fix. First-run guide: pair, connect OBS, choose apps.
- PC Apps: scan installed apps, tick which to show, add manually with a file picker, name/icon, reorder,
  custom actions (program with fixed args, folder, URL). Nothing elevated. OBS deck: choose, rename, reorder.
- Android: tabs OBS, Apps, PC, Monitor. OBS tab holds everything OBS (launch/safe close, Stream/Record,
  Scenes, Audio); OBS not in Apps. Apps: compact icon grid as configured on PC, helpful empty state.
  PC: sleep/restart/shutdown in a separate "Power" submenu. Monitor: Network above Disks.
  PC changes appear without reinstall or re-pair.
- Both: one dark visual identity, loading/empty/error states, large targets, smooth on 1 GB Android 7.1,
  no heavy UI libraries. UI strings in resource files (Spanish later).
- Invariants: security model unchanged, devices send ids only, keep pairings, migrate config, keep the agent
  exe path (else give the new firewall command).
- Commit per phase; each ends with tests passing, clean lint, warning-free builds.
- ASK FIRST: elevated installs, firewall/startup changes, APK install (`adb -s`), test recording.
  NEVER: real stream, shutdown/sleep, launch/close/upgrade Discord, WhatsApp, Claude. Real app tests: OBS only.

## Phases

1. [x] Audio fix and data model
2. [x] Design proposal in `design/` (`python design/mockups.py`). **Waiting for user approval; do not start phase 3 before it.**
3. [ ] PC app
4. [ ] Android app
5. [ ] Polish

## Notes

- Phase 1: audio list now matches the OBS mixer (verified on a portable OBS 33.0.3 copy). `apps.json` v2 with
  `Command`/`Folder`/`Url` actions, `AppManager.Replace` for live edits, `obsdeck.json` + `ObsDeckStore`
  (no editor yet, phase 3), `GET /api/apps` items have `kind`, `GET /api/obs` has `actions`.
- User's `apps.json`: Claude, WhatsApp, Discord removed (backup `apps.json.before-cleanup.bak`). The running
  Release agent is the old build and keeps the old list until restarted.
- Phase 3 still needs: icon endpoint, installed-app scan, editors for apps and deck.
- Phase 4 must reload apps/deck each time a screen starts.
- Known limit: a webcam source without a microphone may still be listed (hide it in the deck editor).
