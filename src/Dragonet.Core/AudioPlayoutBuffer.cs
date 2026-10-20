using System.Buffers.Binary;
using Dragonet.Sdk;
namespace Dragonet.Core;

// The render device clock drives both media. Missing samples become silence,
// preserving their place in time rather than shifting subsequent audio.
public sealed class AudioPlayoutBuffer {
    private readonly object gate=new();
    private readonly SortedDictionary<long,AudioPacket> packets=[];
    private readonly int delayUs;
    public AudioPcmFormat Format {get;}
    private uint stream;private long sourceStart,deviceStart,frequency,lastArrivalUs;private bool anchored;
    private double rate=1,deviceSum,sourceSum,previousDeviceMean,previousSourceMean;
    private int observations,lateRun;private long lastObservedSource;
    public MetricBook Metrics {get;}
    public AudioPlayoutBuffer(int delayMs,MetricBook? metrics=null,AudioPcmFormat? format=null) {
        Format=format??AudioPcmFormat.Mono16;
        if(delayMs<40 || delayMs>500)throw new ArgumentOutOfRangeException(nameof(delayMs));delayUs=delayMs*1000;Metrics=metrics??new();
    }
    public void Push(AudioPacket packet,long deviceNowUs,long localNowUs) {
        if(packet.Format!=Format || packet.Data.Length!=Format.PacketBytes || packet.StreamId==0 || packet.VideoClockFrequency<=0 || packet.TimestampUs<0)
            throw new ArgumentException("Invalid PCM audio packet.");
        lock(gate) {
            if(!anchored || stream!=packet.StreamId || localNowUs-lastArrivalUs>1_000_000) {
                packets.Clear();stream=packet.StreamId;sourceStart=packet.TimestampUs;
                deviceStart=deviceNowUs+delayUs;frequency=packet.VideoClockFrequency;anchored=true;Metrics.Add("audio_resyncs");
                rate=1;observations=lateRun=0;deviceSum=sourceSum=previousDeviceMean=previousSourceMean=0;lastObservedSource=0;
            }
            if(frequency!=packet.VideoClockFrequency)throw new ArgumentException("Sender clock frequency changed within the session.");
            lastArrivalUs=localNowUs;
            long playback=SourceTime(deviceNowUs);
            ObserveClock(packet.TimestampUs,deviceNowUs);
            if(packet.TimestampUs+5_000<=playback){
                Metrics.Add("audio_late_packets");
                if(++lateRun<40)return;
                packets.Clear();sourceStart=packet.TimestampUs;deviceStart=deviceNowUs+delayUs;lateRun=0;Metrics.Add("audio_resyncs");
            } else lateRun=0;
            if(packet.TimestampUs>playback+1_000_000){Metrics.Add("audio_future_packets");return;}
            if(!packets.TryAdd(packet.TimestampUs,packet with{Data=(byte[])packet.Data.Clone()})){Metrics.Add("audio_duplicates");return;}
            while(packets.Count>120){packets.Remove(packets.First().Key);Metrics.Add("audio_buffer_evictions");}
            Metrics.Add("audio_received_packets");
        }
    }
    private long SourceTime(long deviceUs)=>sourceStart+(long)Math.Round((deviceUs-deviceStart)*rate);
    private void ObserveClock(long sourceUs,long deviceUs) {
        if(sourceUs<=lastObservedSource)return;lastObservedSource=sourceUs;
        sourceSum+=sourceUs;deviceSum+=deviceUs;
        if(++observations<1000)return;
        double sourceMean=sourceSum/observations,deviceMean=deviceSum/observations;
        if(previousDeviceMean!=0 && deviceMean-previousDeviceMean>1_000_000) {
            // Five-second averages suppress packet jitter. Slew the ratio, never
            // the presentation timestamp, to follow independent audio oscillators.
            double target=Math.Clamp((sourceMean-previousSourceMean)/(deviceMean-previousDeviceMean),.999,1.001);
            sourceStart=SourceTime(deviceUs);deviceStart=deviceUs;
            rate+=Math.Clamp(target-rate,-.00005,.00005);
        }
        previousDeviceMean=deviceMean;previousSourceMean=sourceMean;observations=0;sourceSum=deviceSum=0;
    }
    public AudioPlaybackPosition? Position(long deviceUs,long observedTimestamp) {
        lock(gate)return anchored?new(stream,SourceTime(deviceUs),frequency,observedTimestamp):null;
    }
    public void Render(Span<byte> destination,long deviceStartUs) {
        if(destination.Length%Format.BlockAlign!=0)throw new ArgumentException("PCM sample alignment required.");
        destination.Clear();lock(gate) {
            if(!anchored)return;
            long start=SourceTime(deviceStartUs);int frames=destination.Length/Format.BlockAlign;
            long end=SourceTime(deviceStartUs+(long)frames*1_000_000/AudioFormat.SampleRate);
            int filled=0;
            foreach(var (pts,packet) in packets) {
                if(pts+5_000<=start)continue;if(pts>=end)break;
                int first=(int)Math.Max(0,Math.Ceiling((pts-start)*AudioFormat.SampleRate/1_000_000.0/rate));
                int last=(int)Math.Min(frames,Math.Ceiling((pts+5_000-start)*AudioFormat.SampleRate/1_000_000.0/rate));
                for(int i=first;i<last;i++) {
                    double sample=(start-pts+i*1_000_000.0/AudioFormat.SampleRate*rate)*AudioFormat.SampleRate/1_000_000.0;
                    sample=Math.Clamp(sample,0,AudioFormat.PacketFrames-1);int index=(int)sample;
                    for(int channel=0;channel<Format.Channels;channel++) {
                        int a=Format.Read(packet.Data.AsSpan(index*Format.BlockAlign+channel*Format.SampleBytes));
                        int b=Format.Read(packet.Data.AsSpan(Math.Min(index+1,AudioFormat.PacketFrames-1)*Format.BlockAlign+channel*Format.SampleBytes));
                        Format.Write(destination[(i*Format.BlockAlign+channel*Format.SampleBytes)..],(int)Math.Round(a+(b-a)*(sample-index)));
                    }
                    filled++;
                }
            }
            foreach(var key in packets.Keys.TakeWhile(t=>t+5_000<=end).ToArray())packets.Remove(key);
            Metrics.Add("audio_rendered_samples",frames);
            if(filled<frames)Metrics.Add("audio_silence_samples",frames-filled);
        }
    }
    public int BufferedPackets {get {lock(gate)return packets.Count;}}
}
