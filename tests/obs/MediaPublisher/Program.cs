using System.Buffers.Binary;
using System.Diagnostics;
using Dragonet.Codec.FFmpeg;
using Dragonet.Sdk;

if (args.Length != 2) return 2;
using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(35));
int connections = 0;
while (!stop.IsCancellationRequested) {
    try {
        await using var transport = new MediaTransport();
        await transport.InitializeAsync(new(new(320, 180, 15, CodecId.H264), new Dictionary<string, string> {
            ["direction"] = "send", ["url"] = args[1], ["nativePath"] = args[0],
            ["audioChannels"] = "2", ["audioRate"] = "48000", ["encoder"] = "libx264", ["bitrate"] = "2000000"
        }), stop.Token);
        await transport.StartAsync(stop.Token);
        var clock = Stopwatch.StartNew();
        for (int index = 0; !stop.IsCancellationRequested; index++) {
            byte[] pcm = new byte[3200 * 4];
            for (int i = 0; i < 3200; i++) {
                short value = (short)(Math.Sin((index * 3200L + i) * 2 * Math.PI * 440 / 48000) * 4000);
                BinaryPrimitives.WriteInt16LittleEndian(pcm.AsSpan(i * 4), value);
                BinaryPrimitives.WriteInt16LittleEndian(pcm.AsSpan(i * 4 + 2), (short)-value);
            }
            await transport.SendAudioAsync(pcm, stop.Token);
            using var frame = new VideoFrame(new PooledBuffer(320 * 180 * 4), new(1, (ulong)index + 1, Stopwatch.GetTimestamp(), CodecId.Bgra, true, 320, 180, 15));
            frame.Buffer.CpuMemory.Span.Fill((byte)(80 + index % 100));
            await transport.SendVideoAsync(frame, stop.Token);
            if (index == 0) Console.WriteLine($"Connected {++connections}");
            double wait = (index + 1) * 1000.0 / 15 - clock.Elapsed.TotalMilliseconds;
            if (wait > 0) await Task.Delay(TimeSpan.FromMilliseconds(wait), stop.Token);
        }
    } catch (OperationCanceledException) when (stop.IsCancellationRequested) { break; }
    catch (Exception e) {
        Console.Error.WriteLine(e.Message);
        try { await Task.Delay(200, stop.Token); } catch (OperationCanceledException) { break; }
    }
}
return connections > 0 ? 0 : 1;
