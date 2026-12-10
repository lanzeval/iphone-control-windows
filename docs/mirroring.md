# Integrated USB and paired Wi-Fi mirroring

For the iPhone's **Control Center → Screen Mirroring** menu, use the separate [AirPlay receiver](airplay.md). This page describes the developer-service transports, labeled **USB cable** and **Paired Wi-Fi · experimental** in the **Connect** panel. The **Prepare paired Wi-Fi** button appears when that paired transport is selected.

The developer-service receiver introduced in version 0.3.0 displays the iPhone directly inside the controller through a separate Python process. Choose **USB cable** or prepared **Paired Wi-Fi · experimental** as the transport. Images stay in memory, and a paid receiver is not required. This wireless path uses Apple's paired developer services; it is not an AirPlay server and does not use the iPhone's Control Center **Screen Mirroring** menu.

There are two distinct capture modes:

- **Manual control:** with **Allow agent control** off, the receiver decodes HEVC video and sends bounded JPEG frames to the Windows app. The app requests 30 fps; a short foreground check of the installed app showed approximately 27–29 fps, as detailed below.
- **Agent control:** enabling **Allow agent control** switches to successive fresh PNG captures from the developer screenshot service. This remains a slower observation path; it does not reuse the manual JPEG preview as agent evidence.

Support for **iOS 27.x** is experimental. Manual USB backend and short in-app frame-rate measurements are recorded below. Wireless preparation and a service announcement succeeded, but connection attempts did not establish a session, so successful unplugged mirroring remains unverified. Compatibility with other releases, devices, drivers, or future Apple protocol changes is not established.

## Requirements

- Windows with Apple's device USB driver and existing device trust, normally supplied by Apple Devices or iTunes.
- An unlocked iPhone with **Developer Mode** enabled by the owner. USB mode and preparation require exactly one connected trusted USB phone.
- For Wi-Fi: existing USB trust, explicit wireless preparation, and both devices on the same network with local device discovery available. Keep the phone nearby for Bluetooth input.
- 64-bit Python 3.12 or newer. Python 3.12 is the tested interpreter.
- PowerShell 7 for setup. The setup downloads pinned direct dependencies into a private virtual environment; it does not install Python packages globally.
- Prepared Apple developer display support. Preparation is an explicit separate action below.

Bluetooth HID control remains separate: AssistiveTouch and a compatible Bluetooth LE peripheral adapter are required to send pointer or keyboard input. Starting mirroring alone does not enable input or agent access.

## Set up the receiver

From a source checkout:

```powershell
pwsh -File scripts/Setup-Mirroring.ps1
```

From an extracted Windows release:

```powershell
pwsh -File Setup-Mirroring.ps1
```

