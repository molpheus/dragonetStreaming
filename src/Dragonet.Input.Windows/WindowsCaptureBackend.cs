using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using Dragonet.Sdk;
using Windows.Graphics.Imaging;
using Windows.Media.Capture;
using Windows.Media.Capture.Frames;
using Windows.Media.MediaProperties;
namespace Dragonet.Input.Windows;

internal sealed class WindowsCaptureBackend : ICaptureBackend {
    private readonly object gate=new();
    private MediaCapture? capture;
    private MediaFrameReader? reader;
    private Action<VideoFrame>? publish;
    private Action<Exception>? failed;
    private VideoCaptureFormat? activeFormat;
    private ulong frameId;
    public async Task<IReadOnlyList<VideoCaptureDevice>> GetDevicesAsync(CancellationToken token) {
        var groups=await MediaFrameSourceGroup.FindAllAsync().AsTask(token);
        return groups.SelectMany(g=>g.SourceInfos.Where(s=>s.SourceKind==MediaFrameSourceKind.Color && s.MediaStreamType is MediaStreamType.VideoRecord or MediaStreamType.VideoPreview)
            .Select(s=>new VideoCaptureDevice(s.Id,$"{g.DisplayName} ({s.MediaStreamType})"))).DistinctBy(d=>d.Id).ToArray();
    }
    private static async Task<(MediaCapture Capture,MediaFrameSource Source)> OpenAsync(string device,CancellationToken token) {
        var groups=await MediaFrameSourceGroup.FindAllAsync().AsTask(token);
        var group=groups.FirstOrDefault(g=>g.SourceInfos.Any(s=>s.Id==device))??throw new InvalidOperationException("選択したキャプチャ機器が取り外されています。");
        var media=new MediaCapture();
        try {
            await media.InitializeAsync(new MediaCaptureInitializationSettings {
                SourceGroup=group,SharingMode=MediaCaptureSharingMode.ExclusiveControl,
                StreamingCaptureMode=StreamingCaptureMode.Video,MemoryPreference=MediaCaptureMemoryPreference.Cpu
            }).AsTask(token);
            if(!media.FrameSources.TryGetValue(device,out var source))throw new NotSupportedException("選択した映像ソースを開けません。");
            return(media,source);
        }catch(UnauthorizedAccessException e){media.Dispose();throw new UnauthorizedAccessException("カメラへのアクセスが許可されていません。Windowsのカメラ設定を確認してください。",e);}
        catch{media.Dispose();throw;}
    }
    private static VideoCaptureFormat Describe(MediaFrameFormat format) {
        var v=format.VideoFormat;var r=format.FrameRate;
        return new($"{v.Width}x{v.Height}@{r.Numerator}/{r.Denominator}:{format.Subtype}",(int)v.Width,(int)v.Height,r.Numerator,r.Denominator,format.Subtype);
    }
    public async Task<IReadOnlyList<VideoCaptureFormat>> GetFormatsAsync(string device,CancellationToken token) {
        var opened=await OpenAsync(device,token);using var media=opened.Capture;
        // MediaFrameReader does not decode MJPEG into SoftwareBitmap on all drivers.
        // Offer the CPU-compatible formats this plugin handles, rather than unusable compressed modes.
        return opened.Source.SupportedFormats.Select(Describe).Where(f=>f.IsSupported &&
            (f.Subtype.Equals("NV12",StringComparison.OrdinalIgnoreCase) || f.Subtype.Equals("YUY2",StringComparison.OrdinalIgnoreCase) || f.Subtype.Equals("BGRA8",StringComparison.OrdinalIgnoreCase))).DistinctBy(f=>f.Id)
            .OrderBy(f=>f.Width).ThenBy(f=>f.Height).ThenBy(f=>f.FrameRate).ThenBy(f=>f.Subtype).ToArray();
    }
    public async Task StartAsync(string device,VideoCaptureFormat format,Action<VideoFrame> frame,Action<Exception> error,CancellationToken token) {
        try {
            var opened=await OpenAsync(device,token);capture=opened.Capture;
            capture.Failed+=OnFailed;
            var selected=opened.Source.SupportedFormats.FirstOrDefault(f=>Describe(f).Id==format.Id)
                ??throw new NotSupportedException("キャプチャ機器の対応形式が変わりました。機器一覧を更新してください。");
            await opened.Source.SetFormatAsync(selected).AsTask(token);
            reader=await capture.CreateFrameReaderAsync(opened.Source,MediaEncodingSubtypes.Bgra8).AsTask(token);
            reader.AcquisitionMode=MediaFrameReaderAcquisitionMode.Realtime;
            lock(gate){activeFormat=format;publish=frame;failed=error;frameId=0;}
            reader.FrameArrived+=OnFrame;
            var status=await reader.StartAsync().AsTask(token);
            if(status!=MediaFrameReaderStartStatus.Success)throw new InvalidOperationException($"キャプチャを開始できません: {status}。別の対応形式（NV12など）または機器の使用状況を確認してください。");
        }catch{await StopAsync();throw;}
    }
    private void OnFailed(MediaCapture sender,MediaCaptureFailedEventArgs args) {
        lock(gate){if(ReferenceEquals(sender,capture))failed?.Invoke(new IOException($"キャプチャ機器が停止しました: {args.Message} (0x{args.Code:X8})"));}
    }
    private void OnFrame(MediaFrameReader sender,MediaFrameArrivedEventArgs args) {
        lock(gate) {
            if(publish==null || activeFormat==null || !ReferenceEquals(sender,reader))return;
            try {
                using var frame=sender.TryAcquireLatestFrame();if(frame==null)return;
                using var bitmap=frame.VideoMediaFrame?.SoftwareBitmap;
                if(bitmap==null)throw new NotSupportedException("キャプチャ機器からCPU映像を取得できません。");
                if(bitmap.PixelWidth!=activeFormat.Width || bitmap.PixelHeight!=activeFormat.Height)throw new InvalidDataException("キャプチャの解像度が途中で変わりました。");
                using var converted=bitmap.BitmapPixelFormat==BitmapPixelFormat.Bgra8?null:SoftwareBitmap.Convert(bitmap,BitmapPixelFormat.Bgra8,BitmapAlphaMode.Ignore);
                var buffer=new PooledBuffer(checked(bitmap.PixelWidth*bitmap.PixelHeight*4));
                try {
                    if(!MemoryMarshal.TryGetArray<byte>(buffer.CpuMemory,out var memory))throw new InvalidOperationException("CPU capture buffer must be array backed.");
                    (converted??bitmap).CopyToBuffer(memory.Array!.AsBuffer(memory.Offset,memory.Count));
                    // SystemRelativeTime is QPC time in 100ns units, shared with WASAPI's clock.
                    long timestamp=frame.SystemRelativeTime is {} time?checked((long)((Int128)time.Ticks*Stopwatch.Frequency/TimeSpan.TicksPerSecond)):Stopwatch.GetTimestamp();
                    publish(new(buffer,new(1,++frameId,timestamp,CodecId.Bgra,true,activeFormat.Width,activeFormat.Height,activeFormat.NominalFps)));
                }catch{buffer.Dispose();throw;}
            }catch(Exception e){failed?.Invoke(e);}
        }
    }
    public async Task StopAsync() {
        // Clear callbacks under the same lock used by FrameArrived; no bitmap survives shutdown.
        lock(gate){publish=null;failed=null;activeFormat=null;}
        var stopping=reader;reader=null;
        try {if(stopping!=null){stopping.FrameArrived-=OnFrame;await stopping.StopAsync();}}
        finally {stopping?.Dispose();if(capture!=null){capture.Failed-=OnFailed;capture.Dispose();capture=null;}}
    }
}
