# 0.5.2-beta.1 verification

2026-11-08: Full fresh bundled Windows publish passed. All 186 .NET checks passed: 16 HID, 40 agent protocol, 33 MCP/CLI, 9 real named-pipe with fake backend, 57 frames/stream/private paths, 19 setup/pointer, 12 hidden layout. All 63 Python mirroring checks passed. Build package/source/privacy fixtures and bundled Python inventory passed.

The 12 new checks instantiate the production PointerToolbar and themed controls in unshown isolated WinForms hosts. They verify bounds and absence of scrollbars across 280/360/480/800-pixel widths, repeated resizing, and 10/12-point text. No windows were displayed or activated. This is component layout evidence, not full-window, high-DPI or physical phone verification.

Authorized live UI verification on 0.5.1 kept all phone/agent/sharing gates off. Gain default, Align then Gain adjustment then a consumed anchor, and Escape cancellation passed. It found clipping in the previous single-row narrow toolbar; 0.5.2 replaces that row with separate auto-sized wrapping groups. An independent source review found no integration blocker; phone-control handlers are unchanged.

No further interactive access or restart was used for 0.5.2. Actual held-button swipe success, pixel-perfect cursor matching, measured Bluetooth/video latency improvement and previous-app switching remain unverified. Prior wheel attempts did not advance TikTok. Relative HID and fresh-frame limitations in agent-workflows.md still apply.
