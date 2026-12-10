using System.Buffers.Binary;
using System.IO.Compression;
using IPhoneControl.AgentProtocol;
using IPhoneControl.App;

if (args.Contains("--benchmark-observation")) { await ObservationWakeupTests.BenchmarkAsync(); return; }
int passed = 0;
static void Require(bool condition, string message) { if (!condition) throw new Exception(message); }
static void Reject(Action action, string message)
{
    try { action(); } catch (InvalidDataException) { return; }
    throw new Exception(message);
}
static string CaptureError(LivePhoneFrames frames)
{
    try { frames.CaptureScreenshot(); }
    catch (AgentCommandException error) { return error.Code; }
    throw new Exception("Expected a capture error.");
}
async Task Test(string name, Func<Task> test)
{
    await test(); passed++; Console.WriteLine("PASS " + name);
}

await Test("empty storage has no image and returns an actionable capture error", () =>
{
    var frames = new LivePhoneFrames();
    Require(!frames.TryGetSnapshot(out _) && CaptureError(frames) == "capture_unavailable", "Empty storage fabricated an image");
    return Task.CompletedTask;
});
await Test("publish stores controller arrival time and returns a monotonic sequence", () =>
{
    var clock = new TestClock(); var frames = new LivePhoneFrames(clock);
    long first = frames.Publish(Png.Create(2, 3), 2, 3, frames.Generation);
    clock.Advance(TimeSpan.FromMilliseconds(100));
    long second = frames.Publish(Png.Create(3, 2), 3, 2, frames.Generation);
    Require(first == 1 && second == 2 && frames.Sequence == 2, "Sequences are not monotonic");
    Require(frames.TryGetSnapshot(out var snapshot) && snapshot!.Width == 3 && snapshot.Height == 2 && snapshot.TimestampUtc == clock.GetUtcNow(), "Frame metadata or arrival time wrong");
    return Task.CompletedTask;
});
await Test("producer buffer mutation cannot alter a published image", () =>
{
    var frames = new LivePhoneFrames(); byte[] original = Png.Create(2, 2); byte[] expected = (byte[])original.Clone();
    frames.Publish(original, 2, 2); Array.Fill(original, (byte)0);
    Require(frames.TryGetSnapshot(out var snapshot) && snapshot!.PngBytes.SequenceEqual(expected), "Stored bytes alias the producer");
    return Task.CompletedTask;
});
await Test("each renderer receives an independent image copy", () =>
{
    var frames = new LivePhoneFrames(); var expected = Png.Create(2, 2); frames.Publish(expected, 2, 2);
    Require(frames.TryGetSnapshot(out var first), "First snapshot unavailable");
    first!.PngBytes[0] = 0;
    Require(frames.TryGetSnapshot(out var second) && second!.PngBytes.SequenceEqual(expected), "Renderer mutation reached another snapshot");
    Require(Convert.FromBase64String(frames.CaptureScreenshot().PngBase64).SequenceEqual(expected), "Renderer mutation reached agent image");
    return Task.CompletedTask;
});
await Test("agent image kind and timestamp identify the original phone frame", () =>
{
    var clock = new TestClock(); var frames = new LivePhoneFrames(clock); var arrival = clock.GetUtcNow();
    frames.Publish(Png.Create(1, 1), 1, 1); clock.Advance(TimeSpan.FromSeconds(2));
    var image = frames.CaptureScreenshot();
    Require(image.Kind == "phone_stream" && image.TimestampUtc == arrival && image.Width == 1 && image.Height == 1, "Capture relabeled the timestamp or source kind");
    return Task.CompletedTask;
});
await Test("freshness uses monotonic time across wall-clock adjustments", () =>
{
    var clock = new TestClock(); var frames = new LivePhoneFrames(clock); frames.Publish(Png.Create(1, 1), 1, 1);
    clock.MoveWallClock(TimeSpan.FromDays(30));
    Require(frames.TryGetSnapshot(out _), "Forward wall-clock change made a fresh frame stale");
    clock.MoveWallClock(TimeSpan.FromDays(-90)); clock.AdvanceMonotonic(TimeSpan.FromSeconds(4));
    Require(!frames.TryGetSnapshot(out _) && CaptureError(frames) == "frame_stale", "Backward wall clock kept an old frame fresh");
    return Task.CompletedTask;
});
await Test("three-second boundary is fresh and the next tick is stale", () =>
{
    var clock = new TestClock(); var frames = new LivePhoneFrames(clock); frames.Publish(Png.Create(1, 1), 1, 1);
    clock.Advance(TimeSpan.FromSeconds(3)); Require(frames.TryGetSnapshot(out var fresh) && fresh!.Age == TimeSpan.FromSeconds(3), "Boundary should be fresh");
    clock.Advance(TimeSpan.FromTicks(1)); Require(!frames.TryGetSnapshot(out _) && CaptureError(frames) == "frame_stale", "Expired frame remained available");
    return Task.CompletedTask;
});
await Test("disconnect clears current data and invalidates the previous session", () =>
{
    var frames = new LivePhoneFrames(); long oldGeneration = frames.Generation; frames.Publish(Png.Create(1, 1), 1, 1, oldGeneration);
    frames.TryGetSnapshot(out var previous); frames.Clear();
    Require(frames.Generation == oldGeneration + 1 && !frames.TryGetSnapshot(out _) && CaptureError(frames) == "capture_unavailable", "Disconnect retained live image");
    Require(previous!.PngBytes[0] == 137, "Disconnect mutated a caller-owned snapshot");
    bool rejected = false;
    try { frames.Publish(Png.Create(1, 1), 1, 1, oldGeneration); } catch (InvalidOperationException) { rejected = true; }
    Require(rejected && !frames.TryGetSnapshot(out _), "Late prior-session frame resurrected the disconnected image");
    frames.Publish(Png.Create(2, 1), 2, 1, frames.Generation);
    Require(frames.TryGetSnapshot(out var current) && current!.Generation == frames.Generation && current.Width == 2, "New session could not publish");
    return Task.CompletedTask;
});
await Test("invalid PNG signature is rejected without replacing the last valid frame", () =>
{
    var frames = new LivePhoneFrames(); frames.Publish(Png.Create(1, 1), 1, 1); long before = frames.Sequence;
    byte[] bad = Png.Create(2, 2); bad[0] = 0;
    Reject(() => frames.Publish(bad, 2, 2), "Invalid signature accepted");
    Require(frames.Sequence == before && frames.TryGetSnapshot(out var snapshot) && snapshot!.Width == 1, "Rejected frame replaced valid data");
    return Task.CompletedTask;
});
await Test("declared dimensions must match IHDR", () =>
{
    var frames = new LivePhoneFrames();
    Reject(() => frames.Publish(Png.Create(2, 3), 3, 2), "Mismatched dimensions accepted");
    return Task.CompletedTask;
});
await Test("image byte dimension and pixel-count caps are enforced", () =>
{
    var frames = new LivePhoneFrames();
    Reject(() => frames.Publish(new byte[LivePhoneFrames.MaximumPngBytes + 1], 1, 1), "Oversized bytes accepted");
    Reject(() => frames.Publish(Png.Create(1, 1), 4097, 1), "Oversized width accepted");
    Reject(() => frames.Publish(Png.Create(1, 1), 4096, 4096), "Oversized pixel count accepted");
    Reject(() => frames.Publish(Png.Create(1, 1), 0, 1), "Zero dimensions accepted");
    frames.Publish(Png.Create(4096, 1), 4096, 1);
    Require(frames.TryGetSnapshot(out var edge) && edge!.Width == 4096, "Valid maximum dimension rejected");
    return Task.CompletedTask;
});
await Test("truncated damaged and trailing PNG chunks are rejected", () =>
{
    var frames = new LivePhoneFrames(); var valid = Png.Create(2, 2);
    Reject(() => frames.Publish(valid[..^1], 2, 2), "Truncated PNG accepted");
    byte[] damaged = (byte[])valid.Clone(); damaged[damaged.Length - 5] ^= 0x40;
    Reject(() => frames.Publish(damaged, 2, 2), "CRC damage accepted");
    Reject(() => frames.Publish([.. valid, 0], 2, 2), "Trailing bytes accepted");
    return Task.CompletedTask;
});
await Test("malformed IHDR and oversized chunk declarations fail closed", () =>
{
    var frames = new LivePhoneFrames(); var badHeader = Png.Create(2, 2);
    badHeader[24] = 7; Png.RepairHeaderCrc(badHeader);
    Reject(() => frames.Publish(badHeader, 2, 2), "Illegal PNG bit depth accepted");
    var badLength = Png.Create(2, 2); BinaryPrimitives.WriteUInt32BigEndian(badLength.AsSpan(8, 4), uint.MaxValue);
    Reject(() => frames.Publish(badLength, 2, 2), "Oversized chunk length accepted");
    return Task.CompletedTask;
});
await Test("concurrent producers and renderers never observe torn or aliased frames", async () =>
{
    var frames = new LivePhoneFrames(); var first = Png.Create(2, 3); var second = Png.Create(3, 2);
    frames.Publish(first, 2, 3);
    var producer = Task.Run(() => { for (int i = 0; i < 500; i++) { if ((i & 1) == 0) frames.Publish(first, 2, 3); else frames.Publish(second, 3, 2); } });
    var readers = Enumerable.Range(0, 4).Select(_ => Task.Run(() =>
    {
        long previous = 0;
        for (int i = 0; i < 500; i++)
        {
            Require(frames.TryGetSnapshot(out var snapshot), "Fresh concurrent frame unavailable");
            Require(snapshot!.Sequence >= previous, "Reader observed a sequence regression"); previous = snapshot.Sequence;
            Require(snapshot.PngBytes.SequenceEqual(snapshot.Width == 2 ? first : second), "Frame metadata and image bytes tore");
            snapshot.PngBytes[0] = 0;
        }
    })).ToArray();
    await Task.WhenAll(readers.Append(producer));
    Require(frames.Sequence == 501 && frames.CaptureScreenshot().PngBase64.Length > 0, "Concurrent publishing lost frames or leaked mutation");
});
await Test("a disconnected transport cannot publish more frames using its old token", async () =>
{
    var frames = new LivePhoneFrames(); var png = Png.Create(1, 1); long session = frames.Generation;
    var firstPublished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var continueOldSession = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var oldProducer = Task.Run(async () =>
    {
        frames.Publish(png, 1, 1, session); firstPublished.SetResult(); await continueOldSession.Task;
        int rejects = 0;
        for (int i = 0; i < 100; i++)
            try { frames.Publish(png, 1, 1, session); } catch (InvalidOperationException) { rejects++; }
        return rejects;
    });
    await firstPublished.Task; frames.Clear(); continueOldSession.SetResult();
    Require(await oldProducer == 100 && !frames.TryGetSnapshot(out _), "Old transport resumed after disconnect");
});
passed += await PhoneStreamPacketTests.RunAsync();
passed += await JpegPreviewTests.RunAsync();
passed += UserDataPathTests.Run();
await Test("fresh observation waits past the cached frame and preserves sequence and timestamp", async () =>
{
    var clock = new TestClock(); var frames = new LivePhoneFrames(clock);
    frames.Publish(Png.Create(2, 2), 2, 2);
    var pending = frames.CaptureNextScreenshotAsync(1000, CancellationToken.None);
    Require(!pending.IsCompleted, "Cached image was returned as a new observation");
    clock.Advance(TimeSpan.FromMilliseconds(40));
    frames.Publish(Png.Create(3, 2), 3, 2);
    var result = await pending;
    Require(result.Sequence == 2 && result.SourceGeneration == frames.Generation && result.Width == 3 && result.TimestampUtc == clock.GetUtcNow(), "New frame identity or timestamp was lost");
});
await Test("observation times out without returning a still-fresh cached image", async () =>
{
    var frames = new LivePhoneFrames(); frames.Publish(Png.Create(2, 2), 2, 2);
    try { await frames.CaptureNextScreenshotAsync(100, CancellationToken.None); throw new Exception("Old frame returned"); }
    catch (AgentCommandException ex) { Require(ex.Code == "observation_timeout", "Wrong timeout error"); }
});
await Test("observation rejects replacement sessions rather than capturing another source", async () =>
{
    var frames = new LivePhoneFrames(); frames.Publish(Png.Create(2, 2), 2, 2);
    var pending = frames.CaptureNextScreenshotAsync(1000, CancellationToken.None);
    frames.Clear(); frames.Publish(Png.Create(3, 2), 3, 2);
    try { await pending; throw new Exception("Replacement frame disclosed"); }
    catch (AgentCommandException ex) { Require(ex.Code == "state_changed", "Wrong generation error"); }
});
await Test("observation honors cancellation and bounds its timeout", async () =>
{
    var frames = new LivePhoneFrames(); using var cancellation = new CancellationTokenSource();
    var pending = frames.CaptureNextScreenshotAsync(1000, cancellation.Token); cancellation.Cancel();
    try { await pending; throw new Exception("Cancellation ignored"); } catch (OperationCanceledException) { }
    foreach (int timeout in new[] { 0, 99, 10001 })
    {
        try { await frames.CaptureNextScreenshotAsync(timeout, CancellationToken.None); throw new Exception("Invalid timeout accepted"); }
        catch (ArgumentOutOfRangeException) { }
    }
});
await Test("observation deadline also bounds a selected-window style async capture", async () =>
{
    bool cancelled = false;
    try
    {
        await FreshObservation.CaptureAsync(async token =>
        {
            try { await Task.Delay(Timeout.Infinite, token); }
            catch (OperationCanceledException) { cancelled = true; throw; }
            throw new Exception("Unexpected capture completion");
        }, 100, CancellationToken.None);
        throw new Exception("Observation exceeded deadline without error");
    }
    catch (AgentCommandException ex) { Require(ex.Code == "observation_timeout", "Wrong deadline error"); }
    await Task.Delay(20);
    Require(cancelled, "Underlying capture was not cancelled");
});
await Test("observation does not return a converted image after caller cancellation", async () =>
{
    using var cancellation = new CancellationTokenSource();
    try
    {
        await FreshObservation.CaptureAsync(token =>
        {
            cancellation.Cancel();
            return Task.FromResult(new AgentScreenshot("unused", 2, 2, DateTimeOffset.UtcNow));
        }, 1000, cancellation.Token);
        throw new Exception("Cancelled image returned");
    }
    catch (OperationCanceledException) { }
});
await Test("observation forwards successful images without relabeling timestamps", async () =>
{
    var original = new AgentScreenshot("unchanged", 2, 2, DateTimeOffset.UnixEpoch);
    var result = await FreshObservation.CaptureAsync(_ => Task.FromResult(original), 1000, CancellationToken.None);
    Require(ReferenceEquals(original, result), "Observation altered original image metadata");
});
passed += await ObservationWakeupTests.RunAsync();
Console.WriteLine($"All {passed} live-frame, stream-protocol and private-path checks passed. No phone, network, window capture or real user data was accessed.");

