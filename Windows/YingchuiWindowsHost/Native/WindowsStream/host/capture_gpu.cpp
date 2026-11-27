#include "capture_gpu.h"
#include "capture_diag.h"
#include "capture_gpu_layout.h"
#include <dxgi1_5.h>

bool GpuCapture::Initialize(bool log, const std::wstring& display) {
    ComPtr<IDXGIAdapter1> selectedAdapter;
    std::vector<CaptureGpuOutput> outputs;
    if (!ResolveGpuLayout(display, selectedAdapter, outputs, bounds_)) {
        if (log) LogLine("目标显示屏无法在同一显卡上进行 GPU 采集");
        return false;
    }
    D3D_FEATURE_LEVEL levels[] = {D3D_FEATURE_LEVEL_11_1, D3D_FEATURE_LEVEL_11_0};
    HRESULT result = D3D11CreateDevice(selectedAdapter.Get(), D3D_DRIVER_TYPE_UNKNOWN, nullptr,
        D3D11_CREATE_DEVICE_BGRA_SUPPORT | D3D11_CREATE_DEVICE_VIDEO_SUPPORT,
        levels, 2, D3D11_SDK_VERSION, &device_, nullptr, &context_);
    if (FAILED(result)) {
        if (log) LogLine("创建采集显卡设备失败：0x%08X", static_cast<unsigned>(result));
        return false;
    }
    ComPtr<ID3D10Multithread> multithread;
    if (SUCCEEDED(device_.As(&multithread))) multithread->SetMultithreadProtected(TRUE);
    for (const auto& output : outputs) {
        Screen screen;
        screen.bounds = output.description.DesktopCoordinates;
        result = output.output->DuplicateOutput(device_.Get(), &screen.duplication);
        if (FAILED(result)) {
            ComPtr<IDXGIOutput5> output5;
            const DXGI_FORMAT formats[] = {DXGI_FORMAT_B8G8R8A8_UNORM};
            const HRESULT second = SUCCEEDED(output.output.As(&output5))
                ? output5->DuplicateOutput1(device_.Get(), 0, 1, formats, &screen.duplication) : E_NOINTERFACE;
            if (FAILED(second)) {
                if (log) {
                    LogLine("启动桌面复制失败：0x%08X，备用接口：0x%08X", static_cast<unsigned>(result), static_cast<unsigned>(second));
                    if (result == E_ACCESSDENIED) LogDuplicationDenied();
                }
                return false;
            }
        }
        DXGI_OUTDUPL_DESC description{};
        screen.duplication->GetDesc(&description);
        if (description.ModeDesc.Width != static_cast<UINT>(screen.bounds.right - screen.bounds.left) ||
            description.ModeDesc.Height != static_cast<UINT>(screen.bounds.bottom - screen.bounds.top)) return false;
        DEVMODEW mode{}; mode.dmSize = sizeof mode;
        if (EnumDisplaySettingsW(output.description.DeviceName, ENUM_CURRENT_SETTINGS, &mode) && mode.dmDisplayFrequency > 1)
            refreshHz_ = refreshHz_ ? std::min(refreshHz_, static_cast<int>(mode.dmDisplayFrequency)) : static_cast<int>(mode.dmDisplayFrequency);
        screens_.push_back(std::move(screen));
    }
    width_ = bounds_.right - bounds_.left; height_ = bounds_.bottom - bounds_.top;
    DXGI_ADAPTER_DESC1 adapterDescription{};
    selectedAdapter->GetDesc1(&adapterDescription);
    adapterName_ = adapterDescription.Description;
    D3D11_TEXTURE2D_DESC image{};
    image.Width = width_; image.Height = height_;
    image.MipLevels = image.ArraySize = 1;
    image.Format = DXGI_FORMAT_B8G8R8A8_UNORM;
    image.SampleDesc.Count = 1; image.Usage = D3D11_USAGE_DEFAULT;
    image.BindFlags = D3D11_BIND_SHADER_RESOURCE | D3D11_BIND_RENDER_TARGET;
    if (FAILED(device_->CreateTexture2D(&image, nullptr, &image_))) return false;
    ComPtr<ID3D11RenderTargetView> target;
    if (FAILED(device_->CreateRenderTargetView(image_.Get(), nullptr, &target))) return false;
    const float background[] = {0, 0, 0, 1};
    context_->ClearRenderTargetView(target.Get(), background);
    if (log) LogLine("GPU 显示采集：%s，%zu 块屏，桌面 %dx%d，刷新上限 %d Hz", WideToUtf8(adapterName_).c_str(), screens_.size(), width_, height_, refreshHz_);
    return true;
}

CaptureResult GpuCapture::Read(uint64_t& timestamp) {
    bool updated = false;
    for (auto& screen : screens_) {
        DXGI_OUTDUPL_FRAME_INFO info{};
        ComPtr<IDXGIResource> resource;
        const HRESULT result = screen.duplication->AcquireNextFrame(0, &info, &resource);
        if (result == DXGI_ERROR_WAIT_TIMEOUT) continue;
        if (FAILED(result)) { LogLine("GPU 采集失效，需要重连：0x%08X", static_cast<unsigned>(result)); return CaptureResult::Failed; }
        ComPtr<ID3D11Texture2D> frame;
        bool valid = resource && SUCCEEDED(resource.As(&frame));
        if (valid && (info.LastPresentTime.QuadPart != 0 || !screen.haveFrame)) {
            context_->CopySubresourceRegion(image_.Get(), 0,
                screen.bounds.left - bounds_.left, screen.bounds.top - bounds_.top, 0, frame.Get(), 0, nullptr);
            LARGE_INTEGER frequency{}; QueryPerformanceFrequency(&frequency);
            const auto ticks = info.LastPresentTime.QuadPart;
            const auto captured = ticks > 0 ? static_cast<uint64_t>(ticks / frequency.QuadPart * 1000000 +
                ticks % frequency.QuadPart * 1000000 / frequency.QuadPart) : NowMicros();
            timestamp = std::max(timestamp, captured);
            screen.haveFrame = true; updated = true;
        }
        const HRESULT released = screen.duplication->ReleaseFrame();
        if (!valid || FAILED(released)) return CaptureResult::Failed;
    }
    haveFrame_ = std::all_of(screens_.begin(), screens_.end(), [](const Screen& screen) { return screen.haveFrame; });
    return updated && haveFrame_ ? CaptureResult::Frame : CaptureResult::Idle;
}
