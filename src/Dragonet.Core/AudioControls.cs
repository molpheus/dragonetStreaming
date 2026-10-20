using Dragonet.Sdk;
namespace Dragonet.Core;
public sealed class AudioMeter {
    private double[] levels=[];public IReadOnlyList<double> Levels=>Volatile.Read(ref levels);
    public void Observe(AudioPacket packet) {
        var f=packet.Format;if(packet.Data.Length!=f.PacketBytes)throw new InvalidDataException("Invalid PCM packet size.");
        var peaks=new int[f.Channels];for(int i=0;i<AudioFormat.PacketFrames;i++)for(int c=0;c<f.Channels;c++)peaks[c]=Math.Max(peaks[c],Math.Abs(f.Read(packet.Data.AsSpan(i*f.BlockAlign+c*f.SampleBytes))));
        Volatile.Write(ref levels,peaks.Select(p=>p==0?double.NegativeInfinity:20*Math.Log10(p/(f.Maximum+1.0))).ToArray());
    }
}
public sealed class AudioControls {
    private sealed record State(double GainDb,bool Muted);
    private State state=new(0,false);public AudioMeter Meter {get;}=new();
    public void Set(double gainDb,bool muted){if(!double.IsFinite(gainDb) || gainDb is <-60 or >20)throw new ArgumentOutOfRangeException(nameof(gainDb));Volatile.Write(ref state,new(gainDb,muted));}
    public AudioPacket Process(AudioPacket packet) {
        var s=Volatile.Read(ref state);var format=packet.Format;
        if(packet.Data.Length!=format.PacketBytes)throw new InvalidDataException("Invalid PCM packet size.");
        if(s.GainDb!=0 || s.Muted){var data=new byte[packet.Data.Length];double scale=Math.Pow(10,s.GainDb/20);if(!s.Muted)for(int i=0;i<data.Length;i+=format.SampleBytes)format.Write(data.AsSpan(i),(int)Math.Round(format.Read(packet.Data.AsSpan(i))*scale));packet=packet with{Data=data};}
        Meter.Observe(packet);return packet;
    }
}