sealed class TestClock : TimeProvider
{
    private long timestamp;
    private DateTimeOffset utc = new(2026, 11, 6, 12, 0, 0, TimeSpan.Zero);
    public override long TimestampFrequency => TimeSpan.TicksPerSecond;
    public override long GetTimestamp() => timestamp;
    public override DateTimeOffset GetUtcNow() => utc;
    public void Advance(TimeSpan delta) { timestamp += delta.Ticks; utc += delta; }
    public void AdvanceMonotonic(TimeSpan delta) => timestamp += delta.Ticks;
    public void MoveWallClock(TimeSpan delta) => utc += delta;
}

static class Png
{
    internal static byte[] Create(int width, int height)
    {
        using var result = new MemoryStream();
        result.Write(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 });
        byte[] header = new byte[13];
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(0, 4), (uint)width);
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(4, 4), (uint)height);
        header[8] = 8; header[9] = 6;
        Chunk(result, "IHDR", header);
        using var compressed = new MemoryStream();
        using (var zlib = new ZLibStream(compressed, CompressionLevel.Fastest, leaveOpen: true))
        {
            byte[] row = new byte[width * 4 + 1];
            for (int x = 1; x < row.Length; x += 4) { row[x] = 30; row[x + 1] = 70; row[x + 2] = 120; row[x + 3] = 255; }
            for (int y = 0; y < height; y++) zlib.Write(row);
        }
        Chunk(result, "IDAT", compressed.ToArray()); Chunk(result, "IEND", []);
        return result.ToArray();
    }
    internal static void RepairHeaderCrc(byte[] png) => BinaryPrimitives.WriteUInt32BigEndian(png.AsSpan(29, 4), SlowCrc(png.AsSpan(12, 17)));
    private static void Chunk(Stream stream, string name, byte[] content)
    {
        byte[] number = new byte[4]; BinaryPrimitives.WriteUInt32BigEndian(number, (uint)content.Length); stream.Write(number);
        byte[] type = System.Text.Encoding.ASCII.GetBytes(name); stream.Write(type); stream.Write(content);
        byte[] combined = [.. type, .. content]; BinaryPrimitives.WriteUInt32BigEndian(number, SlowCrc(combined)); stream.Write(number);
    }
    // Independent bitwise implementation checks production's table-based CRC calculation.
    private static uint SlowCrc(ReadOnlySpan<byte> bytes)
    {
        uint crc = uint.MaxValue;
        foreach (byte b in bytes)
        {
            crc ^= b;
            for (int i = 0; i < 8; i++) crc = (crc & 1) == 1 ? (crc >> 1) ^ 0xEDB88320u : crc >> 1;
        }
        return crc ^ uint.MaxValue;
    }
}


