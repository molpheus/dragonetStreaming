using System.Diagnostics;
using System.Runtime.CompilerServices;
using Dragonet.Sdk;
namespace Dragonet.Codec.FFmpeg;

public sealed class MediaFileInput : PluginBase,IMediaFileInput {
    private MediaFileReader? video,audio;private long epoch;private bool readingVideo,readingAudio;
    public override PluginInfo Info=>new("input.mediafile","Video file with audio (FFmpeg)","1.0.0");
    public override IReadOnlyList<Capability> Capabilities=>[new("Video + audio files",true,"MP4/MKV/MOV/WebM etc.; shared source PTS; BGRA + 48kHz 1..8ch PCM16/24; native avformat/swresample required")];
    public bool IsCompressed=>false;
    public IReadOnlyList<string> Devices=>["Video file (embedded audio)"];
    public VideoFormat SourceFormat {get;private set;}=new(640,360,30);
    public bool HasAudio {get;private set;}
    public override async ValueTask InitializeAsync(PluginSettings settings,CancellationToken token=default) {
        await base.InitializeAsync(settings,token);
        string path=settings.Get("sourcePath");if(!File.Exists(path))throw new FileNotFoundException("動画ファイルを選択してください。",path);
        NativeRuntime.LoadMedia(settings.Get("nativePath"));
        video?.Dispose();audio?.Dispose();video=audio=null;
        try {
            if(settings.Get("audioOnly")=="true") {
                audio=await Task.Run(()=>new MediaFileReader(path,true,settings.Int("decoderThreads",1),AudioPcmFormat.FromSettings(settings)),token);SourceFormat=settings.Format;HasAudio=true;return;
            }
            // Separate local demuxers prevent a delayed/B-frame video decoder
            // from holding up audio. Both use the same container time origin.
            video=await Task.Run(()=>new MediaFileReader(path,false,settings.Int("decoderThreads",1)),token);
            SourceFormat=video.Format with{Codec=settings.Format.Codec};HasAudio=video.HasAudio;
            if(HasAudio && settings.Get("audioEnabled","true")=="true")
                audio=await Task.Run(()=>new MediaFileReader(path,true,settings.Int("decoderThreads",1),AudioPcmFormat.FromSettings(settings)),token);
        }catch{video?.Dispose();audio?.Dispose();video=audio=null;throw;}
    }
    public override async ValueTask StartAsync(CancellationToken token=default) {
        if(video==null && audio==null)throw new InvalidOperationException("Initialize file input first.");
        await base.StartAsync(token);epoch=Stopwatch.GetTimestamp()+Stopwatch.Frequency/20;
    }
    private long Timestamp(long relativeUs)=>checked(epoch+(long)((Int128)Math.Max(0,relativeUs)*Stopwatch.Frequency/1_000_000));
    private async ValueTask WaitAsync(long timestamp,CancellationToken token) {
        double wait=(timestamp-Stopwatch.GetTimestamp())*1000.0/Stopwatch.Frequency;
        if(wait>0)await Task.Delay(TimeSpan.FromMilliseconds(wait),token);
        token.ThrowIfCancellationRequested();
    }
    public async IAsyncEnumerable<VideoFrame> ReadAsync([EnumeratorCancellation]CancellationToken token) {
        if(!Running || readingVideo)throw new InvalidOperationException("Start file first; one video reader allowed.");readingVideo=true;ulong id=0;
        try {
            while(Running) {
                token.ThrowIfCancellationRequested();var item=video!.NextVideo();if(item==null)yield break;
                long capture=Timestamp(item.Value.PtsUs);
                try{await WaitAsync(capture,token);}catch{item.Value.Buffer.Dispose();throw;}
                var frame=new VideoFrame(item.Value.Buffer,new(1,++id,capture,CodecId.Bgra,true,SourceFormat.Width,SourceFormat.Height,SourceFormat.Fps));
                Metrics.Add("file_video_frames");
                yield return frame;
            }
        } finally {readingVideo=false;}
    }
    public async IAsyncEnumerable<AudioPacket> ReadAudioAsync([EnumeratorCancellation]CancellationToken token) {
        if(!Running || readingAudio)throw new InvalidOperationException("Start file first; one audio reader allowed.");readingAudio=true;long nextUs=0;ulong sequence=0;
        try {
            if(audio==null)yield break;
            while(Running) {
                token.ThrowIfCancellationRequested();var item=audio.NextAudio();if(item==null)yield break;
                // Establish the audio master at file time zero even if the
                // actual audio track starts later; preserve that offset as silence.
                while(nextUs+5_000<=item.TimestampUs) {
                    long silent=Timestamp(nextUs);await WaitAsync(silent,token);
                    yield return new(0,++sequence,AudioFormat.ToMicroseconds(silent,Stopwatch.Frequency),Stopwatch.Frequency,new byte[AudioPcmFormat.FromSettings(Settings).PacketBytes]){Format=AudioPcmFormat.FromSettings(Settings)};
                    nextUs+=5_000;Metrics.Add("file_audio_silence_packets");
                }
                long capture=Timestamp(item.TimestampUs);await WaitAsync(capture,token);
                Metrics.Add("file_audio_packets");
                yield return item with{Sequence=++sequence,TimestampUs=AudioFormat.ToMicroseconds(capture,Stopwatch.Frequency)};
                nextUs=item.TimestampUs+5_000;
            }
        } finally {readingAudio=false;}
    }
    public override async ValueTask StopAsync() {
        await base.StopAsync();video?.Dispose();audio?.Dispose();video=audio=null;
    }
}
