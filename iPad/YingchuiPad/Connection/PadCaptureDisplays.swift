import Foundation
import YingchuiProtocol

enum PadCaptureDisplayChoice {
    static let automaticID = "fit-ipad"
}

extension PadConnectionModel {
    @MainActor
    func selectCaptureDisplay(_ id: String) {
        let automatic = id == PadCaptureDisplayChoice.automaticID && supportsAutomaticDesktopFit
        guard isPaired, automatic || captureDisplays.contains(where: { $0.id == id }),
              selectedCaptureDisplayID != id else { return }
        selectedCaptureDisplayID = id
        captureDisplaySelection.set(id)
        if automatic {
            selectedDesktopResolution = nil
            PadDesktopResolutionPreference.save(nil)
            selectedQuality = .native
            resolutionOptions = StreamQualityPreset.resolutionOptions(viewport: viewport)
        }
        let title = automatic ? "自动适配 iPad" : (captureDisplays.first { $0.id == id }?.title ?? id)
        eventLog.record("正在切换显示器：\(title)")
        if isStreaming {
            scheduleStreamReconfiguration(quality: automatic ? .native : activeQuality,
                status: "正在切换显示器", force: true)
        }
    }

    @MainActor
    func acceptCaptureDisplays(_ displays: [RemoteCaptureDisplay], confirmedID: String?, selectConfirmed: Bool = false) {
        guard displays.count <= 32, displays.allSatisfy(\.isValid),
              Set(displays.map(\.id)).count == displays.count else {
            eventLog.record("主机返回的显示器列表无效")
            streamStatusText = "显示器列表无效，请重新连接电脑"
            return
        }
        captureDisplays = displays
        activeCaptureDisplayID = confirmedID
        func valid(_ id: String?) -> String? {
            guard let id else { return nil }
            return displays.contains { $0.id == id }
                || (supportsAutomaticDesktopFit && id == PadCaptureDisplayChoice.automaticID) ? id : nil
        }
        let previous = valid(captureDisplaySelection.value)
        let confirmed = valid(confirmedID)
        let selection = (selectConfirmed ? confirmed : previous)
            ?? (selectConfirmed ? previous : confirmed)
            ?? displays.first { $0.isPrimary }?.id ?? displays.first?.id
        selectedCaptureDisplayID = selection
        captureDisplaySelection.set(selection)
    }
}
