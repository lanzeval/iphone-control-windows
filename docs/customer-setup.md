# Install and use iPhone Control

iPhone Control is a free experimental Windows app. This guide is for the
ready-to-run Windows download; building the source is optional.

## 1. Download and open

1. Open **Releases** on this repository's main page and choose the beta you want to use.
2. Download the asset ending in **`-win-x64.zip`**. Do not choose GitHub's automatic
   **Source code** ZIP or the **native-sources** archive to install the app.
3. In File Explorer, right-click the ZIP, choose **Extract All**, and open the
   extracted folder. Open **`IPhoneControl.exe`**. Keep all extracted files together;
   copying only the EXE will leave required files behind.

The full Windows download includes .NET, the native AirPlay receiver and its
isolated Python/Pillow runtime. **Bundled AirPlay requires no separate Python,
PowerShell, .NET SDK, paid screen receiver, USB cable or Apple developer setup.**

Use Windows x64, Windows 10 build 19041 or newer or Windows 11. Phone input needs a
Bluetooth adapter and driver that support the **BLE peripheral role**. A Bluetooth
version number alone does not establish that capability. The build is unsigned;
Windows or organizational policy may block it. Do not disable protections to run
it. Read the release notes for the exact build's validation scope.

## 2. Show the phone screen with AirPlay

1. Keep the PC and iPhone on the same local Wi-Fi network and unlock the phone.
2. In the Windows app, open **Connect**, select **Wi-Fi · AirPlay**, and choose
   **Start mirroring**. If Windows requests firewall access, review the receiver
   and choose access appropriate for your trusted network yourself.
3. On iPhone, open **Control Center → Screen Mirroring → iPhone Control**.
4. Enter the code displayed in the Windows app and wait for the live picture.

AirPlay supplies the picture. Bluetooth supplies mouse and keyboard input, which
is enabled separately below. **Expand view** or **F11** enlarges the picture;
**Restore layout** or F11 restores the side panel without restarting mirroring.

## 3. Add mouse and keyboard control

1. On iPhone, enable **Settings → Accessibility → Touch → AssistiveTouch**.
2. In the app's **Connect** panel, choose **Start Bluetooth**. Choose **Show pairing
   steps** if needed. The PC advertises using its current computer name.
3. On iPhone, open **AssistiveTouch → Devices → Bluetooth Devices** and pair with
   the PC. Review and accept any matching pairing prompts yourself.
4. In the app, select the intended iPhone after keyboard/pointer subscriptions
   appear, then choose **Enable control**. A visible picture alone does not enable
   input. Check that the selected phone has the input capabilities you need.

Keep **Allow agent control** off for manual use. Move the PC pointer within the
phone control area; left-click taps, holding left while moving drags, and the
wheel scrolls. Pointer travel is relative: preview coordinates are not absolute
phone touchscreen coordinates. Use **Align pointer** and **Gain** to adjust local
alignment and travel; iOS acceleration can still cause drift. Alignment consumes
its local anchor click without tapping the phone.

To type, focus the desired text field on iPhone, open **Controls**, enter text and
choose **Send text to iPhone**. Use a US hardware-keyboard layout on the iPhone for
matching punctuation. Basic US-layout text is supported; arbitrary Unicode and
multitouch are not.

**Pause** stops input and remains available across tabs and expanded view.
**Escape** also pauses while the app has focus. Pause does not stop mirroring or
revoke image-sharing permission. Use **Stop** in the screen-sharing section to
stop the picture, disable image sharing when done with an agent, and stop
Bluetooth or close the app to end the connection. Reconnection does not
necessarily re-enable input: check the app before continuing.

## 4. Connect an AI agent (optional)

Use an agent client running natively on the same Windows PC and under the same
Windows user. The bridge provides local **MCP over stdio** and a **JSON CLI**; it
has no HTTP URL or app API key. The agent provider may have its own login or fees.

1. Connect the phone and start mirroring first.
2. Open **Agents** and enable **Allow agent control**. Changing mode restarts the
   receiver and pauses input. For AirPlay, reconnect from the iPhone using the
   current code and wait for the preview.
3. Enable **Share phone image with agents** if the task needs images. Phone images
   may be sent to the chosen agent provider. Image permission and input permission
   are separate.
4. Return to **Connect → Enable control** last.
5. Open **Agents → Open agent setup**, choose Codex, Hermes, Claude Desktop or
   Claude Code, and follow that client's connection instructions. Refresh/restart
   the client as directed, then use the provided prompt for a status-only check.

**This PC** generates the executable path for your installation. **Shareable
template** uses `<INSTALL_FOLDER>\iphone-control-agent.exe`; replace the
placeholder before using it. Copying instructions does not register a server or
grant permissions. Keep generated personal paths in local configuration. See
[client-specific MCP setup](agent-setup.md), [CLI reference](agent-guide.md) and
[agent workflows](agent-workflows.md).

