namespace Dragonet.Sdk;

// Optional v1 extension. Device IDs and format IDs, rather than display names, are persisted.
public sealed record VideoCaptureDevice(string Id,string Name) {
    public override string ToString()=>Name;
}
public sealed record VideoCaptureFormat(string Id,int Width,int Height,uint FrameRateNumerator,uint FrameRateDenominator,string Subtype) {
    public double FrameRate=>FrameRateDenominator==0?0:(double)FrameRateNumerator/FrameRateDenominator;
    public int NominalFps=>(int)Math.Ceiling(FrameRate);
    public bool IsSupported=>Width>=16 && Width<=3840 && Height>=16 && Height<=2160 && (Width&1)==0 && (Height&1)==0 && FrameRate>=1 && FrameRate<=60;
    public override string ToString()=>$"{Width}×{Height} / {FrameRate:0.###}fps / {Subtype}";
}
public interface IVideoCaptureInput : IInputPlugin {
    VideoFormat SourceFormat {get;}
    Task<IReadOnlyList<VideoCaptureDevice>> GetDevicesAsync(CancellationToken token=default);
    Task<IReadOnlyList<VideoCaptureFormat>> GetFormatsAsync(string deviceId,CancellationToken token=default);
}
