using System.Text.Json;
using System.Text.Json.Serialization;

namespace IPhoneControl.AgentProtocol;

public static class AgentProtocolConstants
{
    public const string PipeName = "iphone-control.agent.v1";
    public const int MaxRequestCharacters = 16_384;
}

public sealed record AgentRequest(string? Id, string Command, JsonElement Args);
public sealed record AgentError(string Code, string Message);
public sealed record AgentResponse(string? Id, bool Ok, object? Result = null, AgentError? Error = null, AgentTiming? Timing = null);
public sealed record AgentScreenshot(string PngBase64, int Width, int Height, DateTimeOffset TimestampUtc, string Kind = "selected_window", long? Sequence = null, long? SourceGeneration = null);

/// <summary>Controller elapsed milliseconds, including cleanup; excludes client transport and visual success.</summary>
public sealed record AgentTiming(double TotalMs, double QueueMs, double InputMs, double ObservationMs, double CleanupMs);

/// <summary>True means release reports were queued, not delivered to or applied by iOS.</summary>
public interface IConfirmedReleaseBackend
{
    Task<bool> TryReleaseAsync();
}

public interface IFreshAgentBackend
{
    void EnsureImageAccess();
    Task<AgentScreenshot> CaptureFreshAsync(int timeoutMs, CancellationToken token);
}

public sealed record ObservedActionResult(bool InputCompleted, bool InputMayHaveOccurred, bool ObservationCompleted, string Command, AgentScreenshot? Screenshot = null, AgentError? ObservationError = null);

/// <summary>Implementations must enforce live UI consent and selected-target checks at the final I/O boundary.</summary>
public interface IAgentBackend
{
    bool AgentEnabled { get; }
    bool InputEnabled { get; }
    long Generation { get; }
    string? SelectedTargetId { get; }
    /// <summary>Return operational state only; do not include device names, addresses, or target IDs.</summary>
    object GetStatus();
    Task SendMouseAsync(byte buttons, int dx, int dy, int wheel);
    Task SendKeyAsync(byte modifier, byte key);
    Task ReleaseAsync();
    Task PauseAsync();
    /// <summary>Must independently enforce the explicit image-sharing checkbox and selected-window consent.</summary>
    Task<AgentScreenshot> CaptureAsync(CancellationToken cancellationToken);
}

/// <summary>A deliberate, user-safe backend error. Do not populate it with raw OS exceptions or device identifiers.</summary>
public sealed class AgentCommandException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}

public static class AgentJson
{
    public static JsonSerializerOptions Options { get; } = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = false,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        MaxDepth = 16
    };

    public static string SerializeRequest(AgentRequest request) => JsonSerializer.Serialize(
        request.Args.ValueKind == JsonValueKind.Undefined ? request with { Args = EmptyArgs() } : request, Options);
    public static AgentRequest DeserializeRequest(string json)
    {
        if (json.Length > AgentProtocolConstants.MaxRequestCharacters) throw new JsonException("Request is too large.");
        return JsonSerializer.Deserialize<AgentRequest>(json, Options) ?? throw new JsonException("Request must be an object.");
    }
    public static string SerializeResponse(AgentResponse response) => JsonSerializer.Serialize(response, Options);
    public static AgentResponse DeserializeResponse(string json) =>
        JsonSerializer.Deserialize<AgentResponse>(json, Options) ?? throw new JsonException("Response must be an object.");
    public static JsonElement EmptyArgs() => JsonSerializer.SerializeToElement(new { }, Options);
}
