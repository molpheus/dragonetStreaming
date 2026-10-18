using Dragonet.Codec.FFmpeg;
using Dragonet.Sdk;
using Xunit;
namespace Dragonet.Tests;

public class MediaTransportTests
{
    [Theory]
    [InlineData("file:///tmp/video.ts")]
    [InlineData("http://localhost/video")]
    [InlineData("srt://localhost")]
    [InlineData("rtmp://localhost/")]
    [InlineData("")]
    public async Task RejectInvalidEndpointsBeforeNativeLoad(string url)
    {
        await using var plugin = new MediaTransport();
        await Assert.ThrowsAnyAsync<ArgumentException>(async () => await plugin.InitializeAsync(new(new(320, 180, 30, CodecId.H264), new Dictionary<string, string> { ["url"] = url, ["direction"] = "send" })));
    }
    [Theory]
    [InlineData("audioRate", "0")]
    [InlineData("audioChannels", "3")]
    [InlineData("audioBitrate", "1")]
    [InlineData("fpsNumerator", "0")]
    [InlineData("fpsDenominator", "0")]
    [InlineData("direction", "invalid")]
    [InlineData("gainDb", "NaN")]
    [InlineData("gainDb", "25")]
    public async Task RejectInvalidMediaSettingsBeforeNativeLoad(string key, string value)
    {
        await using var plugin = new MediaTransport();
        var values = new Dictionary<string, string> { ["url"] = "srt://127.0.0.1:9000", ["direction"] = "send", [key] = value };
        await Assert.ThrowsAnyAsync<ArgumentException>(async () => await plugin.InitializeAsync(new(new(320, 180, 30, CodecId.H264), values)));
    }
    [Theory]
    [InlineData(-138, true, "ETIMEDOUT")]
    [InlineData(-107, true, "ECONNREFUSED")]
    [InlineData(-108, true, "ECONNRESET")]
    [InlineData(-100, true, "EADDRINUSE")]
    [InlineData(-110, false, "ETIMEDOUT")]
    [InlineData(-111, false, "ECONNREFUSED")]
    public void SocketErrorNumbersHaveUsefulDescriptions(int code, bool windows, string meaning)
        => Assert.Contains(meaning, NativeRuntime.KnownError(code, windows)!);

    [Fact]
    public void NativeFailurePreservesCodeAndOperation()
    {
        var error = new NativeOperationException(-138, "connect/publish handshake", NativeRuntime.KnownError(-138, true)!);
        Assert.Equal(-138, error.ErrorCode);
        Assert.Contains("ETIMEDOUT", error.Message);
        Assert.Contains("connect/publish handshake", error.Message);
        Assert.Contains("-138", error.Message);
    }

    [Fact]
    public async Task DiscoverAndDisposeWithoutNativeInitialization()
    {
        await using var plugin = new MediaTransport();
        Assert.IsAssignableFrom<IMediaTransportPlugin>(plugin);
        Assert.Equal("transport.ffmpeg", plugin.Info.Id);
        Assert.Contains(plugin.Capabilities, capability => capability.Name == "SRT / RTMP / RTMPS" && capability.Available);
        await plugin.StopAsync(); await plugin.StopAsync();
    }
}
