import Foundation
import Network
import YingchuiProtocol

struct PadRelayOnlineHost: Sendable, Equatable {
    let hostID: String
    let name: String
    let platform: RemoteHostPlatform
}

struct PadRelaySessionHandle: Sendable {
    let token: UUID
    let hostID: String
    let name: String
    let platform: RemoteHostPlatform
    let localEndpoint: NWEndpoint
}

final class PadRelayService: @unchecked Sendable {
    private final class ActiveSession: @unchecked Sendable {
        let token: UUID
        let hostID: String
        var localEndpoint: NWEndpoint?
        let channel: RelayWebSocketChannel
        var proxy: NWListener?
        var bridge: RelayControlBridge?
        var earlyControlPackets: [Data] = []
        var earlyControlBytes = 0
        var closed = false

        init(token: UUID, hostID: String, channel: RelayWebSocketChannel) {
            self.token = token
            self.hostID = hostID
            self.channel = channel
        }

        func close() {
            guard !closed else { return }
            closed = true
            proxy?.stateUpdateHandler = nil
            proxy?.newConnectionHandler = nil
            proxy?.cancel()
            proxy = nil
            bridge?.close()
            bridge = nil
            earlyControlPackets.removeAll()
            earlyControlBytes = 0
            channel.close(reason: "iPad 结束中继会话")
        }
    }

    var onOnlineHosts: (@Sendable ([PadRelayOnlineHost]) -> Void)?
    var onMedia: (@Sendable (NWEndpoint, RelayPacket) -> Void)?
    var onSessionClosed: (@Sendable (UUID, String) -> Void)?

    private let queue: DispatchQueue
    private let log: DiagnosticEventLog
    private let savedHosts: PadSavedHostsStore
    private var configuration: RelayConfiguration?
    private var pollTimer: DispatchSourceTimer?
    private var polling = false
    private var running = false
    private var activeSession: ActiveSession?

    init(queue: DispatchQueue, log: DiagnosticEventLog, savedHosts: PadSavedHostsStore) {
        self.queue = queue
        self.log = log
        self.savedHosts = savedHosts
    }

    func startPolling() {
        queue.async { [weak self] in
            guard let self else { return }
            do {
                let config = try RelayConfiguration.load()
                self.configuration = config
                guard config.enabled else {
                    self.stopPollingOnQueue()
                    self.onOnlineHosts?([])
                    return
                }
            } catch {
                self.log.record("中继配置读取失败：\(error.localizedDescription)")
                return
            }
            self.running = true
            guard self.pollTimer == nil else {
                self.pollNowOnQueue()
                return
            }
            let timer = DispatchSource.makeTimerSource(queue: self.queue)
            timer.schedule(deadline: .now(), repeating: 12)
            timer.setEventHandler { [weak self] in
                self?.pollNowOnQueue()
            }
            self.pollTimer = timer
            timer.resume()
        }
    }

    func refreshNow() {
        queue.async { [weak self] in
            self?.pollNowOnQueue()
        }
    }

    func stopPolling() {
        queue.async { [weak self] in
            self?.stopPollingOnQueue()
        }
    }

    func closeActiveSession() {
        queue.async { [weak self] in
            self?.closeActiveSessionOnQueue()
        }
    }

