# iPhone Screen Control Using Windows

Control an iPhone from a Windows PC using Bluetooth Low Energy keyboard and mouse input, without jailbreaking or an extra hardware bridge.

**Version 0.6.0-beta.1 is experimental early-access software.** It includes an integrated AirPlay receiver for the iPhone's **Control Center → Screen Mirroring** menu. Earlier pointer movement, text entry, and USB preview tests used one iPhone. Compatibility across adapters, iOS versions, gestures, and reconnection scenarios is not established. See the validation scope below before relying on wireless operation.

**Free to download and use.** No purchase, account or coin holding is required to use the app.

## Download and start

1. Open **Releases** on this repository's main page and choose the current beta. Download the Windows asset whose name ends in **`-win-x64.zip`**. GitHub's automatic **Source code** downloads and the **native-sources** archive are for developers.
2. In Windows File Explorer, right-click the ZIP and choose **Extract All**. Open **`IPhoneControl.exe`** from the extracted folder. Keep the entire folder together.
3. Keep the PC and iPhone on the same local Wi-Fi. In **Connect**, choose **Wi-Fi · AirPlay → Start mirroring**. On the iPhone, choose **Control Center → Screen Mirroring → iPhone Control** and enter the code shown in the Windows app.
4. To add mouse and keyboard input, enable **Settings → Accessibility → Touch → AssistiveTouch** on the iPhone. Choose **Start Bluetooth** in the app, pair using **AssistiveTouch → Devices → Bluetooth Devices**, select the phone in the app, then choose **Enable control**.
5. Use **Pause** to stop input. See the [installation and usage guide](docs/customer-setup.md) for typing, pointer alignment, agents and troubleshooting.

The complete Windows download includes .NET, the AirPlay receiver and its Python runtime. **You do not need to install Python, a .NET SDK, PowerShell or a paid receiver to use bundled AirPlay.** USB mirroring has a separate optional [developer setup](docs/mirroring.md).

This beta is unsigned and has limited device coverage. Windows or an organization's policy may block it; do not disable security protections to run it. A compatible Bluetooth adapter must support the BLE peripheral role. Review [requirements](#requirements) and [known limits](#verification-and-known-limits).

## Optional support

