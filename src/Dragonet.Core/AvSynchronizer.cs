using System.Diagnostics;
using Dragonet.Sdk;
namespace Dragonet.Core;
public sealed class AvSynchronizer(IAudioOutputPlugin audio,MetricBook metrics) {
    private uint waitingStream;private bool timedOut;
    public async ValueTask<bool> WaitAsync(FrameMetadata frame,int delayMs,CancellationToken token) {
        if(waitingStream!=frame.StreamId){waitingStream=frame.StreamId;timedOut=false;}
        var current=audio.PlaybackPosition;
        if(timedOut && (current==null || current.StreamId!=frame.StreamId || Stopwatch.GetElapsedTime(current.ObservedTimestamp).TotalMilliseconds>=100))return true;
        timedOut=false;
        long started=Stopwatch.GetTimestamp();bool usableClock=false;
        while(Stopwatch.GetElapsedTime(started).TotalMilliseconds<delayMs+150) {
            token.ThrowIfCancellationRequested();var position=audio.PlaybackPosition;
            if(!usableClock && Stopwatch.GetElapsedTime(started).TotalMilliseconds>=100 && (position==null || position.StreamId!=frame.StreamId))break;
            if(position!=null && position.StreamId==frame.StreamId && Stopwatch.GetElapsedTime(position.ObservedTimestamp).TotalMilliseconds<100) {
                usableClock=true;
                long videoUs=AudioFormat.ToMicroseconds(frame.CaptureTimestamp,position.VideoClockFrequency);
                long difference=videoUs-position.TimestampUs;
                if(difference< -80_000){metrics.Add("av_late_video_dropped");return false;}
                if(difference<=2_000){metrics.Time("av_sync_error_ms",Math.Abs(difference)/1000.0);return true;}
            }
            await Task.Delay(2,token);
        }
        timedOut=true;
        if(usableClock){metrics.Add("av_sync_wait_dropped");return false;}
        metrics.Add("av_clock_unavailable");return true;
    }
}
