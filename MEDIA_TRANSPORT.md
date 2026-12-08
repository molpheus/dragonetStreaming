# SRT / RTMP media transport plugin

The `Dragonet.Codec.FFmpeg` DLL exports `codec.ffmpeg`, `input.annexb`, `input.mediafile`, and `transport.ffmpeg`. The last entry implements SDK `IMediaTransportPlugin`, a separate contract from `ITransportPlugin` and the Core sender/receiver sessions. Entries loaded from the same DLL share one native binding context and nativePath. No external executable is used. Existing UDP and codec interfaces are unchanged.

## Contract

Initialize with a H264 VideoFormat and PluginSettings. Set direction=send or receive and url=srt://... or rtmp(s)://.... Start, send video/audio or enumerate received media, stop/dispose. Tokens interrupt connect/probe/read/write. One send video operation or receiving iterator is active per instance. Stop/dispose after disposing the receiving enumerator. Send methods borrow memory only for the duration of the call; every returned MediaFrame is owned by the consumer and must be disposed.

Video input is packed CPU BGRA, even dimensions up to 3840x2160 at 1..60fps. Encoders and tuning reuse codec.ffmpeg (H264, zero B frames/lookahead). Audio input is interleaved PCM16 with audioRate=32000/44100/48000/96000 and audioChannels=1/2. Audio output is interleaved stereo float32 at 48kHz. Audio is encoded to AAC at audioBitrate=32000..512000 bps. A bounded one-second microphone FIFO drops old audio; an empty FIFO generates silence. Send video continuously to drive the common video/audio timeline. Missing microphone data generates silent AAC. Stop interrupts I/O and closes the container; graceful end-of-file recording is not the purpose of this live transport.

Received `MediaFrame.TimestampUs` optionally preserves the container presentation time in microseconds, with a common timeline for video and audio. Negative AAC priming times are valid; null means no usable timestamp was provided. This additive SDK property lets hosts such as the [OBS bridge](docs/OBS_INPUT.md) schedule both media against one local monotonic clock instead of timestamping each packet on arrival.

SRT uses MPEG-TS. RTMP/RTMPS use FLV. H264/AAC reception only; other codec streams fail explicitly. RTMP listen=1 accepts one publisher. It is not a multi-client relay server. Credentials and protocol options belong to the URL; SRT supports caller/listener through the native protocol's mode parameter. An RTMPS server and its trust configuration must be provided by the deployment.

Settings also include nativePath, encoder, bitrate, preset, maxBitrate, vbvBufferSize, gop, encoderThreads, decoderThreads; fpsNumerator/fpsDenominator preserve fractional container timing. Optional settings: gainDb, probeSize, analyzeDurationMs, noBuffer, receiveDelayMs, maxInterleaveMs, muxDelayMs, flushPackets, pesPayloadSize, writeVideoPesLength. Probe and analyze sizes control native demuxing; settings are frozen until stop/reinitialize.

FFmpeg 8.1 shared dependencies now include avformat-62 and swresample-6 in addition to avcodec-62, avutil-60, swscale-9 and distribution dependencies. Preserve all shared DLLs from the matching build.

## Verification

`dotnet test tests/Dragonet.Tests -c Release` includes discovery/disposal without loading native DLLs, URL validation and media setting limits. These tests do not establish native SRT/RTMP interoperability or media quality. The repository's OBS bridge integration script can exercise RTMP reception after building the OBS adapter: `./scripts/test-obs.ps1 -Transport Rtmp -Codec H264 -NativePath C:\ffmpeg8\bin`. Its scope and prerequisites are documented in [OBS input](docs/OBS_INPUT.md). Native SRT/RTMPS scenarios and simultaneous multi-transport operation require separate test hosts and environment testing; the headless CLI does not expose a general transport test mode. This repository does not implement NDI.

## AAC timing and interleaving

AAC encoding buffers input and may emit an initial negative DTS. Before enqueuing each video packet, the transport generates audio until the latest emitted AAC DTS reaches that video's timestamp (rounded up in the audio time base). This prevents maxInterleaveMs=1 from flushing video ahead of delayed AAC and making FLV reject an older audio packet at 60fps. Native AVIO flush failures are also checked immediately. Long-duration, high-frame-rate and disconnect/reconnect stress tests must be run for the intended deployment; the code path alone is not evidence of their success.
# Processing telemetry

`FfmpegCodec` and `MediaTransport` implement the optional SDK `IProcessingTelemetry` interface. `ProcessingMeasured` reports per-operation wall-clock durations in milliseconds, allowing the host to aggregate exact interval sample counts rather than subtracting rolling averages. Stages include video encode/decode, codec color conversion, GPU readback, audio conversion/encode/decode, video/audio mux writes, network flush, demux packet wait and video bitstream conversion. `codec_total` includes nested codec stages; consumers must not sum it with its components. Demux includes incoming packet wait. These measurements do not represent sensor latency, pure network transit time or GPU-only execution time. Subscribe before streaming and unsubscribe on disposal; callbacks run synchronously and should be lightweight and non-throwing.
