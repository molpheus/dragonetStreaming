using System.Diagnostics;
using Dragonet.Sdk;
namespace Dragonet.Transport.Udp;
public sealed class Reassembler : IDisposable {
    private sealed class Pending(PacketHeader h,double now) : IDisposable {
        public PacketHeader Header {get;}=h;public PooledBuffer? Buffer=new((int)h.FrameLength);
        public bool[] Seen {get;}=new bool[h.FragmentCount];public int Received;public double Started=now;public int Cost=0;
        public void Dispose()=>Interlocked.Exchange(ref Buffer,null)?.Dispose();
    }
    private readonly SortedDictionary<ulong,Pending> pending=[];
    private readonly double deadlineMs;private readonly int maxFrames;private readonly int maxBytes;
    private readonly HashSet<ulong> closed=[];
    private int bufferedBytes;private ulong lastDelivered,highest;private uint stream;private double lastActivity;
    private readonly SequenceTracker sequences=new();
    public MetricBook Metrics {get;}
    public Reassembler(double deadlineMs=30,int maxFrames=8,int maxBytes=32*1024*1024,MetricBook? metrics=null) {
        if(deadlineMs<1 || deadlineMs>500 || maxFrames<1 || maxFrames>64 || maxBytes<PacketHeader.MaxFrameLength)throw new ArgumentOutOfRangeException(nameof(deadlineMs));
        Metrics=metrics??new();this.deadlineMs=deadlineMs;this.maxFrames=maxFrames;this.maxBytes=maxBytes;
    }
    public bool Push(ReadOnlySpan<byte> packet,double now) {
        Expire(now);
        if(!PacketHeader.TryRead(packet,out var h)){Metrics.Add("invalid_packets");return false;}
        if(stream!=0 && stream!=h.StreamId) {
            if(now-lastActivity<1000){Metrics.Add("foreign_stream_packets");return false;}
            Clear();lastDelivered=highest=0;sequences.Reset();
        }
        stream=h.StreamId;
        if(highest!=0 && h.FrameId>highest && h.FrameId-highest>4096){Metrics.Add("invalid_frame_id");return false;}
        if(h.FrameId<=lastDelivered || closed.Contains(h.FrameId) || (highest>h.FrameId && highest-h.FrameId>4096)){Metrics.Add("late_packets");return false;}
        lastActivity=now;highest=Math.Max(highest,h.FrameId);
        Metrics.Add("received_packets");Metrics.Add("received_bytes",packet.Length);
        sequences.Observe(h.Sequence,Metrics);
        if(!pending.TryGetValue(h.FrameId,out var p)) {
            int cost=(int)System.Numerics.BitOperations.RoundUpToPowerOf2(Math.Max(16u,h.FrameLength));
            while(pending.Count>=maxFrames || bufferedBytes+cost>maxBytes) {
                if(pending.Count==0)return false;Drop(pending.First().Key,"buffer_evictions");
            }
            p=new(h,now);p.Cost=p.Buffer!.Capacity;
            if(bufferedBytes+p.Cost>maxBytes){p.Dispose();Metrics.Add("allocation_rejected");return false;}
            pending.Add(h.FrameId,p);bufferedBytes+=p.Cost;
        }
        if(p.Header with{Sequence=h.Sequence,FragmentIndex=h.FragmentIndex,PayloadLength=h.PayloadLength}!=h) {
            Metrics.Add("metadata_conflicts");Drop(h.FrameId,"dropped_frames");return false;
        }
        if(p.Seen[h.FragmentIndex]){Metrics.Add("duplicate_fragments");return false;}
        packet[PacketHeader.Size..].CopyTo(p.Buffer!.CpuMemory.Span.Slice(h.FragmentIndex*PacketHeader.PayloadSize,h.PayloadLength));
        p.Seen[h.FragmentIndex]=true;p.Received++;return true;
    }
    public void Expire(double now) {
        foreach(var id in pending.Where(kv=>kv.Value.Received<kv.Value.Seen.Length && now-kv.Value.Started>=deadlineMs).Select(kv=>kv.Key).ToArray())Drop(id,"expired_frames");
    }
    public VideoFrame? Take(double now) {
        Expire(now);if(pending.Count==0)return null;
        var (id,p)=pending.First();if(p.Received!=p.Seen.Length)return null;
        pending.Remove(id);bufferedBytes-=p.Cost;
        if(lastDelivered!=0 && id>lastDelivered+1)Metrics.Add("frame_gaps",checked((long)(id-lastDelivered-1)));
        lastDelivered=id;var buffer=p.Buffer!;p.Buffer=null;
        Metrics.Add("received_frames");Metrics.Time("reassembly_ms",now-p.Started);
        return new(buffer,p.Header.Metadata with {ReceivedTimestamp=Stopwatch.GetTimestamp()});
    }
    private void Drop(ulong id,string reason) {
        var p=pending[id];pending.Remove(id);bufferedBytes-=p.Cost;closed.Add(id);
        closed.RemoveWhere(f=>highest>f && highest-f>4096);
        Metrics.Add(reason);Metrics.Add("missing_fragments",p.Seen.Length-p.Received);p.Dispose();
    }
    private void Clear(){foreach(var p in pending.Values)p.Dispose();pending.Clear();closed.Clear();bufferedBytes=0;}
    public int BufferedBytes=>bufferedBytes;
    public void Dispose()=>Clear();
    private sealed class SequenceTracker {
        private readonly ulong[] seen=new ulong[2048];private ulong high;
        public void Reset(){Array.Clear(seen);high=0;}
        public void Observe(ulong seq,MetricBook metrics) {
            if(high!=0 && seq>high && seq-high>65536){metrics.Add("sequence_anomalies");return;}
            int i=(int)(seq%(ulong)seen.Length);
            if(seen[i]==seq){metrics.Add("duplicate_packets");return;}
            if(seq<high) {
                metrics.Add("reordered_packets");
                if(high-seq<(ulong)seen.Length)metrics.Add("sequence_gaps_recovered");
            } else if(high!=0 && seq>high+1)metrics.Add("sequence_gaps_observed",(long)(seq-high-1));
            seen[i]=seq;high=Math.Max(high,seq);
        }
    }
}
