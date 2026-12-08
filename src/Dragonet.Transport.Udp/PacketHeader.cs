using System.Buffers.Binary;
using Dragonet.Sdk;
namespace Dragonet.Transport.Udp;
public readonly record struct PacketHeader(uint StreamId,ulong FrameId,ulong Sequence,long Timestamp,
    ushort Width,ushort Height,byte Fps,CodecId Codec,bool Keyframe,ushort FragmentIndex,ushort FragmentCount,uint FrameLength,ushort PayloadLength) {
    public const int Size=64,DatagramSize=1200,PayloadSize=DatagramSize-Size,MaxFrameLength=8*1024*1024;
    public void Write(Span<byte> b) {
        if(b.Length<Size)throw new ArgumentException("Header too short.");b[..Size].Clear();
        BinaryPrimitives.WriteUInt32BigEndian(b,0x444E4554);b[4]=1;b[5]=Keyframe?(byte)1:(byte)0;b[6]=Size;
        BinaryPrimitives.WriteUInt32BigEndian(b[8..],StreamId);BinaryPrimitives.WriteUInt64BigEndian(b[12..],FrameId);
        BinaryPrimitives.WriteUInt64BigEndian(b[20..],Sequence);BinaryPrimitives.WriteInt64BigEndian(b[28..],Timestamp);
        BinaryPrimitives.WriteUInt16BigEndian(b[36..],Width);BinaryPrimitives.WriteUInt16BigEndian(b[38..],Height);
        b[40]=Fps;b[41]=(byte)Codec;BinaryPrimitives.WriteUInt16BigEndian(b[42..],PayloadLength);
        BinaryPrimitives.WriteUInt16BigEndian(b[44..],FragmentIndex);BinaryPrimitives.WriteUInt16BigEndian(b[46..],FragmentCount);
        BinaryPrimitives.WriteUInt32BigEndian(b[48..],FrameLength);
    }
    public static bool TryRead(ReadOnlySpan<byte> b,out PacketHeader h) {
        h=default;
        if(b.Length<Size || b.Length>DatagramSize || BinaryPrimitives.ReadUInt32BigEndian(b)!=0x444E4554 || b[4]!=1 || b[5]>1 || b[6]!=Size || b[7]!=0)return false;
        for(int i=52;i<Size;i++)if(b[i]!=0)return false;
        var len=BinaryPrimitives.ReadUInt32BigEndian(b[48..]);var payload=BinaryPrimitives.ReadUInt16BigEndian(b[42..]);
        var index=BinaryPrimitives.ReadUInt16BigEndian(b[44..]);var count=BinaryPrimitives.ReadUInt16BigEndian(b[46..]);
        var width=BinaryPrimitives.ReadUInt16BigEndian(b[36..]);var height=BinaryPrimitives.ReadUInt16BigEndian(b[38..]);
        if(len==0 || len>MaxFrameLength || count!=(len+PayloadSize-1)/PayloadSize || index>=count || payload!=Math.Min(PayloadSize,len-(uint)index*PayloadSize) || b.Length!=Size+payload)return false;
        if(width<16 || width>3840 || height<16 || height>2160 || (width&1)!=0 || (height&1)!=0 || b[40]<1 || b[40]>60 || b[41]>(byte)CodecId.Av1)return false;
        if(b[41]==0 && len!=width*height*4u)return false;
        h=new(BinaryPrimitives.ReadUInt32BigEndian(b[8..]),BinaryPrimitives.ReadUInt64BigEndian(b[12..]),BinaryPrimitives.ReadUInt64BigEndian(b[20..]),BinaryPrimitives.ReadInt64BigEndian(b[28..]),width,height,b[40],(CodecId)b[41],b[5]==1,index,count,len,payload);
        return h.StreamId!=0 && h.FrameId!=0 && h.Sequence!=0;
    }
    public FrameMetadata Metadata=>new(StreamId,FrameId,Timestamp,Codec,Keyframe,Width,Height,Fps);
}
public static class Packetizer {
    public static IEnumerable<byte[]> Split(VideoFrame frame,ulong firstSequence=1) {
        var n=frame.Buffer.Length;if(n>PacketHeader.MaxFrameLength)throw new ArgumentOutOfRangeException(nameof(frame));
        int count=(n+PacketHeader.PayloadSize-1)/PacketHeader.PayloadSize;
        for(int i=0;i<count;i++) {
            var size=Math.Min(PacketHeader.PayloadSize,n-i*PacketHeader.PayloadSize);var packet=new byte[PacketHeader.Size+size];
            Header(frame,firstSequence+(ulong)i,i,count,size).Write(packet);
            frame.Buffer.CpuMemory.Span.Slice(i*PacketHeader.PayloadSize,size).CopyTo(packet.AsSpan(PacketHeader.Size));yield return packet;
        }
    }
    public static PacketHeader Header(VideoFrame f,ulong seq,int i,int count,int size) =>new(f.Metadata.StreamId,f.Metadata.FrameId,seq,f.Metadata.CaptureTimestamp,
        checked((ushort)f.Metadata.Width),checked((ushort)f.Metadata.Height),checked((byte)f.Metadata.Fps),f.Metadata.Codec,f.Metadata.Keyframe,
        checked((ushort)i),checked((ushort)count),checked((uint)f.Buffer.Length),checked((ushort)size));
}
