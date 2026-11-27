#include "capture_gpu_layout.h"

bool ResolveGpuLayout(const std::wstring& devices, ComPtr<IDXGIAdapter1>& selectedAdapter,
    std::vector<CaptureGpuOutput>& outputs, RECT& bounds) {
    std::vector<std::wstring> names;
    if (!devices.empty()) {
        size_t start = 0;
        do {
            const auto end = devices.find(L'|', start);
            names.push_back(devices.substr(start, end == std::wstring::npos ? end : end - start));
            if (end == std::wstring::npos) break;
            start = end + 1;
        } while (start < devices.size());
    }
    ComPtr<IDXGIFactory1> factory;
    if (FAILED(CreateDXGIFactory1(IID_PPV_ARGS(&factory)))) return false;
    const auto primary = MonitorFromPoint(POINT{}, MONITOR_DEFAULTTOPRIMARY);
    UINT selectedIndex = UINT_MAX;
    for (UINT adapterIndex = 0;; ++adapterIndex) {
        ComPtr<IDXGIAdapter1> adapter;
        if (factory->EnumAdapters1(adapterIndex, &adapter) == DXGI_ERROR_NOT_FOUND) break;
        if (!adapter) break;
        for (UINT outputIndex = 0;; ++outputIndex) {
            ComPtr<IDXGIOutput> output;
            if (adapter->EnumOutputs(outputIndex, &output) == DXGI_ERROR_NOT_FOUND) break;
            CaptureGpuOutput source;
            if (!output || FAILED(output->GetDesc(&source.description))) break;
            const auto& description = source.description;
            const bool requested = names.empty() ? description.Monitor == primary :
                std::find(names.begin(), names.end(), description.DeviceName) != names.end();
            if (!description.AttachedToDesktop || !requested) continue;
            if (description.Rotation != DXGI_MODE_ROTATION_IDENTITY ||
                (selectedIndex != UINT_MAX && selectedIndex != adapterIndex)) return false;
            if (FAILED(output.As(&source.output))) return false;
            selectedAdapter = adapter; selectedIndex = adapterIndex;
            if (outputs.empty()) bounds = description.DesktopCoordinates;
            else {
                bounds.left = std::min(bounds.left, description.DesktopCoordinates.left);
                bounds.top = std::min(bounds.top, description.DesktopCoordinates.top);
                bounds.right = std::max(bounds.right, description.DesktopCoordinates.right);
                bounds.bottom = std::max(bounds.bottom, description.DesktopCoordinates.bottom);
            }
            outputs.push_back(std::move(source));
        }
    }
    return !outputs.empty() && outputs.size() == (names.empty() ? 1 : names.size()) &&
        bounds.right - bounds.left <= 16384 && bounds.bottom - bounds.top <= 16384;
}
