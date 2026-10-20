using FFmpeg.AutoGen;
[assembly:System.Runtime.CompilerServices.InternalsVisibleTo("Dragonet.Tests")]
namespace Dragonet.Codec.FFmpeg;
internal static class NativeRuntime {
    private static readonly object sync=new();private static bool loaded;private static string? root;
    public static unsafe void Load(string path) {
        lock(sync) {
            if(loaded){if(path!=root)throw new InvalidOperationException("Use one FFmpeg native path per plugin context.");return;}
            if(!string.IsNullOrWhiteSpace(path))ffmpeg.RootPath=Path.GetFullPath(path);
            else if(OperatingSystem.IsWindows())ffmpeg.RootPath=Path.Combine(Path.GetDirectoryName(typeof(NativeRuntime).Assembly.Location)!,"native");
            else if(OperatingSystem.IsLinux())ffmpeg.RootPath="/usr/lib/x86_64-linux-gnu";
            // 8.0 shares these ABI majors; require the 8.1 API baseline as well.
            uint codec=ffmpeg.avcodec_version(),util=ffmpeg.avutil_version(),scale=ffmpeg.swscale_version();
            ValidateVersions(codec,util,scale);
            root=path;loaded=true;
        }
    }
    internal static void ValidateVersions(uint codec,uint util,uint scale) {
        if(!Compatible(codec,62,28) || !Compatible(util,60,26) || !Compatible(scale,9,5))
            throw new NotSupportedException($"FFmpeg 8.1 shared libraries required (avcodec 62.28.100+, avutil 60.26.100+, swscale 9.5.100+ with matching ABI majors); found {Version(codec)}, {Version(util)}, {Version(scale)}.");
    }
    public static void LoadMedia(string path) {
        Load(path);
        try {
            uint format=ffmpeg.avformat_version(),resample=ffmpeg.swresample_version();
            if(!Compatible(format,62,12) || !Compatible(resample,6,3))
                throw new NotSupportedException($"FFmpeg 8.1 media input requires avformat 62.12.100+ and swresample 6.3.100+; found {Version(format)}, {Version(resample)}.");
        }catch(DllNotFoundException e){throw new NotSupportedException("動画ファイル入力にはavformat-62.dllとswresample-6.dllも必要です。FFmpeg 8.1 shared一式のフォルダーを選択してください。",e);}
    }
    private static bool Compatible(uint version,int major,int minor)=>version>>16==major && version>=((uint)major<<16 | (uint)minor<<8 | 100u);
    private static string Version(uint version)=>$"{version>>16}.{(version>>8)&255}.{version&255}";
    // Some Windows socket errno values have no av_strerror text in shared builds.
    internal static string? KnownError(int result, bool windows) => (windows, result) switch {
        (true, -138) or (false, -110) => "Connection or communication timed out (ETIMEDOUT)",
        (true, -107) or (false, -111) => "Connection refused (ECONNREFUSED)",
        (true, -108) or (false, -104) => "Connection reset (ECONNRESET)",
        (true, -100) or (false, -98) => "Address already in use (EADDRINUSE)",
        _ => null
    };
    public static unsafe void Check(int result, string operation = "FFmpeg") {
        if(result>=0)return;
        string? detail=KnownError(result,OperatingSystem.IsWindows());
        if(detail==null) {
            byte* text=stackalloc byte[256];ffmpeg.av_strerror(result,text,256);
            detail=System.Runtime.InteropServices.Marshal.PtrToStringUTF8((nint)text)??"Unknown native error";
        }
        throw new NativeOperationException(result,operation,detail);
    }
    public static string? Probe(string name) {
        try {Load("");return HasEncoder(name)?null:"Encoder absent from FFmpeg build";}catch(Exception e){return e.Message;}
    }
    public static unsafe bool HasEncoder(string name)=>ffmpeg.avcodec_find_encoder_by_name(name)!=null;
}

internal sealed class NativeOperationException(int code,string operation,string detail)
    : IOException($"{operation}: {detail} (FFmpeg error {code})") {
    public int ErrorCode { get; }=code;
}
