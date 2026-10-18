using System.Diagnostics;
using System.Runtime.CompilerServices;
using Dragonet.Sdk;
using FFmpeg.AutoGen;
namespace Dragonet.Codec.FFmpeg;
public sealed class AnnexBInput : PluginBase,IInputPlugin {
    public override PluginInfo Info=>new("input.annexb","H.264/H.265 Annex B file (no re-encode)","1.0.0");
    public override IReadOnlyList<Capability> Capabilities=>[new("Annex B",true,"Complete access units via libavcodec parser; FPS and dimensions configured manually"),new("Devices/OBS socket",false,"Live capture adapter pending; use Video file with audio input for MP4/MKV")];
    public bool IsCompressed=>true;public IReadOnlyList<string> Devices=>["Annex B file"];
    public override ValueTask InitializeAsync(PluginSettings settings,CancellationToken token=default) {
        NativeRuntime.Load(settings.Get("nativePath"));
        if(settings.Format.Codec is not(CodecId.H264 or CodecId.H265))throw new ArgumentException("H.264/H.265 required.");
        if(!File.Exists(settings.Get("sourcePath")))throw new FileNotFoundException("Select an Annex B input file.");
        return base.InitializeAsync(settings,token);
    }
    public async IAsyncEnumerable<VideoFrame> ReadAsync([EnumeratorCancellation]CancellationToken token) {
        using var parser=new Parser(Settings.Get("sourcePath"),Settings.Format.Codec);var clock=Stopwatch.StartNew();ulong id=0;
        while(!token.IsCancellationRequested && Running) {
            var parsed=parser.Next();if(parsed==null)yield break;
            using var held=new BufferHolder(parsed.Value.Buffer);
            double wait=id*1000.0/Settings.Format.Fps-clock.Elapsed.TotalMilliseconds;
            if(wait>0)await Task.Delay(TimeSpan.FromMilliseconds(wait),token);
            var f=Settings.Format;var frame=new VideoFrame(held.Transfer(),new(1,++id,Stopwatch.GetTimestamp(),f.Codec,parsed.Value.Key,f.Width,f.Height,f.Fps));
            Metrics.Add("input_frames");yield return frame;
        }
    }
    private sealed class BufferHolder(PooledBuffer value):IDisposable {
        private PooledBuffer? buffer=value;public PooledBuffer Transfer()=>Interlocked.Exchange(ref buffer,null)!;public void Dispose()=>buffer?.Dispose();
    }
    private sealed unsafe class Parser : IDisposable {
        private AVCodecParserContext* parser;private AVCodecContext* codec;private readonly FileStream file;
        private readonly byte[] data=new byte[65536+64];private int offset,count;private bool eof,flushed;private int accumulated;
        public Parser(string path,CodecId id) {
            file=File.OpenRead(path);int codecId=(int)(id==CodecId.H265?AVCodecID.AV_CODEC_ID_HEVC:AVCodecID.AV_CODEC_ID_H264);
            parser=ffmpeg.av_parser_init(codecId);codec=ffmpeg.avcodec_alloc_context3(null);
            if(parser==null || codec==null){Dispose();throw new NotSupportedException("FFmpeg parser unavailable.");}
        }
        public (PooledBuffer Buffer,bool Key)? Next() {
            while(true) {
                if(offset==count && !eof){count=file.Read(data,0,65536);offset=0;data.AsSpan(count,64).Clear();if(count==0)eof=true;}
                if(eof && flushed)return null;
                byte* output=null;int length=0;int used;
                fixed(byte* input=data)used=ffmpeg.av_parser_parse2(parser,codec,&output,&length,eof?null:input+offset,eof?0:count-offset,ffmpeg.AV_NOPTS_VALUE,ffmpeg.AV_NOPTS_VALUE,-1);
                NativeRuntime.Check(used);accumulated=checked(accumulated+used);if(accumulated>8*1024*1024)throw new InvalidDataException("Annex B parser input exceeds 8 MiB without an access unit.");if(eof)flushed=true;else offset+=used;
                if(length>0) {
                    if(length>8*1024*1024)throw new InvalidDataException("Annex B access unit exceeds 8 MiB.");
                    var b=new PooledBuffer(length);new ReadOnlySpan<byte>(output,length).CopyTo(b.CpuMemory.Span);
                    accumulated=0;return(b,parser->key_frame==1);
                }
                if(!eof && used==0)throw new InvalidDataException("Parser made no progress.");
            }
        }
        public void Dispose(){if(parser!=null)ffmpeg.av_parser_close(parser);parser=null;var c=codec;ffmpeg.avcodec_free_context(&c);codec=null;file.Dispose();}
    }
}
