#include <aom/aom_encoder.h>
#include <aom/aom_decoder.h>
#include <aom/aomcx.h>
#include <aom/aomdx.h>
#include <vpx/vpx_encoder.h>
#include <vpx/vpx_decoder.h>
#include <vpx/vp8cx.h>
#include <vpx/vp8dx.h>
#include <algorithm>
#include <cstdint>
#include <cstdio>
#include <memory>
#include <stdexcept>
#include <string>
#include <vector>

#ifdef _WIN32
#define API extern "C" __declspec(dllexport)
#else
#define API extern "C" __attribute__((visibility("default")))
#endif

namespace {
constexpr size_t MaxPacket = 8 * 1024 * 1024;
struct Codec {
    int id, width, height;
    bool encode, initialized = false;
    aom_codec_ctx_t aom{};
    vpx_codec_ctx_t vpx{};
    aom_image_t* aomImage = nullptr;
    vpx_image_t* vpxImage = nullptr;
    std::vector<uint8_t> output;
    std::string error;
    Codec(int codec, int w, int h, bool encoder) : id(codec), width(w), height(h), encode(encoder) {}
    ~Codec() {
        if (initialized) { if (id == 5) aom_codec_destroy(&aom); else vpx_codec_destroy(&vpx); }
        if (aomImage) aom_img_free(aomImage);
        if (vpxImage) vpx_img_free(vpxImage);
    }
    void Check(aom_codec_err_t code) {
        if (code != AOM_CODEC_OK) throw std::runtime_error(aom_codec_error(&aom));
    }
    void Check(vpx_codec_err_t code) {
        if (code != VPX_CODEC_OK) throw std::runtime_error(vpx_codec_error(&vpx));
    }
};
uint8_t Clamp(int value) { return static_cast<uint8_t>(std::clamp(value, 0, 255)); }
// BT.601 limited-range I420. Alpha is discarded on encode and restored as 255.
void ToI420(const uint8_t* bgra, int w, int h, uint8_t* const* planes, const int* strides) {
    for (int y = 0; y < h; ++y) for (int x = 0; x < w; ++x) {
        const auto* p = bgra + (static_cast<size_t>(y) * w + x) * 4;
        planes[0][y * strides[0] + x] = Clamp(((66 * p[2] + 129 * p[1] + 25 * p[0] + 128) >> 8) + 16);
    }
    for (int y = 0; y < h; y += 2) for (int x = 0; x < w; x += 2) {
        int r = 0, g = 0, b = 0;
        for (int dy = 0; dy < 2; ++dy) for (int dx = 0; dx < 2; ++dx) {
            const auto* p = bgra + (static_cast<size_t>(y + dy) * w + x + dx) * 4;
            b += p[0]; g += p[1]; r += p[2];
        }
        r = (r + 2) / 4; g = (g + 2) / 4; b = (b + 2) / 4;
        planes[1][(y / 2) * strides[1] + x / 2] = Clamp(((-38 * r - 74 * g + 112 * b + 128) >> 8) + 128);
        planes[2][(y / 2) * strides[2] + x / 2] = Clamp(((112 * r - 94 * g - 18 * b + 128) >> 8) + 128);
    }
}
void ToBgra(Codec& c, unsigned w, unsigned h, uint8_t* const* planes, const int* strides) {
    if (w != static_cast<unsigned>(c.width) || h != static_cast<unsigned>(c.height))
        throw std::runtime_error("Decoded dimensions differ from transport metadata");
    c.output.resize(static_cast<size_t>(w) * h * 4);
    for (unsigned y = 0; y < h; ++y) for (unsigned x = 0; x < w; ++x) {
        int l = planes[0][y * strides[0] + x] - 16;
        int u = planes[1][(y / 2) * strides[1] + x / 2] - 128;
        int v = planes[2][(y / 2) * strides[2] + x / 2] - 128;
        auto* p = c.output.data() + (static_cast<size_t>(y) * w + x) * 4;
        p[0] = Clamp((298 * l + 516 * u + 128) >> 8);
        p[1] = Clamp((298 * l - 100 * u - 208 * v + 128) >> 8);
        p[2] = Clamp((298 * l + 409 * v + 128) >> 8); p[3] = 255;
    }
}
void Initialize(Codec& c, int fps, int bitrate, int threads, int gop) {
    if (c.id == 5) {
        if (c.encode) {
            aom_codec_enc_cfg_t cfg{};
            if (aom_codec_enc_config_default(aom_codec_av1_cx(), &cfg, AOM_USAGE_REALTIME) != AOM_CODEC_OK)
                throw std::runtime_error("AV1 default configuration failed");
            cfg.g_w = c.width; cfg.g_h = c.height; cfg.g_timebase = {1, fps};
            cfg.g_threads = threads; cfg.g_lag_in_frames = 0; cfg.g_error_resilient = AOM_ERROR_RESILIENT_DEFAULT;
            cfg.rc_end_usage = AOM_CBR; cfg.rc_target_bitrate = (bitrate + 999) / 1000;
            cfg.rc_buf_sz = 100; cfg.rc_buf_initial_sz = 50; cfg.rc_buf_optimal_sz = 50;
            cfg.rc_dropframe_thresh = 0; cfg.kf_mode = AOM_KF_AUTO; cfg.kf_min_dist = cfg.kf_max_dist = gop;
            c.Check(aom_codec_enc_init(&c.aom, aom_codec_av1_cx(), &cfg, 0)); c.initialized = true;
            c.Check(aom_codec_control(&c.aom, AOME_SET_CPUUSED, 10));
            c.Check(aom_codec_control(&c.aom, AV1E_SET_ROW_MT, 1));
            c.Check(aom_codec_control(&c.aom, AV1E_SET_COLOR_RANGE, 0));
            c.Check(aom_codec_control(&c.aom, AV1E_SET_COLOR_PRIMARIES, AOM_CICP_CP_BT_601));
            c.Check(aom_codec_control(&c.aom, AV1E_SET_TRANSFER_CHARACTERISTICS, AOM_CICP_TC_BT_601));
            c.Check(aom_codec_control(&c.aom, AV1E_SET_MATRIX_COEFFICIENTS, AOM_CICP_MC_BT_601));
            c.aomImage = aom_img_alloc(nullptr, AOM_IMG_FMT_I420, c.width, c.height, 32);
            if (!c.aomImage) throw std::bad_alloc();
            c.aomImage->cp = AOM_CICP_CP_BT_601; c.aomImage->tc = AOM_CICP_TC_BT_601;
            c.aomImage->mc = AOM_CICP_MC_BT_601; c.aomImage->range = AOM_CR_STUDIO_RANGE;
        } else {
            aom_codec_dec_cfg_t cfg{}; cfg.threads = threads; cfg.w = c.width; cfg.h = c.height; cfg.allow_lowbitdepth = 1;
            c.Check(aom_codec_dec_init(&c.aom, aom_codec_av1_dx(), &cfg, 0)); c.initialized = true;
        }
    } else {
        auto* iface = c.id == 3 ? vpx_codec_vp8_cx() : vpx_codec_vp9_cx();
        if (c.encode) {
            vpx_codec_enc_cfg_t cfg{};
            if (vpx_codec_enc_config_default(iface, &cfg, 0) != VPX_CODEC_OK)
                throw std::runtime_error("VPx default configuration failed");
            cfg.g_w = c.width; cfg.g_h = c.height; cfg.g_timebase = {1, fps};
            cfg.g_threads = threads; cfg.g_lag_in_frames = 0; cfg.g_error_resilient = VPX_ERROR_RESILIENT_DEFAULT;
            cfg.rc_end_usage = VPX_CBR; cfg.rc_target_bitrate = (bitrate + 999) / 1000;
            cfg.rc_buf_sz = 100; cfg.rc_buf_initial_sz = 50; cfg.rc_buf_optimal_sz = 50;
            cfg.rc_dropframe_thresh = 0; cfg.kf_mode = VPX_KF_AUTO; cfg.kf_min_dist = cfg.kf_max_dist = gop;
            c.Check(vpx_codec_enc_init(&c.vpx, iface, &cfg, 0)); c.initialized = true;
            c.Check(vpx_codec_control(&c.vpx, VP8E_SET_CPUUSED, 8));
            if (c.id == 4) {
                c.Check(vpx_codec_control(&c.vpx, VP9E_SET_ROW_MT, 1));
                c.Check(vpx_codec_control(&c.vpx, VP9E_SET_COLOR_SPACE, VPX_CS_BT_601));
                c.Check(vpx_codec_control(&c.vpx, VP9E_SET_COLOR_RANGE, VPX_CR_STUDIO_RANGE));
            }
            c.vpxImage = vpx_img_alloc(nullptr, VPX_IMG_FMT_I420, c.width, c.height, 32);
            if (!c.vpxImage) throw std::bad_alloc();
            c.vpxImage->cs = VPX_CS_BT_601; c.vpxImage->range = VPX_CR_STUDIO_RANGE;
        } else {
            vpx_codec_dec_cfg_t cfg{}; cfg.threads = threads; cfg.w = c.width; cfg.h = c.height;
            c.Check(vpx_codec_dec_init(&c.vpx, c.id == 3 ? vpx_codec_vp8_dx() : vpx_codec_vp9_dx(), &cfg, 0)); c.initialized = true;
        }
    }
}
}

