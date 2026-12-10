# iPhone Control - free public beta

iPhone Control lets you use your Windows keyboard and mouse with a nearby
iPhone while viewing its screen on the PC. No jailbreak or extra hardware bridge
is required. The Windows download is free to use.

The beta combines AirPlay screen viewing, Bluetooth pointer and basic keyboard
input, and an optional local CLI/MCP bridge for AI agents. Download the Windows
ZIP from this repository's **Releases** page, extract all files and open
`IPhoneControl.exe`. Follow the [installation and usage guide](customer-setup.md).
The bundled AirPlay path needs no separate Python or .NET SDK installation.

## Before using it

- Use Windows x64 with a Bluetooth adapter and driver that expose the BLE
  peripheral role. A Bluetooth version number alone does not establish support.
- Keep the iPhone nearby, enable AssistiveTouch, and use a local network that
  allows the phone and PC to reach each other for AirPlay.
- Input uses relative pointer movement and basic US-layout typing. Absolute
  touchscreen coordinates, multitouch and arbitrary Unicode typing are absent.
- Manual and agent input are separate modes. Agent image access requires
  separate permission and may send phone content to the selected agent provider.
- The build is unsigned. Windows or organizational policy may prevent it from
  running. Do not disable protections to run it.

This is experimental software with live evidence from one Windows PC and one
iPhone. Compatibility with every adapter, router, iOS version or agent client is
not established. Frame-rate targets, example workflows and earlier successful
tests are not guarantees for another setup. See the README's validation record
and the [agent workflow limits](agent-workflows.md).

## Optional support

Free to use. Optional support via the
[coin page](https://pump.fun/coin/7rakHU6w5DBaVBCDgfLoYRBSrdg7RbNZgmSG1eTfpump).
No purchase or coin holding is required. Support does not unlock features,
change the software license or guarantee future work.

## Downloads and source

The release provides a Windows application ZIP, a matching application/helper
source ZIP and a matching native corresponding-source ZIP. Only the Windows ZIP
is needed to run the app. Source downloads are available at no extra charge;
licenses and notices remain with the software.

See [public release files](public-release.md) for the download roles and
[publishing](publishing.md) for the maintainer's packaging workflow.
