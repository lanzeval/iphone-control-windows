using System.Buffers.Binary;
using IPhoneControl.AgentProtocol;

namespace IPhoneControl.App;

public enum PhoneFrameEncoding { Png, Jpeg }

/// <summary>Allocation-free preview state; does not expose or copy image bytes.</summary>
public readonly record struct LivePhonePreviewInfo(
    long Sequence,
    long Generation,
    int Width,
    int Height,
    DateTimeOffset TimestampUtc,
    TimeSpan Age,
    PhoneFrameEncoding Encoding)
{
    public bool IsFresh => Age >= TimeSpan.Zero && Age <= LivePhoneFrames.MaximumFrameAge;
}

/// <summary>A caller-owned frame copy. Mutating ImageBytes cannot change the stored frame or another snapshot.</summary>
public sealed record LivePhoneFrameSnapshot(
    long Sequence,
    long Generation,
    byte[] ImageBytes,
    int Width,
    int Height,
    DateTimeOffset TimestampUtc,
    TimeSpan Age,
    PhoneFrameEncoding Encoding = PhoneFrameEncoding.Png)
{
    public bool IsFresh => Age >= TimeSpan.Zero && Age <= LivePhoneFrames.MaximumFrameAge;
    public byte[] PngBytes => Encoding == PhoneFrameEncoding.Png ? ImageBytes :
        throw new InvalidOperationException("A human preview JPEG is not an agent PNG image.");
}

/// <summary>
/// Bounded, immutable latest-frame storage shared by the phone view and agent capture.
/// It performs no networking, decoding, window capture, or native calls.
/// </summary>
public sealed class LivePhoneFrames
{
    public const int MaximumImageBytes = 8 * 1024 * 1024;
    public const int MaximumPngBytes = MaximumImageBytes;
    public const int MaximumDimension = 4096;
    public const long MaximumPixels = 12_000_000;
    public static readonly TimeSpan MaximumFrameAge = TimeSpan.FromSeconds(3);
    private static readonly byte[] PngSignature = [137, 80, 78, 71, 13, 10, 26, 10];
    private static readonly uint[] CrcTable = CreateCrcTable();
    private readonly object sync = new();
    private readonly TimeProvider clock;
    private StoredFrame? latest;
    private long generation;
    private long sequence;
    private TaskCompletionSource? frameChanged;

    public LivePhoneFrames(TimeProvider? clock = null) => this.clock = clock ?? TimeProvider.System;
    public long Generation { get { lock (sync) return generation; } }
    public long Sequence { get { lock (sync) return sequence; } }

    /// <summary>For a local producer already synchronized with session changes.</summary>
    public long Publish(byte[] png, int width, int height) => PublishCore(png, width, height, null, PhoneFrameEncoding.Png);

    /// <summary>
    /// Transports must retain the generation from session acceptance and supply it on every
    /// publish. Clearing or switching sessions rejects late frames from the previous sender.
    /// </summary>
    public long Publish(byte[] png, int width, int height, long expectedGeneration) =>
        PublishCore(png, width, height, expectedGeneration, PhoneFrameEncoding.Png);

    public long PublishJpeg(byte[] jpeg, int width, int height) => PublishCore(jpeg, width, height, null, PhoneFrameEncoding.Jpeg);
    public long PublishJpeg(byte[] jpeg, int width, int height, long expectedGeneration) =>
        PublishCore(jpeg, width, height, expectedGeneration, PhoneFrameEncoding.Jpeg);

