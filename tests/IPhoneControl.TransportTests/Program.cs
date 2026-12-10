using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using IPhoneControl.AgentProtocol;
using IPhoneControl.App;

// Windows ConnectAsync occupies workers while connecting. This test hosts twelve
// concurrent clients and both servers in one process, so reserve enough workers
// for server continuations even on small CI runners.
ThreadPool.GetMinThreads(out var workerThreads, out var completionThreads);
ThreadPool.SetMinThreads(Math.Max(workerThreads, 32), completionThreads);

var name = "iphone-control-test-" + Guid.NewGuid().ToString("N");
var backend = new TestBackend();
using var dispatcher = new AgentDispatcher(backend);
await using var server = new AgentPipeServer(dispatcher, name);
await using var controlServer = new AgentPipeServer(dispatcher, name + ".control", emergencyOnly: true);
server.Start();
controlServer.Start();
var passed = 0;
void Check(bool value, string title) { if (!value) throw new Exception(title); passed++; Console.WriteLine("PASS " + title); }
async Task<NamedPipeClientStream> Connect(string? pipeName = null)
{
    var pipe = new NamedPipeClientStream(".", pipeName ?? name, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
    await pipe.ConnectAsync(3000);
    return pipe;
}
async Task<AgentResponse> SendRaw(string line, string? pipeName = null)
{
    await using var pipe = await Connect(pipeName);
    await pipe.WriteAsync(Encoding.UTF8.GetBytes(line + "\n"));
    await pipe.FlushAsync();
    using var reader = new StreamReader(pipe, Encoding.UTF8, false, 4096, true);
    var response = await reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(5));
    return AgentJson.DeserializeResponse(response ?? throw new Exception("No response."));
}
string Request(string command, object? args = null) => AgentJson.SerializeRequest(new("test", command, JsonSerializer.SerializeToElement(args ?? new { })));

var response = await SendRaw(Request("status"));
Check(response.Ok && response.Id == "test", "Local pipe round-trips a framed JSON status response");
response = await SendRaw("{broken");
Check(!response.Ok && response.Error?.Code == "invalid_json", "Malformed JSON is rejected without crashing the server");
backend.AgentEnabled = false;
response = await SendRaw(Request("capabilities"), name + ".control");
Check(response.Ok && backend.MouseCalls == 0 && !backend.AgentEnabled, "Read-only capabilities work on control pipe without enabling agent access");
response = await SendRaw(Request("move", new { dx = 3, dy = 4 }));
Check(!response.Ok && backend.MouseCalls == 0, "Disabled agent mode cannot dispatch input over the real pipe");
backend.AgentEnabled = true;
response = await SendRaw(Request("move", new { dx = 3, dy = 4 }));
Check(response.Ok && backend.MouseCalls == 1, "Enabled scoped input reaches the fake backend exactly once");

await using (var oversized = await Connect())
{
    try { await oversized.WriteAsync(Encoding.UTF8.GetBytes(new string('x', 65537) + "\n")); }
    catch (IOException) { }
}
response = await SendRaw(Request("status"));
Check(response.Ok, "Oversized frames do not take down subsequent connections");

backend.Started = new(TaskCreationOptions.RunContinuationsAsynchronously);
int before = backend.MouseCalls;
await using (var disconnect = await Connect())
{
    await disconnect.WriteAsync(Encoding.UTF8.GetBytes(Request("drag", new { dx = 20, dy = 20, durationMs = 3000 }) + "\n"));
    await disconnect.FlushAsync();
    await backend.Started.Task.WaitAsync(TimeSpan.FromSeconds(3));
}
await Task.Delay(150);
int stopped = backend.MouseCalls;
await Task.Delay(200);
Check(stopped == backend.MouseCalls && backend.Releases > 0 && stopped - before < 10, "Disconnect cancels a held drag and releases input");

var simultaneous = await Task.WhenAll(Enumerable.Range(0, 12).Select(_ => SendRaw(Request("status"))));
Check(simultaneous.All(r => r.Ok), "Concurrent clients leave the listener available");
var idle = new List<NamedPipeClientStream>();
try
{
    for (var i = 0; i < 7; i++) idle.Add(await Connect());
    var timer = System.Diagnostics.Stopwatch.StartNew();
    response = await SendRaw(Request("pause"), name + ".control");
    Check(response.Ok && !backend.InputEnabled && timer.Elapsed < TimeSpan.FromSeconds(3), "Emergency pause remains reachable when the input pipe is saturated");
    response = await SendRaw(Request("move", new { dx = 1, dy = 1 }), name + ".control");
    Check(!response.Ok && response.Error?.Code == "control_only", "Emergency channel never accepts input commands");
}
finally { foreach (var pipe in idle) await pipe.DisposeAsync(); }
Console.WriteLine($"All {passed} real named-pipe checks passed with a fake backend; no phone input was sent.");

sealed class TestBackend : IAgentBackend
{
    public bool AgentEnabled { get; set; } = true;
    public bool InputEnabled { get; private set; } = true;
    public long Generation => 1;
    public string? SelectedTargetId => "test-target";
    public int MouseCalls;
    public int Releases;
    public TaskCompletionSource<bool> Started = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public object GetStatus() => new { inputEnabled = InputEnabled };
    public Task SendMouseAsync(byte buttons, int dx, int dy, int wheel) { Interlocked.Increment(ref MouseCalls); Started.TrySetResult(true); return Task.CompletedTask; }
    public Task SendKeyAsync(byte modifier, byte key) => Task.CompletedTask;
    public Task ReleaseAsync() { Interlocked.Increment(ref Releases); return Task.CompletedTask; }
    public Task PauseAsync() { InputEnabled = false; return Task.CompletedTask; }
    public Task<AgentScreenshot> CaptureAsync(CancellationToken cancellationToken) => throw new InvalidOperationException();
}
