namespace Dragonet.Core;

public static class CodecSelection {
    public static bool IsRoyaltyFree(string codec) => codec is "Vp8" or "Vp9" or "Av1";
    public static string Plugin(string codec) => codec switch {
        "Bgra" => "codec.raw", "Vp8" or "Vp9" or "Av1" => "codec.royaltyfree", _ => "codec.ffmpeg" };
    public static string Encoder(string codec) => codec switch {
        "Vp8" or "Vp9" => "libvpx", "Av1" => "libaom", "H265" => "libx265", _ => "libx264" };
}
