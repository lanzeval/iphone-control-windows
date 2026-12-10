using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using IPhoneControl.AgentProtocol;

namespace IPhoneControl.AgentCli;

/// <summary>Minimal legacy MCP stdio server. No network endpoints, logging protocol, or autonomous access enablement.</summary>
public sealed class McpServer(IAgentTransport transport, Func<string, CancellationToken, Task> output) : IAsyncDisposable
{
    public const string ProtocolVersion = "2025-11-25";
    public static readonly string[] SupportedVersions = [ProtocolVersion, "2025-06-18", "2025-03-26"];
    // JSON-RPC requires an explicit null ID for errors whose request ID could not be read.
    private static readonly JsonSerializerOptions RpcJson = new(AgentJson.Options) { DefaultIgnoreCondition = JsonIgnoreCondition.Never };
    private readonly ConcurrentDictionary<string, PendingRequest> pending = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim outputGate = new(1, 1);
    private bool initializeReplied, initialized;
    private volatile bool stopping;

    private sealed class PendingRequest(CancellationTokenSource cancellation)
    {
        public CancellationTokenSource Cancellation { get; } = cancellation;
        public Task Task { get; set; } = Task.CompletedTask;
        public volatile bool SuppressResponse;
    }

    public async Task RunAsync(Stream input, CancellationToken cancellationToken = default)
    {
        var reader = new BoundedUtf8LineReader(input, PipeAgentTransport.MaxRequestBytes);
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                string? line;
                try { line = await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false); }
                catch (InvalidDataException)
                {
                    await WriteAsync(Error(null, -32700, "Invalid UTF-8 or oversized MCP message."), cancellationToken).ConfigureAwait(false);
                    break; // Framing cannot be trusted; do not continue midway through an oversized message.
                }
                if (line is null) break;
                await ProcessLineAsync(line, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        finally { await StopAsync().ConfigureAwait(false); }
    }

