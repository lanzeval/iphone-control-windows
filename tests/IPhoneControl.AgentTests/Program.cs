using System.Text.Json;
using IPhoneControl.AgentProtocol;

int passed = 0;
static void Require(bool condition, string message) { if (!condition) throw new Exception(message); }
static AgentRequest Request(string command, object? args = null) => new("test-1", command, JsonSerializer.SerializeToElement(args ?? new { }));
async Task Test(string name, Func<Task> test)
{
    await test();
    Console.WriteLine("PASS " + name);
    passed++;
}

// Reproducible offline latency probe: dotnet run ... -- --benchmark
// Delays model transport cost; they are NOT measurements of Bluetooth or an iPhone.
if (args.Contains("--benchmark"))
{
    var samples = new List<double>(); var releases = new List<int>();
    for (int i = 0; i < 6; i++)
    {
        var backend = new FakeBackend { ImageSharing = true, ReleaseDelayMs = 80, ConfirmRelease = !args.Contains("--legacy-release"),
            InputBlock = () => Task.Delay(20), FreshBlock = token => Task.Delay(40, token) };
        using var dispatcher = new AgentDispatcher(backend);
        var timer = System.Diagnostics.Stopwatch.StartNew();
        var result = await dispatcher.ExecuteAsync(Request("act", new { action = "move", arguments = new { dx = 1, dy = 0 } }));
        Require(result.Ok, "Benchmark action failed");
        timer.Stop();
        if (i > 0) { samples.Add(timer.Elapsed.TotalMilliseconds); releases.Add(backend.Events.Count(e => e == "release")); }
    }
    samples.Sort();
    Console.WriteLine(JsonSerializer.Serialize(new { benchmark = "observed_move_fake_delays", inputDelayMs = 20, releaseDelayMs = 80, captureDelayMs = 40,
        samples = 5, legacyRelease = args.Contains("--legacy-release"), medianMs = Math.Round(samples[2], 2), minMs = Math.Round(samples[0], 2), maxMs = Math.Round(samples[^1], 2), releasesPerAction = releases,
        warning = "Synthetic backend only; not hardware latency." }));
    return;
}