    func openSession(
        hostID: String?,
        remoteCode: String?,
        clientID: String
    ) async throws -> PadRelaySessionHandle {
        let config = try RelayConfiguration.load()
        guard config.enabled, let baseURL = config.validatedBaseURL else {
            throw RelayError.invalidConfiguration("远程中继未启用或地址无效")
        }
        let normalizedCode: String?
        if let remoteCode {
            normalizedCode = try RelayRemoteCode.normalize(remoteCode)
        } else {
            normalizedCode = nil
        }

        let response = try await RelayHTTPClient.post(
            baseURL: baseURL,
            path: "/api/interconnect/v1/sessions",
            body: RelaySessionCreateRequest(hostID: hostID, remoteCode: normalizedCode, clientID: clientID),
            responseType: RelaySessionCreateResponse.self
        )
        guard WireProtocolCompatibility.negotiatedVersion(
            peerVersion: response.protocolVersion,
            peerMinimum: response.minimumProtocolVersion
        ) != nil else {
            throw RelayError.serverError("目标电脑协议版本不兼容，请更新客户端")
        }
        guard let wsURL = config.webSocketURL(
            path: response.wsPath,
            queryItems: [
                URLQueryItem(name: "role", value: "client"),
                URLQueryItem(name: "session_id", value: response.sessionID)
            ]
        ) else {
            throw RelayError.invalidConfiguration("中继通道地址无效")
        }

        var request = URLRequest(url: wsURL)
        request.setValue("Bearer \(response.clientToken)", forHTTPHeaderField: "Authorization")

        let platform = RemoteHostPlatform(rawValue: response.platform) ?? .mac
        return try await withCheckedThrowingContinuation { continuation in
            queue.async { [weak self] in
                guard let self else {
                    continuation.resume(throwing: RelayError.networkError("中继服务已释放"))
                    return
                }
                self.closeActiveSessionOnQueue()
                do {
                    let parameters = NWParameters.tcp
                    (parameters.defaultProtocolStack.transportProtocol as? NWProtocolTCP.Options)?.noDelay = true
                    let proxy = try NWListener(using: parameters)
                    let token = UUID()
                    let channel = RelayWebSocketChannel(request: request, queue: self.queue)
                    let session = ActiveSession(token: token, hostID: response.hostID, channel: channel)
                    session.proxy = proxy
                    // 必须在 proxy.start 前持有强引用，否则异步回调触发前 session 会被提前释放导致 continuation 永不返回。
                    self.activeSession = session
                    let resumed = SynchronizedValue(false)

                    let finish: @Sendable (Result<PadRelaySessionHandle, Error>) -> Void = { result in
                        let shouldResume = resumed.mutate { value -> Bool in
                            guard !value else { return false }
                            value = true
                            return true
                        }
                        guard shouldResume else { return }
                        continuation.resume(with: result)
                    }

                    // Network.framework 要求必须在 start 之前注册 newConnectionHandler，否则报 EINVAL (22)。
                    proxy.newConnectionHandler = { [weak self, weak session] local in
                        guard let self, let session, self.activeSession === session,
                              !session.closed, session.bridge == nil,
                              Self.isLoopbackEndpoint(local.endpoint) else {
                            local.cancel()
                            return
                        }
                        let bridge = RelayControlBridge(local: local, channel: session.channel, queue: self.queue)
                        session.bridge = bridge
                        bridge.onReady = { [weak self, weak session, weak bridge] _ in
                            guard let self, let session, let bridge, self.activeSession === session, !session.closed else { return }
                            let buffered = session.earlyControlPackets
                            session.earlyControlPackets.removeAll()
                            session.earlyControlBytes = 0
                            for data in buffered {
                                bridge.write(data)
                            }
                        }
                        bridge.start()
                    }

                    proxy.stateUpdateHandler = { [weak self, weak proxy, weak session] state in
                        guard let self, let proxy, let session, self.activeSession === session else {
                            finish(.failure(RelayError.networkError("中继会话已取消")))
                            return
                        }
                        switch state {
                        case .ready:
                            guard let port = proxy.port else {
                                self.closeActiveSessionOnQueue()
                                finish(.failure(RelayError.networkError("无法分配本地中继端口")))
                                return
                            }
                            let endpoint = NWEndpoint.hostPort(host: "127.0.0.1", port: port)
                            session.localEndpoint = endpoint

                            channel.onPacket = { [weak self, weak session] packet in
                                guard let self, let session, self.activeSession === session, !session.closed else { return }
                                switch packet.kind {
                                case .control:
                                    if let bridge = session.bridge {
                                        bridge.write(packet.payload)
                                    } else if session.earlyControlBytes + packet.payload.count <= 65_536 {
                                        session.earlyControlPackets.append(packet.payload)
                                        session.earlyControlBytes += packet.payload.count
                                    } else {
                                        self.closeActiveSessionOnQueue()
                                    }
                                case .video, .videoBatch, .audio:
                                    if let localEndpoint = session.localEndpoint {
                                        self.onMedia?(localEndpoint, packet)
                                    }
                                case .ping, .pong:
                                    break
                                }
                            }
                            channel.onClosed = { [weak self, weak session] reason in
                                guard let self, let session, self.activeSession === session else { return }
                                self.activeSession = nil
                                session.close()
                                self.log.record("中继通道结束：\(reason)")
                                self.onSessionClosed?(session.token, reason)
                            }

                            channel.start()
                            self.log.record("已创建中继会话，正在建立端到端加密控制连接")
                            finish(.success(PadRelaySessionHandle(
                                token: token,
                                hostID: response.hostID,
                                name: response.name,
                                platform: platform,
                                localEndpoint: endpoint
                            )))
                        case .failed(let error):
                            self.closeActiveSessionOnQueue()
                            finish(.failure(RelayError.networkError("本地中继代理启动失败：\(error.localizedDescription)")))
                        case .cancelled:
                            finish(.failure(RelayError.networkError("本地中继代理已取消")))
                        default:
                            break
                        }
                    }

                    proxy.start(queue: self.queue)
                    self.queue.asyncAfter(deadline: .now() + 8) { [weak self, weak session] in
                        guard let self, let session, self.activeSession === session, session.localEndpoint == nil else { return }
                        self.closeActiveSessionOnQueue()
                        finish(.failure(RelayError.networkError("本地中继代理启动超时")))
                    }
                } catch {
                    continuation.resume(throwing: RelayError.networkError("无法启动本地中继代理：\(error.localizedDescription)"))
                }
            }
        }
    }

