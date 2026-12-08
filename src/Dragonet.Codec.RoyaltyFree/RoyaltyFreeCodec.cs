using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using Dragonet.Sdk;

namespace Dragonet.Codec.RoyaltyFree;

public sealed class RoyaltyFreeCodec : PluginBase, ICodecPlugin, IProcessingTelemetry {
    private nint context;
    private bool encode;
    private VideoFormat? activeFormat;
    private int encoderThreads, decoderThreads, bitrate, gop;
    public override PluginInfo Info => new("codec.royaltyfree", "AV1 / VP8 / VP9 (libaom / libvpx, FFmpeg不要)", "1.0.0");
    public override IReadOnlyList<Capability> Capabilities => [
        new("AV1 / VP8 / VP9", true, "DragonetRoyaltyFree native library required; validated at start"),
        new("CPU realtime", true, "8-bit BT.601 limited-range I420, zero lookahead, CBR target; alpha discarded"),
        new("GPU / RTP", false, "Use software and transport.udp; existing RTP packetizers support H264/H265 only")];
    public event Action<ProcessingTiming>? ProcessingMeasured;
    public static string NativeVersions => Marshal.PtrToStringUTF8(Native.Versions()) ?? "unknown";

    public override ValueTask InitializeAsync(PluginSettings settings, CancellationToken token = default) {
        if (Running) throw new InvalidOperationException("Stop codec before initializing.");
        settings.Format.Validate();
        if (settings.Format.Codec is not (CodecId.Vp8 or CodecId.Vp9 or CodecId.Av1))
            throw new NotSupportedException("Royalty-free codec requires Vp8, Vp9 or Av1.");
        if (settings.Get("role") is not ("encode" or "decode")) throw new ArgumentException("role must be encode or decode.");
        if (settings.Get("decoder", "software") != "software") throw new NotSupportedException("AV1/VP8/VP9 currently use software decoding.");
        var tuning = EncoderTuning.FromSettings(settings);
        tuning.Validate(settings.Int("bitrate", 8_000_000));
        if (tuning.MaxBitrate != 0 || tuning.VbvBufferSize != 0)
            throw new NotSupportedException("AV1/VP8/VP9 use a fixed 100ms CBR buffer; set maxBitrate and vbvBufferSize to 0.");
        if (settings.Int("bframes", 0) != 0 || settings.Int("lookahead", 0) != 0)
            throw new NotSupportedException("Realtime codec requires zero lookahead and B-frames.");
        int requestedBitrate = settings.Int("bitrate", 8_000_000);
        if (requestedBitrate is < 100_000 or > 800_000_000) throw new ArgumentOutOfRangeException("bitrate");
        int txThreads = ReadThreads(settings, "encoderThreads"), rxThreads = ReadThreads(settings, "decoderThreads");
        Destroy();
        encode = settings.Get("role") == "encode"; bitrate = requestedBitrate;
        encoderThreads = txThreads; decoderThreads = rxThreads;
        gop = tuning.GopFrames == 0 ? Math.Max(1, settings.Format.Fps / 2) : tuning.GopFrames;
        return base.InitializeAsync(settings, token);
    }

    private static int ReadThreads(PluginSettings settings, string key) {
        if (!int.TryParse(settings.Get(key, "1"), out int value) || value is < 0 or > 64)
            throw new ArgumentOutOfRangeException(key, "Threads must be 0 (auto) or 1..64.");
        return value == 0 ? Math.Clamp(Environment.ProcessorCount, 1, 64) : value;
    }

    public override async ValueTask StartAsync(CancellationToken token = default) {
        if (Running) throw new InvalidOperationException("Already started.");
        token.ThrowIfCancellationRequested();
        try {
            if (Native.Abi() != 1) throw new NotSupportedException("DragonetRoyaltyFree native ABI mismatch; rebuild native codecs.");
            // Decoder dimensions arrive in DNET metadata and can differ from local UI settings.
            if (encode) await Task.Run(() => EnsureContext(Settings.Format), token);
            await base.StartAsync(token);
        } catch (Exception e) { Destroy(); LastError = e.Message; throw; }
    }

    private void EnsureContext(VideoFormat format) {
        if (context != 0 && activeFormat == format) return;
        Destroy();
        var error = new StringBuilder(2048);
        context = Native.Create((int)format.Codec, encode ? 1 : 0, format.Width, format.Height, format.Fps,
            bitrate, encode ? encoderThreads : decoderThreads, gop, error, error.Capacity);
        if (context == 0) throw new IOException($"{format.Codec} initialization failed: {error}");
        activeFormat = format;
    }

