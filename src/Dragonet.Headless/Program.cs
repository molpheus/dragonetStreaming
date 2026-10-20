using System.Diagnostics;
using System.Text.Json;
using Dragonet.Core;
using Dragonet.Sdk;
var argsMap=new Dictionary<string,string>();
for(int i=1;i<args.Length;i+=2){if(i+1>=args.Length || !args[i].StartsWith("--"))throw new ArgumentException("Options require --key value.");argsMap[args[i][2..]]=args[i+1];}
string mode=args.FirstOrDefault()??"loopback";
if(mode is not("loopback" or "send" or "receive" or "capture-devices" or "audio-devices" or "gpu-probe")){Console.Error.WriteLine("Usage: Dragonet.Headless [loopback|send|receive|capture-devices|audio-devices|gpu-probe] --transport transport.rtp2110 --rtp-frame-bytes 131072 --sdp FILE --input input.windows.capture --device ID --capture-format ID --duration 5 --codec H264 --width 1920 --height 1080 --fps 30 --bitrate 8000000 --ip 127.0.0.1 --port 5000 --native-path DIR --source FILE --encoder libx264 --encoder-threads 1 --preset ultrafast --maxrate 0 --bufsize 0 --gop 0 --decoder software --decoder-threads 1 --codec-plugin codec.ffmpeg --audio false --audio-only false --audio-channels 1 --audio-encoding L24 --channel-order SMPTE2110.(U01) --monitor-pair 0 --audio-gain-db 0 --audio-mute false --audio-buffer 80 --audio-input audio.wasapi.microphone --audio-output audio.wasapi.speaker --stats FILE");return 2;}
string Get(string key,string fallback)=>argsMap.GetValueOrDefault(key,fallback);int Int(string key,int fallback)=>int.Parse(Get(key,fallback.ToString()));
string codecName=Get("codec","H264");string source=Get("source","");
bool mediaFile=source.Length>0 && !new[]{".h264",".h265",".264",".265"}.Contains(Path.GetExtension(source),StringComparer.OrdinalIgnoreCase);
string inputId=Get("input",source.Length==0?"input.test":mediaFile?"input.mediafile":"input.annexb");
if(inputId=="input.windows.capture" && source.Length>0)throw new ArgumentException("Capture input cannot be combined with --source.");
mediaFile=inputId=="input.mediafile";
var settings=new AppSettings{AudioMonitorPair=Int("monitor-pair",0),AudioGainDb=double.Parse(Get("audio-gain-db","0"),System.Globalization.CultureInfo.InvariantCulture),AudioMute=bool.Parse(Get("audio-mute","false")),AudioOnly=bool.Parse(Get("audio-only","false")),AudioChannelOrder=Get("channel-order",""),Width=Int("width",640),Height=Int("height",360),Fps=Int("fps",30),Bitrate=Int("bitrate",8_000_000),
    AudioEnabled=bool.Parse(Get("audio",mediaFile?"true":"false")),AudioBufferMs=Int("audio-buffer",80),EncoderPreset=Get("preset","ultrafast"),MaxBitrate=Int("maxrate",0),VbvBufferSize=Int("bufsize",0),GopFrames=Int("gop",0),Codec=codecName,Encoder=Get("encoder",codecName=="H265"?"libx265":"libx264"),Decoder=Get("decoder","software"),DecoderThreads=Int("decoder-threads",1),EncoderThreads=Int("encoder-threads",1),Destination=Get("ip","127.0.0.1"),SendPort=Int("port",5000),ReceivePort=Int("port",5000),
    NativePath=Get("native-path",""),SourcePath=source,InputId=inputId,Device=Get("device",""),CaptureFormatId=Get("capture-format",""),CodecId=Get("codec-plugin",codecName=="Bgra"?"codec.raw":"codec.ffmpeg"),ReceiveCodecId=Get("codec-plugin",codecName=="Bgra"?"codec.raw":"codec.ffmpeg"),PacingBps=Int("pacing",900_000_000),JitterMs=Int("jitter",30),TransportId=Get("transport","transport.udp"),ReceiveTransportId=Get("transport","transport.udp"),RtpFrameBytes=Int("rtp-frame-bytes",131072),RtpPayloadType=Int("rtp-payload-type",codecName=="H265"?98:96),RtpAudioPayloadType=Int("audio-payload-type",97),RtpAudioEncoding=Get("audio-encoding","L24"),RtpAudioChannels=Int("audio-channels",1),AudioSendPort=Int("audio-send-port",0),AudioReceivePort=Int("audio-receive-port",0),AudioDestination=Get("audio-ip",""),ReceiveGroup=Get("receive-group",""),AudioReceiveGroup=Get("audio-receive-group",""),LocalInterface=Get("interface",""),AudioInputDevice=Get("audio-device",""),AudioOutputDevice=Get("speaker-device",""),RtpClockMode=Get("clock","local"),PtpMasterAddress=Get("ptp-master",""),PtpDomain=Int("ptp-domain",127)};
