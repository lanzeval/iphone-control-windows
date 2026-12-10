using System.Diagnostics;
using System.Text.Json;

namespace IPhoneControl.AgentProtocol;

/// <summary>Serializes complete input actions, not just individual HID reports.</summary>
public sealed class AgentDispatcher(IAgentBackend backend) : IDisposable
{
    private readonly SemaphoreSlim _actions = new(1, 1);
    private readonly object _epochLock = new();
    private CancellationTokenSource _inputEpoch = new();
    private long _epoch;
    private int _controlPending;
    private volatile bool _disposed;

    public async Task<AgentResponse> ExecuteAsync(AgentRequest request, CancellationToken cancellationToken = default)
    {
        var timing = new TimingState();
        var total = Stopwatch.StartNew();
        var response = await ExecuteCoreAsync(request, timing, cancellationToken).ConfigureAwait(false);
        return response with { Timing = new AgentTiming(total.Elapsed.TotalMilliseconds, timing.QueueMs, timing.InputMs, timing.ObservationMs, timing.CleanupMs) };
    }

    private sealed class TimingState
    {
        internal double QueueMs, InputMs, ObservationMs, CleanupMs;
    }

    private async Task<AgentResponse> ExecuteCoreAsync(AgentRequest request, TimingState timing, CancellationToken cancellationToken)
    {
        string? id = request?.Id;
        Snapshot? snapshot = null;
        ActionContext? context = null;
        bool acquired = false;
        bool releaseQueued = false;
        try
        {
            if (_disposed) throw Error("controller_unavailable", "The controller has stopped.");
            if (request is null) throw Error("invalid_request", "A request object is required.");
            if (id is { Length: > 128 } || id?.Any(char.IsControl) == true)
            {
                id = null;
                throw Error("invalid_request", "Request ID must be at most 128 characters without control characters.");
            }
            var command = Parse(request);
            cancellationToken.ThrowIfCancellationRequested();
            if (command.Name is "release" or "pause")
                return await ExecuteEmergencyAsync(id, command.Name).ConfigureAwait(false);
            // Anonymous readiness is safe before opt-in; image and input actions remain gated.
            if (command.Name == "status") return Success(id, backend.GetStatus());
            if (command.Name == "capabilities") return Success(id, GetCapabilities());
            if (!backend.AgentEnabled) throw Error("agent_disabled", "Agent control is disabled in the desktop app.");

            bool inputAction = command.Name is not ("screenshot" or "observe");
            IFreshAgentBackend? fresh = null;
            if (command.Observe || command.Name == "observe")
            {
                fresh = backend as IFreshAgentBackend ?? throw Error("unsupported_capability", "This controller does not support fresh observation.");
                fresh.EnsureImageAccess();
            }
            long generation = backend.Generation;
            string? target = backend.SelectedTargetId;
            if (inputAction) EnsureInputReady();
            // Image waits also belong to the emergency epoch; pause/release must not
            // wait for an otherwise idle capture deadline while holding the action gate.
            lock (_epochLock)
            {
                if (_controlPending > 0) throw Error("control_busy", "Input is being released or paused. Retry after it completes.");
                snapshot = new(_epoch, _inputEpoch.Token, generation, target);
            }
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, snapshot.Token);
            var phase = Stopwatch.StartNew();
            try { await _actions.WaitAsync(linked.Token).ConfigureAwait(false); }
            finally { timing.QueueMs += phase.Elapsed.TotalMilliseconds; }
            acquired = true;
            if (inputAction)
            {
                context = new ActionContext(backend, snapshot!, linked.Token);
                context.Check();
                if (command.Observe) fresh!.EnsureImageAccess();
                try
                {
                    phase.Restart();
                    try { await RunInputAsync(command.Inner ?? command, context).ConfigureAwait(false); }
                    finally { timing.InputMs += phase.Elapsed.TotalMilliseconds; }
                    context.Check();
                }
                catch (Exception ex) when (command.Observe)
                {
                    InvalidateEpoch(snapshot!.Epoch);
                    var error = SafeError(ex, linked.Token);
                    return new AgentResponse(id, false, new ObservedActionResult(false, context.TouchedInput, false, command.Name, ObservationError: error), error);
                }
                if (!command.Observe) return Success(id, new { completed = true, command = command.Name });
                // All held input is released before waiting for a newer frame. Keep the
                // action gate so another action cannot interleave with this observation.
                phase.Restart();
                if (backend is IConfirmedReleaseBackend confirmed)
                {
                    try { releaseQueued = await confirmed.TryReleaseAsync().ConfigureAwait(false); }
                    catch { releaseQueued = false; }
                }
                else await TryReleaseAsync().ConfigureAwait(false);
                timing.CleanupMs += phase.Elapsed.TotalMilliseconds;
                phase.Restart();
                try
                {
                    context.Check();
                    var image = await fresh!.CaptureFreshAsync(command.Timeout, linked.Token).ConfigureAwait(false);
                    context.Check();
                    ValidateScreenshot(image);
                    return Success(id, new ObservedActionResult(true, context.TouchedInput, true, command.Name, image));
                }
                catch (Exception ex)
                {
                    // Input already happened. Report partial completion, never invite a replay.
                    var error = SafeError(ex, linked.Token);
                    return Success(id, new ObservedActionResult(true, context.TouchedInput, false, command.Name, ObservationError: error));
                }
                finally { timing.ObservationMs += phase.Elapsed.TotalMilliseconds; }
            }

            phase.Restart();
            try
            {
                CheckViewState(generation, linked.Token);
                var screenshot = command.Name == "observe"
                    ? await fresh!.CaptureFreshAsync(command.Timeout, linked.Token).ConfigureAwait(false)
                    : await backend.CaptureAsync(linked.Token).ConfigureAwait(false);
                CheckViewState(generation, linked.Token);
                ValidateScreenshot(screenshot);
                return Success(id, screenshot);
            }
            finally { timing.ObservationMs += phase.Elapsed.TotalMilliseconds; }
        }
        catch (AgentCommandException ex)
        {
            if (snapshot is not null && ex.Code is "state_changed" or "agent_disabled" or "input_disabled" or "no_target")
                InvalidateEpoch(snapshot.Epoch);
            return Failure(id, ex.Code, ex.Message);
        }
        catch (OperationCanceledException)
        {
            if (snapshot is not null) InvalidateEpoch(snapshot.Epoch);
            return Failure(id, cancellationToken.IsCancellationRequested ? "cancelled" : "state_changed",
                cancellationToken.IsCancellationRequested ? "The action was cancelled." : "Controller state changed. Send a new action after checking status.");
        }
        catch (TimeoutException)
        {
            if (snapshot is not null) InvalidateEpoch(snapshot.Epoch);
            return Failure(id, "timeout", "The controller did not finish the action in time.");
        }
        catch (Exception)
        {
            if (snapshot is not null) InvalidateEpoch(snapshot.Epoch);
            return Failure(id, "backend_unavailable", "The controller could not complete the action. Check the desktop app and phone connection.");
        }
        finally
        {
            // Ignore caller cancellation during cleanup. The backend must release only its
            // selected target and must never broadcast release reports to other devices.
            if (context?.TouchedInput == true && !releaseQueued)
            {
                var cleanup = Stopwatch.StartNew();
                await TryReleaseAsync().ConfigureAwait(false);
                timing.CleanupMs += cleanup.Elapsed.TotalMilliseconds;
            }
            if (acquired) _actions.Release();
        }
    }

    private object GetCapabilities() => new
    {
        version = ProductInfo.Version,
        coordinateMode = "relative_mouse", supportsAbsoluteTap = false, supportsMultitouch = false,
        supportsAppLaunch = false, supportsRecentAppsOverview = false, supportsPhotosApi = false,
        freshObservation = backend is IFreshAgentBackend,
        confirmedReleaseQueueResult = backend is IConfirmedReleaseBackend,
        navigation = new[] { "home", "search", "previous_app" },
        navigationCaveat = "Keyboard shortcuts depend on iOS/settings; previous_app is experimental, not the recent-apps overview.",
        limits = new { textCharacters = 512, keyboardLayout = "US basic ASCII", observeTimeoutMs = new { minimum = 100, maximum = 5000, defaultValue = 2500 }, scrollTicks = 12, swipeDistance = 1024 },
        tools = new[] { "status", "capabilities", "move", "click", "scroll", "drag", "type", "key", "release", "pause", "screenshot", "observe", "navigate", "scroll_view", "swipe_view", "act", "type_text" },
        consent = "Input and image sharing are separate local opt-ins; capabilities never enables either.",
        resultSemantics = "Input completion means HID reports queued, not confirmed visual success. Never replay input after observation failure.",
        timingSemantics = "Milliseconds measured inside controller: total includes queue, input, observation and cleanup; excludes agent reasoning, process startup and client transport. Not phone render latency."
    };

    private static AgentError SafeError(Exception ex, CancellationToken token) => ex switch
    {
        AgentCommandException command => new(command.Code, command.Message),
        OperationCanceledException => new(token.IsCancellationRequested ? "cancelled" : "state_changed", "Input may have occurred. Inspect the phone before any retry."),
        TimeoutException => new("timeout", "Fresh observation timed out. Do not replay the action."),
        _ => new("backend_unavailable", "The operation could not finish. Inspect the phone before any retry.")
    };

    private static void ValidateScreenshot(AgentScreenshot screenshot)
    {
            if (screenshot.Kind is not ("selected_window" or "phone_stream") ||
                screenshot.Width <= 0 || screenshot.Height <= 0 || screenshot.Width > 4096 || screenshot.Height > 4096 ||
                (long)screenshot.Width * screenshot.Height > 12_000_000 ||
                string.IsNullOrWhiteSpace(screenshot.PngBase64) || screenshot.PngBase64.Length > ((8 * 1024 * 1024 + 2) / 3) * 4)
                throw Error("capture_unavailable", "The selected phone image source did not produce a usable image.");
    }

    private async Task<AgentResponse> ExecuteEmergencyAsync(string? id, string command)
    {
        Interlocked.Increment(ref _controlPending);
        InvalidateEpoch(null);
        bool acquired = false;
        try
        {
            // Pause immediately closes the backend's input gate, even while another action
            // is waiting for a BLE notification. The serial gate then waits for its cleanup.
            if (command == "pause") await backend.PauseAsync().ConfigureAwait(false);
            await _actions.WaitAsync().ConfigureAwait(false);
            acquired = true;
            await backend.ReleaseAsync().ConfigureAwait(false);
            return Success(id, new { completed = true, command });
        }
        finally
        {
            if (acquired) _actions.Release();
            Interlocked.Decrement(ref _controlPending);
        }
    }

    private void EnsureInputReady()
    {
        if (!backend.AgentEnabled) throw Error("agent_disabled", "Agent control is disabled in the desktop app.");
        if (!backend.InputEnabled) throw Error("input_disabled", "Input is paused in the desktop app.");
        if (string.IsNullOrWhiteSpace(backend.SelectedTargetId)) throw Error("no_target", "Select the paired iPhone in the desktop app first.");
    }

    private void CheckViewState(long generation, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!backend.AgentEnabled) throw Error("agent_disabled", "Agent control is disabled in the desktop app.");
        if (backend.Generation != generation) throw Error("state_changed", "Controller state changed while the image was requested.");
        // Image-sharing consent is independently checked by the backend. Pausing pointer
        // input does not implicitly enable or disable sharing of the selected window.
    }

    private void InvalidateEpoch(long? expected)
    {
        CancellationTokenSource previous;
        lock (_epochLock)
        {
            if (expected.HasValue && expected.Value != _epoch) return;
            previous = _inputEpoch;
            _inputEpoch = new();
            _epoch++;
        }
        previous.Cancel();
        // Existing requests may still be registering linked cancellation callbacks. The
        // old source becomes collectable when those requests finish; do not dispose early.
    }

    private async Task TryReleaseAsync()
    {
        try { await backend.ReleaseAsync().ConfigureAwait(false); }
        catch { /* A disconnect can make release undeliverable; never expose a raw driver error. */ }
    }

    private static async Task RunInputAsync(Parsed command, ActionContext context)
    {
        switch (command.Name)
        {
            case "move": await context.MouseAsync(0, command.Dx, command.Dy, 0).ConfigureAwait(false); break;
            case "scroll": await context.MouseAsync(0, 0, 0, command.Delta).ConfigureAwait(false); break;
            case "scroll_view":
                for (int i = 0; i < command.Count; i++)
                {
                    await context.MouseAsync(0, 0, 0, command.Delta).ConfigureAwait(false);
                    if (i + 1 < command.Count) await context.DelayAsync(40).ConfigureAwait(false);
                }
                break;
            case "click":
                for (int i = 0; i < command.Count; i++)
                {
                    await context.MouseAsync(command.Button, 0, 0, 0).ConfigureAwait(false);
                    await context.DelayAsync(40).ConfigureAwait(false);
                    await context.MouseAsync(0, 0, 0, 0).ConfigureAwait(false);
                    if (i + 1 < command.Count) await context.DelayAsync(80).ConfigureAwait(false);
                }
                break;
            case "drag":
                await context.MouseAsync(1, 0, 0, 0).ConfigureAwait(false);
                var timer = Stopwatch.StartNew();
                int steps = Math.Max(1, (int)Math.Ceiling(command.Duration / 40.0));
                int previousX = 0, previousY = 0;
                for (int i = 1; i <= steps; i++)
                {
                    int delay = Math.Max(0, (int)(command.Duration * (i / (double)steps) - timer.ElapsedMilliseconds));
                    await context.DelayAsync(delay).ConfigureAwait(false);
                    int x = (int)Math.Round(command.Dx * (i / (double)steps));
                    int y = (int)Math.Round(command.Dy * (i / (double)steps));
                    await context.MouseAsync(1, x - previousX, y - previousY, 0).ConfigureAwait(false);
                    previousX = x; previousY = y;
                }
                await context.MouseAsync(0, 0, 0, 0).ConfigureAwait(false);
                break;
            case "navigate":
            case "key":
            case "type":
                foreach (var key in command.Keys!)
                {
                    await context.KeyAsync(key.Modifier, key.Usage).ConfigureAwait(false);
                    await context.DelayAsync(35).ConfigureAwait(false);
                    await context.KeyAsync(0, 0).ConfigureAwait(false);
                    await context.DelayAsync(35).ConfigureAwait(false);
                }
                break;
        }
    }

    private static Parsed Parse(AgentRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.Command) || request.Command.Length > 32)
            throw Error("invalid_request", "A supported command is required.");
        string name = request.Command.ToLowerInvariant();
        var args = request.Args.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null ? AgentJson.EmptyArgs() : request.Args;
        if (args.ValueKind != JsonValueKind.Object) throw Error("invalid_arguments", "Arguments must be an object.");
        var parsed = new Parsed(name);
        switch (name)
        {
            case "observe":
                Only(args, "timeoutMs");
                parsed.Timeout = Integer(args, "timeoutMs", 100, 5000, 2500);
                break;
            case "type_text":
                Only(args, "text", "observe", "timeoutMs");
                parsed.Inner = Parse(new AgentRequest(request.Id, "type", JsonSerializer.SerializeToElement(new { text = Text(args, "text", 512) })));
                ReadObservation(args, parsed);
                break;
            case "navigate":
                Only(args, "destination", "observe", "timeoutMs");
                string destination = Text(args, "destination", 24);
                string keyName = destination switch
                {
                    "home" => "h", "search" => "Space", "previous_app" => "Tab",
                    _ => throw Error("invalid_arguments", "Destination must be home, search, or previous_app.")
                };
                AgentKeyboard.TryNamedKey(keyName, out var navigationKey);
                parsed.Keys = [navigationKey with { Modifier = 8 }];
                ReadObservation(args, parsed);
                break;
            case "scroll_view":
                Only(args, "direction", "ticks", "observe", "timeoutMs");
                parsed.Delta = Text(args, "direction", 8) switch
                {
                    "up" => 1, "down" => -1,
                    _ => throw Error("invalid_arguments", "Direction must be up or down (physical wheel direction).")
                };
                parsed.Count = Integer(args, "ticks", 1, 12, 3);
                ReadObservation(args, parsed);
                break;
            case "swipe_view":
                Only(args, "direction", "distance", "durationMs", "observe", "timeoutMs");
                int distance = Integer(args, "distance", 1, 1024, 200);
                var (dx, dy) = Text(args, "direction", 8) switch
                {
                    "up" => (0, -distance), "down" => (0, distance),
                    "left" => (-distance, 0), "right" => (distance, 0),
                    _ => throw Error("invalid_arguments", "Direction must be up, down, left, or right (held pointer movement).")
                };
                parsed.Inner = new Parsed("drag") { Dx = dx, Dy = dy, Duration = Integer(args, "durationMs", 100, 2000, 400) };
                ReadObservation(args, parsed);
                break;
            case "act":
                Only(args, "action", "arguments", "observe", "timeoutMs");
                string action = Text(args, "action", 16);
                if (action is not ("move" or "click" or "scroll" or "drag" or "type" or "key"))
                    throw Error("invalid_arguments", "Action must be a single move, click, scroll, drag, type, or key.");
                if (!args.TryGetProperty("arguments", out var actionArgs) || actionArgs.ValueKind != JsonValueKind.Object)
                    throw Error("invalid_arguments", "arguments must be an object for the chosen primitive.");
                parsed.Inner = Parse(new AgentRequest(request.Id, action, actionArgs));
                ReadObservation(args, parsed);
                break;
            case "status": case "capabilities": case "release": case "pause": case "screenshot":
                Only(args); break;
            case "move":
                Only(args, "dx", "dy");
                parsed.Dx = Integer(args, "dx", -4096, 4096);
                parsed.Dy = Integer(args, "dy", -4096, 4096);
                break;
            case "scroll":
                Only(args, "delta"); parsed.Delta = Integer(args, "delta", -127, 127); break;
            case "click":
                Only(args, "button", "count");
                parsed.Button = Text(args, "button", 12, "left").ToLowerInvariant() switch
                {
                    "left" => 1, "right" => 2, "middle" => 4,
                    _ => throw Error("invalid_arguments", "Button must be left, right, or middle.")
                };
                parsed.Count = Integer(args, "count", 1, 2, 1);
                break;
            case "drag":
                Only(args, "dx", "dy", "durationMs");
                parsed.Dx = Integer(args, "dx", -4096, 4096);
                parsed.Dy = Integer(args, "dy", -4096, 4096);
                parsed.Duration = Integer(args, "durationMs", 50, 5000, 400);
                break;
            case "type":
                Only(args, "text");
                string text = Text(args, "text", 512).Replace("\r\n", "\n", StringComparison.Ordinal);
                parsed.Keys = [];
                foreach (char character in text)
                {
                    if (!AgentKeyboard.TryCharacter(character, out var stroke))
                        throw Error("unsupported_text", "Text contains a character outside the supported US hardware-keyboard layout. Nothing was typed.");
                    parsed.Keys.Add(stroke);
                }
                break;
            case "key":
                Only(args, "key", "modifiers");
                if (!AgentKeyboard.TryNamedKey(Text(args, "key", 24), out var key))
                    throw Error("invalid_arguments", "Key is not supported.");
                byte modifiers = key.Modifier;
                if (args.TryGetProperty("modifiers", out var modifiersJson))
                {
                    if (modifiersJson.ValueKind != JsonValueKind.Array || modifiersJson.GetArrayLength() > 4)
                        throw Error("invalid_arguments", "Modifiers must be an array of up to four names.");
                    foreach (var item in modifiersJson.EnumerateArray())
                    {
                        if (item.ValueKind != JsonValueKind.String) throw Error("invalid_arguments", "Each modifier must be a name.");
                        modifiers |= AgentKeyboard.Modifier(item.GetString()!);
                    }
                }
                parsed.Keys = [key with { Modifier = modifiers }];
                break;
            default: throw Error("unknown_command", "Command is not supported.");
        }
        return parsed;
    }

    private static void ReadObservation(JsonElement args, Parsed parsed)
    {
        parsed.Observe = true;
        if (args.TryGetProperty("observe", out var value))
        {
            if (value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                throw Error("invalid_arguments", "observe must be a boolean.");
            parsed.Observe = value.GetBoolean();
        }
        parsed.Timeout = Integer(args, "timeoutMs", 100, 5000, 2500);
    }

    private static int Integer(JsonElement args, string property, int minimum, int maximum, int? fallback = null)
    {
        if (!args.TryGetProperty(property, out var value))
        {
            if (fallback.HasValue) return fallback.Value;
            throw Error("invalid_arguments", $"{property} is required.");
        }
        if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out int result) || result < minimum || result > maximum)
            throw Error("invalid_arguments", $"{property} must be an integer from {minimum} to {maximum}.");
        return result;
    }

    private static string Text(JsonElement args, string property, int maximum, string? fallback = null)
    {
        if (!args.TryGetProperty(property, out var value))
        {
            if (fallback is not null) return fallback;
            throw Error("invalid_arguments", $"{property} is required.");
        }
        if (value.ValueKind != JsonValueKind.String || value.GetString() is not { } result || result.Length > maximum)
            throw Error("invalid_arguments", $"{property} must be a string of at most {maximum} characters.");
        return result;
    }

    private static void Only(JsonElement args, params string[] allowed)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var property in args.EnumerateObject())
            if (!allowed.Contains(property.Name, StringComparer.Ordinal) || !seen.Add(property.Name))
                throw Error("invalid_arguments", "Arguments contain an unknown or duplicate property.");
    }

    private static AgentCommandException Error(string code, string message) => new(code, message);
    private static AgentResponse Success(string? id, object? result) => new(id, true, result);
    private static AgentResponse Failure(string? id, string code, string message) => new(id, false, Error: new(code, message));
    private sealed record Snapshot(long Epoch, CancellationToken Token, long Generation, string? Target);
    private sealed class Parsed(string name)
    {
        internal string Name { get; } = name;
        internal int Dx, Dy, Delta, Duration;
        internal int Count = 1;
        internal bool Observe;
        internal int Timeout = 2500;
        internal Parsed? Inner;
        internal byte Button;
        internal List<AgentKeyboard.Stroke>? Keys;
    }

    private sealed class ActionContext(IAgentBackend backend, Snapshot snapshot, CancellationToken cancellationToken)
    {
        internal bool TouchedInput { get; private set; }
        internal void Check()
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!backend.AgentEnabled) throw Error("agent_disabled", "Agent control was disabled in the desktop app.");
            if (!backend.InputEnabled) throw Error("input_disabled", "Input was paused in the desktop app.");
            if (backend.Generation != snapshot.Generation ||
                !string.Equals(backend.SelectedTargetId, snapshot.Target, StringComparison.Ordinal) ||
                string.IsNullOrWhiteSpace(backend.SelectedTargetId))
                throw Error("state_changed", "The selected target or controller state changed. Send a new action after checking status.");
        }
        internal async Task MouseAsync(byte buttons, int dx, int dy, int wheel)
        {
            Check(); TouchedInput = true;
            await backend.SendMouseAsync(buttons, dx, dy, wheel).ConfigureAwait(false);
            Check();
        }
        internal async Task KeyAsync(byte modifier, byte key)
        {
            Check(); TouchedInput = true;
            await backend.SendKeyAsync(modifier, key).ConfigureAwait(false);
            Check();
        }
        internal async Task DelayAsync(int milliseconds)
        {
            Check();
            if (milliseconds > 0) await Task.Delay(milliseconds, cancellationToken).ConfigureAwait(false);
            Check();
        }
    }

    public void Dispose()
    {
        _disposed = true;
        InvalidateEpoch(null);
    }
}
