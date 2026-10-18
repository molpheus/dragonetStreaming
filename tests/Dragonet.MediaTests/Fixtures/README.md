Synthetic fixtures generated with FFmpeg 8.1.2. No user media is included.

- av-bframes-44100.mp4: 1s, testsrc2 352x198 at 24000/1001fps, H.264 with 2 B-frames, 880Hz sine AAC 44100Hz stereo.
- av-audio-offset.mp4: 1s, testsrc2 352x198 at 24fps, H.264 with 2 B-frames, 440Hz sine AAC 44100Hz stereo starting 250ms late.
- video-only.mkv: 0.5s, testsrc2 320x180 at 10fps, H.264 with 2 B-frames, no audio.

Generation example (add `-itsoffset 0.25` before the sine input for the delayed fixture):

```text
ffmpeg -f lavfi -i testsrc2=size=352x198:rate=24000/1001 -f lavfi -i sine=frequency=880:sample_rate=44100 -t 1 -c:v libx264 -preset veryfast -b:v 300k -bf 2 -pix_fmt yuv420p -c:a aac -b:a 48k -ac 2 av-bframes-44100.mp4
```
