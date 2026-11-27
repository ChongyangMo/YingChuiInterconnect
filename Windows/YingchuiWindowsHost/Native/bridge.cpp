#include "WindowsStream/host/stream.h"
#include <cstdarg>
#include <cstdio>
#include <memory>

using FrameCallback = int(__cdecl*)(const uint8_t*, int, uint64_t, int);
using ConfigCallback = void(__cdecl*)(int, int, int, const char*);
using LogCallback = void(__cdecl*)(const char*);
static thread_local LogCallback currentLog = nullptr;

uint64_t NowMicros() {
    LARGE_INTEGER counter{}, frequency{};
    QueryPerformanceCounter(&counter); QueryPerformanceFrequency(&frequency);
    return static_cast<uint64_t>(counter.QuadPart / frequency.QuadPart) * 1000000
        + static_cast<uint64_t>((counter.QuadPart % frequency.QuadPart) * 1000000 / frequency.QuadPart);
}
void LogLine(const char* format, ...) {
    char message[2048]{};
    va_list arguments;
    va_start(arguments, format);
    vsnprintf_s(message, sizeof(message), _TRUNCATE, format, arguments);
    va_end(arguments);
    if (currentLog) currentLog(message);
}
std::string WideToUtf8(const std::wstring& text) {
    const int size = WideCharToMultiByte(CP_UTF8, 0, text.data(), static_cast<int>(text.size()), nullptr, 0, nullptr, nullptr);
    std::string result(size, '\0');
    if (size) WideCharToMultiByte(CP_UTF8, 0, text.data(), static_cast<int>(text.size()), result.data(), size, nullptr, nullptr);
    return result;
}
struct CaptureSession { std::atomic_bool stop{false}, keyframe{true}; };
extern "C" __declspec(dllexport) void* __cdecl yc_capture_create() { return new CaptureSession; }
extern "C" __declspec(dllexport) void __cdecl yc_capture_stop(CaptureSession* state) { state->stop = true; }
extern "C" __declspec(dllexport) void __cdecl yc_capture_keyframe(CaptureSession* state) { state->keyframe = true; }
extern "C" __declspec(dllexport) void __cdecl yc_capture_destroy(CaptureSession* state) { delete state; }

extern "C" __declspec(dllexport) int __cdecl yc_capture_run(CaptureSession* state,
    int width, int height, int fps, int bitrate, int captureMode, int encoderMode,
    const wchar_t* display, ConfigCallback configured, FrameCallback output, LogCallback log) {
    currentLog = log;
    const HRESULT apartment = CoInitializeEx(nullptr, COINIT_MULTITHREADED);
    if (FAILED(apartment)) { LogLine("初始化视频线程失败：0x%08X", static_cast<unsigned>(apartment)); return 1; }
    if (FAILED(MFStartup(MF_VERSION))) { CoUninitialize(); LogLine("启动系统视频框架失败"); return 2; }
    int result = 0;
    try {
        // 编码器与采集器都在当前线程创建、调用及销毁，避免跨线程释放 GPU 资源。
        FrameStream stream;
        HostConfig config;
        config.nativeResolution = false;
        config.maxWidth = width; config.maxHeight = height;
        config.display = display ? display : L"";
        config.fps = fps; config.bitrateMbps = std::max(1, bitrate / 1000000);
        config.capture = captureMode == 1 ? L"dxgi" : captureMode == 2 ? L"gdi" : L"auto";
        config.encoder = encoderMode == 1 ? L"hardware" : encoderMode == 2 ? L"software" : L"auto";
        if (!stream.Initialize(config)) { LogLine("桌面采集或编码初始化失败"); result = 3; }
        else {
            const auto description = stream.Description();
            configured(stream.Width(), stream.Height(), stream.Fps(), description.c_str());
            SetThreadExecutionState(ES_CONTINUOUS | ES_SYSTEM_REQUIRED | ES_DISPLAY_REQUIRED);
            stream.Start();
            StreamPacer pacer;
            uint64_t next = NowMicros(), lastOutput = next;
            const uint64_t interval = 1000000 / stream.Fps();
            const VideoEncoder::Sink sink = [&](const uint8_t* data, size_t bytes, uint64_t captured, bool keyframe) {
                lastOutput = NowMicros();
                return !state->stop && output(data, static_cast<int>(bytes), captured, keyframe ? 1 : 0) != 0;
            };
            while (!state->stop) {
                if (!stream.Pump(sink)) { result = 4; break; }
                const auto now = NowMicros();
                if (now >= next) {
                    // 保持一个待编码画面，拥堵时在采集前暂缓，避免堆积已过时的帧。
                    if (stream.Pending() < 1) {
                        bool submitted = false;
                        if (!stream.Capture(state->keyframe.exchange(false), submitted, sink)) { result = 5; break; }
                    }
                    next += interval;
                    if (now > next + interval) next = now + interval;
                }
                if (stream.Pending() && now > lastOutput + 3000000) { LogLine("编码器三秒没有输出，停止本次画面会话"); result = 6; break; }
                pacer.Wait(std::min<uint64_t>(1000, next > now ? next - now : 1));
            }
        }
    } catch (const std::exception& error) { LogLine("视频线程异常：%s", error.what()); result = 7; }
    catch (...) { LogLine("视频线程发生未知异常"); result = 8; }
    SetThreadExecutionState(ES_CONTINUOUS);
    MFShutdown(); CoUninitialize(); currentLog = nullptr;
    return result;
}
