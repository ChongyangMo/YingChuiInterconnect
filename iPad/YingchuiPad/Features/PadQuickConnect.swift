import Foundation
import YingchuiProtocol

extension PadConnectionModel {
    @MainActor
    func quickConnect() {
        guard let lastHostID else {
            discoveryStatus = "尚未配对过电脑"
            return
        }
        if let host = discoveredHosts.first(where: { $0.hostID == lastHostID }) {
            connect(to: host)
            enterFullScreenAfterConnection = true
            return
        }
        let saved = savedHostsStore.all().first(where: { $0.hostID == lastHostID.uppercased() })
        let platform = RemoteHostPlatform(rawValue: saved?.platform ?? "mac") ?? .mac
        connectViaRelay(hostID: lastHostID.uppercased(), name: lastHostName ?? saved?.name ?? "电脑", platform: platform)
        enterFullScreenAfterConnection = true
    }

    @MainActor
    func rememberConnectedHost() {
        guard let connectedHostKey, let connectedHostName else { return }
        lastHostID = connectedHostKey
        lastHostName = connectedHostName
        UserDefaults.standard.set(connectedHostKey, forKey: "YingchuiLastHostID")
        UserDefaults.standard.set(connectedHostName, forKey: "YingchuiLastHostName")
        savedHostsStore.save(hostID: connectedHostKey, name: connectedHostName, platform: hostCapabilities.platform)
        relayService?.refreshNow()
        if enterFullScreenAfterConnection { wantsStreaming = true }
    }

    @MainActor
    func retryPlayback() {
        if isConnected && isPaired {
            stopStreaming()
            startStreaming()
            return
        }
        guard let hostID = connectedHostKey else {
            streamStatusText = "电脑不在线，请检查网络后重试"
            return
        }
        if let host = discoveredHosts.first(where: { $0.hostID == hostID }) {
            connect(to: host)
            enterFullScreenAfterConnection = true
            return
        }
        let saved = savedHostsStore.all().first(where: { $0.hostID == hostID.uppercased() })
        let platform = RemoteHostPlatform(rawValue: saved?.platform ?? hostCapabilities.platform.rawValue) ?? hostCapabilities.platform
        connectViaRelay(hostID: hostID.uppercased(), name: connectedHostName ?? saved?.name ?? "电脑", platform: platform)
        enterFullScreenAfterConnection = true
    }

    @MainActor
    func selectQuality(_ quality: StreamQualityPreset) {
        selectedQuality = quality
        if wantsStreaming {
            scheduleStreamReconfiguration(quality: quality, status: "正在切换画质")
        }
    }
}