    public async Task ProcessLineAsync(string line, CancellationToken cancellationToken = default)
    {
        if (stopping) return;
        JsonElement root;
        try
        {
            using var document = JsonDocument.Parse(line, new JsonDocumentOptions { MaxDepth = 32 });
            root = document.RootElement.Clone();
        }
        catch (JsonException)
        {
            await WriteAsync(Error(null, -32700, "Parse error."), cancellationToken).ConfigureAwait(false);
            return;
        }
        if (root.ValueKind != JsonValueKind.Object || HasDuplicateProperties(root) ||
            !root.TryGetProperty("jsonrpc", out var version) || version.ValueKind != JsonValueKind.String || version.GetString() != "2.0" ||
            !root.TryGetProperty("method", out var methodElement) || methodElement.ValueKind != JsonValueKind.String)
        {
            await WriteAsync(Error(null, -32600, "Invalid Request."), cancellationToken).ConfigureAwait(false);
            return;
        }
        bool hasId = root.TryGetProperty("id", out var id);
        if (hasId && id.ValueKind is not (JsonValueKind.String or JsonValueKind.Number))
        {
            await WriteAsync(Error(null, -32600, "Request IDs must be strings or numbers."), cancellationToken).ConfigureAwait(false);
            return;
        }
        var method = methodElement.GetString()!;
        var args = root.TryGetProperty("params", out var parameters) ? parameters : EmptyObject;
        if (!hasId)
        {
            if (method == "notifications/initialized" && initializeReplied) initialized = true;
            else if (method == "notifications/cancelled" && args.ValueKind == JsonValueKind.Object &&
                args.TryGetProperty("requestId", out var requestId) && requestId.ValueKind is JsonValueKind.String or JsonValueKind.Number)
            {
                if (pending.TryGetValue(IdKey(requestId), out var request))
                {
                    request.SuppressResponse = true;
                    try { request.Cancellation.Cancel(); } catch (ObjectDisposedException) { }
                }
            }
            return; // Notifications never receive responses, including unknown/malformed notifications.
        }

        if (method == "initialize")
        {
            if (initializeReplied)
            {
                await WriteAsync(Error(id, -32600, "This connection is already initialized."), cancellationToken).ConfigureAwait(false);
                return;
            }
            if (args.ValueKind != JsonValueKind.Object || HasDuplicateProperties(args) ||
                !args.TryGetProperty("protocolVersion", out var requested) || requested.ValueKind != JsonValueKind.String ||
                !args.TryGetProperty("capabilities", out var capabilities) || capabilities.ValueKind != JsonValueKind.Object ||
                !args.TryGetProperty("clientInfo", out var clientInfo) || clientInfo.ValueKind != JsonValueKind.Object)
            {
                await WriteAsync(Error(id, -32602, "initialize requires protocolVersion, capabilities, and clientInfo."), cancellationToken).ConfigureAwait(false);
                return;
            }
            string negotiated = SupportedVersions.Contains(requested.GetString(), StringComparer.Ordinal) ? requested.GetString()! : ProtocolVersion;
            await WriteAsync(Result(id, new
            {
                protocolVersion = negotiated,
                capabilities = new { tools = new { listChanged = false } },
                serverInfo = new { name = "iphone-control", version = ProductInfo.Version },
                instructions = "Control only the phone selected and enabled by the user in the desktop app. Pointer coordinates are relative; observe before acting. Screenshot access is separately enabled. Use iphone_pause to stop. This server implements legacy MCP through 2025-11-25."
            }), cancellationToken).ConfigureAwait(false);
            initializeReplied = true;
            return;
        }
        if (method == "ping")
        {
            await WriteAsync(Result(id, new { }), cancellationToken).ConfigureAwait(false);
            return;
        }
        if (!initialized)
        {
            await WriteAsync(Error(id, -32002, "Initialize the connection and send notifications/initialized first."), cancellationToken).ConfigureAwait(false);
            return;
        }
        if (method == "tools/list")
        {
            if (args.ValueKind != JsonValueKind.Object || args.EnumerateObject().Any())
                await WriteAsync(Error(id, -32602, "This fixed tool list does not use pagination or arguments."), cancellationToken).ConfigureAwait(false);
            else await WriteAsync(Result(id, new { tools = ToolCatalog.ListTools() }), cancellationToken).ConfigureAwait(false);
            return;
        }
        if (method != "tools/call")
        {
            await WriteAsync(Error(id, -32601, "Method not found."), cancellationToken).ConfigureAwait(false);
            return;
        }
        if (args.ValueKind != JsonValueKind.Object || HasDuplicateProperties(args) ||
            !args.TryGetProperty("name", out var name) || name.ValueKind != JsonValueKind.String)
        {
            await WriteAsync(Error(id, -32602, "tools/call requires a tool name and an arguments object."), cancellationToken).ConfigureAwait(false);
            return;
        }
        var toolName = name.GetString()!;
        if (!toolName.StartsWith("iphone_", StringComparison.Ordinal) || !ToolCatalog.Commands.Contains(toolName[7..], StringComparer.Ordinal))
        {
            await WriteAsync(Error(id, -32602, "Unknown tool."), cancellationToken).ConfigureAwait(false);
            return;
        }
        string command = toolName[7..];
        var arguments = args.TryGetProperty("arguments", out var passedArguments) ? passedArguments : EmptyObject;
        if (!ToolCatalog.Validate(command, arguments, out var validationError))
        {
            await WriteAsync(Result(id, ToolFailure("invalid_arguments", validationError)), cancellationToken).ConfigureAwait(false);
            return;
        }
        var key = IdKey(id);
        if (pending.Count >= 16 && command is not ("status" or "capabilities" or "pause" or "release"))
        {
            await WriteAsync(Result(id, ToolFailure("too_many_requests", "Wait for outstanding commands before sending more.")), cancellationToken).ConfigureAwait(false);
            return;
        }
        var state = new PendingRequest(CancellationTokenSource.CreateLinkedTokenSource(cancellationToken));
        if (!pending.TryAdd(key, state))
        {
            state.Cancellation.Dispose();
            await WriteAsync(Error(id, -32600, "A request with this ID is already running."), cancellationToken).ConfigureAwait(false);
            return;
        }
        state.Task = RunToolAsync(id.Clone(), key, command, arguments.Clone(), state);
    }

