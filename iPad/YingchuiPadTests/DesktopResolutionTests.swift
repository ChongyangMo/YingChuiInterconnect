import XCTest
import SwiftUI
import YingchuiProtocol
@testable import YingchuiPad

final class DesktopResolutionTests: XCTestCase {
    func testDesktopDimensionsFollowCodecLimits() {
        XCTAssertTrue(PadDesktopResolutionPreference.valid(StreamDimensions(width: 2560, height: 1440)))
        XCTAssertTrue(PadDesktopResolutionPreference.valid(StreamDimensions(width: 2500, height: 1500)))
        XCTAssertTrue(PadDesktopResolutionPreference.valid(StreamDimensions(width: 1668, height: 2224)))
        XCTAssertFalse(PadDesktopResolutionPreference.valid(StreamDimensions(width: 2501, height: 1500)))
        XCTAssertFalse(PadDesktopResolutionPreference.valid(StreamDimensions(width: 3840, height: 3840)))
    }
    @MainActor func testResolutionFormRendersWithDisconnectedState() throws {
        let controller = UIHostingController(rootView: PadDesktopResolutionSheet(model: PadConnectionModel()))
        let window = UIWindow(frame: CGRect(x: 0, y: 0, width: 600, height: 650))
        window.rootViewController = controller
        window.isHidden = false
        controller.view.frame = window.bounds
        controller.view.setNeedsLayout()
        controller.view.layoutIfNeeded()
        RunLoop.main.run(until: Date(timeIntervalSinceNow: 0.2))
        let image = UIGraphicsImageRenderer(bounds: window.bounds).image { context in
            window.layer.render(in: context.cgContext)
        }
        let output = URL(fileURLWithPath: NSTemporaryDirectory()).appendingPathComponent("desktop-resolution-form.png")
        try XCTUnwrap(image.pngData()).write(to: output)
        let attachment = XCTAttachment(image: image)
        attachment.name = "desktop-resolution-form"
        attachment.lifetime = .keepAlways
        add(attachment)
        print("分辨率界面检查图片：\(output.path)")
        window.isHidden = true
    }
}
