using System.IO.Pipes;
using System.Security.Principal;
using System.Text;
using IPhoneControl.AgentProtocol;

namespace IPhoneControl.AgentCli;

public interface IAgentTransport
{
    Task<AgentResponse> SendAsync(AgentRequest request, CancellationToken cancellationToken);
}

public sealed class AgentTransportException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}

/// <summary>One command per connection, to the current user's controller on this machine.</summary>
public sealed class PipeAgentTransport : IAgentTransport
{
    public const int MaxRequestBytes = 64 * 1024;
    public const int MaxResponseBytes = 16 * 1024 * 1024;
    private readonly string pipeName;
    public PipeAgentTransport(string pipeName = AgentProtocolConstants.PipeName) => this.pipeName = pipeName;

    // Readiness and emergency commands must not wait behind long input actions.
    public static string ResolvePipeName(string command, string baseName = AgentProtocolConstants.PipeName) =>
        command is "status" or "capabilities" or "pause" or "release" ? baseName + ".control" : baseName;

    public async Task<AgentResponse> SendAsync(AgentRequest request, CancellationToken cancellationToken)
    {
        using var pipe = new NamedPipeClientStream(".", ResolvePipeName(request.Command, pipeName), PipeDirection.InOut,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly, TokenImpersonationLevel.Identification);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(90));
        try
        {
            using var connect = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token);
            connect.CancelAfter(TimeSpan.FromSeconds(3));
            try { await pipe.ConnectAsync(connect.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                throw new AgentTransportException("controller_unavailable", "Open the controller and enable agent access first.");
            }
            byte[] bytes = Encoding.UTF8.GetBytes(AgentJson.SerializeRequest(request) + "\n");
            if (bytes.Length > MaxRequestBytes) throw new AgentTransportException("request_too_large", "The command exceeds the request size limit.");
            await pipe.WriteAsync(bytes, timeout.Token).ConfigureAwait(false);
            await pipe.FlushAsync(timeout.Token).ConfigureAwait(false);
            var reader = new BoundedUtf8LineReader(pipe, MaxResponseBytes);
            var line = await reader.ReadLineAsync(timeout.Token).ConfigureAwait(false);
            if (line is null) throw new AgentTransportException("controller_disconnected", "The controller closed the connection before replying.");
            AgentResponse response;
            try { response = AgentJson.DeserializeResponse(line); }
            catch (Exception ex) when (ex is System.Text.Json.JsonException or ArgumentException)
            {
                throw new AgentTransportException("invalid_response", "The controller returned an invalid response.");
            }
            if (!string.Equals(response.Id, request.Id, StringComparison.Ordinal))
                throw new AgentTransportException("invalid_response", "The controller response did not match this request.");
            return response;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new AgentTransportException("controller_timeout", "The controller did not finish the command in time.");
        }
        catch (UnauthorizedAccessException)
        {
            throw new AgentTransportException("access_denied", "The controller must run under the same Windows user.");
        }
        catch (InvalidDataException)
        {
            throw new AgentTransportException("invalid_response", "The controller response exceeded the size limit or was not valid UTF-8.");
        }
        catch (IOException)
        {
            throw new AgentTransportException("controller_disconnected", "The controller connection was interrupted.");
        }
    }
}

/// <summary>Newline framed UTF-8 with a byte limit, including before a peer sends its newline.</summary>
public sealed class BoundedUtf8LineReader(Stream stream, int maxBytes)
{
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);
    private readonly byte[] buffer = new byte[4096];
    private int position, available;

    public async Task<string?> ReadLineAsync(CancellationToken cancellationToken = default)
    {
        using var line = new MemoryStream();
        while (true)
        {
            if (position == available)
            {
                available = await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
                position = 0;
                if (available == 0)
                {
                    if (line.Length == 0) return null;
                    return Decode(line);
                }
            }
            var value = buffer[position++];
            if (value == (byte)'\n') return Decode(line);
            if (line.Length >= maxBytes) throw new InvalidDataException("Input frame exceeds the size limit.");
            line.WriteByte(value);
        }
    }

    private static string Decode(MemoryStream line)
    {
        var bytes = line.GetBuffer();
        var count = (int)line.Length;
        if (count > 0 && bytes[count - 1] == (byte)'\r') count--;
        try { return StrictUtf8.GetString(bytes, 0, count); }
        catch (DecoderFallbackException ex) { throw new InvalidDataException("Input frame is not valid UTF-8.", ex); }
    }
}
