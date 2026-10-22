using System.Diagnostics;
using System.Runtime.CompilerServices;
using Dragonet.Sdk;
using FFmpeg.AutoGen;

namespace Dragonet.Codec.FFmpeg;

// A separate plugin entry in the same native context as codec.ffmpeg. No executable is used.
public sealed class MediaTransport : PluginBase, IMediaTransportPlugin, IProcessingTelemetry
{
    public event Action<ProcessingTiming>? ProcessingMeasured;
    public MediaTransport() => video.ProcessingMeasured += timing => ProcessingMeasured?.Invoke(timing);
    void Measure(string stage, long start) => ProcessingMeasured?.Invoke(new(stage, Stopwatch.GetElapsedTime(start).TotalMilliseconds));

    readonly SemaphoreSlim gate = new(1, 1);
    readonly object audioSync = new();
    readonly Queue<byte> audio = new();
    readonly FfmpegCodec video = new();
    CancellationTokenSource? lifetime;
    AVIOInterruptCB_callback? interrupt;
    nint format, audioCodec, audioFrame, resampler, filter;
    int videoIndex = -1, audioIndex = -1, audioRate, channels, fpsN, fpsD;
    int resampleRate, resampleChannels, resampleFormat;
    long videoCount, audioSamples;
    long lastAudioDts = long.MinValue;
    bool sending, header, receiving;
    string url = "";

    public override PluginInfo Info => new("transport.ffmpeg", "SRT / MPEG-TS and RTMP(S) / FLV (FFmpeg 8.1)", "1.0.0");
    public override IReadOnlyList<Capability> Capabilities => [
        new("SRT / RTMP / RTMPS", true, "Native libavformat; no ffmpeg.exe"),
        new("H.264 + AAC", true, "BGRA video and PCM16 audio, software AAC; 48 kHz stereo audio output"),
        new("Interruptible network I/O", true, "Cancellation interrupts connection, probing, read and write")];

    public override async ValueTask InitializeAsync(PluginSettings settings, CancellationToken token = default)
    {
        if (Running) throw new InvalidOperationException("Stop transport before reinitializing.");
        settings.Format.Validate();
        url = settings.Get("url");
        if (!Uri.TryCreate(url, UriKind.Absolute, out var endpoint) || endpoint.Scheme is not ("srt" or "rtmp" or "rtmps") || string.IsNullOrEmpty(endpoint.Host) || url.Length > 8192 || (endpoint.Scheme == "srt" && endpoint.Port is < 1 or > 65535) || (endpoint.Scheme != "srt" && endpoint.AbsolutePath.Trim('/').Length == 0))
            throw new ArgumentException("An srt://, rtmp:// or rtmps:// endpoint is required.");
        sending = settings.Get("direction") == "send";
        if (!sending && settings.Get("direction") != "receive") throw new ArgumentException("direction must be send or receive");
        audioRate = settings.Int("audioRate", 48000); channels = settings.Int("audioChannels", 1);
        fpsN = settings.Int("fpsNumerator", settings.Format.Fps); fpsD = settings.Int("fpsDenominator", 1);
        if (settings.Int("audioBitrate", 128000) is < 32000 or > 512000) throw new ArgumentOutOfRangeException("audioBitrate");
        if (audioRate is not (32000 or 44100 or 48000 or 96000) || channels is < 1 or > 2 || fpsN < 1 || fpsD < 1 || fpsN / (double)fpsD is < 1 or > 60)
            throw new ArgumentOutOfRangeException(nameof(settings));
        if (settings.Format.Codec != CodecId.H264) throw new NotSupportedException("Media transport supports H.264 video only");
        if (!double.TryParse(settings.Get("gainDb", "0"), System.Globalization.CultureInfo.InvariantCulture, out var gain) || !double.IsFinite(gain) || gain is < -60 or > 24)
            throw new ArgumentOutOfRangeException("gainDb");
        NativeRuntime.Load(settings.Get("nativePath"));
        ValidateFormatVersion();
        await base.InitializeAsync(settings, token);
        var values = new Dictionary<string, string>(settings.Values) { ["role"] = sending ? "encode" : "decode" };
        await video.InitializeAsync(settings with { Values = values }, token);
    }

