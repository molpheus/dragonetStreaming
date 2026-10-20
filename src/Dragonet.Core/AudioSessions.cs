using System.Net;
using Dragonet.Sdk;
namespace Dragonet.Core;
public sealed partial class SenderSession {
    private async Task StartAudioOnlyAsync(AppSettings settings,IPAddress destination) {
        if(!settings.AudioEnabled || settings.TransportId!="transport.rtp2110" || transport is not IAudioTransportPlugin audioTransport)throw new NotSupportedException("Audio-only sessions require RTP transport and enabled audio.");
        Own(input,codec,transport);IAudioInputPlugin source=input as IMediaFileInput??audioInput??throw new NotSupportedException("Audio input required.");
        var config=Configure(settings,"encode");if(!ReferenceEquals(source,input))Own(source);
        await source.InitializeAsync(config,stop.Token);await transport.InitializeAsync(config,stop.Token);await transport.StartAsync(stop.Token);
        SessionDescription=(transport as IRtpSessionTransport)?.CreateSessionDescription(new(destination,settings.SendPort));
        await source.StartAsync(stop.Token);SendsAudio=true;ActiveFormat=config.Format;
        uint stream;do{stream=(uint)Random.Shared.NextInt64(1,uint.MaxValue);}while(stream==0);
        job=Task.Run(async()=>{
            try{await foreach(var packet in source.ReadAudioAsync(stop.Token)){
                await audioTransport.SendAudioAsync(AudioControls.Process(packet) with{StreamId=stream},new(settings.AudioDestination.Length==0?destination:IPAddress.Parse(settings.AudioDestination),RtpSettings.AudioPort(settings,true)),stop.Token);Metrics.Add("audio_sent_packets");
            }}catch(OperationCanceledException)when(stop.IsCancellationRequested){}catch(Exception e){Fault(e);}finally{stop.Cancel();}
        });
    }
}
public sealed partial class ReceiverSession {
    private async Task StartAudioOnlyAsync(AppSettings settings) {
        if(!settings.AudioEnabled || settings.ReceiveTransportId!="transport.rtp2110" || transport is not IAudioTransportPlugin audioTransport || audioOutput==null)throw new NotSupportedException("Audio-only sessions require RTP and an audio output.");
        Own(transport,codec,output,audioOutput);var config=Configure(settings,"decode");
        await audioOutput.InitializeAsync(config,stop.Token);await audioOutput.StartAsync(stop.Token);await transport.InitializeAsync(config,stop.Token);await transport.StartAsync(stop.Token);
        job=Task.Run(async()=>{
            try{await foreach(var packet in audioTransport.ReceiveAudioAsync(new(IPAddress.Any,RtpSettings.AudioPort(settings,false)),stop.Token)){
                AudioMeter.Observe(packet);await audioOutput.WriteAudioAsync(packet,stop.Token);Metrics.Add("audio_received_packets");
            }}catch(OperationCanceledException)when(stop.IsCancellationRequested){}catch(Exception e){Fault(e);}finally{stop.Cancel();}
        });
    }
}