Free to use. Optional support via the [coin page](https://pump.fun/coin/7rakHU6w5DBaVBCDgfLoYRBSrdg7RbNZgmSG1eTfpump). Support is entirely optional and does not unlock features, change the software license or guarantee future work.

## New in 0.6

- Fresh phone frames wake waiting agents directly rather than waiting for a polling timer.
- Observed actions expose controller timing breakdowns and avoid duplicate release work only after both release reports are accepted by the Bluetooth stack. Failure cleanup remains conservative.
- Pause and release interrupt waiting observations. Input and image consent remain separate.
- Agent capabilities and focused-field type-and-observe tools make discovery and short feedback loops easier.
- Performance evidence uses synthetic offline backends, not a new phone latency measurement. See the verification report before interpreting speed claims.

## New in 0.5.2

- Pointer controls use two auto-sized rows so alignment/Gain remain available at narrow widths. Hidden layout tests cover repeated resizing and larger fonts.

## New in 0.5.1

- Explicit swipe_view helper holds and drags the current pointer; it is separate from wheel scrolling and requires a visibly safe start point.
- Manual Align pointer consumes a local anchor click without sending it to the phone; fine fractional Gain adjusts relative travel.
- Manual movement starts immediately and coalesces while BLE is busy, avoiding the extra UI timer wait. Bluetooth/video delay remains.
- Pixel-perfect matching, native touch swipes and TikTok advancement are not guaranteed by relative HID.

## New in 0.5

Agents now have `observe`, `navigate`, `scroll_view` and `act` helpers in addition to the compatible primitive commands. One bounded action can return a newly received image in the same call. Image-sharing permission is checked before observed input, and an image failure is reported separately from input that may already have happened. Pause remains independent.

Home and search use keyboard shortcuts. Previous-app switching is experimental, not a guaranteed recent-apps overview. Directional scroll sends paced wheel ticks, not a touchscreen swipe. A later authorized test visually confirmed three TikTok feed advances using held-pointer upward swipes on one phone; wheel-only tests did not advance the feed. This is limited setup-specific evidence, not universal compatibility. See [agent workflows](docs/agent-workflows.md) for exact boundaries and safer action/image loops.

## New in 0.4.2

- A **Pause** button stays visible across tabs and in expanded view. It pauses input without ending your screen connection; image sharing remains a separate permission.
- **More > Session check** shows screen, selected-phone keyboard/pointer, input and agent readiness, with a practical next step.
- **Copy safe support summary** copies only version and readiness guidance. It excludes device names, identifiers, paths, pairing codes, screenshots and activity logs.
- Agent clients can check `status` before agent access is enabled. Input and screenshots still require their existing explicit permissions. Capability flags now describe the selected phone rather than any connected device.

## What it does

- Presents the PC as a standard Bluetooth HID keyboard and mouse.
- Provides a relative pointer pad, tap/drag/scroll controls, and basic US-layout text input.
- Displays an integrated phone view through AirPlay, USB, or experimental paired Wi-Fi. Manual video targets 30 fps; agent mode returns only newly received or captured frames.
- Exposes an opt-in local agent interface through a CLI and an MCP stdio bridge.
- Gives the phone image most of the window, with an expandable live view and separate connection, manual-control, and agent panels.
- Includes copyable connection instructions and prompts for Codex, Hermes, Claude Desktop, and Claude Code under **Agents → Open agent setup**.
- Keeps input disabled until a connected device is selected and control is explicitly enabled.

The pointer controls are relative. A location in the preview is **not** an absolute touchscreen coordinate. Full multitouch is not included.

## Requirements

- Windows 10 build 19041 or newer; Windows 11 is recommended for the initial prototype.
- A Bluetooth adapter and driver that expose the **Bluetooth LE peripheral role**. A Bluetooth version number alone does not guarantee this capability.
- An iPhone with **AssistiveTouch** enabled and Bluetooth available.
- For AirPlay: the native receiver and portable Python runtime included in a complete Windows download, with both devices on the same network. This path does not require a separate Python installation, USB trust or developer support. Source-only builds must stage the runtimes separately. See [AirPlay setup](docs/airplay.md).
- For USB or paired Wi-Fi: iOS 27.x, Developer Mode, prepared Apple developer display support, and 64-bit Python 3.12 or newer. USB requires an unlocked trusted connection; paired Wi-Fi requires explicit preparation over USB. See [developer mirroring setup](docs/mirroring.md).

## Build from source (developers)

Install the .NET 8 SDK and PowerShell 7, then run:

```powershell
pwsh -File scripts/Build.ps1 -Restore
```

Open `output/IPhoneControl/IPhoneControl.exe`, or use **Open iPhone Control.cmd** in the project folder. Keep the published output folder together. The Windows publish includes its .NET runtime.

## Connect the iPhone

1. On iPhone, enable **Settings → Accessibility → Touch → AssistiveTouch**.
2. In the controller's **Connect** panel, choose **Start Bluetooth**. Windows advertises using the PC's current computer name. **Show pairing steps** opens the instructions beside the controls.
3. On iPhone, open **AssistiveTouch → Devices → Bluetooth Devices** and pair with the PC. Accept the matching pairing prompts yourself.
4. Wait for keyboard and/or pointer subscriptions to appear in the controller. Select the intended iPhone and choose **Enable control**.
5. Move the PC pointer within the control pad. Left click taps, holding left while moving drags, and the wheel scrolls. Adjust pointer speed if needed.
6. To type, focus a text field on iPhone, open **Controls**, enter text, and choose **Send text to iPhone**. Use a US hardware-keyboard layout on iPhone for matching punctuation. Unsupported characters are rejected before a text action starts.

**Pause** is available across tabs and in expanded view. **Escape also pauses control while the controller window has focus.** Pausing input does not stop mirroring or revoke image-sharing permission. Stop Bluetooth or close the app to end the session. Minimizing the window or switching to another app releases held keys and buttons while keeping control enabled. Manual and agent control remain separate modes. Reconnection does not automatically re-enable input.

## Live picture

For wireless Screen Mirroring, follow [AirPlay setup](docs/airplay.md), open **Connect**, choose **Wi-Fi · AirPlay** and **Start mirroring**, then select **iPhone Control** in the iPhone's Screen Mirroring menu. Enter the connection code displayed in the Windows app when asked. Bluetooth continues to carry pointer and keyboard control. AirPlay is the initial selection; the app does not start a connection automatically.

For **USB cable**, follow [developer mirroring setup](docs/mirroring.md). Manual mode decodes HEVC video into JPEG frames targeting 30 fps. Agent mode uses slower successive developer-service PNG captures. The separate **Paired Wi-Fi · experimental** option uses those developer services and remains unverified after timed-out connection attempts; it is distinct from AirPlay.

No paid screen receiver is required. AirPlay uses a separately built GPL UxPlay process and decodes received video in memory. Changing transport or agent mode restarts the receiver and clears image-sharing consent. For AirPlay, reconnect from the phone after a mode change; enable image sharing and input again after the new view is ready.

Choose **Expand view**, or press **F11**, to maximize the window and hide the side panel. **Restore layout** or F11 returns to the previous layout without restarting mirroring. **Show activity** opens the connection log when needed; it stays hidden by default.

Alternatively, open an existing USB/AirPlay receiver and use **More → Find viewer windows → the phone's viewer window → Use selected window**. Keep that external window open and restored.

The preview does not record video. Agent screenshot access is a separate opt-in action and can expose phone content to the agent client. See [agent setup](docs/agent-guide.md) and [privacy](docs/privacy.md). External viewers have their own privacy behavior and licenses.

## Agent use

The `iphone-control-agent` CLI returns structured JSON. Its `mcp` mode exposes tools to an MCP-capable agent over standard input/output. The desktop app must be running and connected to the chosen phone. Input and images require their separate explicit permissions. The examples below run from the extracted Windows folder; developers can use `output/IPhoneControl` instead.

```powershell
.\iphone-control-agent.exe status
.\iphone-control-agent.exe move --dx 40 --dy 0
.\iphone-control-agent.exe type --text "Hello from the PC"
.\iphone-control-agent.exe pause
```

Choose **Agents → Open agent setup** for instructions that contain the current executable path, a copyable client-specific connection prompt, and CLI examples. The **Agents** panel also contains the separate control and image-sharing permissions. The prompt checks status without taking a screenshot or sending input. Follow the [client setup guide](docs/agent-setup.md) and [agent guide](docs/agent-guide.md) for configuration, exact commands, and limits. The agent endpoints use local named pipes restricted to the current Windows user; they do not start an HTTP server.

## Verification and known limits

The redesigned workspace was checked at its normal size and at approximately 900 pixels wide. The owner confirmed the larger live AirPlay picture. At a comparable window height on the tested display, the portrait phone image grew from approximately 270 to 607 pixels tall; expanded view showed approximately 785 pixels. Expanding and restoring the live view kept the same receiver running, with more than 100 seconds of continuing feedback and no renderer errors or stream stops during the check. Brief preview readings were approximately 19.9–21.3 fps, not a sustained average. These dimensions depend on the display, window size and phone aspect ratio.

Earlier, the installed app's manual USB preview showed approximately **27–29 fps** in five foreground samples over 12 seconds. A separate sample during UI capture showed 25.7 fps. These are short sampled readings, not a 60-second rendering average or a guarantee for other devices. The earlier **Agent setup** guide was visually checked, and its **Copy setup** button worked; that does not establish a live connection in every agent client.

Separately, the manual USB backend passed a 60-second test: 1,723 JPEG frames, a steady rate around 30–32 fps, no decoding errors, and a maximum observed frame gap of 0.07 seconds. This measured the receiver through an in-memory decoder. Agent mode uses independent fresh captures rather than the faster manual preview.

**Live AirPlay video was verified on one iPhone over both its Wi-Fi hotspot and a regular Wi-Fi router, with USB unplugged.** Authentication and HEVC negotiation succeeded, the controller displayed the phone picture, and the owner confirmed the picture in both network tests. Short live-preview readings on the hotspot showed approximately **18–21.2 fps**; these are not a sustained average or a guarantee for other devices. The router test used an idle screen and did not measure FPS. On the hotspot, a static phone screen stayed connected through approximately 49 seconds with the app minimized and was visible after restore, with uninterrupted protocol feedback and no stop/error events. One intentional hotspot disconnect and reconnect also restored the live picture in the same receiver process. The cause of earlier network failures remains unknown; rotation and broader network, device and reconnection compatibility require further validation. Earlier **Paired Wi-Fi** developer-service attempts did not establish a session. See [AirPlay validation](docs/airplay.md) for the exact scope.

### Earlier validation (0.1–0.2)

- Manual validation confirmed pointer movement and the correct text appearing in a focused blank note.
- A live phone-window preview was successfully embedded in the controller.
- The 0.2 USB preview displayed a live phone image in the controller for more than three minutes; the device owner confirmed it matched and updated while navigating with manual Bluetooth control. Testing was limited to one iOS 27.2 device; broader compatibility remains unverified.
- The 0.2 fresh-capture receiver passed a 60-second idle-phone check: 219 fresh captures, no capture errors, and a largest observed frame gap of 2.09 seconds. Its observed update rate varied around 1–5 captures per second. This is historical evidence for the slower capture path, not a measurement of 0.3 manual video or Wi-Fi.
- The local agent CLI submitted pointer movement, pause blocked later input, and both CLI and MCP returned a selected-window screenshot. Screenshot sharing off rejected image requests.

### Ongoing limits

- Automated tests validate HID report encoding, the agent protocol, configuration quoting, and mirroring behavior with fixtures. They do not simulate a complete iOS session or prove Bluetooth delivery.
- Tap, drag, scrolling, lock/unlock, reconnect, pointer acceleration, and rotation need broader device testing.
- Basic US-layout typing only; no arbitrary Unicode clipboard injection.
- Single app instance. Close it before rebuilding or running a Bluetooth probe.

## Diagnostics and publication

`scripts/Probe-Bluetooth.ps1` reads adapter capabilities using Windows PowerShell 5.1. Runtime probes and session logs can contain local device names, identifiers, and paths. Keep them private; do not attach them to a public issue without redaction.

Prepare a source-only upload with:

```powershell
pwsh -File scripts/Export-Public.ps1
```

The exporter uses an explicit source allowlist, scans the result, verifies the ZIP, and excludes runtime data, build output, local tools, debug symbols, and Git history. A separate `Export-Binary.ps1` packages a fresh Windows publish folder with runtime licenses and privacy checks. See [publishing](docs/publishing.md). Neither script uploads anything.

## Source and license

The original Windows controller, agent CLI, and AirPlay Python wrapper are available under the [MIT license](LICENSE). The separate native AirPlay receiver is a modified **GPL-3.0-or-later UxPlay** build; its original bridge source, patch, and build instructions are under `native/airplay`. The USB/paired-Wi-Fi Python receiver and support-preparation program are also **GPL-3.0-or-later**, with `COPYING` and `NOTICE.md` beside them. Dependencies retain their own terms. Public native binary distribution requires complete corresponding sources and notices; a locally working build alone does not satisfy that requirement.

The BLE HID service structure and report layout were informed by the MIT-licensed [windows-ble-hid project](https://github.com/abhishek-raj/windows-ble-hid). Its attribution is preserved in [third-party notices](src/IPhoneControl.Core/THIRD-PARTY-NOTICES.md).

This project is independent and is not affiliated with Apple or Microsoft.


