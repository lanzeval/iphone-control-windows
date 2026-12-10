## 0.6.0-beta.1
- Added capabilities discovery and focused-field type_text with observation, for 17 MCP tools.
- Added controller-only queue, input, observation, cleanup and total timing metadata.
- Replaced fresh-frame polling with race-safe asynchronous notifications.
- Removed duplicate final cleanup only when both release reports are acknowledged by the Bluetooth stack; failed/unconfirmed cleanup retains the fallback.
- Pause/release now cancel standalone image waits as well as input sequences.
- Updated setup guidance for persistent MCP sessions and safe read-only discovery.
- Offline benchmarks isolate local overhead; no new physical phone latency measurement or universal compatibility claim.

## 0.5.2-beta.1
- Split pointer actions and alignment/Gain into separate wrapping rows, removing narrow-window toolbar scrollbars and Align-button clipping.
- Added 12 hidden WinForms layout checks across narrow/wide/repeated widths and two font sizes. No phone-control behavior changed from 0.5.1.

## 0.5.1-beta.1
- Explicit swipe_view held-button drag helper with fresh observation and partial outcomes; wheel scrolling remains separate.
- Manual click-free pointer alignment and fine fractional gain; ignores letterbox movement/clicks.
- Immediate coalesced manual motion dispatch removes the extra UI timer wait while preserving Bluetooth pacing.
- Relative HID still has no absolute cursor feedback; swipe success and exact pointer matching are not claimed without live evidence.

# 0.5.0-beta.1

- Added named Home/search/previous-app navigation, paced directional wheel input, fresh observe and single-action-plus-observation tools across MCP and CLI.
- Added post-request frame barriers using sequence/generation and bounded deadlines; cached screenshot remains available for compatibility.
- Preserved permission preflight, input cancellation and separate partial outcomes when observation fails after input.
- Added explicit capability/compatibility guidance. No absolute touchscreen mapping, universal recent-apps overview or TikTok-scroll fix is claimed.
- Added regression coverage for signed wheel forwarding, new-frame waits, source changes, cancellation and deadlines.
# 0.4.2-beta.1

- Added an always-visible Pause action, including expanded view.
- Added live session readiness and actionable guidance in More, with an identifier-free support summary.
- Fixed selected-phone keyboard and pointer capability reporting.
- Allowed side-effect-free agent status checks before opt-in while preserving input/image permissions.
- Added exhaustive readiness permission-combination tests and disabled-agent protocol regressions.
- Added customer quickstart and seller preparation documents. Remains unsigned experimental early access; broader compatibility is not established.
# Changelog

## 0.4.1-beta.1 — early-access packaging

- Bundled, isolated AirPlay Python runtime with pinned official CPython/Pillow archives and preserved dependency notices. USB developer services retain their separate optional environment.
- Logs, mirroring caches and pairing state use per-user storage. Legacy pairing/Wi-Fi state import is bounded and does not overwrite existing records or move Python environments. Logging failures no longer prevent startup.
- Streaming native corresponding-source companion archives keep large build-source downloads separate from the runnable Windows folder. Full source completeness and acquisition verification remain required before native binary export.
- Product version reporting now comes from the shared build version. Added customer setup, early-access scope and release-delivery instructions.
- This change does not establish broad device compatibility, complete agent-client acceptance, code-signing reputation or an active payment channel.

## 0.4.0 — integrated AirPlay Screen Mirroring

