#include <obs-module.h>
#include <atomic>
#include <chrono>
#include <cstdio>
#include <string>
#include <thread>

// Run with the OBS bin/64bit directory on PATH and a live 320x180 BGRA sender.
// Arguments: plugin DLL, plugin data directory, receiver EXE, settings JSON, graphics DLL, libobs data directory.
static std::atomic<unsigned> frames{0};
static std::atomic<unsigned> audioBlocks{0};
static std::atomic<unsigned> mixedBlocks{0};
static void inspectMix(void *, size_t, audio_data *audio)
{
    if (!audio || !audio->data[0]) return;
    const float *samples = reinterpret_cast<const float *>(audio->data[0]);
    for (uint32_t i = 0; i < audio->frames; ++i) {
        if (samples[i] > .001f || samples[i] < -.001f) { ++mixedBlocks; break; }
    }
}
static obs_audio_data *inspectAudio(void *, obs_audio_data *audio)
{
    if (audio && audio->data[0] && audio->timestamp) {
        const float *samples = reinterpret_cast<const float *>(audio->data[0]);
        for (uint32_t i = 0; i < audio->frames; ++i) {
            if (samples[i] > .001f || samples[i] < -.001f) { ++audioBlocks; break; }
        }
    }
    return audio;
}
static obs_source_frame *inspect(void *, obs_source_frame *frame)
{
    if (frame && frame->format == VIDEO_FORMAT_BGRA && frame->width == 320 && frame->height == 180 &&
        frame->linesize[0] >= 1280 && frame->timestamp > 0) {
        for (unsigned i = 0; i < 1280; ++i) {
            if (frame->data[0][i]) { ++frames; break; }
        }
    }
    return frame;
}
int main(int argc, char **argv)
{
    if (argc != 8 || !obs_startup("en-US", nullptr, nullptr)) return 2;
    bool requireAudio = std::string(argv[7]) == "1";
    auto dataPath = std::string(argv[6]) + "/";
    obs_add_data_path(dataPath.c_str());
    obs_audio_info audio{};
    audio.samples_per_sec = 48000; audio.speakers = SPEAKERS_STEREO;
    if (!obs_reset_audio(&audio)) { obs_shutdown(); return 6; }
    audio_convert_info conversion{};
    conversion.samples_per_sec = 48000; conversion.speakers = SPEAKERS_STEREO; conversion.format = AUDIO_FORMAT_FLOAT_PLANAR;
    obs_add_raw_audio_callback(0, &conversion, inspectMix, nullptr);
    obs_video_info video{};
    video.graphics_module = argv[5];
    video.fps_num = 30; video.fps_den = 1;
    video.base_width = video.output_width = 320;
    video.base_height = video.output_height = 180;
    video.output_format = VIDEO_FORMAT_BGRA;
    video.colorspace = VIDEO_CS_709;
    video.range = VIDEO_RANGE_FULL;
    if (obs_reset_video(&video) != OBS_VIDEO_SUCCESS) { obs_shutdown(); return 3; }
    obs_module_t *module = nullptr;
    if (obs_open_module(&module, argv[1], argv[2]) != MODULE_SUCCESS || !obs_init_module(module)) {
        obs_shutdown(); return 4;
    }
    obs_source_info filter{};
    filter.id = "dragonet_smoke_filter";
    filter.type = OBS_SOURCE_TYPE_FILTER;
    filter.output_flags = OBS_SOURCE_ASYNC_VIDEO | OBS_SOURCE_AUDIO;
    filter.get_name = [](void *) { return "Smoke test"; };
    filter.create = [](obs_data_t *, obs_source_t *) -> void * { return &frames; };
    filter.destroy = [](void *) {};
    filter.filter_video = inspect;
    filter.filter_audio = inspectAudio;
    obs_register_source(&filter);
    auto *settings = obs_data_create();
    obs_data_set_string(settings, "bridge", argv[3]);
    obs_data_set_string(settings, "settings", argv[4]);
    auto *source = obs_source_create_private("dragonet_video_receiver", "Dragonet smoke", settings);
    auto *checker = obs_source_create_private(filter.id, "Checker", nullptr);
    if (!source || !checker) return 5;
    obs_source_filter_add(source, checker);
    obs_set_output_source(0, source);
    bool passed = true;
    for (int cycle = 0; cycle < 2; ++cycle) {
        unsigned before = frames;
        unsigned audioBefore = audioBlocks;
        unsigned mixBefore = mixedBlocks;
        if (cycle) obs_source_update(source, settings);
        auto deadline = std::chrono::steady_clock::now() + std::chrono::seconds(8);
        while ((frames < before + 3 || (requireAudio && (audioBlocks < audioBefore + 3 || mixedBlocks < mixBefore + 3))) && std::chrono::steady_clock::now() < deadline)
            std::this_thread::sleep_for(std::chrono::milliseconds(50));
        passed = passed && frames >= before + 3 && (!requireAudio || (audioBlocks >= audioBefore + 3 && mixedBlocks >= mixBefore + 3));
    }
    obs_set_output_source(0, nullptr);
    obs_source_filter_remove(source, checker);
    obs_source_release(checker);
    obs_source_release(source);
    obs_data_release(settings);
    obs_remove_raw_audio_callback(0, inspectMix, nullptr);
    obs_shutdown();
    std::printf("Dragonet OBS smoke: %s (%u video frames, %u nonzero audio blocks, %u mixer blocks, including receiver restart)\n", passed ? "PASS" : "FAIL", frames.load(), audioBlocks.load(), mixedBlocks.load());
    return passed ? 0 : 1;
}
