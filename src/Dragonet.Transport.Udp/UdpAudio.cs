using System.Net;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using Dragonet.Sdk;
namespace Dragonet.Transport.Udp;
public sealed partial class UdpTransport : IAudioTransportPlugin {
    private Socket? audioReceiverSocket;private bool audioReceiving;
    private sealed record VideoPeer(IPEndPoint Endpoint,uint Stream);
    private VideoPeer? videoPeer;
    public async ValueTask SendAudioAsync(AudioPacket packet,IPEndPoint endpoint,CancellationToken token) {
        var socket=sender??throw new InvalidOperationException("Transport not started.");
        var bytes=AudioDatagram.Write(packet);
        await socket.SendToAsync(bytes,SocketFlags.None,endpoint,token);
        Metrics.Add("audio_sent_packets");Metrics.Add("audio_sent_bytes",bytes.Length);
    }
    public async IAsyncEnumerable<AudioPacket> ReceiveAudioAsync(IPEndPoint bind,[EnumeratorCancellation]CancellationToken token) {
        if(!Running || audioReceiving)throw new InvalidOperationException("Start first; one audio receiver per transport.");audioReceiving=true;
        using var socket=new Socket(AddressFamily.InterNetwork,SocketType.Dgram,ProtocolType.Udp){ReceiveBufferSize=256*1024};
        audioReceiverSocket=socket;
        try {
            socket.Bind(bind);var bytes=new byte[2048];
            while(Running && !token.IsCancellationRequested) {
                SocketReceiveFromResult result;
                try {result=await socket.ReceiveFromAsync(bytes,SocketFlags.None,new IPEndPoint(IPAddress.Any,0),token);}
                catch(Exception e)when(!Running && e is SocketException or ObjectDisposedException){yield break;}
                var peer=Volatile.Read(ref videoPeer);
                if(!AudioDatagram.TryRead(bytes.AsSpan(0,result.ReceivedBytes),out var packet)){Metrics.Add("audio_invalid_packets");continue;}
                if(peer==null || !peer.Endpoint.Equals(result.RemoteEndPoint) || peer.Stream!=packet!.StreamId){Metrics.Add("audio_foreign_packets");continue;}
                Metrics.Add("audio_received_bytes",result.ReceivedBytes);yield return packet!;
            }
        } finally {audioReceiving=false;audioReceiverSocket=null;}
    }
}
