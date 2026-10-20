using System.Net;
using Dragonet.Sdk;
namespace Dragonet.Core;
public static class RtpSettings {
    public static AppSettings ImportSdp(AppSettings settings,string text) {
        var session=RtpSessionDescription.Parse(text);var v=session.Video;var a=session.Audio;
        var result=settings with{TransportId="transport.rtp2110",ReceiveTransportId="transport.rtp2110",AudioOnly=v==null,AudioEnabled=a!=null,AudioSendPort=a?.Port??0,AudioReceivePort=a?.Port??0,AudioDestination=a?.Address.ToString()??"",AudioReceiveGroup=a!=null && IsMulticast(a.Address)?a.Address.ToString():"",RtpAudioPayloadType=a?.PayloadType??97,RtpAudioEncoding=a?.Encoding??"L24",RtpAudioChannels=a?.Channels??1,AudioChannelOrder=a?.Parameters.GetValueOrDefault("channel-order","")??"",PtpDomain=session.PtpDomain??settings.PtpDomain,PtpExpectedIdentity=session.PtpIdentity??"",RtpClockMode=session.PtpIdentity!=null?"ptp":settings.RtpClockMode};
        if(v==null)return result;
        int width=int.Parse(v.Parameters["width"]),height=int.Parse(v.Parameters["height"]);new VideoFormat(width,height,session.Fps).Validate();
        return result with{Codec=v.Encoding,Encoder=v.Encoding=="H264"?"libx264":"libx265",CodecId="codec.ffmpeg",ReceiveCodecId="codec.ffmpeg",Width=width,Height=height,Fps=session.Fps,Destination=v.Address.ToString(),SendPort=v.Port,ReceivePort=v.Port,RtpPayloadType=v.PayloadType,RtpParameterSets=v.Encoding=="H264"?v.Parameters.GetValueOrDefault("sprop-parameter-sets",""):string.Join(",",new[]{"sprop-vps","sprop-sps","sprop-pps"}.Select(p=>v.Parameters.GetValueOrDefault(p,"")).Where(p=>p.Length>0)),RtpFrameBytes=session.FrameIpBytes,ReceiveGroup=IsMulticast(v.Address)?v.Address.ToString():""};
    }
    public static bool IsMulticast(IPAddress address)=>address.AddressFamily==System.Net.Sockets.AddressFamily.InterNetwork && address.GetAddressBytes()[0] is >=224 and <=239;
    public static int AudioPort(AppSettings settings,bool send)=>send?(settings.AudioSendPort!=0?settings.AudioSendPort:settings.SendPort+(settings.TransportId=="transport.rtp2110"?2:1)):(settings.AudioReceivePort!=0?settings.AudioReceivePort:settings.ReceivePort+(settings.ReceiveTransportId=="transport.rtp2110"?2:1));
}