await Test("camelCase wire roundtrip preserves id and command", () =>
{
    string json = AgentJson.SerializeRequest(Request("move", new { dx = 2, dy = -4 }));
    Require(json.Contains("\"id\"") && !json.Contains("\"Command\""), "Wire names must be camelCase");
    var request = AgentJson.DeserializeRequest(json);
    Require(request.Id == "test-1" && request.Command == "move" && request.Args.GetProperty("dy").GetInt32() == -4, "Request roundtrip failed");
    var response = AgentJson.DeserializeResponse(AgentJson.SerializeResponse(new("test-1", false, Error: new("input_disabled", "Paused"))));
    Require(!response.Ok && response.Error?.Code == "input_disabled", "Error roundtrip failed");
    return Task.CompletedTask;
});
await Test("wire parser rejects unknown envelope fields and oversized input", () =>
{
    bool unknown = false, oversized = false;
    try { AgentJson.DeserializeRequest("{\"command\":\"status\",\"args\":{},\"unexpected\":true}"); } catch (JsonException) { unknown = true; }
    try { AgentJson.DeserializeRequest(new string(' ', AgentProtocolConstants.MaxRequestCharacters + 1)); } catch (JsonException) { oversized = true; }
    Require(unknown && oversized, "Malformed envelopes accepted");
    return Task.CompletedTask;
});
await Test("status works before opt-in without granting permissions or disclosing identity", async () =>
{
    var backend = new FakeBackend { AgentEnabled = false, InputEnabled = false };
    using var dispatcher = new AgentDispatcher(backend);
    var response = await dispatcher.ExecuteAsync(Request("status"));
    string wire = AgentJson.SerializeResponse(response);
    Require(response.Ok && wire.Contains("\"agentEnabled\":false") && wire.Contains("\"inputEnabled\":false"), "Disabled readiness was unavailable or inaccurate");
    Require(!wire.Contains("private-target") && backend.Events.Count == 0 && !backend.AgentEnabled && !backend.InputEnabled && !backend.ImageSharing,
        "Status leaked identity, sent input, or granted access");
    backend.SelectedTargetId = null;
    Require((await dispatcher.ExecuteAsync(Request("status"))).Ok, "Status required a selected phone");
});
await Test("screenshot remains blocked before agent opt-in even with image consent", async () =>
{
    bool captured = false;
    var backend = new FakeBackend { AgentEnabled = false, ImageSharing = true, AfterCapture = () => captured = true };
    using var dispatcher = new AgentDispatcher(backend);
    var response = await dispatcher.ExecuteAsync(Request("screenshot"));
    Require(!response.Ok && response.Error?.Code == "agent_disabled" && response.Result is null && !captured && backend.Events.Count == 0,
        "Disabled agent reached capture or received an image");
});
await Test("agent disabled fails closed without input", async () =>
{
    var backend = new FakeBackend { AgentEnabled = false };
    using var dispatcher = new AgentDispatcher(backend);
    var response = await dispatcher.ExecuteAsync(Request("click"));
    Require(!response.Ok && response.Error?.Code == "agent_disabled" && backend.Events.Count == 0, "Disabled agent sent input");
});
await Test("input disabled and absent target fail closed", async () =>
{
    var backend = new FakeBackend { InputEnabled = false };
    using var dispatcher = new AgentDispatcher(backend);
    var paused = await dispatcher.ExecuteAsync(Request("move", new { dx = 1, dy = 1 }));
    backend.InputEnabled = true; backend.SelectedTargetId = null;
    var noTarget = await dispatcher.ExecuteAsync(Request("click"));
    Require(paused.Error?.Code == "input_disabled" && noTarget.Error?.Code == "no_target" && backend.Events.Count == 0, "Unavailable target sent input");
});
await Test("bounds and malformed number types are rejected before any input", async () =>
{
    var backend = new FakeBackend(); using var dispatcher = new AgentDispatcher(backend);
    AgentRequest[] invalid =
    [
        Request("move", new { dx = 4097, dy = 0 }), Request("move", new { dx = "12", dy = 0 }),
        Request("scroll", new { delta = -128 }), Request("click", new { count = 3 }),
        Request("drag", new { dx = 1, dy = 2, durationMs = 5001 }), Request("type", new { text = new string('a', 513) }),
        Request("move", new { dx = 1, dy = 2, target = "untrusted-target" })
    ];
    foreach (var request in invalid)
        Require((await dispatcher.ExecuteAsync(request)).Error?.Code == "invalid_arguments", "Invalid arguments were accepted");
    Require(backend.Events.Count == 0, "Validation had side effects");
});
await Test("Unicode typing is rejected atomically with no prefix typed", async () =>
{
    var backend = new FakeBackend(); using var dispatcher = new AgentDispatcher(backend);
    var response = await dispatcher.ExecuteAsync(Request("type", new { text = "abcé" }));
    Require(response.Error?.Code == "unsupported_text" && backend.Events.Count == 0, "Unsupported text was partly typed");
});
await Test("move retains signed deltas and releases on completion", async () =>
{
    var backend = new FakeBackend(); using var dispatcher = new AgentDispatcher(backend);
    var response = await dispatcher.ExecuteAsync(Request("move", new { dx = -4096, dy = 4096 }));
    Require(response.Ok && backend.Events[0] == "mouse:private-target:0:-4096:4096:0" && backend.Events[^1] == "release", "Move or release mismatch");
});
await Test("scroll preserves signed wheel deltas on only the selected target and releases", async () =>
{
    foreach (int delta in new[] { -127, -20, -3, 0, 3, 20, 127 })
    {
        var backend = new FakeBackend { SelectedTargetId = "scroll-selected-target" };
        using var dispatcher = new AgentDispatcher(backend);
        var response = await dispatcher.ExecuteAsync(Request("scroll", new { delta }));
        Require(response.Ok && backend.Events.SequenceEqual(new[] { $"mouse:scroll-selected-target:0:0:0:{delta}", "release" }),
            $"Scroll {delta} changed its sign/value, pressed buttons, moved the pointer, reached another target, or failed to release");
    }
});
await Test("scroll rejects out-of-range deltas and target overrides without side effects", async () =>
{
    var backend = new FakeBackend(); using var dispatcher = new AgentDispatcher(backend);
    AgentRequest[] invalid =
    [
        Request("scroll", new { delta = -128 }), Request("scroll", new { delta = 128 }),
        Request("scroll", new { delta = "20" }), Request("scroll", new { delta = 0.5 }),
        Request("scroll"), Request("scroll", new { delta = 20, target = "other-target" })
    ];
    foreach (var request in invalid)
        Require((await dispatcher.ExecuteAsync(request)).Error?.Code == "invalid_arguments", "Invalid scroll arguments accepted");
    Require(backend.Events.Count == 0, "Rejected scroll caused input or cleanup side effects");
});
await Test("double click has two complete ordered press-release pairs", async () =>
{
    var backend = new FakeBackend(); using var dispatcher = new AgentDispatcher(backend);
    var response = await dispatcher.ExecuteAsync(Request("click", new { button = "right", count = 2 }));
    Require(response.Ok, "Click failed");
    Require(backend.Events.SequenceEqual(new[] { "mouse:private-target:2:0:0:0", "mouse:private-target:0:0:0:0", "mouse:private-target:2:0:0:0", "mouse:private-target:0:0:0:0", "release" }), "Click states interleaved or omitted");
});
await Test("keyboard shortcut is one press followed by full release", async () =>
{
    var backend = new FakeBackend(); using var dispatcher = new AgentDispatcher(backend);
    var response = await dispatcher.ExecuteAsync(Request("key", new { key = "a", modifiers = new[] { "Ctrl", "Shift" } }));
    Require(response.Ok && backend.Events.SequenceEqual(new[] { "key:private-target:3:4", "key:private-target:0:0", "release" }), "Shortcut mapping or release wrong");
});
await Test("typing handles US punctuation and normalizes CRLF once", async () =>
{
    var backend = new FakeBackend(); using var dispatcher = new AgentDispatcher(backend);
    var response = await dispatcher.ExecuteAsync(Request("type", new { text = "A@\r\n" }));
    Require(response.Ok, "Typing failed");
    Require(backend.Events.Count(e => e == "key:private-target:0:40") == 1, "CRLF produced two Enter presses");
    Require(backend.Events.Contains("key:private-target:2:4") && backend.Events.Contains("key:private-target:2:31"), "US character mapping wrong");
});
await Test("drag preserves total displacement with held button and final release", async () =>
{
    var backend = new FakeBackend(); using var dispatcher = new AgentDispatcher(backend);
    var response = await dispatcher.ExecuteAsync(Request("drag", new { dx = -101, dy = 57, durationMs = 50 }));
    Require(response.Ok, "Drag failed");
    var moves = backend.Events.Where(e => e.StartsWith("mouse:")).Select(e => e.Split(':')).ToArray();
    Require(moves.Sum(m => int.Parse(m[3])) == -101 && moves.Sum(m => int.Parse(m[4])) == 57, "Drag rounding lost displacement");
    Require(moves[0][2] == "1" && moves[^1][2] == "0" && backend.Events[^1] == "release", "Drag did not release");
});
await Test("concurrent key requests cannot interleave press-release sequences", async () =>
{
    var backend = new FakeBackend(); using var dispatcher = new AgentDispatcher(backend);
    var first = dispatcher.ExecuteAsync(Request("key", new { key = "a" }));
    var second = dispatcher.ExecuteAsync(Request("key", new { key = "b" }));
    Require((await first).Ok && (await second).Ok, "Concurrent commands failed");
    Require(backend.Events.SequenceEqual(new[] { "key:private-target:0:4", "key:private-target:0:0", "release", "key:private-target:0:5", "key:private-target:0:0", "release" }), "Complete actions interleaved");
});
await Test("cancellation after key-down releases and does not type remaining text", async () =>
{
    var backend = new FakeBackend(); using var dispatcher = new AgentDispatcher(backend); using var cancel = new CancellationTokenSource();
    backend.AfterInput = () => cancel.Cancel();
    var response = await dispatcher.ExecuteAsync(Request("type", new { text = "abc" }), cancel.Token);
    Require(response.Error?.Code == "cancelled" && backend.Events.Count(e => e.StartsWith("key:")) == 1 && backend.Events[^1] == "release", "Cancelled typing continued or did not release");
});
await Test("target change aborts active and queued input without new-target sends", async () =>
{
    var backend = new FakeBackend(); using var dispatcher = new AgentDispatcher(backend);
    var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var unblock = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    backend.InputBlock = async () => { entered.TrySetResult(); await unblock.Task; };
    var first = dispatcher.ExecuteAsync(Request("click"));
    await entered.Task;
    var queued = dispatcher.ExecuteAsync(Request("move", new { dx = 99, dy = 88 }));
    backend.Generation++; backend.SelectedTargetId = "new-private-target";
    unblock.SetResult();
    Require(!(await first).Ok && !(await queued).Ok, "Stale commands succeeded");
    Require(backend.Events.Count(e => e.StartsWith("mouse:")) == 1 && !backend.Events.Any(e => e.Contains("new-private-target")), "Queued input reached a changed target");
    Require(backend.Events.Contains("release"), "Interrupted action did not release");
});
await Test("disable while input is in flight prevents subsequent reports", async () =>
{
    var backend = new FakeBackend(); using var dispatcher = new AgentDispatcher(backend);
    backend.AfterInput = () => { backend.InputEnabled = false; backend.Generation++; };
    var response = await dispatcher.ExecuteAsync(Request("click", new { count = 2 }));
    Require(!response.Ok && backend.Events.Count(e => e.StartsWith("mouse:")) == 1 && backend.Events[^1] == "release", "Disabled action resumed");
});
await Test("pause preempts a long action and remains available when consent is off", async () =>
{
    var backend = new FakeBackend(); using var dispatcher = new AgentDispatcher(backend);
    var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    backend.AfterInput = () => entered.TrySetResult();
    var drag = dispatcher.ExecuteAsync(Request("drag", new { dx = 100, dy = 100, durationMs = 5000 }));
    await entered.Task;
    backend.AgentEnabled = false;
    var paused = await dispatcher.ExecuteAsync(Request("pause"));
    Require(paused.Ok && !(await drag).Ok && !backend.InputEnabled && backend.Events.Contains("pause") && backend.Events.Contains("release"), "Pause failed to preempt or release");
});
await Test("backend failures are sanitized and release attempted", async () =>
{
    var backend = new FakeBackend { InputFailure = new InvalidOperationException("SECRET private-target Bluetooth address 123456") };
    using var dispatcher = new AgentDispatcher(backend);
    var response = await dispatcher.ExecuteAsync(Request("click"));
    string wire = AgentJson.SerializeResponse(response);
    Require(!response.Ok && !wire.Contains("SECRET") && !wire.Contains("private-target") && !wire.Contains("123456") && backend.Events.Contains("release"), "Raw backend details leaked or release omitted");
});
await Test("status and successful actions do not disclose selected target identity", async () =>
{
    var backend = new FakeBackend(); using var dispatcher = new AgentDispatcher(backend);
    string status = AgentJson.SerializeResponse(await dispatcher.ExecuteAsync(Request("status")));
    string action = AgentJson.SerializeResponse(await dispatcher.ExecuteAsync(Request("move", new { dx = 1, dy = 0 })));
    Require(!status.Contains("private-target") && !action.Contains("private-target") && status.Contains("inputEnabled"), "Target identity leaked");
});
await Test("screenshot uses independent image consent and selected-window wire fields", async () =>
{
    var backend = new FakeBackend { InputEnabled = false, ImageSharing = false };
    using var dispatcher = new AgentDispatcher(backend);
    Require((await dispatcher.ExecuteAsync(Request("screenshot"))).Error?.Code == "image_sharing_disabled", "Capture ignored image consent");
    backend.ImageSharing = true;
    var allowed = await dispatcher.ExecuteAsync(Request("screenshot"));
    string wire = AgentJson.SerializeResponse(allowed);
    Require(allowed.Ok && wire.Contains("\"pngBase64\"") && wire.Contains("\"kind\":\"selected_window\"") && !wire.Contains("private-target"), "Screenshot wire contract wrong");
});
await Test("state changes during capture discard the image", async () =>
{
    var backend = new FakeBackend { ImageSharing = true };
    using var dispatcher = new AgentDispatcher(backend);
    backend.AfterCapture = () => backend.Generation++;
    var response = await dispatcher.ExecuteAsync(Request("screenshot"));
    Require(response.Error?.Code == "state_changed" && response.Result is null, "Stale screenshot returned");
});
await Test("phone-stream image preserves its original frame timestamp and kind", async () =>
{
    var arrival = new DateTimeOffset(2026, 11, 6, 12, 34, 56, TimeSpan.Zero).AddTicks(1234567);
    var backend = new FakeBackend { ImageSharing = true, Screenshot = new AgentScreenshot("AA==", 200, 400, arrival, "phone_stream") };
    using var dispatcher = new AgentDispatcher(backend);
    var response = await dispatcher.ExecuteAsync(Request("screenshot"));
    Require(response.Ok && response.Result is AgentScreenshot image && image.Kind == "phone_stream" && image.TimestampUtc == arrival,
        "Phone stream metadata was replaced or rejected");
});
await Test("unknown image sources and excessive dimensions are rejected", async () =>
{
    var backend = new FakeBackend { ImageSharing = true, Screenshot = new AgentScreenshot("AA==", 10, 20, DateTimeOffset.UtcNow, "desktop") };
    using var dispatcher = new AgentDispatcher(backend);
    var source = await dispatcher.ExecuteAsync(Request("screenshot"));
    Require(source.Error?.Code == "capture_unavailable" && source.Result is null, "Unknown image source was accepted");
    backend.Screenshot = new AgentScreenshot("AA==", 4096, 4096, DateTimeOffset.UtcNow, "phone_stream");
    Require((await dispatcher.ExecuteAsync(Request("screenshot"))).Error?.Code == "capture_unavailable", "Excessive pixel count accepted");
});
await Test("disposal cancels pending actions and rejects new requests", async () =>
{
    var backend = new FakeBackend(); var dispatcher = new AgentDispatcher(backend);
    var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    backend.AfterInput = () => entered.TrySetResult();
    var action = dispatcher.ExecuteAsync(Request("drag", new { dx = 3, dy = 2, durationMs = 5000 }));
    await entered.Task; dispatcher.Dispose();
    Require(!(await action).Ok && (await dispatcher.ExecuteAsync(Request("status"))).Error?.Code == "controller_unavailable" && backend.Events.Contains("release"), "Dispose did not cancel safely");
});
await Test("observed navigation preflights sharing and emits bounded shortcuts", async () =>
{
    var backend = new FakeBackend(); using var dispatcher = new AgentDispatcher(backend);
    var denied = await dispatcher.ExecuteAsync(Request("navigate", new { destination = "home" }));
    Require(!denied.Ok && backend.Events.Count == 0, "Input before image permission");
    backend.ImageSharing = true;
    foreach (var entry in new[] { ("home", 11), ("search", 44), ("previous_app", 43) })
    {
        backend.Events.Clear();
        var result = await dispatcher.ExecuteAsync(Request("navigate", new { destination = entry.Item1 }));
        Require(result.Ok && result.Result is ObservedActionResult { InputCompleted: true, ObservationCompleted: true }, "Observed shortcut failed");
        Require(backend.Events.Contains($"key:private-target:8:{entry.Item2}"), "Wrong shortcut");
        Require(backend.Events.IndexOf("release") < backend.Events.IndexOf("fresh"), "Capture happened before release");
    }
});
await Test("fresh observe works while input paused and preserves metadata", async () =>
{
    var backend = new FakeBackend { ImageSharing = true, InputEnabled = false, Screenshot = new("AA==", 10, 20, DateTimeOffset.UtcNow, "phone_stream", 9, 2) };
    using var dispatcher = new AgentDispatcher(backend);
    var result = await dispatcher.ExecuteAsync(Request("observe", new { timeoutMs = 100 }));
    Require(result.Ok && result.Result is AgentScreenshot { Sequence: 9, SourceGeneration: 2 } && backend.Events.SequenceEqual(new[] { "fresh" }), "Observe changed input or lost metadata");
});
await Test("invalid compound arguments fail before any input", async () =>
{
    var backend = new FakeBackend { ImageSharing = true }; using var dispatcher = new AgentDispatcher(backend);
    var requests = new[] {
        Request("act", new { action = "act", arguments = new {} }),
        Request("act", new { action = "type", arguments = new { text = "unsupported \u2603" } }),
        Request("navigate", new { destination = "recents" }),
        Request("navigate", new { destination = "home", observe = "false" }),
        Request("scroll_view", new { direction = "down", ticks = 13 }),
        Request("observe", new { timeoutMs = 5001 })
    };
    foreach (var request in requests) Require(!(await dispatcher.ExecuteAsync(request)).Ok, "Invalid request accepted");
    Require(backend.Events.Count == 0, "Invalid request caused I/O");
});
await Test("scroll mapping is paced single wheel ticks and supports input-only", async () =>
{
    var backend = new FakeBackend(); using var dispatcher = new AgentDispatcher(backend);
    var result = await dispatcher.ExecuteAsync(Request("scroll_view", new { direction = "down", ticks = 3, observe = false }));
    Require(result.Ok && backend.Events.Count(e => e == "mouse:private-target:0:0:0:-1") == 3 && !backend.Events.Contains("fresh"), "Wrong wheel mapping");
});
await Test("capture failure reports completed input without replay", async () =>
{
    var backend = new FakeBackend { ImageSharing = true, FreshFailure = new AgentCommandException("observation_timeout", "No new frame.") };
    using var dispatcher = new AgentDispatcher(backend);
    var result = await dispatcher.ExecuteAsync(Request("act", new { action = "click", arguments = new {} }));
    Require(result.Ok && result.Result is ObservedActionResult { InputCompleted: true, InputMayHaveOccurred: true, ObservationCompleted: false, ObservationError.Code: "observation_timeout" }, "Partial completion lost");
    Require(backend.Events.Count(e => e == "mouse:private-target:1:0:0:0") == 1, "Action replayed");
});
await Test("input failure preserves uncertainty and sanitizes details", async () =>
{
    var backend = new FakeBackend { ImageSharing = true, InputFailure = new Exception("PRIVATE") }; using var dispatcher = new AgentDispatcher(backend);
    var result = await dispatcher.ExecuteAsync(Request("act", new { action = "click", arguments = new {} }));
    Require(!result.Ok && result.Result is ObservedActionResult { InputCompleted: false, InputMayHaveOccurred: true } && !AgentJson.SerializeResponse(result).Contains("PRIVATE"), "Input uncertainty lost");
});
await Test("pause cancels post-action observation promptly without losing input outcome", async () =>
{
    var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var backend = new FakeBackend { ImageSharing = true, FreshBlock = async token => { entered.SetResult(); await Task.Delay(10000, token); } };
    using var dispatcher = new AgentDispatcher(backend);
    var action = dispatcher.ExecuteAsync(Request("act", new { action = "click", arguments = new {} }));
    await entered.Task.WaitAsync(TimeSpan.FromSeconds(2));
    var pause = await dispatcher.ExecuteAsync(Request("pause")).WaitAsync(TimeSpan.FromSeconds(2));
    var result = await action;
    Require(pause.Ok && result.Result is ObservedActionResult { InputCompleted: true, ObservationCompleted: false } && !backend.InputEnabled, "Pause stalled or lost outcome");
});
await Test("target change during observed capture discards image", async () =>
{
    var backend = new FakeBackend { ImageSharing = true }; backend.AfterCapture = () => backend.Generation++;
    using var dispatcher = new AgentDispatcher(backend);
    var result = await dispatcher.ExecuteAsync(Request("act", new { action = "move", arguments = new { dx = 1, dy = 0 } }));
    Require(result.Result is ObservedActionResult { InputCompleted: true, ObservationCompleted: false, Screenshot: null, ObservationError.Code: "state_changed" }, "Cross-generation image returned");
});
await Test("swipe helper holds left, preserves directional totals and observes after release", async () =>
{
    foreach (var entry in new[] { ("up", 0, -201), ("down", 0, 201), ("left", -201, 0), ("right", 201, 0) })
    {
        var backend = new FakeBackend { ImageSharing = true }; using var dispatcher = new AgentDispatcher(backend);
        var response = await dispatcher.ExecuteAsync(Request("swipe_view", new { direction = entry.Item1, distance = 201, durationMs = 100 }));
        Require(response.Ok && response.Result is ObservedActionResult { Command: "swipe_view", InputCompleted: true, ObservationCompleted: true }, "Observed swipe failed");
        var mouse = backend.Events.Where(e => e.StartsWith("mouse:")).Select(e => e.Split(':')).ToArray();
        Require(mouse[0][2] == "1" && mouse[0][3] == "0" && mouse[0][4] == "0", "Did not hold at current pointer");
        Require(mouse[..^1].All(e => e[2] == "1") && mouse[^1][2] == "0" && mouse.All(e => e[5] == "0"), "Held state or wheel changed");
        Require(mouse.Sum(e => int.Parse(e[3])) == entry.Item2 && mouse.Sum(e => int.Parse(e[4])) == entry.Item3, "Relative distance changed");
        Require(backend.Events.IndexOf("release") < backend.Events.IndexOf("fresh"), "Observed before release");
    }
});
await Test("swipe rejects malformed, unbounded and coordinate arguments before input", async () =>
{
    var backend = new FakeBackend { ImageSharing = true }; using var dispatcher = new AgentDispatcher(backend);
    foreach (var json in new[] { "{}", "{\"direction\":\"sideways\"}", "{\"direction\":\"up\",\"distance\":0}", "{\"direction\":\"up\",\"distance\":1025}", "{\"direction\":\"up\",\"distance\":1.5}", "{\"direction\":\"up\",\"durationMs\":99}", "{\"direction\":\"up\",\"durationMs\":2001}", "{\"direction\":\"up\",\"x\":100}", "{\"direction\":\"up\",\"observe\":\"false\"}", "{\"direction\":\"up\",\"direction\":\"down\"}" })
    {
        using var doc = JsonDocument.Parse(json);
        Require((await dispatcher.ExecuteAsync(new("swipe", "swipe_view", doc.RootElement))).Error?.Code == "invalid_arguments", "Invalid swipe accepted");
    }
    Require(backend.Events.Count == 0, "Invalid swipe sent input");
});
await Test("swipe preflights images and supports explicit input-only", async () =>
{
    var backend = new FakeBackend(); using var dispatcher = new AgentDispatcher(backend);
    Require((await dispatcher.ExecuteAsync(Request("swipe_view", new { direction = "up" }))).Error?.Code == "image_sharing_disabled" && backend.Events.Count == 0, "Missing consent allowed input");
    var result = await dispatcher.ExecuteAsync(Request("swipe_view", new { direction = "up", observe = false }));
    Require(result.Ok && !backend.Events.Contains("fresh") && backend.Events[^1] == "release", "Input-only swipe failed");
    Require(backend.Events.Where(e => e.StartsWith("mouse:")).Sum(e => int.Parse(e.Split(':')[4])) == -200, "Default distance changed");
});
await Test("cancelled swipe releases held input and reports uncertainty without observation", async () =>
{
    using var cancellation = new CancellationTokenSource();
    var backend = new FakeBackend { ImageSharing = true, AfterInput = () => cancellation.Cancel() }; using var dispatcher = new AgentDispatcher(backend);
    var result = await dispatcher.ExecuteAsync(Request("swipe_view", new { direction = "up" }), cancellation.Token);
    Require(!result.Ok && result.Result is ObservedActionResult { InputCompleted: false, InputMayHaveOccurred: true, ObservationCompleted: false }, "Cancellation lost outcome");
    Require(backend.Events.Count(e => e.StartsWith("mouse:")) == 1 && backend.Events[^1] == "release" && !backend.Events.Contains("fresh"), "Cancelled swipe continued or failed release");
});
await Test("swipe observation timeout preserves completed input without replay", async () =>
{
    var backend = new FakeBackend { ImageSharing = true, FreshFailure = new TimeoutException() }; using var dispatcher = new AgentDispatcher(backend);
    var result = await dispatcher.ExecuteAsync(Request("swipe_view", new { direction = "up", durationMs = 100 }));
    Require(result.Ok && result.Result is ObservedActionResult { InputCompleted: true, ObservationCompleted: false, ObservationError.Code: "timeout" }, "Swipe partial outcome lost");
    Require(backend.Events.Count(e => e == "mouse:private-target:1:0:0:0") == 1, "Swipe was replayed");
});
await Test("confirmed release is not duplicated but uncertain and failed releases retry", async () =>
{
    foreach (var entry in new[] { (true, 0, 1), (false, 0, 2), (true, 1, 2) })
    {
        var backend = new FakeBackend { ImageSharing = true, ConfirmRelease = entry.Item1, ReleaseFailuresRemaining = entry.Item2 };
        using var dispatcher = new AgentDispatcher(backend);
        var result = await dispatcher.ExecuteAsync(Request("act", new { action = "move", arguments = new { dx = 1, dy = 0 } }));
        Require(result.Ok && backend.Events.Count(e => e == "release") == entry.Item3, "Release certainty was ignored");
    }
});
await Test("pause and release promptly cancel standalone observation waits", async () =>
{
    foreach (var emergency in new[] { "pause", "release" })
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var backend = new FakeBackend { ImageSharing = true, FreshBlock = async token => { entered.SetResult(); await Task.Delay(10000, token); } };
        using var dispatcher = new AgentDispatcher(backend);
        var observation = dispatcher.ExecuteAsync(Request("observe"));
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(2));
        var stopped = await dispatcher.ExecuteAsync(Request(emergency)).WaitAsync(TimeSpan.FromSeconds(2));
        Require(stopped.Ok && !(await observation).Ok, "Emergency waited for observation deadline");
    }
});
await Test("capabilities is anonymous and works before consent without I/O", async () =>
{
    var backend = new FakeBackend { AgentEnabled = false, InputEnabled = false };
    using var dispatcher = new AgentDispatcher(backend);
    var result = await dispatcher.ExecuteAsync(Request("capabilities"));
    var json = AgentJson.SerializeResponse(result);
    Require(result.Ok && json.Contains("supportsAbsoluteTap") && json.Contains("type_text") && !json.Contains("private-target") && backend.Events.Count == 0, "Capabilities accessed or leaked target");
});
await Test("timings include input observation and successful cleanup once", async () =>
{
    var backend = new FakeBackend { ImageSharing = true, ReleaseDelayMs = 25, InputBlock = () => Task.Delay(20), FreshBlock = token => Task.Delay(20, token) };
    using var dispatcher = new AgentDispatcher(backend);
    var result = await dispatcher.ExecuteAsync(Request("act", new { action = "move", arguments = new { dx = 1, dy = 0 } }));
    var t = result.Timing!;
    Require(t.TotalMs >= 60 && t.InputMs >= 15 && t.CleanupMs >= 20 && t.ObservationMs >= 15 && t.QueueMs >= 0, "Phase timings missing");
    Require(t.TotalMs + 1 >= t.InputMs + t.CleanupMs + t.ObservationMs + t.QueueMs, "Phase timing duplicated");
});
await Test("type_text validates atomically and observes without a submission macro", async () =>
{
    var backend = new FakeBackend { ImageSharing = true }; using var dispatcher = new AgentDispatcher(backend);
    Require(!(await dispatcher.ExecuteAsync(Request("type_text", new { text = "a\u2603" }))).Ok && backend.Events.Count == 0, "Invalid text partially sent");
    var result = await dispatcher.ExecuteAsync(Request("type_text", new { text = "a" }));
    Require(result.Ok && result.Result is ObservedActionResult { InputCompleted: true, ObservationCompleted: true } && backend.Events.Count(e => e.StartsWith("key:")) == 2, "Typing added unexpected keystrokes");
});
Console.WriteLine($"All {passed} agent protocol checks passed. No Bluetooth or screen capture was performed.");

