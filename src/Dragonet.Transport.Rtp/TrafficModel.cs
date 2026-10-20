namespace Dragonet.Transport.Rtp;

// ST 2110-21 network compatibility leaky-bucket model, Type W (beta=1.10).
// Call-site timestamps are software socket observations, NOT NIC egress proof.
public sealed class TrafficModel {
    private readonly long packetRate;private long drain,full;private bool started;
    public long Maximum {get;private set;}public long Violations {get;private set;}
    public long Limit {get;}
    public TrafficModel(int packetsPerFrame,int fps) {
        if(packetsPerFrame<1 || fps<1 || (long)packetsPerFrame*fps>=900000)throw new ArgumentOutOfRangeException(nameof(packetsPerFrame));
        packetRate=(long)packetsPerFrame*fps;Limit=Math.Max(16,(packetRate+21599)/21600);
    }
    public long Observe(long referenceNanoseconds) {
        long index=(long)((Int128)referenceNanoseconds*packetRate*11/10/1_000_000_000);
        if(started && index<drain)throw new InvalidOperationException("Reference clock moved backwards.");
        if(started)full=Math.Max(0,full-(index-drain));started=true;drain=index;full++;Maximum=Math.Max(Maximum,full);if(full>Limit)Violations++;return full;
    }
    public long NextTransmissionNanoseconds(long referenceNanoseconds) {
        long index=(long)((Int128)referenceNanoseconds*packetRate*11/10/1_000_000_000);
        if(started && index<drain)throw new InvalidOperationException("Reference clock moved backwards.");
        if(!started || Math.Max(0,full-(index-drain))<Limit)return referenceNanoseconds;
        return (long)(((Int128)(index+1)*10*1_000_000_000+packetRate*11-1)/(packetRate*11));
    }
}
