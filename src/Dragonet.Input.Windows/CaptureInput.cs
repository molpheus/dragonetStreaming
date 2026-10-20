using System.Runtime.CompilerServices;
using System.Threading.Channels;
using Dragonet.Sdk;
[assembly:InternalsVisibleTo("Dragonet.CaptureTests")]
namespace Dragonet.Input.Windows;

internal interface ICaptureBackend {
    Task<IReadOnlyList<VideoCaptureDevice>> GetDevicesAsync(CancellationToken token);
    Task<IReadOnlyList<VideoCaptureFormat>> GetFormatsAsync(string device,CancellationToken token);
    Task StartAsync(string device,VideoCaptureFormat format,Action<VideoFrame> frame,Action<Exception> failed,CancellationToken token);
    Task StopAsync();
}

public sealed class CaptureInput : PluginBase,IVideoCaptureInput {
    private readonly ICaptureBackend backend;
    private readonly TimeSpan frameTimeout;
    private readonly object gate=new();
    private readonly SemaphoreSlim lifecycle=new(1,1);
    private Channel<VideoFrame>? frames;
    private VideoCaptureFormat? selected;
    private bool accepting;
    private int reading;
    public CaptureInput():this(new WindowsCaptureBackend(),TimeSpan.FromSeconds(5)){}
    internal CaptureInput(ICaptureBackend backend,TimeSpan? timeout=null){this.backend=backend;frameTimeout=timeout??TimeSpan.FromSeconds(5);}
    public override PluginInfo Info=>new("input.windows.capture","Windows camera / HDMI capture","1.0.0");
    public override IReadOnlyList<Capability> Capabilities=>[new("Camera / HDMI capture",OperatingSystem.IsWindows(),"Windows color video sources; CPU BGRA; device/format selection; no embedded HDMI audio")];
    public bool IsCompressed=>false;
    public IReadOnlyList<string> Devices=>[];
    public VideoFormat SourceFormat {get;private set;}=new(640,360,30);
    public Task<IReadOnlyList<VideoCaptureDevice>> GetDevicesAsync(CancellationToken token=default)=>backend.GetDevicesAsync(token);
    public Task<IReadOnlyList<VideoCaptureFormat>> GetFormatsAsync(string deviceId,CancellationToken token=default)=>backend.GetFormatsAsync(deviceId,token);
    public override async ValueTask InitializeAsync(PluginSettings settings,CancellationToken token=default) {
        await lifecycle.WaitAsync(token);
        try {
            await base.InitializeAsync(settings,token);selected=null;
            string device=settings.Get("device");
            if(string.IsNullOrWhiteSpace(device))throw new ArgumentException("カメラ・キャプチャ機器を選択してください。");
            var devices=await GetDevicesAsync(token);
            if(!devices.Any(d=>d.Id==device))throw new InvalidOperationException("選択したカメラ・キャプチャ機器が見つかりません。機器一覧を更新してください。");
            var formats=await GetFormatsAsync(device,token);string id=settings.Get("captureFormat");
            selected=formats.FirstOrDefault(f=>f.IsSupported && (id.Length>0?f.Id==id:f.Width==settings.Format.Width && f.Height==settings.Format.Height && f.NominalFps==settings.Format.Fps))
                ??throw new NotSupportedException("選択した解像度・FPSはこの機器で利用できません。対応形式を選び直してください。");
            SourceFormat=new(selected.Width,selected.Height,selected.NominalFps,settings.Format.Codec);
        } finally {lifecycle.Release();}
    }
    public override async ValueTask StartAsync(CancellationToken token=default) {
        await lifecycle.WaitAsync(token);
        try {
            if(selected==null)throw new InvalidOperationException("Initialize capture input first.");
            await base.StartAsync(token);
            Channel<VideoFrame> current;
            lock(gate){current=frames=Channel.CreateBounded<VideoFrame>(new BoundedChannelOptions(1){FullMode=BoundedChannelFullMode.Wait});accepting=true;LastError=null;}
            try {await backend.StartAsync(Settings.Get("device"),selected,frame=>OnFrame(frame,current),error=>Fail(error,current),token);}
            catch(Exception e){Fail(e);await StopCoreAsync();throw;}
        } finally {lifecycle.Release();}
    }
    private void OnFrame(VideoFrame frame,Channel<VideoFrame> current) {
        lock(gate) {
            if(!accepting || frames!=current){frame.Dispose();return;}
            if(frame.Metadata.Width!=SourceFormat.Width || frame.Metadata.Height!=SourceFormat.Height || frame.Metadata.Codec!=CodecId.Bgra || frame.Buffer.Length!=SourceFormat.Width*SourceFormat.Height*4) {
                frame.Dispose();Fail(new InvalidDataException("キャプチャ形式が途中で変わりました。停止して対応形式を選び直してください。"));return;
            }
            if(!frames.Writer.TryWrite(frame)) {
                if(frames.Reader.TryRead(out var old)){old.Dispose();Metrics.Add("capture_dropped_frames");}
                if(!frames.Writer.TryWrite(frame))frame.Dispose();
            }
            Metrics.Add("capture_frames");
        }
    }
    private void Fail(Exception error,Channel<VideoFrame>? current=null) {
        lock(gate){if(current!=null && frames!=current)return;LastError=error.Message;accepting=false;frames?.Writer.TryComplete(error);}
    }
    public async IAsyncEnumerable<VideoFrame> ReadAsync([EnumeratorCancellation]CancellationToken token) {
        if(!Running || frames==null)throw new InvalidOperationException("Start capture first.");
        if(Interlocked.Exchange(ref reading,1)!=0)throw new InvalidOperationException("One capture reader allowed.");
        var channel=frames;
        try {
            while(true) {
                using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);timeout.CancelAfter(frameTimeout);
                bool available;
                try {available=await channel.Reader.WaitToReadAsync(timeout.Token);}
                catch(OperationCanceledException)when(!token.IsCancellationRequested) {
                    var error=new TimeoutException("カメラ・キャプチャ機器から5秒間映像が届きません。接続・入力信号を確認して再開してください。");
                    Fail(error,channel);throw error;
                }
                if(!available)yield break;
                if(channel.Reader.TryRead(out var frame))yield return frame;
            }
        } finally {Interlocked.Exchange(ref reading,0);}
    }
    private async Task StopCoreAsync() {
        lock(gate){accepting=false;frames?.Writer.TryComplete();}
        try {await backend.StopAsync();}
        finally {
            lock(gate){if(frames!=null)while(frames.Reader.TryRead(out var frame))frame.Dispose();}
            await base.StopAsync();
        }
    }
    public override async ValueTask StopAsync() {
        await lifecycle.WaitAsync();try{await StopCoreAsync();}finally{lifecycle.Release();}
    }
}
