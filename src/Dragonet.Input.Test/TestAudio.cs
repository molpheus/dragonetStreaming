using System.Buffers.Binary;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using Dragonet.Sdk;
namespace Dragonet.Input.Test;
public sealed class TestAudio : PluginBase,IAudioInputPlugin {
    public override PluginInfo Info=>new("audio.test.tone","Audio test tone (440Hz)","1.0.0");
    public override IReadOnlyList<Capability> Capabilities=>[new("Audio test",true,"48kHz PCM16 mono; timestamped 5ms packets; no capture device")];
    public async IAsyncEnumerable<AudioPacket> ReadAudioAsync([EnumeratorCancellation]CancellationToken token) {
        long start=Stopwatch.GetTimestamp();ulong sequence=0;long samples=0;
        while(Running && !token.IsCancellationRequested) {
            double wait=samples*1000.0/AudioFormat.SampleRate-Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            if(wait>0)await Task.Delay(TimeSpan.FromMilliseconds(wait),token);
            var bytes=new byte[AudioFormat.PacketBytes];
            for(int i=0;i<AudioFormat.PacketFrames;i++)BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(i*2),(short)(Math.Sin((samples+i)*2*Math.PI*440/AudioFormat.SampleRate)*2000));
            yield return new(0,++sequence,AudioFormat.ToMicroseconds(start,Stopwatch.Frequency)+samples*1_000_000/AudioFormat.SampleRate,Stopwatch.Frequency,bytes);
            samples+=AudioFormat.PacketFrames;
        }
    }
}
