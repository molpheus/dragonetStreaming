using System.Diagnostics;
using System.Runtime.CompilerServices;
using Dragonet.Sdk;
namespace Dragonet.SampleInput;
public sealed class SolidInput : PluginBase,IInputPlugin {
    public override PluginInfo Info=>new("sample.solid","Solid gray input","1.0.0");
    public override IReadOnlyList<Capability> Capabilities=>[new("BGRA",true,"Minimal plugin sample")];
    public bool IsCompressed=>false;public IReadOnlyList<string> Devices=>["Gray"];
    public async IAsyncEnumerable<VideoFrame> ReadAsync([EnumeratorCancellation]CancellationToken token) {
        ulong id=0;while(Running && !token.IsCancellationRequested) {
            var s=Settings.Format;var b=new PooledBuffer(s.Width*s.Height*4);b.CpuMemory.Span.Fill(128);
            yield return new(b,new(1,++id,Stopwatch.GetTimestamp(),CodecId.Bgra,true,s.Width,s.Height,s.Fps));
            await Task.Delay(TimeSpan.FromSeconds(1.0/s.Fps),token);
        }
    }
}
