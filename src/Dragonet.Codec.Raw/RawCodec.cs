using Dragonet.Sdk;
namespace Dragonet.Codec.Raw;
// Diagnostic transport of real BGRA pixels. This does not implement H.264/H.265 compression.
public sealed class RawCodec : PluginBase,ICodecPlugin {
    public override PluginInfo Info=>new("codec.raw","BGRA diagnostic (FFmpeg not required)","1.0.0");
    public override IReadOnlyList<Capability> Capabilities=>[new("BGRA",true,"Independent frames for UI/UDP verification, at most 8 MiB each"),new("H.264/H.265",false,"Choose the FFmpeg plugin for compression")];
    public override ValueTask InitializeAsync(PluginSettings s,CancellationToken token=default) {
        if(s.Format.Codec!=CodecId.Bgra)throw new NotSupportedException("BGRA diagnostic codec requires Codec=Bgra.");
        if((long)s.Format.Width*s.Format.Height*4>8*1024*1024)throw new NotSupportedException("Raw diagnostic frames must fit the 8 MiB UDP limit. Use H.264/H.265 for 4K.");
        return base.InitializeAsync(s,token);
    }
    private static VideoFrame Copy(VideoFrame frame,CancellationToken token) {
        token.ThrowIfCancellationRequested();var m=frame.Metadata;
        if(m.Codec!=CodecId.Bgra || frame.Buffer.Kind!=MemoryKind.Cpu || frame.Buffer.Length!=m.Width*m.Height*4 || frame.Buffer.Length>8*1024*1024)throw new ArgumentException("Valid BGRA frame required.");
        var b=new PooledBuffer(frame.Buffer.Length);frame.Buffer.CpuMemory.Span.CopyTo(b.CpuMemory.Span);return new(b,m with{Keyframe=true});
    }
    public ValueTask<VideoFrame?> EncodeAsync(VideoFrame f,CancellationToken token){var result=Copy(f,token);Metrics.Add("encoded_frames");return ValueTask.FromResult<VideoFrame?>(result);}
    public ValueTask<VideoFrame?> DecodeAsync(VideoFrame f,CancellationToken token){var result=Copy(f,token);Metrics.Add("decoded_frames");return ValueTask.FromResult<VideoFrame?>(result);}
    public ValueTask ResetDecoderAsync()=>ValueTask.CompletedTask;
}
