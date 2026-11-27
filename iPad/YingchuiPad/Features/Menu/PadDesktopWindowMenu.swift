import UIKit
import YingchuiProtocol

extension PadMoreMenuItems {
    func desktopWindowMenu() -> UIMenu {
        let deferred = UIDeferredMenuElement.uncached { complete in
            Task { @MainActor in
                model.requestDesktopWindows { windows, error in
                    guard let windows else {
                        complete([action(error ?? "无法读取窗口", enabled: false) {}]); return
                    }
                    let incoming = windows.filter { !$0.isOnPad }
                    let outgoing = windows.filter(\.canRestore)
                    var children: [UIMenuElement] = incoming.map { window in
                        action(window.title, enabled: model.isStreaming) { model.moveDesktopWindow(window, restore: false) }
                    }
                    if children.isEmpty { children.append(action("没有可移入的窗口", enabled: false) {}) }
                    if !outgoing.isEmpty {
                        children.append(UIMenu(title: "移回原屏", children: outgoing.map { window in
                            action(window.title, enabled: model.isStreaming) { model.moveDesktopWindow(window, restore: true) }
                        }))
                    }
                    complete(children)
                }
            }
        }
        return UIMenu(title: "移入窗口", image: UIImage(systemName: "macwindow.on.rectangle"), children: [deferred])
    }
}
