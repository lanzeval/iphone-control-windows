using System.Text;
using System.Text.Json;
using IPhoneControl.AgentCli;
using IPhoneControl.AgentProtocol;

var passed = 0;
var failed = 0;
await Check("emergency and status commands use the independent control pipe", () =>
{
    foreach (var command in new[] { "status", "capabilities", "pause", "release" })
        Equal(AgentProtocolConstants.PipeName + ".control", PipeAgentTransport.ResolvePipeName(command));
    foreach (var command in ToolCatalog.Commands.Except(["status", "capabilities", "pause", "release"]))
        Equal(AgentProtocolConstants.PipeName, PipeAgentTransport.ResolvePipeName(command));
    Equal("test-session.control", PipeAgentTransport.ResolvePipeName("pause", "test-session"));
    return Task.CompletedTask;
});
await Check("tools cannot run before initialization", async () =>
{
    await using var fixture = new Fixture();
    await fixture.Server.ProcessLineAsync("""{"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"iphone_status"}}""");
    Equal(-32002, fixture.Last.GetProperty("error").GetProperty("code").GetInt32());
    Equal(0, fixture.Transport.Calls.Count);
});
await Check("initialize preserves a large numeric request ID and negotiates legacy fallback", async () =>
{
    await using var fixture = new Fixture();
    await fixture.Server.ProcessLineAsync("""{"jsonrpc":"2.0","id":9007199254740993,"method":"initialize","params":{"protocolVersion":"2026-07-28","capabilities":{},"clientInfo":{"name":"test","version":"1"}}}""");
    Equal("9007199254740993", fixture.Last.GetProperty("id").GetRawText());
    Equal(McpServer.ProtocolVersion, fixture.Last.GetProperty("result").GetProperty("protocolVersion").GetString());
});
await Check("string IDs and supported version survive initialization unchanged", async () =>
{
    await using var fixture = new Fixture();
    await fixture.Initialize("2025-03-26");
    Equal("init", fixture.Outputs[0].GetProperty("id").GetString());
    Equal("2025-03-26", fixture.Outputs[0].GetProperty("result").GetProperty("protocolVersion").GetString());
});
await Check("tool discovery returns seventeen bounded schemas without phone calls", async () =>
{
    await using var fixture = new Fixture();
    await fixture.Initialize();
    await fixture.Server.ProcessLineAsync("""{"jsonrpc":"2.0","id":"list","method":"tools/list"}""");
    var tools = fixture.Last.GetProperty("result").GetProperty("tools");
    Equal(17, tools.GetArrayLength());
    foreach (var tool in tools.EnumerateArray()) Equal(false, tool.GetProperty("inputSchema").GetProperty("additionalProperties").GetBoolean());
    Equal(0, fixture.Transport.Calls.Count);
});
await Check("malformed JSON produces a parse error without echoing the input", async () =>
{
    await using var fixture = new Fixture();
    await fixture.Server.ProcessLineAsync("private-input:not-json");
    Equal(-32700, fixture.Last.GetProperty("error").GetProperty("code").GetInt32());
    Equal(JsonValueKind.Null, fixture.Last.GetProperty("id").ValueKind);
    True(!fixture.Last.GetRawText().Contains("private-input"));
});
await Check("batch requests and null IDs are rejected", async () =>
{
    await using var fixture = new Fixture();
    await fixture.Server.ProcessLineAsync("[]");
    Equal(-32600, fixture.Last.GetProperty("error").GetProperty("code").GetInt32());
    await fixture.Server.ProcessLineAsync("""{"jsonrpc":"2.0","id":null,"method":"ping"}""");
    Equal(-32600, fixture.Last.GetProperty("error").GetProperty("code").GetInt32());
});
await Check("unknown methods and unknown tools have protocol errors", async () =>
{
    await using var fixture = new Fixture(); await fixture.Initialize();
    await fixture.Server.ProcessLineAsync("""{"jsonrpc":"2.0","id":2,"method":"secret"}""");
    Equal(-32601, fixture.Last.GetProperty("error").GetProperty("code").GetInt32());
    await fixture.Server.ProcessLineAsync("""{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"iphone_enable"}}""");
    Equal(-32602, fixture.Last.GetProperty("error").GetProperty("code").GetInt32());
    Equal(0, fixture.Transport.Calls.Count);
});
await Check("bad command types, duplicate fields, and bounds are rejected before transport", async () =>
{
    await using var fixture = new Fixture(); await fixture.Initialize();
    foreach (var arguments in new[] { "{\"dx\":\"1\",\"dy\":0}", "{\"dx\":1,\"dx\":2,\"dy\":0}", "{\"dx\":99999,\"dy\":0}" })
    {
        await fixture.Server.ProcessLineAsync("{\"jsonrpc\":\"2.0\",\"id\":4,\"method\":\"tools/call\",\"params\":{\"name\":\"iphone_move\",\"arguments\":" + arguments + "}}");
        True(fixture.Last.GetProperty("result").GetProperty("isError").GetBoolean());
    }
    Equal(0, fixture.Transport.Calls.Count);
});
await Check("valid move is forwarded once with exactly the requested relative motion", async () =>
{
    await using var fixture = new Fixture(); await fixture.Initialize();
    await fixture.Server.ProcessLineAsync("""{"jsonrpc":"2.0","id":"move","method":"tools/call","params":{"name":"iphone_move","arguments":{"dx":15,"dy":-20}}}""");
    await fixture.Server.DrainAsync();
    Equal(1, fixture.Transport.Calls.Count);
    Equal("move", fixture.Transport.Calls[0].Command);
    Equal(-20, fixture.Transport.Calls[0].Args.GetProperty("dy").GetInt32());
    Equal("move", fixture.Last.GetProperty("id").GetString());
    Equal(false, fixture.Last.GetProperty("result").GetProperty("isError").GetBoolean());
});
await Check("backend errors are tool errors rather than successful actions", async () =>
{
    await using var fixture = new Fixture(); await fixture.Initialize();
    fixture.Transport.Handler = (request, _) => Task.FromResult(new AgentResponse(request.Id, false, Error: new AgentError("input_disabled", "Enable input in the controller.")));
    await fixture.Server.ProcessLineAsync("""{"jsonrpc":"2.0","id":8,"method":"tools/call","params":{"name":"iphone_click"}}""");
    await fixture.Server.DrainAsync();
    True(fixture.Last.GetProperty("result").GetProperty("isError").GetBoolean());
    True(fixture.Last.GetRawText().Contains("input_disabled"));
});
await Check("cancellation reaches transport and suppresses the cancelled response", async () =>
{
    await using var fixture = new Fixture(); await fixture.Initialize();
    bool cancelled = false;
    fixture.Transport.Handler = async (request, token) =>
    {
        try { await Task.Delay(Timeout.Infinite, token); }
        catch (OperationCanceledException) { cancelled = true; throw; }
        return new AgentResponse(request.Id, true);
    };
    await fixture.Server.ProcessLineAsync("""{"jsonrpc":"2.0","id":"slow","method":"tools/call","params":{"name":"iphone_drag","arguments":{"dx":1,"dy":1}}}""");
    await fixture.Server.ProcessLineAsync("""{"jsonrpc":"2.0","method":"notifications/cancelled","params":{"requestId":"slow"}}""");
    await fixture.Server.DrainAsync();
    True(cancelled);
    Equal(1, fixture.Outputs.Count); // Only initialize replied.
});
await Check("a saturated MCP input queue still forwards emergency pause", async () =>
{
    await using var fixture = new Fixture(); await fixture.Initialize();
    fixture.Transport.Handler = async (request, token) =>
    {
        if (request.Command != "pause") await Task.Delay(Timeout.Infinite, token);
        return new AgentResponse(request.Id, true, new { completed = true });
    };
    for (var i = 0; i < 16; i++)
        await fixture.Server.ProcessLineAsync("{\"jsonrpc\":\"2.0\",\"id\":\"queued-" + i + "\",\"method\":\"tools/call\",\"params\":{\"name\":\"iphone_move\",\"arguments\":{\"dx\":1,\"dy\":0}}}");
    await fixture.Server.ProcessLineAsync("""{"jsonrpc":"2.0","id":"emergency","method":"tools/call","params":{"name":"iphone_pause"}}""");
    True(fixture.Transport.Calls.Any(call => call.Command == "pause"));
    Equal("emergency", fixture.Last.GetProperty("id").GetString());
    await fixture.Server.StopAsync();
});
await Check("EOF cancels outstanding tool work", async () =>
{
    await using var fixture = new Fixture(); await fixture.Initialize();
    bool cancelled = false;
    fixture.Transport.Handler = async (request, token) => { try { await Task.Delay(Timeout.Infinite, token); } catch (OperationCanceledException) { cancelled = true; throw; } return new AgentResponse(request.Id, true); };
    var line = """{"jsonrpc":"2.0","id":"slow","method":"tools/call","params":{"name":"iphone_drag","arguments":{"dx":1,"dy":1}}}""" + "\n";
    await fixture.Server.RunAsync(new MemoryStream(Encoding.UTF8.GetBytes(line)));
    True(cancelled); Equal(1, fixture.Outputs.Count);
});
await Check("screenshot becomes image content and metadata, without a file write", async () =>
{
    await using var fixture = new Fixture(); await fixture.Initialize();
    var png = Convert.ToBase64String(new byte[] {137,80,78,71,13,10,26,10});
    fixture.Transport.Handler = (request, _) => Task.FromResult(new AgentResponse(request.Id, true, new { pngBase64 = png, width = 1, height = 1, timestampUtc = DateTimeOffset.UtcNow, kind = "selected_window" }));
    await fixture.Server.ProcessLineAsync("""{"jsonrpc":"2.0","id":9,"method":"tools/call","params":{"name":"iphone_screenshot"}}""");
    await fixture.Server.DrainAsync();
    var result = fixture.Last.GetProperty("result");
    Equal("image", result.GetProperty("content")[0].GetProperty("type").GetString());
    True(!result.GetProperty("structuredContent").TryGetProperty("pngBase64", out _));
});
await Check("phone-stream screenshots preserve kind and original frame timestamp in both metadata forms", async () =>
{
    await using var fixture = new Fixture(); await fixture.Initialize();
    var png = Convert.ToBase64String(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 });
    var arrival = new DateTimeOffset(2026, 11, 6, 12, 34, 56, TimeSpan.Zero).AddTicks(1234567);
    fixture.Transport.Handler = (request, _) => Task.FromResult(new AgentResponse(request.Id, true,
        new { pngBase64 = png, width = 100, height = 200, timestampUtc = arrival, kind = "phone_stream" }));
    await fixture.Server.ProcessLineAsync("""{"jsonrpc":"2.0","id":"stream","method":"tools/call","params":{"name":"iphone_screenshot"}}""");
    await fixture.Server.DrainAsync();
    var result = fixture.Last.GetProperty("result");
    Equal(false, result.GetProperty("isError").GetBoolean());
    Equal("image", result.GetProperty("content")[0].GetProperty("type").GetString());
    var structured = result.GetProperty("structuredContent");
    Equal("phone_stream", structured.GetProperty("kind").GetString());
    Equal(arrival, structured.GetProperty("timestampUtc").GetDateTimeOffset());
    using var text = JsonDocument.Parse(result.GetProperty("content")[1].GetProperty("text").GetString()!);
    Equal("phone_stream", text.RootElement.GetProperty("kind").GetString());
    Equal(arrival, text.RootElement.GetProperty("timestampUtc").GetDateTimeOffset());
});
await Check("unknown screenshot sources produce a tool error without image content", async () =>
{
    await using var fixture = new Fixture(); await fixture.Initialize();
    var png = Convert.ToBase64String(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 });
    fixture.Transport.Handler = (request, _) => Task.FromResult(new AgentResponse(request.Id, true,
        new { pngBase64 = png, width = 10, height = 20, timestampUtc = DateTimeOffset.UtcNow, kind = "desktop" }));
    await fixture.Server.ProcessLineAsync("""{"jsonrpc":"2.0","id":"unknown-image","method":"tools/call","params":{"name":"iphone_screenshot"}}""");
    await fixture.Server.DrainAsync();
    var result = fixture.Last.GetProperty("result");
    True(result.GetProperty("isError").GetBoolean());
    True(result.GetProperty("content").EnumerateArray().All(block => block.GetProperty("type").GetString() != "image"));
    True(result.GetRawText().Contains("invalid_image"));
});
await Check("decoded image data above eight MiB is rejected even at the base64 boundary", () =>
{
    // 8 MiB and 8 MiB+1 share the same rounded base64 length; check decoded bytes too.
    var bytes = new byte[8 * 1024 * 1024 + 1];
    new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }.CopyTo(bytes, 0);
    var element = JsonSerializer.SerializeToElement(new { pngBase64 = Convert.ToBase64String(bytes), width = 1, height = 1,
        timestampUtc = DateTimeOffset.UtcNow, kind = "phone_stream" });
    bool rejected = false;
    try { ScreenshotResult.Parse(element); } catch (AgentTransportException error) { rejected = error.Code == "invalid_image"; }
    True(rejected);
    return Task.CompletedTask;
});
await Check("CLI stdin text does not require command-line text and is forwarded exactly", async () =>
{
    var transport = new FakeTransport(); var output = new StringWriter();
    var code = await IPhoneControl.AgentCli.Program.RunCliAsync(["type", "--stdin"], transport, new StringReader("Test text"), output);
    Equal(0, code); Equal("Test text", transport.Calls.Single().Args.GetProperty("text").GetString());
    True(!output.ToString().Contains("Test text"));
});
await Check("CLI overlong stdin and unknown switches never reach transport", async () =>
{
    var transport = new FakeTransport();
    Equal(2, await IPhoneControl.AgentCli.Program.RunCliAsync(["type", "--stdin"], transport, new StringReader(new string('a', 513)), new StringWriter()));
    Equal(2, await IPhoneControl.AgentCli.Program.RunCliAsync(["status", "--enable", "true"], transport, new StringReader(""), new StringWriter()));
    Equal(0, transport.Calls.Count);
});
await Check("CLI screenshot needs an explicit output path", async () =>
{
    var transport = new FakeTransport();
    Equal(2, await IPhoneControl.AgentCli.Program.RunCliAsync(["screenshot"], transport, new StringReader(""), new StringWriter()));
    Equal(0, transport.Calls.Count);
});
await Check("bounded reader keeps separate frames and accepts CRLF", async () =>
{
    var reader = new BoundedUtf8LineReader(new MemoryStream(Encoding.UTF8.GetBytes("one\r\ntwo\n")), 10);
    Equal("one", await reader.ReadLineAsync()); Equal("two", await reader.ReadLineAsync()); True(await reader.ReadLineAsync() is null);
});
await Check("oversized and invalid UTF-8 frames are rejected", async () =>
{
    await Throws<InvalidDataException>(() => new BoundedUtf8LineReader(new MemoryStream(Encoding.UTF8.GetBytes("12345\n")), 4).ReadLineAsync());
    await Throws<InvalidDataException>(() => new BoundedUtf8LineReader(new MemoryStream([0xff, 0x0a]), 4).ReadLineAsync());
});