    private long PublishCore(byte[] image, int width, int height, long? expectedGeneration, PhoneFrameEncoding encoding)
    {
        ArgumentNullException.ThrowIfNull(image);
        CheckDimensions(width, height);
        if (image.Length > MaximumImageBytes || image.Length < (encoding == PhoneFrameEncoding.Png ? 57 : 4))
            throw new InvalidDataException("Phone image must be complete and at most 8 MiB.");
        lock (sync) CheckGeneration(expectedGeneration);

        // Own the bytes before validating: a caller may reuse or mutate its receive buffer.
        // No reference to that buffer is retained or exposed to a renderer.
        byte[] owned = (byte[])image.Clone();
        if (encoding == PhoneFrameEncoding.Png) ValidatePng(owned, width, height);
        else
        {
            var dimensions = ReadJpegDimensions(owned);
            if (dimensions.Width != width || dimensions.Height != height)
                throw new InvalidDataException("Phone JPEG dimensions do not match the frame metadata.");
        }
        lock (sync)
        {
            // Session changes may occur while the frame is copied or validated.
            CheckGeneration(expectedGeneration);
            long nextSequence = checked(sequence + 1);
            latest = new StoredFrame(nextSequence, generation, owned, width, height,
                clock.GetUtcNow(), clock.GetTimestamp(), encoding);
            sequence = nextSequence;
            SignalFrameChanged();
            return sequence;
        }
    }

    /// <summary>Disconnect/sender changes must clear the frame before accepting the next session.</summary>
    public void Clear()
    {
        lock (sync)
        {
            latest = null;
            generation = checked(generation + 1);
            SignalFrameChanged();
        }
    }

    /// <summary>An obsolete receiver cannot clear a replacement session's image.</summary>
    public bool Clear(long expectedGeneration)
    {
        lock (sync)
        {
            if (generation != expectedGeneration) return false;
            latest = null;
            generation = checked(generation + 1);
            SignalFrameChanged();
            return true;
        }
    }

    /// <summary>
    /// Returns a caller-owned frame copy. Only a human preview caller that has independently
    /// checked session health may opt into an idle JPEG; its original age remains visible.
    /// PNG freshness can never be bypassed by this option.
    /// </summary>
    public bool TryGetSnapshot(out LivePhoneFrameSnapshot? snapshot, bool allowStaleJpeg = false)
    {
        lock (sync)
        {
            if (!CanPreview(latest, allowStaleJpeg, out var age)) { snapshot = null; return false; }
            snapshot = new LivePhoneFrameSnapshot(latest.Sequence, latest.Generation,
                (byte[])latest.Image.Clone(), latest.Width, latest.Height, latest.TimestampUtc, age, latest.Encoding);
            return true;
        }
    }

    /// <summary>
    /// Checks preview availability and age without allocating/copying the image. A renderer
    /// can poll this freely and request a snapshot only when its displayed sequence changes.
    /// A following TryGetSnapshot still rechecks freshness and session validity independently.
    /// </summary>
    public bool TryGetPreviewInfo(out LivePhonePreviewInfo info, bool allowStaleJpeg = false)
    {
        lock (sync)
        {
            if (!CanPreview(latest, allowStaleJpeg, out var age)) { info = default; return false; }
            info = new LivePhonePreviewInfo(latest.Sequence, latest.Generation, latest.Width,
                latest.Height, latest.TimestampUtc, age, latest.Encoding);
            return true;
        }
    }

    private bool CanPreview([System.Diagnostics.CodeAnalysis.NotNullWhen(true)] StoredFrame? frame,
        bool allowStaleJpeg, out TimeSpan age)
    {
        age = default;
        if (frame is null) return false;
        return IsFresh(frame, out age) || (allowStaleJpeg && frame.Encoding == PhoneFrameEncoding.Jpeg &&
            frame.Generation == generation && age >= TimeSpan.Zero);
    }

