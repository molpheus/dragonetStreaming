using System.Diagnostics;
using Dragonet.Sdk;
using FFmpeg.AutoGen;
namespace Dragonet.Codec.FFmpeg;
public sealed partial class FfmpegCodec : PluginBase,ICodecPlugin,ICodecProbe,IProcessingTelemetry {
    public event Action<ProcessingTiming>? ProcessingMeasured;
    private void Measure(string stage,long start)=>ProcessingMeasured?.Invoke(new(stage,Stopwatch.GetElapsedTime(start).TotalMilliseconds));
    private nint encoder,decoder,input,output,packet,encodeScale,decodeScale,hwFrame;
    private CodecId decodeCodec;private string decoderMode="software";private int decoderThreads=1,encoderThreads=1;
    private EncoderTuning tuning=new();
    public override PluginInfo Info=>new("codec.ffmpeg","FFmpeg 8.1 / libavcodec","1.0.0");
    // Native presence is validated at initialization; hardware is validated by avcodec_open2.
    public override IReadOnlyList<Capability> Capabilities=>[new("H.264 / H.265",true,"Native FFmpeg 8.1 libraries required; availability verified at start"),
        new("Software encode/decode",true,"libx264 / libx265 when included in native build"),new("GPU encoding",true,"Explicit NVENC/QSV/AMF selection; start fails if unavailable"),
        new("D3D11VA decode",OperatingSystem.IsWindows(),"GPU decode with CPU readback or retained D3D11 texture for direct GPU preview"),new("B-frames/lookahead",false,"Initial one-frame API requires B=0 and lookahead=0")];
    public override ValueTask InitializeAsync(PluginSettings settings,CancellationToken token=default) {
        if(!int.TryParse(settings.Get("encoderThreads","1"),out int encodeThreads) || encodeThreads<0 || encodeThreads>64)
            throw new ArgumentOutOfRangeException("encoderThreads","Encoder threads must be 0 (auto) or 1..64.");
        if(!int.TryParse(settings.Get("decoderThreads","1"),out int threads) || threads<0 || threads>64)
            throw new ArgumentOutOfRangeException("decoderThreads","Decoder threads must be 0 (auto) or 1..64.");
        var requestedTuning=EncoderTuning.FromSettings(settings);
        requestedTuning.Validate(settings.Int("bitrate",8_000_000));
        if(settings.Format.Codec is not(CodecId.H264 or CodecId.H265))throw new NotSupportedException("FFmpeg codec plugin requires H264 or H265. Select codec.royaltyfree for AV1/VP8/VP9.");
        NativeRuntime.Load(settings.Get("nativePath"));
        tuning=requestedTuning;
        decoderThreads=threads;
        encoderThreads=encodeThreads;
        decoderMode=settings.Get("decoder","software");
        if(decoderMode is not("software" or "d3d11va" or "d3d11va-direct"))throw new NotSupportedException("Decoder must be software, d3d11va or d3d11va-direct.");
        if(decoderMode.StartsWith("d3d11va") && !OperatingSystem.IsWindows())throw new PlatformNotSupportedException("D3D11VA requires Windows.");
        if(settings.Int("bframes",0)!=0 || settings.Int("lookahead",0)!=0)throw new NotSupportedException("B-frames and lookahead must be zero.");
        if(settings.Int("bitrate",8_000_000)<100_000 || settings.Int("bitrate",8_000_000)>800_000_000)throw new ArgumentOutOfRangeException(nameof(settings));
        return base.InitializeAsync(settings,token);
    }
    public override async ValueTask StartAsync(CancellationToken token=default) {
        if(Running)throw new InvalidOperationException("Already started.");
        try {if(Settings.Get("role")=="encode")await Task.Run(EnsureEncoder,token);await base.StartAsync(token);}
        catch(Exception e){LastError=e.Message;throw;}
    }
    private unsafe void EnsureEncoder() {
        if(encoder!=0)return;var format=Settings.Format;
        string name=Settings.Get("encoder",format.Codec==CodecId.H265?"libx265":"libx264");
        if(OperatingSystem.IsWindows() && name.EndsWith("_amf")) {
            if(!System.Runtime.InteropServices.NativeLibrary.TryLoad("amfrt64.dll",out nint amf))throw new NotSupportedException("AMD AMF runtime (amfrt64.dll) is not installed.");
            System.Runtime.InteropServices.NativeLibrary.Free(amf);
        }
        var codec=ffmpeg.avcodec_find_encoder_by_name(name);if(codec==null)throw new NotSupportedException($"Encoder not installed: {name}");
        if(codec->id!=(format.Codec==CodecId.H265?AVCodecID.AV_CODEC_ID_HEVC:AVCodecID.AV_CODEC_ID_H264))throw new InvalidOperationException("Selected encoder and codec disagree.");
        var ctx=ffmpeg.avcodec_alloc_context3(codec);if(ctx==null)throw new OutOfMemoryException();
        encoder=(nint)ctx;ctx->width=format.Width;ctx->height=format.Height;ctx->pix_fmt=AVPixelFormat.AV_PIX_FMT_YUV420P;
        ctx->time_base=new AVRational{num=1,den=format.Fps};ctx->framerate=new AVRational{num=format.Fps,den=1};
        ctx->bit_rate=Settings.Int("bitrate",8_000_000);ctx->gop_size=tuning.GopFrames==0?Math.Max(1,format.Fps/2):tuning.GopFrames;ctx->max_b_frames=0;ctx->thread_count=1;
        ctx->rc_max_rate=tuning.MaxBitrate;ctx->rc_buffer_size=tuning.VbvBufferSize;
        AVDictionary* opts=null;
        try {
            if(name=="libx264") {
                ctx->thread_count=encoderThreads;ctx->thread_type=ffmpeg.FF_THREAD_SLICE;
                ffmpeg.av_dict_set(&opts,"preset",tuning.Preset,0);ffmpeg.av_dict_set(&opts,"tune","zerolatency",0);
                ffmpeg.av_dict_set(&opts,"x264-params","repeat-headers=1:scenecut=0:rc-lookahead=0:sync-lookahead=0:sliced-threads=1",0);
            }
            else if(name=="libx265") {
                // Keep one frame in flight; parallelize CTU rows through the worker pool.
                string pool=encoderThreads==1?"none":encoderThreads==0?"*":encoderThreads.ToString(System.Globalization.CultureInfo.InvariantCulture);
                ffmpeg.av_dict_set(&opts,"preset",tuning.Preset,0);ffmpeg.av_dict_set(&opts,"tune","zerolatency",0);
                ffmpeg.av_dict_set(&opts,"x265-params",$"repeat-headers=1:bframes=0:rc-lookahead=0:pools={pool}:frame-threads=1:wpp={(encoderThreads==1?0:1)}:log-level=error",0);
            }
            else if(name.EndsWith("_nvenc",StringComparison.Ordinal)){ctx->pix_fmt=AVPixelFormat.AV_PIX_FMT_NV12;ffmpeg.av_dict_set(&opts,"preset","p1",0);ffmpeg.av_dict_set(&opts,"tune","ull",0);ffmpeg.av_dict_set(&opts,"zerolatency","1",0);ffmpeg.av_dict_set(&opts,"rc-lookahead","0",0);ffmpeg.av_dict_set(&opts,"delay","0",0);}
            else if(name.EndsWith("_qsv",StringComparison.Ordinal)){ctx->pix_fmt=AVPixelFormat.AV_PIX_FMT_NV12;ffmpeg.av_dict_set(&opts,"async_depth","1",0);ffmpeg.av_dict_set(&opts,name.StartsWith("hevc_")?"look_ahead_depth":"look_ahead","0",0);}
            else if(name.EndsWith("_amf",StringComparison.Ordinal)){ctx->pix_fmt=AVPixelFormat.AV_PIX_FMT_NV12;ffmpeg.av_dict_set(&opts,"usage","ultralowlatency",0);}
            else throw new NotSupportedException("Unsupported encoder settings; use libx264/libx265 or *_nvenc/qsv/amf.");
            NativeRuntime.Check(ffmpeg.avcodec_open2(ctx,codec,&opts));
            if(opts!=null)throw new InvalidOperationException("FFmpeg did not accept all low-latency options.");
            input=(nint)ffmpeg.av_frame_alloc();packet=(nint)ffmpeg.av_packet_alloc();if(input==0 || packet==0)throw new OutOfMemoryException();
            var f=(AVFrame*)input;f->width=format.Width;f->height=format.Height;f->format=(int)ctx->pix_fmt;NativeRuntime.Check(ffmpeg.av_frame_get_buffer(f,32));
            encodeScale=(nint)ffmpeg.sws_getContext(format.Width,format.Height,AVPixelFormat.AV_PIX_FMT_BGRA,format.Width,format.Height,ctx->pix_fmt,(int)SwsFlags.SWS_FAST_BILINEAR,null,null,null);
            if(encodeScale==0)throw new InvalidOperationException("Pixel converter unavailable.");
        } catch {FreeEncoder();throw;} finally {ffmpeg.av_dict_free(&opts);}
    }
    public ValueTask<VideoFrame?> EncodeAsync(VideoFrame raw,CancellationToken token) {
        token.ThrowIfCancellationRequested();long start=Stopwatch.GetTimestamp();
        try {var f=Encode(raw);Metrics.Add("encoded_frames");if(Settings.Get("encoder").EndsWith("_nvenc") || Settings.Get("encoder").EndsWith("_qsv") || Settings.Get("encoder").EndsWith("_amf")){Metrics.Add("gpu_encoded_frames");Metrics.Add("gpu_upload_frames");}Metrics.Time("encode_ms",Stopwatch.GetElapsedTime(start).TotalMilliseconds);Measure("codec_total",start);return ValueTask.FromResult<VideoFrame?>(f);}
        catch(Exception e){LastError=e.Message;throw;}
    }
    private unsafe VideoFrame Encode(VideoFrame raw) {
        if(raw.Buffer.Kind!=MemoryKind.Cpu || raw.Metadata.Codec!=CodecId.Bgra || raw.Metadata.Width!=Settings.Format.Width || raw.Metadata.Height!=Settings.Format.Height || raw.Buffer.Length!=Settings.Format.Width*Settings.Format.Height*4)throw new ArgumentException("Matching BGRA CPU input required.");
        EnsureEncoder();var f=(AVFrame*)input;var ctx=(AVCodecContext*)encoder;var p=(AVPacket*)packet;
        NativeRuntime.Check(ffmpeg.av_frame_make_writable(f));
        long colorAt=Stopwatch.GetTimestamp();
        fixed(byte* src=raw.Buffer.CpuMemory.Span) {
            byte*[] sources=[src,null,null,null];int[] strides=[raw.Metadata.Width*4,0,0,0];
            if(ffmpeg.sws_scale((SwsContext*)encodeScale,sources,strides,0,raw.Metadata.Height,f->data,f->linesize)!=raw.Metadata.Height)throw new InvalidOperationException("Incomplete color conversion.");
        }
        Measure("codec_color_convert",colorAt);
        long encodeAt=Stopwatch.GetTimestamp();
        f->pts=checked((long)raw.Metadata.FrameId);NativeRuntime.Check(ffmpeg.avcodec_send_frame(ctx,f));
        NativeRuntime.Check(ffmpeg.avcodec_receive_packet(ctx,p));
        Measure("video_encode",encodeAt);
        try {
            if(p->size<=0 || p->size>8*1024*1024)throw new InvalidOperationException("Encoded packet exceeds transport limit.");
            var b=new PooledBuffer(p->size);new ReadOnlySpan<byte>(p->data,p->size).CopyTo(b.CpuMemory.Span);
            return new(b,raw.Metadata with{Codec=Settings.Format.Codec,Keyframe=(p->flags&ffmpeg.AV_PKT_FLAG_KEY)!=0});
        } finally {ffmpeg.av_packet_unref(p);}
    }
    private unsafe void EnsureDecoder(CodecId id) {
        if(decoder!=0 && decodeCodec==id)return;FreeDecoder();decodeCodec=id;
        var codec=ffmpeg.avcodec_find_decoder(id==CodecId.H265?AVCodecID.AV_CODEC_ID_HEVC:AVCodecID.AV_CODEC_ID_H264);
        if(codec==null)throw new NotSupportedException("Decoder absent.");
        var ctx=ffmpeg.avcodec_alloc_context3(codec);if(ctx==null)throw new OutOfMemoryException();decoder=(nint)ctx;ctx->thread_count=decoderThreads;
        // Frame threading buffers future frames and breaks the one-frame, low-delay contract.
        ctx->thread_type=ffmpeg.FF_THREAD_SLICE;
        ctx->max_pixels=3840*2160;ctx->flags|=ffmpeg.AV_CODEC_FLAG_LOW_DELAY;
        try {
            if(decoderMode.StartsWith("d3d11va")){NativeRuntime.Check(ffmpeg.av_hwdevice_ctx_create(&ctx->hw_device_ctx,AVHWDeviceType.AV_HWDEVICE_TYPE_D3D11VA,null,null,0));ctx->get_format=hardwareFormat;}
            NativeRuntime.Check(ffmpeg.avcodec_open2(ctx,codec,null));
            output=(nint)ffmpeg.av_frame_alloc();hwFrame=(nint)ffmpeg.av_frame_alloc();if(output==0 || hwFrame==0)throw new OutOfMemoryException();
        } catch {FreeDecoder();throw;}
    }
    public ValueTask<VideoFrame?> DecodeAsync(VideoFrame encoded,CancellationToken token) {
        token.ThrowIfCancellationRequested();long start=Stopwatch.GetTimestamp();
        try {var frame=Decode(encoded);if(frame!=null)Metrics.Add("decoded_frames");Metrics.Time("decode_ms",Stopwatch.GetElapsedTime(start).TotalMilliseconds);Measure("codec_total",start);return ValueTask.FromResult(frame);}
        catch(Exception e){LastError=e.Message;throw;}
    }
    private unsafe VideoFrame? Decode(VideoFrame encoded) {
        if(encoded.Metadata.Codec is not (CodecId.H264 or CodecId.H265))throw new NotSupportedException("H.264/H.265 only.");
        long decodeAt=Stopwatch.GetTimestamp();
        EnsureDecoder(encoded.Metadata.Codec);var ctx=(AVCodecContext*)decoder;var p=ffmpeg.av_packet_alloc();if(p==null)throw new OutOfMemoryException();
        try {
            NativeRuntime.Check(ffmpeg.av_new_packet(p,encoded.Buffer.Length));encoded.Buffer.CpuMemory.Span.CopyTo(new Span<byte>(p->data,p->size));
            p->pts=checked((long)encoded.Metadata.FrameId);NativeRuntime.Check(ffmpeg.avcodec_send_packet(ctx,p));
        } finally {ffmpeg.av_packet_free(&p);}
        var f=(AVFrame*)output;ffmpeg.av_frame_unref(f);int status=ffmpeg.avcodec_receive_frame(ctx,f);
        Measure("video_decode",decodeAt);
        if(status==ffmpeg.AVERROR(ffmpeg.EAGAIN))return null;NativeRuntime.Check(status);
        try {
            if(f->width!=encoded.Metadata.Width || f->height!=encoded.Metadata.Height)throw new InvalidOperationException($"Decoded dimensions disagree with packet metadata: decoded {f->width}x{f->height}, configured {encoded.Metadata.Width}x{encoded.Metadata.Height}, SSRC {encoded.Metadata.StreamId}, frame {encoded.Metadata.FrameId}. Re-import the current sender SDP and check the RTP destination port.");
            if((AVPixelFormat)f->format==AVPixelFormat.AV_PIX_FMT_D3D11) {
                Metrics.Add("gpu_decoded_frames");
                if(decoderMode=="d3d11va-direct"){Metrics.Add("gpu_texture_frames");return new(new D3D11Buffer(f),encoded.Metadata with{Codec=CodecId.Bgra});}
                long transferAt=Stopwatch.GetTimestamp();
                var cpu=(AVFrame*)hwFrame;ffmpeg.av_frame_unref(cpu);NativeRuntime.Check(ffmpeg.av_hwframe_transfer_data(cpu,f,0));f=cpu;Metrics.Add("gpu_readback_frames");
                Measure("gpu_readback",transferAt);
            } else if(decoderMode.StartsWith("d3d11va"))throw new InvalidOperationException("Requested GPU decoding fell back to CPU; select software explicitly.");
            long colorAt=Stopwatch.GetTimestamp();
            decodeScale=(nint)ffmpeg.sws_getCachedContext((SwsContext*)decodeScale,f->width,f->height,(AVPixelFormat)f->format,f->width,f->height,AVPixelFormat.AV_PIX_FMT_BGRA,(int)SwsFlags.SWS_FAST_BILINEAR,null,null,null);
            if(decodeScale==0)throw new InvalidOperationException("Pixel converter unavailable.");
            var b=new PooledBuffer(checked(f->width*f->height*4));
            try {fixed(byte* dst=b.CpuMemory.Span) {
                byte*[] dest=[dst,null,null,null];int[] strides=[f->width*4,0,0,0];
                if(ffmpeg.sws_scale((SwsContext*)decodeScale,f->data,f->linesize,0,f->height,dest,strides)!=f->height)throw new InvalidOperationException("Incomplete decoded frame.");
            }
            Measure("codec_color_convert",colorAt);
            Metrics.Add("cpu_bgra_bytes",b.Length);return new(b,encoded.Metadata with {Codec=CodecId.Bgra});}catch{b.Dispose();throw;}
        } finally {ffmpeg.av_frame_unref((AVFrame*)output);}
    }
    public ValueTask ResetDecoderAsync() {FreeDecoder();Metrics.Add("decoder_resets");return ValueTask.CompletedTask;}
    private unsafe void FreeEncoder() {
        var c=(AVCodecContext*)encoder;ffmpeg.avcodec_free_context(&c);encoder=0;
        var f=(AVFrame*)input;ffmpeg.av_frame_free(&f);input=0;var p=(AVPacket*)packet;ffmpeg.av_packet_free(&p);packet=0;
        if(encodeScale!=0)ffmpeg.sws_freeContext((SwsContext*)encodeScale);encodeScale=0;
    }
    private unsafe void FreeDecoder() {
        var c=(AVCodecContext*)decoder;ffmpeg.avcodec_free_context(&c);decoder=0;
        var f=(AVFrame*)output;ffmpeg.av_frame_free(&f);output=0;var h=(AVFrame*)hwFrame;ffmpeg.av_frame_free(&h);hwFrame=0;
        if(decodeScale!=0)ffmpeg.sws_freeContext((SwsContext*)decodeScale);decodeScale=0;
    }
    public override async ValueTask StopAsync() {if(encoder!=0)FreeEncoder();if(decoder!=0)FreeDecoder();await base.StopAsync();}
}
