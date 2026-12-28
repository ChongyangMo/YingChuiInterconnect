import Foundation
import Network
import YingchuiProtocol

struct MacRelayStatus: Sendable {
    let online: Bool
    let remoteCode: String
    let statusText: String
}

final class MacRelayHostManager: @unchecked Sendable {
    private static let secretService = "com.yingchui.interconnect.mac"
    private static let secretAccount = "relay-host-secret-v1"

    private final class DataSession: @unchecked Sendable {
        let sessionID: String
        let channel: RelayWebSocketChannel
        let bridge: RelayControlBridge
        var localPort: UInt16?
        init(sessionID: String, channel: RelayWebSocketChannel, bridge: RelayControlBridge) {
            self.sessionID = sessionID
            self.channel = channel
            self.bridge = bridge
        }
        func close() {
            bridge.close()
            channel.close(reason: "主机关闭中继会话")
        }
    }

    var onStatusChanged: (@Sendable (MacRelayStatus) -> Void)?

    private let queue: DispatchQueue
    private let log: DiagnosticEventLog
    private var configuration: RelayConfiguration?
    private var hostID = ""
    private var listenerPort: NWEndpoint.Port?
    private var hostSecret = ""
    private var remoteCode = ""
    private var running = false
    private var generation = UUID()
    private var controlTask: URLSessionWebSocketTask?
    private var keepaliveTimer: DispatchSourceTimer?
    private var reconnectWorkItem: DispatchWorkItem?
    private var reconnectAttempt = 0
    private var sessions: [String: DataSession] = [:]

    init(queue: DispatchQueue, log: DiagnosticEventLog) {
        self.queue = queue
        self.log = log
    }

    func start(hostID: String, listenerPort: NWEndpoint.Port) {
        queue.async { [weak self] in
            guard let self else { return }
            self.stopOnQueue(notify: false)
            do {
                let config = try RelayConfiguration.load()
                self.configuration = config
                guard config.enabled else {
                    self.publish(online: false, code: "", text: "中继已停用")
                    return
                }
                self.hostID = hostID.uppercased()
                self.listenerPort = listenerPort
                self.running = true
                self.reconnectAttempt = 0
                let gen = UUID()
                self.generation = gen
                self.publish(online: false, code: self.remoteCode, text: "正在连接中继")
                self.registerAndConnect(generation: gen)
            } catch {
                self.log.record("中继配置读取失败：\(error.localizedDescription)")
                self.publish(online: false, code: "", text: "中继配置无效")
            }
        }
    }

    func stop() {
        queue.async { [weak self] in
            self?.stopOnQueue(notify: true)
        }
    }

    func rotateRemoteCode() {
        queue.async { [weak self] in
            guard let self, self.running,
                  let baseURL = self.configuration?.validatedBaseURL,
                  !self.hostSecret.isEmpty else { return }
            let hostID = self.hostID
            let secret = self.hostSecret
            let gen = self.generation
            Task { [weak self] in
                guard let self else { return }
                do {
                    let response = try await RelayHTTPClient.post(
                        baseURL: baseURL,
                        path: "/api/interconnect/v1/hosts/rotate-code",
                        body: RelayHostRotateCodeRequest(hostID: hostID),
                        bearerToken: secret,
                        responseType: RelayHostRotateCodeResponse.self
                    )
                    self.queue.async { [weak self] in
                        guard let self, self.running, self.generation == gen else { return }
                        self.remoteCode = response.remoteCode
                        self.log.record("已刷新远程码")
                        self.publish(online: self.controlTask != nil, code: response.remoteCode, text: self.controlTask != nil ? "中继在线" : "正在重连中继")
                    }
                } catch {
                    self.queue.async { [weak self] in
                        self?.log.record("刷新远程码失败：\(error.localizedDescription)")
                    }
                }
            }
        }
    }

    func mediaSink(remoteEndpoint: NWEndpoint?) -> USBMediaPacketSink? {
        guard case .hostPort(let host, let port) = remoteEndpoint,
              MacUSBHostManager.isRelayLoopback(host),
              let channel = sessions.values.first(where: { $0.localPort == port.rawValue })?.channel else {
            return nil
        }
        return { [weak channel] kind, data, completion in
            guard let channel else {
                completion(.posix(.ECONNABORTED))
                return
            }
            let relayKind: RelayFrameKind
            switch kind {
            case .video: relayKind = .video
            case .audio: relayKind = .audio
            case .control: relayKind = .control
            case .introduction:
                completion(nil)
                return
            }
            channel.send(relayKind, payload: data, completion: completion)
        }
    }