if(settings.AudioOnly)settings=settings with{AudioEnabled=true};
if(argsMap.TryGetValue("sdp-input",out var inputSdp))settings=RtpSettings.ImportSdp(settings,await File.ReadAllTextAsync(inputSdp));
await using var catalog=new PluginCatalog();await catalog.LoadAsync(Get("plugins",Path.Combine(AppContext.BaseDirectory,"plugins")));
foreach(var e in catalog.Errors)Console.Error.WriteLine(e);
IPlugin Create(string id)=>catalog.Entries.FirstOrDefault(e=>e.Info.Id==id)?.Create()??throw new InvalidOperationException($"Plugin unavailable: {id}. Run the staging script first.");
if(mode=="gpu-probe") {
    await using var plugin=Create("codec.ffmpeg");using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(60));
    var results=await ((ICodecProbe)plugin).ProbeAsync(settings.NativePath,timeout.Token);
    var json=JsonSerializer.Serialize(results,new JsonSerializerOptions{WriteIndented=true});Console.WriteLine(json);
    if(argsMap.TryGetValue("stats",out var path)){Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);await File.WriteAllTextAsync(path,json);}return 0;
}
if(mode=="audio-devices") {
    await using var plugin=Create("audio.wasapi.microphone");var provider=(IAudioDeviceProvider)plugin;
    using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(15));
    var json=JsonSerializer.Serialize(new{inputs=await provider.GetAudioDevicesAsync(false,deadline.Token),outputs=await provider.GetAudioDevicesAsync(true,deadline.Token)},new JsonSerializerOptions{WriteIndented=true});Console.WriteLine(json);
    if(argsMap.TryGetValue("stats",out var path)){Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);await File.WriteAllTextAsync(path,json);}return 0;
}
if(mode=="capture-devices") {
    await using var plugin=Create("input.windows.capture");var capture=(IVideoCaptureInput)plugin;
    using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(30));
    var devices=await capture.GetDevicesAsync(deadline.Token);
    var formats=settings.Device.Length==0?null:await capture.GetFormatsAsync(settings.Device,deadline.Token);
    var json=JsonSerializer.Serialize(new{devices,formats},new JsonSerializerOptions{WriteIndented=true});Console.WriteLine(json);
    if(argsMap.TryGetValue("stats",out var path)){Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);await File.WriteAllTextAsync(path,json);}
    return 0;
}
SenderSession? tx=null;ReceiverSession? rx=null;var output=new ChecksumOutput(mode=="loopback" && settings.ReceiveTransportId!="transport.rtp2110",settings.Decoder=="d3d11va-direct");int result=0;
using var cancel=new CancellationTokenSource();Console.CancelKeyPress+=(_,e)=>{e.Cancel=true;cancel.Cancel();};
try {
    if(mode=="loopback" && settings.TransportId=="transport.rtp2110" && !settings.AudioOnly) {
        await using var probe=(IInputPlugin)Create(settings.InputId);var format=await PipelineSession.ProbeInputFormatAsync(probe,settings,cancel.Token);
        settings=settings with{Width=format.Width,Height=format.Height,Fps=format.Fps};
    }
    if(mode!="send"){rx=new((ITransportPlugin)Create(settings.ReceiveTransportId),(ICodecPlugin)Create(settings.ReceiveCodecId),output,settings.AudioEnabled?(Get("audio-output","audio.wasapi.speaker")=="checksum"?new AudioChecksumOutput():(IAudioOutputPlugin)Create(Get("audio-output","audio.wasapi.speaker"))):null);await rx.StartAsync(settings);}
    // Receiver bind runs on its worker; brief startup wait, excluded from reported media timings.
    if(mode=="loopback")await Task.Delay(100,cancel.Token);
    if(mode!="receive"){tx=new((IInputPlugin)Create(settings.InputId),(ICodecPlugin)Create(settings.CodecId),(ITransportPlugin)Create(settings.TransportId),settings.AudioEnabled && !mediaFile?(IAudioInputPlugin)Create(Get("audio-input","audio.wasapi.microphone")):null);await tx.StartAsync(settings);}
    if(argsMap.TryGetValue("sdp",out var sdpPath)) {
        if(tx?.SessionDescription==null)throw new NotSupportedException("SDP export requires a sending RTP session.");
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(sdpPath))!);await File.WriteAllTextAsync(sdpPath,tx.SessionDescription);
    }
    await Task.Delay(TimeSpan.FromSeconds(Int("duration",5)),cancel.Token);
}catch(OperationCanceledException)when(cancel.IsCancellationRequested){}
catch(Exception e){Console.Error.WriteLine(e);result=1;}
finally {
    string? clockStatus=tx?.ClockStatus??rx?.ClockStatus;if(tx!=null)await tx.StopAsync();if(rx!=null)await rx.StopAsync();
    var report=new{mode,settings,clockStatus,sourceFormat=tx?.ActiveFormat,audioTxLevels=tx?.AudioControls.Meter.Levels.Select(v=>double.IsFinite(v)?(double?)v:null).ToArray(),audioRxLevels=rx?.AudioMeter.Levels.Select(v=>double.IsFinite(v)?(double?)v:null).ToArray(),frames=output.Frames,checksum=output.Checksum,txError=tx?.Error,rxError=rx?.Error,
        tx=tx?.Books.Select(b=>b.Snapshot()).ToArray(),rx=rx?.Books.Select(b=>b.Snapshot()).ToArray(),display=output.Metrics.Snapshot()};
    var json=JsonSerializer.Serialize(report,new JsonSerializerOptions{WriteIndented=true});Console.WriteLine(json);
    if(argsMap.TryGetValue("stats",out var path)){Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);await File.WriteAllTextAsync(path,json);}
    if(tx?.Error!=null || rx?.Error!=null || (rx!=null && !settings.AudioOnly && output.Frames==0))result=1;
    if(settings.AudioEnabled && (tx?.SendsAudio??true) && rx!=null && rx.Metrics.Snapshot().Counters.GetValueOrDefault("audio_received_packets")==0)result=1;
    if(tx!=null)await tx.DisposeAsync();if(rx!=null)await rx.DisposeAsync();
}
return result;
sealed class ChecksumOutput(bool local,bool direct):PluginBase,IOutputPlugin,IGpuVideoOutput {
    public override PluginInfo Info=>new("output.checksum","Headless CPU checksum","1.0.0");
    public override IReadOnlyList<Capability> Capabilities=>[new("Validation",true,"Validates decoded BGRA frame sizes and calculates a sampled checksum; does not measure physical display")];
    public bool AcceptsGpuTextures=>direct;public object? View=>null;public long Frames {get;private set;}public ulong Checksum{get;private set;}
    public ValueTask PresentAsync(VideoFrame f,CancellationToken token) {
        token.ThrowIfCancellationRequested();if(direct && f.Buffer is ID3D11VideoBuffer gpu){gpu.UseTexture(t=>{if(t.Texture==0 || t.Width!=f.Metadata.Width || t.Height!=f.Metadata.Height)throw new InvalidDataException("Invalid GPU texture descriptor.");});Frames++;Metrics.Add("gpu_texture_validated_frames");return ValueTask.CompletedTask;}if(f.Metadata.Codec!=CodecId.Bgra || f.Buffer.Length!=f.Metadata.Width*f.Metadata.Height*4)throw new InvalidDataException("Invalid decoded BGRA frame.");
        var bytes=f.Buffer.CpuMemory.Span;ulong sum=14695981039346656037;for(int i=0;i<bytes.Length;i+=257)sum=(sum^bytes[i])*1099511628211;Checksum=sum;Frames++;Metrics.Add("displayed_frames");if(local)Metrics.Time("loopback_capture_to_checksum_ms",Stopwatch.GetElapsedTime(f.Metadata.CaptureTimestamp).TotalMilliseconds);return ValueTask.CompletedTask;
    }
}
