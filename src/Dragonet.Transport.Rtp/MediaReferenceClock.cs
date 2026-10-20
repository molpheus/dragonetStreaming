using System.Diagnostics;
namespace Dragonet.Transport.Rtp;

// Both 90kHz video and 48kHz audio use this reference. QPC values remain local.
public interface IMediaReferenceClock {
    long NanosecondsAt(long qpc);
    bool Synchronized {get;}
    string Description {get;}
}
public sealed class LocalReferenceClock : IMediaReferenceClock {
    private readonly long qpc=Stopwatch.GetTimestamp();
    private readonly long ns=(DateTime.UtcNow.Ticks-DateTime.UnixEpoch.Ticks)*100;
    public long NanosecondsAt(long ticks)=>ns+(long)((Int128)(ticks-qpc)*1_000_000_000/Stopwatch.Frequency);
    public bool Synchronized=>false;
    public string Description=>"local-unsynchronized";
}
public static class MediaTimestamp {
    public static uint Encode(IMediaReferenceClock clock,long qpc,int rate)=>unchecked((uint)((Int128)clock.NanosecondsAt(qpc)*rate/1_000_000_000));
    public static long Decode(IMediaReferenceClock clock,uint timestamp,int rate,long nowQpc) {
        uint now=Encode(clock,nowQpc,rate);int difference=unchecked((int)(timestamp-now));
        return nowQpc+(long)((Int128)difference*Stopwatch.Frequency/rate);
    }
}
