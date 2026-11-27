import Foundation
import YingchuiProtocol

enum PadDesktopResolutionPreference {
    static let widthKey = "YingchuiWindowsDesktopWidth"
    static let heightKey = "YingchuiWindowsDesktopHeight"
    static func valid(_ size: StreamDimensions) -> Bool {
        (320...VideoOutputSizingPolicy.maximumSide).contains(size.width)
            && (320...VideoOutputSizingPolicy.maximumSide).contains(size.height)
            && size.width.isMultiple(of: 2) && size.height.isMultiple(of: 2)
            && size.width * size.height <= VideoOutputSizingPolicy.maximumPixelCount
    }
    static func load() -> StreamDimensions? {
        let size = StreamDimensions(width: UserDefaults.standard.integer(forKey: widthKey),
                                    height: UserDefaults.standard.integer(forKey: heightKey))
        return valid(size) ? size : nil
    }
    static func save(_ size: StreamDimensions?) {
        UserDefaults.standard.set(size?.width, forKey: widthKey)
        UserDefaults.standard.set(size?.height, forKey: heightKey)
    }
}

extension PadConnectionModel {
    @MainActor var desktopResolutionViewport: StreamDimensions {
        supportsDesktopResolution ? (selectedDesktopResolution ?? viewport) : viewport
    }
    @MainActor func selectDesktopResolution(_ size: StreamDimensions?) -> String? {
        guard supportsDesktopResolution else { return "当前主机不支持设置桌面分辨率" }
        if let size {
            guard PadDesktopResolutionPreference.valid(size) else {
                return "宽高须为 320 至 3840 的偶数，总像素不超过 3840×2160"
            }
            do {
                _ = try VideoStreamNegotiation.select(dimensions: size, frameRate: 60, bitRate: 30_000_000,
                    capabilities: videoDecodeCapabilities.value, hardwareHEVC: false)
            } catch { return error.localizedDescription }
        }
        selectedDesktopResolution = size
        PadDesktopResolutionPreference.save(size)
        selectedQuality = .native
        resolutionOptions = StreamQualityPreset.resolutionOptions(viewport: desktopResolutionViewport)
        eventLog.record(size.map { "已选择桌面分辨率：\($0.width)×\($0.height)" } ?? "已选择自动适配 iPad")
        if isStreaming { scheduleStreamReconfiguration(quality: .native, status: "正在调整桌面分辨率", force: true) }
        return nil
    }
}