await Check("new schemas reject malformed and nested actions", () =>
{
    foreach (var entry in new[] {
        ("act", "{\"action\":\"act\",\"arguments\":{}}"),
        ("act", "{\"action\":\"move\",\"arguments\":{\"dx\":5000,\"dy\":0}}"),
        ("navigate", "{\"destination\":\"recents\"}"),
        ("navigate", "{\"destination\":\"home\",\"observe\":\"false\"}"),
        ("scroll_view", "{\"direction\":\"down\",\"ticks\":13}"),
        ("observe", "{\"timeoutMs\":99}") })
    {
        using var doc = JsonDocument.Parse(entry.Item2);
        True(!ToolCatalog.Validate(entry.Item1, doc.RootElement, out _));
    }
    return Task.CompletedTask;
});
await Check("observed action MCP response carries image once and partial metadata", async () =>
{
    await using var fixture = new Fixture(); await fixture.Initialize();
    fixture.Transport.Handler = (r, _) => Task.FromResult(new AgentResponse(r.Id, true,
        new ObservedActionResult(true, true, true, "act", new AgentScreenshot("iVBORw0KGgo=", 10, 20, DateTimeOffset.UtcNow, "phone_stream", 7, 2))));
    await fixture.Server.ProcessLineAsync("""{"jsonrpc":"2.0","id":"act","method":"tools/call","params":{"name":"iphone_act","arguments":{"action":"click","arguments":{}}}}""");
    await fixture.Server.DrainAsync();
    var result = fixture.Last.GetProperty("result");
    Equal("image", result.GetProperty("content")[0].GetProperty("type").GetString());
    True(!result.GetProperty("structuredContent").GetRawText().Contains("pngBase64"));
    Equal(7L, result.GetProperty("structuredContent").GetProperty("screenshot").GetProperty("sequence").GetInt64());
});
await Check("CLI new observed commands require output before dispatch", async () =>
{
    foreach (var args in new[] { new[] { "observe" }, new[] { "navigate", "--destination", "home" }, new[] { "act", "--action", "click", "--arguments", "{}" } })
    {
        var transport = new FakeTransport();
        Equal(2, await IPhoneControl.AgentCli.Program.RunCliAsync(args, transport, new StringReader(""), new StringWriter()));
        Equal(0, transport.Calls.Count);
    }
    var allowed = new FakeTransport();
    Equal(0, await IPhoneControl.AgentCli.Program.RunCliAsync(["navigate", "--destination", "home", "--observe", "false"], allowed, new StringReader(""), new StringWriter()));
    Equal(false, allowed.Calls.Single().Args.GetProperty("observe").GetBoolean());
});

