# Privacy and local data

The public source package contains code, generic documentation, tests, and configuration only. It excludes local diagnostics, logs, screenshots, recordings, build outputs, SDK caches, debug symbols, signing material, and Git history.

## While running

AirPlay receives video over the local network and decodes frames in memory through a separate native process. It advertises a generic receiver name and protocol identifiers through Bonjour/mDNS. A new connection code is shown locally for each start and is excluded from logs, process arguments, and agent status. The configured receiver does not persist pairing keys or record media. Its plugin cache is private local runtime data. Sender changes revoke image-sharing consent synchronously, before new frames can be returned to an agent. See [AirPlay setup](airplay.md).

Native diagnostic files are off by default. If explicitly enabled, they contain bounded event names, elapsed times, counters, and fixed renderer domain/code/stage/reason categories. They exclude raw error text, network addresses, phone identities, authentication data and images. Keep these files outside source exports even though their vocabulary is restricted.

The desktop UI can display the PC's computer name, paired device names, and names of selectable viewer windows. Those values come from the local machine. Bluetooth pairing and advertising expose the information required by the Windows/iOS Bluetooth stack.

Agent status responses expose a `targetSelected` boolean, readiness, and capability state. They do not include device aliases, raw addresses, or personal display names. Commands transmit the input the caller requests to the selected device.

Typed text is not intentionally written to connection logs. Logs are stored under `%LOCALAPPDATA%\IPhoneControl\logs`. **Show activity** reveals the in-app log; hiding it only changes the layout and does not turn logging off. Error messages and diagnostic probes can still contain device identifiers or local paths, so treat all runtime logs and probe results as private. Do not publish them without inspecting and redacting them.

The integrated USB receiver repeatedly obtains new still captures from the phone's developer screenshot service. It keeps images in memory and passes them to the Windows app over its process pipe. It does not record images or video, capture audio, or expose an HTTP service. Pairing state, temporary files and developer-image caches live under `%LOCALAPPDATA%\IPhoneControl\mirroring`; a newly installed optional USB Python environment uses `%LOCALAPPDATA%\IPhoneControl\runtimes\mirroring\venv`. Existing local environments remain usable in place. A bounded first-use import preserves legacy pairing/Wi-Fi records without overwriting current records; AirPlay does not perform that import. Ordinary Start does not pair the phone, enable Developer Mode, or mount a developer image.

During an active session, the receiver renews a short developer keep-awake request. Stopping or losing the session closes that request's service; the requested timeout is a best-effort backstop. The app does not change Auto-Lock settings or automatically unlock the phone.

Explicit developer-support preparation may download pinned image components and send device signing identifiers and a nonce to Apple's HTTPS signing service. It verifies manifest/component digests and a pinned Apple root certificate without changing the OS trust store. These local caches and device records are excluded from all publication packages.

The alternative external preview comes from a selected receiver window. When image sharing is explicitly enabled, an agent can request the current USB phone image or selected-window capture. Either image may contain private phone content. An MCP screenshot is returned to the requesting agent; the CLI writes an image only when an output path is explicitly supplied. The agent client's own data-handling behavior is separate from this application.

An active USB session keeps existing sharing consent through temporary frame gaps, but rejects stale images and lets the user revoke consent during the gap. Terminal disconnection, stopping mirroring, changing the image source, or disabling agent access clears consent.

An external screen receiver has its own privacy behavior and licensing and is not included in the source export. The separate GPL USB helper is included as source, with its notices; its installed dependencies and Apple images are not included.

## Before uploading

Use `scripts/Export-Public.ps1`, then review the generated source folder and ZIP. The script uses a narrow allowlist and scans for common personal-data/secret patterns. Supply additional private strings through `-ExtraForbiddenValues` for a local check without placing those strings in source files.

Automated scans cannot prove that every possible identifying detail is absent. The export design reduces the material to review: no runtime evidence, phone images, binary build products, or repository history are included.

Binary packages use the separate `scripts/Export-Binary.ps1` workflow. It accepts only a fresh publish folder with the required runtime notices, scans UTF-8 and UTF-16 strings, and rejects logs, symbols, captures, unknown configuration files, and filesystem links. The included privacy report records check names and counts without storing the extra private values supplied for the scan.
