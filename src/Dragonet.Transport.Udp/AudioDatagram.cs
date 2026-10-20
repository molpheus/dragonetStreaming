using System.Buffers.Binary;
using Dragonet.Sdk;
namespace Dragonet.Transport.Udp;

// Audio v2 is explicit and lives on videoPort+1. Video v1 stays unchanged.
public static class AudioDatagram {
    public const int HeaderSize=64,Size=HeaderSize+AudioFormat.PacketBytes;
    public static byte[] Write(AudioPacket packet) {
        if(packet.Format!=AudioPcmFormat.Mono16 || packet.StreamId==0 || packet.Sequence==0 || packet.TimestampUs<0 || packet.VideoClockFrequency<1 || packet.VideoClockFrequency>1_000_000_000_000 || packet.Data.Length!=AudioFormat.PacketBytes)
            throw new ArgumentException("Invalid audio packet.");
        var bytes=new byte[Size];var b=bytes.AsSpan();
        BinaryPrimitives.WriteUInt32BigEndian(b,0x444E4554);b[4]=2;b[5]=1;b[6]=HeaderSize;
        BinaryPrimitives.WriteUInt32BigEndian(b[8..],packet.StreamId);
        BinaryPrimitives.WriteUInt64BigEndian(b[12..],packet.Sequence);
        BinaryPrimitives.WriteInt64BigEndian(b[20..],packet.TimestampUs);
        BinaryPrimitives.WriteInt64BigEndian(b[28..],packet.VideoClockFrequency);
        BinaryPrimitives.WriteInt32BigEndian(b[36..],AudioFormat.SampleRate);
        b[40]=AudioFormat.Channels;b[41]=AudioFormat.BitsPerSample;
        BinaryPrimitives.WriteUInt16BigEndian(b[42..],AudioFormat.PacketFrames);
        packet.Data.CopyTo(b[HeaderSize..]);return bytes;
    }
    public static bool TryRead(ReadOnlySpan<byte> b,out AudioPacket? packet) {
        packet=null;
        if(b.Length!=Size || BinaryPrimitives.ReadUInt32BigEndian(b)!=0x444E4554 || b[4]!=2 || b[5]!=1 || b[6]!=HeaderSize || b[7]!=0)return false;
        for(int i=44;i<HeaderSize;i++)if(b[i]!=0)return false;
        uint stream=BinaryPrimitives.ReadUInt32BigEndian(b[8..]);ulong sequence=BinaryPrimitives.ReadUInt64BigEndian(b[12..]);
        long pts=BinaryPrimitives.ReadInt64BigEndian(b[20..]),frequency=BinaryPrimitives.ReadInt64BigEndian(b[28..]);
        if(stream==0 || sequence==0 || pts<0 || pts>long.MaxValue-2_000_000 || frequency<1 || frequency>1_000_000_000_000 || BinaryPrimitives.ReadInt32BigEndian(b[36..])!=AudioFormat.SampleRate || b[40]!=1 || b[41]!=16 || BinaryPrimitives.ReadUInt16BigEndian(b[42..])!=AudioFormat.PacketFrames)return false;
        packet=new(stream,sequence,pts,frequency,b[HeaderSize..].ToArray(),System.Diagnostics.Stopwatch.GetTimestamp());return true;
    }
}
