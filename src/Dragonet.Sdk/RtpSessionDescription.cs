using System.Globalization;
using System.Net;
namespace Dragonet.Sdk;

public sealed record RtpMediaDescription(string Kind,IPAddress Address,int Port,int PayloadType,string Encoding,int Rate,int Channels,IReadOnlyDictionary<string,string> Parameters);
public sealed record RtpSessionDescription(RtpMediaDescription? Video,RtpMediaDescription? Audio,int Fps,int FrameIpBytes,string? PtpIdentity,int? PtpDomain) {
    public static RtpSessionDescription Parse(string text) {
        if(text.Length>65536)throw new InvalidDataException("SDP exceeds 64 KiB.");
        // Windows text controls can return CR-only lines after paste. Deleting CR
        // joins the entire SDP into one line and hides the required v=0 entry.
        var lines=text.TrimStart('\uFEFF').Replace("\r\n","\n").Replace('\r','\n').Split('\n',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries);
        if(lines.Length>512 || !lines.Contains("v=0"))throw new InvalidDataException("Invalid SDP version or size.");
        IPAddress? sessionAddress=null;var media=new List<Section>();Section? current=null;string? sessionClock=null;
        foreach(string line in lines) {
            if(line.StartsWith("m=")) {
                var parts=line[2..].Split(' ',StringSplitOptions.RemoveEmptyEntries);
                if(parts.Length!=4 || parts[2]!="RTP/AVP" || parts[0] is not("video" or "audio"))throw new NotSupportedException("One RTP/AVP payload per video/audio section is supported.");
                current=new Section{Kind=parts[0],Port=Number(parts[1],1,65535),Pt=Number(parts[3],96,127),Address=sessionAddress};media.Add(current);
            }else if(line.StartsWith("c=")) {var parts=line[2..].Split(' ',StringSplitOptions.RemoveEmptyEntries);if(parts.Length!=3 || parts[0]!="IN" || parts[1]!="IP4" || !IPAddress.TryParse(parts[2].Split('/')[0],out var address) || address.AddressFamily!=System.Net.Sockets.AddressFamily.InterNetwork)throw new InvalidDataException("Numeric IPv4 SDP connection required.");if(current==null)sessionAddress=address;else current.Address=address;
            }else if(line.StartsWith("a=ts-refclk:")){if(current==null)sessionClock=line[12..];else current.Clock=line[12..];}
            else if(current!=null) {
                if(line.StartsWith("a=rtpmap:")){var parts=line[9..].Split(' ',2);if(parts.Length!=2 || Number(parts[0],96,127)!=current.Pt)throw new InvalidDataException("SDP payload mapping mismatch.");current.Mapping=parts[1];}
                else if(line.StartsWith("a=fmtp:")){var parts=line[7..].Split(' ',2);if(parts.Length!=2 || Number(parts[0],96,127)!=current.Pt)throw new InvalidDataException("SDP fmtp payload mismatch.");foreach(var item in parts[1].Split(';',StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries)){var pair=item.Split('=',2);if(!current.Parameters.TryAdd(pair[0],pair.Length==2?pair[1]:""))throw new InvalidDataException("Duplicate SDP format parameter.");}}
                else if(line.StartsWith("a=framerate:"))current.Fps=line[12..];
                else if(line.StartsWith("a=x-dragonet-frame-ip-bytes:"))current.FrameBytes=Number(line["a=x-dragonet-frame-ip-bytes:".Length..],8192,1048576);
                else if(line.StartsWith("a=ptime:") && line[8..]!="1")throw new NotSupportedException("Audio packet time must be 1 ms.");
            }
        }
        if(media.Count(s=>s.Kind=="video")==0 && media.Count(s=>s.Kind=="audio")==1) {
            var section=media.Single();var a=Build(section);ValidateAudio(a);var c=ParseClock(section.Clock??sessionClock);
            return new(null,a,30,0,c.Identity,c.Domain);
        }
        if(media.Count(s=>s.Kind=="video")!=1 || media.Count(s=>s.Kind=="audio")>1)throw new InvalidDataException("One video and/or one audio flow required.");
        var video=media.Single(s=>s.Kind=="video");var v=Build(video);
        if(v.Encoding is not("H264" or "H265") || v.Rate!=90000)throw new NotSupportedException("H264/H265 at 90kHz required.");
        Number(v.Parameters.GetValueOrDefault("width")??"",16,3840);Number(v.Parameters.GetValueOrDefault("height")??"",16,2160);
        if(v.Encoding=="H264" && v.Parameters.GetValueOrDefault("packetization-mode","0") is not("0" or "1"))throw new NotSupportedException("Interleaved H264 is unsupported.");
        if(v.Encoding=="H265" && v.Parameters.GetValueOrDefault("sprop-max-don-diff","0")!="0")throw new NotSupportedException("H265 DONL is unsupported.");
        string fpsText=v.Parameters.GetValueOrDefault("exactframerate")??video.Fps??throw new InvalidDataException("SDP frame rate required.");
        if(!decimal.TryParse(fpsText,NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out var fps) || fps!=decimal.Truncate(fps) || fps<1 || fps>60)throw new NotSupportedException("This host currently supports integer frame rates 1..60.");
        var audioSection=media.SingleOrDefault(s=>s.Kind=="audio");var audio=audioSection==null?null:Build(audioSection);
        if(audio!=null)ValidateAudio(audio);
        string? clock=video.Clock??sessionClock;string? identity=null;int? domain=null;
        if(clock?.StartsWith("ptp=IEEE1588-2008:")==true){var parts=clock[18..].Split(':');if(parts.Length!=2 || parts[0].Split('-').Length!=8 || parts[0].Split('-').Any(s=>s.Length!=2 || !s.All(Uri.IsHexDigit)))throw new InvalidDataException("Explicit PTP identity and domain required.");identity=parts[0];domain=Number(parts[1],0,127);}
        return new(v,audio,(int)fps,video.FrameBytes,identity,domain);
    }
    private static void ValidateAudio(RtpMediaDescription audio) {
        if(audio.Encoding is not("L16" or "L24") || audio.Rate!=48000 || audio.Channels<1 || audio.Channels>8)throw new NotSupportedException("48kHz L16/L24 with 1..8 channels required.");
        AudioChannelOrder.Validate(audio.Parameters.GetValueOrDefault("channel-order",""),audio.Channels);
    }
    private static (string? Identity,int? Domain) ParseClock(string? clock) {
        if(clock?.StartsWith("ptp=IEEE1588-2008:")!=true)return(null,null);
        var parts=clock[18..].Split(':');if(parts.Length!=2 || parts[0].Split('-').Length!=8 || parts[0].Split('-').Any(s=>s.Length!=2 || !s.All(Uri.IsHexDigit)))throw new InvalidDataException("Explicit PTP identity and domain required.");return(parts[0],Number(parts[1],0,127));
    }
    private static RtpMediaDescription Build(Section s) {
        var map=s.Mapping?.Split('/')??throw new InvalidDataException("SDP rtpmap required.");if(map.Length<2 || map.Length>3)throw new InvalidDataException("Invalid SDP rtpmap.");
        return new(s.Kind,s.Address??throw new InvalidDataException("SDP connection required."),s.Port,s.Pt,map[0].ToUpperInvariant(),Number(map[1],1,1000000),map.Length==3?Number(map[2],1,8):1,s.Parameters);
    }
    private static int Number(string s,int min,int max)=>int.TryParse(s,NumberStyles.None,CultureInfo.InvariantCulture,out int n) && n>=min && n<=max?n:throw new InvalidDataException("SDP number outside supported bounds.");
    private sealed class Section {public string Kind="";public int Port,Pt,FrameBytes;public IPAddress? Address;public string? Mapping,Fps,Clock;public Dictionary<string,string> Parameters=new(StringComparer.OrdinalIgnoreCase);}
}
