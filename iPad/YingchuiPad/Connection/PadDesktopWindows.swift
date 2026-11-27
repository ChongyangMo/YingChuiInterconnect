import Foundation
import YingchuiProtocol

final class PadDesktopWindowRequests: @unchecked Sendable {
    typealias Completion = @MainActor ([RemoteDesktopWindow]?, String?) -> Void
    private var pending: [UUID: Completion] = [:]
    @MainActor func register(_ id: UUID, completion: @escaping Completion) {
        pending[id] = completion
        Task { @MainActor [weak self] in
            try? await Task.sleep(for: .seconds(8))
            self?.complete(id, windows: nil, error: "窗口操作超时，请重试")
        }
    }
    @MainActor func complete(_ id: UUID, windows: [RemoteDesktopWindow]?, error: String?) {
        pending.removeValue(forKey: id)?(windows, error)
    }
    @MainActor func cancelAll() {
        let callbacks = Array(pending.values); pending.removeAll()
        callbacks.forEach { $0(nil, "电脑连接已断开") }
    }
}

extension PadConnectionModel {
    @MainActor
    func requestDesktopWindows(completion: @escaping PadDesktopWindowRequests.Completion) {
        sendDesktopWindowRequest(WireMessage(kind: .windowList), completion: completion)
    }

    @MainActor
    private func sendDesktopWindowRequest(_ message: WireMessage, completion: @escaping PadDesktopWindowRequests.Completion) {
        guard isPaired, supportsWindowTransfer else { completion(nil, "电脑当前不支持窗口移入"); return }
        desktopWindowRequests.register(message.id, completion: completion)
        networkQueue.async { [weak self] in
            guard let self else { return }
            guard let connection = self.connection else {
                Task { @MainActor in self.desktopWindowRequests.complete(message.id, windows: nil, error: "电脑连接已断开") }
                return
            }
            self.send(message, over: connection)
        }
    }

    @MainActor
    func moveDesktopWindow(_ window: RemoteDesktopWindow, restore: Bool) {
        guard isStreaming, supportsWindowTransfer else { return }
        Task { @MainActor [weak self] in
            guard let self else { return }
            self.selectCaptureDisplay("native")
            for _ in 0..<100 {
                if !self.isPaired || !self.isStreaming { return }
                if self.activeCaptureDisplayID == "native", !self.displayModeChanging { break }
                do { try await Task.sleep(for: .milliseconds(100)) } catch { return }
            }
            guard self.activeCaptureDisplayID == "native", !self.displayModeChanging else {
                self.publishTransferStatus("iPad 原生屏尚未就绪，请重试"); return
            }
            let message = WireMessage(kind: .windowMove, detail: restore ? "restore" : "bringToPad",
                                      streamID: self.activeStreamID, windowID: window.id)
            self.sendDesktopWindowRequest(message) { [weak self] _, error in
                self?.publishTransferStatus(error ?? (restore ? "窗口已移回原屏" : "窗口已移入 iPad"))
            }
        }
    }

    func handleDesktopWindowReply(_ message: WireMessage) {
        let epoch = connectionEpoch.value
        Task { @MainActor [weak self] in
            guard let self, self.connectionEpoch.value == epoch else { return }
            guard message.accepted == true, let windows = message.desktopWindows,
                  windows.count <= 100, windows.allSatisfy(\.isValid), Set(windows.map(\.id)).count == windows.count else {
                self.desktopWindowRequests.complete(message.id, windows: nil, error: message.errorMessage ?? "电脑返回的窗口列表无效")
                return
            }
            self.desktopWindowRequests.complete(message.id, windows: windows, error: nil)
        }
    }
}
