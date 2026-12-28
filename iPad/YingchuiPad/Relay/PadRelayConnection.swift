import Foundation
import Network
import YingchuiProtocol

extension PadConnectionModel {
    func configureRelayService() {
        savedHostsStore.seedIfMissing(hostID: lastHostID, name: lastHostName)
        // 启动时立即展示已保存主机，避免轮询完成前或主机短暂离线时列表空白。
        publishDiscoveredRoutes()
        let service = PadRelayService(queue: networkQueue, log: eventLog, savedHosts: savedHostsStore)
        relayService = service
        service.onOnlineHosts = { [weak self] hosts in
            guard let self else { return }
            for item in hosts {
                self.savedHostsStore.save(hostID: item.hostID, name: item.name, platform: item.platform)
            }
            self.relayDiscoveredHosts = hosts.map {
                DiscoveredHost(
                    endpoint: .hostPort(host: "127.0.0.1", port: 1),
                    name: $0.name,
                    hostID: $0.hostID,
                    platform: $0.platform,
                    isRelay: true,
                    isOnline: true
                )
            }
            self.publishDiscoveredRoutes()
        }
        service.onMedia = { [weak self] endpoint, packet in
            guard let self,
                  self.connection?.endpoint == endpoint,
                  let generation = self.videoReceiverGeneration.value else { return }
            switch packet.kind {
            case .video:
                self.videoReceiver.receiveUSB(packet.payload, generation: generation)
            case .videoBatch:
                if let datagrams = RelayFrameCodec.unpackVideoBatch(packet.payload) {
                    self.videoReceiver.receiveUSBBatch(datagrams, generation: generation)
                }
            case .audio:
                self.audioReceiver.receiveUSB(packet.payload, generation: generation)
            default:
                break
            }
        }
        service.onSessionClosed = { [weak self] token, reason in
            guard let self, self.activeRelaySessionToken == token else { return }
            self.activeRelaySessionToken = nil
            if let active = self.connection {
                self.handleConnectionClosed(active, reason: reason)
            }
        }
    }

    @MainActor
    func connectViaRelay(hostID: String, name: String, platform: RemoteHostPlatform) {
        enterFullScreenAfterConnection = false
        shouldPresentFullScreen = false
        prepareForNewConnection(hostID: hostID, hostName: name)
        statusText = "正在通过中继连接 \(name)"

        let selection = connectionSelection.value
        networkQueue.async { [weak self] in
            guard let self, self.connectionSelection.value == selection else { return }
            let hasSavedTrust = self.trustStore.credential(for: hostID) != nil || self.credentialStoreErrorText != nil
            Task { @MainActor [weak self] in
                guard let self, self.connectedHostKey == hostID else { return }
                self.canResetCurrentHostTrust = hasSavedTrust
            }
            self.desiredRelayHostID = hostID
            self.desiredRelayHostName = name
            self.desiredRelayHostPlatform = platform
            self.desiredEndpoint = nil
            self.reconnectAttempt = 0
            self.reconnectWorkItem?.cancel()
            self.reconnectWorkItem = nil
            self.disconnectOnNetworkQueue()
            self.openRelaySessionOnNetworkQueue(hostID: hostID, remoteCode: nil, selection: selection)
        }
    }

    @MainActor
    func connectViaRemoteCode(_ rawCode: String) async throws {
        let normalized = try RelayRemoteCode.normalize(rawCode)
        guard let service = relayService else {
            throw RelayError.networkError("中继服务尚未初始化")
        }
        let handle = try await service.openSession(hostID: nil, remoteCode: normalized, clientID: deviceID)
        savedHostsStore.save(hostID: handle.hostID, name: handle.name, platform: handle.platform)

        enterFullScreenAfterConnection = false
        shouldPresentFullScreen = false
        prepareForNewConnection(hostID: handle.hostID, hostName: handle.name)
        statusText = "正在通过中继连接 \(handle.name)"

        let selection = connectionSelection.value
        networkQueue.async { [weak self] in
            guard let self, self.connectionSelection.value == selection else {
                service.closeActiveSession()
                return
            }
            let hasSavedTrust = self.trustStore.credential(for: handle.hostID) != nil || self.credentialStoreErrorText != nil
            Task { @MainActor [weak self] in
                guard let self, self.connectedHostKey == handle.hostID else { return }
                self.canResetCurrentHostTrust = hasSavedTrust
            }
            self.desiredRelayHostID = handle.hostID
            self.desiredRelayHostName = handle.name
            self.desiredRelayHostPlatform = handle.platform
            self.desiredEndpoint = handle.localEndpoint
            self.activeRelaySessionToken = handle.token
            self.reconnectAttempt = 0
            self.reconnectWorkItem?.cancel()
            self.reconnectWorkItem = nil
            self.disconnectOnNetworkQueue(keepRelaySession: true)
            self.connectOnNetworkQueue(to: handle.localEndpoint)
        }
    }

    func openRelaySessionOnNetworkQueue(hostID: String, remoteCode: String?, selection: UUID) {
        guard let service = relayService else {
            publishStatus("中继服务不可用")
            return
        }
        let clientID = self.deviceID
        Task { [weak self] in
            guard let self else { return }
            do {
                let handle = try await service.openSession(hostID: hostID, remoteCode: remoteCode, clientID: clientID)
                self.networkQueue.async { [weak self] in
                    guard let self,
                          self.connectionSelection.value == selection,
                          !self.isInBackgroundState.value,
                          self.desiredRelayHostID == hostID else {
                        service.closeActiveSession()
                        return
                    }
                    self.activeRelaySessionToken = handle.token
                    self.desiredEndpoint = handle.localEndpoint
                    self.connectOnNetworkQueue(to: handle.localEndpoint)
                }
            } catch {
                self.networkQueue.async { [weak self] in
                    guard let self, self.connectionSelection.value == selection else { return }
                    self.activeRelaySessionToken = nil
                    self.publishStatus(error.localizedDescription)
                    self.scheduleReconnectIfNeeded()
                }
            }
        }
    }

    @MainActor
    func prepareForNewConnection(hostID: String, hostName: String) {
        let selection = UUID()
        connectionSelection.set(selection)
        connectionEpoch.set(selection)
        videoReceiverGeneration.set(nil)
        videoRequestID.set(nil)
        wantsStreaming = false
        isStreaming = false
        videoAspectRatio = nil
        videoIsPlaying = false
        videoRenderer.reset()
        connectedHostName = hostName
        pairingMessage = "正在确认设备身份"
        isConnected = false
        isPaired = false
        roundTripMilliseconds = nil
        roundTripP95Milliseconds = nil
        roundTripSamples.reset()
        controlRoundTripMilliseconds = nil
        controlRoundTripP95Milliseconds = nil
        controlRoundTripSamples.reset()
        interactionToVideoFrameMilliseconds = nil
        interactionToVideoFrameP95Milliseconds = nil
        interactionToVideoFrameSamples.reset()
        latestInteractionToVideoFrameMilliseconds = nil
        connectedHostKey = hostID
        canResetCurrentHostTrust = false
    }
}
