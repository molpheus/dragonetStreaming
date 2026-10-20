using System.Buffers.Binary;
namespace Dragonet.Sdk;

// Interleaved, signed little-endian PCM. Every packet contains 240 sample
// frames (5ms) at 48kHz; channel positions are preserved end to end.
public sealed record AudioPcmFormat {
    public static AudioPcmFormat Mono16 {get;}=new(1,16);
    public int Channels {get;}public int Bits {get;}
    public int SampleBytes=>Bits/8;public int BlockAlign=>Channels*SampleBytes;
    public int PacketBytes=>AudioFormat.PacketFrames*BlockAlign;
    public int Maximum=>Bits==16?32767:8388607;
    public AudioPcmFormat(int channels,int bits){if(channels is <1 or >8 || bits is not(16 or 24))throw new ArgumentOutOfRangeException(nameof(channels),"1..8 channels, PCM16/24 required.");Channels=channels;Bits=bits;}
    public static AudioPcmFormat FromSettings(PluginSettings settings)=>new(settings.Int("audioChannels",1),settings.Int("audioBits",16));
    public int Read(ReadOnlySpan<byte> sample)=>Bits==16?BinaryPrimitives.ReadInt16LittleEndian(sample):(sample[0]|sample[1]<<8|sample[2]<<16)<<8>>8;
    public void Write(Span<byte> sample,int value){value=Math.Clamp(value,-Maximum-1,Maximum);if(Bits==16)BinaryPrimitives.WriteInt16LittleEndian(sample,(short)value);else{sample[0]=(byte)value;sample[1]=(byte)(value>>8);sample[2]=(byte)(value>>16);}}
}
