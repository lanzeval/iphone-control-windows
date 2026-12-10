using System.Buffers.Binary;
using System.Text.Json;

namespace IPhoneControl.App;

internal abstract record PhoneStreamPacket;
internal sealed record PhoneStreamStatusPacket(string Code) : PhoneStreamPacket;
internal sealed record PhoneStreamImagePacket(byte[] ImageBytes, int Width, int Height,
    PhoneFrameEncoding Encoding = PhoneFrameEncoding.Png) : PhoneStreamPacket
{
    public byte[] Png => Encoding == PhoneFrameEncoding.Png ? ImageBytes :
        throw new InvalidOperationException("A human preview JPEG is not an agent PNG image.");
}

/// <summary>
/// Reads the video helper's IPM1 byte stream. The owner retains the stream lifetime.
/// A failed or cancelled read ends the protocol session; partial packets are never resumed.
/// PNG container integrity is subsequently checked by LivePhoneFrames before publication;
/// JPEG packets include a bounded marker-container and SOF-dimension check here as well.
/// </summary>
internal sealed class PhoneStreamPacketReader(Stream input)
{
    private const int MaximumStatusBytes = 4096;
    private bool initialized, faulted;
    private int reading;

    public async Task ReadPreambleAsync(CancellationToken cancellationToken = default)
    {
        EnterRead(expectInitialized: false);
        try
        {
            var preamble = new byte[4];
            await input.ReadExactlyAsync(preamble, cancellationToken).ConfigureAwait(false);
            if (!preamble.AsSpan().SequenceEqual("IPM1"u8)) throw InvalidPacket();
            initialized = true;
        }
        catch { faulted = true; throw; }
        finally { Volatile.Write(ref reading, 0); }
    }

    public async Task<PhoneStreamPacket> ReadPacketAsync(CancellationToken cancellationToken = default)
    {
        EnterRead(expectInitialized: true);
        try
        {
            var header = new byte[5];
            await input.ReadExactlyAsync(header, cancellationToken).ConfigureAwait(false);
            uint size = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(1));
            switch (header[0])
            {
                case 1:
                    if (size == 0 || size > MaximumStatusBytes) throw InvalidPacket();
                    var status = new byte[(int)size];
                    await input.ReadExactlyAsync(status, cancellationToken).ConfigureAwait(false);
                    return ParseStatus(status);
                case 2:
                    if (size < 57 || size > LivePhoneFrames.MaximumPngBytes) throw InvalidPacket();
                    var png = new byte[(int)size];
                    await input.ReadExactlyAsync(png, cancellationToken).ConfigureAwait(false);
                    return ParseImage(png);
                case 3:
                    if (size < 4 || size > LivePhoneFrames.MaximumImageBytes) throw InvalidPacket();
                    var jpeg = new byte[(int)size];
                    await input.ReadExactlyAsync(jpeg, cancellationToken).ConfigureAwait(false);
                    var dimensions = LivePhoneFrames.ReadJpegDimensions(jpeg);
                    return new PhoneStreamImagePacket(jpeg, dimensions.Width, dimensions.Height, PhoneFrameEncoding.Jpeg);
                default:
                    throw InvalidPacket();
            }
        }
        catch { faulted = true; throw; }
        finally { Volatile.Write(ref reading, 0); }
    }

    private static PhoneStreamStatusPacket ParseStatus(byte[] payload)
    {
        try
        {
            using var json = JsonDocument.Parse(payload, new JsonDocumentOptions { MaxDepth = 4 });
            if (json.RootElement.ValueKind != JsonValueKind.Object ||
                !json.RootElement.TryGetProperty("code", out var code) || code.ValueKind != JsonValueKind.String)
                throw InvalidPacket();
            // The session maps this code through its fixed allowlist before displaying it.
            return new PhoneStreamStatusPacket(code.GetString()!);
        }
        catch (JsonException) { throw InvalidPacket(); }
    }

    private static PhoneStreamImagePacket ParseImage(byte[] png)
    {
        if (!png.AsSpan(0, 8).SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }) ||
            BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(8, 4)) != 13 ||
            !png.AsSpan(12, 4).SequenceEqual("IHDR"u8)) throw InvalidPacket();
        uint width = BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(16, 4));
        uint height = BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(20, 4));
        if (width == 0 || height == 0 || width > LivePhoneFrames.MaximumDimension || height > LivePhoneFrames.MaximumDimension ||
            (ulong)width * height > LivePhoneFrames.MaximumPixels) throw InvalidPacket();
        return new PhoneStreamImagePacket(png, (int)width, (int)height);
    }

    private void EnterRead(bool expectInitialized)
    {
        if (Interlocked.CompareExchange(ref reading, 1, 0) != 0)
            throw new InvalidOperationException("Phone stream reads must be sequential.");
        if (!faulted && initialized == expectInitialized) return;
        Volatile.Write(ref reading, 0);
        throw new InvalidOperationException("The phone stream protocol is not ready for this read.");
    }

    private static InvalidDataException InvalidPacket() => new("The phone stream sent an invalid packet.");
}
