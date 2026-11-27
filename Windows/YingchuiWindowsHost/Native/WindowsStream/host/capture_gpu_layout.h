#pragma once
#include "../src/common.h"
#include <dxgi1_2.h>

struct CaptureGpuOutput {
    ComPtr<IDXGIOutput1> output;
    DXGI_OUTPUT_DESC description{};
};
bool ResolveGpuLayout(const std::wstring& devices, ComPtr<IDXGIAdapter1>& adapter,
    std::vector<CaptureGpuOutput>& outputs, RECT& bounds);
