# 0.5.0-beta.1 automated verification

Date: 2026-11-08. Separate bundled Windows publish succeeded without replacing the running controller.

- 160 .NET checks passed: 16 HID, 35 agent protocol, 29 MCP/CLI, 9 real named-pipe with fake backend, 57 frame/stream/private-path, 14 setup-content.
- All six test builds completed with zero warnings and errors.
- 63 Python mirroring checks passed in the existing project virtual environment. Global Python was missing project image dependencies; that preliminary attempt was not a passing test.
- Build script package policies, companion-source checks, native-source privacy fixtures and bundled Python inventory checks passed.
- New tests cover fresh-frame barriers, replacement generations, capture deadlines, cancellation, image permission preflight, observed-action partial results, signed wheel forwarding and image output safety.

Automated tests do not prove hardware behavior. On the previous 0.4.2 build, live image capture, Home, Spotlight search, typing an app name and opening the observed result were verified. TikTok feed advancement was not achieved by the tested wheel or Down-arrow inputs. Previous-app behavior was inconclusive. These are limitations, not claims of a fixed touch-swipe implementation.

New 0.5 wrappers require separate live verification. Fresh arrival sequence does not prove the phone has finished rendering. Inspect images and do not replay an action automatically after observation fails.

This release remains unsigned experimental early access. Nothing has been published or sold. Final package privacy scans, checksums and matching-source exports are recorded in the local release handoff after export.
