using Dragonet.Sdk;

namespace Dragonet.ObsBridge;

public sealed class PipeVideoOutput(PipeMediaWriter writer) : PluginBase, IOutputPlugin {
    public PipeVideoOutput(Stream stream) : this(new PipeMediaWriter(stream)) { }
    public override PluginInfo Info => new("output.obs.pipe", "OBS BGRA bridge", "1.0.0");
    public override IReadOnlyList<Capability> Capabilities => [];
    public object? View => null;
    public ValueTask PresentAsync(VideoFrame frame, CancellationToken token) => PresentAtAsync(frame, AudioFormat.NowUs, token);
    public async ValueTask PresentAtAsync(VideoFrame frame, long timestampUs, CancellationToken token) {
        var m = frame.Metadata;
        new VideoFormat(m.Width, m.Height, m.Fps).Validate();
        int size = checked(m.Width * m.Height * 4);
        if (m.Codec != CodecId.Bgra || frame.Buffer.Kind != MemoryKind.Cpu || frame.Buffer.CpuMemory.Length != size)
            throw new InvalidDataException("OBS requires tightly packed CPU BGRA frames.");
        await writer.WriteAsync(1, m.Width, m.Height, frame.Buffer.CpuMemory, timestampUs, token);
        Metrics.Add("obs_frames");
    }
}
