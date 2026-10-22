using System.Globalization;
using Dragonet.Core;
using Dragonet.Sdk;

namespace Dragonet.ObsBridge;

public sealed record ObsBridgeSettings : AppSettings {
    public string MediaUrl { get; init; } = "";
    public bool MediaListen { get; init; }
    public PluginSettings MediaConfiguration() {
        if (Codec != "H264" || AudioOnly) throw new NotSupportedException("RTMP/SRT requires H264 video with optional AAC audio.");
        if (!Uri.TryCreate(MediaUrl, UriKind.Absolute, out var url) || url.Scheme is not ("rtmp" or "rtmps" or "srt"))
            throw new ArgumentException("MediaUrl must be rtmp://, rtmps:// or srt://.");
        if (MediaListen && url.Scheme != "rtmp") throw new ArgumentException("MediaListen is supported only for plain RTMP. Use an RTMPS server or SRT URL listener options.");
        if (AudioBufferMs is < 40 or > 500) throw new ArgumentOutOfRangeException(nameof(AudioBufferMs));
        return new(new(Width, Height, Fps, Dragonet.Sdk.CodecId.H264), new Dictionary<string, string> {
            ["direction"] = "receive", ["url"] = MediaUrl, ["listen"] = MediaListen ? "1" : "0",
            ["nativePath"] = NativePath, ["decoder"] = Decoder, ["decoderThreads"] = DecoderThreads.ToString(CultureInfo.InvariantCulture),
            ["probeSize"] = "32768", ["analyzeDurationMs"] = "1000"
        });
    }
}
