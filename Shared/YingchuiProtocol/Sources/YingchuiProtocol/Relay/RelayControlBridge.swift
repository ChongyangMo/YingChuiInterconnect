import Foundation
import Network

/// 只转发不透明 TLS 1.3 控制字节流；证书固定、六位配对码与设备令牌校验均由原有控制通道完成。
public final class RelayControlBridge: @unchecked Sendable {
    public var onReady: (@Sendable (NWConnection) -> Void)?
    private let local: NWConnection
    private let channel: RelayWebSocketChannel
    private let queue: DispatchQueue
    private var closed = false
    private var writingBytes = 0

    public init(local: NWConnection, channel: RelayWebSocketChannel, queue: DispatchQueue) {
        self.local = local
        self.channel = channel
        self.queue = queue
    }

    public func start() {
        local.stateUpdateHandler = { [weak self] state in
            guard let self else { return }
            switch state {
            case .ready:
                self.onReady?(self.local)
                self.receive()
            case .failed, .cancelled:
                self.close()
                self.channel.close(reason: "本地控制桥接连接已关闭")
            default:
                break
            }
        }
        local.start(queue: queue)
    }

    public func write(_ data: Data) {
        guard !closed else { return }
        guard writingBytes + data.count <= 262_144 else {
            close()
            channel.close(reason: "本地控制桥接写队列溢出")
            return
        }
        writingBytes += data.count
        local.send(content: data, completion: .contentProcessed { [weak self] error in
            guard let self, !self.closed else { return }
            self.writingBytes -= data.count
            if error != nil {
                self.close()
                self.channel.close(reason: "本地控制桥接写入失败")
            }
        })
    }

    public func close() {
        guard !closed else { return }
        closed = true
        local.stateUpdateHandler = nil
        local.cancel()
    }

    private func receive() {
        guard !closed else { return }
        local.receive(minimumIncompleteLength: 1, maximumLength: 16_384) { [weak self] data, _, done, error in
            guard let self, !self.closed else { return }
            if let data, !data.isEmpty {
                self.channel.send(.control, payload: data) { [weak self] failure in
                    guard let self else { return }
                    self.queue.async { [weak self] in
                        guard let self, !self.closed else { return }
                        if done || error != nil || failure != nil {
                            self.close()
                            self.channel.close(reason: "中继控制字节发送中断")
                        } else {
                            self.receive()
                        }
                    }
                }
            } else if done || error != nil {
                self.close()
                self.channel.close(reason: "本地控制连接已断开")
            } else {
                self.receive()
            }
        }
    }
}
