// SPDX-License-Identifier: MIT
// Copyright (c) 2026 molpheus
// Linking with libobs adds GPL obligations when redistributing the combined work.
#include <obs-module.h>
#include <util/platform.h>
#include <windows.h>
#include <atomic>
#include <cstdint>
#include <cstring>
#include <string>
#include <thread>
#include <vector>

OBS_DECLARE_MODULE()
MODULE_EXPORT const char *obs_module_description(void) { return "Dragonet network video receiver"; }

namespace {
std::wstring wide(const char *s)
{
    int n = MultiByteToWideChar(CP_UTF8, MB_ERR_INVALID_CHARS, s, -1, nullptr, 0);
    if (n <= 0) return {};
    std::wstring result(n, L'\0');
    MultiByteToWideChar(CP_UTF8, MB_ERR_INVALID_CHARS, s, -1, result.data(), n);
    result.pop_back();
    return result;
}
// Windows CommandLineToArgvW quoting, including trailing slashes.
std::wstring quote(const std::wstring &s)
{
    std::wstring out = L"\"";
    size_t slashes = 0;
    for (wchar_t c : s) {
        if (c == L'\\') { ++slashes; continue; }
        out.append(slashes * (c == L'"' ? 2 : 1), L'\\');
        slashes = 0;
        if (c == L'"') out += L'\\';
        out += c;
    }
    out.append(slashes * 2, L'\\');
    return out + L'"';
}
bool read_exact(HANDLE pipe, void *buffer, DWORD size)
{
    auto *p = static_cast<uint8_t *>(buffer);
    while (size) {
        DWORD got = 0;
        if (!ReadFile(pipe, p, size, &got, nullptr) || !got) return false;
        p += got;
        size -= got;
    }
    return true;
}
struct Source {
    obs_source_t *source;
    HANDLE job = nullptr, process = nullptr, pipe = nullptr;
    std::thread worker;
    std::atomic<bool> stopping{false};
    explicit Source(obs_source_t *s) : source(s) {}
    void stop()
    {
        stopping = true;
        // Killing the isolated worker closes the writer and releases a blocked ReadFile.
        if (job) TerminateJobObject(job, 0);
        if (process) { WaitForSingleObject(process, INFINITE); CloseHandle(process); process = nullptr; }
        if (worker.joinable()) worker.join();
        if (pipe) { CloseHandle(pipe); pipe = nullptr; }
        if (job) { CloseHandle(job); job = nullptr; }
        obs_source_output_video(source, nullptr);
    }
    ~Source() { stop(); }
    void read()
    {
        struct Header { char magic[4]; uint32_t kind, size, a, b, reserved; uint64_t timestamp; } header;
        static_assert(sizeof(Header) == 32);
        std::vector<uint8_t> pixels;
        while (!stopping && read_exact(pipe, &header, sizeof(header))) {
            if (memcmp(header.magic, "DOA2", 4) || header.reserved || header.timestamp > UINT64_MAX / 1000) {
                blog(LOG_ERROR, "[Dragonet] Unsupported bridge protocol; update DLL and receiver together");
                break;
            }
            uint32_t a = header.a, b = header.b, size = header.size;
            speaker_layout speakers = SPEAKERS_UNKNOWN;
            if (header.kind == 1) {
                if (a < 16 || a > 3840 || b < 16 || b > 2160 || (a & 1) || (b & 1) || size != a * b * 4) break;
            } else if (header.kind == 2) {
                switch (a) {
                case 1: speakers = SPEAKERS_MONO; break;
                case 2: speakers = SPEAKERS_STEREO; break;
                case 3: speakers = SPEAKERS_2POINT1; break;
                case 4: speakers = SPEAKERS_4POINT0; break;
                case 5: speakers = SPEAKERS_4POINT1; break;
                case 6: speakers = SPEAKERS_5POINT1; break;
                case 8: speakers = SPEAKERS_7POINT1; break;
                default: break;
                }
                if (speakers == SPEAKERS_UNKNOWN || !b || b > 48000 || size != a * b * 4) break;
            } else break;
            pixels.resize(size);
            if (!read_exact(pipe, pixels.data(), size) || stopping) break;
            if (header.kind == 2) {
                obs_source_audio audio{};
                audio.data[0] = pixels.data();
                audio.frames = b;
                audio.speakers = speakers;
                audio.samples_per_sec = 48000;
                audio.format = AUDIO_FORMAT_FLOAT;
                audio.timestamp = header.timestamp * 1000;
                obs_source_output_audio(source, &audio);
                continue;
            }
            obs_source_frame frame = {};
            frame.data[0] = pixels.data();
            frame.linesize[0] = a * 4;
            frame.width = a; frame.height = b;
            frame.format = VIDEO_FORMAT_BGRA;
            frame.timestamp = header.timestamp * 1000;
            frame.full_range = true;
            obs_source_output_video(source, &frame);
        }
        if (!stopping) blog(LOG_ERROR, "[Dragonet] Receiver stopped. Check settings and bridge.log; reopen source properties to restart.");
        obs_source_output_video(source, nullptr);
    }
    void start(obs_data_t *settings)
    {
        stop();
        auto exe = wide(obs_data_get_string(settings, "bridge"));
        auto config = wide(obs_data_get_string(settings, "settings"));
        if (exe.empty() || config.empty()) return;
        SECURITY_ATTRIBUTES sa{sizeof(sa), nullptr, TRUE};
        HANDLE writer = nullptr;
        if (!CreatePipe(&pipe, &writer, &sa, 0)) return;
        SetHandleInformation(pipe, HANDLE_FLAG_INHERIT, 0);
        // stderr is a separate log next to the user-selected settings file.
        auto logPath = config + L".bridge.log";
        HANDLE log = CreateFileW(logPath.c_str(), FILE_APPEND_DATA, FILE_SHARE_READ | FILE_SHARE_WRITE,
                                 &sa, OPEN_ALWAYS, FILE_ATTRIBUTE_NORMAL, nullptr);
        if (log == INVALID_HANDLE_VALUE) {
            CloseHandle(writer);
            blog(LOG_ERROR, "[Dragonet] Cannot open bridge log beside settings file");
            return;
        }
        STARTUPINFOEXW si{};
        si.StartupInfo.cb = sizeof(si);
        si.StartupInfo.dwFlags = STARTF_USESTDHANDLES;
        si.StartupInfo.hStdOutput = writer;
        si.StartupInfo.hStdError = log;
        SIZE_T bytes = 0;
        InitializeProcThreadAttributeList(nullptr, 1, 0, &bytes);
        std::vector<uint8_t> attributes(bytes);
        si.lpAttributeList = reinterpret_cast<LPPROC_THREAD_ATTRIBUTE_LIST>(attributes.data());
        bool initialized = InitializeProcThreadAttributeList(si.lpAttributeList, 1, 0, &bytes) != FALSE;
        HANDLE handles[]{writer, log};
        bool configured = initialized && UpdateProcThreadAttribute(si.lpAttributeList, 0,
            PROC_THREAD_ATTRIBUTE_HANDLE_LIST, handles, sizeof(handles), nullptr, nullptr);
        job = CreateJobObjectW(nullptr, nullptr);
        JOBOBJECT_EXTENDED_LIMIT_INFORMATION limits{};
        limits.BasicLimitInformation.LimitFlags = JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE;
        bool jobReady = job && SetInformationJobObject(job, JobObjectExtendedLimitInformation, &limits, sizeof(limits));
        PROCESS_INFORMATION pi{};
        auto command = quote(exe) + L" " + quote(config);
        bool created = configured && jobReady && CreateProcessW(exe.c_str(), command.data(), nullptr, nullptr, TRUE,
            CREATE_NO_WINDOW | CREATE_SUSPENDED | EXTENDED_STARTUPINFO_PRESENT, nullptr, nullptr, &si.StartupInfo, &pi);
        if (initialized) DeleteProcThreadAttributeList(si.lpAttributeList);
        CloseHandle(writer); CloseHandle(log);
        if (!created) { blog(LOG_ERROR, "[Dragonet] Cannot launch receiver (%lu)", GetLastError()); return; }
        if (!AssignProcessToJobObject(job, pi.hProcess)) {
            TerminateProcess(pi.hProcess, 1); WaitForSingleObject(pi.hProcess, INFINITE);
            CloseHandle(pi.hThread); CloseHandle(pi.hProcess);
            blog(LOG_ERROR, "[Dragonet] Cannot isolate receiver process"); return;
        }
        process = pi.hProcess;
        if (ResumeThread(pi.hThread) == static_cast<DWORD>(-1)) {
            CloseHandle(pi.hThread); stop(); return;
        }
        CloseHandle(pi.hThread);
        stopping = false;
        worker = std::thread([this] { read(); });
    }
};
const char *name(void *) { return "Dragonet 映像・音声受信"; }
void update(void *data, obs_data_t *settings) { static_cast<Source *>(data)->start(settings); }
void *create(obs_data_t *settings, obs_source_t *source)
{
    auto *s = new Source(source);
    s->start(settings);
    return s;
}
void destroy(void *data) { delete static_cast<Source *>(data); }
obs_properties_t *properties(void *)
{
    auto *p = obs_properties_create();
    obs_properties_add_path(p, "bridge", "Dragonet.ObsBridge.exe", OBS_PATH_FILE, "Executable (*.exe)", nullptr);
    obs_properties_add_path(p, "settings", "映像・音声 / RTMP受信設定 JSON", OBS_PATH_FILE, "JSON (*.json)", nullptr);
    return p;
}
void defaults(obs_data_t *settings)
{
    char *exe = obs_module_file("bridge/Dragonet.ObsBridge.exe");
    if (exe) { obs_data_set_default_string(settings, "bridge", exe); bfree(exe); }
}
}
bool obs_module_load(void)
{
    obs_source_info info{};
    info.id = "dragonet_video_receiver";
    info.type = OBS_SOURCE_TYPE_INPUT;
    info.output_flags = OBS_SOURCE_ASYNC_VIDEO | OBS_SOURCE_AUDIO;
    info.get_name = name; info.create = create; info.destroy = destroy;
    info.update = update; info.get_properties = properties; info.get_defaults = defaults;
    obs_register_source(&info);
    return true;
}
