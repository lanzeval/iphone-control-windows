# AirPlay receiver bridge

This separate GPL-3.0-or-later executable adapts the pinned open-source
[UxPlay receiver](https://github.com/FDH2/UxPlay) to iPhone Control's local image
pipe. It does not contain code or assets from 3uAirPlayer. The main application's
license does not replace UxPlay's or its dependencies' licenses.

Build on Windows x64 with Git, Python 3.10+, PowerShell, and approximately 3 GB
of free disk space:

```powershell
./native/airplay/Build.ps1
```

The script verifies the portable MSYS2 base archive, installs signed UCRT64
packages inside `.tools/airplay`, checks the pinned upstream commit, applies
`uxplay-bridge.patch`, copies the bridge sources, and builds a portable runtime
at `.tools/airplay/runtime/uxplay.exe`. Nothing is added to the system PATH and
no service, firewall rule, or listener is created. `-SkipDependencyInstall`
reuses an existing toolchain. Package repositories evolve; `upstream.json`
records the tool versions tested initially and `runtime-manifest.json` records
the exact dependency versions and binary hashes in each local build.

## Receiver contract

The Python wrapper is the supported entry point. It launches the receiver with
`-n "iPhone Control" -nh -h265 -avdec -s 1600x1600 -fps 30 -as 0 -p 7100`.
The receiver advertises multicodec support and decodes both H264 and HEVC/H265
using the bundled GStreamer parsers and explicitly selected FFmpeg software
decoders. Both pipelines remain
available across sender changes and are flushed before each new session.
`IPHONE_CONTROL_PIPE=1` enables the bridge and
`IPHONE_CONTROL_AIRPLAY_PIN` supplies a required 4–8 digit session code. Never
put the code in command arguments or logs. The wrapper captures stdout and
discards upstream stderr. Upstream user configuration and persistent identity
files are disabled in bridge mode, as are audio, recording, cover art and HLS.
No phone images are written to disk.

Opt-in troubleshooting accepts `IPHONE_CONTROL_AIRPLAY_DIAGNOSTICS` as an
absolute local JSONL file path. It is disabled by default. The file contains
only elapsed milliseconds, fixed event names from `phone_diagnostics.h`, and
per-event counters. A renderer failure also records a fixed GStreamer error
domain, bounded numeric error code, whitelisted element factory and fixed
reason category. It is capped at 64 KiB and 1000 records. It never includes
request headers, bodies, addresses, device identifiers, authentication values,
screen pixels, or upstream logs. Each explicitly enabled launch replaces that
diagnostic file. Keep it in the app's private state directory, outside exports.

The wrapper sets `GST_PLUGIN_PATH_1_0` and `GST_PLUGIN_SYSTEM_PATH_1_0` to
`<runtime>/lib/gstreamer-1.0`, `GST_PLUGIN_SCANNER_1_0` to
`<runtime>/libexec/gstreamer-1.0/gst-plugin-scanner.exe`, and
`GST_REGISTRY_1_0` to a private cache file outside the public source tree.

Stdout begins with `IPM1`. Each packet is one type byte, a little-endian
32-bit payload size, and that many bytes. Type 1 contains identity-free JSON
`{"code":"waiting_for_sender"}`, `connected`, or `sender_disconnected`.
Type 3 contains a newly decoded JPEG, at most 8 MiB and 1600 pixels per axis.
The wrapper derives streaming state from new images and generates agent PNGs
only from new decoded samples. JPEG output is capped at 30 fps without
duplicating static frames. A bounded latest-frame mailbox replaces old images;
sender transitions discard queued/in-flight image copies using a generation
counter. At each negotiated video stream start the decoder pipelines are
synchronously stopped and flushed before the new sender is admitted; overlapping
streams stop the receiver rather than mixing senders. A single writer orders
any already-started packet before the sender transition barrier. Downstream consumers must clear frames and consent at
every sender transition.

An idle picture does not itself disconnect the receiver: actual AirPlay
feedback, normally every two seconds, keeps the connection alive. The bridge
forces a six-second missed-feedback threshold checked by a one-second timer,
giving approximately seven to eight seconds to report a silent/dead sender.
Before the first decoded frame, a 90-second grace period allows PIN entry.
Clean disconnects are reported immediately. Agent image freshness remains a
separate, stricter check. The receiver continues listening after sender loss.

Exact `stop` followed by a newline, or stdin EOF, exits the receiver and removes
its advertisements. The helper additionally owns a Windows kill-on-close job.
Network startup is explicit in the app: mDNS UDP 5353 plus TCP and UDP
7100–7102 on the local network. Screen Mirroring requires the phone and PC to
be reachable on the same LAN. Protected video playback is not supported.

## Source and redistribution

`LICENSE` is UxPlay's GPLv3 license; original per-file notices remain in the
upstream source. `phone_pipe.c`, `phone_pipe.h`, the patch, build scripts, and
tests in this directory are GPL-3.0-or-later. The runtime staging script copies
dependency license files and records package names, versions and upstream
URLs. GStreamer/FFmpeg and other libraries have their own licenses; some
runtime dependencies include GPL components.

Before publishing a binary, provide the complete corresponding UxPlay source
at the pinned commit with this patch and bridge files, and the corresponding
source/build materials required by each included dependency's license. The
dependency manifest and upstream URLs alone are not a substitute for that
source. A source-only repository can include this build recipe without
committing the locally generated binaries, package cache or private registry.

## Offline validation

`tests/phone_pipe_test.c` uses synthetic GStreamer frames and exercises the
actual binary pipe without a network listener or a phone. The integration
test validates JPEG decoding, framing, 30 fps delivery, stop and stdin EOF.
The optional `renderer-boundary-test` compiles the real receiver callbacks
without calling the server entry point. It decodes red H264, blue HEVC and
green H264 streams through a deliberately delayed renderer, verifies sender changes
while a control connection stays open, verifies PIN-entry grace and rejects
overlapping streams. `test_renderer_boundary.py` checks that no old sender's
pixels appear after the new sender boundary. Build it after the native build:

```powershell
cmake -S native/airplay/tests -B .tools/airplay/test-build -G Ninja `
  -DUXPLAY_SOURCE="$PWD/.tools/airplay/UxPlay" `
  -DUXPLAY_BUILD="$PWD/.tools/airplay/build"
cmake --build .tools/airplay/test-build
python native/airplay/tests/test_renderer_boundary.py `
  --executable .tools/airplay/test-build/renderer-boundary-test.exe `
  --msys .tools/airplay/msys64 --registry .tools/airplay/test-registry.bin
```

Run CMake from the portable UCRT64 environment (or temporarily put its `bin`
directory on PATH). The Python validation scripts require Pillow. Generated
samples stay in memory; these tests do not open a network listener.
`auth-regression-test` calls the actual digest parser and SETUP handler with
synthetic credentials, checking both malformed-header rejection and a fresh
401 challenge when a reconnect sends cached credentials without a current
server nonce. Run it with `tests/test_auth_regression.py` and the same
`--executable` / `--runtime` arguments used by the other offline runners.

Live iPhone interoperability and LAN discovery require a separate test in the
app; a passing synthetic test does not establish those results.
