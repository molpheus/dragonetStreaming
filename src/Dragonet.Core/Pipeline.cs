using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using Dragonet.Sdk;
namespace Dragonet.Core;
public abstract class PipelineSession : IAsyncDisposable {
    protected readonly CancellationTokenSource stop=new();protected Task? job;protected readonly List<IPlugin> owned=[];
    public MetricBook Metrics {get;}=new();public List<MetricBook> Books {get;}=[];
    public string? Error {get;protected set;}public bool IsRunning=>job is {IsCompleted:false};
    public event Action<string>? Faulted;
    protected void Fault(Exception e){Error=e.Message;Faulted?.Invoke(e.Message);stop.Cancel();}
    public async Task StopAsync() {
        stop.Cancel();if(job!=null)try{await job;}catch(OperationCanceledException){}finally{job=null;}
        foreach(var plugin in owned.AsEnumerable().Reverse())await plugin.StopAsync();
    }
    public async ValueTask DisposeAsync(){await StopAsync();foreach(var p in owned.AsEnumerable().Reverse())await p.DisposeAsync();owned.Clear();stop.Dispose();}
    protected void Own(params IPlugin[] plugins){owned.AddRange(plugins);if(!Books.Contains(Metrics))Books.Add(Metrics);Books.AddRange(plugins.Select(p=>p.Metrics));}
    protected static PluginSettings Configure(AppSettings s,string role)=>new(new(s.Width,s.Height,s.Fps,Enum.Parse<CodecId>(s.Codec)),new Dictionary<string,string>{
        ["role"]=role,["device"]=s.Device,["bitrate"]=s.Bitrate.ToString(),["encoder"]=s.Encoder,["decoder"]=s.Decoder,["decoderThreads"]=s.DecoderThreads.ToString(),["encoderThreads"]=s.EncoderThreads.ToString(),["nativePath"]=s.NativePath,["sourcePath"]=s.SourcePath,
        ["preset"]=s.EncoderPreset,["maxBitrate"]=s.MaxBitrate.ToString(),["vbvBufferSize"]=s.VbvBufferSize.ToString(),["gop"]=s.GopFrames.ToString(),["audioBufferMs"]=s.AudioBufferMs.ToString(),["audioEnabled"]=s.AudioEnabled?"true":"false",
        ["jitterMs"]=s.JitterMs.ToString(),["pacingBps"]=s.PacingBps.ToString()});
    protected static void Validate(AppSettings s){if(s.AudioBufferMs<40 || s.AudioBufferMs>500 || (s.AudioEnabled && (s.SendPort>65534 || s.ReceivePort>65534)))throw new ArgumentOutOfRangeException(nameof(s),"Audio buffer must be 40..500ms; audio uses video port + 1 (video port <=65534).");new EncoderTuning(s.EncoderPreset,s.MaxBitrate,s.VbvBufferSize,s.GopFrames).Validate(s.Bitrate);if(s.EncoderThreads<0 || s.EncoderThreads>64)throw new ArgumentOutOfRangeException(nameof(s.EncoderThreads),"Encoder threads must be 0 (auto) or 1..64.");if(s.DecoderThreads<0 || s.DecoderThreads>64)throw new ArgumentOutOfRangeException(nameof(s.DecoderThreads),"Decoder threads must be 0 (auto) or 1..64.");new VideoFormat(s.Width,s.Height,s.Fps).Validate();if(s.SendPort<1 || s.SendPort>65535 || s.ReceivePort<1 || s.ReceivePort>65535 || s.JitterMs<1 || s.JitterMs>500)throw new ArgumentOutOfRangeException(nameof(s));}
}
public sealed class SenderSession(IInputPlugin input,ICodecPlugin codec,ITransportPlugin transport,IAudioInputPlugin? audioInput=null) : PipelineSession {
    private readonly LatestQueue rawQueue=new();
    public bool IsCompressed=>input.IsCompressed;
    public VideoFormat? ActiveFormat {get;private set;}
    public bool SendsAudio {get;private set;}
    public async Task StartAsync(AppSettings settings) {
        Validate(settings);if(job!=null)throw new InvalidOperationException("Already started.");
        if(!IPAddress.TryParse(settings.Destination,out var address) || address.AddressFamily!=System.Net.Sockets.AddressFamily.InterNetwork)throw new ArgumentException("Destination must be an IPv4 address.");
        Own(input,codec,transport);Books.Add(rawQueue.Metrics);
        if(settings.AudioEnabled && audioInput!=null && !ReferenceEquals(input,audioInput))Own(audioInput);
        var config=Configure(settings,"encode");await input.InitializeAsync(config,stop.Token);
        var media=input as IMediaFileInput;IAudioInputPlugin? activeAudio=media??audioInput;
        if(media!=null)config=new(media.SourceFormat,config.Values);
        ActiveFormat=config.Format;
        bool sendAudio=settings.AudioEnabled && (media?.HasAudio??true);
        SendsAudio=sendAudio;
        if(sendAudio && (activeAudio==null || transport is not IAudioTransportPlugin))throw new NotSupportedException("Audio input and audio-capable transport are required.");
        if(!input.IsCompressed){await codec.InitializeAsync(config,stop.Token);await codec.StartAsync(stop.Token);}
        await transport.InitializeAsync(config,stop.Token);await transport.StartAsync(stop.Token);await input.StartAsync(stop.Token);
        if(sendAudio && !ReferenceEquals(input,activeAudio)){await activeAudio!.InitializeAsync(config,stop.Token);await activeAudio.StartAsync(stop.Token);}
        uint stream;do{stream=BitConverter.ToUInt32(RandomNumberGenerator.GetBytes(4));}while(stream==0);
        job=Task.Run(async()=> {
            var audioJob=sendAudio?PumpAudio():Task.CompletedTask;
            async Task PumpAudio() {
                try {await foreach(var packet in activeAudio!.ReadAudioAsync(stop.Token)) {
                    await ((IAudioTransportPlugin)transport).SendAudioAsync(packet with{StreamId=stream},new(address,settings.SendPort+1),stop.Token);
                    Metrics.Add("audio_sent_packets");
                }}catch(OperationCanceledException)when(stop.IsCancellationRequested){}catch(Exception e){Fault(e);}
            }
            ulong sentId=0;
            Task produce=Task.Run(async()=> {
                Exception? error=null;
                try {await foreach(var frame in input.ReadAsync(stop.Token)) {
                    Metrics.Add("input_frames");
                    // Compressed frames cannot be dropped before transmission without a new keyframe.
                    if(input.IsCompressed)await Send(frame);else rawQueue.Put(frame);
                }}catch(OperationCanceledException)when(stop.IsCancellationRequested){}
                catch(Exception e){error=e;Fault(e);}finally{rawQueue.Complete(error);}
            });
            async Task Send(VideoFrame frame) {
                using(frame) {
                    using var packet=input.IsCompressed?null:await codec.EncodeAsync(frame,stop.Token);
                    var encoded=packet??(input.IsCompressed?frame:null);if(encoded==null)return;
                    // Transport IDs count transmitted access units, not dropped raw capture frames.
                    using var borrowed=new BorrowedFrame(encoded,encoded.Metadata with{StreamId=stream,FrameId=++sentId});
                    await transport.SendAsync(borrowed.Frame,new(address,settings.SendPort),stop.Token);Metrics.Add("sent_frames");
                }
            }
            try {if(!input.IsCompressed)await foreach(var f in rawQueue.ReadAsync(stop.Token))await Send(f);await produce;if(media!=null)await audioJob;}
            catch(OperationCanceledException)when(stop.IsCancellationRequested){}
            catch(Exception e){Fault(e);}finally{stop.Cancel();await produce;await audioJob;rawQueue.Dispose();}
        });
    }
    // A metadata view never owns the original buffer; only its enclosing using scope owns it.
    private sealed class BorrowedFrame : IDisposable {
        public VideoFrame Frame {get;}
        public BorrowedFrame(VideoFrame source,FrameMetadata metadata)=>Frame=new(new BorrowedBuffer(source.Buffer),metadata);
        public void Dispose(){} private sealed class BorrowedBuffer(IVideoBuffer b):IVideoBuffer {
            public MemoryKind Kind=>b.Kind;public Memory<byte> CpuMemory=>b.CpuMemory;public nint NativeHandle=>b.NativeHandle;public int Length=>b.Length;public void Dispose(){}
        }
    }
}
public sealed class ReceiverSession(ITransportPlugin transport,ICodecPlugin codec,IOutputPlugin output,IAudioOutputPlugin? audioOutput=null):PipelineSession {
    private LatestQueue encodedQueue=new(3);
    public object? View=>output.View;
    public async Task StartAsync(AppSettings settings) {
        Validate(settings);if(job!=null)throw new InvalidOperationException("Already started.");Own(transport,codec,output);Books.Add(encodedQueue.Metrics);
        var config=Configure(settings,"decode");
        AvSynchronizer? synchronizer=null;
        if(settings.AudioEnabled) {
            if(audioOutput==null || transport is not IAudioTransportPlugin)throw new NotSupportedException("Audio output and audio-capable transport are required.");
            Own(audioOutput);await audioOutput.InitializeAsync(config,stop.Token);await audioOutput.StartAsync(stop.Token);
            // File inputs discover FPS after receiver startup. Reserve for the
            // protocol's 60fps ceiling so startup synchronization cannot evict
            // reference frames merely because the GUI showed a lower FPS.
            Books.Remove(encodedQueue.Metrics);encodedQueue.Dispose();encodedQueue=new((int)Math.Ceiling(60*settings.AudioBufferMs/1000.0)+6);Books.Add(encodedQueue.Metrics);
            synchronizer=new(audioOutput,Metrics);
        }
        foreach(var p in new IPlugin[]{codec,output,transport}){await p.InitializeAsync(config,stop.Token);await p.StartAsync(stop.Token);}
        job=Task.Run(async()=> {
            var audioJob=settings.AudioEnabled?PumpAudio():Task.CompletedTask;
            async Task PumpAudio() {
                try {await foreach(var packet in ((IAudioTransportPlugin)transport).ReceiveAudioAsync(new(IPAddress.Any,settings.ReceivePort+1),stop.Token)) {
                    await audioOutput!.WriteAudioAsync(packet,stop.Token);Metrics.Add("audio_received_packets");
                }}catch(OperationCanceledException)when(stop.IsCancellationRequested){}catch(Exception e){Fault(e);}
            }
            var produce=Task.Run(async()=> {
                Exception? error=null;try {await foreach(var frame in transport.ReceiveAsync(new(IPAddress.Any,settings.ReceivePort),stop.Token)) {Metrics.Add("received_frames");encodedQueue.Put(frame);}}
                catch(OperationCanceledException)when(stop.IsCancellationRequested){}catch(Exception e){error=e;Fault(e);}finally{encodedQueue.Complete(error);}
            });
            bool keyRequired=true;ulong last=0;uint stream=0;CodecId id=CodecId.Bgra;int width=0,height=0;
            try {
                await foreach(var frame in encodedQueue.ReadAsync(stop.Token)) {
                    using(frame) {
                        var m=frame.Metadata;
                        if(stream!=m.StreamId || id!=m.Codec || width!=m.Width || height!=m.Height || (last!=0 && m.FrameId!=last+1)) {
                            keyRequired=true;await codec.ResetDecoderAsync();Metrics.Add("dependency_resets");
                        }
                        stream=m.StreamId;id=m.Codec;width=m.Width;height=m.Height;last=m.FrameId;
                        if(keyRequired && !m.Keyframe){Metrics.Add("dependency_dropped");continue;}
                        try {
                            using var decoded=await codec.DecodeAsync(frame,stop.Token);if(decoded==null)continue;keyRequired=false;
                            double age=Stopwatch.GetElapsedTime(frame.Metadata.ReceivedTimestamp).TotalMilliseconds;
                            if(age>Math.Max(settings.AudioEnabled?settings.AudioBufferMs+150:100,settings.JitterMs*2)){Metrics.Add("stale_dropped");keyRequired=true;await codec.ResetDecoderAsync();continue;}
                            if(synchronizer!=null && !await synchronizer.WaitAsync(decoded.Metadata,settings.AudioBufferMs,stop.Token))continue;
                            await output.PresentAsync(decoded,stop.Token);Metrics.Add("presented_frames");
                            Metrics.Time("receive_to_present_ms",Stopwatch.GetElapsedTime(frame.Metadata.ReceivedTimestamp).TotalMilliseconds);
                        } catch(OperationCanceledException)when(stop.IsCancellationRequested){throw;}
                        catch(Exception e){keyRequired=true;await codec.ResetDecoderAsync();Metrics.Add("decode_errors");Error=e.Message;}
                    }
                }
                await produce;
            }catch(OperationCanceledException)when(stop.IsCancellationRequested){}catch(Exception e){Fault(e);}
            finally{stop.Cancel();await produce;await audioJob;encodedQueue.Dispose();}
        });
    }
}
