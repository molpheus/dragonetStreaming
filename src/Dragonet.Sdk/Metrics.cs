using System.Collections.Concurrent;
using System.Diagnostics;
namespace Dragonet.Sdk;
public record Distribution(long Samples,double Mean,double Max,double P95,double P99);
public record MetricSnapshot(double Seconds,IReadOnlyDictionary<string,long> Counters,IReadOnlyDictionary<string,Distribution> Timings);
public sealed class MetricBook {
    private readonly long start=Stopwatch.GetTimestamp();
    private readonly ConcurrentDictionary<string,long> counters=new();
    private readonly ConcurrentDictionary<string,Window> timings=new();
    public void Add(string key,long value=1) => counters.AddOrUpdate(key,value,(_,v)=>v+value);
    public void Time(string key,double ms) => timings.GetOrAdd(key,_=>new()).Add(ms);
    public MetricSnapshot Snapshot()=>new(Stopwatch.GetElapsedTime(start).TotalSeconds,
        new Dictionary<string,long>(counters),timings.ToDictionary(x=>x.Key,x=>x.Value.Snapshot()));
    private sealed class Window {
        private readonly double[] values=new double[2048]; private long count; private int used;
        public void Add(double v) {lock(values) {values[count++ % values.Length]=v; used=Math.Min(used+1,values.Length);}}
        public Distribution Snapshot() {lock(values) {if(used==0)return new(0,0,0,0,0);
            var a=values[..used];Array.Sort(a);return new(count,a.Average(),a[^1],a[(int)Math.Ceiling(used*.95)-1],a[(int)Math.Ceiling(used*.99)-1]);}}
    }
}
