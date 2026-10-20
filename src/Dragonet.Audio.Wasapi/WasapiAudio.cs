using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Threading.Channels;
using Dragonet.Core;
using Dragonet.Sdk;
using NAudio.CoreAudioApi;
using NAudio.Wave;
namespace Dragonet.Audio.Wasapi;

// Each WASAPI client and all its services live on one dedicated MTA worker.
public abstract class WasapiPlugin : PluginBase,IAudioDeviceProvider {
    public Task<IReadOnlyList<AudioDevice>> GetAudioDevicesAsync(bool output,CancellationToken token=default)=>Task.Run<IReadOnlyList<AudioDevice>>(()=>{
        if(!OperatingSystem.IsWindows())throw new PlatformNotSupportedException("WASAPI requires Windows.");
        using var enumerator=new MMDeviceEnumerator();var result=new List<AudioDevice>();
        foreach(var device in enumerator.EnumerateAudioEndPoints(output?DataFlow.Render:DataFlow.Capture,DeviceState.Active))using(device){token.ThrowIfCancellationRequested();using var client=device.CreateAudioClient();var format=client.MixFormat;result.Add(new(device.ID,device.FriendlyName){Channels=format.Channels,SampleRate=format.SampleRate});}
        return result;
    },token);
    private CancellationTokenSource? stopping;private Task? worker;
    public override async ValueTask StartAsync(CancellationToken token=default) {
        if(!OperatingSystem.IsWindows())throw new PlatformNotSupportedException("WASAPI audio requires Windows.");
        if(Running)throw new InvalidOperationException("Already started.");
        stopping=new();var ready=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await base.StartAsync(token);
        worker=Task.Factory.StartNew(()=> {
            try {if(OperatingSystem.IsWindows())Run(ready,stopping.Token);else throw new PlatformNotSupportedException();}
            catch(OperationCanceledException)when(stopping.IsCancellationRequested){ready.TrySetCanceled();}
            catch(Exception e){LastError=e.Message;ready.TrySetException(e);OnFailure(e);}
        },CancellationToken.None,TaskCreationOptions.LongRunning,TaskScheduler.Default);
        try{await ready.Task.WaitAsync(token);}catch{await StopAsync();throw;}
    }
    [SupportedOSPlatform("windows")]
    protected abstract void Run(TaskCompletionSource ready,CancellationToken token);
    protected virtual void OnFailure(Exception error){}
    public override async ValueTask StopAsync() {
        stopping?.Cancel();if(worker!=null)await worker;worker=null;stopping?.Dispose();stopping=null;
        await base.StopAsync();
    }
    [SupportedOSPlatform("windows")]
    protected MMDevice OpenDevice(MMDeviceEnumerator devices,DataFlow flow,string key) {
        string id=Settings.Get(key);
        var device=id.Length==0?devices.GetDefaultAudioEndpoint(flow,Role.Multimedia):devices.GetDevice(id);
        if(device.DataFlow!=flow || device.State!=DeviceState.Active){device.Dispose();throw new InvalidOperationException("選択した音声機器が接続されていないか、入出力の種類が一致しません。");}
        return device;
    }
    [SupportedOSPlatform("windows")]
    protected static void InitializeClient(AudioClient client,AudioPcmFormat format) {
        if(client.MixFormat.Channels<format.Channels)throw new NotSupportedException($"音声機器の現在の形式は{client.MixFormat.Channels}chです。要求した{format.Channels}chに対応する機器・Windowsの出力設定を選択してください。");
        client.Initialize(AudioClientShareMode.Shared,
        AudioClientStreamFlags.AutoConvertPcm|AudioClientStreamFlags.SrcDefaultQuality,300_000,0,
        new WaveFormatExtensible(AudioFormat.SampleRate,format.Bits,format.Channels),Guid.Empty);
    }
}

