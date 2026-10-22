using System.Buffers.Binary;
using System.Diagnostics;
using Dragonet.Core;
using Dragonet.Sdk;

namespace Dragonet.ObsBridge;

// The existing jitter buffer supplies loss concealment, reordering and drift correction.
// A local monotonic playback clock replaces the WASAPI device clock; OBS owns the device.
public sealed class PipeAudioOutput(PipeMediaWriter writer) : PluginBase, IAudioOutputPlugin {
    private AudioPlayoutBuffer? buffer;
    private AudioPcmFormat format = AudioPcmFormat.Mono16;
    private CancellationTokenSource? stop;
    private Task? pump;
    private int pair;
    public override PluginInfo Info => new("audio.obs.pipe", "OBS synchronized PCM", "1.0.0");
    public override IReadOnlyList<Capability> Capabilities => [];
    public AudioPlaybackPosition? PlaybackPosition => buffer?.Position(AudioFormat.NowUs, Stopwatch.GetTimestamp());
    public override ValueTask InitializeAsync(PluginSettings settings, CancellationToken token = default) {
        format = AudioPcmFormat.FromSettings(settings);
        pair = settings.Int("audioMonitorPair", 0);
        if (pair < 0 || pair > 4 || (pair > 0 && (pair - 1) * 2 >= format.Channels))
            throw new ArgumentException("Choose all channels (0) or a channel pair present in the stream.");
        if (pair > 0) format = new(2, format.Bits);
        if (format.Channels == 7) throw new NotSupportedException("OBS has no 7-channel layout. Select an audio channel pair.");
        buffer = new(settings.Int("audioBufferMs", 80), Metrics, format);
        return base.InitializeAsync(settings, token);
    }
    public override async ValueTask StartAsync(CancellationToken token = default) {
        await base.StartAsync(token);
        stop = CancellationTokenSource.CreateLinkedTokenSource(token);
        pump = Task.Run(() => PumpAsync(stop.Token), CancellationToken.None);
    }
    public ValueTask WriteAudioAsync(AudioPacket packet, CancellationToken token) {
        token.ThrowIfCancellationRequested();
        if (!Running || buffer == null) throw new InvalidOperationException("Audio output is not started.");
        if (LastError != null) throw new IOException(LastError);
        long now = AudioFormat.NowUs;
        buffer.Push(AudioMonitor.SelectPair(packet, pair), now, now);
        return ValueTask.CompletedTask;
    }
    private async Task PumpAsync(CancellationToken token) {
        byte[] pcm = new byte[format.PacketBytes];
        byte[] floats = new byte[AudioFormat.PacketFrames * format.Channels * 4];
        long next = AudioFormat.NowUs;
        try {
            while (true) {
                token.ThrowIfCancellationRequested();
                long now = AudioFormat.NowUs;
                if (next > now) { await Task.Delay(TimeSpan.FromMicroseconds(next - now), token); continue; }
                if (now - next > 20_000) next = now; // Do not burst stale audio after pipe backpressure.
                if (buffer!.Position(next, Stopwatch.GetTimestamp()) != null) {
                    buffer.Render(pcm, next);
                    ConvertToFloat(pcm, floats, format);
                    await writer.WriteAudioAsync(floats, format.Channels, next, token);
                }
                next += 5_000;
            }
        } catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception e) { LastError = e.Message; }
    }
    public static void ConvertToFloat(ReadOnlySpan<byte> pcm, Span<byte> target, AudioPcmFormat format) {
        if (pcm.Length % format.BlockAlign != 0 || target.Length != pcm.Length / format.SampleBytes * 4)
            throw new ArgumentException("Incomplete PCM sample frames.");
        for (int i = 0; i < pcm.Length / format.SampleBytes; i++) {
            float value = format.Read(pcm[(i * format.SampleBytes)..]) / (float)(format.Maximum + 1);
            BinaryPrimitives.WriteSingleLittleEndian(target[(i * 4)..], value);
        }
    }
    public override async ValueTask StopAsync() {
        stop?.Cancel();
        if (pump != null) await pump;
        pump = null; stop?.Dispose(); stop = null;
        await base.StopAsync();
    }
}