await Check("MCP partial input failure retains outcome and does not replay", async () =>
{
    await using var fixture = new Fixture(); await fixture.Initialize();
    fixture.Transport.Handler = (r, _) => Task.FromResult(new AgentResponse(r.Id, false,
        new ObservedActionResult(false, true, false, "act"), new AgentError("cancelled", "Inspect before retry.")));
    await fixture.Server.ProcessLineAsync("""{"jsonrpc":"2.0","id":"partial","method":"tools/call","params":{"name":"iphone_act","arguments":{"action":"click","arguments":{}}}}""");
    await fixture.Server.DrainAsync();
    var result = fixture.Last.GetProperty("result");
    True(result.GetProperty("isError").GetBoolean());
    using var message = JsonDocument.Parse(result.GetProperty("content")[0].GetProperty("text").GetString()!);
    True(message.RootElement.GetProperty("partial").GetProperty("inputMayHaveOccurred").GetBoolean());
    Equal(1, fixture.Transport.Calls.Count);
});
await Check("CLI refuses existing image destination before input", async () =>
{
    var transport = new FakeTransport();
    var existing = typeof(Fixture).Assembly.Location;
    Equal(1, await IPhoneControl.AgentCli.Program.RunCliAsync(["navigate", "--destination", "home", "--output", existing], transport, new StringReader(""), new StringWriter()));
    Equal(0, transport.Calls.Count);
});
await Check("CLI observation timeout preserves completed input and exits nonzero", async () =>
{
    var transport = new FakeTransport { Handler = (r, _) => Task.FromResult(new AgentResponse(r.Id, true,
        new ObservedActionResult(true, true, false, "navigate", ObservationError: new("observation_timeout", "Observe again; do not replay.")))) };
    var output = new StringWriter();
    var target = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".png");
    Equal(1, await IPhoneControl.AgentCli.Program.RunCliAsync(["navigate", "--destination", "home", "--output", target], transport, new StringReader(""), output));
    using var result = JsonDocument.Parse(output.ToString());
    True(result.RootElement.GetProperty("result").GetProperty("inputCompleted").GetBoolean());
    True(!File.Exists(target)); Equal(1, transport.Calls.Count);
});

