# AirPlay Screen Mirroring

In **Connect**, choose **Wi-Fi · AirPlay** to receive the iPhone's normal wireless screen stream inside iPhone Control. The receiver is a separate modified UxPlay process. Bluetooth HID still supplies keyboard and pointer input.

## Setup and connection

1. Extract the complete Windows x64 early-access download and open `IPhoneControl.exe`. Keep its `python-runtime/` and `airplay-runtime/` folders, DLLs, plugins and notices together. A source ZIP is not the runnable customer download.
2. The bundled AirPlay path needs no separate Python, PowerShell, .NET SDK, pip, developer-image preparation or USB pairing. Do not run `Setup-Mirroring.ps1` just for this path. That script is for the separate optional USB/paired Wi-Fi developer-service environment.
3. Keep the PC and iPhone on the same local network. In **Connect**, choose **Wi-Fi · AirPlay** and **Start mirroring**.
4. On the iPhone, open **Control Center → Screen Mirroring → iPhone Control**. Enter the six-digit code shown inside the Windows app if asked.
5. Wait for the phone image. Start Bluetooth and enable manual input separately if wanted. **Stop** in the screen-sharing section closes the receiver and its network listeners.

**Expand view** or **F11** gives the image more space and hides the side panel. Switching panels, expanding the view, or showing the activity log does not restart the receiver. Use **Restore layout** or F11 to bring the panel back.

The receiver uses its bundled mDNS responder for discovery and TCP/UDP ports 7100–7102. Windows may ask the owner to allow the receiver on the intended network. The application does not create firewall rules. Guest-network client isolation, blocked multicast, or VPN routing can prevent discovery. A direct developer-service connection failure does not diagnose an AirPlay failure.

Firewall rules apply to the receiver's exact installed executable path. A development-folder rule does not establish that a freshly extracted download can receive connections. See [customer setup](customer-setup.md) for Bluetooth pairing and agent permissions, and [publishing](publishing.md) for maintainer build/source requirements. A local development build can use `.tools/airplay/runtime/uxplay.exe`; the customer bundle uses `airplay-runtime/uxplay.exe` and the isolated `python-runtime/python.exe` beside the app.

## Manual and agent modes

Manual preview targets 30 fps, depending on source video, decoding, network, and rendering. A still image may remain visible while the receiver reports a live sender connection. That does not give it a new timestamp.

In **Agents**, turn on **Allow agent control** before connecting when possible. Changing this switch restarts the receiver, changes its connection code, pauses input, and clears image-sharing consent. Reconnect from the iPhone, then enable **Share phone image with agents** and return to **Connect → Enable control** after the new preview appears.

Agent PNGs come only from newly decoded incoming frames. Reusing the last frame never advances freshness. On a static screen, iOS may stop sending video; after the freshness limit the agent must wait for a new frame. The USB developer screenshot mode remains available when repeated independent still captures are needed.

Only one intended sender should connect at a time. A disconnect or replacement clears old frames and image-sharing consent. This release does not provide audio, recording, a web controller, remote wake/unlock, absolute touch coordinates, or multitouch.

## Privacy and distribution

Screen pixels travel through bounded in-memory queues and private subprocess pipes. Upstream console output is discarded. Optional native diagnostics are disabled by default; explicitly setting `IPHONE_CONTROL_AIRPLAY_DIAGNOSTICS` to an absolute local file path enables a file capped at 64 KiB and 1000 records. Entries contain fixed event names, elapsed times and counters. A `renderer_detail` entry can also contain a fixed error domain (`core`, `stream`, `resource`, `library`, or `other`), an integer code limited to 0–64, an allowlisted pipeline stage, and a fixed reason such as `not_negotiated`, `not_linked`, `no_valid_frames`, `unsupported`, `internal_stream`, or `other`. Unknown domains and stages become `other`; out-of-range codes become zero. Raw error/debug strings, request contents, authentication values, device identifiers and pixels are never written. Keep this diagnostic file private and outside exports.

The per-start code appears only in the local UI and process environment. The native receiver is configured not to save pairing keys, cover art, metadata, audio, or video. The app stores its GStreamer plugin registry in `%LOCALAPPDATA%\IPhoneControl\mirroring`; it contains plugin metadata, not phone images. Logs and other mutable mirroring state also use per-user storage rather than the installation folder. Keep this state outside exports.

