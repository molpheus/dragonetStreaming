using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using Dragonet.Sdk;
namespace Dragonet.Transport.Udp;
public sealed partial class UdpTransport : PluginBase,ITransportPlugin {
    public override PluginInfo Info=>new("transport.udp","UDP Unicast v1","1.0.0");
    public override IReadOnlyList<Capability> Capabilities=>[new("IPv4",true,"1200-byte datagrams; bounded reassembly; pacing"),new("Retransmit/FEC/RTT",false,"Protocol v2 extension required")];
    private readonly byte[] sendBuffer=new byte[PacketHeader.DatagramSize];
    private Socket? sender;private Socket? receiverSocket;private ulong sequence=1;private long nextSend;private bool receiving;
    private readonly SemaphoreSlim sendLock=new(1,1);
    public override ValueTask InitializeAsync(PluginSettings settings,CancellationToken token=default) {
        if(settings.Int("jitterMs",30)<1 || settings.Int("jitterMs",30)>500 || settings.Int("pacingBps",100_000_000)<1_000_000 || settings.Int("pacingBps",100_000_000)>900_000_000)throw new ArgumentOutOfRangeException(nameof(settings));
        return base.InitializeAsync(settings,token);
    }
    public override async ValueTask StartAsync(CancellationToken token=default) {
        if(Running)throw new InvalidOperationException("Already running.");
        await base.StartAsync(token);sender=new(AddressFamily.InterNetwork,SocketType.Dgram,ProtocolType.Udp){SendBufferSize=256*1024};nextSend=0;sequence=1;
    }
    public async ValueTask SendAsync(VideoFrame frame,IPEndPoint endpoint,CancellationToken token) {
        if(!Running || sender==null)throw new InvalidOperationException("Not started.");
        if(endpoint.AddressFamily!=AddressFamily.InterNetwork)throw new ArgumentException("IPv4 required.");
        if(frame.Buffer.Length>PacketHeader.MaxFrameLength)throw new ArgumentOutOfRangeException(nameof(frame));
        await sendLock.WaitAsync(token);
        try {
            var bytes=sendBuffer;int count=(frame.Buffer.Length+PacketHeader.PayloadSize-1)/PacketHeader.PayloadSize;
            for(int i=0;i<count;i++) {
                token.ThrowIfCancellationRequested();int size=Math.Min(PacketHeader.PayloadSize,frame.Buffer.Length-i*PacketHeader.PayloadSize);
                Packetizer.Header(frame,sequence++,i,count,size).Write(bytes);
                frame.Buffer.CpuMemory.Span.Slice(i*PacketHeader.PayloadSize,size).CopyTo(bytes.AsSpan(PacketHeader.Size));
                var now=Stopwatch.GetTimestamp();if(nextSend<now)nextSend=now;
                while((now=Stopwatch.GetTimestamp())<nextSend) {
                    double remaining=(nextSend-now)*1000.0/Stopwatch.Frequency;
                    if(remaining>=2)await Task.Delay((int)remaining-1,token);else {Thread.SpinWait(32);token.ThrowIfCancellationRequested();}
                }
                await sender.SendToAsync(bytes.AsMemory(0,PacketHeader.Size+size),SocketFlags.None,endpoint,token);
                Metrics.Add("sent_packets");Metrics.Add("sent_bytes",PacketHeader.Size+size);
                nextSend=Stopwatch.GetTimestamp()+(long)((PacketHeader.Size+size)*8.0*Stopwatch.Frequency/Settings.Int("pacingBps",100_000_000));
            }
            Metrics.Add("sent_frames");
        } catch(Exception e)when(e is not OperationCanceledException){LastError=e.Message;throw;}finally {sendLock.Release();}
    }
    public async IAsyncEnumerable<VideoFrame> ReceiveAsync(IPEndPoint bind,[EnumeratorCancellation]CancellationToken token) {
        if(!Running || receiving)throw new InvalidOperationException("Start first; only one receiver per instance.");
        receiving=true;
        using var socket=new Socket(AddressFamily.InterNetwork,SocketType.Dgram,ProtocolType.Udp){ReceiveBufferSize=1024*1024};
        using var assembly=new Reassembler(Settings.Int("jitterMs",30), metrics:Metrics);
        Task<SocketReceiveFromResult>? pendingReceive=null;
        try {
            receiverSocket=socket;try{socket.Bind(bind);}catch(Exception e){LastError=e.Message;throw;}byte[] data=new byte[65536];IPEndPoint? peer=null;double peerLast=0;
            var clock=Stopwatch.StartNew();Task tick=Task.Delay(5,token);
            while(!token.IsCancellationRequested && Running) {
                pendingReceive??=socket.ReceiveFromAsync(data,SocketFlags.None,new IPEndPoint(IPAddress.Any,0),token).AsTask();
                await Task.WhenAny(pendingReceive,tick);
                SocketReceiveFromResult result=new();bool got=false;
                if(pendingReceive.IsCompleted) {
                    try {result=await pendingReceive;got=true;}
                    catch(ObjectDisposedException)when(!Running){}
                    catch(SocketException)when(!Running){}
                    pendingReceive=null;
                }
                if(tick.IsCompleted){await tick;tick=Task.Delay(5,token);}
                if(!Running)yield break;
                double now=clock.Elapsed.TotalMilliseconds;
                if(got) {
                    var source=(IPEndPoint)result.RemoteEndPoint!;
                    if(!PacketHeader.TryRead(data.AsSpan(0,result.ReceivedBytes),out var header))Metrics.Add("invalid_packets");
                    else if(peer==null || peer.Equals(source) || now-peerLast>1000) {
                        peer=source;peerLast=now;
                        if(assembly.Push(data.AsSpan(0,result.ReceivedBytes),now))Volatile.Write(ref videoPeer,new(source,header.StreamId));
                    } else Metrics.Add("foreign_peer_packets");
                }
                while(assembly.Take(now) is {} frame)yield return frame;

            }
        } finally {
            socket.Dispose();
            if(pendingReceive!=null)try{await pendingReceive;}catch(Exception e)when(e is SocketException or ObjectDisposedException or OperationCanceledException){}
            receiving=false;receiverSocket=null;
        }
    }
    public override async ValueTask StopAsync() {await base.StopAsync();sender?.Dispose();sender=null;receiverSocket?.Dispose();receiverSocket=null;audioReceiverSocket?.Dispose();audioReceiverSocket=null;Volatile.Write(ref videoPeer,null);}
}