    private func stopOnQueue(notify: Bool) {
        running = false
        generation = UUID()
        reconnectWorkItem?.cancel()
        reconnectWorkItem = nil
        keepaliveTimer?.cancel()
        keepaliveTimer = nil
        controlTask?.cancel(with: .normalClosure, reason: nil)
        controlTask = nil
        let previous = sessions
        sessions.removeAll()
        previous.values.forEach { $0.close() }
        if notify {
            publish(online: false, code: remoteCode, text: "中继已停止")
        }
    }

    private func registerAndConnect(generation expected: UUID) {
        guard running, generation == expected,
              let config = configuration,
              let baseURL = config.validatedBaseURL else { return }

        let storedSecret: String
        do {
            if let data = try SecureStore.data(service: Self.secretService, account: Self.secretAccount),
               let value = String(data: data, encoding: .utf8), !value.isEmpty {
                storedSecret = value
            } else {
                storedSecret = ""
            }
        } catch {
            log.record("读取中继密钥失败：\(error.localizedDescription)")
            publish(online: false, code: "", text: "中继密钥读取失败")
            return
        }

        let hostID = self.hostID
        let hostName = Host.current().localizedName ?? "Mac"
        Task { [weak self] in
            guard let self else { return }
            do {
                let response = try await RelayHTTPClient.post(
                    baseURL: baseURL,
                    path: "/api/interconnect/v1/hosts/register",
                    body: RelayHostRegisterRequest(hostID: hostID, name: hostName, platform: "mac"),
                    bearerToken: storedSecret.isEmpty ? nil : storedSecret,
                    responseType: RelayHostRegisterResponse.self
                )
                let finalSecret = response.hostSecret ?? storedSecret
                if let issued = response.hostSecret, let secretData = issued.data(using: .utf8) {
                    try SecureStore.set(secretData, service: Self.secretService, account: Self.secretAccount)
                }
                self.queue.async { [weak self] in
                    guard let self, self.running, self.generation == expected else { return }
                    self.hostSecret = finalSecret
                    self.remoteCode = response.remoteCode
                    self.connectControlSocket(wsPath: response.wsPath, hostName: hostName, generation: expected)
                }
            } catch {
                self.queue.async { [weak self] in
                    guard let self, self.running, self.generation == expected else { return }
                    self.log.record("中继主机注册失败：\(error.localizedDescription)")
                    self.publish(online: false, code: self.remoteCode, text: "中继未连接")
                    self.scheduleReconnect(generation: expected)
                }
            }
        }
    }

    private func connectControlSocket(wsPath: String, hostName: String, generation expected: UUID) {
        guard running, generation == expected,
              let config = configuration,
              let wsURL = config.webSocketURL(path: wsPath) else { return }

        var request = URLRequest(url: wsURL)
        request.setValue("Bearer \(hostSecret)", forHTTPHeaderField: "Authorization")
        request.setValue(hostID, forHTTPHeaderField: "X-Interconnect-Host-ID")
        request.setValue(hostName, forHTTPHeaderField: "X-Interconnect-Host-Name")
        request.setValue("mac", forHTTPHeaderField: "X-Interconnect-Platform")

        let task = RelayHTTPClient.webSocketSession.webSocketTask(with: request)
        controlTask = task
        task.resume()
        reconnectAttempt = 0
        publish(online: true, code: remoteCode, text: "中继在线")
        log.record("中继控制通道已连接，远程码 \(RelayRemoteCode.format(remoteCode))")

        keepaliveTimer?.cancel()
        let timer = DispatchSource.makeTimerSource(queue: queue)
        timer.schedule(deadline: .now() + 20, repeating: 20)
        timer.setEventHandler { [weak self, weak task] in
            guard let self, let task, self.controlTask === task, self.running, self.generation == expected else { return }
            if let data = try? JSONEncoder().encode(RelayHostControlMessage(type: "ping")),
               let text = String(data: data, encoding: .utf8) {
                task.send(.string(text)) { [weak self, weak task] error in
                    guard let self, let task, error != nil else { return }
                    self.queue.async { [weak self] in
                        self?.handleControlDisconnect(task: task, reason: "中继心跳发送失败", generation: expected)
                    }
                }
            }
        }
        keepaliveTimer = timer
        timer.resume()
        receiveControlNext(task: task, generation: expected)
    }

