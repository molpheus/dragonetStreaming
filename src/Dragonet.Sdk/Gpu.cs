namespace Dragonet.Sdk;

// Borrowed pointers are valid only inside UseTexture. Implementations retain the
// decoder surface and device, and serialize immediate-context work with decode.
public readonly record struct D3D11Texture(nint Texture,int ArraySlice,int Width,int Height,bool Bt709=false,bool FullRange=false);
public interface ID3D11VideoBuffer : IVideoBuffer {
    void UseTexture(Action<D3D11Texture> action);
}
public interface IGpuVideoOutput { bool AcceptsGpuTextures=>true; }
public sealed class GpuDeviceLostException(string message,Exception? inner=null):Exception(message,inner);
public sealed record CodecProbeResult(string Codec,string Mode,bool Available,string Detail,double Milliseconds);
public interface ICodecProbe {
    Task<IReadOnlyList<CodecProbeResult>> ProbeAsync(string nativePath,CancellationToken token=default);
}
