using System.Buffers.Binary;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using Dragonet.Sdk;
namespace Dragonet.Input.Test;
public sealed class TestAudio : PluginBase,IAudioInputPlugin {
    public override PluginInfo Info=>new("audio.test.tone","Audio test tone (440Hz)","1.0.0");
    public override IReadOnlyList<Capability> Capabilities=>[new("Audio test",true,"48kHz 1..8ch PCM16/24; distinct tone per channel; 5ms packets")];
    public async IAsyncEnumerable<AudioPacket> ReadAudioAsync([EnumeratorCancellation]CancellationToken token) {
        var format=AudioPcmFormat.FromSettings(Settings);long start=Stopwatch.GetTimestamp();ulong sequence=0;long samples=0;
        while(Running && !token.IsCancellationRequested) {
            double wait=samples*1000.0/AudioFormat.SampleRate-Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            if(wait>0)await Task.Delay(TimeSpan.FromMilliseconds(wait),token);
            var bytes=new byte[format.PacketBytes];
            for(int i=0;i<AudioFormat.PacketFrames;i++)for(int c=0;c<format.Channels;c++)format.Write(bytes.AsSpan(i*format.BlockAlign+c*format.SampleBytes),(int)(Math.Sin((samples+i)*2*Math.PI*(440+c*110)/AudioFormat.SampleRate)*(format.Maximum+1)*0.06));
            yield return new(0,++sequence,AudioFormat.ToMicroseconds(start,Stopwatch.Frequency)+samples*1_000_000/AudioFormat.SampleRate,Stopwatch.Frequency,bytes){Format=format};
            samples+=AudioFormat.PacketFrames;
        }
    }
}
