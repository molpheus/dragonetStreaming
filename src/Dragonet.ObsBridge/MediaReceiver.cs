using Dragonet.Sdk;

namespace Dragonet.ObsBridge;

public static class MediaReceiver {
    public static async Task RunAsync(IMediaTransportPlugin transport, ObsBridgeSettings settings, PipeMediaWriter writer, CancellationToken token) {
        await transport.InitializeAsync(settings.MediaConfiguration(), token);
        await transport.StartAsync(token);
        var video = new PipeVideoOutput(writer);
        long? origin = null;
        long epoch = 0, videoIndex = 0, audioSamples = 0;
        await foreach (var frame in transport.ReceiveMediaAsync(token)) {
            using (frame) {
                long pts = frame.TimestampUs ?? (frame.Video != null ? videoIndex * 1_000_000 / settings.Fps : audioSamples * 1_000_000 / 48000);
                if (frame.Video != null) videoIndex++;
                audioSamples += frame.Audio.Length / 8;
                if (origin == null) { origin = pts; epoch = AudioFormat.NowUs + settings.AudioBufferMs * 1000L; }
                long target = checked(epoch + pts - origin.Value);
                if (target < AudioFormat.NowUs - 500_000) continue; // Bounded catch-up after probe/network stalls.
                if (target > AudioFormat.NowUs + 2_000_000) { origin = pts; epoch = AudioFormat.NowUs + settings.AudioBufferMs * 1000L; target = epoch; }
                long wait = target - AudioFormat.NowUs - 20_000;
                if (wait > 0) await Task.Delay(TimeSpan.FromMicroseconds(wait), token);
                if (frame.Video != null) await video.PresentAtAsync(frame.Video, target, token);
                if (!frame.Audio.IsEmpty) {
                    if (settings.AudioEnabled) await writer.WriteAudioAsync(frame.Audio, 2, target, token);
                }
            }
        }
    }
}
