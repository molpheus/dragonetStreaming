using System.Diagnostics;
using System.Runtime.CompilerServices;
using Dragonet.Sdk;
namespace Dragonet.Input.Test;
public sealed class TestPattern : PluginBase,IInputPlugin {
    private byte[]? template;
    public override PluginInfo Info=>new("input.test","Test pattern (BGRA)","1.0.0");
    public override IReadOnlyList<Capability> Capabilities=>[new("BGRA test input",true,"16..3840 × 16..2160; 1..60 FPS"),new("Capture devices",false,"Device capture not implemented")];
    public bool IsCompressed=>false;public IReadOnlyList<string> Devices=>["Moving test pattern"];
    public override async ValueTask StartAsync(CancellationToken token=default) {
        if(Running)throw new InvalidOperationException("Already started.");var f=Settings.Format;template=new byte[checked(f.Width*f.Height*4)];
        await Task.Run(()=>Fill(template,f.Width,f.Height,ulong.MaxValue),token);await base.StartAsync(token);
    }
    public override async ValueTask StopAsync(){await base.StopAsync();template=null;}
    public async IAsyncEnumerable<VideoFrame> ReadAsync([EnumeratorCancellation]CancellationToken token) {
        var format=Settings.Format;var clock=Stopwatch.StartNew();long tick=0;ulong id=0;
        while(!token.IsCancellationRequested && Running) {
            double due=tick++*1000.0/format.Fps;double wait=due-clock.Elapsed.TotalMilliseconds;
            if(wait>0)await Task.Delay(TimeSpan.FromMilliseconds(wait),token);
            if(clock.Elapsed.TotalMilliseconds-due>1000.0/format.Fps)tick=(long)(clock.Elapsed.TotalSeconds*format.Fps);
            long capture=Stopwatch.GetTimestamp();var buffer=new PooledBuffer(checked(format.Width*format.Height*4));
            try {template!.AsSpan().CopyTo(buffer.CpuMemory.Span);DrawBox(buffer.CpuMemory.Span,format.Width,format.Height,id);}
            catch {buffer.Dispose();throw;}
            Metrics.Time("input_ms",Stopwatch.GetElapsedTime(capture).TotalMilliseconds);Metrics.Add("input_frames");yield return new(buffer,new(1,++id,capture,CodecId.Bgra,true,format.Width,format.Height,format.Fps));
        }
    }
    private static void DrawBox(Span<byte> data,int width,int height,ulong frame) {
        int box=(int)(frame*9%(ulong)Math.Max(1,width-100));
        for(int y=height/3;y<Math.Min(height,height/3+100);y++)for(int x=box;x<Math.Min(width,box+100);x++) {
            int i=(y*width+x)*4;data[i]=255;data[i+2]=255;
        }
    }
    private static void Fill(Span<byte> data,int width,int height,ulong frame) {
        int box=frame==ulong.MaxValue?-100:(int)(frame*9%(ulong)Math.Max(1,width-100));
        for(int y=0;y<height;y++)for(int x=0;x<width;x++) {
            int i=(y*width+x)*4;bool moving=x>=box && x<box+100 && y>=height/3 && y<height/3+100;
            data[i]=moving?(byte)255:(byte)(x*255/width);data[i+1]=(byte)(y*255/height);data[i+2]=moving?(byte)255:(byte)32;data[i+3]=255;
        }
    }
}
