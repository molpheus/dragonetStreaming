using System.Diagnostics;
using Dragonet.Input.Windows;
using Dragonet.Sdk;
using Xunit;
namespace Dragonet.CaptureTests;

public class CaptureTests {
    private static PluginSettings Config(string device="device-a",string format="mode-a")=>new(new(640,360,30,CodecId.H264),new Dictionary<string,string>{["device"]=device,["captureFormat"]=format});
    [Fact] public async Task SelectsStableIdsAndUsesActualFractionalSourceFormat() {
        var backend=new FakeBackend();await using var input=new CaptureInput(backend);
        await input.InitializeAsync(Config());await input.StartAsync();
        Assert.Equal("device-a",backend.StartedDevice);Assert.Equal(FakeBackend.Mode,backend.StartedFormat);
        Assert.Equal(new(352,198,30,CodecId.H264),input.SourceFormat);
    }
    [Theory][InlineData("removed-device","mode-a")][InlineData("device-a","removed-format")]
    public async Task MissingSelectionDoesNotFallBack(string device,string format) {
        var backend=new FakeBackend();await using var input=new CaptureInput(backend);
        await Assert.ThrowsAnyAsync<Exception>(async()=>await input.InitializeAsync(Config(device,format)));
        Assert.Null(backend.StartedDevice);
        await Assert.ThrowsAsync<InvalidOperationException>(async()=>await input.StartAsync());
    }
    [Fact] public async Task LatestFrameQueueDisposesReplacedAndStoppedBuffers() {
        var backend=new FakeBackend();await using var input=new CaptureInput(backend);
        await input.InitializeAsync(Config());await input.StartAsync();
        var first=Frame(1);var second=Frame(2);backend.Publish!(first);backend.Publish(second);
        Assert.Throws<ObjectDisposedException>(()=>first.Buffer.CpuMemory);
        await input.StopAsync();Assert.Throws<ObjectDisposedException>(()=>second.Buffer.CpuMemory);
        Assert.Equal(1,input.Metrics.Snapshot().Counters["capture_dropped_frames"]);
    }
    [Fact] public async Task KeepsCaptureTimestampAndTransfersOwnershipToReader() {
        var backend=new FakeBackend();await using var input=new CaptureInput(backend);
        await input.InitializeAsync(Config());await input.StartAsync();var frame=Frame(12);backend.Publish!(frame);
        await using var read=input.ReadAsync(CancellationToken.None).GetAsyncEnumerator();
        Assert.True(await read.MoveNextAsync());Assert.Same(frame,read.Current);
        Assert.Equal(frame.Metadata.CaptureTimestamp,read.Current.Metadata.CaptureTimestamp);
        await input.StopAsync();Assert.Equal(352*198*4,frame.Buffer.CpuMemory.Length);frame.Dispose();
    }
    [Fact] public async Task DeviceFailureReachesPendingReader() {
        var backend=new FakeBackend();await using var input=new CaptureInput(backend);
        await input.InitializeAsync(Config());await input.StartAsync();
        await using var read=input.ReadAsync(CancellationToken.None).GetAsyncEnumerator();var pending=read.MoveNextAsync().AsTask();
        backend.Fail!(new IOException("unplugged"));
        var error=await Assert.ThrowsAsync<IOException>(async()=>await pending.WaitAsync(TimeSpan.FromSeconds(2)));
        Assert.Equal("unplugged",error.Message);Assert.Equal("unplugged",input.LastError);
    }
    [Fact] public async Task StopClosesPendingReadAndCanRestart() {
        var backend=new FakeBackend();await using var input=new CaptureInput(backend);
        await input.InitializeAsync(Config());await input.StartAsync();
        await using(var read=input.ReadAsync(CancellationToken.None).GetAsyncEnumerator()) {
            var pending=read.MoveNextAsync().AsTask();await input.StopAsync();Assert.False(await pending.WaitAsync(TimeSpan.FromSeconds(2)));
        }
        await input.StartAsync();using var frame=Frame(1);backend.Publish!(frame);
        await using var restarted=input.ReadAsync(CancellationToken.None).GetAsyncEnumerator();Assert.True(await restarted.MoveNextAsync());
    }
    [Fact] public async Task LateCallbacksFromOldSessionCannotCorruptRestart() {
        var backend=new FakeBackend();await using var input=new CaptureInput(backend);
        await input.InitializeAsync(Config());await input.StartAsync();var oldPublish=backend.Publish!;var oldFailure=backend.Fail!;
        await input.StopAsync();await input.StartAsync();var stale=Frame(1);oldPublish(stale);oldFailure(new IOException("old error"));
        Assert.Throws<ObjectDisposedException>(()=>stale.Buffer.CpuMemory);Assert.Null(input.LastError);
        using var current=Frame(2);backend.Publish!(current);await using var read=input.ReadAsync(CancellationToken.None).GetAsyncEnumerator();
        Assert.True(await read.MoveNextAsync());Assert.Equal(2ul,read.Current.Metadata.FrameId);
    }
    [Fact] public async Task NoSignalTimesOutAndDoesNotPretendToReachEof() {
        var backend=new FakeBackend();await using var input=new CaptureInput(backend,TimeSpan.FromMilliseconds(40));
        await input.InitializeAsync(Config());await input.StartAsync();await using var read=input.ReadAsync(CancellationToken.None).GetAsyncEnumerator();
        await Assert.ThrowsAsync<TimeoutException>(async()=>await read.MoveNextAsync());Assert.NotNull(input.LastError);
    }
    [Fact] public async Task CancellationRemainsCancellation() {
        var backend=new FakeBackend();await using var input=new CaptureInput(backend);
        await input.InitializeAsync(Config());await input.StartAsync();using var cancel=new CancellationTokenSource();
        await using var read=input.ReadAsync(cancel.Token).GetAsyncEnumerator();var pending=read.MoveNextAsync().AsTask();cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async()=>await pending);Assert.Null(input.LastError);
    }
    [Fact] public async Task StartupFailureReleasesDeviceAndAllowsRetry() {
        var backend=new FakeBackend{StartupError=new UnauthorizedAccessException("denied")};await using var input=new CaptureInput(backend);
        await input.InitializeAsync(Config());await Assert.ThrowsAsync<UnauthorizedAccessException>(async()=>await input.StartAsync());Assert.Equal(1,backend.Stops);
        backend.StartupError=null;await input.StartAsync();await input.StopAsync();Assert.Equal(2,backend.Stops);
    }
    [Fact] public async Task MidstreamSizeChangeIsReportedAndBufferDisposed() {
        var backend=new FakeBackend();await using var input=new CaptureInput(backend);
        await input.InitializeAsync(Config());await input.StartAsync();var changed=new VideoFrame(new PooledBuffer(16*16*4),new(1,1,0,CodecId.Bgra,true,16,16,30));backend.Publish!(changed);
        Assert.Throws<ObjectDisposedException>(()=>changed.Buffer.CpuMemory);
        await using var read=input.ReadAsync(CancellationToken.None).GetAsyncEnumerator();await Assert.ThrowsAsync<InvalidDataException>(async()=>await read.MoveNextAsync());
    }
    private static VideoFrame Frame(ulong id)=>new(new PooledBuffer(352*198*4),new(1,id,Stopwatch.GetTimestamp()-100,CodecId.Bgra,true,352,198,30));
    private sealed class FakeBackend : ICaptureBackend {
        public static readonly VideoCaptureFormat Mode=new("mode-a",352,198,30000,1001,"NV12");
        public Action<VideoFrame>? Publish;public Action<Exception>? Fail;public string? StartedDevice;public VideoCaptureFormat? StartedFormat;
        public Exception? StartupError;public int Stops;
        public Task<IReadOnlyList<VideoCaptureDevice>> GetDevicesAsync(CancellationToken token)=>Task.FromResult<IReadOnlyList<VideoCaptureDevice>>([new("device-a","Same name"),new("device-b","Same name")]);
        public Task<IReadOnlyList<VideoCaptureFormat>> GetFormatsAsync(string device,CancellationToken token)=>Task.FromResult<IReadOnlyList<VideoCaptureFormat>>([Mode]);
        public Task StartAsync(string device,VideoCaptureFormat format,Action<VideoFrame> frame,Action<Exception> failed,CancellationToken token) {
            if(StartupError!=null)throw StartupError;StartedDevice=device;StartedFormat=format;Publish=frame;Fail=failed;return Task.CompletedTask;
        }
        public Task StopAsync(){Stops++;return Task.CompletedTask;}
    }
}
