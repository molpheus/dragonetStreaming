using System.Diagnostics;
using Dragonet.Sdk;
using FFmpeg.AutoGen;
namespace Dragonet.Codec.FFmpeg;
public sealed partial class FfmpegCodec {
    private static readonly unsafe AVCodecContext_get_format hardwareFormat=ChooseHardwareFormat;
    private static unsafe AVPixelFormat ChooseHardwareFormat(AVCodecContext* ctx,AVPixelFormat* formats) {
        for(var p=formats;*p!=AVPixelFormat.AV_PIX_FMT_NONE;p++)if(*p==AVPixelFormat.AV_PIX_FMT_D3D11)return *p;
        return AVPixelFormat.AV_PIX_FMT_NONE;
    }
    public Task<IReadOnlyList<CodecProbeResult>> ProbeAsync(string nativePath,CancellationToken token=default)=>Task.Run(async()=>{
        var results=new List<CodecProbeResult>();
        foreach(var id in new[]{CodecId.H264,CodecId.H265}) {
            foreach(string name in id==CodecId.H264?new[]{"libx264","h264_nvenc","h264_qsv","h264_amf"}:new[]{"libx265","hevc_nvenc","hevc_qsv","hevc_amf"}) {
                token.ThrowIfCancellationRequested();var timer=Stopwatch.StartNew();
                try {
                    await using var codec=new FfmpegCodec();await codec.InitializeAsync(new(new(320,180,30,id),new Dictionary<string,string>{["nativePath"]=nativePath,["role"]="encode",["encoder"]=name}),token);await codec.StartAsync(token);
                    for(ulong i=1;i<=3;i++){using var raw=ProbeFrame(i);using var packet=await codec.EncodeAsync(raw,token);if(packet==null)throw new InvalidOperationException("No immediate encoded frame.");}
                    results.Add(new(id.ToString(),name,true,"3 frames encoded by requested encoder",timer.Elapsed.TotalMilliseconds));
                }catch(Exception e)when(e is not OperationCanceledException){results.Add(new(id.ToString(),name,false,e.Message,timer.Elapsed.TotalMilliseconds));}
            }
            foreach(string mode in new[]{"software","d3d11va","d3d11va-direct"}) {
                token.ThrowIfCancellationRequested();var timer=Stopwatch.StartNew();
                try {
                    await using var encoder=new FfmpegCodec();await using var decoder=new FfmpegCodec();
                    var values=new Dictionary<string,string>{["nativePath"]=nativePath,["encoder"]=id==CodecId.H264?"libx264":"libx265",["decoder"]=mode};
                    var config=new PluginSettings(new(320,180,30,id),values);await encoder.InitializeAsync(config,token);await decoder.InitializeAsync(config,token);await encoder.StartAsync(token);await decoder.StartAsync(token);
                    for(ulong i=1;i<=3;i++){using var raw=ProbeFrame(i);using var packet=await encoder.EncodeAsync(raw,token);using var decoded=await decoder.DecodeAsync(packet!,token);if(decoded==null || (mode=="d3d11va-direct" && decoded.Buffer is not ID3D11VideoBuffer))throw new InvalidOperationException("Requested decoder did not produce a frame.");}
                    results.Add(new(id.ToString(),mode,true,"3 frames decoded by requested mode",timer.Elapsed.TotalMilliseconds));
                }catch(Exception e)when(e is not OperationCanceledException){results.Add(new(id.ToString(),mode,false,e.Message,timer.Elapsed.TotalMilliseconds));}
            }
        }
        return (IReadOnlyList<CodecProbeResult>)results;
    },token);
    private static VideoFrame ProbeFrame(ulong id) {
        var b=new PooledBuffer(320*180*4);var pixels=b.CpuMemory.Span;
        for(int y=0;y<180;y++)for(int x=0;x<320;x++){int p=(y*320+x)*4;pixels[p]=(byte)x;pixels[p+1]=(byte)y;pixels[p+2]=(byte)(id*30);pixels[p+3]=255;}
        return new(b,new(1,id,Stopwatch.GetTimestamp(),CodecId.Bgra,true,320,180,30));
    }
}