await Check("swipe schema publishes bounded relative drag semantics and default observation", () =>
{
    var schema = JsonSerializer.SerializeToElement(ToolCatalog.Schema("swipe_view"));
    var props = schema.GetProperty("properties");
    Equal(1, props.GetProperty("distance").GetProperty("minimum").GetInt32());
    Equal(1024, props.GetProperty("distance").GetProperty("maximum").GetInt32());
    Equal(200, props.GetProperty("distance").GetProperty("default").GetInt32());
    Equal(100, props.GetProperty("durationMs").GetProperty("minimum").GetInt32());
    Equal(2000, props.GetProperty("durationMs").GetProperty("maximum").GetInt32());
    True(props.GetProperty("observe").GetProperty("default").GetBoolean());
    True(ToolCatalog.Description("swipe_view").Contains("CURRENT"));
    foreach (var json in new[] { "{}", "{\"direction\":\"diagonal\"}", "{\"direction\":\"up\",\"distance\":0}", "{\"direction\":\"up\",\"distance\":1025}", "{\"direction\":\"up\",\"durationMs\":2001}", "{\"direction\":\"up\",\"x\":1}", "{\"direction\":\"up\",\"observe\":\"false\"}" })
    {
        using var doc = JsonDocument.Parse(json); True(!ToolCatalog.Validate("swipe_view", doc.RootElement, out _));
    }
    return Task.CompletedTask;
});
await Check("MCP swipe forwards once and malformed swipe never reaches transport", async () =>
{
    await using var fixture = new Fixture(); await fixture.Initialize();
    await fixture.Server.ProcessLineAsync("""{"jsonrpc":"2.0","id":"bad","method":"tools/call","params":{"name":"iphone_swipe_view","arguments":{"direction":"up","distance":1025}}}""");
    True(fixture.Last.GetProperty("result").GetProperty("isError").GetBoolean()); Equal(0, fixture.Transport.Calls.Count);
    await fixture.Server.ProcessLineAsync("""{"jsonrpc":"2.0","id":"swipe","method":"tools/call","params":{"name":"iphone_swipe_view","arguments":{"direction":"up","distance":200,"durationMs":400,"observe":false}}}""");
    await fixture.Server.DrainAsync();
    Equal("swipe_view", fixture.Transport.Calls.Single().Command);
    Equal(200, fixture.Transport.Calls.Single().Args.GetProperty("distance").GetInt32());
});
await Check("CLI swipe requires image destination by default and validates before sending", async () =>
{
    var transport = new FakeTransport();
    Equal(2, await IPhoneControl.AgentCli.Program.RunCliAsync(["swipe_view", "--direction", "up"], transport, new StringReader(""), new StringWriter()));
    Equal(2, await IPhoneControl.AgentCli.Program.RunCliAsync(["swipe_view", "--direction", "up", "--distance", "1025", "--observe", "false"], transport, new StringReader(""), new StringWriter()));
    Equal(0, transport.Calls.Count);
    Equal(0, await IPhoneControl.AgentCli.Program.RunCliAsync(["swipe_view", "--direction", "up", "--distance", "201", "--duration-ms", "100", "--observe", "false"], transport, new StringReader(""), new StringWriter()));
    Equal("swipe_view", transport.Calls.Single().Command);
    Equal(201, transport.Calls.Single().Args.GetProperty("distance").GetInt32());
    Equal(100, transport.Calls.Single().Args.GetProperty("durationMs").GetInt32());
});
await Check("MCP observed swipe returns image separately and preserves partial timeout without replay", async () =>
{
    await using var fixture = new Fixture(); await fixture.Initialize();
    fixture.Transport.Handler = (r, _) => Task.FromResult(new AgentResponse(r.Id, true,
        new ObservedActionResult(true, true, true, "swipe_view", new AgentScreenshot("iVBORw0KGgo=", 10, 20, DateTimeOffset.UtcNow, "phone_stream", 8, 2))));
    const string call = """{"jsonrpc":"2.0","id":"swipe","method":"tools/call","params":{"name":"iphone_swipe_view","arguments":{"direction":"up"}}}""";
    await fixture.Server.ProcessLineAsync(call); await fixture.Server.DrainAsync();
    var result = fixture.Last.GetProperty("result");
    Equal("image", result.GetProperty("content")[0].GetProperty("type").GetString());
    True(!result.GetProperty("structuredContent").GetRawText().Contains("pngBase64"));
    fixture.Transport.Handler = (r, _) => Task.FromResult(new AgentResponse(r.Id, true,
        new ObservedActionResult(true, true, false, "swipe_view", ObservationError: new("timeout", "Do not replay."))));
    await fixture.Server.ProcessLineAsync(call); await fixture.Server.DrainAsync();
    True(fixture.Last.GetProperty("result").GetProperty("structuredContent").GetProperty("inputCompleted").GetBoolean());
    True(!fixture.Last.GetProperty("result").GetProperty("structuredContent").GetProperty("observationCompleted").GetBoolean());
    Equal(2, fixture.Transport.Calls.Count);
});
await Check("capabilities uses emergency pipe and has read-only bounded schema", () =>
{
    Equal(AgentProtocolConstants.PipeName + ".control", PipeAgentTransport.ResolvePipeName("capabilities"));
    var tools = JsonSerializer.SerializeToElement(ToolCatalog.ListTools());
    var capability = tools.EnumerateArray().Single(t => t.GetProperty("name").GetString() == "iphone_capabilities");
    True(capability.GetProperty("annotations").GetProperty("readOnlyHint").GetBoolean());
    using var invalid = JsonDocument.Parse("{\"target\":\"other\"}");
    True(!ToolCatalog.Validate("capabilities", invalid.RootElement, out _));
    return Task.CompletedTask;
});
await Check("type_text validates bounds and supports CLI stdin", async () =>
{
    using var invalid = JsonDocument.Parse("{\"text\":\"ok\",\"observe\":\"false\"}");
    True(!ToolCatalog.Validate("type_text", invalid.RootElement, out _));
    var transport = new FakeTransport();
    Equal(0, await IPhoneControl.AgentCli.Program.RunCliAsync(["type_text", "--stdin", "--observe", "false"], transport, new StringReader("hello"), new StringWriter()));
    Equal("hello", transport.Calls.Single().Args.GetProperty("text").GetString());
});
await Check("MCP preserves timing alongside nested image without duplicate base64", async () =>
{
    await using var fixture = new Fixture(); await fixture.Initialize();
    fixture.Transport.Handler = (r, _) => Task.FromResult(new AgentResponse(r.Id, true,
        new ObservedActionResult(true, true, true, "type_text", new AgentScreenshot("iVBORw0KGgo=", 10, 20, DateTimeOffset.UtcNow)), Timing: new AgentTiming(100, 1, 40, 30, 29)));
    await fixture.Server.ProcessLineAsync("""{"jsonrpc":"2.0","id":"typed","method":"tools/call","params":{"name":"iphone_type_text","arguments":{"text":"a"}}}""");
    await fixture.Server.DrainAsync();
    var result = fixture.Last.GetProperty("result");
    Equal(100d, result.GetProperty("structuredContent").GetProperty("timing").GetProperty("totalMs").GetDouble());
    True(!result.GetProperty("structuredContent").GetRawText().Contains("pngBase64"));
});

