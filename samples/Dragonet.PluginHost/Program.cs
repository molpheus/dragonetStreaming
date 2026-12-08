using System.Text.Json;
using Dragonet.Core;
using Dragonet.Sdk;

// References only the packaged SDK/Core DLLs. No plugin ProjectReference.
if(args.Length < 2 || args[0] is not ("list" or "audio" or "video" or "vp8" or "vp9" or "av1")) {
    Console.Error.WriteLine("Usage: Dragonet.PluginHost [list|audio|video|vp8|vp9|av1] BUNDLE_ROOT [PORT]");
    return 2;
}
string root=Path.GetFullPath(args[1]);
// WASAPI also uses Core. Share it with the host to keep one Core type identity.
await using var catalog=new PluginCatalog([typeof(AppSettings).Assembly]);
foreach(var dir in Directory.GetDirectories(Path.Combine(root,"plugins")).Order()) {
    // WinUI output requires a WinUI application and its shared UI assemblies.
    if(Path.GetFileName(dir)=="Dragonet.Output.WinUI")continue;
    await catalog.LoadAsync(dir);
}
if(catalog.Errors.Count!=0)throw new InvalidOperationException(string.Join(Environment.NewLine,catalog.Errors));
if(args[0]=="list") {
    Console.WriteLine(JsonSerializer.Serialize(catalog.Entries.Select(e=>new{e.Info,e.Capabilities}),new JsonSerializerOptions{WriteIndented=true}));
    return 0;
}
T Create<T>(string id) where T:IPlugin => (T)(catalog.Entries.Single(e=>e.Info.Id==id).Create());
bool audio=args[0]=="audio";
string codec=args[0] switch{"vp8"=>"Vp8","vp9"=>"Vp9","av1"=>"Av1",_=>"Bgra"};
string codecPlugin=CodecSelection.Plugin(codec);
int port=args.Length>2?int.Parse(args[2]):18500;
var settings=new AppSettings {
    Width=320,Height=180,Fps=30,Codec=codec,CodecId=codecPlugin,ReceiveCodecId=codecPlugin,Encoder=CodecSelection.Encoder(codec),
    Destination="127.0.0.1",SendPort=port,ReceivePort=port,
    TransportId=audio?"transport.rtp2110":"transport.udp",ReceiveTransportId=audio?"transport.rtp2110":"transport.udp",
    AudioEnabled=audio,AudioOnly=audio,RtpAudioChannels=8,RtpAudioEncoding="L24",
    AudioChannelOrder="SMPTE2110.(SGRP,SGRP)",AudioSendPort=port+2,AudioReceivePort=port+2
};
var videoSink=new VideoSink();var audioSink=new AudioSink();
// Sessions own their plugin instances, including unused video placeholders in audio-only mode.
// Always create separate transport and codec instances for sender and receiver.
await using var rx=new ReceiverSession(Create<ITransportPlugin>(settings.ReceiveTransportId),Create<ICodecPlugin>(codecPlugin),videoSink,audio?audioSink:null);
await using var tx=new SenderSession(Create<IInputPlugin>("input.test"),Create<ICodecPlugin>(codecPlugin),Create<ITransportPlugin>(settings.TransportId),audio?Create<IAudioInputPlugin>("audio.test.tone"):null);
using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(15));
await rx.StartAsync(settings);
await Task.Delay(150,deadline.Token); // Allow the receive worker to bind before transmission.
await tx.StartAsync(settings);
await Task.Delay(2500,deadline.Token);
await tx.StopAsync();await rx.StopAsync();
if(tx.Error!=null || rx.Error!=null)throw new InvalidOperationException($"TX={tx.Error}; RX={rx.Error}");
if(audio && (audioSink.Packets==0 || audioSink.Nonzero.Any(v=>!v)))throw new InvalidDataException("Expected nonzero PCM in all 8 channels.");
if(!audio && videoSink.Frames==0)throw new InvalidDataException("No valid BGRA frames received.");
Console.WriteLine(JsonSerializer.Serialize(new{mode=args[0],passed=true,videoSink.Frames,audioSink.Packets,nonzeroChannels=audioSink.Nonzero,txError=tx.Error,rxError=rx.Error,sdp=tx.SessionDescription},new JsonSerializerOptions{WriteIndented=true}));
return 0;

sealed class VideoSink:PluginBase,IOutputPlugin {
    public override PluginInfo Info=>new("sample.video.sink","Sample BGRA validator","1.0.0");
    public override IReadOnlyList<Capability> Capabilities=>[];
    public object? View=>null;public long Frames{get;private set;}
    public ValueTask PresentAsync(VideoFrame frame,CancellationToken token) {
        token.ThrowIfCancellationRequested();
        if(frame.Metadata.Codec!=CodecId.Bgra || frame.Buffer.CpuMemory.Length!=frame.Metadata.Width*frame.Metadata.Height*4)throw new InvalidDataException("Invalid BGRA frame.");
        Frames++;return ValueTask.CompletedTask; // Borrowed frame: do not dispose or retain it here.
    }
}
sealed class AudioSink:PluginBase,IAudioOutputPlugin {
    public override PluginInfo Info=>new("sample.audio.sink","Sample 8ch PCM validator","1.0.0");
    public override IReadOnlyList<Capability> Capabilities=>[];
    public AudioPlaybackPosition? PlaybackPosition=>null;
    public long Packets{get;private set;}public bool[] Nonzero{get;}=new bool[8];
    public ValueTask WriteAudioAsync(AudioPacket packet,CancellationToken token) {
        token.ThrowIfCancellationRequested();var f=packet.Format;
        if(f.Channels!=8 || f.Bits!=24 || packet.Data.Length!=f.PacketBytes)throw new InvalidDataException("Expected 8ch24 PCM/240 frames.");
        for(int i=0;i<AudioFormat.PacketFrames;i++)for(int c=0;c<8;c++)Nonzero[c]|=f.Read(packet.Data.AsSpan(i*f.BlockAlign+c*f.SampleBytes))!=0;
        Packets++;return ValueTask.CompletedTask; // Copy if retaining data after return.
    }
}