If Python cannot be found, pass `-PythonExecutable` with the path to a 64-bit Python executable. Run setup as the Windows user who will run the app; administrator rights are not needed for its runtime files. The interpreter is created at `%LOCALAPPDATA%\IPhoneControl\runtimes\mirroring\venv\Scripts\python.exe`. Private pairing state, Wi-Fi selection, temporary files and caches are kept separately under `%LOCALAPPDATA%\IPhoneControl\mirroring\`; session logs are under `%LOCALAPPDATA%\IPhoneControl\logs\`. These locations remain stable when the application is updated or moved, and the application folder does not need to be writable for these files.

Existing development or portable Python environments remain usable in place if the new per-user environment has not been installed. Do not move an existing virtual environment. On the first USB or paired Wi-Fi start after an upgrade, the app copies only the previous Wi-Fi selection and bounded pairing `.plist` records into the user data directory. It preserves the original files and never replaces existing destination records. Filesystem links and oversized or invalid state are rejected. AirPlay recreates its plugin registry and needs no pairing migration. Dependency environments, logs, developer-image caches, screenshots, and other local files are never imported. An upgrade does not reset the phone's trust or Wi-Fi settings.

## Prepare developer display support explicitly

Connect and unlock the intended phone, accept Apple's trust prompt yourself, and enable Developer Mode yourself. Then add **`-PrepareDeviceSupport`** to the setup command:

```powershell
pwsh -File scripts/Setup-Mirroring.ps1 -PrepareDeviceSupport
```

Use the root `Setup-Mirroring.ps1` instead for an extracted release. This step may install a developer image on the connected phone. It does not jailbreak the phone, enable Developer Mode, or accept pairing prompts. Existing prepared support is detected before downloading another image.

Preparation checks a pinned developer-image repository revision and manifest SHA-256, then validates all four payload SHA-384 digests from that manifest. When personalization is needed, it sends device signing identifiers and a nonce to Apple's signing service over HTTPS using Apple's pinned root certificate. Certificate checks remain enabled; no certificate is installed into the Windows trust store. Downloaded images, temporary data, and pairing state are private local runtime data and are excluded from publication.

The normal **Start mirroring** action never downloads or mounts developer support. If support is missing, the app reports that setup is required. Revisit this explicit preparation step after a device update or reboot if Apple no longer advertises the display service.

## Prepare Wi-Fi over USB

1. Connect exactly one intended iPhone by USB, unlock it, and ensure existing trust, Developer Mode, and display support are ready.
2. Put the PC and iPhone on the same local network.
3. In **Connect**, select **Paired Wi-Fi · experimental**, then choose **Prepare paired Wi-Fi**. This pauses input and stops the current view. It explicitly enables the phone's paired Wi-Fi connection setting, confirms it, and remembers this phone in `%LOCALAPPDATA%\IPhoneControl\mirroring\wireless-target.json`.
4. After the app reports preparation succeeded, unplug USB and choose **Start mirroring** with the paired transport selected. Re-enable input after the view is ready.

Preparation is normally needed once for that trusted phone; repeat it if trust or wireless settings are reset. The normal Start action only discovers the saved paired target: it does not select an arbitrary phone, pair a new device, enable Wi-Fi access, or add firewall rules. Developer Mode and prepared support are still required. Bluetooth remains the input connection, so this is nearby cable-free control rather than remote access from elsewhere.

## View and control

1. Open **Connect** in the Windows controller, choose **USB cable** or prepared **Paired Wi-Fi · experimental**, and choose **Start mirroring**.
2. Wait for a fresh phone image. **Stop** in the screen-sharing section ends the capture session.
3. For manual control, keep agent access off; separately connect Bluetooth, select the intended subscribed device, and enable control.
4. For agent control, open **Agents**, enable **Allow agent control**, wait for the fresh capture preview, and enable **Share phone image with agents** when needed. Return to **Connect → Enable control** last. **Agents → Open agent setup** provides client-specific connection instructions and prompts.

The larger live view stays visible while you switch panels. **Expand view** or **F11** maximizes it and hides the panel without restarting mirroring; use **Restore layout** or F11 to return. **Controls** contains the text field and keyboard buttons.

Manual pointer/keyboard controls and agent input remain separate modes. Changing agent mode pauses input and restarts the view in the matching capture mode. Changing transport also restarts the view. Both clear image-sharing consent. A screenshot response can contain phone content; only share it with an agent you intend to use.

In manual mode, an unchanged image can remain visible while the video transport is demonstrably alive. Retaining that image does not refresh its capture timestamp or make it eligible for an agent screenshot. A stopped or disconnected stream is not a current phone image.

In agent mode, a temporary frame gap in the same running session preserves existing image-sharing permission, but the app removes the stale preview and rejects screenshot requests until a fresh frame arrives. You can revoke permission during the gap. Terminal disconnection, Stop, changing the source or mode, and disabling agent access clear that permission.

The agent receiver reuses a developer screenshot connection for repeated new captures. Calls and images have bounds, and only a successful new capture advances freshness. A failed request closes that screenshot channel before a bounded retry; ten seconds without a successful fresh capture ends the session. Cached images are never replayed as fresh. Capture speed depends on the device and connection.

While mirroring is active, the receiver also renews a short developer keep-awake request. This is best effort: failures do not end an otherwise healthy image session. The request's service closes when the session stops or fails; immediate release by iOS is not guaranteed, and the requested timeout is a best-effort backstop. It does not change the phone's Auto-Lock setting or unlock the phone automatically.

Only screen images are received. This helper does not provide audio, phone input, recording, automatic pairing, or an HTTP endpoint. The existing external-window preview remains available as an alternative; it uses Windows Graphics Capture for screenshots and keeps the Windows capture border.

## Troubleshooting

| Status | Action |
|---|---|
| Runtime missing | Run the setup script as your normal Windows user. It creates the per-user mirroring environment; keep the helper source files with the app. |
| USB device unavailable | Connect exactly one phone, unlock it, and confirm Apple's USB driver and existing trust. |
| Wi-Fi preparation required | Connect the intended trusted phone by USB, select **Paired Wi-Fi · experimental** in Connect, and choose **Prepare paired Wi-Fi** explicitly. |
| Wi-Fi target unavailable | Keep both devices on the same network and unlock the saved phone. Check guest/client isolation, local device discovery, VPN local-network routing, and relevant local-network access permissions. Retry USB to distinguish wireless connectivity from developer-support problems. |
| Developer Mode or support missing | Enable Developer Mode yourself and run the explicit preparation command. |
| Waiting for a fresh frame | The active session can retain image-sharing permission while refusing stale images. Wait for a new frame; if the gap persists, unlock the phone and restart mirroring. |
| Connection lost | Unlock the phone and restart mirroring. If the display service remains absent, rerun preparation explicitly. Enable image sharing again after reconnection if needed. |
| Image sharing unavailable | Check the stream has fresh frames and the separate sharing switch is on. Permission alone does not make a stale image available. |

Diagnostics intentionally omit device names, raw identifiers, and dependency exception text. Do not upload `%LOCALAPPDATA%\IPhoneControl\`, previous `.tools/` contents, or pairing records when requesting help. These are private local data, not release inputs. If the app reports that previous state cannot be imported, retain the originals for local recovery; do not remove or change Windows pairing records to resolve an import issue.

## Current 0.3 validation

The final installed Windows app's manual USB preview produced five foreground FPS readings over 12 seconds: **27.4, 29.1, 29.3, 28.3, and 28.9**. This supports approximately **27–29 fps** during that short check. A separate sample while capturing the app's UI showed **25.7 fps**. These are sampled display-counter readings, not a 60-second rendering average or a measurement of input-to-display latency. The **Agent setup** guide was also visually checked and its **Copy setup** button worked; individual agent-client connections need their own verification.

Separately, the manual USB receiver passed a 60-second backend test with **1,723 JPEG frames**, a steady cadence around **30–32 fps**, no decoding errors, and a maximum observed frame gap of **0.07 seconds**. This measured the receiver through an in-memory decoder, not final Windows app rendering. These tests used one phone and do not establish performance on other devices.

Wi-Fi remains experimental and unverified. USB preparation succeeded and a wireless service announcement appeared, but receiver discovery and direct connection timed out without establishing a session, even with USB attached and the VPN off. The timeout does not identify the cause; network isolation has not been proven. Local-network discovery, routing, and access checks remain relevant, and no successful unplugged session has been established.

## Historical 0.2 validation

On one iOS 27.2 device, the integrated preview displayed a live image for more than three minutes and the owner confirmed it matched and updated during navigation with manual Bluetooth control. The fresh-capture receiver also passed a 60-second idle-phone check with 219 new captures, no capture errors, a largest observed frame gap of 2.09 seconds, and a clean stop. Its cadence varied around 1–5 captures per second. Those measurements describe the earlier fresh-capture path; they do not measure the 0.3 manual video path, final rendering speed, or unplugged Wi-Fi behavior.

## Licenses

The Windows controller and the Python receiver are separate programs. The Python receiver and support-preparation program are GPL-3.0-or-later; their `COPYING` and `NOTICE.md` travel with the helper source. `pymobiledevice3`, PyAV, FFmpeg components, Pillow, and other installed dependencies retain their own licenses. The Windows controller's MIT license does not replace them.

Release packages include helper source and pinned direct requirements, not a populated Python environment, Apple images, or pairing records. Redistributing an installed environment requires a separate review of dependency notices and corresponding-source obligations. Apple developer image components retain Apple's terms and are downloaded only during explicit local preparation.
