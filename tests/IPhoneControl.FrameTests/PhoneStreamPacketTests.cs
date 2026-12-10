using System.Buffers.Binary;
using System.Text;
using IPhoneControl.App;

internal static class PhoneStreamPacketTests
{
    public static async Task<int> RunAsync()
    {
        int passed = 0;
        async Task Test(string name, Func<Task> test)
        {
            await test(); passed++; Console.WriteLine("PASS " + name);
        }

        await Test("fragmented protocol reads retain packet order and exact frame bytes", async () =>
        {
            byte[] png = Png.Create(2, 3);
            using var stream = new FragmentedStream(Session(
                Packet(1, "{\"code\":\"connecting\"}"u8.ToArray()), Packet(2, png), Packet(1, "{\"code\":\"streaming\"}"u8.ToArray())));
            var reader = new PhoneStreamPacketReader(stream);
            await reader.ReadPreambleAsync();
            Require(await reader.ReadPacketAsync() is PhoneStreamStatusPacket { Code: "connecting" }, "Status changed during fragmentation");
            var image = await reader.ReadPacketAsync() as PhoneStreamImagePacket;
            Require(image is { Width: 2, Height: 3 } && image.Png.SequenceEqual(png), "Frame contents or metadata changed");
            var frames = new LivePhoneFrames(); frames.Publish(image!.Png, image.Width, image.Height, frames.Generation);
            Require(await reader.ReadPacketAsync() is PhoneStreamStatusPacket { Code: "streaming" }, "Reader consumed the next packet");
        });
        await Test("unknown and truncated protocol preambles fail closed", async () =>
        {
            await RejectAsync<InvalidDataException>(() => new PhoneStreamPacketReader(new MemoryStream("BAD1"u8.ToArray())).ReadPreambleAsync());
            foreach (int size in Enumerable.Range(0, 4))
                await RejectAsync<EndOfStreamException>(() => new PhoneStreamPacketReader(new MemoryStream("IPM1"u8[..size].ToArray())).ReadPreambleAsync());
        });
        await Test("every partial packet header is rejected as truncated", async () =>
        {
            for (int size = 0; size < 5; size++)
            {
                using var stream = new FragmentedStream(Session(Header(1, 10)[..size]));
                var reader = new PhoneStreamPacketReader(stream); await reader.ReadPreambleAsync();
                await RejectAsync<EndOfStreamException>(async () => await reader.ReadPacketAsync());
            }
        });
        await Test("oversized and unknown packets are rejected before reading any payload", async () =>
        {
            foreach (var (kind, size) in new (byte, uint)[] { (1, 0), (1, 4097), (1, uint.MaxValue), (2, 56), (2, LivePhoneFrames.MaximumPngBytes + 1), (2, uint.MaxValue), (3, 3), (3, LivePhoneFrames.MaximumImageBytes + 1), (3, uint.MaxValue), (4, 1024) })
            {
                using var stream = new MemoryStream(Session(Header(kind, size), [100, 101, 102]));
                var reader = new PhoneStreamPacketReader(stream); await reader.ReadPreambleAsync();
                await RejectAsync<InvalidDataException>(async () => await reader.ReadPacketAsync());
                Require(stream.Position == 9, "Reader consumed a payload after rejecting its declared length or kind");
            }
        });
        await Test("truncated status and image bodies never produce a packet", async () =>
        {
            foreach (var (kind, payload) in new (byte, byte[])[] { (1, "{\"code\":\"streaming\"}"u8.ToArray()), (2, Png.Create(1, 1)) })
            {
                using var stream = new FragmentedStream(Session(Packet(kind, payload)[..^1]));
                var reader = new PhoneStreamPacketReader(stream); await reader.ReadPreambleAsync();
                await RejectAsync<EndOfStreamException>(async () => await reader.ReadPacketAsync());
            }
        });
        await Test("status JSON requires an object with a string code and bounded nesting", async () =>
        {
            foreach (string status in new[] { "bad json", "[]", "{}", "{\"code\":4}", "{\"code\":null}", "{\"code\":\"streaming\",\"other\":[[[[0]]]]}" })
            {
                using var stream = new MemoryStream(Session(Packet(1, Encoding.UTF8.GetBytes(status))));
                var reader = new PhoneStreamPacketReader(stream); await reader.ReadPreambleAsync();
                await RejectAsync<InvalidDataException>(async () => await reader.ReadPacketAsync());
            }
        });
        await Test("image packets require a PNG header and bounded unsigned dimensions", async () =>
        {
            var variants = new List<byte[]>();
            byte[] signature = Png.Create(1, 1); signature[0] = 0; variants.Add(signature);
            byte[] ihdr = Png.Create(1, 1); ihdr[12] = (byte)'X'; variants.Add(ihdr);
            byte[] headerLength = Png.Create(1, 1); headerLength[11] = 12; variants.Add(headerLength);
            foreach (var (width, height) in new (uint, uint)[] { (0, 1), (1, 0), (uint.MaxValue, 1), (4097, 1), (4096, 4096) })
            {
                byte[] dimensions = Png.Create(1, 1);
                BinaryPrimitives.WriteUInt32BigEndian(dimensions.AsSpan(16, 4), width);
                BinaryPrimitives.WriteUInt32BigEndian(dimensions.AsSpan(20, 4), height); variants.Add(dimensions);
            }
            foreach (byte[] png in variants)
            {
                using var stream = new MemoryStream(Session(Packet(2, png)));
                var reader = new PhoneStreamPacketReader(stream); await reader.ReadPreambleAsync();
                await RejectAsync<InvalidDataException>(async () => await reader.ReadPacketAsync());
            }
        });
        await Test("cancelled partial packet reads terminate rather than resume the session", async () =>
        {
            using var stream = new BlockingTailStream(Session(Header(1, 50), "{"u8.ToArray()));
            var reader = new PhoneStreamPacketReader(stream); await reader.ReadPreambleAsync();
            using var cancellation = new CancellationTokenSource();
            Task pending = reader.ReadPacketAsync(cancellation.Token);
            await stream.Blocked.Task.WaitAsync(TimeSpan.FromSeconds(1));
            cancellation.Cancel();
            await RejectAsync<OperationCanceledException>(() => pending.WaitAsync(TimeSpan.FromSeconds(1)));
            await RejectAsync<InvalidOperationException>(async () => await reader.ReadPacketAsync());
        });
        await Test("simultaneous reads are rejected without corrupting the active read", async () =>
        {
            using var stream = new BlockingTailStream(Session());
            var reader = new PhoneStreamPacketReader(stream); await reader.ReadPreambleAsync();
            using var cancellation = new CancellationTokenSource();
            Task pending = reader.ReadPacketAsync(cancellation.Token);
            await stream.Blocked.Task.WaitAsync(TimeSpan.FromSeconds(1));
            await RejectAsync<InvalidOperationException>(async () => await reader.ReadPacketAsync());
            cancellation.Cancel(); await RejectAsync<OperationCanceledException>(() => pending);
        });
        await Test("packet reads require exactly one successful preamble", async () =>
        {
            using var stream = new MemoryStream(Session(Packet(1, "{\"code\":\"streaming\"}"u8.ToArray())));
            var reader = new PhoneStreamPacketReader(stream);
            await RejectAsync<InvalidOperationException>(async () => await reader.ReadPacketAsync());
            await reader.ReadPreambleAsync();
            await RejectAsync<InvalidOperationException>(() => reader.ReadPreambleAsync());
            Require(await reader.ReadPacketAsync() is PhoneStreamStatusPacket, "Invalid read order damaged the valid session");
        });
        return passed;
    }

    private static void Require(bool condition, string message) { if (!condition) throw new Exception(message); }
    private static async Task RejectAsync<T>(Func<Task> action) where T : Exception
    {
        try { await action(); } catch (T) { return; }
        throw new Exception("Expected " + typeof(T).Name);
    }
    private static byte[] Header(byte kind, uint length)
    {
        byte[] header = new byte[5]; header[0] = kind;
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(1), length); return header;
    }
    private static byte[] Packet(byte kind, byte[] payload) => [.. Header(kind, (uint)payload.Length), .. payload];
    private static byte[] Session(params byte[][] packets) => [.. "IPM1"u8, .. packets.SelectMany(p => p)];

    private sealed class FragmentedStream(byte[] bytes) : MemoryStream(bytes)
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            base.ReadAsync(buffer[..Math.Min(buffer.Length, 1)], cancellationToken);
    }
    private sealed class BlockingTailStream(byte[] bytes) : MemoryStream(bytes)
    {
        public TaskCompletionSource Blocked { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (Position < Length) return await base.ReadAsync(buffer, cancellationToken);
            Blocked.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return 0;
        }
    }
}
