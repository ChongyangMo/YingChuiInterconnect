# 本地适配

`source-manifest.json` 记录最初从 WindowsStream 复制时的哈希。原 WindowsStream 工程未修改。

以下快照文件为鹰锤互联的多显示屏采集增加了目标设备参数：

- `host/config.h`
- `host/capture.h`、`host/capture.cpp`
- `host/capture_gpu.h`、`host/capture_gpu.cpp`
- `host/stream.cpp`

DXGI 根据设备名选择显示屏及其显卡；GDI 兼容路径使用该显示屏的 DC。未指定设备时沿用主屏行为。捕获过程不安装驱动、不改显示拓扑或分辨率。

多屏总览扩展：`capture_gpu_layout.h/cpp` 根据真实设备名解析同一显卡上的输出及屏幕边界。`GpuCapture` 为各输出创建桌面复制器，在同一 D3D11 纹理中按真实位置复制各屏，仅对桌面变化提交合成画面。未选择的虚拟屏不进入物理屏总览。当前不支持跨显卡或旋转屏的总览，明确失败而不捕获错误目标。