API int drf_abi() { return 1; }
API const char* drf_versions() {
    static const std::string versions = std::string("libaom ") + aom_codec_version_str() + "; libvpx " + vpx_codec_version_str();
    return versions.c_str();
}
API void* drf_create(int codec, int encode, int width, int height, int fps, int bitrate, int threads, int gop, char* error, int errorSize) {
    try {
        if (codec < 3 || codec > 5 || width < 16 || height < 16 || width > 3840 || height > 2160 ||
            width % 2 || height % 2 || fps < 1 || fps > 60 || bitrate < 100000 || bitrate > 800000000 || threads < 1 || threads > 64 || gop < 1 || gop > 600)
            throw std::runtime_error("Invalid codec configuration");
        auto c = std::make_unique<Codec>(codec, width, height, encode != 0);
        Initialize(*c, fps, bitrate, threads, gop); return c.release();
    } catch (const std::exception& e) { if (error && errorSize > 0) std::snprintf(error, errorSize, "%s", e.what()); return nullptr; }
}
API void drf_destroy(Codec* c) { delete c; }
API const char* drf_error(Codec* c) { return c->error.c_str(); }
API int drf_process(Codec* c, const uint8_t* data, int length, int64_t pts, const uint8_t** output, int* outputLength, int* key) {
    *output = nullptr; *outputLength = 0; *key = 0;
    try {
        c->output.clear();
        if (!data || length < 1) throw std::runtime_error("Empty frame");
        if (c->encode) {
            if (static_cast<size_t>(length) != static_cast<size_t>(c->width) * c->height * 4) throw std::runtime_error("Matching BGRA input required");
            if (c->id == 5) {
                ToI420(data, c->width, c->height, c->aomImage->planes, c->aomImage->stride);
                c->Check(aom_codec_encode(&c->aom, c->aomImage, pts, 1, 0));
                aom_codec_iter_t iter = nullptr;
                while (const auto* packet = aom_codec_get_cx_data(&c->aom, &iter)) if (packet->kind == AOM_CODEC_CX_FRAME_PKT) {
                    if (!c->output.empty() || packet->data.frame.sz > MaxPacket) throw std::runtime_error("Expected one bounded AV1 frame");
                    auto* bytes = static_cast<const uint8_t*>(packet->data.frame.buf);
                    c->output.assign(bytes, bytes + packet->data.frame.sz); *key = (packet->data.frame.flags & AOM_FRAME_IS_KEY) != 0;
                }
            } else {
                ToI420(data, c->width, c->height, c->vpxImage->planes, c->vpxImage->stride);
                c->Check(vpx_codec_encode(&c->vpx, c->vpxImage, pts, 1, 0, VPX_DL_REALTIME));
                vpx_codec_iter_t iter = nullptr;
                while (const auto* packet = vpx_codec_get_cx_data(&c->vpx, &iter)) if (packet->kind == VPX_CODEC_CX_FRAME_PKT) {
                    if (!c->output.empty() || packet->data.frame.sz > MaxPacket) throw std::runtime_error("Expected one bounded VPx frame");
                    auto* bytes = static_cast<const uint8_t*>(packet->data.frame.buf);
                    c->output.assign(bytes, bytes + packet->data.frame.sz); *key = (packet->data.frame.flags & VPX_FRAME_IS_KEY) != 0;
                }
            }
            if (c->output.empty()) throw std::runtime_error("Realtime encoder did not return a frame");
        } else {
            if (static_cast<size_t>(length) > MaxPacket) throw std::runtime_error("Packet exceeds 8 MiB");
            if (c->id == 5) {
                c->Check(aom_codec_decode(&c->aom, data, length, nullptr)); aom_codec_iter_t iter = nullptr;
                while (auto* image = aom_codec_get_frame(&c->aom, &iter)) {
                    if (!c->output.empty() || image->fmt != AOM_IMG_FMT_I420) throw std::runtime_error("Expected one 8-bit I420 AV1 frame");
                    ToBgra(*c, image->d_w, image->d_h, image->planes, image->stride);
                }
            } else {
                c->Check(vpx_codec_decode(&c->vpx, data, length, nullptr, 0)); vpx_codec_iter_t iter = nullptr;
                while (auto* image = vpx_codec_get_frame(&c->vpx, &iter)) {
                    if (!c->output.empty() || image->fmt != VPX_IMG_FMT_I420) throw std::runtime_error("Expected one 8-bit I420 VPx frame");
                    ToBgra(*c, image->d_w, image->d_h, image->planes, image->stride);
                }
            }
        }
        if (c->output.empty()) return 0;
        *output = c->output.data(); *outputLength = static_cast<int>(c->output.size()); return 1;
    } catch (const std::exception& e) { c->error = e.what(); return -1; }
}
