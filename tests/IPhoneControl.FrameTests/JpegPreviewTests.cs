using System.Buffers.Binary;
using IPhoneControl.AgentProtocol;
using IPhoneControl.App;

internal static class JpegPreviewTests
{
    // Two generated 2x3 solid-color fixtures, encoded by Pillow as baseline and
    // progressive JPEG. They contain no phone or desktop image content.
    private const string Baseline = "/9j/4AAQSkZJRgABAQAAAQABAAD/2wBDAAYEBQYFBAYGBQYHBwYIChAKCgkJChQODwwQFxQYGBcUFhYaHSUfGhsjHBYWICwgIyYnKSopGR8tMC0oMCUoKSj/2wBDAQcHBwoIChMKChMoGhYaKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCj/wAARCAADAAIDASIAAhEBAxEB/8QAHwAAAQUBAQEBAQEAAAAAAAAAAAECAwQFBgcICQoL/8QAtRAAAgEDAwIEAwUFBAQAAAF9AQIDAAQRBRIhMUEGE1FhByJxFDKBkaEII0KxwRVS0fAkM2JyggkKFhcYGRolJicoKSo0NTY3ODk6Q0RFRkdISUpTVFVWV1hZWmNkZWZnaGlqc3R1dnd4eXqDhIWGh4iJipKTlJWWl5iZmqKjpKWmp6ipqrKztLW2t7i5usLDxMXGx8jJytLT1NXW19jZ2uHi4+Tl5ufo6erx8vP09fb3+Pn6/8QAHwEAAwEBAQEBAQEBAQAAAAAAAAECAwQFBgcICQoL/8QAtREAAgECBAQDBAcFBAQAAQJ3AAECAxEEBSExBhJBUQdhcRMiMoEIFEKRobHBCSMzUvAVYnLRChYkNOEl8RcYGRomJygpKjU2Nzg5OkNERUZHSElKU1RVVldYWVpjZGVmZ2hpanN0dXZ3eHl6goOEhYaHiImKkpOUlZaXmJmaoqOkpaanqKmqsrO0tba3uLm6wsPExcbHyMnK0tPU1dbX2Nna4uPk5ebn6Onq8vP09fb3+Pn6/9oADAMBAAIRAxEAPwDyqiiivpTxD//Z";
    private const string Progressive = "/9j/4AAQSkZJRgABAQAAAQABAAD/2wBDAAYEBQYFBAYGBQYHBwYIChAKCgkJChQODwwQFxQYGBcUFhYaHSUfGhsjHBYWICwgIyYnKSopGR8tMC0oMCUoKSj/2wBDAQcHBwoIChMKChMoGhYaKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCj/wgARCAADAAIDASIAAhEBAxEB/8QAFQABAQAAAAAAAAAAAAAAAAAAAAb/xAAVAQEBAAAAAAAAAAAAAAAAAAAEBf/aAAwDAQACEAMQAAABlBSD/8QAFBABAAAAAAAAAAAAAAAAAAAAAP/aAAgBAQABBQJ//8QAFBEBAAAAAAAAAAAAAAAAAAAAAP/aAAgBAwEBPwF//8QAFBEBAAAAAAAAAAAAAAAAAAAAAP/aAAgBAgEBPwF//8QAFBABAAAAAAAAAAAAAAAAAAAAAP/aAAgBAQAGPwJ//8QAFBABAAAAAAAAAAAAAAAAAAAAAP/aAAgBAQABPyF//9oADAMBAAIAAwAAABD/AP/EABQRAQAAAAAAAAAAAAAAAAAAAAD/2gAIAQMBAT8Qf//EABQRAQAAAAAAAAAAAAAAAAAAAAD/2gAIAQIBAT8Qf//EABQQAQAAAAAAAAAAAAAAAAAAAAD/2gAIAQEAAT8Qf//Z";
    internal static byte[] Fixture() => Convert.FromBase64String(Baseline);

