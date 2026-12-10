# 0.6.0-beta.1 verification

## Scope
This release was developed and tested offline on 2026-11-08. The running controller
was not restarted and no phone actions, live captures, configuration changes,
clipboard changes or external publication were performed for this upgrade.

## Changes
- 17 MCP tools, adding anonymous capabilities discovery and focused-field
  type_text with fresh observation. Existing primitives remain compatible.
- Controller timing metadata: total, queue, input, observation and cleanup.
- Event-driven fresh-frame notification replaces a 20 ms polling timer.
- Successful observed actions skip duplicate final release only after both
  selected-target zero reports are acknowledged by the Bluetooth stack.
  Missing clients, errors and unconfirmed backends retain fallback cleanup.
- Emergency release/pause interrupts standalone image waits. Existing input,
  selected-target and separate image-consent gates remain enforced.
- Setup guidance favors persistent MCP sessions and bounded action/image loops.

## Results
- Full Build.ps1 completed with bundled AirPlay and portable Python runtimes.
- 204 .NET checks: 16 HID, 45 agent protocol, 36 MCP/CLI, 10 isolated named-pipe,
  65 frame/protocol/path, 20 setup/pointer and 12 hidden layout checks.
- 63 Python mirroring tests passed.
- The published executable advertises 17 MCP tools and exits cleanly after
  initialize/tools-list. No live controller pipe was used for that check.
- Source privacy/allowlist validation passed. Packaging policy checks ran as
  part of the build. The old 0.5.2 ZIPs are not 0.6 distribution artifacts.

## Measured local performance
Synthetic new-frame publication-to-observation latency, 200 small PNGs after
20 warmups: median 14.991 to 0.027 ms; p95 24.662 to 0.120 ms.
A fake-backend observed-move benchmark with 20 ms input, 80 ms release and
40 ms capture delays: median 252.14 to 170.36 ms over five samples after warmup.
Release calls fell from two to one only for a confirmed queue-success backend.
See the benchmark sources and reports in the corresponding test directories.

These measurements isolate controller overhead and OS scheduling. They are NOT
end-to-end phone latency, model-response time, physical delivery guarantees or
performance claims for every Windows/iPhone combination. BLE pacing was not
reduced. Native touch, absolute cursor feedback and universal app APIs remain
unsupported. No new live 0.6 compatibility or high-DPI validation is claimed.

## Prior live evidence
The 0.5.1 gesture implementation, retained in this release, advanced three TikTok
feed items in a separately authorized test. Each held-pointer upward swipe began
from a visually confirmed safe point and was verified with a later frame. This
is evidence for one phone/setup only; the wheel-only tests did not advance posts.

## Release status
The complete local app folder is ready for a separately approved restart/test.
The existing 0.5.2 distribution kit is preserved. A 0.6 customer download must use
matching app source and verified corresponding native sources, preserve GPL and
other notices, and pass final binary export checks before being offered for sale.
No app signing, store listing, payment setup, sale or upload was performed.
