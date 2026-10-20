namespace Dragonet.Sdk;
public static class AudioChannelOrder {
    public static string Validate(string value,int channels) {
        if(string.IsNullOrWhiteSpace(value))return $"SMPTE2110.(U{channels:00})";
        if(!value.StartsWith("SMPTE2110.(",StringComparison.OrdinalIgnoreCase) || !value.EndsWith(')'))throw new ArgumentException("Channel order must use SMPTE2110.(...) syntax.");
        int count=0;foreach(string symbol in value[11..^1].Split(',',StringSplitOptions.TrimEntries)) {
            count+=symbol.ToUpperInvariant() switch{"M"=>1,"DM" or "ST" or "LTRT"=>2,"51"=>6,"71"=>8,"SGRP"=>4,_=>symbol.Length==3 && char.ToUpperInvariant(symbol[0])=='U' && int.TryParse(symbol[1..],out int n) && n is >=1 and <=64?n:throw new ArgumentException("Unsupported channel grouping symbol.")};
        }
        if(count!=channels)throw new ArgumentException("Channel order must account for exactly the configured channel count.");return value;
    }
}
