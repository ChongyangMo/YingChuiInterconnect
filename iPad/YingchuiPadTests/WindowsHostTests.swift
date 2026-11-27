import CoreGraphics
import XCTest
import UIKit
import YingchuiProtocol
@testable import YingchuiPad

@MainActor
final class WindowsHostTests: XCTestCase {
    func testLegacyMacRetainsFeaturesAndWindowsOnlyEnablesAdvertisedFeatures() {
        let legacy = RemoteHostCapabilities()
        XCTAssertEqual(legacy.platform, .mac)
        XCTAssertTrue(legacy.audio && legacy.displayModes && legacy.stageManager)
        let windows = RemoteHostCapabilities(platform: "windows", audio: false, displayModes: false)
        XCTAssertEqual(windows.platform, .windows)
        XCTAssertFalse(windows.audio || windows.displayModes || windows.stageManager)
    }

    func testWindowsEdgeTapAndSwipeRemainOrdinaryClickAndScroll() {
        let interaction = DirectTouchInteraction()
        interaction.size = CGSize(width: 1112, height: 834)
        interaction.aspectRatio = 4.0 / 3
        interaction.allowsLeftEdgeReveal = false
        var events: [RemoteTouchInput] = []
        interaction.onSend = { events.append($0) }
        let pan = DirectTouchFingerPan(interaction: interaction)
        pan.tap(at: CGPoint(x: 3, y: 417), isFinger: true, braking: false)
        XCTAssertEqual(events.map(\.phase), [.tap])
        pan.begin(at: CGPoint(x: 3, y: 417), translation: CGPoint(x: 30, y: 0))
        pan.end(translation: CGPoint(x: 30, y: 0), velocity: .zero, allowsMomentum: false)
        XCTAssertFalse(events.contains { $0.phase == .hover })
        XCTAssertTrue(events.dropFirst().allSatisfy { $0.phase == .scroll })
        XCTAssertEqual(events.reduce(0) { $0 + ($1.deltaX ?? 0) }, 45)
    }

    func testWindowsCapabilitiesRoundTripWithoutChangingProtocolVersion() throws {
        let message = WireMessage(kind: .hello, hostPlatform: "windows", supportsAudio: false, supportsDisplayModes: false, automaticWindowLayout: true)
        let decoded = try JSONDecoder().decode(WireMessage.self, from: JSONEncoder().encode(message))
        XCTAssertEqual(decoded, message)
        XCTAssertEqual(decoded.version, 9)
        XCTAssertEqual(decoded.hostPlatform, "windows")
        XCTAssertEqual(decoded.supportsAudio, false)
        XCTAssertEqual(decoded.automaticWindowLayout, true)
    }

    func testRealDisplayCatalogAndSelectionRoundTrip() throws {
        let display = RemoteCaptureDisplay(id: "physical", title: "显示器 1", width: 2560, height: 1440, isPrimary: true)
        let message = WireMessage(kind: .hello, captureDisplays: [display], captureDisplayID: display.id)
        let decoded = try JSONDecoder().decode(WireMessage.self, from: JSONEncoder().encode(message))
        XCTAssertEqual(decoded.captureDisplays, [display])
        XCTAssertEqual(decoded.captureDisplayID, display.id)
        XCTAssertTrue(display.isValid)
    }

    func testDisplaySwitchRetainsChoiceAndRejectsUnavailableTargets() {
        let model = PadConnectionModel()
        let primary = RemoteCaptureDisplay(id: "primary", title: "主屏", width: 2560, height: 1440, isPrimary: true)
        let second = RemoteCaptureDisplay(id: "second", title: "显示器 2", width: 1280, height: 1024)
        model.isPaired = true
        model.acceptCaptureDisplays([primary, second], confirmedID: primary.id)
        XCTAssertEqual(model.selectedCaptureDisplayID, primary.id)
        model.selectCaptureDisplay(second.id)
        model.acceptCaptureDisplays([primary, second], confirmedID: primary.id)
        XCTAssertEqual(model.selectedCaptureDisplayID, second.id)
        model.selectCaptureDisplay("removed")
        XCTAssertEqual(model.selectedCaptureDisplayID, second.id)
        model.acceptCaptureDisplays([primary], confirmedID: primary.id)
        XCTAssertEqual(model.selectedCaptureDisplayID, primary.id)
    }

    func testAutomaticLayoutDoesNotRequireManualWindowTransfer() {
        let model = PadConnectionModel(startServices: false)
        model.supportsWindowTransfer = true
        model.automaticWindowLayout = true
        let menu = PadMoreMenuItems(model: model, showKeyboard: {}, exitFullScreen: nil, exportDiagnostics: { _ in })
        XCTAssertFalse(menu.makeItems().compactMap { ($0 as? UIMenu)?.title }.contains("移入窗口"))
        model.automaticWindowLayout = false
        XCTAssertTrue(menu.makeItems().compactMap { ($0 as? UIMenu)?.title }.contains("移入窗口"))
    }
}
