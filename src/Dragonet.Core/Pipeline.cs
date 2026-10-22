using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Threading.Channels;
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
    // RTP carries dimensions in SDP, not in every media packet. Discover the
    // local source format before starting a loopback receiver. Caller owns input.
    public static async Task<VideoFormat> ProbeInputFormatAsync(IInputPlugin input,AppSettings settings,CancellationToken token=default) {
        await input.InitializeAsync(Configure(settings,"encode"),token);
        return input is IMediaFileInput file?file.SourceFormat:input is IVideoCaptureInput capture?capture.SourceFormat:Configure(settings,"encode").Format;
    }
    protected static PluginSettings Configure(AppSettings s,string role)=>new(new(s.Width,s.Height,s.Fps,Enum.Parse<CodecId>(s.Codec)),new Dictionary<string,string>{
        ["role"]=role,["device"]=s.Device,["captureFormat"]=s.CaptureFormatId,["bitrate"]=s.Bitrate.ToString(),["encoder"]=s.Encoder,["decoder"]=s.Decoder,["decoderThreads"]=s.DecoderThreads.ToString(),["encoderThreads"]=s.EncoderThreads.ToString(),["nativePath"]=s.NativePath,["sourcePath"]=s.SourcePath,
        ["preset"]=s.EncoderPreset,["maxBitrate"]=s.MaxBitrate.ToString(),["vbvBufferSize"]=s.VbvBufferSize.ToString(),["gop"]=s.GopFrames.ToString(),["audioBufferMs"]=s.AudioBufferMs.ToString(),["audioChannels"]=( (role=="encode"?s.TransportId:s.ReceiveTransportId)=="transport.rtp2110"?s.RtpAudioChannels:1).ToString(),["audioBits"]=( (role=="encode"?s.TransportId:s.ReceiveTransportId)=="transport.rtp2110" && s.RtpAudioEncoding=="L24"?24:16).ToString(),["audioEnabled"]=s.AudioEnabled?"true":"false",["audioOnly"]=s.AudioOnly?"true":"false",["audioMonitorPair"]=s.AudioMonitorPair.ToString(),["audioChannelOrder"]=s.AudioChannelOrder,
        ["jitterMs"]=s.JitterMs.ToString(),["pacingBps"]=s.PacingBps.ToString(),["rtpFrameBytes"]=s.RtpFrameBytes.ToString(),["rtpPayloadType"]=s.RtpPayloadType.ToString(),["rtpParameterSets"]=s.RtpParameterSets,["rtpAudioPayloadType"]=s.RtpAudioPayloadType.ToString(),["rtpAudioEncoding"]=s.RtpAudioEncoding,["rtpAudioChannels"]=s.RtpAudioChannels.ToString(),["audioPort"]=RtpSettings.AudioPort(s,role=="encode").ToString(),["audioDestination"]=s.AudioDestination,["receiveGroup"]=s.ReceiveGroup,["audioReceiveGroup"]=s.AudioReceiveGroup,["localInterface"]=s.LocalInterface,["microphoneDevice"]=s.AudioInputDevice,["speakerDevice"]=s.AudioOutputDevice,["rtpClockMode"]=s.RtpClockMode,["ptpMasterAddress"]=s.PtpMasterAddress,["ptpDomain"]=s.PtpDomain.ToString(),["ptpExpectedIdentity"]=s.PtpExpectedIdentity});
    protected static void Validate(AppSettings s){if(s.AudioBufferMs<40 || s.AudioBufferMs>500 || (s.AudioEnabled && (RtpSettings.AudioPort(s,true)>65535 || RtpSettings.AudioPort(s,false)>65535 || RtpSettings.AudioPort(s,true)<1 || RtpSettings.AudioPort(s,false)<1 || RtpSettings.AudioPort(s,true)==s.SendPort || RtpSettings.AudioPort(s,false)==s.ReceivePort)))throw new ArgumentOutOfRangeException(nameof(s),"Audio buffer must be 40..500ms; audio ports must be 1..65535 and differ from video ports (default RTP video + 2, DNET video + 1).");new EncoderTuning(s.EncoderPreset,s.MaxBitrate,s.VbvBufferSize,s.GopFrames).Validate(s.Bitrate);if(s.EncoderThreads<0 || s.EncoderThreads>64)throw new ArgumentOutOfRangeException(nameof(s.EncoderThreads),"Encoder threads must be 0 (auto) or 1..64.");if(s.DecoderThreads<0 || s.DecoderThreads>64)throw new ArgumentOutOfRangeException(nameof(s.DecoderThreads),"Decoder threads must be 0 (auto) or 1..64.");new VideoFormat(s.Width,s.Height,s.Fps).Validate();if(s.SendPort<1 || s.SendPort>65535 || s.ReceivePort<1 || s.ReceivePort>65535 || s.JitterMs<1 || s.JitterMs>500)throw new ArgumentOutOfRangeException(nameof(s));}
}
public sealed partial class SenderSession(IInputPlugin input,ICodecPlugin codec,ITransportPlugin transport,IAudioInputPlugin? audioInput=null) : PipelineSession {
    private readonly LatestQueue rawQueue=new();
    public AudioControls AudioControls {get;}=new();
    public bool IsCompressed=>input.IsCompressed;
    public VideoFormat? ActiveFormat {get;private set;}
    public bool SendsAudio {get;private set;}
    public string? SessionDescription {get;private set;}
    public string? ClockStatus=>(transport as IRtpClockStatus)?.ClockStatus;
    public async Task StartAsync(AppSettings settings) {
        if(settings.AudioEnabled && settings.RtpAudioChannels>1 && settings.TransportId!="transport.rtp2110")throw new NotSupportedException("Multichannel audio requires RTP.");Validate(settings);AudioControls.Set(settings.AudioGainDb,settings.AudioMute);if(job!=null)throw new InvalidOperationException("Already started.");
        if(!IPAddress.TryParse(settings.Destination,out var address) || address.AddressFamily!=System.Net.Sockets.AddressFamily.InterNetwork)throw new ArgumentException("Destination must be an IPv4 address.");
        if(settings.AudioOnly){await StartAudioOnlyAsync(settings,address);return;}
        Own(input,codec,transport);Books.Add(rawQueue.Metrics);
        if(settings.AudioEnabled && audioInput!=null && !ReferenceEquals(input,audioInput))Own(audioInput);
        var config=Configure(settings,"encode");await input.InitializeAsync(config,stop.Token);
        var media=input as IMediaFileInput;IAudioInputPlugin? activeAudio=media??audioInput;
        if(media!=null)config=new(media.SourceFormat,config.Values);
        if(input is IVideoCaptureInput capture)config=new(capture.SourceFormat,config.Values);
        ActiveFormat=config.Format;
        bool sendAudio=settings.AudioEnabled && (media?.HasAudio??true);
        SendsAudio=sendAudio;
        if(sendAudio && (activeAudio==null || transport is not IAudioTransportPlugin))throw new NotSupportedException("Audio input and audio-capable transport are required.");
        if(!input.IsCompressed){await codec.InitializeAsync(config,stop.Token);await codec.StartAsync(stop.Token);}
        await transport.InitializeAsync(config,stop.Token);
        await transport.StartAsync(stop.Token);
        SessionDescription=(transport as IRtpSessionTransport)?.CreateSessionDescription(new(address,settings.SendPort));await input.StartAsync(stop.Token);
        if(sendAudio && !ReferenceEquals(input,activeAudio)){await activeAudio!.InitializeAsync(config,stop.Token);await activeAudio.StartAsync(stop.Token);}
        uint stream;do{stream=BitConverter.ToUInt32(RandomNumberGenerator.GetBytes(4));}while(stream==0);
        job=Task.Run(async()=> {
            // A real-time source and paced transport can complete every await
            // synchronously. Start audio independently so video always starts.
            var audioJob=sendAudio?Task.Run(PumpAudio):Task.CompletedTask;
            async Task PumpAudio() {
                try {await foreach(var packet in activeAudio!.ReadAudioAsync(stop.Token)) {
                    await ((IAudioTransportPlugin)transport).SendAudioAsync(AudioControls.Process(packet) with{StreamId=stream},new(settings.AudioDestination.Length==0?address:IPAddress.Parse(settings.AudioDestination),RtpSettings.AudioPort(settings,true)),stop.Token);
                    Metrics.Add("audio_sent_packets");
                }}catch(OperationCanceledException)when(stop.IsCancellationRequested){}catch(Exception e){Fault(e);}
            }
            ulong sentId=0;
            // One waiting access unit plus the one in SendAsync. Reserve the
            // waiting slot before encoding, so overload drops only raw input.
            var packets=Channel.CreateBounded<VideoFrame>(new BoundedChannelOptions(1){
                SingleWriter=true,SingleReader=true,FullMode=BoundedChannelFullMode.Wait
            });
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
                    // Transport IDs count transmitted access units, not dropped raw capture frames.
                    using var borrowed=new BorrowedFrame(frame,frame.Metadata with{StreamId=stream,FrameId=++sentId});
                    await transport.SendAsync(borrowed.Frame,new(address,settings.SendPort),stop.Token);Metrics.Add("sent_frames");
                }
            }
            var encodeJob=input.IsCompressed?Task.CompletedTask:Task.Run(async()=> {
                Exception? error=null;
                try {
                    await using var frames=rawQueue.ReadAsync(stop.Token).GetAsyncEnumerator(stop.Token);
                    while(await packets.Writer.WaitToWriteAsync(stop.Token)) {
                        // Take raw input only after reserving room for its encoded output.
                        if(!await frames.MoveNextAsync())break;
                        VideoFrame? packet=null;
                        try {
                            using(frames.Current)packet=await codec.EncodeAsync(frames.Current,stop.Token);
                            if(packet==null)continue;
                            packet.QueueEnteredTimestamp=Stopwatch.GetTimestamp();
                            await packets.Writer.WriteAsync(packet,stop.Token);
                            packet=null; // Ownership transferred to the sender.
                        } finally {packet?.Dispose();}
                    }
                }catch(OperationCanceledException)when(stop.IsCancellationRequested){}
                catch(Exception e){error=e;Fault(e);}
                finally{packets.Writer.TryComplete(error);}
            });
            try {
                if(!input.IsCompressed)await foreach(var packet in packets.Reader.ReadAllAsync(stop.Token)) {
                    Metrics.Time("encoded_queue_ms",Stopwatch.GetElapsedTime(packet.QueueEnteredTimestamp).TotalMilliseconds);
                    await Send(packet);
                }
                await produce;await encodeJob;if(media!=null)await audioJob;
            }
            catch(OperationCanceledException)when(stop.IsCancellationRequested){}
            catch(Exception e){Fault(e);}
            finally {
                stop.Cancel();
                try{await Task.WhenAll(produce,encodeJob,audioJob);}
                finally {
                    while(packets.Reader.TryRead(out var packet))packet.Dispose();
                    rawQueue.Dispose();
                }
            }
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
public sealed partial class ReceiverSession(ITransportPlugin transport,ICodecPlugin codec,IOutputPlugin output,IAudioOutputPlugin? audioOutput=null):PipelineSession {
    private LatestQueue encodedQueue=new(3);
    public AudioMeter AudioMeter {get;}=new();public string? ClockStatus=>(transport as IRtpClockStatus)?.ClockStatus;public object? View=>output.View;
    public async Task StartAsync(AppSettings settings) {
        if(settings.AudioEnabled && settings.RtpAudioChannels>1 && settings.ReceiveTransportId!="transport.rtp2110")throw new NotSupportedException("Multichannel audio requires RTP.");Validate(settings);if(job!=null)throw new InvalidOperationException("Already started.");if(settings.AudioOnly){await StartAudioOnlyAsync(settings);return;}Own(transport,codec,output);Books.Add(encodedQueue.Metrics);
        if((settings.Decoder=="d3d11va-direct")!=(output is IGpuVideoOutput{AcceptsGpuTextures:true}))throw new NotSupportedException("Direct D3D11 decoding and GPU preview must be selected together.");
        var config=Configure(settings,"decode");
        // A bounded startup window prevents a slow first hardware decode from
        // evicting its own following references and forcing endless re-creation.
        int capacity=Math.Max(settings.Decoder.StartsWith("d3d11va")?16:3,settings.AudioEnabled?(int)Math.Ceiling(60*settings.AudioBufferMs/1000.0)+6:3);
        Books.Remove(encodedQueue.Metrics);encodedQueue.Dispose();encodedQueue=new(capacity);Books.Add(encodedQueue.Metrics);
        AvSynchronizer? synchronizer=null;
        if(settings.AudioEnabled) {
            if(audioOutput==null || transport is not IAudioTransportPlugin)throw new NotSupportedException("Audio output and audio-capable transport are required.");
            Own(audioOutput);await audioOutput.InitializeAsync(config,stop.Token);await audioOutput.StartAsync(stop.Token);
            // File inputs discover FPS after receiver startup. Reserve for the
            // protocol's 60fps ceiling so startup synchronization cannot evict
            // reference frames merely because the GUI showed a lower FPS.
            synchronizer=new(audioOutput,Metrics);
        }
        foreach(var p in new IPlugin[]{codec,output,transport}){await p.InitializeAsync(config,stop.Token);await p.StartAsync(stop.Token);}
        job=Task.Run(async()=> {
            var audioJob=settings.AudioEnabled?PumpAudio():Task.CompletedTask;
            async Task PumpAudio() {
                try {await foreach(var packet in ((IAudioTransportPlugin)transport).ReceiveAudioAsync(new(IPAddress.Any,RtpSettings.AudioPort(settings,false)),stop.Token)) {
                    AudioMeter.Observe(packet);await audioOutput!.WriteAudioAsync(packet,stop.Token);Metrics.Add("audio_received_packets");
                }}catch(OperationCanceledException)when(stop.IsCancellationRequested){}catch(Exception e){Fault(e);}
            }
            var produce=Task.Run(async()=> {
                Exception? error=null;try {await foreach(var frame in transport.ReceiveAsync(new(IPAddress.Any,settings.ReceivePort),stop.Token)) {Metrics.Add("received_frames");encodedQueue.Put(frame);}}
                catch(OperationCanceledException)when(stop.IsCancellationRequested){}catch(Exception e){error=e;Fault(e);}finally{encodedQueue.Complete(error);}
            });
            bool keyRequired=true,gpuRecovery=false;int gpuLosses=0;ulong last=0;uint stream=0;CodecId id=CodecId.Bgra;int width=0,height=0;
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
                            // Decode completed, so reference state remains valid even
                            // when this presentation is late. Resetting here makes
                            // slow GPU initialization repeat at every keyframe.
                            if(age>Math.Max(settings.AudioEnabled?settings.AudioBufferMs+150:100,settings.JitterMs*2)){Metrics.Add("stale_dropped");continue;}
                            if(synchronizer!=null && !await synchronizer.WaitAsync(decoded.Metadata,settings.AudioBufferMs,stop.Token))continue;
                            await output.PresentAsync(decoded,stop.Token);Metrics.Add("presented_frames");
                            if(gpuRecovery){gpuRecovery=false;Error=null;Metrics.Add("gpu_device_recoveries");}
                            Metrics.Time("receive_to_present_ms",Stopwatch.GetElapsedTime(frame.Metadata.ReceivedTimestamp).TotalMilliseconds);
                        } catch(OperationCanceledException)when(stop.IsCancellationRequested){throw;}
                        catch(GpuDeviceLostException e){if(++gpuLosses>3)throw;keyRequired=true;gpuRecovery=true;Error=e.Message;Metrics.Add("gpu_device_losses");await codec.ResetDecoderAsync();}
                        catch(Exception e){keyRequired=true;await codec.ResetDecoderAsync();Metrics.Add("decode_errors");Error=e.Message;}
                    }
                }
                await produce;
            }catch(OperationCanceledException)when(stop.IsCancellationRequested){}catch(Exception e){Fault(e);}
            finally{stop.Cancel();await produce;await audioJob;encodedQueue.Dispose();}
        });
    }
}
