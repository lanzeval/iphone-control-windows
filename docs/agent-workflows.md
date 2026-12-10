# Agent workflows in 0.5

Use the local MCP stdio bridge from a native Windows backend under the same user
as the controller. Discover tools first; names may have a client prefix. A remote
or restricted sandbox may not have access to the local named pipe. Do not weaken
Windows or app permissions to work around a denial.

## Short feedback loop
1. Read status. The user selects the phone and grants input/image access in the app.
2. Use observe for a newly received image, not a recently cached image.
3. Use one bounded act operation, or a navigation/scroll helper with observation.
4. Inspect the resulting image. A successful HID queue operation is not proof that
   the intended phone action happened.
5. If input completed but observation failed, inspect first. Never automatically
   repeat a send, purchase, delete, tap or other potentially consequential input.
6. Pause when the user's task is finished.

## Navigation
- Home returns to the Home screen; it does not force-quit the foreground app.
- Search opens the search UI. Inspect it before typing an app name or query.
  The helper deliberately does not type blindly after a shortcut.
- Previous app attempts the keyboard app-switching shortcut. It is experimental,
  not a guaranteed recent-apps overview. iOS and accessibility keyboard settings
  can alter mappings. This release cannot synthesize an Fn key.
- To open any app, open Search, confirm the field, type its name, inspect the
  result, then activate the observed match. This also applies to Photos.

## Images
Observe waits for a phone frame received after the request, with a bounded timeout
and generation check. Action-and-observe releases input before waiting for a new
image. It preserves frame sequence, source generation and arrival timestamp where
available. A frame received after input still might show an intermediate app state;
inspect the pixels before deciding what happened. Selected external windows are
captured on demand and must remain the window explicitly chosen by the user.

Legacy screenshot returns a recent cached phone frame, at most three seconds old.
It remains available for compatibility. Prefer observe for action verification.
All image access requires the existing separate sharing permission. Images may
contain private content; do not include them in public logs or sales materials.

## Scrolling and pointer mapping
Directional scroll sends paced mouse-wheel ticks. Direction refers to wheel input,
not a guaranteed next video or page. iOS natural-scroll settings and app behavior
can change the visible outcome. TikTok feed advancement was not achieved by the
legacy wheel test on the owner's current setup; this is a known unverified area,
not a promised fix.

Drag remains a relative held-pointer gesture, not an absolute touchscreen swipe.
Screenshot pixels are not relative HID movement units. No absolute tap, multitouch,
reliable cursor-position mapping or universal recent-apps API is claimed. Do not
click or drag an ambiguous pointer position, especially over social actions.

## Permission boundaries
Tools never choose another device, enable input/sharing, turn Bluetooth on, or
configure a third-party agent automatically. Existing pause/release controls remain
available independently. Sending content, purchases, deletion and sensitive-data
sharing still require the user's task-specific authorization.

## Drag-based swipe (0.5.1)
iphone_swipe_view explicitly holds the left pointer button, moves up/down/left/right,
then releases and observes. Up means pointer travel upward. Distance is relative HID
units (1-1024), not screenshot pixels; duration is a pacing target (100-2000 ms),
not a guaranteed delivery time. Use only when the current phone pointer is visibly
at a safe start location. It does not find the pointer, anchor it, or guarantee a
TikTok video advance. Existing scroll_view remains a wheel operation.

## Manual pointer alignment
The manual preview now starts coalesced movement immediately instead of waiting for
the next 20 ms UI timer. BLE safety pacing and video capture delay remain unchanged.
Gain defaults to 1.00 and supports 0.10-8.00 with fractional movement retained.
If phone movement is too large, reduce Gain; if too small, increase it.

Align pointer stops forwarding movement until one local left click on the preview
at the phone pointer's visible position. That click and its release are NOT sent
to the phone. It aligns the two visible starting positions only; there is no phone
position feedback. Escape cancels and pauses. Re-align after resizing, changing
tracking settings, reaching a screen edge, or noticing drift. If the pointer is
not visible in the image, do not guess. iOS acceleration and asynchronous video
mean pixel-perfect shared coordinates and zero latency are not promised.


## Keep the connection warm
Configure the agent client to keep one local `iphone-control-agent mcp` stdio
process open for the session. Do not launch a new CLI process for each operation
when the client supports persistent MCP. Use action-and-observe helpers instead
of separate action and screenshot round trips, but still inspect every image
before consequential input. Model reasoning, client overhead, iOS processing and
video delivery remain outside controller timing measurements.

## Verified swipe scope
On 2026-11-08, three sequential TikTok feed advances were visually verified on one
phone with the 0.5.1 held-pointer implementation (also used in 0.5.2). Each used
upward distance 180 relative HID units and a 400 ms duration target, from a visibly
safe pointer location. Later frames verified each distinct post. No social actions
were taken. This does not establish identical movement or compatibility on another
phone, app or tracking setting.


## New agent tools in 0.6
`iphone_capabilities` accepts no arguments and is available before opt-in. It
reports supported operations, numeric bounds and unsupported features without
selecting a phone or granting access. Follow it with status to check readiness.

`iphone_type_text` accepts text (up to 512 supported US-layout characters),
observe (default true), and timeoutMs (100-5000, default 2500). It uses the
currently focused field; it never focuses one or launches an app automatically.
Inspect the field first. Newline or Tab can trigger UI actions, so authorize the
actual content and purpose. Image consent is checked before observed typing.

Timing metadata contains totalMs, queueMs, inputMs, observationMs and cleanupMs.
Total includes final cleanup but excludes client transport, process startup,
model reasoning and iPhone rendering. Emergency pause/release has total timing;
individual emergency phases are not separately instrumented. Do not add measured
stage values to estimate physical response time or retry based on timings alone.
