using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
var opts=new Dictionary<string,string>();for(int i=0;i<args.Length;i+=2){if(i+1>=args.Length)throw new ArgumentException("Use --key value.");opts[args[i].TrimStart('-')]=args[i+1];}
string Get(string key,string fallback)=>opts.GetValueOrDefault(key,fallback);
int listen=int.Parse(Get("listen","5001"));int port=int.Parse(Get("port","5000"));int duration=int.Parse(Get("duration","10"));
double loss=double.Parse(Get("loss","1"),System.Globalization.CultureInfo.InvariantCulture),duplicate=double.Parse(Get("duplicate","0"),System.Globalization.CultureInfo.InvariantCulture);
int jitter=int.Parse(Get("jitter","10"));double mbps=double.Parse(Get("mbps","100"),System.Globalization.CultureInfo.InvariantCulture);
if(loss<0 || loss>100 || duplicate<0 || duplicate>100 || jitter<0 || jitter>500 || mbps<.01 || mbps>1000 || duration<1 || listen<1 || listen>65535 || port<1 || port>65535)throw new ArgumentException("Options out of range.");
var address=IPAddress.Parse(Get("ip","127.0.0.1"));if(address.AddressFamily!=AddressFamily.InterNetwork)throw new ArgumentException("IPv4 required.");
using var cancel=new CancellationTokenSource(TimeSpan.FromSeconds(duration));using var rx=new Socket(AddressFamily.InterNetwork,SocketType.Dgram,ProtocolType.Udp);
using var tx=new Socket(AddressFamily.InterNetwork,SocketType.Dgram,ProtocolType.Udp);rx.Bind(new IPEndPoint(IPAddress.Any,listen));var endpoint=new IPEndPoint(address,port);
var queue=new PriorityQueue<byte[],double>();var sync=new object();var clock=Stopwatch.StartNew();var random=new Random(42);
long received=0,dropped=0,forwarded=0,overflow=0,duplicates=0;double bandwidthDue=0;
Console.Error.WriteLine($"Impairment proxy: UDP :{listen} → {endpoint}; loss={loss}%, jitter≤{jitter}ms, limit={mbps}Mbps; queue≤8192 datagrams");
var producer=Task.Run(async()=> {
    byte[] bytes=new byte[65536];
    try {
        while(!cancel.IsCancellationRequested) {
            var packet=await rx.ReceiveFromAsync(bytes,SocketFlags.None,new IPEndPoint(IPAddress.Any,0),cancel.Token);Interlocked.Increment(ref received);
            if(packet.ReceivedBytes>1200 || random.NextDouble()*100<loss){Interlocked.Increment(ref dropped);continue;}
            bool copy=random.NextDouble()*100<duplicate;int times=copy?2:1;
            lock(sync)for(int i=0;i<times;i++) {
                if(queue.Count>=8192){Interlocked.Increment(ref overflow);continue;}
                var buffer=bytes.AsSpan(0,packet.ReceivedBytes).ToArray();
                bandwidthDue=Math.Max(bandwidthDue,clock.Elapsed.TotalMilliseconds)+buffer.Length*8/(mbps*1000);
                queue.Enqueue(buffer,bandwidthDue+random.NextDouble()*jitter);if(i==1)Interlocked.Increment(ref duplicates);
            }
        }
    }catch(OperationCanceledException)when(cancel.IsCancellationRequested){}
});
try {
    while(!cancel.IsCancellationRequested) {
        byte[]? packet=null;
        lock(sync){if(queue.TryPeek(out _,out double due) && due<=clock.Elapsed.TotalMilliseconds)packet=queue.Dequeue();}
        if(packet==null){await Task.Delay(1,cancel.Token);continue;}
        await tx.SendToAsync(packet,SocketFlags.None,endpoint,cancel.Token);Interlocked.Increment(ref forwarded);
    }
}catch(OperationCanceledException)when(cancel.IsCancellationRequested){}
finally{cancel.Cancel();await producer;}
Console.WriteLine(JsonSerializer.Serialize(new{received,dropped,forwarded,overflow,duplicates,queued=queue.Count},new JsonSerializerOptions{WriteIndented=true}));
