using Dragonet.Sdk;
namespace Dragonet.Core;
// Explicit local monitoring only. Network PCM always retains every channel.
public static class AudioMonitor {
    public static AudioPacket SelectPair(AudioPacket packet,int pair) {
        if(pair==0)return packet;if(pair is <1 or >4 || (pair-1)*2>=packet.Format.Channels)throw new ArgumentOutOfRangeException(nameof(pair),"Choose a channel pair present in the stream.");
        var source=packet.Format;var target=new AudioPcmFormat(2,source.Bits);var bytes=new byte[target.PacketBytes];int first=(pair-1)*2;
        for(int i=0;i<AudioFormat.PacketFrames;i++)for(int c=0;c<2;c++)if(first+c<source.Channels)packet.Data.AsSpan(i*source.BlockAlign+(first+c)*source.SampleBytes,source.SampleBytes).CopyTo(bytes.AsSpan(i*target.BlockAlign+c*target.SampleBytes));
        return packet with{Data=bytes,Format=target};
    }
}
