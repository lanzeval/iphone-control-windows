using System.Diagnostics;
using IPhoneControl.AgentProtocol;
using IPhoneControl.App;

internal static class ObservationWakeupTests
{
    internal static async Task<int> RunAsync()
    {
        int passed = 0;
        async Task Check(string name, Func<Task> test)
        {
            await test(); passed++; Console.WriteLine("PASS " + name);
        }
        await Check("one publication wakes all simultaneous observations with original identity", async () =>
        {
            var clock = new TestClock(); var frames = new LivePhoneFrames(clock);
            var pending = Enumerable.Range(0, 64).Select(_ => frames.CaptureNextScreenshotAsync(1000, CancellationToken.None)).ToArray();
            clock.Advance(TimeSpan.FromMilliseconds(40));
            frames.Publish(Png.Create(2, 2), 2, 2);
            foreach (var image in await Task.WhenAll(pending))
                Require(image.Sequence == 1 && image.SourceGeneration == 0 && image.TimestampUtc == clock.GetUtcNow(), "Observer lost frame identity");
        });
        await Check("successive observers never reuse a consumed notification", async () =>
        {
            var frames = new LivePhoneFrames(); byte[] png = Png.Create(2, 2);
            for (int i = 1; i <= 300; i++)
            {
                var pending = frames.CaptureNextScreenshotAsync(1000, CancellationToken.None);
                Require(!pending.IsCompleted, "Cached frame completed new observer");
                frames.Publish(png, 2, 2);
                Require((await pending).Sequence == i, "Lost publish or reused sequence");
            }
        });
        await Check("clear wakes observers and replacement sessions remain isolated", async () =>
        {
            var frames = new LivePhoneFrames();
            for (int i = 0; i < 100; i++)
            {
                long generation = frames.Generation;
                var pending = frames.CaptureNextScreenshotAsync(1000, CancellationToken.None);
                if ((i & 1) == 0) frames.Clear(); else Require(frames.Clear(generation), "Current clear rejected");
                frames.Publish(Png.Create(1, 1), 1, 1, frames.Generation);
                await ExpectCode(pending, "state_changed");
            }
        });
        await Check("obsolete clears and rejected publications do not complete observations", async () =>
        {
            var frames = new LivePhoneFrames(); frames.Clear();
            var pending = frames.CaptureNextScreenshotAsync(1000, CancellationToken.None);
            Require(!frames.Clear(0), "Obsolete receiver cleared session");
            try { frames.Publish(Png.Create(1, 1), 1, 1, 0); throw new Exception("Obsolete publish accepted"); }
            catch (InvalidOperationException) { }
            Require(!pending.IsCompleted, "Rejected mutation completed observation");
            frames.Publish(Png.Create(1, 1), 1, 1, frames.Generation);
            Require((await pending).SourceGeneration == 1, "Wrong generation captured");
        });
        await Check("cancelling one observer leaves shared notification usable", async () =>
        {
            var frames = new LivePhoneFrames(); using var cancel = new CancellationTokenSource();
            var cancelled = frames.CaptureNextScreenshotAsync(1000, cancel.Token);
            var survivor = frames.CaptureNextScreenshotAsync(1000, CancellationToken.None);
            cancel.Cancel();
            try { await cancelled; throw new Exception("Cancellation ignored"); } catch (OperationCanceledException) { }
            frames.Publish(Png.Create(1, 1), 1, 1);
            Require((await survivor).Sequence == 1, "Cancellation poisoned shared signal");
        });
        await Check("timed-out observers leave the next observation usable", async () =>
        {
            var frames = new LivePhoneFrames();
            await ExpectCode(frames.CaptureNextScreenshotAsync(100, CancellationToken.None), "observation_timeout");
            var pending = frames.CaptureNextScreenshotAsync(1000, CancellationToken.None);
            frames.Publish(Png.Create(1, 1), 1, 1);
            Require((await pending).Sequence == 1, "Timeout poisoned next observation");
        });
        await Check("concurrent publications cannot lose the observation wakeup", async () =>
        {
            var frames = new LivePhoneFrames(); byte[] png = Png.Create(1, 1);
            for (int i = 0; i < 100; i++)
            {
                var pending = frames.CaptureNextScreenshotAsync(1000, CancellationToken.None);
                long before = frames.Sequence;
                await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Task.Run(() => frames.Publish(png, 1, 1))));
                Require((await pending).Sequence > before, "Concurrent publications lost wakeup");
            }
        });
        await Check("switching to human JPEG wakes and rejects pending agent observations", async () =>
        {
            var frames = new LivePhoneFrames();
            var pending = frames.CaptureNextScreenshotAsync(1000, CancellationToken.None);
            byte[] jpeg = JpegPreviewTests.Fixture();
            var dimensions = LivePhoneFrames.ReadJpegDimensions(jpeg);
            frames.PublishJpeg(jpeg, dimensions.Width, dimensions.Height);
            await ExpectCode(pending, "capture_unavailable");
        });
        return passed;
    }
    private static void Require(bool condition, string message) { if (!condition) throw new Exception(message); }
    private static async Task ExpectCode(Task<AgentScreenshot> task, string code)
    {
        try { await task; throw new Exception("Expected " + code); }
        catch (AgentCommandException error) { Require(error.Code == code, "Wrong error: " + error.Code); }
    }
    internal static async Task BenchmarkAsync()
    {
        const int warmup = 20, samples = 200;
        var frames = new LivePhoneFrames();
        byte[] png = Png.Create(32, 32);
        var latencies = new List<double>();
        for (int i = -warmup; i < samples; i++)
        {
            var pending = frames.CaptureNextScreenshotAsync(1000, CancellationToken.None);
            // Vary producer arrival relative to the old 20ms polling interval.
            await Task.Delay(1 + ((i + warmup) % 13));
            long start = Stopwatch.GetTimestamp();
            frames.Publish(png, 32, 32);
            var image = await pending;
            double elapsed = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            if (image.Sequence != frames.Sequence) throw new Exception("Benchmark returned an old frame");
            if (i >= 0) latencies.Add(elapsed);
        }
        latencies.Sort();
        Console.WriteLine($"Offline observation publish-to-result: n={samples}, PNG=32x32/{png.Length} bytes, p50={latencies[samples / 2]:F3}ms p95={latencies[(int)(samples * .95) - 1]:F3}ms p99={latencies[(int)(samples * .99) - 1]:F3}ms max={latencies[^1]:F3}ms mean={latencies.Average():F3}ms");
        Console.WriteLine("Includes validation, byte ownership, base64 conversion and scheduling. Synthetic frames only; no device, app, IPC, networking or UI access.");
    }
}
