using System.Diagnostics;
using Dragonet.Sdk;
using FFmpeg.AutoGen;
namespace Dragonet.Codec.FFmpeg;

// Local-file decoder. Independent video/audio demuxers share the container's
// timestamp origin, retaining stream offsets and variable frame durations.
internal sealed unsafe class MediaFileReader : IDisposable {
    private AVFormatContext* format;private AVCodecContext* decoder;private AVFrame* frame;private AVPacket* packet;
    private SwsContext* scale;private SwrContext* resampler;private readonly bool audio;
    private readonly Queue<AudioPacket> audioPackets=[];
    private readonly int streamIndex;private readonly AVRational timeBase;private readonly long originUs;
    private bool sentFlush,finished,flushedAudio,haveAudioTime,limitVideo;private long nextVideoUs,lastVideoUs=-1;
    private int inputRate,inputChannels;private AVSampleFormat inputSampleFormat;
    private long audioBaseUs,audioSamples;private ulong audioSequence;
    private readonly AudioPcmFormat audioFormat;private byte[] partial;private int partialUsed;private long partialPts;
    public VideoFormat Format {get;}
    public bool HasAudio {get;}
    public MediaFileReader(string path,bool audio,int threads,AudioPcmFormat? pcmFormat=null) {
        this.audio=audio;audioFormat=pcmFormat??AudioPcmFormat.Mono16;partial=new byte[audioFormat.PacketBytes];
        try {
            AVFormatContext* opened=null;NativeRuntime.Check(ffmpeg.avformat_open_input(&opened,path,null,null));format=opened;
            NativeRuntime.Check(ffmpeg.avformat_find_stream_info(format,null));
            int videoIndex=ffmpeg.av_find_best_stream(format,AVMediaType.AVMEDIA_TYPE_VIDEO,-1,-1,null,0);
            if(videoIndex<0 && !audio)throw new InvalidDataException("映像トラックが含まれる動画ファイルを選択してください。");
            int audioIndex=ffmpeg.av_find_best_stream(format,AVMediaType.AVMEDIA_TYPE_AUDIO,-1,videoIndex,null,0);HasAudio=audioIndex>=0;
            if(videoIndex>=0){var videoStream=format->streams[videoIndex];var parameters=videoStream->codecpar;
            if(parameters->width<16 || parameters->height<16 || parameters->width>3840 || parameters->height>2160)
                throw new NotSupportedException("動画ファイルの解像度は16〜3840 × 16〜2160に対応しています。");
            var fps=ffmpeg.av_guess_frame_rate(format,videoStream,null);double rate=fps.num>0 && fps.den>0?(double)fps.num/fps.den:30;
            Format=new(parameters->width&~1,parameters->height&~1,Math.Clamp((int)Math.Round(rate),1,60));Format.Validate();limitVideo=rate>60;
            }else Format=new(16,16,30);
            originUs=format->start_time;
            if(originUs==ffmpeg.AV_NOPTS_VALUE) {
                long first=long.MaxValue;
                foreach(int index in new[]{videoIndex,audioIndex})if(index>=0) {
                    var stream=format->streams[index];if(stream->start_time!=ffmpeg.AV_NOPTS_VALUE)first=Math.Min(first,Rescale(stream->start_time,stream->time_base));
                }
                originUs=first==long.MaxValue?0:first;
            }
            streamIndex=audio?audioIndex:videoIndex;if(streamIndex<0)throw new InvalidDataException("音声トラックがありません。");
            var selected=format->streams[streamIndex];timeBase=selected->time_base;
            var codec=ffmpeg.avcodec_find_decoder(selected->codecpar->codec_id);if(codec==null)throw new NotSupportedException("このファイルのデコーダーがFFmpegに含まれていません。");
            decoder=ffmpeg.avcodec_alloc_context3(codec);if(decoder==null)throw new OutOfMemoryException();
            NativeRuntime.Check(ffmpeg.avcodec_parameters_to_context(decoder,selected->codecpar));
            decoder->thread_count=threads;decoder->max_pixels=3840*2160;
            NativeRuntime.Check(ffmpeg.avcodec_open2(decoder,codec,null));
            frame=ffmpeg.av_frame_alloc();packet=ffmpeg.av_packet_alloc();if(frame==null || packet==null)throw new OutOfMemoryException();
        }catch{Dispose();throw;}
    }
    private static long Rescale(long pts,AVRational basis)=>ffmpeg.av_rescale_q(pts,basis,new AVRational{num=1,den=1_000_000});
    private long FrameTime(long fallback) {
        long pts=frame->best_effort_timestamp;
        if(pts==ffmpeg.AV_NOPTS_VALUE)pts=frame->pts;
        return pts==ffmpeg.AV_NOPTS_VALUE?fallback:Rescale(pts,timeBase)-originUs;
    }
    private bool DecodeNext() {
        if(finished)return false;
        ffmpeg.av_frame_unref(frame);
        while(true) {
            int status=ffmpeg.avcodec_receive_frame(decoder,frame);
            if(status==0)return true;
            if(status==ffmpeg.AVERROR_EOF){finished=true;return false;}
            if(status!=ffmpeg.AVERROR(ffmpeg.EAGAIN))NativeRuntime.Check(status);
            if(sentFlush){finished=true;return false;}
            while(true) {
                int read=ffmpeg.av_read_frame(format,packet);
                if(read==ffmpeg.AVERROR_EOF) {
                    NativeRuntime.Check(ffmpeg.avcodec_send_packet(decoder,null));sentFlush=true;break;
                }
                NativeRuntime.Check(read);
                try {if(packet->stream_index==streamIndex){NativeRuntime.Check(ffmpeg.avcodec_send_packet(decoder,packet));break;}}
                finally {ffmpeg.av_packet_unref(packet);}
            }
        }
    }
    public (PooledBuffer Buffer,long PtsUs)? NextVideo() {
        if(audio)throw new InvalidOperationException();
        while(DecodeNext()) {
            long pts=Math.Max(0,FrameTime(nextVideoUs));nextVideoUs=pts+1_000_000/Format.Fps;
            if(lastVideoUs>=0 && (pts<lastVideoUs || (limitVideo && pts-lastVideoUs<16_166)))continue;lastVideoUs=pts;
            scale=ffmpeg.sws_getCachedContext(scale,frame->width,frame->height,(AVPixelFormat)frame->format,Format.Width,Format.Height,AVPixelFormat.AV_PIX_FMT_BGRA,(int)SwsFlags.SWS_FAST_BILINEAR,null,null,null);
            if(scale==null)throw new InvalidOperationException("ファイル映像の色変換を初期化できません。");
            var result=new PooledBuffer(checked(Format.Width*Format.Height*4));
            try {
                fixed(byte* destination=result.CpuMemory.Span) {
                    byte*[] destinations=[destination,null,null,null];int[] strides=[Format.Width*4,0,0,0];
                    if(ffmpeg.sws_scale(scale,frame->data,frame->linesize,0,frame->height,destinations,strides)!=Format.Height)throw new InvalidDataException("Incomplete file video conversion.");
                }
                return(result,pts);
            }catch{result.Dispose();throw;}
        }
        return null;
    }
    public AudioPacket? NextAudio() {
        if(!audio)throw new InvalidOperationException();
        while(audioPackets.Count==0) {
            if(DecodeNext()){ConvertAudio();continue;}
            if(!flushedAudio) {
                flushedAudio=true;
                if(resampler!=null)while(ConvertSamples(null,0)>0){}
                if(partialUsed>0){audioPackets.Enqueue(new(0,++audioSequence,partialPts,Stopwatch.Frequency,partial){Format=audioFormat});partial=new byte[audioFormat.PacketBytes];partialUsed=0;}
            }
            break;
        }
        return audioPackets.TryDequeue(out var result)?result:null;
    }
    private void ConvertAudio() {
        int rate=frame->sample_rate,channels=frame->ch_layout.nb_channels;var sampleFormat=(AVSampleFormat)frame->format;
        if(rate<8000 || rate>384000 || channels<1 || channels>32)throw new NotSupportedException("Unsupported file audio format.");
        if(resampler==null) {
            var mono=new AVChannelLayout();ffmpeg.av_channel_layout_default(&mono,audioFormat.Channels);
            try {
                SwrContext* created=null;
                NativeRuntime.Check(ffmpeg.swr_alloc_set_opts2(&created,&mono,audioFormat.Bits==24?AVSampleFormat.AV_SAMPLE_FMT_S32:AVSampleFormat.AV_SAMPLE_FMT_S16,AudioFormat.SampleRate,&frame->ch_layout,sampleFormat,rate,0,null));
                resampler=created;NativeRuntime.Check(ffmpeg.swr_init(resampler));
            } finally {ffmpeg.av_channel_layout_uninit(&mono);}
            inputRate=rate;inputChannels=channels;inputSampleFormat=sampleFormat;
        } else if(inputRate!=rate || inputChannels!=channels || inputSampleFormat!=sampleFormat)throw new NotSupportedException("音声形式が途中で変わるファイルには対応していません。");
        long pts=FrameTime(haveAudioTime?audioBaseUs+audioSamples*1_000_000/AudioFormat.SampleRate:0);
        long delay=ffmpeg.swr_get_delay(resampler,inputRate)*1_000_000/inputRate;
        if(!haveAudioTime || Math.Abs(pts-delay-(audioBaseUs+audioSamples*1_000_000/AudioFormat.SampleRate))>100_000) {
            if(haveAudioTime){ffmpeg.swr_close(resampler);NativeRuntime.Check(ffmpeg.swr_init(resampler));delay=0;partialUsed=0;partial=new byte[audioFormat.PacketBytes];}
            audioBaseUs=pts-delay;audioSamples=0;haveAudioTime=true;
        }
        ConvertSamples(frame->extended_data,frame->nb_samples);
    }
    private int ConvertSamples(byte** source,int samples) {
        int capacity=checked((int)ffmpeg.av_rescale_rnd(ffmpeg.swr_get_delay(resampler,inputRate)+samples,AudioFormat.SampleRate,inputRate,AVRounding.AV_ROUND_UP)+32);
        if(capacity>AudioFormat.SampleRate*2)throw new InvalidDataException("File audio frame is too large.");
        var data=new byte[capacity*audioFormat.Channels*(audioFormat.Bits==24?4:2)];int converted;
        fixed(byte* destination=data) {
            byte** output=stackalloc byte*[1];output[0]=destination;
            converted=ffmpeg.swr_convert(resampler,output,capacity,source,samples);NativeRuntime.Check(converted);
        }
        int skip=audioBaseUs<0?checked((int)Math.Clamp((long)Math.Ceiling(-audioBaseUs*AudioFormat.SampleRate/1_000_000.0)-audioSamples,0,converted)):0;
        if(audioFormat.Bits==24){var packed=new byte[converted*audioFormat.BlockAlign];for(int i=0;i<converted*audioFormat.Channels;i++)audioFormat.Write(packed.AsSpan(i*3),System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(i*4))>>8);data=packed;}
        int offset=skip*audioFormat.BlockAlign,length=converted*audioFormat.BlockAlign;
        while(offset<length) {
            if(partialUsed==0)partialPts=Math.Max(0,audioBaseUs+(audioSamples+offset/audioFormat.BlockAlign)*1_000_000/AudioFormat.SampleRate);
            int count=Math.Min(partial.Length-partialUsed,length-offset);data.AsSpan(offset,count).CopyTo(partial.AsSpan(partialUsed));partialUsed+=count;offset+=count;
            if(partialUsed==partial.Length){audioPackets.Enqueue(new(0,++audioSequence,partialPts,Stopwatch.Frequency,partial){Format=audioFormat});partial=new byte[audioFormat.PacketBytes];partialUsed=0;}
        }
        audioSamples+=converted;return converted;
    }
    public void Dispose() {
        var p=packet;ffmpeg.av_packet_free(&p);packet=null;var f=frame;ffmpeg.av_frame_free(&f);frame=null;
        var c=decoder;ffmpeg.avcodec_free_context(&c);decoder=null;
        if(scale!=null)ffmpeg.sws_freeContext(scale);scale=null;
        var s=resampler;ffmpeg.swr_free(&s);resampler=null;
        var input=format;ffmpeg.avformat_close_input(&input);format=null;audioPackets.Clear();
    }
}
