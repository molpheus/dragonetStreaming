using System.Buffers;
using System.Diagnostics;
using System.Net;
using System.Text.Json;
namespace Dragonet.Sdk;
public enum CodecId : byte { Bgra = 0, H264 = 1, H265 = 2, Vp8 = 3, Vp9 = 4, Av1 = 5 }
public enum MemoryKind { Cpu, D3D11Texture }
public record PluginInfo(string Id, string Name, string Version, int ApiVersion = 1);
public record Capability(string Name, bool Available, string Detail);
public record VideoFormat(int Width, int Height, int Fps, CodecId Codec = CodecId.Bgra) {
    public void Validate() {
        if (Width < 16 || Height < 16 || Width > 3840 || Height > 2160 || (Width & 1) != 0 || (Height & 1) != 0 || Fps < 1 || Fps > 60)
            throw new ArgumentOutOfRangeException(nameof(Width), "Even dimensions 16..3840 × 16..2160, FPS 1..60 required.");
    }
}
public record PluginSettings(VideoFormat Format, IReadOnlyDictionary<string,string> Values) {
    public string Get(string key, string fallback = "") => Values.TryGetValue(key, out var v) ? v : fallback;
    public int Int(string key, int fallback) => int.TryParse(Get(key), out var v) ? v : fallback;
}
public record FrameMetadata(uint StreamId, ulong FrameId, long CaptureTimestamp, CodecId Codec, bool Keyframe,
    int Width, int Height, int Fps, long ReceivedTimestamp = 0);
// Exclusive ownership: producer transfers on successful return/enqueue. Consumer must Dispose.
public interface IVideoBuffer : IDisposable {
    MemoryKind Kind { get; }
    Memory<byte> CpuMemory { get; }
    nint NativeHandle { get; }
    int Length { get; }
}
public sealed class PooledBuffer : IVideoBuffer {
    private byte[]? data;
    public PooledBuffer(int length) {
        if (length < 1 || length > 3840*2160*4) throw new ArgumentOutOfRangeException(nameof(length));
        data = ArrayPool<byte>.Shared.Rent(length); Length = length; Capacity=data.Length;
    }
    public MemoryKind Kind => MemoryKind.Cpu;
    public Memory<byte> CpuMemory => (data ?? throw new ObjectDisposedException(nameof(PooledBuffer))).AsMemory(0,Length);
    public nint NativeHandle => 0;
    public int Length { get; }
    public int Capacity { get; }
    public void Dispose() { var a = Interlocked.Exchange(ref data,null); if(a != null) ArrayPool<byte>.Shared.Return(a); }
}
public sealed class VideoFrame(IVideoBuffer buffer, FrameMetadata metadata) : IDisposable {
    public IVideoBuffer Buffer { get; } = buffer;
    public FrameMetadata Metadata { get; } = metadata;
    public long QueueEnteredTimestamp { get; set; } = Stopwatch.GetTimestamp();
    public void Dispose() => Buffer.Dispose();
}
public interface IPlugin : IAsyncDisposable {
    PluginInfo Info { get; }
    IReadOnlyList<Capability> Capabilities { get; }
    string? LastError { get; }
    MetricBook Metrics { get; }
    ValueTask InitializeAsync(PluginSettings settings, CancellationToken token = default);
    ValueTask UpdateSettingsAsync(PluginSettings settings, CancellationToken token = default);
    ValueTask StartAsync(CancellationToken token = default);
    ValueTask StopAsync();
}
public interface IInputPlugin : IPlugin {
    bool IsCompressed { get; }
    IReadOnlyList<string> Devices { get; }
    IAsyncEnumerable<VideoFrame> ReadAsync(CancellationToken token);
}
public interface ICodecPlugin : IPlugin {
    ValueTask<VideoFrame?> EncodeAsync(VideoFrame raw, CancellationToken token);
    ValueTask<VideoFrame?> DecodeAsync(VideoFrame encoded, CancellationToken token);
    ValueTask ResetDecoderAsync();
}
public interface ITransportPlugin : IPlugin {
    ValueTask SendAsync(VideoFrame frame, IPEndPoint endpoint, CancellationToken token);
    IAsyncEnumerable<VideoFrame> ReceiveAsync(IPEndPoint bind, CancellationToken token);
}
public interface IOutputPlugin : IPlugin {
    // Borrowed for duration of call; output must not retain frame without its own buffer.
    ValueTask PresentAsync(VideoFrame frame, CancellationToken token);
    object? View { get; }
}
public abstract class PluginBase : IPlugin {
    protected PluginSettings Settings { get; private set; } = new(new(640,360,30),new Dictionary<string,string>());
    protected bool Running { get; private set; }
    public abstract PluginInfo Info { get; }
    public abstract IReadOnlyList<Capability> Capabilities { get; }
    public string? LastError { get; protected set; }
    public MetricBook Metrics { get; } = new();
    public virtual ValueTask InitializeAsync(PluginSettings settings, CancellationToken token = default) {
        token.ThrowIfCancellationRequested();if(Running)throw new InvalidOperationException("Stop plugin before initializing."); settings.Format.Validate(); Settings=settings; LastError=null; return ValueTask.CompletedTask;
    }
    public virtual ValueTask UpdateSettingsAsync(PluginSettings settings,CancellationToken token=default) {
        if (Running) throw new InvalidOperationException("Stop plugin before updating settings."); return InitializeAsync(settings,token);
    }
    public virtual ValueTask StartAsync(CancellationToken token=default) { token.ThrowIfCancellationRequested();if(Running)throw new InvalidOperationException("Already started."); Running=true; return ValueTask.CompletedTask; }
    public virtual ValueTask StopAsync() { Running=false; return ValueTask.CompletedTask; }
    public virtual async ValueTask DisposeAsync() { await StopAsync(); GC.SuppressFinalize(this); }
}
