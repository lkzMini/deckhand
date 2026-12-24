# Android app

The Android client is a native Kotlin app in `android/` (`com.deckhand.app`). It is intentionally small and framework-only: no Compose, no AndroidX runtime libraries, no Google Play Services. `core/` holds pure Kotlin, JVM-tested logic (fingerprint/hex, address parsing, JSON codec, error mapping, encrypted session store abstraction, pairing state machine and action policies). `platform/` holds the Android glue: a raw `SSLSocket` HTTPS/1.1 transport, Android Keystore AES-GCM encryption, private `SharedPreferences`, and an application-scoped controller that survives activity recreation.

### Screens and behavior

- **Pairing screen:** enter the PC IP/host, port (default `47470`), the one-time code from the PC, and a device name; tap **Fetch certificate**. The phone opens a TLS connection and reads only the server's leaf certificate SHA-256 fingerprint; no HTTP request, code or token is sent. Compare the displayed fingerprint with the one on the PC, then tap **Confirm & pair**. Only then does the phone open a new connection pinned to that fingerprint and send `POST /api/pair`. A fingerprint mismatch or untrusted certificate aborts before any HTTP bytes are written. The code is single-use on the PC; if it expired or was invalidated, create a new code on the PC.
- **Four tabs:** OBS, Apps, PC, Monitor, with a connection chip next to the title and a settings (Connection) button.
- **OBS (main screen):** everything about OBS. Stream and Record, the other actions chosen on the PC, scenes, audio, and **Close OBS** (confirmed; disabled while an output runs). Starting or stopping a stream and stopping a recording ask for confirmation; if the state changes while the dialog is open, the dialog closes instead of doing something else. When OBS is closed the screen offers **Launch OBS** and, if set up, **Stream mode**, which never starts the stream. If the PC stops answering, the last tiles stay visible but disabled.
- **Apps:** an icon grid of what is configured on the PC, in that order; OBS is not listed. Tap opens an app, hold shows Bring to front, Close and (only if allowed) Force close. The list is read each time the screen opens, with the refresh button in the header, and again when the PC says an app is no longer on it.
- **PC:** volume, mute, media keys, lock, app updates, send to PC, and a separate **Power** screen with Sleep, Restart and Shut down, each confirmed.
- **Monitor:** CPU, GPU, memory, temperatures, network, disks and hardware errors, polled only while visible.
- **App updates** (from PC): check for winget updates, select apps and update them after a confirmation, with progress for each one. Updating everything asks twice.
- **Send to PC** (from PC, or from the share menu of any Android app): open a link on the PC or copy text to its clipboard. Nothing is sent until you tap a button.
- **Connection:** change the PC IP/host or port without re-pairing, or start a new pairing. The device token and pinned certificate fingerprint are preserved. If the new address presents a different certificate, the request is refused before the token is sent and the app tells you to pair again.
- **Keep screen on** (on the Connection screen, on by default and remembered): while the app is in the foreground the screen does not turn off by itself, also when the PC does not answer. It is a window flag, not a wake lock, so locking the phone works as usual.
- **Landscape and tablets:** in landscape the tabs move to a side rail and the status message shares the header line (tap it if it is cut). OBS and PC use three columns, each scrolling on its own; portrait tablets use the same columns.
- **Pair again** (on the Connection screen) starts a fresh pairing flow and replaces the saved session on success.
- **No background polling:** the OBS tab reads the state about once per second, only while it is visible, over one kept-alive pinned TLS connection that is closed when you leave it. It slows down while the PC does not answer and stops when the token was revoked or the certificate changed. The app list is read when the Apps screen opens, with the refresh button, after an address change and after pairing. A failed load stays failed until **Refresh** is tapped; rotating the screen does not auto-retry or duplicate requests. Pairing observation, pairing confirmation and app actions keep their single-flight state in the application-scoped controller, and a pending action confirmation survives rotation.

### Android pairing and storage

1. On the PC, open **Pair a device...** to show the PC address(es), one-time code and SHA-256 fingerprint.
2. On the phone, open **Deckhand**, enter the PC's LAN IP/host and port, the code, and a device name, then tap **Fetch certificate**.
3. Compare the fingerprint on the phone with the fingerprint on the PC. The fingerprint is never typed on the phone.
4. If they match, tap **Confirm & pair**. The code is sent only after this confirmation over a connection pinned to the observed fingerprint.
5. On success, the token is encrypted with an AES-256-GCM key stored in the Android Keystore; only the IV and ciphertext (hex) plus the pinned fingerprint, address and device metadata are kept in private `SharedPreferences` (`MODE_PRIVATE`). The plaintext token and pairing code are never logged, never written to storage, and the code field is excluded from saved instance state and rotated/cleared when not needed.

If the stored token can no longer be decrypted (for example, the Keystore key was lost), the app clears the saved session and asks you to pair again. Android backup and device transfer are disabled for this app's data (`allowBackup=false` plus explicit exclusion rules), so the encrypted token is not copied to backups.

### Error handling

Clear messages distinguish an unknown host, connection refused (agent not running or wrong port), timeout, no route, TLS failure, certificate pin mismatch (nothing is sent), revoked/invalid token (`401`, pair again), invalid/expired pairing code (`401`, create a new code), OBS force close forbidden (`403`, never offered in UI), unknown app (`404`), rate limiting (`429` with retry seconds) and sanitized agent failures. The app never echoes internal server paths or exception details.
