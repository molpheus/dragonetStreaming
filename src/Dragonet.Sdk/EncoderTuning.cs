namespace Dragonet.Sdk;

// Shared validation for the host and direct codec-plugin callers.
public sealed record EncoderTuning(string Preset="ultrafast",int MaxBitrate=0,int VbvBufferSize=0,int GopFrames=0) {
    public static IReadOnlyList<string> Presets {get;}=Array.AsReadOnly(new[]{"ultrafast","superfast","veryfast","faster","fast","medium","slow","slower","veryslow","placebo"});
    public void Validate(int bitrate) {
        if(!Presets.Contains(Preset))throw new ArgumentException("Unsupported CPU encoder preset.",nameof(Preset));
        if(MaxBitrate<0 || MaxBitrate>800_000_000 || (MaxBitrate!=0 && MaxBitrate<bitrate))
            throw new ArgumentOutOfRangeException(nameof(MaxBitrate),"Maximum bitrate must be 0 (disabled) or target bitrate..800000000 bps.");
        if(VbvBufferSize<0 || VbvBufferSize>800_000_000)
            throw new ArgumentOutOfRangeException(nameof(VbvBufferSize),"VBV buffer must be 0 (disabled) or 1..800000000 bits.");
        if((MaxBitrate==0)!=(VbvBufferSize==0))throw new ArgumentException("Specify maximum bitrate and VBV buffer together, or set both to 0.");
        if(GopFrames<0 || GopFrames>600)throw new ArgumentOutOfRangeException(nameof(GopFrames),"GOP must be 0 (auto) or 1..600 frames.");
    }
    public static EncoderTuning FromSettings(PluginSettings settings) => new(settings.Get("preset","ultrafast"),Read(settings,"maxBitrate"),Read(settings,"vbvBufferSize"),Read(settings,"gop"));
    private static int Read(PluginSettings settings,string key) => int.TryParse(settings.Get(key,"0"),out int value)
        ? value : throw new ArgumentException($"{key} must be an integer.",key);
}