sealed class FakeBackend : IAgentBackend, IFreshAgentBackend, IConfirmedReleaseBackend
{
    public bool AgentEnabled { get; set; } = true;
    public bool InputEnabled { get; set; } = true;
    public long Generation { get; set; } = 1;
    public string? SelectedTargetId { get; set; } = "private-target";
    public bool ImageSharing { get; set; }
    public List<string> Events { get; } = [];
    public Action? AfterInput { get; set; }
    public Action? AfterCapture { get; set; }
    public Func<Task>? InputBlock { get; set; }
    public Exception? InputFailure { get; set; }
    public AgentScreenshot? Screenshot { get; set; }
    public Exception? FreshFailure { get; set; }
    public Func<CancellationToken, Task>? FreshBlock { get; set; }
    public void EnsureImageAccess() { if (!ImageSharing) throw new AgentCommandException("image_sharing_disabled", "Image sharing is disabled."); }
    public async Task<AgentScreenshot> CaptureFreshAsync(int timeoutMs, CancellationToken token)
    {
        EnsureImageAccess(); Events.Add("fresh");
        if (FreshBlock is not null) await FreshBlock(token);
        if (FreshFailure is not null) throw FreshFailure;
        return await CaptureAsync(token);
    }
    public object GetStatus() => new { agentEnabled = AgentEnabled, inputEnabled = InputEnabled, hasSelectedTarget = SelectedTargetId is not null };
    public async Task SendMouseAsync(byte buttons, int dx, int dy, int wheel)
    {
        Events.Add($"mouse:{SelectedTargetId}:{buttons}:{dx}:{dy}:{wheel}");
        if (InputFailure is not null) throw InputFailure;
        AfterInput?.Invoke();
        if (InputBlock is not null) await InputBlock();
    }
    public async Task SendKeyAsync(byte modifier, byte key)
    {
        Events.Add($"key:{SelectedTargetId}:{modifier}:{key}");
        if (InputFailure is not null) throw InputFailure;
        AfterInput?.Invoke();
        if (InputBlock is not null) await InputBlock();
    }
    public bool ConfirmRelease { get; set; } = true;
    public async Task<bool> TryReleaseAsync() { await ReleaseAsync(); return ConfirmRelease; }
    public int ReleaseDelayMs { get; set; }
    public int ReleaseFailuresRemaining { get; set; }
    public async Task ReleaseAsync()
    {
        Events.Add("release");
        if (ReleaseDelayMs > 0) await Task.Delay(ReleaseDelayMs);
        if (ReleaseFailuresRemaining > 0) { ReleaseFailuresRemaining--; throw new InvalidOperationException("synthetic release failure"); }
    }
    public Task PauseAsync() { Events.Add("pause"); InputEnabled = false; Generation++; return Task.CompletedTask; }
    public Task<AgentScreenshot> CaptureAsync(CancellationToken cancellationToken)
    {
        if (!ImageSharing) throw new AgentCommandException("image_sharing_disabled", "Image sharing is disabled in the desktop app.");
        AfterCapture?.Invoke();
        return Task.FromResult(Screenshot ?? new AgentScreenshot("AA==", 10, 20, DateTimeOffset.UtcNow));
    }
}