    /// <summary>Captures only an existing fresh phone frame; timestamp remains its arrival time.</summary>
    public AgentScreenshot CaptureScreenshot()
    {
        StoredFrame frame;
        lock (sync)
        {
            frame = latest ?? throw new AgentCommandException("capture_unavailable", "No live phone frame is available. Connect the phone stream first.");
            if (frame.Encoding != PhoneFrameEncoding.Png)
                throw new AgentCommandException("capture_unavailable", "Human preview images are not available to agents. Switch mirroring to agent mode for fresh PNG captures.");
            if (!IsFresh(frame, out _)) throw StaleFrame();
        }

        // StoredFrame owns immutable bytes. Clear can drop the latest reference without
        // disposing/mutating data while this conversion is underway.
        string encoded = Convert.ToBase64String(frame.Image);
        lock (sync)
        {
            if (generation != frame.Generation || latest is null || latest.Encoding != PhoneFrameEncoding.Png)
                throw new AgentCommandException("state_changed", "The phone stream disconnected or changed during capture.");
            if (!IsFresh(frame, out _)) throw StaleFrame();
        }
        return new AgentScreenshot(encoded, frame.Width, frame.Height, frame.TimestampUtc, "phone_stream", frame.Sequence, frame.Generation);
    }

    /// <summary>Waits for a new arrival after this call, never re-labels an existing cached frame.</summary>
    public async Task<AgentScreenshot> CaptureNextScreenshotAsync(int timeoutMs, CancellationToken cancellationToken)
    {
        if (timeoutMs is < 100 or > 10000) throw new ArgumentOutOfRangeException(nameof(timeoutMs));
        long expectedGeneration, afterSequence;
        lock (sync) { expectedGeneration = generation; afterSequence = sequence; }
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(timeoutMs);
        try
        {
            while (true)
            {
                deadline.Token.ThrowIfCancellationRequested();
                bool ready;
                Task? changed = null;
                lock (sync)
                {
                    if (generation != expectedGeneration)
                        throw new AgentCommandException("state_changed", "The phone stream changed while waiting for a new frame.");
                    if (latest is not null && latest.Encoding != PhoneFrameEncoding.Png)
                        throw new AgentCommandException("capture_unavailable", "Agent observation requires the PNG agent stream.");
                    ready = latest is not null && latest.Sequence > afterSequence && IsFresh(latest, out _);
                    // Subscribe under the same lock as the predicate: a publication or clear
                    // cannot slip between checking state and registering this observer.
                    if (!ready)
                        changed = (frameChanged ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)).Task;
                }
                if (ready)
                {
                    var result = CaptureScreenshot();
                    deadline.Token.ThrowIfCancellationRequested();
                    if (result.SourceGeneration != expectedGeneration || result.Sequence <= afterSequence)
                        throw new AgentCommandException("state_changed", "The phone stream changed during observation.");
                    return result;
                }
                await changed!.WaitAsync(deadline.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new AgentCommandException("observation_timeout", "No new phone frame arrived in time. Input may already have occurred; inspect before repeating an action.");
        }
    }
    // Called only while holding sync. One signal wakes every current observer;
    // a subsequent observer subscribes to the next state change. No allocation
    // is needed on the producer path when nobody is waiting.
    private void SignalFrameChanged()
    {
        var changed = frameChanged;
        frameChanged = null;
        changed?.TrySetResult();
    }

    private bool IsFresh(StoredFrame frame, out TimeSpan age)
    {
        age = clock.GetElapsedTime(frame.MonotonicTimestamp, clock.GetTimestamp());
        return frame.Generation == generation && age >= TimeSpan.Zero && age <= MaximumFrameAge;
    }

    private void CheckGeneration(long? expected)
    {
        if (expected.HasValue && expected.Value != generation)
            throw new InvalidOperationException("This phone frame belongs to an inactive stream session.");
    }

    private static AgentCommandException StaleFrame() => new("frame_stale", "The last phone frame is more than three seconds old. Wait for the live stream to resume.");
    private static void CheckDimensions(int width, int height)
    {
        if (width <= 0 || height <= 0 || width > MaximumDimension || height > MaximumDimension || (long)width * height > MaximumPixels)
            throw new InvalidDataException("Phone image dimensions exceed the supported limits.");
    }

    /// <summary>
    /// Validates a bounded JPEG marker container and its SOF dimensions without decoding
    /// entropy data. Supports the 8-bit sequential/progressive formats used by previews.
    /// </summary>
    internal static (int Width, int Height) ReadJpegDimensions(ReadOnlySpan<byte> jpeg)
    {
        if (jpeg.Length < 4 || jpeg.Length > MaximumImageBytes || jpeg[0] != 0xFF || jpeg[1] != 0xD8)
            throw InvalidJpeg();
        int offset = 2, width = 0, height = 0, components = 0;
        byte frameMarker = 0;
        Span<byte> componentIds = stackalloc byte[4];
        bool frameSeen = false, scanSeen = false, inScan = false, scanHasData = false;
        while (offset < jpeg.Length)
        {
            if (jpeg[offset] != 0xFF)
            {
                if (!inScan) throw InvalidJpeg();
                scanHasData = true; offset++; continue;
            }
            while (offset < jpeg.Length && jpeg[offset] == 0xFF) offset++;
            if (offset == jpeg.Length) throw InvalidJpeg();
            byte marker = jpeg[offset++];
            if (marker == 0)
            {
                if (!inScan) throw InvalidJpeg();
                scanHasData = true; continue;
            }
            if (marker is >= 0xD0 and <= 0xD7)
            {
                if (!inScan) throw InvalidJpeg();
                continue;
            }
            if (inScan && !scanHasData) throw InvalidJpeg();
            inScan = false;
            if (marker == 0xD9)
            {
                if (!frameSeen || !scanSeen || offset != jpeg.Length) throw InvalidJpeg();
                return (width, height);
            }
            bool isFrame = marker is 0xC0 or 0xC1 or 0xC2;
            if (!isFrame && marker is not (0xC4 or 0xDB or 0xDD or 0xDA or 0xFE) && marker is not (>= 0xE0 and <= 0xEF))
                throw InvalidJpeg();
            if (jpeg.Length - offset < 2) throw InvalidJpeg();
            int length = BinaryPrimitives.ReadUInt16BigEndian(jpeg.Slice(offset, 2));
            if (length < 2 || length > jpeg.Length - offset) throw InvalidJpeg();
            var data = jpeg.Slice(offset + 2, length - 2);
            offset += length;
            if (isFrame)
            {
                if (frameSeen || data.Length < 6 || data[0] != 8) throw InvalidJpeg();
                height = BinaryPrimitives.ReadUInt16BigEndian(data.Slice(1, 2));
                width = BinaryPrimitives.ReadUInt16BigEndian(data.Slice(3, 2));
                CheckDimensions(width, height);
                components = data[5];
                if (components is < 1 or > 4 || data.Length != 6 + components * 3) throw InvalidJpeg();
                for (int i = 0; i < components; i++)
                {
                    byte id = data[6 + i * 3], sampling = data[7 + i * 3], quantization = data[8 + i * 3];
                    if (componentIds[..i].Contains(id) || (sampling >> 4) is < 1 or > 4 || (sampling & 15) is < 1 or > 4 || quantization > 3)
                        throw InvalidJpeg();
                    componentIds[i] = id;
                }
                frameSeen = true; frameMarker = marker;
            }
            else if (marker == 0xDA)
            {
                if (!frameSeen || data.Length < 4) throw InvalidJpeg();
                int count = data[0];
                if (count < 1 || count > components || data.Length != 4 + count * 2) throw InvalidJpeg();
                for (int i = 0; i < count; i++)
                {
                    byte id = data[1 + i * 2], tables = data[2 + i * 2];
                    if (!componentIds[..components].Contains(id) || (tables >> 4) > 3 || (tables & 15) > 3) throw InvalidJpeg();
                    for (int previous = 0; previous < i; previous++)
                        if (data[1 + previous * 2] == id) throw InvalidJpeg();
                }
                int spectralStart = data[^3], spectralEnd = data[^2], approximation = data[^1];
                if (spectralStart > spectralEnd || spectralEnd > 63 || (approximation >> 4) > 13 || (approximation & 15) > 13 ||
                    (frameMarker != 0xC2 && (spectralStart != 0 || spectralEnd != 63 || approximation != 0))) throw InvalidJpeg();
                scanSeen = inScan = true; scanHasData = false;
            }
            else if (marker == 0xDD && data.Length != 2) throw InvalidJpeg();
        }
        throw InvalidJpeg();
    }

    private static InvalidDataException InvalidJpeg() => new("Phone JPEG contains an invalid or incomplete image container.");

    private static void ValidatePng(byte[] png, int width, int height)
    {
        if (!png.AsSpan(0, 8).SequenceEqual(PngSignature)) throw new InvalidDataException("Phone image is not a PNG.");
        int offset = 8;
        bool headerSeen = false, dataSeen = false, endSeen = false;
        while (offset < png.Length)
        {
            if (png.Length - offset < 12) throw new InvalidDataException("Phone PNG contains a truncated chunk.");
            uint length = BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(offset, 4));
            if (length > int.MaxValue || offset + 12L + length > png.Length)
                throw new InvalidDataException("Phone PNG contains an invalid chunk length.");
            int dataLength = (int)length;
            var type = png.AsSpan(offset + 4, 4);
            var data = png.AsSpan(offset + 8, dataLength);
            uint storedCrc = BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(offset + 8 + dataLength, 4));
            if (storedCrc != Crc32(png.AsSpan(offset + 4, dataLength + 4)))
                throw new InvalidDataException("Phone PNG contains a damaged chunk.");
            foreach (byte character in type)
                if (character is not (>= (byte)'A' and <= (byte)'Z') and not (>= (byte)'a' and <= (byte)'z'))
                    throw new InvalidDataException("Phone PNG contains an invalid chunk type.");

            if (type.SequenceEqual("IHDR"u8))
            {
                if (headerSeen || offset != 8 || dataLength != 13) throw new InvalidDataException("Phone PNG has an invalid image header.");
                uint encodedWidth = BinaryPrimitives.ReadUInt32BigEndian(data[..4]);
                uint encodedHeight = BinaryPrimitives.ReadUInt32BigEndian(data.Slice(4, 4));
                if (encodedWidth != width || encodedHeight != height)
                    throw new InvalidDataException("Phone PNG dimensions do not match the frame metadata.");
                byte depth = data[8], color = data[9];
                bool depthValid = color switch
                {
                    0 => depth is 1 or 2 or 4 or 8 or 16,
                    2 or 4 or 6 => depth is 8 or 16,
                    3 => depth is 1 or 2 or 4 or 8,
                    _ => false
                };
                if (!depthValid || data[10] != 0 || data[11] != 0 || data[12] > 1)
                    throw new InvalidDataException("Phone PNG header uses an invalid pixel format.");
                headerSeen = true;
            }
            else if (!headerSeen) throw new InvalidDataException("Phone PNG is missing its initial image header.");
            else if (type.SequenceEqual("IDAT"u8)) dataSeen = true;
            else if (type.SequenceEqual("IEND"u8))
            {
                if (!dataSeen || dataLength != 0 || offset + 12 != png.Length)
                    throw new InvalidDataException("Phone PNG has an invalid image ending.");
                endSeen = true;
            }
            offset += 12 + dataLength;
        }
        if (!headerSeen || !dataSeen || !endSeen) throw new InvalidDataException("Phone PNG is incomplete.");
    }

    private static uint Crc32(ReadOnlySpan<byte> bytes)
    {
        uint crc = uint.MaxValue;
        foreach (byte value in bytes) crc = CrcTable[(crc ^ value) & 255] ^ (crc >> 8);
        return crc ^ uint.MaxValue;
    }

    private static uint[] CreateCrcTable()
    {
        var table = new uint[256];
        for (uint i = 0; i < table.Length; i++)
        {
            uint value = i;
            for (int bit = 0; bit < 8; bit++) value = (value & 1) != 0 ? 0xEDB88320u ^ (value >> 1) : value >> 1;
            table[i] = value;
        }
        return table;
    }

    private sealed record StoredFrame(long Sequence, long Generation, byte[] Image,
        int Width, int Height, DateTimeOffset TimestampUtc, long MonotonicTimestamp, PhoneFrameEncoding Encoding);
}


