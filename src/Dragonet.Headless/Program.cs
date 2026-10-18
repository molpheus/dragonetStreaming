using System.Diagnostics;
using System.Text.Json;
using Dragonet.Core;
using Dragonet.Sdk;
var argsMap=new Dictionary<string,string>();
for(int i=1;i<args.Length;i+=2){if(i+1>=args.Length || !args[i].StartsWith("--"))throw new ArgumentException("Options require --key value.");argsMap[args[i][2..]]=args[i+1];}
string mode=args.FirstOrDefault()??"loopback";
if(mode is not("loopback" or "send" or "receive")){Console.Error.WriteLine("Usage: Dragonet.Headless [loopback|send|receive] --duration 5 --codec H264 --width 1920 --height 1080 --fps 30 --bitrate 8000000 --ip 127.0.0.1 --port 5000 --native-path DIR --source FILE --encoder libx264 --encoder-threads 1 --preset ultrafast --maxrate 0 --bufsize 0 --gop 0 --decoder software --decoder-threads 1 --codec-plugin codec.ffmpeg --audio false --audio-buffer 80 --audio-input audio.wasapi.microphone --audio-output audio.wasapi.speaker --stats FILE");return 2;}
string Get(string key,string fallback)=>argsMap.GetValueOrDefault(key,fallback);int Int(string key,int fallback)=>int.Parse(Get(key,fallback.ToString()));
string codecName=Get("codec","H264");string source=Get("source","");
bool mediaFile=source.Length>0 && !new[]{".h264",".h265",".264",".265"}.Contains(Path.GetExtension(source),StringComparer.OrdinalIgnoreCase);
var settings=new AppSettings{Width=Int("width",640),Height=Int("height",360),Fps=Int("fps",30),Bitrate=Int("bitrate",8_000_000),
    AudioEnabled=bool.Parse(Get("audio",mediaFile?"true":"false")),AudioBufferMs=Int("audio-buffer",80),EncoderPreset=Get("preset","ultrafast"),MaxBitrate=Int("maxrate",0),VbvBufferSize=Int("bufsize",0),GopFrames=Int("gop",0),Codec=codecName,Encoder=Get("encoder",codecName=="H265"?"libx265":"libx264"),Decoder=Get("decoder","software"),DecoderThreads=Int("decoder-threads",1),EncoderThreads=Int("encoder-threads",1),Destination=Get("ip","127.0.0.1"),SendPort=Int("port",5000),ReceivePort=Int("port",5000),
    NativePath=Get("native-path",""),SourcePath=source,InputId=source.Length==0?"input.test":mediaFile?"input.mediafile":"input.annexb",CodecId=Get("codec-plugin",codecName=="Bgra"?"codec.raw":"codec.ffmpeg"),ReceiveCodecId=Get("codec-plugin",codecName=="Bgra"?"codec.raw":"codec.ffmpeg"),PacingBps=Int("pacing",900_000_000),JitterMs=Int("jitter",30)};
await using var catalog=new PluginCatalog();await catalog.LoadAsync(Get("plugins",Path.Combine(AppContext.BaseDirectory,"plugins")));
foreach(var e in catalog.Errors)Console.Error.WriteLine(e);
IPlugin Create(string id)=>catalog.Entries.FirstOrDefault(e=>e.Info.Id==id)?.Create()??throw new InvalidOperationException($"Plugin unavailable: {id}. Run the staging script first.");
SenderSession? tx=null;ReceiverSession? rx=null;var output=new ChecksumOutput(mode=="loopback");int result=0;
using var cancel=new CancellationTokenSource();Console.CancelKeyPress+=(_,e)=>{e.Cancel=true;cancel.Cancel();};
try {
    if(mode!="send"){rx=new((ITransportPlugin)Create(settings.ReceiveTransportId),(ICodecPlugin)Create(settings.ReceiveCodecId),output,settings.AudioEnabled?(Get("audio-output","audio.wasapi.speaker")=="checksum"?new AudioChecksumOutput():(IAudioOutputPlugin)Create(Get("audio-output","audio.wasapi.speaker"))):null);await rx.StartAsync(settings);}
    // Receiver bind runs on its worker; brief startup wait, excluded from reported media timings.
    if(mode=="loopback")await Task.Delay(100,cancel.Token);
    if(mode!="receive"){tx=new((IInputPlugin)Create(settings.InputId),(ICodecPlugin)Create(settings.CodecId),(ITransportPlugin)Create(settings.TransportId),settings.AudioEnabled && !mediaFile?(IAudioInputPlugin)Create(Get("audio-input","audio.wasapi.microphone")):null);await tx.StartAsync(settings);}
    await Task.Delay(TimeSpan.FromSeconds(Int("duration",5)),cancel.Token);
}catch(OperationCanceledException)when(cancel.IsCancellationRequested){}
catch(Exception e){Console.Error.WriteLine(e);result=1;}
finally {
    if(tx!=null)await tx.StopAsync();if(rx!=null)await rx.StopAsync();
    var report=new{mode,settings,frames=output.Frames,checksum=output.Checksum,txError=tx?.Error,rxError=rx?.Error,
        tx=tx?.Books.Select(b=>b.Snapshot()).ToArray(),rx=rx?.Books.Select(b=>b.Snapshot()).ToArray(),display=output.Metrics.Snapshot()};
    var json=JsonSerializer.Serialize(report,new JsonSerializerOptions{WriteIndented=true});Console.WriteLine(json);
    if(argsMap.TryGetValue("stats",out var path)){Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);await File.WriteAllTextAsync(path,json);}
    if(tx?.Error!=null || rx?.Error!=null || (rx!=null && output.Frames==0))result=1;
    if(settings.AudioEnabled && (tx?.SendsAudio??true) && rx!=null && rx.Metrics.Snapshot().Counters.GetValueOrDefault("audio_received_packets")==0)result=1;
    if(tx!=null)await tx.DisposeAsync();if(rx!=null)await rx.DisposeAsync();
}
return result;
sealed class ChecksumOutput(bool local):PluginBase,IOutputPlugin {
    public override PluginInfo Info=>new("output.checksum","Headless CPU checksum","1.0.0");
    public override IReadOnlyList<Capability> Capabilities=>[new("Validation",true,"Validates decoded BGRA frame sizes and calculates a sampled checksum; does not measure physical display")];
    public object? View=>null;public long Frames {get;private set;}public ulong Checksum{get;private set;}
    public ValueTask PresentAsync(VideoFrame f,CancellationToken token) {
        token.ThrowIfCancellationRequested();if(f.Metadata.Codec!=CodecId.Bgra || f.Buffer.Length!=f.Metadata.Width*f.Metadata.Height*4)throw new InvalidDataException("Invalid decoded BGRA frame.");
        var bytes=f.Buffer.CpuMemory.Span;ulong sum=14695981039346656037;for(int i=0;i<bytes.Length;i+=257)sum=(sum^bytes[i])*1099511628211;Checksum=sum;Frames++;Metrics.Add("displayed_frames");if(local)Metrics.Time("loopback_capture_to_checksum_ms",Stopwatch.GetElapsedTime(f.Metadata.CaptureTimestamp).TotalMilliseconds);return ValueTask.CompletedTask;
    }
}
