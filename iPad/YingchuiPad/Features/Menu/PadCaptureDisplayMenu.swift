import UIKit
import YingchuiProtocol

extension PadMoreMenuItems {
    func captureDisplayMenu() -> UIMenu {
        let displays = model.captureDisplays
        let physical = displays.filter { !$0.isOverview && !$0.isVirtual }
        let alternatives = displays.filter { $0.isOverview || $0.isVirtual }
        func item(_ display: RemoteCaptureDisplay) -> UIAction {
            action(display.title, image: display.isOverview ? "rectangle.split.3x1" : "display",
                   enabled: model.isPaired, selected: model.selectedCaptureDisplayID == display.id) {
                model.selectCaptureDisplay(display.id)
            }
        }
        var children: [UIMenuElement] = physical.map(item)
        var otherItems: [UIMenuElement] = alternatives.map(item)
        if model.supportsAutomaticDesktopFit {
            otherItems.append(action("自动适配 iPad", image: "arrow.up.left.and.arrow.down.right",
                enabled: model.isPaired,
                selected: model.selectedCaptureDisplayID == PadCaptureDisplayChoice.automaticID) {
                model.selectCaptureDisplay(PadCaptureDisplayChoice.automaticID)
            })
        }
        if !otherItems.isEmpty {
            children.append(UIMenu(options: .displayInline, children: otherItems))
        }
        return UIMenu(title: "显示器", image: UIImage(systemName: "display.2"), children: children)
    }
}