    static unsafe void ValidateFormatVersion()
    {
        if (ffmpeg.avformat_version() >> 16 != 62 || ffmpeg.swresample_version() >> 16 != 6)
            throw new NotSupportedException("Matching FFmpeg 8.1 avformat-62 and swresample-6 are required.");
        NativeRuntime.Check(ffmpeg.avformat_network_init());
    }

    public override async ValueTask StartAsync(CancellationToken token = default)
    {
        if (Running) throw new InvalidOperationException("Already started");
        lifetime = CancellationTokenSource.CreateLinkedTokenSource(token);
        SetInterrupt();
        try { await video.StartAsync(token); await base.StartAsync(token); }
        catch { lifetime.Dispose(); lifetime = null; throw; }
    }

    unsafe void SetInterrupt() => interrupt = _ => lifetime?.IsCancellationRequested == true ? 1 : 0;

    public async ValueTask SendVideoAsync(VideoFrame frame, CancellationToken token)
    {
        if (!Running || !sending) throw new InvalidOperationException("Sending transport not started");
        await gate.WaitAsync(token);
        try
        {
            using var registration = token.Register(() => lifetime?.Cancel());
            using var encoded = await video.EncodeAsync(frame, token) ?? throw new InvalidDataException("Encoder returned no packet");
            await Task.Run(() => WriteVideo(encoded), token);
        }
        catch (Exception ex) { if (lifetime?.IsCancellationRequested == true) throw new OperationCanceledException(token); LastError = DescribeFailure(ex); throw new IOException(LastError, ex); }
        finally { gate.Release(); }
    }

