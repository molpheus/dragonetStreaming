using System.Buffers.Binary;
using Dragonet.Sdk;
namespace Dragonet.Transport.Rtp;
public static class PcmRtp {
    public const int SampleFrames=48;
    public static byte[] Encode(ReadOnlySpan<byte> pcm,string encoding,AudioPcmFormat format) {
        int bytes=encoding switch{"L16"=>2,"L24"=>3,_=>throw new NotSupportedException("L16/L24 required.")};
        if(pcm.Length!=SampleFrames*format.BlockAlign)throw new InvalidDataException("1ms interleaved PCM required.");
        var output=new byte[SampleFrames*format.Channels*bytes];
        for(int i=0;i<SampleFrames*format.Channels;i++) {
            int value=format.Read(pcm[(i*format.SampleBytes)..]);if(format.Bits/8<bytes)value<<=8;else if(format.Bits/8>bytes)value>>=8;
            if(bytes==2)BinaryPrimitives.WriteInt16BigEndian(output.AsSpan(i*2),(short)value);
            else{output[i*3]=(byte)(value>>16);output[i*3+1]=(byte)(value>>8);output[i*3+2]=(byte)value;}
        }
        return output;
    }
    public static byte[] DecodeInterleaved(ReadOnlySpan<byte> payload,string encoding,AudioPcmFormat format) {
        int size=encoding switch{"L16"=>2,"L24"=>3,_=>throw new NotSupportedException("L16/L24 required.")};
        if(payload.Length!=SampleFrames*size*format.Channels)throw new InvalidDataException("Invalid multichannel RTP audio payload length.");
        var output=new byte[SampleFrames*format.BlockAlign];
        for(int i=0;i<SampleFrames*format.Channels;i++){
            int p=i*size;int value=size==2?BinaryPrimitives.ReadInt16BigEndian(payload[p..]):(payload[p]<<24|payload[p+1]<<16|payload[p+2]<<8)>>8;
            if(format.SampleBytes>size)value<<=8;else if(format.SampleBytes<size)value>>=8;
            format.Write(output.AsSpan(i*format.SampleBytes),value);
        }
        return output;
    }
    public static byte[] Encode(ReadOnlySpan<byte> pcm16,string encoding) {
        int size=encoding switch{"L16"=>2,"L24"=>3,_=>throw new NotSupportedException("L16 or L24 required.")};
        if(pcm16.Length!=SampleFrames*2)throw new InvalidDataException("48 mono PCM16 samples required.");
        var bytes=new byte[SampleFrames*size];
        for(int i=0;i<SampleFrames;i++) {
            short value=BinaryPrimitives.ReadInt16LittleEndian(pcm16[(i*2)..]);
            if(size==2)BinaryPrimitives.WriteInt16BigEndian(bytes.AsSpan(i*2),value);
            else {int extended=value<<8;bytes[i*3]=(byte)(extended>>16);bytes[i*3+1]=(byte)(extended>>8);bytes[i*3+2]=(byte)extended;}
        }
        return bytes;
    }
    public static byte[] Decode(ReadOnlySpan<byte> payload,string encoding,int channels) {
        int size=encoding switch{"L16"=>2,"L24"=>3,_=>throw new NotSupportedException("L16 or L24 required.")};
        if(channels<1 || channels>8 || payload.Length!=SampleFrames*size*channels)throw new InvalidDataException("48 samples per channel required at 1ms packet time.");
        var mono=new byte[SampleFrames*2];
        for(int i=0;i<SampleFrames;i++) {
            long sum=0;for(int c=0;c<channels;c++){int offset=(i*channels+c)*size;int value=size==2?BinaryPrimitives.ReadInt16BigEndian(payload[offset..]):(payload[offset]<<24|payload[offset+1]<<16|payload[offset+2]<<8)>>16;sum+=value;}
            BinaryPrimitives.WriteInt16LittleEndian(mono.AsSpan(i*2),(short)(sum/channels));
        }
        return mono;
    }
}
