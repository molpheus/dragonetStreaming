using System.Diagnostics;
using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Dragonet.Sdk;
namespace Dragonet.Output.WinUI;
public sealed class WinUiOutput : PluginBase,IOutputPlugin {
    private readonly Image view=new(){Stretch=Stretch.Uniform};
    private readonly DispatcherQueue dispatcher=DispatcherQueue.GetForCurrentThread()??throw new InvalidOperationException("Create WinUI output on the UI thread.");
    private WriteableBitmap? bitmap;private Stream? pixels;
    public override PluginInfo Info=>new("output.winui","WinUI 3 CPU preview","1.0.0");
    public override IReadOnlyList<Capability> Capabilities=>[new("BGRA preview",true,"WinUI WriteableBitmap; at most one pending presentation"),new("D3D11 zero-copy",false,"Select the separate WinUI GPU preview output for direct D3D11 presentation")];
    public object View=>view;
    public async ValueTask PresentAsync(VideoFrame frame,CancellationToken token) {
        if(frame.Buffer.Kind!=MemoryKind.Cpu || frame.Metadata.Codec!=CodecId.Bgra || frame.Buffer.Length!=frame.Metadata.Width*frame.Metadata.Height*4)throw new ArgumentException("Matching CPU BGRA frame required.");
        long start=Stopwatch.GetTimestamp();
        try {await DispatchAsync(()=>Copy(frame),token);Metrics.Time("present_ms",Stopwatch.GetElapsedTime(start).TotalMilliseconds);}
        catch(Exception e)when(e is not OperationCanceledException){LastError=e.Message;throw;}
    }
    private void Copy(VideoFrame frame) {
        var m=frame.Metadata;
        if(bitmap==null || bitmap.PixelWidth!=m.Width || bitmap.PixelHeight!=m.Height) {
            pixels?.Dispose();bitmap=new(m.Width,m.Height);pixels=bitmap.PixelBuffer.AsStream();view.Source=bitmap;
        }
        pixels!.Position=0;pixels.Write(frame.Buffer.CpuMemory.Span);bitmap.Invalidate();Metrics.Add("displayed_frames");Metrics.Add("cpu_present_copy_bytes",frame.Buffer.Length);
    }
    private async Task DispatchAsync(Action action,CancellationToken token=default) {
        token.ThrowIfCancellationRequested();
        if(dispatcher.HasThreadAccess){action();return;}
        var completion=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);var gate=new object();
        // Cancellation and copying share a lock: the borrowed frame cannot be disposed while the UI is copying it.
        using var registration=token.Register(()=>{lock(gate)completion.TrySetCanceled(token);});
        if(!dispatcher.TryEnqueue(()=>{
            lock(gate) {
                if(completion.Task.IsCompleted)return;
                try {action();completion.TrySetResult();}catch(Exception e){completion.TrySetException(e);}
            }
        }))completion.TrySetException(new InvalidOperationException("WinUI dispatcher is closing."));
        await completion.Task;
    }
    public override async ValueTask StopAsync(){await DispatchAsync(()=>{view.Source=null;pixels?.Dispose();pixels=null;bitmap=null;});await base.StopAsync();}
}
