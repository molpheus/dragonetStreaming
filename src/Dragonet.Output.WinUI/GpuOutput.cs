using System.Diagnostics;
using System.Runtime.InteropServices;
using Dragonet.Sdk;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
namespace Dragonet.Output.WinUI;

public sealed class GpuOutput:PluginBase,IOutputPlugin,IGpuVideoOutput {
    private readonly SwapChainPanel panel=new();private readonly Viewbox view;
    private readonly DispatcherQueue dispatcher=DispatcherQueue.GetForCurrentThread()??throw new InvalidOperationException("Create GPU output on the UI thread.");
    private nint presenter;private int width,height;
    private long presented;private readonly int testLossFrame=int.TryParse(Environment.GetEnvironmentVariable("DRAGONET_D3D11_TEST_LOSS_FRAME"),out int n)?n:0;
    public GpuOutput(){view=new(){Stretch=Stretch.Uniform,Child=panel};}
    public override PluginInfo Info=>new("output.winui.d3d11","WinUI 3 GPU preview (D3D11)","1.0.0");
    public override IReadOnlyList<Capability> Capabilities=>[new("Direct GPU preview",OperatingSystem.IsWindows(),"D3D11 decoder texture -> GPU video processor -> composition swap chain; no CPU readback")];
    public object View=>view;
    public async ValueTask PresentAsync(VideoFrame frame,CancellationToken token) {
        if(frame.Buffer is not ID3D11VideoBuffer buffer)throw new ArgumentException("GPU preview requires d3d11va-direct decoder.");
        long start=Stopwatch.GetTimestamp();
        try{await Dispatch(()=>buffer.UseTexture(texture=>{
            if(++presented==testLossFrame){if(presenter!=0){Bridge.Destroy(presenter);presenter=0;}throw new GpuDeviceLostException("Simulated D3D11 device loss for recovery verification.");}
            if(presenter==0){var unknown=WinRT.MarshalInspectable<SwapChainPanel>.FromManaged(panel);try{Marshal.ThrowExceptionForHR(Bridge.Create(unknown,out presenter));}finally{Marshal.Release(unknown);}}
            if(width!=texture.Width || height!=texture.Height){width=texture.Width;height=texture.Height;panel.Width=width;panel.Height=height;Metrics.Add("gpu_size_changes");}
            int hr=Bridge.Draw(presenter,texture.Texture,(uint)texture.ArraySlice,(uint)width,(uint)height,(texture.Bt709?1u:0)|(texture.FullRange?2u:0));
            if(hr==unchecked((int)0x887A0005) || hr==unchecked((int)0x887A0006) || hr==unchecked((int)0x887A0007))throw new GpuDeviceLostException($"D3D11 device lost (0x{hr:X8}).");
            Marshal.ThrowExceptionForHR(hr);
            Metrics.Add("gpu_presented_frames");Metrics.Add("displayed_frames");
        }),token);Metrics.Time("present_ms",Stopwatch.GetElapsedTime(start).TotalMilliseconds);}
        catch(Exception e)when(e is not OperationCanceledException){LastError=e.Message;Metrics.Add("gpu_present_errors");throw;}
    }
    private async Task Dispatch(Action action,CancellationToken token=default) {
        token.ThrowIfCancellationRequested();if(dispatcher.HasThreadAccess){action();return;}
        var completion=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);var gate=new object();
        using var registration=token.Register(()=>{lock(gate)completion.TrySetCanceled(token);});
        if(!dispatcher.TryEnqueue(()=>{lock(gate){if(completion.Task.IsCompleted)return;try{action();completion.TrySetResult();}catch(Exception e){completion.TrySetException(e);}}}))completion.TrySetException(new InvalidOperationException("WinUI dispatcher closing."));
        await completion.Task;
    }
    public override async ValueTask StopAsync(){await Dispatch(()=>{if(presenter!=0){Bridge.Destroy(presenter);presenter=0;}width=height=0;});await base.StopAsync();}
    private static class Bridge {
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] internal delegate int CreateCall(nint panel,out nint handle);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] internal delegate int DrawCall(nint handle,nint texture,uint slice,uint width,uint height,uint color);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] internal delegate void DestroyCall(nint handle);
        private static readonly nint library=NativeLibrary.Load(Path.Combine(Path.GetDirectoryName(typeof(GpuOutput).Assembly.Location)!,"native","DragonetD3D11.dll"));
        internal static readonly CreateCall Create=Marshal.GetDelegateForFunctionPointer<CreateCall>(NativeLibrary.GetExport(library,"PresenterCreate"));
        internal static readonly DrawCall Draw=Marshal.GetDelegateForFunctionPointer<DrawCall>(NativeLibrary.GetExport(library,"PresenterDraw"));
        internal static readonly DestroyCall Destroy=Marshal.GetDelegateForFunctionPointer<DestroyCall>(NativeLibrary.GetExport(library,"PresenterDestroy"));
    }
}
