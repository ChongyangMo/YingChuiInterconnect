import Foundation
import Network

/// 基于 WSS 的有界二进制复用通道；控制与声音优先发送，视频队列拥塞时丢旧保新以压低延迟。
public final class RelayWebSocketChannel: @unchecked Sendable {
    public var onPacket: (@Sendable (RelayPacket) -> Void)?
    public var onClosed: (@Sendable (String) -> Void)?

    private struct PendingItem {
        let kind: RelayFrameKind
        let frame: Data
        let completion: @Sendable (NWError?) -> Void
    }

    private static let maxPriorityBytes = 1_048_576
    private static let maxVideoQueueCount = 4_096
    private static let maxVideoQueueBytes = 8_388_608

    private let task: URLSessionWebSocketTask
    private let queue: DispatchQueue
    private var priorityQueue: [PendingItem] = []
    private var priorityBytes = 0
    private var videoQueue: [PendingItem] = []
    private var videoBytes = 0
    private var sending = false
    private var closed = false
    private var keepaliveTimer: DispatchSourceTimer?

    public init(request: URLRequest, session: URLSession = RelayHTTPClient.webSocketSession, queue: DispatchQueue) {
        self.task = session.webSocketTask(with: request)
        self.task.maximumMessageSize = RelayFrameCodec.maximumPayload + 16
        self.queue = queue
    }

    public func start() {
        queue.async { [weak self] in
            guard let self, !self.closed else { return }
            self.task.resume()
            self.receiveNext()
            let timer = DispatchSource.makeTimerSource(queue: self.queue)
            timer.schedule(deadline: .now() + 15, repeating: 15)
            timer.setEventHandler { [weak self] in
                guard let self, !self.closed else { return }
                self.sendOnQueue(.ping, payload: Data(), completion: { _ in })
            }
            self.keepaliveTimer = timer
            timer.resume()
        }
    }

    public func send(
        _ kind: RelayFrameKind,
        payload: Data,
        completion: @escaping @Sendable (NWError?) -> Void = { _ in }
    ) {
        queue.async { [weak self] in
            self?.sendOnQueue(kind, payload: payload, completion: completion)
        }
    }

    public func close(reason: String = "中继通道已关闭") {
        queue.async { [weak self] in
            self?.closeOnQueue(reason)
        }
    }

    private func sendOnQueue(
        _ kind: RelayFrameKind,
        payload: Data,
        completion: @escaping @Sendable (NWError?) -> Void
    ) {
        guard !closed else {
            completion(.posix(.ECONNABORTED))
            return
        }
        let frame: Data
        do {
            frame = try RelayFrameCodec.encode(RelayPacket(kind: kind, payload: payload))
        } catch {
            completion(.posix(.EINVAL))
            closeOnQueue(error.localizedDescription)
            return
        }
        let item = PendingItem(kind: kind, frame: frame, completion: completion)
        if kind == .video || kind == .videoBatch {
            // 丢弃最旧的未发视频分片，保证远程画面实时性且绝不阻塞控制流。
            while !videoQueue.isEmpty && (videoQueue.count >= Self.maxVideoQueueCount || videoBytes + frame.count > Self.maxVideoQueueBytes) {
                let dropped = videoQueue.removeFirst()
                videoBytes -= dropped.frame.count
                dropped.completion(nil)
            }
            videoQueue.append(item)
            videoBytes += frame.count
        } else {
            guard priorityBytes + frame.count <= Self.maxPriorityBytes else {
                completion(.posix(.ENOBUFS))
                closeOnQueue("中继控制发送缓冲区已满")
                return
            }
            priorityQueue.append(item)
            priorityBytes += frame.count
        }
        drain()
    }

    private func drain() {
        guard !sending, !closed else { return }
        let item: PendingItem
        if !priorityQueue.isEmpty {
            item = priorityQueue.removeFirst()
            priorityBytes -= item.frame.count
        } else if !videoQueue.isEmpty {
            item = videoQueue.removeFirst()
            videoBytes -= item.frame.count
        } else {
            return
        }
        sending = true
        task.send(.data(item.frame)) { [weak self] error in
            guard let self else {
                item.completion(.posix(.ECONNABORTED))
                return
            }
            self.queue.async { [weak self] in
                guard let self else { return }
                self.sending = false
                if let error {
                    item.completion(.posix(.EIO))
                    self.closeOnQueue("中继数据发送失败：\(error.localizedDescription)")
                } else {
                    item.completion(nil)
                    self.drain()
                }
            }
        }
    }

    private func receiveNext() {
        guard !closed else { return }
        task.receive { [weak self] result in
            guard let self else { return }
            self.queue.async { [weak self] in
                guard let self, !self.closed else { return }
                switch result {
                case .success(let message):
                    switch message {
                    case .data(let data):
                        do {
                            let packet = try RelayFrameCodec.decode(data)
                            if packet.kind == .ping {
                                self.sendOnQueue(.pong, payload: packet.payload, completion: { _ in })
                            } else if packet.kind != .pong {
                                self.onPacket?(packet)
                            }
                        } catch {
                            self.closeOnQueue(error.localizedDescription)
                            return
                        }
                    case .string:
                        break
                    @unknown default:
                        break
                    }
                    self.receiveNext()
                case .failure(let error):
                    self.closeOnQueue("中继通道断开：\(error.localizedDescription)")
                }
            }
        }
    }

    private func closeOnQueue(_ reason: String) {
        guard !closed else { return }
        closed = true
        keepaliveTimer?.cancel()
        keepaliveTimer = nil
        task.cancel(with: .normalClosure, reason: nil)
        let queued = priorityQueue + videoQueue
        priorityQueue.removeAll()
        videoQueue.removeAll()
        priorityBytes = 0
        videoBytes = 0
        queued.forEach { $0.completion(.posix(.ECONNABORTED)) }
        onClosed?(reason)
    }
}
