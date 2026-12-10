# USB and Wi-Fi mirroring helper licenses

`airplay_receiver.py` is original MIT-licensed subprocess integration. Its separate native receiver uses GPL-3.0-or-later UxPlay and the bridge under `native/airplay`; their licenses are not replaced by the wrapper's license. Native runtime dependency source and notice requirements apply independently.

`receiver.py` and `prepare_support.py` are licensed under GNU GPL version 3 or any later version. The complete
GPL version 3 text is in `COPYING`. The rest of this repository's license does not
replace these helpers' licenses or the licenses of their dependencies.

The helper adapts HEVC RTP reassembly and Apple receiver-feedback behavior from
[`pymobiledevice3` 11.50.0](https://github.com/doronz88/pymobiledevice3), by doronz88,
matan1008, and its contributors, licensed GPL-3.0-or-later. Relevant upstream files:

- `pymobiledevice3/remote/core_device/screen_stream.py`
- `pymobiledevice3/remote/core_device/display_service.py`
- `pymobiledevice3/remote/userspace_tunnel.py`
- `pymobiledevice3/remote/tunnel_service.py` (paired CoreDeviceProxy transport)
- `pymobiledevice3/lockdown.py` (existing-pairing Wi-Fi discovery)
- `pymobiledevice3/services/dvt/instruments/screenshot.py` (successive fresh device captures)
- `pymobiledevice3/services/dvt/instruments/dvt_provider.py` (developer screenshot channel)
- `pymobiledevice3/services/power_assertion.py` (best-effort session keep-awake requests)
- `pymobiledevice3/services/cryptexd.py` (called by explicit developer-support setup)
- `pymobiledevice3/restore/tss.py` (ticket construction used by explicit setup)

Changes here provide a screen-image subprocess protocol, bounded frame buffering,
successive fresh device captures, sanitized status messages, explicit setup boundaries,
and in-memory PNG/JPEG output. Agent mode uses successive fresh developer screenshots;
human mode uses HEVC video and JPEG preview with RTCP-based idle liveness. USB and
Wi-Fi use an explicitly selected already-paired device. The separate Prepare Wi-Fi
action may enable Wi-Fi connections for the one connected trusted USB device and
remembers that target in private local runtime state. Start never enables pairing
or Wi-Fi settings. No upstream HTTP server, audio, or input-control interface is exposed.

Dependencies are installed separately from PyPI. Their own license files remain
in the Python environment. PyAV is BSD-3-Clause and its FFmpeg components carry
their respective licenses; Pillow 13.0.0 declares the MIT-CMU license. Redistributing installed
dependencies or bundled binaries requires preserving their applicable notices
and satisfying their corresponding source obligations. This source tree does not
bundle Apple developer images, pairing records, Python wheels, or FFmpeg binaries.