public sealed class WasapiMicrophone : WasapiPlugin,IAudioInputPlugin {
    private Channel<AudioPacket>? packets;
    public override PluginInfo Info=>new("audio.wasapi.microphone","Windows microphone (WASAPI)","1.0.0");
    public override IReadOnlyList<Capability> Capabilities=>[new("Microphone",OperatingSystem.IsWindows(),"48kHz 1..8 channel PCM16/24; QPC timestamps; 5ms packets")];
    public override async ValueTask StartAsync(CancellationToken token=default) {
        packets=Channel.CreateBounded<AudioPacket>(new BoundedChannelOptions(40){FullMode=BoundedChannelFullMode.DropOldest,SingleReader=true,SingleWriter=true});
        await base.StartAsync(token);
    }
    protected override void OnFailure(Exception error)=>packets?.Writer.TryComplete(error);
    [SupportedOSPlatform("windows")]
    protected override void Run(TaskCompletionSource ready,CancellationToken token) {
        using var devices=new MMDeviceEnumerator();using var device=OpenDevice(devices,DataFlow.Capture,"microphoneDevice");
        using var client=device.CreateAudioClient();var format=AudioPcmFormat.FromSettings(Settings);InitializeClient(client,format);var capture=client.AudioCaptureClient;
        var partial=new byte[format.PacketBytes];int used=0;long pts=0;ulong sequence=0;
        client.Start();ready.TrySetResult();
        try {
            while(!token.IsCancellationRequested) {
                while(capture.GetNextPacketSize()>0) {
                    var pointer=capture.GetBuffer(out int frames,out var flags,out _,out long qpc);
                    try {
                        if((flags&AudioClientBufferFlags.DataDiscontinuity)!=0){used=0;Metrics.Add("audio_capture_discontinuities");}
                        bool badTime=(flags&AudioClientBufferFlags.TimestampError)!=0 || qpc<=0;
                        long start=badTime?AudioFormat.NowUs-(long)frames*1_000_000/AudioFormat.SampleRate:qpc/10;
                        if(badTime)Metrics.Add("audio_capture_timestamp_fallbacks");
                        var data=new byte[checked(frames*format.BlockAlign)];
                        if((flags&AudioClientBufferFlags.Silent)==0)Marshal.Copy(pointer,data,0,data.Length);
                        int offset=0;
                        while(offset<data.Length) {
                            if(used==0)pts=start+(long)(offset/format.BlockAlign)*1_000_000/AudioFormat.SampleRate;
                            int count=Math.Min(partial.Length-used,data.Length-offset);data.AsSpan(offset,count).CopyTo(partial.AsSpan(used));used+=count;offset+=count;
                            if(used==partial.Length) {
                                int peak=0,nonzero=0;for(int i=0;i<partial.Length;i+=format.SampleBytes){int sample=format.Read(partial.AsSpan(i));peak=Math.Max(peak,Math.Abs(sample));if(sample!=0)nonzero++;}
                                Metrics.Add("audio_nonzero_samples",nonzero);Metrics.Time("audio_capture_peak_dbfs",peak>0?20*Math.Log10(peak/(format.Maximum+1.0)):-96.33);
                                packets!.Writer.TryWrite(new(0,++sequence,pts,Stopwatch.Frequency,partial){Format=format});
                                partial=new byte[format.PacketBytes];used=0;Metrics.Add("audio_captured_packets");
                            }
                        }
                    } finally {capture.ReleaseBuffer(frames);}
                }
                token.WaitHandle.WaitOne(2);
            }
        } finally {client.Stop();packets!.Writer.TryComplete();}
    }
    public async IAsyncEnumerable<AudioPacket> ReadAudioAsync([EnumeratorCancellation]CancellationToken token) {
        var channel=packets??throw new InvalidOperationException("Microphone not started.");
        await foreach(var packet in channel.Reader.ReadAllAsync(token))yield return packet;
    }
}

