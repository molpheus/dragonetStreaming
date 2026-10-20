using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
namespace Dragonet.Transport.Rtp;

// Software timestamped, pinned-leader PTPv2 E2E follower. Never changes the OS clock.
// No BMCA, leader operation, peer-delay or hardware timestamping is claimed.
public sealed class PtpClockClient : IMediaReferenceClock,IAsyncDisposable {
    private readonly IPAddress local,leader;private readonly byte domain;private readonly int eventPort,generalPort,leaderEventPort;
    private readonly LocalReferenceClock raw=new();private readonly byte[] identity=RandomNumberGenerator.GetBytes(10);
    private readonly CancellationTokenSource stop=new();private readonly object gate=new();
    private Socket? events,general;private Task[] workers=[];private readonly Dictionary<ushort,Sync> syncs=[];private readonly Dictionary<ushort,Request> requests=[];
    private readonly PtpServo servo=new();private byte[]? parent;private string gm="";private long announced;private double announceTimeout=3,syncTimeout=.5,requestInterval=.125;private long lastRequest;private Sync? latest;private ushort sequence;
    private bool disposed,completedSync;private ushort completedSequence;public string? LastError {get;private set;}
    private long offsetAnchor,offsetStart,offsetTarget,offsetDuration=1;
    private sealed class Sync {public long T1,T2,Correction,Observed;public bool HasOrigin,HasReceive;}
    private sealed record Request(long T1,long T2,long T3,long Correction);
    public PtpClockClient(IPAddress local,IPAddress leader,int domain,int eventPort=319,int generalPort=320,int leaderEventPort=319) {
        if(domain is <0 or >127 || local.AddressFamily!=AddressFamily.InterNetwork || leader.AddressFamily!=AddressFamily.InterNetwork || RtpNetwork.Multicast(leader))throw new ArgumentException("PTP requires IPv4 local/leader addresses and domain 0..127.");
        this.local=local;this.leader=leader;this.domain=(byte)domain;this.eventPort=eventPort;this.generalPort=generalPort;this.leaderEventPort=leaderEventPort;
        identity[0]|=2;identity[8]=0;identity[9]=1;
    }
    public bool Synchronized {get{lock(gate)return !disposed && !stop.IsCancellationRequested && latest!=null && Stopwatch.GetElapsedTime(latest.Observed).TotalSeconds<syncTimeout && announced!=0 && Stopwatch.GetElapsedTime(announced).TotalSeconds<announceTimeout && servo.Locked;}}
    public string Grandmaster {get{lock(gate)return gm;}}
    public int Domain=>domain;
    public string Description=>Synchronized?$"PTPv2 software follower / GM {Grandmaster} / domain {domain} / not hardware-validated":$"PTP unlocked / domain {domain}";
    public long NanosecondsAt(long qpc) {lock(gate){if(!Synchronized)throw new IOException("PTP clock lost synchronization; media stopped.");return raw.NanosecondsAt(qpc)-OffsetAt(qpc);}}
    private long OffsetAt(long qpc) {long elapsed=Math.Clamp(qpc-offsetAnchor,0,offsetDuration);return offsetStart+(long)((Int128)(offsetTarget-offsetStart)*elapsed/offsetDuration);}
    public async Task StartAsync(CancellationToken token=default,TimeSpan? timeout=null) {
        if(events!=null)throw new InvalidOperationException("PTP already started.");
        try {
            events=Bind(eventPort);general=Bind(generalPort);
            workers=[Listen(events),Listen(general),RequestLoop()];
            using var deadline=CancellationTokenSource.CreateLinkedTokenSource(token,stop.Token);deadline.CancelAfter(timeout??TimeSpan.FromSeconds(10));
            while(!Synchronized){if(LastError!=null)throw new IOException(LastError);await Task.Delay(20,deadline.Token);}
        }catch{await DisposeAsync();throw;}
    }
    private Socket Bind(int port) {
        var socket=new Socket(AddressFamily.InterNetwork,SocketType.Dgram,ProtocolType.Udp);
        try{socket.SetSocketOption(SocketOptionLevel.Socket,SocketOptionName.ReuseAddress,true);socket.Bind(new IPEndPoint(IPAddress.Any,port));socket.SetSocketOption(SocketOptionLevel.IP,SocketOptionName.AddMembership,new MulticastOption(IPAddress.Parse("224.0.1.129"),local));return socket;}
        catch{socket.Dispose();throw;}
    }
    private async Task Listen(Socket socket) {
        var bytes=new byte[2048];
        try {while(!stop.IsCancellationRequested){var read=await socket.ReceiveFromAsync(bytes,SocketFlags.None,new IPEndPoint(IPAddress.Any,0),stop.Token);long received=Stopwatch.GetTimestamp();if(((IPEndPoint)read.RemoteEndPoint).Address.Equals(leader))Accept(bytes.AsSpan(0,read.ReceivedBytes),received);}}
        catch(Exception e)when(stop.IsCancellationRequested && e is OperationCanceledException or ObjectDisposedException or SocketException){}
        catch(Exception e){LastError=e.Message;stop.Cancel();}
    }
    private void Accept(ReadOnlySpan<byte> b,long qpc) {
        if(b.Length<34 || (b[1]&15)!=2 || b[4]!=domain)return;
        int length=BinaryPrimitives.ReadUInt16BigEndian(b[2..]);if(length<34 || length>b.Length)return;b=b[..length];
        int type=b[0]&15;ushort seq=BinaryPrimitives.ReadUInt16BigEndian(b[30..]);long correction=BinaryPrimitives.ReadInt64BigEndian(b[8..])/65536;
        if(Math.Abs((double)correction)>1_000_000_000)return;
        lock(gate) {
            if(type==11) {
                if(length<64 || (BinaryPrimitives.ReadUInt16BigEndian(b[6..])&8)==0 || b[48]==255)return;
                var next=b.Slice(20,10).ToArray();string grandmaster=string.Join("-",b.Slice(53,8).ToArray().Select(v=>v.ToString("X2")));
                if(parent==null || !next.AsSpan().SequenceEqual(parent) || gm!=grandmaster){servo.Reset();latest=null;completedSync=false;syncs.Clear();requests.Clear();parent=next;gm=grandmaster;}
                announced=qpc;announceTimeout=Math.Clamp(3*Math.Pow(2,unchecked((sbyte)b[33])),.375,6);return;
            }
            if(parent==null || !b.Slice(20,10).SequenceEqual(parent) || Stopwatch.GetElapsedTime(announced).TotalSeconds>=announceTimeout)return;
            if(type is 0 or 8) {
                if(length<44 || (completedSync && unchecked((short)(seq-completedSequence))<=0))return;if(!syncs.TryGetValue(seq,out var sample)){if(syncs.Count>=16)syncs.Remove(syncs.Keys.First());syncs[seq]=sample=new();}
                if(type==0){int interval=unchecked((sbyte)b[33]);if(sample.HasReceive || interval is <-7 or >-1)return;syncTimeout=3*Math.Pow(2,interval);sample.Observed=qpc;sample.T2=raw.NanosecondsAt(qpc);sample.HasReceive=true;sample.Correction+=correction;if((BinaryPrimitives.ReadUInt16BigEndian(b[6..])&0x200)==0){sample.T1=Timestamp(b[34..]);sample.HasOrigin=true;}}
                else {sample.T1=Timestamp(b[34..]);sample.Correction+=correction;sample.HasOrigin=true;}
                if(sample.HasOrigin && sample.HasReceive){latest=sample;completedSync=true;completedSequence=seq;syncs.Remove(seq);}return;
            }
            if(type==9 && length>=54 && b.Slice(44,10).SequenceEqual(identity) && requests.Remove(seq,out var request)) {
                requestInterval=Math.Clamp(Math.Pow(2,unchecked((sbyte)b[33])),.125,4);servo.MaximumSampleAgeSeconds=3*requestInterval+.25;
                long t4=Timestamp(b[34..]);bool wasLocked=servo.Locked;
                if(servo.Observe(request.T1,request.T2,request.T3,t4,request.Correction,correction,qpc)) {
                    long target=servo.OffsetNanoseconds,start=wasLocked && offsetAnchor!=0?OffsetAt(qpc):target;
                    offsetAnchor=qpc;offsetStart=start;offsetTarget=target;
                    // At most 1000 ppm slew after lock; no backwards time step.
                    offsetDuration=Math.Max(1,(long)((Int128)Math.Abs(target-start)*Stopwatch.Frequency/1_000_000));
                }
            }
        }
    }
    private async Task RequestLoop() {
        try {
            while(!stop.IsCancellationRequested) {
                await Task.Delay(125,stop.Token);byte[]? bytes=null;
                lock(gate) {
                    if(latest!=null && parent!=null && Stopwatch.GetElapsedTime(latest.Observed).TotalSeconds<syncTimeout && Stopwatch.GetElapsedTime(announced).TotalSeconds<announceTimeout && (lastRequest==0 || Stopwatch.GetElapsedTime(lastRequest).TotalSeconds>=requestInterval)) {
                        lastRequest=Stopwatch.GetTimestamp();
                        ushort seq=sequence++;long t3=raw.NanosecondsAt(Stopwatch.GetTimestamp());
                        bytes=new byte[44];bytes[0]=1;bytes[1]=2;BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(2),44);bytes[4]=domain;BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(6),0x0400);
                        identity.CopyTo(bytes,20);BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(30),seq);bytes[32]=1;bytes[33]=0x7f;
                        WriteTimestamp(bytes.AsSpan(34),t3);if(requests.Count>=16)requests.Remove(requests.Keys.First());requests[seq]=new(latest.T1,latest.T2,t3,latest.Correction);
                    }
                }
                if(bytes!=null)await events!.SendToAsync(bytes,SocketFlags.None,new IPEndPoint(leader,leaderEventPort),stop.Token);
            }
        }catch(OperationCanceledException)when(stop.IsCancellationRequested){}
        catch(Exception e){LastError=e.Message;stop.Cancel();}
    }
    public static long Timestamp(ReadOnlySpan<byte> bytes) {
        if(bytes.Length<10)return 0;ulong seconds=0;for(int i=0;i<6;i++)seconds=(seconds<<8)|bytes[i];uint ns=BinaryPrimitives.ReadUInt32BigEndian(bytes[6..]);
        return seconds>9_000_000_000 || ns>=1_000_000_000?0:checked((long)seconds*1_000_000_000+ns);
    }
    public static void WriteTimestamp(Span<byte> bytes,long ns) {ulong seconds=(ulong)(ns/1_000_000_000);for(int i=5;i>=0;i--){bytes[i]=(byte)seconds;seconds>>=8;}BinaryPrimitives.WriteUInt32BigEndian(bytes[6..],(uint)(ns%1_000_000_000));}
    public async ValueTask DisposeAsync(){lock(gate){if(disposed)return;disposed=true;}stop.Cancel();events?.Dispose();general?.Dispose();foreach(var task in workers)try{await task;}catch(OperationCanceledException){} }
}
public sealed class PtpServo {
    private readonly Queue<long> offsets=[];private long last;public long OffsetNanoseconds {get;private set;}
    public double MaximumSampleAgeSeconds {get;set;}=1;
    public bool Locked=>offsets.Count>=3 && last!=0 && Stopwatch.GetElapsedTime(last).TotalSeconds<MaximumSampleAgeSeconds;
    public void Reset(){offsets.Clear();last=0;}
    public bool Observe(long t1,long t2,long t3,long t4,long syncCorrection,long delayCorrection,long observedQpc) {
        if(t1<=0 || t2<=0 || t3<=0 || t4<=0)return false;
        long a=t2-t1-syncCorrection,b=t4-t3-delayCorrection,delay=(a+b)/2,offset=(a-b)/2;
        if(delay<0 || delay>100_000_000 || Math.Abs((double)offset)>86_400_000_000_000)return false;
        if(last!=0 && Stopwatch.GetElapsedTime(last).TotalSeconds>=MaximumSampleAgeSeconds)Reset();
        offsets.Enqueue(offset);while(offsets.Count>5)offsets.Dequeue();
        var values=offsets.Order().ToArray();if(values[^1]-values[0]>2_000_000){Reset();offsets.Enqueue(offset);return false;}
        OffsetNanoseconds=values[values.Length/2];last=observedQpc;return true;
    }
}