    public static async Task<int> RunAsync()
    {
        int passed = 0;
        async Task Test(string name, Func<Task> action)
        {
            await action(); passed++; Console.WriteLine("PASS " + name);
        }
        await Test("baseline and progressive JPEGs retain exact bytes and SOF dimensions", () =>
        {
            foreach (var encoded in new[] { Baseline, Progressive })
            {
                var frames = new LivePhoneFrames(); var jpeg = Convert.FromBase64String(encoded);
                frames.PublishJpeg(jpeg, 2, 3, frames.Generation);
                Require(frames.TryGetSnapshot(out var frame) && frame is { Width: 2, Height: 3, Encoding: PhoneFrameEncoding.Jpeg, IsFresh: true } && frame.ImageBytes.SequenceEqual(jpeg), "Valid JPEG was changed or mislabeled");
            }
            return Task.CompletedTask;
        });
        await Test("JPEG copying prevents producer and renderer mutation", () =>
        {
            var frames = new LivePhoneFrames(); var jpeg = Fixture(); var original = (byte[])jpeg.Clone(); frames.PublishJpeg(jpeg, 2, 3);
            Array.Fill(jpeg, (byte)0); Require(frames.TryGetSnapshot(out var frame), "JPEG unavailable");
            frame!.ImageBytes[0] = 0;
            Require(frames.TryGetSnapshot(out var second) && second!.ImageBytes.SequenceEqual(original), "JPEG buffer ownership leaked");
            Reject<InvalidOperationException>(() => _ = second!.PngBytes);
            return Task.CompletedTask;
        });
        await Test("idle preview opt-in preserves JPEG age and cannot bypass PNG freshness", () =>
        {
            var clock = new TestClock(); var frames = new LivePhoneFrames(clock); var arrival = clock.GetUtcNow();
            frames.PublishJpeg(Fixture(), 2, 3); clock.Advance(TimeSpan.FromMinutes(5));
            Require(!frames.TryGetSnapshot(out _), "Default preview returned a stale JPEG");
            Require(frames.TryGetSnapshot(out var idle, allowStaleJpeg: true) && idle is { IsFresh: false } && idle.Age == TimeSpan.FromMinutes(5) && idle.TimestampUtc == arrival, "Idle preview invented a fresh timestamp");
            frames.Publish(Png.Create(2, 3), 2, 3); clock.Advance(TimeSpan.FromSeconds(4));
            Require(!frames.TryGetSnapshot(out _, allowStaleJpeg: true), "JPEG opt-in bypassed agent PNG freshness");
            return Task.CompletedTask;
        });
        await Test("preview metadata applies freshness without allocating image copies", () =>
        {
            var clock = new TestClock(); var frames = new LivePhoneFrames(clock); frames.PublishJpeg(Fixture(), 2, 3);
            for (int i = 0; i < 10; i++) frames.TryGetPreviewInfo(out _);
            long allocated = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 1000; i++)
                Require(frames.TryGetPreviewInfo(out var info) && info is { Sequence: 1, Width: 2, Height: 3, IsFresh: true, Encoding: PhoneFrameEncoding.Jpeg }, "Preview metadata is inconsistent");
            Require(GC.GetAllocatedBytesForCurrentThread() - allocated < 16_384, "Unchanged-frame polling allocated image copies");
            clock.Advance(TimeSpan.FromMinutes(5));
            Require(!frames.TryGetPreviewInfo(out _), "Metadata bypassed ordinary freshness");
            Require(frames.TryGetPreviewInfo(out var idle, true) && !idle.IsFresh && idle.Age == TimeSpan.FromMinutes(5), "Idle JPEG metadata lost its real age");
            frames.Publish(Png.Create(2, 3), 2, 3); clock.Advance(TimeSpan.FromSeconds(4));
            Require(!frames.TryGetPreviewInfo(out _, true), "Metadata bypassed PNG freshness");
            frames.Clear(); Require(!frames.TryGetPreviewInfo(out _, true), "Disconnected metadata remained available");
            return Task.CompletedTask;
        });
        await Test("human JPEGs are refused by agent capture whether fresh or idle", () =>
        {
            var clock = new TestClock(); var frames = new LivePhoneFrames(clock); frames.PublishJpeg(Fixture(), 2, 3);
            RejectCapture(frames, "capture_unavailable"); clock.Advance(TimeSpan.FromMinutes(5));
            Require(frames.TryGetSnapshot(out _, true), "Human idle setup failed"); RejectCapture(frames, "capture_unavailable");
            frames.Clear(); frames.Publish(Png.Create(2, 3), 2, 3, frames.Generation);
            Require(frames.CaptureScreenshot().Kind == "phone_stream", "Agent mode could not recover with a genuine fresh PNG");
            return Task.CompletedTask;
        });
        await Test("disconnect removes retained JPEG and old receiver cleanup cannot clear a replacement", () =>
        {
            var frames = new LivePhoneFrames(); long old = frames.Generation; frames.PublishJpeg(Fixture(), 2, 3, old);
            Require(frames.Clear(old), "Current session did not clear");
            Require(!frames.TryGetSnapshot(out _, true), "Disconnect left an idle JPEG visible");
            frames.Publish(Png.Create(1, 1), 1, 1, frames.Generation);
            Require(!frames.Clear(old) && frames.TryGetSnapshot(out var current) && current!.Encoding == PhoneFrameEncoding.Png, "Old cleanup erased a replacement session");
            Reject<InvalidOperationException>(() => frames.PublishJpeg(Fixture(), 2, 3, old));
            return Task.CompletedTask;
        });
        await Test("JPEG size dimension metadata and pixel limits fail closed", () =>
        {
            var frames = new LivePhoneFrames(); frames.PublishJpeg(Fixture(), 2, 3); long before = frames.Sequence;
            Reject<InvalidDataException>(() => frames.PublishJpeg(new byte[LivePhoneFrames.MaximumImageBytes + 1], 2, 3));
            Reject<InvalidDataException>(() => frames.PublishJpeg(Fixture(), 3, 2));
            foreach (var (width, height) in new (ushort, ushort)[] { (0, 3), (2, 0), (4097, 1), (4096, 4096) })
            {
                byte[] jpeg = Fixture(); int sof = Marker(jpeg, 0xC0);
                BinaryPrimitives.WriteUInt16BigEndian(jpeg.AsSpan(sof + 5, 2), height);
                BinaryPrimitives.WriteUInt16BigEndian(jpeg.AsSpan(sof + 7, 2), width);
                Reject<InvalidDataException>(() => frames.PublishJpeg(jpeg, 2, 3));
            }
            Require(frames.Sequence == before, "Rejected JPEG replaced the last valid image");
            return Task.CompletedTask;
        });
        await Test("JPEG requires complete nonduplicated SOF scan and final EOI markers", () =>
        {
            var frames = new LivePhoneFrames(); byte[] valid = Fixture();
            List<byte[]> invalid = [valid[..^1], [.. valid, 0], [0, .. valid[1..]], [0xFF, 0xD8, 0xFF, 0xD9]];
            byte[] segment = Fixture(); segment[4] = 0xFF; segment[5] = 0xFF; invalid.Add(segment);
            int sof = Marker(valid, 0xC0); int sofLength = BinaryPrimitives.ReadUInt16BigEndian(valid.AsSpan(sof + 2, 2)) + 2;
            invalid.Add([.. valid[..sof], .. valid.AsSpan(sof, sofLength), .. valid[sof..]]);
            int scan = Marker(valid, 0xDA); int scanEnd = scan + 2 + BinaryPrimitives.ReadUInt16BigEndian(valid.AsSpan(scan + 2, 2));
            invalid.Add([.. valid[..scanEnd], 0xFF, 0xD9]);
            invalid.Add([.. valid[..sof], .. valid[(sof + sofLength)..]]);
            foreach (byte[] jpeg in invalid) Reject<InvalidDataException>(() => frames.PublishJpeg(jpeg, 2, 3));
            return Task.CompletedTask;
        });
        await Test("type-three protocol preserves JPEG encoding and packet boundaries", async () =>
        {
            byte[] jpeg = Fixture(); byte[] header = [3, 0, 0, 0, 0]; BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(1), (uint)jpeg.Length);
            using var stream = new MemoryStream([.. "IPM1"u8, .. header, .. jpeg, 1, 20, 0, 0, 0, .. "{\"code\":\"streaming\"}"u8]);
            var reader = new PhoneStreamPacketReader(stream); await reader.ReadPreambleAsync();
            var image = (PhoneStreamImagePacket)await reader.ReadPacketAsync();
            Require(image.Encoding == PhoneFrameEncoding.Jpeg && image.Width == 2 && image.Height == 3 && image.ImageBytes.SequenceEqual(jpeg), "Protocol relabeled or damaged JPEG");
            Reject<InvalidOperationException>(() => _ = image.Png);
            Require(await reader.ReadPacketAsync() is PhoneStreamStatusPacket { Code: "streaming" }, "JPEG consumed following packet");
        });
        await Test("truncated and missing-EOI JPEG packets never publish an image", async () =>
        {
            byte[] jpeg = Fixture(); byte[] header = [3, 0, 0, 0, 0]; BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(1), (uint)jpeg.Length);
            using var truncated = new MemoryStream([.. "IPM1"u8, .. header, .. jpeg[..^1]]);
            var reader = new PhoneStreamPacketReader(truncated); await reader.ReadPreambleAsync();
            await RejectAsync<EndOfStreamException>(async () => await reader.ReadPacketAsync());
            BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(1), (uint)jpeg.Length - 2);
            using var incomplete = new MemoryStream([.. "IPM1"u8, .. header, .. jpeg[..^2]]);
            reader = new PhoneStreamPacketReader(incomplete); await reader.ReadPreambleAsync();
            await RejectAsync<InvalidDataException>(async () => await reader.ReadPacketAsync());
        });
        await Test("helper arguments select explicit mode transport and bounded frame rate without automatic Wi-Fi setup", () =>
        {
            string root = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "phone test"));
            foreach (var mode in Enum.GetValues<MirroringMode>())
            foreach (var transport in new[] { MirroringTransport.Usb, MirroringTransport.Wifi })
            {
                var start = UsbMirroringSession.CreateHelperStartInfo("python", Path.Combine(root, "receiver.py"), root, mode, transport);
                var args = start.ArgumentList.ToArray();
                Require(args[Array.IndexOf(args, "--mode") + 1] == mode.ToString().ToLowerInvariant() && args[Array.IndexOf(args, "--transport") + 1] == transport.ToString().ToLowerInvariant(), "Helper used an implicit mode or transport");
                Require(args[Array.IndexOf(args, "--fps") + 1] == (mode == MirroringMode.Human ? "30" : "15") && !args.Contains("--prepare-wifi"), "Streaming unexpectedly enabled Wi-Fi setup or used the wrong rate");
                Require(args[Array.IndexOf(args, "--state-dir") + 1] == root && !start.UseShellExecute && start.CreateNoWindow, "Arguments with spaces or hidden launch were lost");
            }
            var setup = UsbMirroringSession.CreateHelperStartInfo("python", Path.Combine(root, "receiver.py"), root, MirroringMode.Agent, MirroringTransport.Usb, true);
            Require(setup.ArgumentList.Contains("--prepare-wifi"), "Explicit setup flag missing");
            Reject<ArgumentException>(() => UsbMirroringSession.CreateHelperStartInfo("python", "receiver.py", "relative", MirroringMode.Agent, MirroringTransport.Usb));
            Reject<ArgumentOutOfRangeException>(() => UsbMirroringSession.CreateHelperStartInfo("python", "receiver.py", root, (MirroringMode)99, MirroringTransport.Usb));
            return Task.CompletedTask;
        });
        await Test("AirPlay uses an explicit native receiver and private session code without paired Wi-Fi setup", () =>
        {
            string root = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "phone test"));
            string receiver = Path.Combine(root, "airplay runtime", "uxplay.exe");
            var start = UsbMirroringSession.CreateHelperStartInfo("python", Path.Combine(root, "airplay_receiver.py"), root,
                MirroringMode.Human, MirroringTransport.AirPlay, airPlayReceiver: receiver, airPlayPin: "123456");
            var args = start.ArgumentList.ToArray();
            Require(args[Array.IndexOf(args, "--receiver") + 1] == receiver && args[Array.IndexOf(args, "--name") + 1] == "iPhone Control", "AirPlay arguments lost receiver or name");
            Require(!args.Contains("--transport") && !args.Contains("--prepare-wifi"), "AirPlay inherited developer pairing setup");
            Require(args[Array.IndexOf(args, "--state-dir") + 1] == root, "AirPlay plugin cache is not in private state");
            Require(!args.Contains("123456") && start.Environment["IPHONE_CONTROL_AIRPLAY_PIN"] == "123456", "Session code exposed through helper command line");
            Require(!start.UseShellExecute && start.CreateNoWindow && start.RedirectStandardInput && start.RedirectStandardOutput, "AirPlay helper must use private pipes and hidden launch");
            return Task.CompletedTask;
        });
        await Test("AirPlay launch rejects missing receiver and malformed session codes", () =>
        {
            string root = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "phone test"));
            string receiver = Path.Combine(root, "uxplay.exe");
            foreach (string? code in new string?[] { null, "", "12345", "1234567", "12x456", "12345\n", "１２３４５６" })
                Reject<ArgumentException>(() => UsbMirroringSession.CreateHelperStartInfo("python", "airplay_receiver.py", root,
                    MirroringMode.Agent, MirroringTransport.AirPlay, airPlayReceiver: receiver, airPlayPin: code));
            Reject<ArgumentException>(() => UsbMirroringSession.CreateHelperStartInfo("python", "airplay_receiver.py", root,
                MirroringMode.Agent, MirroringTransport.AirPlay, airPlayReceiver: "relative.exe", airPlayPin: "123456"));
            Reject<ArgumentException>(() => UsbMirroringSession.CreateHelperStartInfo("python", "airplay_receiver.py", root,
                MirroringMode.Agent, MirroringTransport.AirPlay, true, receiver, "123456"));
            return Task.CompletedTask;
        });
        return passed;
    }

    private static int Marker(byte[] jpeg, byte marker)
    {
        for (int i = 0; i < jpeg.Length - 1; i++) if (jpeg[i] == 0xFF && jpeg[i + 1] == marker) return i;
        throw new Exception("Test fixture marker missing");
    }
    private static void Require(bool condition, string message) { if (!condition) throw new Exception(message); }
    private static void Reject<T>(Action action) where T : Exception { try { action(); } catch (T) { return; } throw new Exception("Expected " + typeof(T).Name); }
    private static async Task RejectAsync<T>(Func<Task> action) where T : Exception { try { await action(); } catch (T) { return; } throw new Exception("Expected " + typeof(T).Name); }
    private static void RejectCapture(LivePhoneFrames frames, string code)
    {
        try { frames.CaptureScreenshot(); }
        catch (AgentCommandException error) { Require(error.Code == code, "Wrong agent rejection code"); return; }
        throw new Exception("Human JPEG was returned to an agent");
    }
}