    private func receiveControlNext(task: URLSessionWebSocketTask, generation expected: UUID) {
        task.receive { [weak self, weak task] result in
            guard let self, let task else { return }
            self.queue.async { [weak self] in
                guard let self, self.running, self.generation == expected, self.controlTask === task else { return }
                switch result {
                case .success(let message):
                    if case .string(let text) = message,
                       let data = text.data(using: .utf8),
                       let decoded = try? JSONDecoder().decode(RelayHostControlMessage.self, from: data),
                       decoded.type == "open_session",
                       let sessionID = decoded.sessionID, !sessionID.isEmpty {
                        self.openDataSession(sessionID: sessionID, generation: expected)
                    }
                    self.receiveControlNext(task: task, generation: expected)
                case .failure(let error):
                    self.handleControlDisconnect(task: task, reason: error.localizedDescription, generation: expected)
                }
            }
        }
    }

    private func handleControlDisconnect(task: URLSessionWebSocketTask, reason: String, generation expected: UUID) {
        guard running, generation == expected, controlTask === task else { return }
        keepaliveTimer?.cancel()
        keepaliveTimer = nil
        controlTask?.cancel(with: .normalClosure, reason: nil)
        controlTask = nil
        log.record("中继控制通道断开：\(reason)")
        publish(online: false, code: remoteCode, text: "中继重连中")
        scheduleReconnect(generation: expected)
    }

    private func scheduleReconnect(generation expected: UUID) {
        guard running, generation == expected, reconnectWorkItem == nil else { return }
        let delay = min(30.0, pow(2.0, Double(min(reconnectAttempt, 4))) * 2.0)
        reconnectAttempt += 1
        let item = DispatchWorkItem { [weak self] in
            guard let self, self.running, self.generation == expected else { return }
            self.reconnectWorkItem = nil
            self.registerAndConnect(generation: expected)
        }
        reconnectWorkItem = item
        queue.asyncAfter(deadline: .now() + delay, execute: item)
    }

    private func openDataSession(sessionID: String, generation expected: UUID) {
        guard running, generation == expected,
              let config = configuration,
              let listenerPort,
              sessions[sessionID] == nil,
              sessions.count < 4,
              let wsURL = config.webSocketURL(
                path: "/api/interconnect/v1/session/ws",
                queryItems: [
                    URLQueryItem(name: "role", value: "host"),
                    URLQueryItem(name: "session_id", value: sessionID)
                ]
              ) else { return }

        var request = URLRequest(url: wsURL)
        request.setValue("Bearer \(hostSecret)", forHTTPHeaderField: "Authorization")

        let channel = RelayWebSocketChannel(request: request, queue: queue)
        let parameters = NWParameters.tcp
        (parameters.defaultProtocolStack.transportProtocol as? NWProtocolTCP.Options)?.noDelay = true
        let local = NWConnection(host: "127.0.0.1", port: listenerPort, using: parameters)
        let bridge = RelayControlBridge(local: local, channel: channel, queue: queue)
        let session = DataSession(sessionID: sessionID, channel: channel, bridge: bridge)
        sessions[sessionID] = session

        bridge.onReady = { [weak self, weak session] connection in
            guard let self, let session, self.sessions[sessionID] === session,
                  case .hostPort(_, let port) = connection.currentPath?.localEndpoint else { return }
            session.localPort = port.rawValue
        }
        channel.onPacket = { [weak bridge, weak channel] packet in
            guard packet.kind == .control else {
                channel?.close(reason: "主机收到未预期的非控制中继帧")
                return
            }
            bridge?.write(packet.payload)
        }
        channel.onClosed = { [weak self, weak session] reason in
            guard let self, let session, self.sessions[sessionID] === session else { return }
            self.sessions.removeValue(forKey: sessionID)
            session.bridge.close()
            self.log.record("中继会话结束：\(reason)")
        }
        channel.start()
        bridge.start()
        log.record("已建立中继数据会话，等待端到端 TLS 身份验证")
    }

    private func publish(online: Bool, code: String, text: String) {
        onStatusChanged?(MacRelayStatus(online: online, remoteCode: code, statusText: text))
    }
}
