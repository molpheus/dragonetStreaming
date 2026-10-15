using System.Runtime.InteropServices;
using Dragonet.Sdk;
namespace Dragonet.Codec.Native;
public sealed class NativeCodec : PluginBase,ICodecPlugin {
    private bool mfStarted;
    public override PluginInfo Info=>new("codec.native","Media Foundation (codec unavailable)","0.1.0");
    public override IReadOnlyList<Capability> Capabilities=>[new("Media Foundation runtime",OperatingSystem.IsWindows(),"MFStartup/MFShutdown P/Invoke implemented"),
        new("Encode",false,"MFT enumeration/negotiation/processing not implemented"),new("Decode",false,"MFT processing not implemented"),new("Direct NVENC/QSV/AMF",false,"Future plugin implementation")];
    public override ValueTask InitializeAsync(PluginSettings settings,CancellationToken token=default) {
        if(!OperatingSystem.IsWindows())throw new PlatformNotSupportedException("Media Foundation requires Windows.");
        if(!mfStarted){Marshal.ThrowExceptionForHR(MFStartup(0x00020070,0));mfStarted=true;}
        return base.InitializeAsync(settings,token);
    }
    public override ValueTask StartAsync(CancellationToken token=default) {LastError="Native codec transforms are not implemented.";throw new NotSupportedException(LastError);}
    public ValueTask<VideoFrame?> EncodeAsync(VideoFrame raw,CancellationToken token)=>throw new NotSupportedException("Native encoder unavailable.");
    public ValueTask<VideoFrame?> DecodeAsync(VideoFrame encoded,CancellationToken token)=>throw new NotSupportedException("Native decoder unavailable.");
    public ValueTask ResetDecoderAsync()=>ValueTask.CompletedTask;
    public override async ValueTask DisposeAsync(){await base.DisposeAsync();if(mfStarted){MFShutdown();mfStarted=false;}}
    [DllImport("mfplat.dll",ExactSpelling=true)]private static extern int MFStartup(int version,int flags);
    [DllImport("mfplat.dll",ExactSpelling=true)]private static extern int MFShutdown();
}
