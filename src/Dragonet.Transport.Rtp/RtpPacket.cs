using System.Buffers.Binary;
namespace Dragonet.Transport.Rtp;

public readonly record struct RtpPacket(ushort Sequence,uint Timestamp,uint Ssrc,byte PayloadType,bool Marker,byte[] Payload) {
    public byte[] Encode() {
        var bytes=new byte[12+Payload.Length];bytes[0]=0x80;bytes[1]=(byte)(PayloadType|(Marker?128:0));
        BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(2),Sequence);
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(4),Timestamp);
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(8),Ssrc);Payload.CopyTo(bytes,12);return bytes;
    }
    public static bool TryParse(ReadOnlySpan<byte> bytes,out RtpPacket packet) {
        packet=default;if(bytes.Length<12 || bytes[0]>>6!=2)return false;
        int offset=12+4*(bytes[0]&15);if(offset>bytes.Length)return false;
        if((bytes[0]&16)!=0){if(offset+4>bytes.Length)return false;int words=BinaryPrimitives.ReadUInt16BigEndian(bytes[(offset+2)..]);offset+=4+4*words;if(offset>bytes.Length)return false;}
        int end=bytes.Length;
        if((bytes[0]&32)!=0){int padding=bytes[^1];if(padding==0 || padding>end-offset)return false;end-=padding;}
        if(end<=offset)return false;
        packet=new(BinaryPrimitives.ReadUInt16BigEndian(bytes[2..]),BinaryPrimitives.ReadUInt32BigEndian(bytes[4..]),BinaryPrimitives.ReadUInt32BigEndian(bytes[8..]),(byte)(bytes[1]&127),(bytes[1]&128)!=0,bytes[offset..end].ToArray());return true;
    }
}
