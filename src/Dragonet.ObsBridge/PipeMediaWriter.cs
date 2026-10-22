using System.Buffers.Binary;
using Dragonet.Sdk;

namespace Dragonet.ObsBridge;

// Version 2: DOA2, kind, payload length, dimension/channel fields, reserved, QPC microseconds.
// Serialize header AND payload: UDP video and audio are produced concurrently.
public sealed class PipeMediaWriter(Stream stream) {
    private readonly SemaphoreSlim gate = new(1, 1);
    public async ValueTask WriteAsync(uint kind, int a, int b, ReadOnlyMemory<byte> payload, long timestampUs, CancellationToken token) {
        if (timestampUs < 0) throw new ArgumentOutOfRangeException(nameof(timestampUs));
        byte[] header = new byte[32];
        "DOA2"u8.CopyTo(header);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(4), kind);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(8), payload.Length);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(12), a);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(16), b);
        BinaryPrimitives.WriteInt64LittleEndian(header.AsSpan(24), timestampUs);
        await gate.WaitAsync(token);
        try {
            await stream.WriteAsync(header, token);
            await stream.WriteAsync(payload, token);
            await stream.FlushAsync(token);
        } finally { gate.Release(); }
    }
    public ValueTask WriteAudioAsync(ReadOnlyMemory<byte> floats, int channels, long timestampUs, CancellationToken token) {
        if (channels is not (1 or 2 or 3 or 4 or 5 or 6 or 8) || floats.Length == 0 || floats.Length % (channels * 4) != 0 || floats.Length / (channels * 4) > 48000)
            throw new InvalidDataException("OBS requires complete float32 sample frames, supported channel layouts and at most one second per block.");
        return WriteAsync(2, channels, floats.Length / (channels * 4), floats, timestampUs, token);
    }
}