The native receiver and some dependencies carry GPL/LGPL obligations. The 0.4.1-beta.1 source inventory covers 96 components with zero incomplete entries. Verification checked 92 signed source archives, 95 exact package recipes, 133 shipped binary payload matches and 743 checksum-pinned Rust archives; full Rust vendor restoration passed. These checks do not establish that every dependency was rebuilt or that the binaries are reproducible.

Distribute the matching Windows ZIP, application/helper source ZIP and native corresponding-source ZIP together, with source downloads available at no extra charge. The Windows package's `NATIVE-SOURCES.md` identifies the companion and its hash. Source downloads are optional for customers who only run the app. The exporter still refuses incomplete or changed source materials. Python/Pillow have their own preserved notices and pinned upstream archives. REA tooling and private analysis evidence are not application dependencies and are excluded from public exports.

## Validation

### Current early-access package

For 0.4.1-beta.1, the installed Windows app launched its bundled Python interpreter and native receiver locally. The live wireless phone check of this exact beta is **deferred** because the owner needs the VPN enabled. No independent fresh-PC, customer firewall or mobile acceptance is claimed. A separate USB check, if performed, would not validate AirPlay.

The completed offline checks include 17 native source verification tests, 17 Python package checks, 19 AirPlay helper tests using the bundled interpreter, 50 frame/lifecycle/user-data tests, 7 native-source privacy checks, 11 companion-source archive checks and 37 existing package checks. These validate their stated local boundaries; they do not establish live phone or broad hardware/network compatibility.

### Earlier prototype evidence

The live results below were obtained before the 0.4.1-beta.1 packaging changes, using one PC and one iPhone. They remain useful prototype evidence, not acceptance of a new customer's download.

Offline tests cover bounded frame conversion, session boundaries, malformed input, private code handling, and owned-process cleanup. The native synthetic pipeline produced 90 decoded frames in approximately 3.2 seconds and exited on both Stop and stdin closure. A production decoder test switches red to blue video and checks that old pixels cannot cross the new sender boundary. Regression tests reproduced and now reject malformed authentication input and handle cached credentials without a current server nonce without crashing.

**A live iPhone AirPlay picture was verified over the iPhone's Wi-Fi hotspot, with USB unplugged.** Authentication succeeded, the native receiver recorded HEVC selection and its first decoded frame, and feedback continued at approximately two-second intervals. The Windows app visibly displayed the phone picture and the owner confirmed that it stayed visible. Short live-preview readings were approximately **18–21.2 fps**, including media and Home Screen transitions. The media-only samples were approximately 18–19.7 fps. These readings are not a sustained average or a guarantee of the 30 fps target.

An idle Home Screen remained connected while the Windows app was minimized for approximately 49 seconds and restored. The same native receiver session continued receiving feedback without stop/error events, and the unchanged phone picture was visible after restore. The UI identified the picture as unchanged with an active connection; this is not evidence of a newly captured agent screenshot.

After approximately 206 seconds from the first decoded frame, the owner intentionally disconnected and reconnected once. The same receiver process authenticated the new session, selected HEVC and displayed new frames. The owner and GUI both confirmed that the picture returned, with approximately 110 further seconds of feedback observed without errors.

A subsequent test on a regular Wi-Fi router also authenticated the same phone, selected HEVC and displayed its picture with USB unplugged. The owner and GUI both confirmed the picture, and the idle preview reported an unchanged screen with an active connection. Protocol feedback continued for approximately 74 seconds after the first decoded frame without renderer errors. The phone then requested session teardown and the app returned to its connection prompt. The owner confirmed having stopped mirroring or locked the phone; which of those two actions occurred was not distinguished. This was a successful short session ending after an owner action. This router test did not measure FPS; the preview-rate samples above apply only to the hotspot.

The later desktop redesign was also checked with live AirPlay video. The owner confirmed the larger picture, and expanding and restoring the view kept the same receiver process active. More than 100 seconds of protocol feedback continued without renderer errors or stream stops during that check. Brief preview readings were approximately 19.9–21.3 fps; these are separate UI samples, not a sustained performance measurement or evidence that a layout change increases the source frame rate.

These results cover one phone and PC, two tested network arrangements and one successful hotspot reconnect. The cause of the earlier failed network attempts remains unresolved; the later router success does not establish that all routers or network conditions work. Rotation, repeated reconnects, longer idle sessions and other devices require further validation. The separate Paired Wi-Fi developer-service transport remains unverified.