- Agent setup now distinguishes runnable instructions generated for **This PC** from a **Shareable template**. Template setup, prompts and CLI examples all use a replaceable installation folder, including copied content.
- Redesigned the desktop workspace around a larger live phone image. **Connect**, **Controls**, **Agents**, and **More** separate setup, manual typing, agent permissions, and external viewer sources.
- Added **Expand view** / **F11**, which maximizes the preview and hides the side panel without restarting the stream. The activity log is collapsed by default, and pairing instructions open on demand.
- Refreshed the agent setup guide with distinct preparation, connection, and prompt sections, retaining copyable client-specific instructions and separate permissions.
- Verified the enlarged live AirPlay picture and expansion/restoration in the installed redesign. The receiver stayed active through the layout changes, with more than 100 seconds of feedback and no renderer errors or stream stops during that check. Brief preview readings were approximately 19.9–21.3 fps, not a sustained average.
- Added **Wi-Fi · AirPlay** beside USB cable and experimental Paired Wi-Fi in the Connect panel. A separate GPL UxPlay receiver delivers decoded frames directly into the controller; no external viewer or paid mirroring subscription is used.
- Displays a random per-start connection code in the local UI. The code is passed privately to the receiver, not included in command lines, agent status, or logs.
- Manual mode uses bounded JPEG frames; agent mode creates PNGs only from newly received frames. Stop, sender changes, and mode changes clear old frames and image-sharing consent.
- Portable receiver build scripts, pinned upstream source, original IPC bridge, and offline frame/lifecycle tests. Native dependency binary redistribution remains gated on complete corresponding sources.
- Fixed two native authentication crashes involving malformed Digest input and cached credentials without a current server nonce; added regression tests against the actual parser and handler.
- Enabled H.264/HEVC negotiation and bundled software decoding. The output frame-rate limit is a ceiling, allowing slower source video without rejecting the pipeline or duplicating frames.
- Optional bounded native diagnostics remain off by default. Events and renderer domain/code/stage/reason categories exclude request contents, authentication values, identifiers, raw error text and images.
- REA-assisted static research and a bounded runtime request-dispatch check are documented separately from implementation. No proprietary binaries or decompiler output are included.
- Verified a live iPhone HEVC picture over both its Wi-Fi hotspot and a regular Wi-Fi router with USB unplugged; the owner confirmed the picture in both tests. Short hotspot preview readings showed approximately 18–21.2 fps, not a sustained average; the idle-screen router test did not measure FPS. On the hotspot, a static screen stayed connected through approximately 49 seconds of app minimization and restore without stop/error events, and one intentional disconnect and reconnect restored the live picture in the same receiver process. The cause of earlier network failures remains unknown; broader network, device and reconnection behavior remains unverified.

## 0.3.0 — faster manual preview, paired Wi-Fi, and agent setup

- Separate mirroring paths: HEVC video decoded into bounded JPEG frames for manual use, targeting 30 fps; successive fresh developer-service PNG captures for agents.
- USB/Wi-Fi transport selector and explicit **Prepare Wi-Fi** action over an existing trusted USB connection. Wireless preparation enables paired access and stores the target only in ignored local runtime state; normal Start never pairs or changes that setting.
- Wi-Fi uses paired developer services on the same network. Bluetooth still carries nearby keyboard and pointer control; this is not an AirPlay receiver.
- A static manual image can remain visible while video transport is healthy. Its timestamp is not refreshed, and it is never passed to agents as a fresh screenshot.
- Mode and transport changes restart the view and clear image-sharing consent. Enabling agent mode pauses input, so enable control last.
- In-app **Agent setup** instructions, connection prompts, CLI examples, and tool reference for Codex, Hermes, Claude Desktop, and Claude Code. Instructions use the current installation path; the app does not edit client configuration.
- Status-only connection prompts, safe path quoting, and offline configuration/parser regression checks.
- The installed app's manual USB preview showed approximately 27–29 fps in five foreground samples over 12 seconds on the tested device; this is not a sustained average or a guarantee for other devices. The receiver separately passed a 60-second backend check. Wi-Fi preparation succeeded, but a wireless session could not be established, so unplugged mirroring remains experimental and unverified.

## 0.2.0 — integrated USB mirroring

- Optional iOS 27 USB mirroring using successive fresh device still captures displayed inside the Windows controller.
- Separate manual and agent input modes; image sharing remains explicitly opt-in.
- Temporary USB frame gaps preserve sharing consent while rejecting stale images; terminal disconnection still clears consent.
- Persistent developer screenshot connection with bounded capture requests; image freshness never advances from cached-image replay.
- Best-effort short session keep-awake requests, without changing Auto-Lock settings or automatically unlocking the phone.
- Switching apps or minimizing releases held input while keeping control enabled; Escape remains an explicit pause.
- Local Python environment setup and separate, explicit verified developer-support preparation.
- Scoped Python source/test packaging; virtual environments, bytecode, Apple images, and pairing state stay private.
- Separate GPL helper license and attribution alongside the original MIT Windows application.

## 0.1.0 — initial prototype

- Windows Bluetooth LE HID keyboard and relative mouse peripheral.
- Explicit device selection, input enable/pause, and release on stop.
- Desktop pointer, text, and navigation-key controls.
- Optional live preview from an existing phone screen-receiver window.
- Opt-in local CLI and MCP tools for agent control, with bounded commands and separately enabled screenshots.
- Selected-window screenshots through Windows Graphics Capture, including GPU-rendered viewers, with no desktop fallback.
- Offline report and protocol tests, separate source and Windows binary exports, and publication privacy checks.

Pointer movement and basic typing have manual validation on one iPhone. Broader device compatibility, gestures, and reconnect behavior remain experimental. An AirPlay receiver, absolute touchscreen-coordinate input, and full multitouch are not included.


