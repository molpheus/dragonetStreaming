using FFmpeg.AutoGen;
namespace Dragonet.Codec.FFmpeg;
internal static class NativeRuntime {
    private static readonly object sync=new();private static bool loaded;private static string? root;
    public static unsafe void Load(string path) {
        lock(sync) {
            if(loaded){if(path!=root)throw new InvalidOperationException("Use one FFmpeg native path per plugin context.");return;}
            if(!string.IsNullOrWhiteSpace(path))ffmpeg.RootPath=Path.GetFullPath(path);
            else if(OperatingSystem.IsWindows())ffmpeg.RootPath=Path.Combine(Path.GetDirectoryName(typeof(NativeRuntime).Assembly.Location)!,"native");
            else if(OperatingSystem.IsLinux())ffmpeg.RootPath="/usr/lib/x86_64-linux-gnu";
            if(ffmpeg.avcodec_version()>>16!=61 || ffmpeg.avutil_version()>>16!=59 || ffmpeg.swscale_version()>>16!=8)
                throw new NotSupportedException("FFmpeg 7.1 shared libraries required (avcodec 61, avutil 59, swscale 8).");
            root=path;loaded=true;
        }
    }
    public static unsafe void Check(int result) {
        if(result>=0)return;byte* text=stackalloc byte[256];ffmpeg.av_strerror(result,text,256);
        throw new InvalidOperationException(System.Runtime.InteropServices.Marshal.PtrToStringUTF8((nint)text)??$"FFmpeg error {result}");
    }
    public static string? Probe(string name) {
        try {Load("");return HasEncoder(name)?null:"Encoder absent from FFmpeg build";}catch(Exception e){return e.Message;}
    }
    public static unsafe bool HasEncoder(string name)=>ffmpeg.avcodec_find_encoder_by_name(name)!=null;
}