public sealed class WasapiSpeaker : WasapiPlugin,IAudioOutputPlugin {
    private AudioPlayoutBuffer? buffer;private long deviceUs;private AudioPlaybackPosition? position;
    private int monitorPair;private AudioPcmFormat outputFormat=AudioPcmFormat.Mono16;
    public AudioPlaybackPosition? PlaybackPosition=>Volatile.Read(ref position);
    public override PluginInfo Info=>new("audio.wasapi.speaker","Windows audio output (WASAPI)","1.0.0");
    public override IReadOnlyList<Capability> Capabilities=>[new("Synchronized playback",OperatingSystem.IsWindows(),"WASAPI hardware clock; bounded PCM jitter buffer and silence for packet loss")];
    public override ValueTask InitializeAsync(PluginSettings settings,CancellationToken token=default) {
        var source=AudioPcmFormat.FromSettings(settings);monitorPair=settings.Int("audioMonitorPair",0);
        if(monitorPair is <-1 or >4 || (monitorPair>0 && (monitorPair-1)*2>=source.Channels))throw new ArgumentException("指定したモニターチャンネルは受信音声にありません。");
        outputFormat=monitorPair>0?new(2,source.Bits):source;
        buffer=new(settings.Int("audioBufferMs",80),Metrics,outputFormat);return base.InitializeAsync(settings,token);
    }
    public ValueTask WriteAudioAsync(AudioPacket packet,CancellationToken token) {
        token.ThrowIfCancellationRequested();if(LastError!=null)throw new IOException("Audio output failed: "+LastError);
        if(!Running || buffer==null)throw new InvalidOperationException("Audio output not started.");
        if(monitorPair==-1){Metrics.Add("audio_monitor_only_packets");return ValueTask.CompletedTask;}
        packet=AudioMonitor.SelectPair(packet,monitorPair);
        buffer.Push(packet,Interlocked.Read(ref deviceUs),AudioFormat.NowUs);Metrics.Add("audio_queued_packets");return ValueTask.CompletedTask;
    }
    [SupportedOSPlatform("windows")]
    protected override void Run(TaskCompletionSource ready,CancellationToken token) {
        if(monitorPair==-1){ready.TrySetResult();token.WaitHandle.WaitOne();return;}
        using var devices=new MMDeviceEnumerator();using var device=OpenDevice(devices,DataFlow.Render,"speakerDevice");
        using var client=device.CreateAudioClient();var format=outputFormat;InitializeClient(client,format);var render=client.AudioRenderClient;var clock=client.AudioClockClient;
        int capacity=client.BufferSize;var data=new byte[capacity*format.BlockAlign];
        var initial=render.GetBuffer(capacity);Marshal.Copy(data,0,initial,data.Length);render.ReleaseBuffer(capacity,AudioClientBufferFlags.Silent);
        long written=capacity;client.Start();ready.TrySetResult();
        try {
            while(!token.IsCancellationRequested) {
                if(!clock.GetPosition(out ulong rawPosition,out ulong qpc)){token.WaitHandle.WaitOne(1);continue;}
                long playedUs=checked((long)((UInt128)rawPosition*1_000_000/clock.Frequency));
                long correction=Math.Clamp(AudioFormat.NowUs-checked((long)(qpc/10)),0,20_000);
                playedUs+=correction;Interlocked.Exchange(ref deviceUs,playedUs);
                Volatile.Write(ref position,buffer!.Position(playedUs,Stopwatch.GetTimestamp()));
                int padding=client.CurrentPadding,free=capacity-padding;
                if(free>0) {
                    long startUs=Math.Max(written*1_000_000/AudioFormat.SampleRate,playedUs+(long)padding*1_000_000/AudioFormat.SampleRate);
                    buffer.Render(data.AsSpan(0,free*format.BlockAlign),startUs);
                    var pointer=render.GetBuffer(free);Marshal.Copy(data,0,pointer,free*format.BlockAlign);render.ReleaseBuffer(free,AudioClientBufferFlags.None);
                    written=Math.Max(written,(long)Math.Round(startUs*AudioFormat.SampleRate/1_000_000.0))+free;
                    Metrics.Add("audio_played_samples",free);
                }
                token.WaitHandle.WaitOne(2);
            }
        } finally {Volatile.Write(ref position,null);client.Stop();}
    }
}
