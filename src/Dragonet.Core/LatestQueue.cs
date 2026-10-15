using System.Threading.Channels;
using System.Diagnostics;
using Dragonet.Sdk;
namespace Dragonet.Core;
public sealed class LatestQueue(int capacity=1) : IDisposable {
    private readonly Channel<VideoFrame> channel=Channel.CreateBounded<VideoFrame>(new BoundedChannelOptions(capacity){FullMode=BoundedChannelFullMode.Wait});
    private readonly object sync=new();private bool done;
    public MetricBook Metrics {get;}=new();
    public void Put(VideoFrame frame) {
        lock(sync) {
            if(done){frame.Dispose();return;}
            frame.QueueEnteredTimestamp=Stopwatch.GetTimestamp();
            while(!channel.Writer.TryWrite(frame)) {
                if(channel.Reader.TryRead(out var old)){old.Dispose();Metrics.Add("queue_dropped");}
            }
        }
    }
    public async IAsyncEnumerable<VideoFrame> ReadAsync([System.Runtime.CompilerServices.EnumeratorCancellation]CancellationToken token) {
        await foreach(var f in channel.Reader.ReadAllAsync(token)) {Metrics.Time("queue_ms",Stopwatch.GetElapsedTime(f.QueueEnteredTimestamp).TotalMilliseconds);yield return f;}
    }
    public void Complete(Exception? error=null) {lock(sync){done=true;channel.Writer.TryComplete(error);}}
    public void Dispose() {Complete();while(channel.Reader.TryRead(out var f))f.Dispose();}
}
