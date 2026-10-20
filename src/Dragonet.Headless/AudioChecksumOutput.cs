using System.Diagnostics;
using Dragonet.Core;
using Dragonet.Sdk;

// Device-free validation only; this does not measure physical speaker latency.
sealed class AudioChecksumOutput : PluginBase,IAudioOutputPlugin {
    private AudioPcmFormat format=AudioPcmFormat.Mono16;private AudioPlayoutBuffer? buffer;private CancellationTokenSource? stopping;private Task? render;
    public override PluginInfo Info=>new("audio.checksum","Headless audio checksum","1.0.0");
    public override IReadOnlyList<Capability> Capabilities=>[new("Audio validation",true,"Simulated render clock, bounded jitter and PCM checksum; no speaker")];
    public AudioPlaybackPosition? PlaybackPosition=>buffer?.Position(AudioFormat.NowUs,Stopwatch.GetTimestamp());
    public override ValueTask InitializeAsync(PluginSettings settings,CancellationToken token=default) {
        format=AudioPcmFormat.FromSettings(settings);buffer=new(settings.Int("audioBufferMs",80),format:format);return base.InitializeAsync(settings,token);
    }
    public override async ValueTask StartAsync(CancellationToken token=default) {
        await base.StartAsync(token);stopping=new();var cancel=stopping.Token;
        render=Task.Run(async()=> {
            var data=new byte[format.PacketBytes];long next=AudioFormat.NowUs;
            try {while(!cancel.IsCancellationRequested) {
                buffer!.Render(data,next);next+=5000;Metrics.Add("audio_rendered_samples",AudioFormat.PacketFrames);
                long checksum=0;foreach(byte value in data)checksum+=value;Metrics.Add("audio_checksum",checksum);
                for(int c=0;c<format.Channels;c++){long energy=0;for(int i=0;i<AudioFormat.PacketFrames;i++)energy+=Math.Abs(format.Read(data.AsSpan(i*format.BlockAlign+c*format.SampleBytes)));Metrics.Add($"audio_energy_ch{c+1}",energy);}
                double wait=(next-AudioFormat.NowUs)/1000.0;if(wait>0)await Task.Delay(TimeSpan.FromMilliseconds(wait),cancel);
                if(AudioFormat.NowUs-next>100_000)next=AudioFormat.NowUs;
            }}catch(OperationCanceledException)when(cancel.IsCancellationRequested){}
        },cancel);
    }
    public ValueTask WriteAudioAsync(AudioPacket packet,CancellationToken token) {
        token.ThrowIfCancellationRequested();buffer!.Push(packet,AudioFormat.NowUs,AudioFormat.NowUs);Metrics.Add("audio_received_packets");return ValueTask.CompletedTask;
    }
    public override async ValueTask StopAsync() {
        stopping?.Cancel();if(render!=null)await render;render=null;stopping?.Dispose();stopping=null;await base.StopAsync();
    }
}
