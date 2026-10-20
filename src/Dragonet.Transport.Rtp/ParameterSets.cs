using Dragonet.Sdk;
namespace Dragonet.Transport.Rtp;
public static class ParameterSets {
    public static byte[] Parse(string text,CodecId codec) {
        if(text.Length>65536)throw new InvalidDataException("SDP parameter sets exceed 64KiB.");
        if(text.Length==0)return [];
        using var output=new MemoryStream();var parts=text.Split(',');if(parts.Length>16)throw new InvalidDataException("Too many parameter sets.");
        foreach(var part in parts) {
            byte[] nal;try{nal=Convert.FromBase64String(part);}catch(FormatException e){throw new InvalidDataException("Invalid base64 parameter set.",e);}
            if(nal.Length<(codec==CodecId.H264?1:2) || nal.Length>16384 || (nal[0]&128)!=0)throw new InvalidDataException("Invalid parameter set NAL.");
            int type=codec==CodecId.H264?nal[0]&31:(nal[0]>>1)&63;
            if((codec==CodecId.H264 && type is not(7 or 8)) || (codec==CodecId.H265 && (type is not(32 or 33 or 34) || (nal[1]&7)==0)))throw new InvalidDataException("SDP contains a non-parameter-set NAL.");
            output.Write(new byte[]{0,0,0,1});output.Write(nal);
        }
        return output.ToArray();
    }
}
