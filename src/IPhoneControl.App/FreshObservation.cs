using IPhoneControl.AgentProtocol;

namespace IPhoneControl.App;

/// <summary>One deadline for both phone-stream and selected-window observations.</summary>
internal static class FreshObservation
{
    public static async Task<AgentScreenshot> CaptureAsync(
        Func<CancellationToken, Task<AgentScreenshot>> capture, int timeoutMs, CancellationToken cancellationToken)
    {
        if (timeoutMs is < 100 or > 10000) throw new ArgumentOutOfRangeException(nameof(timeoutMs));
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(timeoutMs);
        try
        {
            deadline.Token.ThrowIfCancellationRequested();
            var result = await capture(deadline.Token).WaitAsync(deadline.Token).ConfigureAwait(false);
            deadline.Token.ThrowIfCancellationRequested();
            return result;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new AgentCommandException("observation_timeout", "No new image arrived before the observation deadline. Input may already have occurred; inspect before repeating it.");
        }
    }
}
