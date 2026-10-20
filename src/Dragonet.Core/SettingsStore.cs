using System.Text.Json;
namespace Dragonet.Core;
public record AppSettings {
    public int Width {get;init;}=1280; public int Height {get;init;}=720; public int Fps {get;init;}=30;
    public int Bitrate {get;init;}=8_000_000; public string Destination {get;init;}="127.0.0.1";
    public int SendPort {get;init;}=5000; public int ReceivePort {get;init;}=5000;
    public int PacingBps {get;init;}=900_000_000;
    public int JitterMs {get;init;}=30; public string Codec {get;init;}="H264";
    public int RtpFrameBytes {get;init;}=131072;
    public int RtpPayloadType {get;init;}=96;public string RtpParameterSets {get;init;}="";
    public int RtpAudioPayloadType {get;init;}=97;
    public string RtpAudioEncoding {get;init;}="L24";
    public int RtpAudioChannels {get;init;}=1;
    public int AudioMonitorPair {get;init;}=0;public double AudioGainDb {get;init;}=0;public bool AudioMute {get;init;}=false;public bool AudioOnly {get;init;}=false;public string AudioChannelOrder {get;init;}="";
    public int AudioSendPort {get;init;}=0; public int AudioReceivePort {get;init;}=0;
    public string AudioDestination {get;init;}="";
    public string ReceiveGroup {get;init;}="";public string AudioReceiveGroup {get;init;}="";
    public string LocalInterface {get;init;}="";
    public string AudioInputDevice {get;init;}="";public string AudioOutputDevice {get;init;}="";
    public string RtpClockMode {get;init;}="local";public string PtpMasterAddress {get;init;}="";public int PtpDomain {get;init;}=127;public string PtpExpectedIdentity {get;init;}="";
    public int EncoderThreads {get;init;}=1; public int DecoderThreads {get;init;}=1;
    public bool AudioEnabled {get;init;}=false;
    public int AudioBufferMs {get;init;}=80;
    public string EncoderPreset {get;init;}="ultrafast";
    public int MaxBitrate {get;init;}=0; public int VbvBufferSize {get;init;}=0; public int GopFrames {get;init;}=0;
    public string Encoder {get;init;}="libx264"; public string Decoder {get;init;}="software";
    public string InputId {get;init;}="input.test";public string CodecId {get;init;}="codec.ffmpeg";
    public string ReceiveCodecId {get;init;}="codec.ffmpeg"; public string TransportId {get;init;}="transport.udp";
    public string ReceiveTransportId {get;init;}="transport.udp";public string Device {get;init;}="Moving test pattern";
    public string OutputId {get;init;}="output.winui";public string SourcePath {get;init;}="";
    public string NativePath {get;init;}="";
    public string CaptureFormatId {get;init;}="";
}
public static class SettingsStore {
    public static async Task SaveAsync(string path,AppSettings settings) {
        var full=Path.GetFullPath(path);Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        var tmp=full+"."+Guid.NewGuid().ToString("N")+".tmp";
        try { await File.WriteAllTextAsync(tmp,JsonSerializer.Serialize(settings,new JsonSerializerOptions{WriteIndented=true}));File.Move(tmp,full,true); }
        finally {if(File.Exists(tmp))File.Delete(tmp);}
    }
    public static async Task<AppSettings> LoadAsync(string path)=>File.Exists(path)
        ? JsonSerializer.Deserialize<AppSettings>(await File.ReadAllTextAsync(path)) ?? new() : new();
}
public sealed class FileLog(string path) {
    private readonly object sync=new();
    public void Write(string message) {lock(sync){Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);File.AppendAllText(path,$"{DateTimeOffset.Now:O} {message}{Environment.NewLine}");}}
}