For direct CLI use, open PowerShell in the extracted app folder while the app is
running:

```powershell
.\iphone-control-agent.exe status
.\iphone-control-agent.exe pause
```

These examples inspect readiness and pause input. Only send typing, clicks or
navigation for an intended phone task, and verify what actually happened on the
screen. WSL, containers, remote agent backends and every client configuration have
not all been validated. Generated setup recipes do not prove a live connection.

## USB and paired Wi-Fi (optional)

**USB cable** uses a separate Apple developer-service route. It needs Apple's USB
driver/device trust, owner-enabled Developer Mode, a full Python installation and
explicit developer display support preparation. Follow [USB setup](mirroring.md)
before selecting **USB cable → Start mirroring**. Do not run that setup just to
use bundled AirPlay.

**Paired Wi-Fi · experimental** is another developer-service route prepared over
USB. It is different from AirPlay and remains unverified for successful unplugged
operation. Use **Wi-Fi · AirPlay** for the iPhone's Screen Mirroring menu.

## If something does not work

| Symptom | Next step |
|---|---|
| EXE will not start or reports missing files | Extract the whole Windows ZIP and keep the folder together. Check the release's platform and trust limitations. A source ZIP cannot run the app. |
| iPhone Control is absent from Screen Mirroring | Confirm **Start mirroring**, the same reachable local network, and receiver firewall access for the current app location. Guest-network isolation or a VPN can block local discovery. Use an appropriate trusted network or the separately prepared USB route. |
| Picture works but taps/typing do not | Check AssistiveTouch, Bluetooth pairing, selected phone, subscriptions, **Enable control**, and the chosen manual/agent mode. |
| Pointer drifts or text punctuation differs | Use **Align pointer** and **Gain** for relative travel; use a US hardware-keyboard layout on the phone for text. Absolute touch positioning is not supported. |
| Agent sees no tool or cannot connect | Use **Open agent setup** for the actual client, confirm the local executable path, and refresh the client. A chat prompt alone cannot register an MCP server. |
| Agent screenshot is unavailable | Check separate image-sharing consent, an unlocked phone and a fresh live frame. Reconnect after a mode/transport change and enable permissions again. Stale images are not returned as current. |
| Unsure which connection step failed | Open **More → Session check** and follow its next step. **Copy safe support summary** gives version/readiness information for an issue report. |

Do not attach raw logs, pairing files, phone screenshots, connection codes or
private agent configuration to a public issue. Review any content you share.
See [privacy](privacy.md) and [public release files](public-release.md).

Live phone evidence covers one PC and iPhone. The target frame rate and earlier
successful sessions do not guarantee compatibility or performance on another
adapter, network or iOS release.

## Portable runtime provenance and notices

The AirPlay Python runtime uses official CPython 3.14.10 embeddable Windows x64
binaries and the Pillow 13.0.0 CPython 3.14 Windows x64 wheel, pinned by SHA-256.
Its original archives remain in `python-runtime/vendor/`. Packaging validates
each extracted file against those archives, preserves licenses, and permits only
the reviewed isolated path configuration and attribution notice as generated
files. It rejects extra files, changed binaries/notices, and filesystem links.

`python-runtime/LICENSE.txt` preserves CPython and bundled dependency terms,
including Microsoft's terms for its runtime DLLs. Pillow's complete combined
notices are in `python-runtime/Lib/site-packages/pillow-13.0.0.dist-info/licenses/LICENSE`.
This product is based in part on the work of the FreeType Team and the
Independent JPEG Group. FreeType is used under its FreeType License option;
its alternative GPL license is not the selected option for this Python package.
The native AirPlay receiver has separate GPL and dependency obligations.

The first local runtime check passed the 19 existing offline AirPlay helper
tests with the bundled interpreter. That does not replace a clean-machine or
live-phone acceptance test of the complete customer download.

Maintainers can stage this optional runtime with
`pwsh -File scripts/Stage-AirPlayPythonRuntime.ps1`, then run
`pwsh -File tests/RuntimePackagingTests/Test-PythonRuntimePackage.ps1`.
These are maintainer commands, not customer installation steps. The stage script
does not install globally, register PATH, start a receiver, change firewall
rules, access a phone or install pip.

Official references: [Python release and checksums](https://www.python.org/downloads/release/python-31410/),
[Python embedding guidance](https://docs.python.org/3.14/using/windows.html#the-embeddable-package),
[Pillow package](https://pypi.org/project/pillow/13.0.0/),
[Pillow Windows binary support](https://pillow.readthedocs.io/en/stable/installation/basic-installation.html).