Console.WriteLine($"{passed} MCP/CLI checks passed; {failed} failed. Tests used a fake transport and did not access a phone.");
return failed == 0 ? 0 : 1;

async Task Check(string name, Func<Task> run)
{
    try { await run(); passed++; Console.WriteLine("PASS " + name); }
    catch (Exception ex) { failed++; Console.WriteLine("FAIL " + name + ": " + ex.Message); }
}
static void True(bool value) { if (!value) throw new Exception("Assertion failed."); }
static void Equal<T>(T expected, T actual) { if (!EqualityComparer<T>.Default.Equals(expected, actual)) throw new Exception($"Expected {expected}; actual {actual}."); }
static async Task Throws<T>(Func<Task> action) where T : Exception
{
    try { await action(); } catch (T) { return; }
    throw new Exception("Expected " + typeof(T).Name);
}

sealed class FakeTransport : IAgentTransport
{
    public List<AgentRequest> Calls { get; } = [];
    public Func<AgentRequest, CancellationToken, Task<AgentResponse>> Handler { get; set; } = (request, _) => Task.FromResult(new AgentResponse(request.Id, true, new { deliveredToQueue = true }));
    public Task<AgentResponse> SendAsync(AgentRequest request, CancellationToken token) { Calls.Add(request); return Handler(request, token); }
}

sealed class Fixture : IAsyncDisposable
{
    public FakeTransport Transport { get; } = new();
    public List<JsonElement> Outputs { get; } = [];
    public McpServer Server { get; }
    public JsonElement Last => Outputs[^1];
    public Fixture() => Server = new McpServer(Transport, (line, _) => { using var doc = JsonDocument.Parse(line); Outputs.Add(doc.RootElement.Clone()); return Task.CompletedTask; });
    public async Task Initialize(string version = McpServer.ProtocolVersion)
    {
        await Server.ProcessLineAsync("{\"jsonrpc\":\"2.0\",\"id\":\"init\",\"method\":\"initialize\",\"params\":{\"protocolVersion\":\"" + version + "\",\"capabilities\":{},\"clientInfo\":{\"name\":\"test\",\"version\":\"1\"}}}");
        await Server.ProcessLineAsync("""{"jsonrpc":"2.0","method":"notifications/initialized"}""");
    }
    public ValueTask DisposeAsync() => Server.DisposeAsync();
}