    private static func isLoopbackEndpoint(_ endpoint: NWEndpoint) -> Bool {
        guard case .hostPort(let host, _) = endpoint else { return false }
        switch host {
        case .ipv4(let address):
            return address.rawValue == Data([127, 0, 0, 1])
        case .ipv6(let address):
            return address.rawValue == Data([0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1])
                || address.rawValue == Data([0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 255, 255, 127, 0, 0, 1])
        default:
            return false
        }
    }

    private func stopPollingOnQueue() {
        running = false
        pollTimer?.cancel()
        pollTimer = nil
        polling = false
    }

    private func closeActiveSessionOnQueue() {
        let current = activeSession
        activeSession = nil
        current?.close()
    }

    private func pollNowOnQueue() {
        guard running, !polling,
              let config = configuration, config.enabled,
              let baseURL = config.validatedBaseURL else { return }
        let candidates = savedHosts.all()
        guard !candidates.isEmpty else {
            onOnlineHosts?([])
            return
        }
        polling = true
        Task { [weak self] in
            guard let self else { return }
            var online: [PadRelayOnlineHost] = []
            for host in candidates {
                do {
                    let response = try await RelayHTTPClient.get(
                        baseURL: baseURL,
                        path: "/api/interconnect/v1/hosts/resolve",
                        queryItems: [URLQueryItem(name: "host_id", value: host.hostID)],
                        responseType: RelayHostResolveResponse.self
                    )
                    if response.online,
                       let resolvedID = response.hostID,
                       let resolvedName = response.name {
                        let platform = RemoteHostPlatform(rawValue: response.platform ?? host.platform) ?? .mac
                        online.append(PadRelayOnlineHost(hostID: resolvedID.uppercased(), name: resolvedName, platform: platform))
                    }
                } catch {
                    continue
                }
            }
            self.queue.async { [weak self] in
                guard let self else { return }
                self.polling = false
                guard self.running else { return }
                self.onOnlineHosts?(online)
            }
        }
    }
}
