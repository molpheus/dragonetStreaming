using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Dragonet.Core;
using Dragonet.Sdk;
using Dragonet.Transport.Udp;
using Xunit;
namespace Dragonet.Tests;
public class CoreTests {
    [Fact] public async Task SettingsRoundTrip() {
        var path=Path.Combine(Path.GetTempPath(),Guid.NewGuid()+"/config.json");
        try {var s=new AppSettings{Width=3840,Height=2160,Fps=60,Encoder="hevc_nvenc"};await SettingsStore.SaveAsync(path,s);Assert.Equal(s,await SettingsStore.LoadAsync(path));}
        finally {Directory.Delete(Path.GetDirectoryName(path)!,true);}
    }
    [Fact] public async Task LoadExternalDllAndShareSdkIdentity() {
        var root=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString());Directory.CreateDirectory(root);
        File.Copy(typeof(Dragonet.Input.Test.TestPattern).Assembly.Location,Path.Combine(root,"Dragonet.Input.Test.dll"));
        try {await using var c=new PluginCatalog();await c.LoadAsync(root);Assert.Empty(c.Errors);var entry=Assert.Single(c.Entries);Assert.True(entry.Is<IInputPlugin>());
            await using var plugin=entry.Create();Assert.IsAssignableFrom<IInputPlugin>(plugin);Assert.Equal(1,plugin.Info.ApiVersion);}
        finally {Directory.Delete(root,true);}
    }
    [Fact] public async Task RejectIncompatibleApiAndCorruptAssembly() {
        var root=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString());Directory.CreateDirectory(root);
        File.Copy(typeof(Dragonet.IncompatiblePlugin.FuturePlugin).Assembly.Location,Path.Combine(root,"Dragonet.IncompatiblePlugin.dll"));
        await File.WriteAllBytesAsync(Path.Combine(root,"Dragonet.Corrupt.dll"),new byte[]{0,1,2});
        try {await using var catalog=new PluginCatalog();await catalog.LoadAsync(root);Assert.Empty(catalog.Entries);Assert.Equal(2,catalog.Errors.Count);Assert.Contains(catalog.Errors,e=>e.Contains("API mismatch"));}
        finally {Directory.Delete(root,true);}
    }
    [Fact] public void DisposedCatalogCanUnloadManagedPlugin() {
        var weak=LoadAndRelease();
        for(int i=0;weak.IsAlive && i<10;i++){GC.Collect();GC.WaitForPendingFinalizers();GC.Collect();}
        Assert.False(weak.IsAlive);
    }
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static WeakReference LoadAndRelease() {
        var root=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString());Directory.CreateDirectory(root);
        File.Copy(typeof(Dragonet.Input.Test.TestPattern).Assembly.Location,Path.Combine(root,"Dragonet.Input.Test.dll"));
        try {
            var catalog=new PluginCatalog();catalog.LoadAsync(root).GetAwaiter().GetResult();
            var plugin=catalog.Entries.Single().Create();
            var context=System.Runtime.Loader.AssemblyLoadContext.GetLoadContext(plugin.GetType().Assembly)!;
            var weak=new WeakReference(context);plugin.DisposeAsync().GetAwaiter().GetResult();catalog.DisposeAsync().GetAwaiter().GetResult();return weak;
        }finally{Directory.Delete(root,true);}
    }
    [Fact] public async Task LatestQueueOwnsAndDisposesDroppedFrames() {
        using var q=new LatestQueue();var first=new PooledBuffer(100);q.Put(new(first,new(1,1,0,CodecId.H264,true,16,16,30)));
        q.Put(new(new PooledBuffer(100),new(1,2,0,CodecId.H264,true,16,16,30)));Assert.Throws<ObjectDisposedException>(()=>first.CpuMemory);
        q.Complete();await foreach(var f in q.ReadAsync(CancellationToken.None)){using(f)Assert.Equal(2ul,f.Metadata.FrameId);}
    }
    [Fact] public async Task PluginStopClosesPendingReceiver() {
        await using var rx=new UdpTransport();await rx.InitializeAsync(new(new(16,16,30),new Dictionary<string,string>()));await rx.StartAsync();
        using var cts=new CancellationTokenSource(TimeSpan.FromSeconds(3));
        await using var iterator=rx.ReceiveAsync(new(IPAddress.Loopback,0),cts.Token).GetAsyncEnumerator();
        var pending=iterator.MoveNextAsync().AsTask();await rx.StopAsync();Assert.False(await pending.WaitAsync(cts.Token));
    }
    [Fact] public async Task RealUdpLoopbackAndStop() {
        using var reserve=new Socket(AddressFamily.InterNetwork,SocketType.Dgram,ProtocolType.Udp);reserve.Bind(new IPEndPoint(IPAddress.Loopback,0));int port=((IPEndPoint)reserve.LocalEndPoint!).Port;reserve.Close();
        await using var tx=new UdpTransport();await using var rx=new UdpTransport();var cfg=new PluginSettings(new(1920,1080,30),new Dictionary<string,string>{["jitterMs"]="500"});
        await tx.InitializeAsync(cfg);await rx.InitializeAsync(cfg);await tx.StartAsync();await rx.StartAsync();
        using var cts=new CancellationTokenSource(TimeSpan.FromSeconds(5));await using var receive=rx.ReceiveAsync(new(IPAddress.Loopback,port),cts.Token).GetAsyncEnumerator();
        var next=receive.MoveNextAsync().AsTask();
        using var b=new PooledBuffer(5000);new Random(1).NextBytes(b.CpuMemory.Span);using var f=new VideoFrame(b,new(10,1,Stopwatch.GetTimestamp(),CodecId.H264,true,1920,1080,30));
        await tx.SendAsync(f,new(IPAddress.Loopback,port),cts.Token);Assert.True(await next);using var output=receive.Current;
        Assert.True(output.Buffer.CpuMemory.Span.SequenceEqual(b.CpuMemory.Span));cts.Cancel();
        Assert.False(await receive.MoveNextAsync());
    }
}
