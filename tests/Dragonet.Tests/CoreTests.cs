using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Dragonet.Core;
using Dragonet.Sdk;
using Dragonet.Transport.Udp;
using Xunit;
namespace Dragonet.Tests;
public class CoreTests {
    [Theory]
    [InlineData(1920,1080,30000,1001,true)][InlineData(3840,2160,60000,1001,true)]
    [InlineData(1921,1080,30,1,false)][InlineData(3840,2162,30,1,false)]
    [InlineData(1920,1080,0,0,false)][InlineData(1920,1080,1,2,false)][InlineData(1920,1080,61,1,false)]
    public void CaptureFormatsRespectProtocolLimits(int width,int height,int numerator,int denominator,bool supported) {
        var format=new VideoCaptureFormat("id",width,height,(uint)numerator,(uint)denominator,"NV12");Assert.Equal(supported,format.IsSupported);
        if(supported)Assert.InRange(format.NominalFps,1,60);
    }
    [Fact] public async Task CaptureSelectionSettingsRoundTrip() {
        var path=Path.Combine(Path.GetTempPath(),Guid.NewGuid()+"/capture.json");
        try {
            var settings=new AppSettings{InputId="input.windows.capture",Device="source-id",CaptureFormatId="1920x1080@30000/1001:NV12"};
            await SettingsStore.SaveAsync(path,settings);Assert.Equal(settings,await SettingsStore.LoadAsync(path));
        }finally{Directory.Delete(Path.GetDirectoryName(path)!,true);}
    }
    [Fact] public async Task SettingsRoundTrip() {
        var path=Path.Combine(Path.GetTempPath(),Guid.NewGuid()+"/config.json");
        try {var s=new AppSettings{Width=3840,Height=2160,Fps=60,Encoder="hevc_nvenc",DecoderThreads=4,EncoderThreads=8,AudioEnabled=true,AudioBufferMs=120,EncoderPreset="veryfast",MaxBitrate=12000000,VbvBufferSize=1200000,GopFrames=60};await SettingsStore.SaveAsync(path,s);Assert.Equal(s,await SettingsStore.LoadAsync(path));}
        finally {Directory.Delete(Path.GetDirectoryName(path)!,true);}
    }
    [Fact] public void LegacySettingsDefaultToOneDecoderThread() {
        var settings=System.Text.Json.JsonSerializer.Deserialize<AppSettings>("{\"Width\":640,\"Height\":360}");
        Assert.Equal(1,settings!.DecoderThreads);
        Assert.Equal(1,settings.EncoderThreads);
        Assert.False(settings.AudioEnabled);Assert.Equal(80,settings.AudioBufferMs);
        Assert.Equal("ultrafast",settings.EncoderPreset);Assert.Equal("",settings.CaptureFormatId);
        Assert.Equal(0,settings.MaxBitrate);Assert.Equal(0,settings.VbvBufferSize);Assert.Equal(0,settings.GopFrames);
    }
    [Fact] public void LoadExternalDllAndShareSdkIdentity() {
        var root=CreatePluginDirectory();
        try {InspectCatalog(root,false);}
        finally {CollectAndDelete(root);}
    }
    [Fact] public void RejectIncompatibleApiAndCorruptAssembly() {
        var root=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString());Directory.CreateDirectory(root);
        File.Copy(typeof(Dragonet.IncompatiblePlugin.FuturePlugin).Assembly.Location,Path.Combine(root,"Dragonet.IncompatiblePlugin.dll"));
        File.WriteAllBytes(Path.Combine(root,"Dragonet.Corrupt.dll"),new byte[]{0,1,2});
        try {InspectCatalog(root,true);}
        finally {CollectAndDelete(root);}
    }
    [Fact] public void DisposedCatalogCanUnloadManagedPlugin() {
        var root=CreatePluginDirectory();
        try {
            var weak=LoadAndRelease(root);
            for(int i=0;weak.IsAlive && i<10;i++){GC.Collect();GC.WaitForPendingFinalizers();GC.Collect();}
            Assert.False(weak.IsAlive);
        }finally {CollectAndDelete(root);}
    }
    private static string CreatePluginDirectory() {
        var root=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString());Directory.CreateDirectory(root);
        File.Copy(typeof(Dragonet.Input.Test.TestPattern).Assembly.Location,Path.Combine(root,"Dragonet.Input.Test.dll"));return root;
    }
    // Windows locks mapped DLLs until collectible contexts have actually been collected.
    // Return from a non-inlined inspection helper before collecting or deleting the fixtures.
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static void InspectCatalog(string root,bool incompatible) {
        var catalog=new PluginCatalog();
        try {
            catalog.LoadAsync(root).GetAwaiter().GetResult();
            if(incompatible){Assert.Empty(catalog.Entries);Assert.Equal(2,catalog.Errors.Count);Assert.Contains(catalog.Errors,e=>e.Contains("API mismatch"));return;}
            Assert.Empty(catalog.Errors);Assert.Equal(2,catalog.Entries.Count);Assert.Single(catalog.Entries,e=>e.Is<IAudioInputPlugin>());var entry=Assert.Single(catalog.Entries,e=>e.Is<IInputPlugin>());Assert.True(entry.Is<IInputPlugin>());
            var plugin=entry.Create();try{Assert.IsAssignableFrom<IInputPlugin>(plugin);Assert.Equal(1,plugin.Info.ApiVersion);}finally{plugin.DisposeAsync().GetAwaiter().GetResult();}
        }finally {catalog.DisposeAsync().GetAwaiter().GetResult();}
    }
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static WeakReference LoadAndRelease(string root) {
        var catalog=new PluginCatalog();catalog.LoadAsync(root).GetAwaiter().GetResult();
        var plugin=catalog.Entries.Single(e=>e.Is<IInputPlugin>()).Create();
        var context=System.Runtime.Loader.AssemblyLoadContext.GetLoadContext(plugin.GetType().Assembly)!;
        var weak=new WeakReference(context);plugin.DisposeAsync().GetAwaiter().GetResult();catalog.DisposeAsync().GetAwaiter().GetResult();return weak;
    }
    private static void CollectAndDelete(string root) {
        // Collectible ALCs can require more than one finalizer cycle on Windows.
        for(int attempt=0;;attempt++) {
            GC.Collect();GC.WaitForPendingFinalizers();GC.Collect();
            try{Directory.Delete(root,true);return;}
            catch(Exception e)when(attempt<9 && e is UnauthorizedAccessException or IOException){Thread.Sleep(20);}
        }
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