    public ValueTask<VideoFrame?> EncodeAsync(VideoFrame raw, CancellationToken token) => Process(raw, true, token);
    public ValueTask<VideoFrame?> DecodeAsync(VideoFrame encoded, CancellationToken token) => Process(encoded, false, token);

    private unsafe ValueTask<VideoFrame?> Process(VideoFrame input, bool encoding, CancellationToken token) {
        token.ThrowIfCancellationRequested();
        if (!Running || encode != encoding) throw new InvalidOperationException("Codec not started in the required role.");
        long started = Stopwatch.GetTimestamp();
        try {
            var metadata = input.Metadata;
            var format = new VideoFormat(metadata.Width, metadata.Height, metadata.Fps, Settings.Format.Codec);
            format.Validate();
            if (input.Buffer.Kind != MemoryKind.Cpu || metadata.Codec != (encoding ? CodecId.Bgra : Settings.Format.Codec))
                throw new ArgumentException("Unexpected input memory or codec.");
            if (encoding && (format != Settings.Format || input.Buffer.Length != format.Width * format.Height * 4))
                throw new ArgumentException("Matching BGRA dimensions and length required.");
            if (!encoding && input.Buffer.Length > 8 * 1024 * 1024) throw new ArgumentException("Encoded frame exceeds 8 MiB.");
            EnsureContext(format);
            int result, length, key; nint bytes;
            fixed (byte* data = input.Buffer.CpuMemory.Span)
                result = Native.Process(context, data, input.Buffer.Length, checked((long)metadata.FrameId), out bytes, out length, out key);
            if (result < 0) throw new IOException(Marshal.PtrToStringUTF8(Native.Error(context)) ?? "Native codec failed.");
            if (result == 0) return ValueTask.FromResult<VideoFrame?>(null);
            if (bytes == 0 || length <= 0 || (encoding ? length > 8 * 1024 * 1024 : length != format.Width * format.Height * 4))
                throw new IOException("Native codec returned an invalid frame.");
            var buffer = new PooledBuffer(length);
            try { new ReadOnlySpan<byte>((void*)bytes, length).CopyTo(buffer.CpuMemory.Span); }
            catch { buffer.Dispose(); throw; }
            Metrics.Add(encoding ? "encoded_frames" : "decoded_frames");
            Metrics.Add(encoding ? "encoded_bytes" : "decoded_bytes", length);
            double milliseconds = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            Metrics.Time(encoding ? "encode_ms" : "decode_ms", milliseconds);
            ProcessingMeasured?.Invoke(new("codec_total", milliseconds));
            return ValueTask.FromResult<VideoFrame?>(new VideoFrame(buffer, metadata with {
                Codec = encoding ? Settings.Format.Codec : CodecId.Bgra, Keyframe = encoding ? key != 0 : metadata.Keyframe }));
        } catch (Exception e) { LastError = e.Message; throw; }
    }

    private void Destroy() { if (context != 0) { Native.Destroy(context); context = 0; } activeFormat = null; }
    public ValueTask ResetDecoderAsync() { if (encode) throw new InvalidOperationException("Not a decoder."); Destroy(); return ValueTask.CompletedTask; }
    public override async ValueTask StopAsync() { Destroy(); await base.StopAsync(); }

    private static class Native {
        private const string Library = "DragonetRoyaltyFree";
        static Native() => NativeLibrary.SetDllImportResolver(typeof(Native).Assembly, Resolve);
        private static nint Resolve(string name, Assembly assembly, DllImportSearchPath? searchPath) {
            if (name != Library) return 0;
            string filename = OperatingSystem.IsWindows() ? Library + ".dll" : "lib" + Library + ".so";
            string directory = Environment.GetEnvironmentVariable("DRAGONET_ROYALTYFREE_NATIVE")
                ?? Path.Combine(Path.GetDirectoryName(assembly.Location)!, "native");
            return NativeLibrary.Load(Path.Combine(Path.GetFullPath(directory), filename));
        }
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl, EntryPoint = "drf_abi")] internal static extern int Abi();
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl, EntryPoint = "drf_versions")] internal static extern nint Versions();
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl, EntryPoint = "drf_create", CharSet = CharSet.Ansi)]
        internal static extern nint Create(int codec, int encode, int w, int h, int fps, int bitrate, int threads, int gop, StringBuilder error, int errorSize);
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl, EntryPoint = "drf_destroy")] internal static extern void Destroy(nint context);
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl, EntryPoint = "drf_error")] internal static extern nint Error(nint context);
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl, EntryPoint = "drf_process")]
        internal static extern unsafe int Process(nint context, byte* data, int length, long pts, out nint output, out int outputLength, out int key);
    }
}