    private async Task RunToolAsync(JsonElement id, string key, string command, JsonElement args, PendingRequest state)
    {
        try
        {
            var request = new AgentRequest(Guid.NewGuid().ToString("N"), command, args);
            var response = await transport.SendAsync(request, state.Cancellation.Token).ConfigureAwait(false);
            if (state.SuppressResponse || state.Cancellation.IsCancellationRequested || stopping) return;
            object result = response.Ok
                ? SuccessContent(command, response.Result, response.Timing)
                : ToolFailure(response.Error?.Code ?? "controller_error", response.Error?.Message ?? "The controller could not complete this command.", response.Result, response.Timing);
            await WriteAsync(Result(id, result), state.Cancellation.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (state.Cancellation.IsCancellationRequested) { }
        catch (AgentTransportException ex)
        {
            if (!state.SuppressResponse && !stopping)
                await WriteAsync(Result(id, ToolFailure(ex.Code, ex.Message)), CancellationToken.None).ConfigureAwait(false);
        }
        catch
        {
            if (!state.SuppressResponse && !stopping)
                await WriteAsync(Result(id, ToolFailure("bridge_error", "The local bridge could not complete this command.")), CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            pending.TryRemove(key, out _);
            state.Cancellation.Dispose();
        }
    }

    private static object SuccessContent(string command, object? value, AgentTiming? timing)
    {
        var data = JsonSerializer.SerializeToElement(value, AgentJson.Options);
        if (command is "act" or "navigate" or "scroll_view" or "swipe_view" or "type_text" && data.ValueKind == JsonValueKind.Object &&
            data.TryGetProperty("screenshot", out var nestedImage) && nestedImage.ValueKind == JsonValueKind.Object)
        {
            var shot = ScreenshotResult.Parse(nestedImage);
            var metadata = WithoutImageData(data);
            if (timing is not null) metadata["timing"] = timing;
            return new { content = new object[] { new { type = "image", data = shot.PngBase64, mimeType = "image/png" }, new { type = "text", text = JsonSerializer.Serialize(metadata, AgentJson.Options) } }, structuredContent = metadata, isError = false };
        }
        if (command is "screenshot" or "observe")
        {
            var screenshot = ScreenshotResult.Parse(data);
            var metadata = new { screenshot.Width, screenshot.Height, screenshot.TimestampUtc, screenshot.Kind, screenshot.Sequence, screenshot.SourceGeneration, timing };
            return new
            {
                content = new object[]
                {
                    new { type = "image", data = screenshot.PngBase64, mimeType = "image/png" },
                    new { type = "text", text = JsonSerializer.Serialize(metadata, AgentJson.Options) }
                },
                structuredContent = metadata,
                isError = false
            };
        }
        var output = data.ValueKind == JsonValueKind.Object
            ? data.EnumerateObject().ToDictionary(p => p.Name, p => (object)p.Value.Clone())
            : new Dictionary<string, object> { ["value"] = data };
        if (timing is not null) output["timing"] = timing;
        return new
        {
            content = new[] { new { type = "text", text = JsonSerializer.Serialize(output, AgentJson.Options) } },
            structuredContent = output,
            isError = false
        };
    }

    private static Dictionary<string, object> WithoutImageData(JsonElement data) => data.EnumerateObject().ToDictionary(p => p.Name, p => p.Name == "screenshot"
        ? (object)p.Value.EnumerateObject().Where(v => v.Name != "pngBase64").ToDictionary(v => v.Name, v => v.Value.Clone())
        : (object)p.Value.Clone());

    public async Task DrainAsync()
    {
        while (!pending.IsEmpty)
        {
            var tasks = pending.Values.Select(p => p.Task).ToArray();
            await Task.WhenAll(tasks).ConfigureAwait(false);
            if (tasks.Length == 0) return;
        }
    }

    public async Task StopAsync()
    {
        stopping = true;
        foreach (var request in pending.Values)
        {
            request.SuppressResponse = true;
            try { request.Cancellation.Cancel(); } catch (ObjectDisposedException) { }
        }
        await DrainAsync().ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync() => await StopAsync().ConfigureAwait(false);

    private async Task WriteAsync(object value, CancellationToken cancellationToken)
    {
        await outputGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try { await output(JsonSerializer.Serialize(value, RpcJson), cancellationToken).ConfigureAwait(false); }
        finally { outputGate.Release(); }
    }
    private static object Result(JsonElement id, object result) => new { jsonrpc = "2.0", id, result };
    private static object Error(JsonElement? id, int code, string message) => new { jsonrpc = "2.0", id, error = new { code, message } };
    private static object ToolFailure(string code, string message, object? partial = null, AgentTiming? timing = null) => new
    {
        content = new[] { new { type = "text", text = JsonSerializer.Serialize(new { code, message, partial, timing }, AgentJson.Options) } },
        isError = true
    };
    private static bool HasDuplicateProperties(JsonElement value) => value.EnumerateObject().Select(p => p.Name).Distinct(StringComparer.Ordinal).Count() != value.EnumerateObject().Count();
    private static string IdKey(JsonElement id) => (id.ValueKind == JsonValueKind.String ? "s:" : "n:") + id.GetRawText();
    internal static readonly JsonElement EmptyObject = JsonSerializer.SerializeToElement(new { });
}

public sealed record ScreenshotResult(string PngBase64, int Width, int Height, DateTimeOffset TimestampUtc, string Kind, long? Sequence = null, long? SourceGeneration = null)
{
    public static ScreenshotResult Parse(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Object ||
            !element.TryGetProperty("pngBase64", out var data) || data.ValueKind != JsonValueKind.String ||
            !element.TryGetProperty("width", out var width) || width.ValueKind != JsonValueKind.Number || !width.TryGetInt32(out var w) || w <= 0 || w > 4096 ||
            !element.TryGetProperty("height", out var height) || height.ValueKind != JsonValueKind.Number || !height.TryGetInt32(out var h) || h <= 0 || h > 4096 ||
            (long)w * h > 12_000_000 ||
            !element.TryGetProperty("timestampUtc", out var timestamp) || timestamp.ValueKind != JsonValueKind.String || !timestamp.TryGetDateTimeOffset(out var time) ||
            !element.TryGetProperty("kind", out var kind) || kind.ValueKind != JsonValueKind.String || kind.GetString() is not ("selected_window" or "phone_stream"))
            throw new AgentTransportException("invalid_image", "The controller did not return a valid explicitly selected phone image.");
        var encoded = data.GetString()!;
        const int maximumPngBytes = 8 * 1024 * 1024;
        if (encoded.Length > ((maximumPngBytes + 2) / 3) * 4) throw new AgentTransportException("invalid_image", "The image exceeds the bridge size limit.");
        byte[] bytes;
        try { bytes = Convert.FromBase64String(encoded); }
        catch (FormatException) { throw new AgentTransportException("invalid_image", "The image is not valid base64."); }
        if (bytes.Length > maximumPngBytes) throw new AgentTransportException("invalid_image", "The image exceeds the bridge size limit.");
        ReadOnlySpan<byte> png = [137, 80, 78, 71, 13, 10, 26, 10];
        if (bytes.Length < png.Length || !bytes.AsSpan(0, png.Length).SequenceEqual(png))
            throw new AgentTransportException("invalid_image", "The image is not a PNG.");
        long? OptionalSequence(string name)
        {
            if (!element.TryGetProperty(name, out var value) || value.ValueKind == JsonValueKind.Null) return null;
            if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt64(out var number) || number < 0) throw new AgentTransportException("invalid_image", "Invalid frame sequence metadata.");
            return number;
        }
        return new ScreenshotResult(encoded, w, h, time, kind.GetString()!, OptionalSequence("sequence"), OptionalSequence("sourceGeneration"));
    }
}
