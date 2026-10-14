using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Dragonet.Sdk;
namespace Dragonet.Output.Wpf;
public sealed class WpfOutput : PluginBase,IOutputPlugin {
    private readonly Image view=new(){Stretch=Stretch.Uniform};private WriteableBitmap? bitmap;
    public override PluginInfo Info=>new("output.wpf","WPF CPU preview","1.0.0");
    public override IReadOnlyList<Capability> Capabilities=>[new("BGRA preview",true,"One queued presentation; WPF WriteableBitmap CPU copy"),
        new("D3D11 zero-copy",false,"D3DImage/D3D11 interop output not implemented")];
    public object View=>view;
    public async ValueTask PresentAsync(VideoFrame frame,CancellationToken token) {
        if(frame.Buffer.Kind!=MemoryKind.Cpu || frame.Metadata.Codec!=CodecId.Bgra)throw new NotSupportedException("CPU BGRA frame required.");
        long start=Stopwatch.GetTimestamp();
        await view.Dispatcher.InvokeAsync(()=>Copy(frame),DispatcherPriority.Render,token);
        Metrics.Time("present_ms",Stopwatch.GetElapsedTime(start).TotalMilliseconds);
    }
    private unsafe void Copy(VideoFrame frame) {
        var m=frame.Metadata;
        if(bitmap==null || bitmap.PixelWidth!=m.Width || bitmap.PixelHeight!=m.Height){bitmap=new(m.Width,m.Height,96,96,PixelFormats.Bgra32,null);view.Source=bitmap;}
        if(!bitmap.TryLock(new Duration(TimeSpan.Zero))){Metrics.Add("display_dropped");return;}
        try {
            var source=frame.Buffer.CpuMemory.Span;int stride=m.Width*4;
            for(int y=0;y<m.Height;y++)source.Slice(y*stride,stride).CopyTo(new Span<byte>((void*)(bitmap.BackBuffer+y*bitmap.BackBufferStride),stride));
            bitmap.AddDirtyRect(new Int32Rect(0,0,m.Width,m.Height));Metrics.Add("displayed_frames");
        }finally{bitmap.Unlock();}
    }
    public override async ValueTask StopAsync(){await view.Dispatcher.InvokeAsync(()=>{view.Source=null;bitmap=null;});await base.StopAsync();}
}
