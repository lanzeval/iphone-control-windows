using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using IPhoneControl.AgentProtocol;

namespace IPhoneControl.App;

/// <summary>Local same-user IPC. Never binds an HTTP/TCP listener.</summary>
internal sealed class AgentPipeServer : IAsyncDisposable
{
    public const string PipeName = "iphone-control.agent.v1";
    private const int MaxRequestBytes = 64 * 1024;
    private readonly AgentDispatcher dispatcher;
    private readonly string pipeName;
    private readonly bool emergencyOnly;
    private readonly SemaphoreSlim slots = new(7, 7);
    private readonly CancellationTokenSource shutdown = new();
    private readonly List<Task> connections = [];
    private Task? listener;
    public event Action<string>? StatusChanged;

    public AgentPipeServer(AgentDispatcher dispatcher, string? pipeName = null, bool emergencyOnly = false)
    {
        this.dispatcher = dispatcher;
        this.pipeName = pipeName ?? PipeName;
        this.emergencyOnly = emergencyOnly;
    }

    public void Start() => listener ??= Task.Run(ListenAsync);

    private async Task ListenAsync()
    {
        try
        {
            while (!shutdown.IsCancellationRequested)
            {
                await slots.WaitAsync(shutdown.Token);
                NamedPipeServerStream? pipe = null;
                try
                {
                    pipe = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 8,
                        PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly,
                        65536, 65536);
                    await pipe.WaitForConnectionAsync(shutdown.Token);
                }
                catch { pipe?.Dispose(); slots.Release(); throw; }
                var task = HandleAndReleaseAsync(pipe);
                lock (connections)
                {
                    connections.RemoveAll(t => t.IsCompleted);
                    connections.Add(task);
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (IOException) { StatusChanged?.Invoke("Agent connection unavailable. Another controller may own the local pipe."); }
        catch (UnauthorizedAccessException) { StatusChanged?.Invoke("Agent connection is not available to this Windows user."); }
        catch { StatusChanged?.Invoke("Agent connection stopped unexpectedly."); }
    }

    private async Task HandleAndReleaseAsync(NamedPipeServerStream pipe)
    {
        try { await HandleAsync(pipe); }
        finally { slots.Release(); }
    }

    private async Task HandleAsync(NamedPipeServerStream pipe)
    {
        await using (pipe)
        using (var requestLifetime = CancellationTokenSource.CreateLinkedTokenSource(shutdown.Token))
        {
            requestLifetime.CancelAfter(TimeSpan.FromSeconds(75));
            try
            {
                var line = await ReadLineAsync(pipe, requestLifetime.Token);
                if (line is null) return;
                // One request per connection. EOF (client cancellation) or any extra input
                // cancels the action, including a held drag; we never queue another frame.
                using var monitorLifetime = CancellationTokenSource.CreateLinkedTokenSource(shutdown.Token);
                var monitor = MonitorDisconnectAsync(pipe, requestLifetime, monitorLifetime.Token);
                string response;
                try
                {
                    var request = AgentJson.DeserializeRequest(line);
                    var result = emergencyOnly && !new[] { "status", "capabilities", "pause", "release" }.Contains(request.Command, StringComparer.OrdinalIgnoreCase)
                        ? new AgentResponse(request.Id, false, Error: new AgentError("control_only", "This connection accepts status, capabilities, pause and release only."))
                        : await dispatcher.ExecuteAsync(request, requestLifetime.Token);
                    response = AgentJson.SerializeResponse(result);
                }
                catch (JsonException)
                {
                    response = "{\"id\":null,\"ok\":false,\"error\":{\"code\":\"invalid_json\",\"message\":\"Request must be one JSON object.\"}}";
                }
                await monitorLifetime.CancelAsync();
                try { await monitor; } catch (OperationCanceledException) { }
                if (!requestLifetime.IsCancellationRequested)
                {
                    var bytes = Encoding.UTF8.GetBytes(response + "\n");
                    await pipe.WriteAsync(bytes, requestLifetime.Token);
                    await pipe.FlushAsync(requestLifetime.Token);
                }
            }
            catch (OperationCanceledException) { }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            catch { StatusChanged?.Invoke("An invalid agent request was rejected."); }
        }
    }

    private static async Task<string?> ReadLineAsync(Stream stream, CancellationToken token)
    {
        using var buffer = new MemoryStream();
        var one = new byte[1];
        while (await stream.ReadAsync(one, token) != 0)
        {
            if (one[0] == '\n') return new UTF8Encoding(false, true).GetString(buffer.ToArray()).TrimEnd('\r');
            if (buffer.Length >= MaxRequestBytes) throw new IOException("Request size exceeded.");
            buffer.WriteByte(one[0]);
        }
        return null;
    }

    private static async Task MonitorDisconnectAsync(Stream stream, CancellationTokenSource request, CancellationToken token)
    {
        try
        {
            var one = new byte[1];
            await stream.ReadAsync(one, token);
            if (!token.IsCancellationRequested) await request.CancelAsync();
        }
        catch (OperationCanceledException) { }
        catch { if (!token.IsCancellationRequested) await request.CancelAsync(); }
    }

    public async ValueTask DisposeAsync()
    {
        await shutdown.CancelAsync();
        if (listener is not null) await listener;
        Task[] running;
        lock (connections) running = connections.ToArray();
        try { await Task.WhenAll(running).WaitAsync(TimeSpan.FromSeconds(6)); }
        catch { }
        shutdown.Dispose();
    }
}
