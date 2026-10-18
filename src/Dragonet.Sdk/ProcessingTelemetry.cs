namespace Dragonet.Sdk;

// Per-operation durations in milliseconds, measured inside the plugin. Optional API:
// consumers subscribe without referencing the native binding. Stages may be nested;
// codec_total must not be added to its color-conversion/encode/decode components.
public readonly record struct ProcessingTiming(string Stage, double Milliseconds);
public interface IProcessingTelemetry
{
    event Action<ProcessingTiming>? ProcessingMeasured;
}