    public ValueTask SendAudioAsync(ReadOnlyMemory<byte> pcm16, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!Running || !sending) throw new InvalidOperationException("Sending transport not started");
        if (pcm16.Length % (2 * channels) != 0) throw new ArgumentException("PCM16 samples must be complete");
        lock (audioSync)
        {
            // At most one second; late microphone data cannot grow memory without bound.
            int limit = audioRate * channels * 2;
            foreach (byte sample in pcm16.Span) { if (audio.Count >= limit) audio.Dequeue(); audio.Enqueue(sample); }
        }
        return ValueTask.CompletedTask;
    }

    unsafe void OpenOutput(VideoFrame first)
    {
        AVFormatContext* ctx = null;
        NativeRuntime.Check(ffmpeg.avformat_alloc_output_context2(&ctx, null, url.StartsWith("srt:", StringComparison.OrdinalIgnoreCase) ? "mpegts" : "flv", url));
        if (ctx == null) throw new OutOfMemoryException();
        format = (nint)ctx; ctx->interrupt_callback = new AVIOInterruptCB { callback = interrupt };
        if (Settings.Get("flushPackets", "1") == "1") ctx->flags |= ffmpeg.AVFMT_FLAG_FLUSH_PACKETS;
        ctx->max_interleave_delta = Settings.Int("maxInterleaveMs", -1) < 0 ? 1000 : (long)Settings.Int("maxInterleaveMs", 0) * 1000;
        if (Settings.Int("muxDelayMs", -1) >= 0) ctx->max_delay = Settings.Int("muxDelayMs", 0) * 1000;
        var stream = ffmpeg.avformat_new_stream(ctx, null); if (stream == null) throw new OutOfMemoryException();
        videoIndex = stream->index; stream->time_base = new AVRational { num = fpsD, den = fpsN };
        stream->avg_frame_rate = new AVRational { num = fpsN, den = fpsD };
        var par = stream->codecpar; par->codec_type = AVMediaType.AVMEDIA_TYPE_VIDEO; par->codec_id = AVCodecID.AV_CODEC_ID_H264;
        par->width = Settings.Format.Width; par->height = Settings.Format.Height;
        par->extradata_size = first.Buffer.Length;
        par->extradata = (byte*)ffmpeg.av_mallocz((ulong)(par->extradata_size + ffmpeg.AV_INPUT_BUFFER_PADDING_SIZE));
        if (par->extradata == null) throw new OutOfMemoryException();
        first.Buffer.CpuMemory.Span.CopyTo(new Span<byte>(par->extradata, par->extradata_size));
        OpenAudioEncoder(ctx);
        AVDictionary* opts = null;
        try
        {
            ffmpeg.av_dict_set(&opts, "rw_timeout", "10000000", 0);
            NativeRuntime.Check(ffmpeg.avio_open2(&ctx->pb, url, ffmpeg.AVIO_FLAG_WRITE, &ctx->interrupt_callback, &opts), "connect/publish handshake");
            ffmpeg.av_dict_free(&opts);
            if (url.StartsWith("srt:", StringComparison.OrdinalIgnoreCase))
            {
                ffmpeg.av_dict_set(&opts, "mpegts_flags", "resend_headers", 0);
                ffmpeg.av_dict_set(&opts, "mpegts_copyts", "1", 0);
                if (Settings.Int("pesPayloadSize", -1) >= 0) ffmpeg.av_dict_set(&opts, "pes_payload_size", Settings.Get("pesPayloadSize"), 0);
                if (Settings.Get("writeVideoPesLength") == "1") ffmpeg.av_dict_set(&opts, "omit_video_pes_length", "0", 0);
            }
            else ffmpeg.av_dict_set(&opts, "flvflags", "no_duration_filesize", 0);
            NativeRuntime.Check(ffmpeg.avformat_write_header(ctx, &opts), "send container header"); header = true;
        }
        finally { ffmpeg.av_dict_free(&opts); }
    }

    unsafe void OpenAudioEncoder(AVFormatContext* ctx)
    {
        var codec = ffmpeg.avcodec_find_encoder(AVCodecID.AV_CODEC_ID_AAC); if (codec == null) throw new NotSupportedException("AAC encoder absent");
        var c = ffmpeg.avcodec_alloc_context3(codec); if (c == null) throw new OutOfMemoryException(); audioCodec = (nint)c;
        c->sample_rate = audioRate; c->sample_fmt = AVSampleFormat.AV_SAMPLE_FMT_FLTP;
        ffmpeg.av_channel_layout_default(&c->ch_layout, channels); c->time_base = new AVRational { num = 1, den = audioRate };
        c->bit_rate = Settings.Int("audioBitrate", 128000); c->flags |= ffmpeg.AV_CODEC_FLAG_GLOBAL_HEADER;
        NativeRuntime.Check(ffmpeg.avcodec_open2(c, codec, null));
        var stream = ffmpeg.avformat_new_stream(ctx, null); if (stream == null) throw new OutOfMemoryException();
        audioIndex = stream->index; stream->time_base = c->time_base;
        NativeRuntime.Check(ffmpeg.avcodec_parameters_from_context(stream->codecpar, c));
        var f = ffmpeg.av_frame_alloc(); if (f == null) throw new OutOfMemoryException(); audioFrame = (nint)f;
        f->format = (int)c->sample_fmt; f->sample_rate = c->sample_rate; f->nb_samples = c->frame_size;
        NativeRuntime.Check(ffmpeg.av_channel_layout_copy(&f->ch_layout, &c->ch_layout));
        NativeRuntime.Check(ffmpeg.av_frame_get_buffer(f, 0));
    }

    unsafe void WriteVideo(VideoFrame frame)
    {
        if (format == 0) OpenOutput(frame);
        var ctx = (AVFormatContext*)format;
        // AAC may buffer more than one input frame and starts with a negative priming DTS.
        // Queue audio through the current video timestamp BEFORE video enters the muxer.
        // Otherwise a small max_interleave_delta flushes video while AAC is still buffered
        // (notably at 60fps), and FLV later rejects the older audio packet.
        long videoAudioTime = checked((videoCount * audioRate * fpsD + fpsN - 1) / fpsN);
        int attempts = 0;
        while (lastAudioDts < videoAudioTime)
        {
            lifetime!.Token.ThrowIfCancellationRequested();
            if (++attempts > 512) throw new InvalidDataException("AAC encoder did not advance its packet timestamps");
            EncodeAudio();
        }
        var p = ffmpeg.av_packet_alloc(); if (p == null) throw new OutOfMemoryException();
        try
        {
            NativeRuntime.Check(ffmpeg.av_new_packet(p, frame.Buffer.Length));
            frame.Buffer.CpuMemory.Span.CopyTo(new Span<byte>(p->data, p->size));
            p->pts = p->dts = videoCount; p->duration = 1; p->stream_index = videoIndex;
            if (frame.Metadata.Keyframe) p->flags |= ffmpeg.AV_PKT_FLAG_KEY;
            ffmpeg.av_packet_rescale_ts(p, new AVRational { num = fpsD, den = fpsN }, ctx->streams[(uint)videoIndex]->time_base);
            long muxAt = Stopwatch.GetTimestamp();
            NativeRuntime.Check(ffmpeg.av_interleaved_write_frame(ctx, p), "send video packet");
            Measure("video_mux_send", muxAt);
            videoCount++;
            long flushAt = Stopwatch.GetTimestamp();
            ffmpeg.avio_flush(ctx->pb);
            Measure("network_flush", flushAt);
            NativeRuntime.Check(ctx->pb->error, "flush media packets");
            Metrics.Add("sent_frames");
        }
        finally { ffmpeg.av_packet_free(&p); }
    }

    unsafe void EncodeAudio()
    {
        var ctx = (AVFormatContext*)format; var c = (AVCodecContext*)audioCodec; var f = (AVFrame*)audioFrame;
        NativeRuntime.Check(ffmpeg.av_frame_make_writable(f));
        double gain = double.TryParse(Settings.Get("gainDb", "0"), System.Globalization.CultureInfo.InvariantCulture, out var db) ? Math.Pow(10, db / 20) : 1;
        long convertAt = Stopwatch.GetTimestamp();
        lock (audioSync)
            for (int i = 0; i < f->nb_samples; i++)
                for (int channel = 0; channel < channels; channel++)
                {
                    short value = 0;
                    if (audio.Count >= 2) { int lo = audio.Dequeue(); value = (short)(lo | (audio.Dequeue() << 8)); }
                    ((float*)f->data[(uint)channel])[i] = (float)Math.Clamp(value / 32768d * gain, -1, 1);
                }
        Measure("audio_convert", convertAt);
        f->pts = audioSamples; audioSamples += f->nb_samples;
        long encodeAt = Stopwatch.GetTimestamp();
        NativeRuntime.Check(ffmpeg.avcodec_send_frame(c, f));
        double encodeMs = Stopwatch.GetElapsedTime(encodeAt).TotalMilliseconds;
        var p = ffmpeg.av_packet_alloc(); if (p == null) throw new OutOfMemoryException();
        try
        {
            while (true)
            {
                long receiveAt = Stopwatch.GetTimestamp();
                int status = ffmpeg.avcodec_receive_packet(c, p);
                encodeMs += Stopwatch.GetElapsedTime(receiveAt).TotalMilliseconds;
                if (status == ffmpeg.AVERROR(ffmpeg.EAGAIN)) break; NativeRuntime.Check(status);
                if (p->dts == ffmpeg.AV_NOPTS_VALUE) throw new InvalidDataException("AAC encoder returned an untimestamped packet");
                lastAudioDts = p->dts;
                p->stream_index = audioIndex;
                ffmpeg.av_packet_rescale_ts(p, c->time_base, ctx->streams[(uint)audioIndex]->time_base);
                long muxAt = Stopwatch.GetTimestamp();
                NativeRuntime.Check(ffmpeg.av_interleaved_write_frame(ctx, p), "send audio packet");
                Measure("audio_mux_send", muxAt); ffmpeg.av_packet_unref(p);
            }
        }
        finally { ffmpeg.av_packet_free(&p); }
        ProcessingMeasured?.Invoke(new("audio_encode", encodeMs));
    }

    public async IAsyncEnumerable<MediaFrame> ReceiveMediaAsync([EnumeratorCancellation] CancellationToken token)
    {
        if (!Running || sending || receiving) throw new InvalidOperationException("Single receiving iterator required");
        using var registration = token.Register(() => lifetime?.Cancel());
        await gate.WaitAsync(token);
        receiving = true;
        try
        {
            await Task.Run(OpenInputChecked, token);
            while (true)
            {
                token.ThrowIfCancellationRequested();
                MediaFrame? frame;
                try { frame = await Task.Run(ReadPacket, token); }
                catch (Exception ex) { if (lifetime?.IsCancellationRequested == true) throw new OperationCanceledException(token); LastError = DescribeFailure(ex); throw new IOException(LastError, ex); }
                if (frame != null) yield return frame;
            }
        }
        finally { receiving = false; gate.Release(); }
    }

    void OpenInputChecked()
    {
        try { OpenInput(); }
        catch (Exception ex) { if (lifetime?.IsCancellationRequested == true) throw new OperationCanceledException(lifetime.Token); LastError = DescribeFailure(ex); throw new IOException(LastError, ex); }
    }

    unsafe void OpenInput()
    {
        var ctx = ffmpeg.avformat_alloc_context(); if (ctx == null) throw new OutOfMemoryException(); format = (nint)ctx;
        ctx->interrupt_callback = new AVIOInterruptCB { callback = interrupt };
        AVDictionary* opts = null;
        try
        {
            if (Settings.Get("listen") == "1") ffmpeg.av_dict_set(&opts, "listen", "1", 0);
            ffmpeg.av_dict_set(&opts, "probesize", Settings.Get("probeSize", "32768"), 0);
            ffmpeg.av_dict_set(&opts, "analyzeduration", ((long)Math.Max(0, Settings.Int("analyzeDurationMs", 1000)) * 1000).ToString(System.Globalization.CultureInfo.InvariantCulture), 0);
            if (Settings.Int("receiveDelayMs", -1) >= 0) ctx->max_delay = Settings.Int("receiveDelayMs", 0) * 1000;
            ffmpeg.av_dict_set(&opts, "rw_timeout", "10000000", 0);
            int opened = ffmpeg.avformat_open_input(&ctx, url, null, &opts); format = (nint)ctx; NativeRuntime.Check(opened, Settings.Get("listen") == "1" ? "listen/publish handshake" : "connect/play handshake");
            NativeRuntime.Check(ffmpeg.avformat_find_stream_info(ctx, null), "discover video/audio streams");
            // Probing consumes the initial H.264 keyframe and its parameter sets.
            // Keep those packets for the separate decoder; enabling NOBUFFER during
            // probing discards them and decoding starts with an undecodable P-frame.
            if (Settings.Get("noBuffer") == "1") ctx->flags |= ffmpeg.AVFMT_FLAG_NOBUFFER;
            videoIndex = ffmpeg.av_find_best_stream(ctx, AVMediaType.AVMEDIA_TYPE_VIDEO, -1, -1, null, 0); NativeRuntime.Check(videoIndex);
            var stream = ctx->streams[(uint)videoIndex]; var par = stream->codecpar;
            if (par->codec_id != AVCodecID.AV_CODEC_ID_H264) throw new NotSupportedException("Network transport currently supports H.264 video");
            new VideoFormat(par->width, par->height, 30).Validate();
            AVBSFContext* bsf = null; NativeRuntime.Check(ffmpeg.av_bsf_alloc(ffmpeg.av_bsf_get_by_name("h264_mp4toannexb"), &bsf)); filter = (nint)bsf;
            NativeRuntime.Check(ffmpeg.avcodec_parameters_copy(bsf->par_in, par)); bsf->time_base_in = stream->time_base; NativeRuntime.Check(ffmpeg.av_bsf_init(bsf));
            audioIndex = ffmpeg.av_find_best_stream(ctx, AVMediaType.AVMEDIA_TYPE_AUDIO, -1, -1, null, 0);
            if (audioIndex >= 0)
            {
                var ap = ctx->streams[(uint)audioIndex]->codecpar;
                if (ap->codec_id != AVCodecID.AV_CODEC_ID_AAC) throw new NotSupportedException("Network transport currently supports AAC audio");
                var codec = ffmpeg.avcodec_find_decoder(ap->codec_id);
                if (codec == null) throw new NotSupportedException("Audio decoder absent");
                var c = ffmpeg.avcodec_alloc_context3(codec); if (c == null) throw new OutOfMemoryException(); audioCodec = (nint)c;
                NativeRuntime.Check(ffmpeg.avcodec_parameters_to_context(c, ap)); NativeRuntime.Check(ffmpeg.avcodec_open2(c, codec, null));
                audioFrame = (nint)ffmpeg.av_frame_alloc(); if (audioFrame == 0) throw new OutOfMemoryException();
            }
        }
        finally { ffmpeg.av_dict_free(&opts); }
    }

    unsafe MediaFrame? ReadPacket()
    {
        var ctx = (AVFormatContext*)format; var p = ffmpeg.av_packet_alloc(); if (p == null) throw new OutOfMemoryException();
        try
        {
            long readAt = Stopwatch.GetTimestamp();
            int status = ffmpeg.av_read_frame(ctx, p); NativeRuntime.Check(status, "receive packet");
            Measure("demux_wait", readAt);
            if (p->size > 16 * 1024 * 1024) throw new InvalidDataException("Network packet exceeds limit");
            if (p->stream_index == videoIndex)
            {
                long convertAt = Stopwatch.GetTimestamp();
                var bsf = (AVBSFContext*)filter; NativeRuntime.Check(ffmpeg.av_bsf_send_packet(bsf, p), "submit video bitstream");
                status = ffmpeg.av_bsf_receive_packet(bsf, p); if (status == ffmpeg.AVERROR(ffmpeg.EAGAIN)) return null; NativeRuntime.Check(status, "convert video bitstream");
                Measure("video_bitstream_convert", convertAt);
                var par = ctx->streams[(uint)videoIndex]->codecpar;
                if (p->size <= 0 || p->size > 16 * 1024 * 1024) throw new InvalidDataException("Invalid filtered video packet");
                using var encoded = new VideoFrame(new PooledBuffer(p->size), new(1, (ulong)videoCount++, 0, CodecId.H264, (p->flags & ffmpeg.AV_PKT_FLAG_KEY) != 0, par->width, par->height, 30));
                new ReadOnlySpan<byte>(p->data, p->size).CopyTo(encoded.Buffer.CpuMemory.Span);
                var decoded = video.DecodeAsync(encoded, lifetime!.Token).GetAwaiter().GetResult();
                long pts = p->pts != ffmpeg.AV_NOPTS_VALUE ? p->pts : p->dts;
                return decoded == null ? null : new MediaFrame(decoded, null) { TimestampUs = pts == ffmpeg.AV_NOPTS_VALUE ? null : ffmpeg.av_rescale_q(pts, ctx->streams[(uint)videoIndex]->time_base, new AVRational { num = 1, den = 1_000_000 }) };
            }
            if (p->stream_index == audioIndex && audioCodec != 0)
            {
                var c = (AVCodecContext*)audioCodec; var f = (AVFrame*)audioFrame; ffmpeg.av_frame_unref(f);
                long decodeAt = Stopwatch.GetTimestamp();
                NativeRuntime.Check(ffmpeg.avcodec_send_packet(c, p)); status = ffmpeg.avcodec_receive_frame(c, f);
                Measure("audio_decode", decodeAt);
                if (status == ffmpeg.AVERROR(ffmpeg.EAGAIN)) return null; NativeRuntime.Check(status);
                long convertAt = Stopwatch.GetTimestamp();
                byte[] pcm = ConvertAudio(f);
                Measure("audio_convert", convertAt);
                long pts = f->best_effort_timestamp != ffmpeg.AV_NOPTS_VALUE ? f->best_effort_timestamp : p->pts;
                return new MediaFrame(null, pcm) { TimestampUs = pts == ffmpeg.AV_NOPTS_VALUE ? null : ffmpeg.av_rescale_q(pts, ctx->streams[(uint)audioIndex]->time_base, new AVRational { num = 1, den = 1_000_000 }) };
            }
            return null;
        }
        finally { ffmpeg.av_packet_free(&p); }
    }

    unsafe byte[] ConvertAudio(AVFrame* f)
    {
        if (f->sample_rate < 1 || f->nb_samples < 1 || f->nb_samples > 192000 || f->ch_layout.nb_channels is < 1 or > 8)
            throw new InvalidDataException("Audio frame exceeds limits");
        var swr = (SwrContext*)resampler;
        if (swr != null && (resampleRate != f->sample_rate || resampleChannels != f->ch_layout.nb_channels || resampleFormat != f->format))
        { ffmpeg.swr_free(&swr); resampler = 0; }
        if (swr == null)
        {
            AVChannelLayout stereo = default; ffmpeg.av_channel_layout_default(&stereo, 2);
            try { NativeRuntime.Check(ffmpeg.swr_alloc_set_opts2(&swr, &stereo, AVSampleFormat.AV_SAMPLE_FMT_FLT, 48000, &f->ch_layout, (AVSampleFormat)f->format, f->sample_rate, 0, null)); }
            finally { ffmpeg.av_channel_layout_uninit(&stereo); }
            resampler = (nint)swr; NativeRuntime.Check(ffmpeg.swr_init(swr));
            resampleRate = f->sample_rate; resampleChannels = f->ch_layout.nb_channels; resampleFormat = f->format;
        }
        int capacity = ffmpeg.swr_get_out_samples(swr, f->nb_samples); if (capacity < 0 || capacity > 384000) throw new InvalidDataException("Audio resampling exceeds limits");
        byte[] result = new byte[checked(capacity * 8)]; int count;
        fixed (byte* output = result) { byte* dest = output; count = ffmpeg.swr_convert(swr, &dest, capacity, f->extended_data, f->nb_samples); NativeRuntime.Check(count); }
        Array.Resize(ref result, count * 8); return result;
    }

    string DescribeFailure(Exception error)
    {
        string protocol = new Uri(url).Scheme.ToUpperInvariant();
        string message = protocol + (sending ? " 送信: " : " 受信: ") + Redact(error.Message);
        if (error is NativeOperationException native && NativeRuntime.KnownError(native.ErrorCode, OperatingSystem.IsWindows()) is { } known)
        {
            if (known.Contains("ETIMEDOUT", StringComparison.Ordinal)) message += "\n接続または通信がタイムアウトしました。";
            if (protocol.StartsWith("RTMP", StringComparison.Ordinal) && (known.Contains("ETIMEDOUT", StringComparison.Ordinal) || known.Contains("ECONNREFUSED", StringComparison.Ordinal)))
                message += "\nVeloStream同士の直接接続では、受信側の『RTMPの送信を直接待ち受ける』をONにして受信開始し、その後に送信開始してください。配信サーバーを使う場合は、サーバーの稼働・接続先・ポートを確認してください。";
        }
        return message;
    }

    string Redact(string message) => message.Replace(url, "[endpoint]", StringComparison.Ordinal);

    public override async ValueTask StopAsync()
    {
        lifetime?.Cancel();
        await gate.WaitAsync();
        try { Free(); await video.StopAsync(); lifetime?.Dispose(); lifetime = null; interrupt = null; lock (audioSync) audio.Clear(); await base.StopAsync(); }
        finally { gate.Release(); }
    }

    unsafe void Free()
    {
        if (format == 0 && audioCodec == 0 && audioFrame == 0 && resampler == 0 && filter == 0) return;
        var ctx = (AVFormatContext*)format;
        if (ctx != null)
        {
            if (sending) { if (header) ffmpeg.av_write_trailer(ctx); if (ctx->pb != null) ffmpeg.avio_closep(&ctx->pb); ffmpeg.avformat_free_context(ctx); }
            else ffmpeg.avformat_close_input(&ctx);
        }
        format = 0; header = false;
        var c = (AVCodecContext*)audioCodec; ffmpeg.avcodec_free_context(&c); audioCodec = 0;
        var f = (AVFrame*)audioFrame; ffmpeg.av_frame_free(&f); audioFrame = 0;
        var s = (SwrContext*)resampler; ffmpeg.swr_free(&s); resampler = 0;
        var b = (AVBSFContext*)filter; ffmpeg.av_bsf_free(&b); filter = 0;
        videoCount = audioSamples = 0; lastAudioDts = long.MinValue; videoIndex = audioIndex = -1;
    }
}
